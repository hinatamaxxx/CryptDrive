using System.Collections.Concurrent;
using System.Security.Cryptography;
using CryptDrive.Crypto;

namespace CryptDrive.Upload;

/// <summary>
/// The keys of the vaults unlocked on this PC. CryptDrive opens every vault itself, as Cryptomator does: each vault with
/// its own password (Cryptomator's masterkey.cryptomator), or with its recovery key (<see cref="Crypto.RecoveryKey"/>). An
/// unlocked vault's key is kept in memory until CryptDrive ends; only when the user turns on automatic unlocking
/// (<c>remember</c>, <see cref="SetAutoUnlock"/>) is it also kept for this Windows user (DPAPI, in Windows' Credential
/// Manager as "CryptDrive: &lt;vault's name&gt;", never the password), so a restart does not ask again. Locking a vault (<see cref="Lock"/>, or <see cref="LockAll"/>)
/// removes its key from memory only, by default: the key kept on this PC (automatic unlocking) stays, so "解錠する" opens
/// it again with one click and the next start unlocks it by itself; only when the user also asks to delete it
/// (<c>forgetRemembered</c>) does the next unlock ask for the password. Unlocking never changes the vault's files.
/// </summary>
public static class NativeUnlock
{
    /// <summary>The keys in memory, guarded by <see cref="Gate"/>; never handed out (callers get copies).</summary>
    private static readonly Dictionary<string, byte[]> Keys = new(StringComparer.Ordinal);
    /// <summary>
    /// Vaults locked in this session: nothing opens them by itself again in this session (not the key kept on this PC,
    /// which may well be there: locking keeps it unless asked), only "解錠する" (<see cref="UnlockRemembered"/>) or a password.
    /// </summary>
    private static readonly HashSet<string> Locked = new(StringComparer.Ordinal);
    /// <summary>
    /// Vaults whose Google account was signed out (案A, P1-6): their keys left memory, and nothing opens them until that
    /// account is signed in again (<see cref="ReleaseAccountHold"/>), which lets their remembered keys work again by
    /// themselves. Kept apart from <see cref="Locked"/> (the user's own lock, which signing in again never undoes).
    /// </summary>
    private static readonly HashSet<string> AccountHeld = new(StringComparer.Ordinal);
    /// <summary>
    /// Each vault's lock epoch (E-18): it moves on with every lock, so an unlock whose password was checked while the
    /// vault was locked meanwhile never puts its key in memory afterwards.
    /// </summary>
    private static readonly Dictionary<string, int> Epochs = new(StringComparer.Ordinal);
    /// <summary>
    /// Which Google account each key in memory was admitted for (post-audit P0-2b): an account lost purges the keys it
    /// admitted, also of a vault whose profile no longer names it; another account's key is never wiped for it.
    /// </summary>
    private static readonly Dictionary<string, Google.GoogleAccountKey> KeyAccounts = new(StringComparer.Ordinal);
    private static readonly object Gate = new();

    /// <summary>For the tests: called after a key was verified and before its unlock's fenced commit (an AsyncLocal: the test's own unlocks only).</summary>
    internal static Action? BeforeUnlockCommitForTesting
    {
        get => BeforeUnlockCommit.Value;
        set => BeforeUnlockCommit.Value = value;
    }

    private static readonly AsyncLocal<Action?> BeforeUnlockCommit = new();

    /// <summary>Puts a key in memory (under <see cref="Gate"/>): the caller's buffer is kept; one there before is wiped.</summary>
    private static void SetKey(string id, byte[] key, Google.GoogleAccountKey? account)
    {
        RemoveKey(id);
        Keys[id] = key;
        if (account is { } owner) KeyAccounts[id] = owner;
    }

    /// <summary>Takes a key out of memory (under <see cref="Gate"/>), wiped, with what it was admitted for.</summary>
    private static void RemoveKey(string id)
    {
        KeyAccounts.Remove(id);
        if (Keys.Remove(id, out var old)) CryptographicOperations.ZeroMemory(old);
    }

    /// <summary>
    /// What an unlock was admitted for (post-audit P0-2b): the vault's lock epoch and, for a vault in Google Drive, its own
    /// account's session and admission. The key and the Credential Manager change only under all of them.
    /// </summary>
    private readonly record struct UnlockAdmission(int Epoch, Google.GoogleAccountSession? Session, Google.GoogleAccountSession.Admission Account);

    /// <summary>
    /// The admission of an unlock of <paramref name="vault"/>: null for a cloud of a later version, and for a vault in
    /// Google Drive whose own account is not signed in (nothing of it is touched then, not its cached settings nor its
    /// remembered key); a vault on this PC has no account.
    /// </summary>
    private static UnlockAdmission? AdmitUnlock(VaultProfile vault, int? expectedEpoch = null)
    {
        var epoch = expectedEpoch ?? Epoch(vault.Id);
        if (Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder)) return null;
        if (!Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder)) return new UnlockAdmission(epoch, null, default);
        if (VaultAccounts.ActiveSession(vault) is not { } session) return null;
        try { return new UnlockAdmission(epoch, session, session.CaptureAdmission()); }
        catch (Google.GoogleSignInRequiredException) { return null; }
    }

    /// <summary>
    /// Runs <paramref name="commit"/> under the account's admission (its session's gate) and then <see cref="Gate"/>, only
    /// while both are still those of <paramref name="admitted"/> (never in the other order).
    /// </summary>
    private static bool AtUnlockEpoch(VaultProfile vault, UnlockAdmission admitted, Func<bool> commit)
    {
        bool AtEpoch()
        {
            lock (Gate) return Epochs.GetValueOrDefault(vault.Id) == admitted.Epoch && commit();
        }
        return admitted.Session is { } session
            ? session.TryAdmit(admitted.Account, AtEpoch, out var ok) && ok
            : AtEpoch();
    }

    /// <summary>The vault's lock epoch now (taken when an unlock starts, compared when it is about to end).</summary>
    public static int Epoch(string vaultId)
    {
        lock (Gate) return Epochs.GetValueOrDefault(vaultId);
    }

    private static void MoveEpoch(string vaultId) => Epochs[vaultId] = Epochs.GetValueOrDefault(vaultId) + 1;

    /// <summary>A vault was unlocked or locked (the vault's id).</summary>
    public static event Action<string>? Changed;

    /// <summary>
    /// A vault is about to be locked (the vault's id), before its key leaves memory: its transfers are called off
    /// (<see cref="TransferQueue.CancelVaultAsync"/>), and close the vault they opened once they write no more.
    /// </summary>
    public static event Action<string>? Locking;

    /// <summary>
    /// Whether CryptDrive can open the vault: Cryptomator's vault format 8 with SIV_GCM (vaults made with Cryptomator
    /// 1.7 or later). While the cloud drive is not ready yet (right after Windows starts), a vault whose key this PC
    /// remembers counts as openable.
    /// </summary>
    public static bool IsNative(VaultProfile vault) => IsNative(vault, VaultKeys.CacheGeneration(vault.EncryptedFolder));

    private static bool IsNative(VaultProfile vault, long generation)
    {
        // (a cloud of a later version: nothing of it is read here, final audit T1-13)
        if (vault.EncryptedFolder.Length == 0 || Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder)) return false;
        try { return VaultConfig(vault, generation) is { } config && CryptomatorVaultCreator.IsSupportedVaultConfig(config); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None)) { return VaultKeys.IsRemembered(vault.Id); }
    }

    /// <summary>
    /// vault.cryptomator never changes for a vault: read once (from Google Drive) and kept, in memory and, for a vault in
    /// the cloud, on this PC too (<see cref="VaultKeys.CachedFile"/>: the next start reads it from there).
    /// </summary>
    private static readonly ConcurrentDictionary<string, string> Configs = new(StringComparer.Ordinal);

    /// <summary>The vault's vault.cryptomator (in its folder on this PC or in Google Drive, or its copy kept on this PC).</summary>
    private static string? CachedConfig(VaultProfile vault)
    {
        lock (VaultKeys.CacheGate)
        {
            if (Configs.TryGetValue(vault.EncryptedFolder, out var known)) return known;
            if (VaultKeys.CachedFile(vault.EncryptedFolder, VaultKeys.VaultConfigFile) is { } kept)
                return Keep(vault.EncryptedFolder, System.Text.Encoding.UTF8.GetString(kept));
            return null;
        }
    }

    // Null means the remote configuration is still unknown, not an unsupported format.
    internal static bool? CachedNative(VaultProfile vault)
    {
        if (vault.EncryptedFolder.Length == 0 || Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder)) return false;
        if (CachedConfig(vault) is { } config) return CryptomatorVaultCreator.IsSupportedVaultConfig(config);
        try
        {
            using var storage = Vault.VaultStorage.Open(vault.EncryptedFolder);
            return storage.IsRemote ? null : IsNative(vault);
        }
        catch (IOException) { return null; }
    }

    private static string? VaultConfig(VaultProfile vault, long generation)
    {
        var location = vault.EncryptedFolder;
        lock (VaultKeys.CacheGate)
        {
            if (generation != VaultKeys.CacheGeneration(location)) return null;
            if (CachedConfig(vault) is { } known) return known;
        }
        using var storage = Vault.VaultStorage.Open(location);
        var config = storage.ReadAllBytes(VaultKeys.VaultConfigFile);
        var text = System.Text.Encoding.UTF8.GetString(config);
        lock (VaultKeys.CacheGate)
        {
            if (generation != VaultKeys.CacheGeneration(location)) return text;
            if (storage.IsRemote) VaultKeys.CacheFile(location, VaultKeys.VaultConfigFile, config);
            return Keep(location, text);
        }
    }

    /// <summary>Kept for this run; the vaults opened at the location read their settings from it (the names' shortening threshold), once its signature is checked with their key.</summary>
    private static string Keep(string location, string config)
    {
        Vault.NativeVault.RememberConfig(location, config);
        return Configs[location] = config;
    }

    /// <summary>
    /// Asks Google Drive what the windows ask about the vaults (their format) ahead of time, off the UI, so drawing the
    /// settings and CryptDrive's window waits for no request; and keeps each cloud vault's masterkey.cryptomator and
    /// vault.cryptomator on this PC (<see cref="VaultKeys.WarmUpCache"/>), so its password is checked with no request either.
    /// </summary>
    public static Task WarmUpAsync(IEnumerable<VaultProfile> vaults) => Task.WhenAll(vaults.Select(vault =>
    {
        var generation = VaultKeys.CacheGeneration(vault.EncryptedFolder);
        return Task.Run(() =>
        {
            try
            {
                _ = IsNative(vault, generation);
                if (vault.EncryptedFolder.Length > 0) VaultKeys.WarmUpCache(vault.EncryptedFolder, generation);
            }
            catch (Exception error) { Console.Error.WriteLine($"{Windows.AppLog.Redacted(vault.Id)}: could not look at the vault ahead: {Windows.AppLog.Describe(error)}"); }
        });
    }));

    /// <summary>
    /// A copy of the vault's key, when it is unlocked (or remembered on this PC and not locked since). The copy is the
    /// caller's: locking wipes only the key kept here, never one a reader is using.
    /// </summary>
    public static byte[]? Key(VaultProfile vault)
    {
        // Single license gate: never auto-unlock or hand out a vault key while unlicensed
        // (except the hardcoded local pre-purchase demo vault once API connectivity is verified).
        if (!Windows.StoreLicense.IsLicensed && !DemoVault.IsAllowed(vault)) return null;
        // (a cloud of a later version: never unlocked here, nothing read for it; its storage could not be opened, and that
        // refusal would reach the window's drawing as an exception, final audit T1-13)
        if (Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder)) return null;
        // (a vault in Google Drive: only while its own account is signed in, and only the key admitted for that account,
        // post-audit P0-2b)
        if (AdmitUnlock(vault) is not { } admitted) return null;
        byte[]? copy = null;
        if (!AtUnlockEpoch(vault, admitted, () =>
            {
                if (Locked.Contains(vault.Id) || AccountHeld.Contains(vault.Id)) return false;
                if (Keys.TryGetValue(vault.Id, out var key))
                {
                    if (!OwnedBy(vault.Id, admitted)) return false;
                    copy = key.ToArray();
                    return true;
                }
                return true;
            })) return null;
        if (copy is not null) return copy;
        if (VaultKeys.Remembered(vault.Id) is not { } remembered) return null;
        var published = false;
        try
        {
            // The remembered key was checked when it was stored. It is refused only when the vault proves it wrong, not
            // while the vault cannot be read yet (the cloud drive is still starting after Windows starts).
            if (Check(vault, remembered) == false) return null;
            // Locked meanwhile (by hand, its account signed out, or any lock since this began): it stays locked.
            var kept = AtUnlockEpoch(vault, admitted, () =>
            {
                if (Locked.Contains(vault.Id) || AccountHeld.Contains(vault.Id)) return false;
                if (Keys.TryGetValue(vault.Id, out var known))
                {
                    if (!OwnedBy(vault.Id, admitted)) return false;
                    copy = known.ToArray();
                    return true;
                }
                SetKey(vault.Id, remembered, admitted.Session?.Key);
                published = true;
                copy = remembered.ToArray();
                return true;
            });
            if (!kept) return null;
            if (published) RenameRememberedSoon(vault, admitted);
            return copy;
        }
        finally
        {
            if (!published) CryptographicOperations.ZeroMemory(remembered);
        }
    }

    /// <summary>Whether a key in memory was admitted for the account of <paramref name="admitted"/> (under <see cref="Gate"/>).</summary>
    private static bool OwnedBy(string id, UnlockAdmission admitted) =>
        admitted.Session is not { } session || KeyAccounts.TryGetValue(id, out var owner) && owner == session.Key;

    /// <summary>
    /// The key kept on this PC was read (once a run): it gets the vault's name in the Credential Manager, if it has
    /// another (an earlier version's "CryptDrive:Vault:&lt;id&gt;"), off the caller's thread.
    /// </summary>
    private static void RenameRememberedSoon(VaultProfile vault, UnlockAdmission admitted) => Task.Run(() =>
    {
        // (fenced as an unlock: a lock and forget since then is never followed by this write)
        try { AtUnlockEpoch(vault, admitted, () => { VaultKeys.Rename(vault.Id, vault.Name); return true; }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"{Windows.AppLog.Redacted(vault.Id)}: the key kept on this PC could not be renamed: {Windows.AppLog.Describe(error)}"); }
    });

    public static bool IsUnlocked(VaultProfile vault) => Key(vault) is { } key && Wipe(key);

    /// <summary>
    /// Whether the vault's key is in memory now (unlocked in this session, or its remembered key read already). Unlike
    /// <see cref="IsUnlocked"/>, nothing is read: not the Credential Manager, not the vault.
    /// </summary>
    public static bool HasKeyInMemory(VaultProfile vault) => HasKeyInMemory(vault.Id);

    /// <inheritdoc cref="HasKeyInMemory(VaultProfile)"/>
    public static bool HasKeyInMemory(string vaultId)
    {
        lock (Gate) return Keys.ContainsKey(vaultId) && !Locked.Contains(vaultId) && !AccountHeld.Contains(vaultId);
    }

    private static bool Wipe(byte[] key)
    {
        CryptographicOperations.ZeroMemory(key);
        return true;
    }

    /// <summary>
    /// Whether "解錠する" opens the vault without asking: its key is in memory, or kept on this PC (also after the vault
    /// was locked by hand: locking keeps the key unless asked to delete it).
    /// </summary>
    public static bool IsRemembered(VaultProfile vault)
    {
        lock (Gate) if (Keys.ContainsKey(vault.Id) && !Locked.Contains(vault.Id) && !AccountHeld.Contains(vault.Id)) return true;
        return VaultKeys.IsRemembered(vault.Id);
    }

    /// <summary>
    /// Whether the vault unlocks by itself on this PC: its key is kept, DPAPI-protected, for this Windows user. A vault
    /// locked by hand in this session keeps its setting (the card's greyed-out switch shows it on while it is locked); it
    /// is only not unlocked again by itself until CryptDrive starts again or "解錠する" is pressed.
    /// </summary>
    public static bool IsAutoUnlockEnabled(VaultProfile vault) => VaultKeys.IsRemembered(vault.Id);

    /// <summary>Whether the vault was locked by hand in this session (it waits for "解錠する", even with its key kept on this PC).</summary>
    public static bool IsLockedThisSession(VaultProfile vault)
    {
        lock (Gate) return Locked.Contains(vault.Id);
    }

    /// <summary>
    /// Turns automatic unlocking on (the key of the unlocked vault is kept on this PC, DPAPI-protected) or off (the key
    /// kept on this PC is deleted; the vault stays unlocked until CryptDrive ends or it is locked). Turning it on needs
    /// the vault unlocked (<see cref="InvalidOperationException"/> otherwise).
    /// </summary>
    public static void SetAutoUnlock(VaultProfile vault, bool enabled)
    {
        if (enabled)
        {
            var admitted = AdmitUnlock(vault) ?? throw new InvalidOperationException(Loc.T("先に保管庫を解錠してください。"));
            var key = Key(vault) ?? throw new InvalidOperationException(Loc.T("先に保管庫を解錠してください。"));
            try
            {
                // (fenced as an unlock: a lock since the key was read never ends with it kept on this PC, post-audit P0-2b)
                if (!AtUnlockEpoch(vault, admitted, () => { RememberKey(vault, key); return true; }))
                    throw new InvalidOperationException(Loc.T("先に保管庫を解錠してください。"));
            }
            finally { CryptographicOperations.ZeroMemory(key); }
        }
        else VaultKeys.Forget(vault.Id);
        Changed?.Invoke(vault.Id);
    }

    /// <summary>
    /// Unlocks the vault with its key (checked against the vault first). With <paramref name="remember"/>, the key is
    /// also kept on this PC (automatic unlocking); without, a key kept before is deleted and it is held in memory only.
    /// <paramref name="epochAtStart"/> (<see cref="Epoch"/> when the unlock began, before its password was checked): a lock
    /// since then wins, and the key is not kept (E-18); false then.
    /// </summary>
    /// <remarks>
    /// Post-audit P0-2b: a vault in Google Drive is unlocked only while its own account is signed in (false otherwise,
    /// before anything of it is read), and the key in memory and the Credential Manager change (kept, or deleted) are
    /// one commit under the lock epoch and the account's admission: a lock (and forget) meanwhile wins on both.
    /// </remarks>
    public static bool Unlock(VaultProfile vault, byte[] key, bool remember = true, int? epochAtStart = null) =>
        AdmitUnlock(vault, epochAtStart) is { } admitted && Unlock(vault, key, remember, admitted);

    private static bool Unlock(VaultProfile vault, byte[] key, bool remember, UnlockAdmission admitted)
    {
        RequireMatch(vault, key);
        BeforeUnlockCommitForTesting?.Invoke();
        // (locked meanwhile, license revoked, or its account changed: nothing is kept, not in memory and not on this PC)
        if (!AtUnlockEpoch(vault, admitted, () =>
            {
                if (!Windows.StoreLicense.IsLicensed && !DemoVault.IsAllowed(vault)) return false;
                if (remember) RememberKey(vault, key);
                else ForgetRemembered(vault);
                SetKey(vault.Id, key.ToArray(), admitted.Session?.Key);
                Locked.Remove(vault.Id);
                AccountHeld.Remove(vault.Id);
                return true;
            })) return false;
        Changed?.Invoke(vault.Id);
        return true;
    }

    /// <summary>Saves the vault key via DPAPI / Credential Manager, reporting DPAPI failures as IOException instead of wrong-password CryptographicException (P2-09).</summary>
    private static void RememberKey(VaultProfile vault, byte[] key)
    {
        try { VaultKeys.Remember(vault.Id, key, vault.Name); }
        catch (CryptographicException error)
        {
            throw new IOException(Loc.F("Windows の資格情報マネージャーに保存できませんでした：{0}", error.Message), error);
        }
    }

    /// <summary>Deletes the key kept on this PC (a failure is logged: the vault stays as it is).</summary>
    private static void ForgetRemembered(VaultProfile vault)
    {
        try { VaultKeys.Forget(vault.Id); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{Windows.AppLog.Redacted(vault.Id)}: the key remembered on this PC could not be deleted: {Windows.AppLog.Describe(error)}");
        }
    }

    /// <summary>
    /// Unlocks with the key remembered on this PC (or the one in memory, of the same account); false when the password
    /// (or the recovery key) has to be typed, or when its Google account is not signed in (post-audit P0-2b: its holds
    /// stay). The holds are cleared and the key put in memory as one commit under the lock epoch and the account.
    /// </summary>
    public static bool UnlockRemembered(VaultProfile vault)
    {
        if (!Windows.StoreLicense.IsLicensed) return false;
        if (AdmitUnlock(vault) is not { } admitted) return false;
        byte[]? candidate = null;
        var fresh = false;
        lock (Gate)
            if (Keys.TryGetValue(vault.Id, out var known) && OwnedBy(vault.Id, admitted)) candidate = known.ToArray();
        if (candidate is null)
        {
            if (VaultKeys.Remembered(vault.Id) is not { } remembered) return false;
            (candidate, fresh) = (remembered, true);
        }
        var proven = candidate;
        bool unlocked;
        try
        {
            // (proven wrong by the vault: refused; not readable yet, the remembered key's own check stands)
            if (fresh && Check(vault, proven) == false) return false;
            unlocked = AtUnlockEpoch(vault, admitted, () =>
            {
                Locked.Remove(vault.Id);
                AccountHeld.Remove(vault.Id);
                SetKey(vault.Id, proven.ToArray(), admitted.Session?.Key);
                return true;
            });
        }
        finally { CryptographicOperations.ZeroMemory(proven); }
        if (!unlocked) return false;
        if (fresh) RenameRememberedSoon(vault, admitted);
        Changed?.Invoke(vault.Id);
        return true;
    }

    /// <summary>
    /// Locks the vault: its transfers are called off and its key leaves memory (its Explorer folder is disconnected and
    /// hidden by its bridge). The key kept on this PC for automatic unlocking stays by default: "解錠する" opens the vault
    /// again with one click, and the next start unlocks it by itself, while nothing reopens it by itself in this session.
    /// <paramref name="forgetRemembered"/> (used by <see cref="Forget"/> when taking a vault off the list or deleting it)
    /// deletes that key too, so the next unlock asks for the password again.
    /// </summary>
    public static void Lock(VaultProfile vault, bool forgetRemembered = false)
    {
        Locking?.Invoke(vault.Id);
        lock (Gate)
        {
            Locked.Add(vault.Id);
            MoveEpoch(vault.Id);
            RemoveKey(vault.Id);
            // (under the same gate as an unlock's commit: an unlock admitted before never writes its key after this, P0-2b)
            if (forgetRemembered) ForgetRemembered(vault);
        }
        // Purge after RemoveKey outside Gate so lock order stays acyclic (ActivityLog._gate -> NativeUnlock.Gate).
        ActivityLog.Shared.Purge(vault.Id);
        Changed?.Invoke(vault.Id);
    }

    /// <summary>For the tests: what this run knows of the vault goes (its key in memory, locked or account-held), as at a new start.</summary>
    internal static void ForgetSessionForTesting(VaultProfile vault)
    {
        lock (Gate)
        {
            RemoveKey(vault.Id);
            Locked.Remove(vault.Id);
            AccountHeld.Remove(vault.Id);
        }
    }

    /// <summary>
    /// Locks the vault and removes its key from this PC too (the vault is taken off the list, or deleted), with the copies
    /// of its masterkey.cryptomator and vault.cryptomator kept here.
    /// </summary>
    public static void Forget(VaultProfile vault)
    {
        Lock(vault, forgetRemembered: true);
        ForgetCachedConfig(vault.EncryptedFolder);
    }

    /// <summary>Clears cached <c>vault.cryptomator</c>/<c>masterkey.cryptomator</c> metadata without locking the vault.</summary>
    internal static void ForgetCachedConfig(string encryptedFolder)
    {
        if (encryptedFolder.Length == 0) return;
        lock (VaultKeys.CacheGate)
        {
            Configs.TryRemove(encryptedFolder, out _);
            VaultKeys.ForgetCachedFiles(encryptedFolder);
        }
    }

    /// <summary>
    /// Locks every vault: all keys leave memory. The keys kept on this PC stay by default (as <see cref="Lock"/>);
    /// with <paramref name="forgetRemembered"/>, every key file this PC keeps is deleted too (also those of vaults no
    /// longer in the list, and the PIN an earlier version remembered), so until a password is typed again nothing opens.
    /// </summary>
    public static void LockAll(IEnumerable<VaultProfile> vaults, bool forgetRemembered = false)
    {
        var listed = vaults.ToList();
        string[] known;
        lock (Gate) known = [.. Keys.Keys];
        foreach (var id in listed.Select(vault => vault.Id).Concat(known).Distinct(StringComparer.Ordinal)) Locking?.Invoke(id);
        string[] ids;
        lock (Gate)
        {
            foreach (var vault in listed) { Locked.Add(vault.Id); MoveEpoch(vault.Id); }
            ids = [.. Keys.Keys];
            foreach (var id in ids) { Locked.Add(id); MoveEpoch(id); RemoveKey(id); }
            // (under the same gate as an unlock's commit: an unlock admitted before never writes its key after this, P0-2b)
            if (forgetRemembered)
            {
                try { VaultKeys.ForgetAll(); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Some keys remembered on this PC could not be deleted: {Windows.AppLog.Describe(error)}"); }
            }
        }
        foreach (var id in listed.Select(vault => vault.Id).Concat(ids).Distinct(StringComparer.Ordinal))
        {
            ActivityLog.Shared.Purge(id);
            Changed?.Invoke(id);
        }
    }

    /// <summary>
    /// Locks these vaults only (案A, Fable M-4): their keys leave memory and they wait for "解錠する", as <see cref="Lock"/>
    /// does each; the keys of every other vault (another account's, unlocked and in use) are not touched, unlike
    /// <see cref="LockAll"/>.
    /// </summary>
    public static void LockMany(IEnumerable<VaultProfile> vaults, bool forgetRemembered = false)
    {
        foreach (var vault in vaults.DistinctBy(vault => vault.Id).ToList()) Lock(vault, forgetRemembered);
    }

    /// <summary>
    /// The vaults of a Google account being signed out (案A, P1-6): their transfers are called off and their keys leave
    /// memory (only theirs, M-4), and they wait for their account, not for "解錠する": once it is signed in again
    /// (<see cref="ReleaseAccountHold"/>) the vaults with automatic unlocking open by themselves, and a vault the user
    /// locked by hand stays locked. An unlock under way meanwhile never completes (E-18).
    /// </summary>
    /// <remarks>
    /// With <paramref name="account"/> (post-audit P0-2b): the keys that account admitted are purged too, whatever their
    /// profile says now, and a vault whose key in memory was admitted for another account is left alone. The keys kept
    /// on this PC and the user's own lock stay.
    /// </remarks>
    public static void SuspendForAccount(IEnumerable<VaultProfile> vaults, Google.GoogleAccountKey? account = null)
    {
        var listed = vaults.Select(vault => vault.Id).Distinct(StringComparer.Ordinal).ToList();
        string[] ids;
        lock (Gate)
        {
            var tagged = account is { } lost ? KeyAccounts.Where(pair => pair.Value == lost).Select(pair => pair.Key) : [];
            ids = listed.Concat(tagged).Distinct(StringComparer.Ordinal)
                .Where(id => account is null || !KeyAccounts.TryGetValue(id, out var owner) || owner == account).ToArray();
        }
        foreach (var id in ids) Locking?.Invoke(id);
        lock (Gate)
            foreach (var id in ids)
            {
                if (account is { } lost && KeyAccounts.TryGetValue(id, out var owner) && owner != lost) continue;
                AccountHeld.Add(id);
                MoveEpoch(id);
                RemoveKey(id);
            }
        foreach (var id in ids) Changed?.Invoke(id);
    }

    /// <summary>
    /// The account of these vaults is signed in again: they no longer wait for it (their bridges wake at once; a remembered
    /// key opens a vault as at start, and the user's own lock still applies).
    /// </summary>
    public static void ReleaseAccountHold(IEnumerable<VaultProfile> vaults)
    {
        var released = new List<string>();
        lock (Gate)
            foreach (var vault in vaults)
                if (AccountHeld.Remove(vault.Id)) released.Add(vault.Id);
        foreach (var id in released) Changed?.Invoke(id);
    }

    /// <summary>Whether the vault waits for its Google account to be signed in again (its keys left memory at the sign-out).</summary>
    public static bool IsAccountHeld(VaultProfile vault)
    {
        lock (Gate) return AccountHeld.Contains(vault.Id);
    }

    /// <summary>Checks a key against the vault (its signed vault.cryptomator), so a wrong key never writes anything.</summary>
    public static bool Matches(VaultProfile vault, byte[] key) => Check(vault, key) == true;

    /// <summary>Whether the vault proves <paramref name="key"/> wrong (false also while the vault cannot be read).</summary>
    public static bool IsWrong(VaultProfile vault, byte[] key) => Check(vault, key) == false;

    /// <summary>
    /// Proves <paramref name="key"/> is this vault's before anything is written with it (a password changed, a recovery
    /// key shown): its signed vault.cryptomator must say so. A key it refuses throws <see cref="CryptographicException"/>;
    /// a vault.cryptomator that cannot be read now throws <see cref="IOException"/> (an unproven key is never used to
    /// write: <see cref="Matches"/>, never "not wrong").
    /// </summary>
    private static void RequireMatch(VaultProfile vault, byte[] key)
    {
        switch (Check(vault, key))
        {
            case true: return;
            case false: throw new CryptographicException(Loc.T("この保管庫の鍵ではありません。"));
            default: throw new IOException(Loc.T("Google ドライブに接続できませんでした。もう一度お試しください。"));
        }
    }

    /// <summary>True or false when the vault could be read, null when it cannot be read (yet).</summary>
    private static bool? Check(VaultProfile vault, byte[] key)
    {
        if (key.Length != 64) return false;
        string? config;
        try { config = VaultConfig(vault, VaultKeys.CacheGeneration(vault.EncryptedFolder)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None)) { return null; }
        if (config is null) return null;
        try { return CryptomatorVaultCreator.VerifyVaultConfig(config, key); }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException) { return false; }
    }

    /// <summary>Unlocks a vault with its password (Cryptomator's masterkey file); <paramref name="remember"/> as in <see cref="Unlock"/>.</summary>
    public static void UnlockWithPassword(VaultProfile vault, string password, bool remember = true)
    {
        // (the epoch and the account's admission before the password is checked, which takes a second or more: a lock or
        // a sign-out meanwhile wins, E-18 / post-audit P0-2b)
        var admitted = AdmitUnlock(vault) ?? throw new Google.GoogleSignInRequiredException();
        var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, password);
        try
        {
            if (!Unlock(vault, key, remember, admitted))
                throw new InvalidOperationException(Loc.T("保管庫またはアカウントの状態が変わりました。もう一度お試しください。"));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// Unlocks with the recovery key as typed by the user ("XXXX-XXXX-…", <see cref="Crypto.RecoveryKey"/>). The key is
    /// checked against the vault first; the vault's files are left as they are.
    /// </summary>
    public static void UnlockWithRecoveryKey(VaultProfile vault, string recoveryKey, bool remember = true)
    {
        var admitted = AdmitUnlock(vault) ?? throw new Google.GoogleSignInRequiredException();
        var key = KeyOfRecoveryKey(vault, recoveryKey);
        try
        {
            if (!Unlock(vault, key, remember, admitted))
                throw new InvalidOperationException(Loc.T("保管庫またはアカウントの状態が変わりました。もう一度お試しください。"));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Result of 1-step vault import verification + durable registration + unlock.</summary>
    internal sealed record ImportedVault(VaultProfile Profile, string? CredentialError, bool Unlocked = true);

    /// <summary>
    /// Verifies a provisional vault's format and password/recovery key on the explicitly pinned Google account session,
    /// durably registers it in <see cref="AppSettings"/>, and publishes its unlocked key in memory in one atomic flow.
    /// If Credential Manager fails when <paramref name="remember"/> is true, the vault stays added and unlocked in memory
    /// and the error is returned in <see cref="ImportedVault.CredentialError"/>.
    /// </summary>
    internal static ImportedVault ImportAndUnlock(
        VaultProfile provisional,
        Google.GoogleAccountSession session,
        string secret,
        bool isRecoveryKey,
        bool remember,
        Func<AppSettings, VaultProfile, AppSettings> addProfile)
    {
        var admission = session.CaptureAdmission();
        var unlockAdmission = new UnlockAdmission(Epoch(provisional.Id), session, admission);
        byte[] configBytes;
        byte[]? masterkeyBytes = null;
        byte[] key;
        if (Vault.VaultStorage.IsGoogleDrive(provisional.EncryptedFolder))
        {
            byte[]? produced = null;
            try
            {
                (configBytes, masterkeyBytes, key) = session.Api.InOperationAsync(_ =>
                {
                    var verified = ReadAndVerifyImportKey(provisional.EncryptedFolder, session, secret, isRecoveryKey);
                    produced = verified.Key;
                    return Task.FromResult(verified);
                }, CancellationToken.None).GetAwaiter().GetResult();
            }
            catch
            {
                if (produced is not null) CryptographicOperations.ZeroMemory(produced);
                throw;
            }
        }
        else
        {
            (configBytes, masterkeyBytes, key) = ReadAndVerifyImportKey(provisional.EncryptedFolder, session, secret, isRecoveryKey);
        }

        try
        {
            VaultKeys.CacheFile(provisional.EncryptedFolder, VaultKeys.VaultConfigFile, configBytes);
            Keep(provisional.EncryptedFolder, System.Text.Encoding.UTF8.GetString(configBytes));
            if (masterkeyBytes is not null) VaultKeys.CacheFile(provisional.EncryptedFolder, VaultKeys.MasterkeyFile, masterkeyBytes);

            BeforeUnlockCommitForTesting?.Invoke();
            var updated = AppSettings.Update(current =>
            {
                if (!session.TryAdmit(admission, () => true, out var ok) || !ok)
                    throw new Google.GoogleSessionChangedException();
                return addProfile(current, provisional);
            }, required: true);
            var saved = updated.Vaults.First(item => item.Id == provisional.Id);

            string? credentialError = null;
            var committed = AtUnlockEpoch(saved, unlockAdmission, () =>
            {
                if (remember)
                {
                    try { RememberKey(saved, key); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
                    {
                        credentialError = error.Message;
                    }
                }
                SetKey(saved.Id, key.ToArray(), session.Key);
                Locked.Remove(saved.Id);
                AccountHeld.Remove(saved.Id);
                return true;
            });

            if (committed)
            {
                Changed?.Invoke(saved.Id);
            }
            return new ImportedVault(saved, credentialError, committed);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    private static (byte[] ConfigBytes, byte[]? MasterkeyBytes, byte[] Key) ReadAndVerifyImportKey(
        string encryptedFolder, Google.GoogleAccountSession session, string secret, bool isRecoveryKey)
    {
        using var storage = Vault.VaultStorage.Open(encryptedFolder, session);
        storage.Forget(VaultKeys.VaultConfigFile);
        storage.Forget(VaultKeys.MasterkeyFile);
        var configBytes = storage.ReadAllBytes(VaultKeys.VaultConfigFile);
        var config = System.Text.Encoding.UTF8.GetString(configBytes);
        if (!CryptomatorVaultCreator.IsSupportedVaultConfig(config))
            throw new InvalidOperationException(Loc.T("この保管庫の形式は CryptDrive で開けません（Cryptomator 1.7 以降の Vault Format 8 / SIV_GCM に対応しています）。"));

        byte[]? masterkeyBytes = null;
        byte[] key;
        if (isRecoveryKey)
        {
            key = DecodeRecoveryKey(secret);
        }
        else
        {
            masterkeyBytes = storage.ReadAllBytes(VaultKeys.MasterkeyFile);
            key = VaultKeys.OpenMasterkey(masterkeyBytes, secret);
        }

        bool valid;
        try { valid = CryptomatorVaultCreator.VerifyVaultConfig(config, key); }
        catch (Exception error) when (error is FormatException or System.Text.Json.JsonException) { valid = false; }
        if (!valid)
        {
            CryptographicOperations.ZeroMemory(key);
            throw new CryptographicException(isRecoveryKey
                ? Loc.T("この保管庫の回復キーではありません。")
                : Loc.T("パスワードが違います。"));
        }
        return (configBytes, masterkeyBytes, key);
    }

    private static byte[] DecodeRecoveryKey(string typed)
    {
        try { return VaultKeys.KeyFromRecoveryKey(typed); }
        catch (Exception error) when (error is FormatException or ArgumentException)
        {
            throw new CryptographicException(Loc.T("この保管庫の回復キーではありません。"), error);
        }
    }

    /// <summary>
    /// The vault key of a recovery key as typed, proven to be this vault's by its signed vault.cryptomator before it is
    /// used (a password reset writes masterkey.cryptomator with it): a wrong key throws <see cref="CryptographicException"/>,
    /// and a vault whose vault.cryptomator cannot be read now (offline, say) throws <see cref="IOException"/>: an
    /// unverified key is never written.
    /// </summary>
    internal static byte[] KeyOfRecoveryKey(VaultProfile vault, string recoveryKey)
    {
        var key = DecodeRecoveryKey(recoveryKey);
        var transferred = false;
        try
        {
            switch (Check(vault, key))
            {
                case true:
                    transferred = true;
                    return key;
                case false:
                    throw new CryptographicException(Loc.T("この保管庫の回復キーではありません。"));
                default:
                    throw new IOException(Loc.T("保管庫の設定ファイル（vault.cryptomator）を読み込めず、回復キーを確認できませんでした。インターネット接続を確かめてからもう一度お試しください。"));
            }
        }
        finally { if (!transferred) CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// "回復キーでパスワードを再設定する…": the recovery key gives the vault key, and masterkey.cryptomator is protected
    /// with <paramref name="newPassword"/> from now on (so Cryptomator opens it with the new password too). The vault is
    /// not unlocked by it; one unlocked already stays so.
    /// </summary>
    public static void ResetPasswordWithRecoveryKey(VaultProfile vault, string recoveryKey, string newPassword)
    {
        if (newPassword.Length == 0) throw new ArgumentException(Loc.T("新しいパスワードを入力してください。"), nameof(newPassword));
        var key = KeyOfRecoveryKey(vault, recoveryKey);
        try { VaultKeys.ChangePassword(vault.EncryptedFolder, key, newPassword); }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>Checks a recovery key as typed (the window says at once when it is wrong, before a new password is asked).</summary>
    public static void CheckRecoveryKey(VaultProfile vault, string recoveryKey) => CryptographicOperations.ZeroMemory(KeyOfRecoveryKey(vault, recoveryKey));

    /// <summary>
    /// Turns automatic unlocking on only with the vault's password, even while it is unlocked already (someone at the PC
    /// while its user is away cannot turn it on): the password opens masterkey.cryptomator, and that key, checked against
    /// the vault, is kept on this PC (and the vault unlocked, if it was not). A wrong password throws
    /// <see cref="CryptographicException"/>.
    /// </summary>
    public static void EnableAutoUnlock(VaultProfile vault, string password)
    {
        var admitted = AdmitUnlock(vault) ?? throw new Google.GoogleSignInRequiredException();
        var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, password, preferOnline: true);
        try
        {
            if (!Unlock(vault, key, remember: true, admitted))
                throw new InvalidOperationException(Loc.T("保管庫またはアカウントの状態が変わりました。もう一度お試しください。"));
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// Changes the vault's password, as Cryptomator's "Change Password": <paramref name="current"/> must open
    /// masterkey.cryptomator, which is then protected with <paramref name="newPassword"/> (the old file kept as a backup
    /// beside it, as Cryptomator does; the files of the vault are not encrypted again). A wrong current password throws
    /// <see cref="CryptographicException"/>. An unlocked vault stays unlocked with the same key.
    /// </summary>
    public static void ChangePassword(VaultProfile vault, string current, string newPassword)
    {
        if (newPassword.Length == 0) throw new ArgumentException(Loc.T("新しいパスワードを入力してください。"), nameof(newPassword));
        var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, current, preferOnline: true);
        try
        {
            RequireMatch(vault, key);
            VaultKeys.ChangePassword(vault.EncryptedFolder, key, newPassword);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// Sets a new password for an unlocked vault (opened with its recovery key after the password was forgotten, as
    /// Cryptomator's "Recover Password"): masterkey.cryptomator is protected with <paramref name="newPassword"/> (the old
    /// file kept as a backup, as Cryptomator does), so the vault opens with it here and in Cryptomator. The vault stays unlocked.
    /// </summary>
    public static void SetNewPassword(VaultProfile vault, string newPassword)
    {
        if (newPassword.Length == 0) throw new ArgumentException(Loc.T("新しいパスワードを入力してください。"), nameof(newPassword));
        var key = Key(vault) ?? throw new InvalidOperationException(Loc.T("先に保管庫を解錠してください。"));
        try
        {
            RequireMatch(vault, key);
            VaultKeys.ChangePassword(vault.EncryptedFolder, key, newPassword);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }

    /// <summary>
    /// The vault's recovery key with <paramref name="password"/>, checked against masterkey.cryptomator and the vault
    /// first (a wrong one throws <see cref="CryptographicException"/>). Nothing is written: it is the same every time.
    /// </summary>
    public static string RecoveryKey(VaultProfile vault, string password)
    {
        var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, password, preferOnline: true);
        try
        {
            RequireMatch(vault, key);
            return VaultKeys.RecoveryKey(key);
        }
        finally { CryptographicOperations.ZeroMemory(key); }
    }
}
