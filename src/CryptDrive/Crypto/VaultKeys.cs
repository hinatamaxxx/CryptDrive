using System.Security.Cryptography;
using System.Text;
using CryptDrive.Vault;

namespace CryptDrive.Crypto;

/// <summary>
/// The vault key and how it is kept, as Cryptomator keeps it: masterkey.cryptomator holds the 64-byte key protected
/// with the vault's own password (scrypt). CryptDrive's recovery key is the vault key itself, written out
/// (<see cref="Crypto.RecoveryKey"/>): nothing else is kept in the vault for it. Unlocking only reads masterkey.cryptomator;
/// changing the password rewrites it (the old one kept as Cryptomator keeps it, "masterkey.cryptomator.XXXXXXXX.bkup")
/// and never encrypts the data again.
/// <para>
/// A vault in the cloud has its masterkey.cryptomator and vault.cryptomator kept on this PC too
/// (<see cref="CachedFile"/>: %LOCALAPPDATA%\CryptDrive\vault-meta, DPAPI-protected for this Windows user), so a password
/// is checked with no request to Google Drive (about 0.1 s of scrypt instead of several round trips); only when the
/// kept file does not open with it (a wrong password, or one changed on another PC) is the vault's own file read again.
/// </para>
/// </summary>
public static class VaultKeys
{
    internal const string MasterkeyFile = "masterkey.cryptomator";

    /// <summary>The vault's settings file (signed with its key), kept on this PC as masterkey.cryptomator is.</summary>
    internal const string VaultConfigFile = "vault.cryptomator";

    /// <summary>
    /// Passwords shorter than this get a hint to choose a longer one (masterkey.cryptomator can be tried offline by
    /// anyone who has the vault's files); any password of at least one character is accepted, as in Cryptomator.
    /// </summary>
    public const int RecommendedPasswordLength = 8;

    /// <summary>
    /// The vault key from Cryptomator's masterkey file and the vault's password. A vault in the cloud is opened with its
    /// masterkey.cryptomator kept on this PC first (no request at all); only when that one does not open (a wrong password,
    /// or the password changed on another PC) is the vault's own file read, kept if it changed, and tried once more. After
    /// an unlock from the kept file, the vault's own file is looked at in the background, so a password changed elsewhere
    /// is known by the next unlock. (The vault folder is a location, see VaultStorage: a folder on this PC or in Google Drive.)
    /// </summary>
    public static byte[] UnlockWithPassword(string vaultFolder, string password, bool preferOnline = false)
    {
        using var storage = VaultStorage.Open(vaultFolder);
        if (!storage.IsRemote) return OpenMasterkey(storage.ReadAllBytes(MasterkeyFile), password);
        var cached = CachedFile(vaultFolder, MasterkeyFile);
        if (preferOnline)
        {
            byte[]? online = null;
            try
            {
                storage.Forget(MasterkeyFile);
                online = storage.ReadAllBytes(MasterkeyFile);
            }
            catch (Exception error) when (cached is not null && error is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException) { }
            if (online is not null)
            {
                if (cached is null || !online.AsSpan().SequenceEqual(cached)) CacheFile(vaultFolder, MasterkeyFile, online);
                return OpenMasterkey(online, password);
            }
            return OpenMasterkey(cached!, password);
        }
        Exception? refused = null;
        if (cached is not null)
        {
            try
            {
                var key = OpenMasterkey(cached, password);
                RefreshCachedSoon(vaultFolder, MasterkeyFile);
                return key;
            }
            catch (Exception error) when (error is CryptographicException or FormatException or System.Text.Json.JsonException) { refused = error; }
        }
        // (the kept file did not open: the vault's own file, as it is now)
        if (cached is not null) storage.Forget(MasterkeyFile);
        byte[] latest;
        try { latest = storage.ReadAllBytes(MasterkeyFile); }
        catch (Exception error) when (refused is CryptographicException && error is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException)
        {
            // (offline: the kept file is all there is to go by, and it says the password is wrong)
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
            throw;
        }
        if (cached is not null && latest.AsSpan().SequenceEqual(cached))
        {
            // (the same file: the password is wrong, and trying it again would say so a second time)
            if (refused is CryptographicException) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(refused).Throw();
        }
        else CacheFile(vaultFolder, MasterkeyFile, latest);
        return OpenMasterkey(latest, password);
    }

    /// <summary>
    /// The vault key from an already-opened storage's masterkey file without writing to the local vault-meta cache.
    /// </summary>
    public static byte[] UnlockWithPassword(IVaultStorage storage, string password) =>
        OpenMasterkey(storage.ReadAllBytes(MasterkeyFile), password);

    internal static byte[] OpenMasterkey(byte[] masterkeyFile, string password)
    {
        var (encKey, macKey) = CryptomatorVaultCreator.Unlock(Encoding.UTF8.GetString(masterkeyFile), password);
        try { return [.. encKey, .. macKey]; }
        finally { CryptographicOperations.ZeroMemory(encKey); CryptographicOperations.ZeroMemory(macKey); }
    }

    // ---------------------------------------------------------------- the vault's files kept on this PC

    /// <summary>
    /// Where a cloud vault's masterkey.cryptomator and vault.cryptomator are kept on this PC: %LOCALAPPDATA%\CryptDrive\vault-meta
    /// (the tests: under their own folder, <see cref="RememberedFolder"/>, never this PC's).
    /// </summary>
    internal static string MetaFolder => RememberedFolder is { } tests
        ? Path.Combine(tests, "vault-meta")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive", "vault-meta");

    /// <summary>The kept copy of a vault's file: named by the SHA-256 of the vault's location (no name or id of it shows).</summary>
    internal static string MetaPath(string vaultFolder, string name) =>
        Path.Combine(MetaFolder, $"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(vaultFolder))).ToLowerInvariant()}.{name}.bin");

    /// <summary>DPAPI's entropy for a kept file: it opens for that vault's location and that file only.</summary>
    private static byte[] MetaEntropy(string vaultFolder, string name) => Encoding.UTF8.GetBytes($"CryptDrive vault-meta\n{vaultFolder}\n{name}");

    /// <summary>
    /// The copy of the vault's <paramref name="name"/> (masterkey.cryptomator, vault.cryptomator) kept on this PC, or null
    /// when there is none (or it no longer opens: another Windows user's, damaged).
    /// </summary>
    internal static byte[]? CachedFile(string vaultFolder, string name)
    {
        var path = MetaPath(vaultFolder, name);
        try
        {
            if (!File.Exists(path)) return null;
            return DataProtection.Unprotect(File.ReadAllBytes(path), MetaEntropy(vaultFolder, name));
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"A vault's {name} kept on this PC could not be read: {Windows.AppLog.Describe(error)}");
            return null;
        }
    }

    /// <summary>
    /// Keeps a copy of the vault's <paramref name="name"/> on this PC, protected with DPAPI for this Windows user (written
    /// to a file of its own first, then put in place). A failure is only written to the log: the vault's own file is read
    /// next time.
    /// </summary>
    internal static readonly Lock CacheGate = new();
    private static readonly Dictionary<string, long> CacheGenerations = new(StringComparer.Ordinal);

    internal static long CacheGeneration(string vaultFolder)
    {
        lock (CacheGate) return CacheGenerations.GetValueOrDefault(vaultFolder);
    }

    internal static void CacheFile(string vaultFolder, string name, byte[] content)
    {
        var path = MetaPath(vaultFolder, name);
        var temporary = path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(temporary, DataProtection.Protect(content, MetaEntropy(vaultFolder, name)));
            lock (CacheGate) File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"A vault's {name} could not be kept on this PC: {Windows.AppLog.Describe(error)}");
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (Exception cleanup) when (cleanup is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>Deletes the copies of the vault's files kept on this PC (the vault is taken off the list, or deleted).</summary>
    public static void ForgetCachedFiles(string vaultFolder)
    {
        lock (CacheGate)
        {
            CacheGenerations[vaultFolder] = CacheGeneration(vaultFolder) + 1;
            DeleteCachedFiles(vaultFolder);
        }
    }

    private static void DeleteCachedFiles(string vaultFolder)
    {
        foreach (var name in new[] { MasterkeyFile, VaultConfigFile })
        {
            try { File.Delete(MetaPath(vaultFolder, name)); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"A vault's {name} kept on this PC could not be deleted: {Windows.AppLog.Describe(error)}"); }
        }
    }

    /// <summary>
    /// Reads a cloud vault's masterkey.cryptomator and vault.cryptomator ahead (off the UI, at start and when a vault is
    /// added), so its first unlock asks nothing of the cloud. Those kept already are left as they are.
    /// </summary>
    public static void WarmUpCache(string vaultFolder) => WarmUpCache(vaultFolder, CacheGeneration(vaultFolder));

    internal static void WarmUpCache(string vaultFolder, long generation)
    {
        using var storage = VaultStorage.Open(vaultFolder);
        if (!storage.IsRemote) return;
        foreach (var name in new[] { MasterkeyFile, VaultConfigFile })
        {
            if (generation != CacheGeneration(vaultFolder)) return;
            if (CachedFile(vaultFolder, name) is not null) continue;
            var bytes = storage.ReadAllBytes(name);
            lock (CacheGate)
            {
                if (generation != CacheGeneration(vaultFolder)) return;
                if (CachedFile(vaultFolder, name) is null) CacheFile(vaultFolder, name, bytes);
            }
        }
    }

    /// <summary>
    /// After an unlock from the kept masterkey.cryptomator: the vault's own file is read in the background and kept when it
    /// changed (a password changed on another PC), so the next unlock takes the new password at once.
    /// </summary>
    private static void RefreshCachedSoon(string vaultFolder, string name)
    {
        var generation = CacheGeneration(vaultFolder);
        _ = Task.Run(() =>
        {
            try
            {
                using var storage = VaultStorage.Open(vaultFolder);
                storage.Forget(name);
                var latest = storage.ReadAllBytes(name);
                lock (CacheGate)
                    if (generation == CacheGeneration(vaultFolder) && CachedFile(vaultFolder, name) is { } kept && !kept.AsSpan().SequenceEqual(latest))
                        CacheFile(vaultFolder, name, latest);
            }
            catch (Exception error) { Console.Error.WriteLine($"A vault's {name} could not be looked at again: {Windows.AppLog.Describe(error)}"); }
        });
    }

    /// <summary>
    /// Changes the vault's password exactly as Cryptomator does: the current masterkey.cryptomator is first kept as a
    /// backup beside it ("masterkey.cryptomator.XXXXXXXX.bkup", the first four bytes of the file's SHA-256 in upper-case
    /// hexadecimal, as Cryptomator's <c>BackupHelper</c> names it), then a new one protecting the same key with
    /// <paramref name="newPassword"/> replaces it, and is read back and opened. If that check fails, the old file is put
    /// back. Backups already in the vault (Cryptomator's own, kept by its users to repair a damaged masterkey.cryptomator)
    /// are never deleted.
    /// </summary>
    public static void ChangePassword(string vaultFolder, byte[] rawKey, string newPassword)
    {
        using var storage = VaultStorage.Open(vaultFolder);
        storage.Forget(MasterkeyFile);
        byte[]? old = null;
        string? backup = null;
        try { old = storage.ReadAllBytes(MasterkeyFile); }
        catch (FileNotFoundException) { }
        if (old is not null)
        {
            // The backup must be there before anything is replaced.
            backup = BackupName(old);
            storage.WriteAllBytes(backup, old);
            if (!storage.ReadAllBytes(backup).AsSpan().SequenceEqual(old)) throw new IOException(Loc.T("鍵ファイルのバックアップを確認できませんでした。パスワードは変更していません。"));
        }
        var next = Encoding.UTF8.GetBytes(CheckedMasterkeyFile(rawKey, newPassword));
        lock (CacheGate) CacheGenerations[vaultFolder] = CacheGeneration(vaultFolder) + 1;
        try
        {
            storage.WriteAllBytes(MasterkeyFile, next);
            storage.Forget(MasterkeyFile);
            var written = storage.ReadAllBytes(MasterkeyFile);
            if (!MatchesKey(written, rawKey, newPassword)) throw new CryptographicException(Loc.T("鍵ファイルを確認できませんでした。"));
            // (the copy kept on this PC follows at once: the old password no longer opens it here either)
            if (storage.IsRemote) CacheFile(vaultFolder, MasterkeyFile, written);
        }
        catch (Exception error) when (error is CryptographicException or IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or HttpRequestException or OperationCanceledException)
        {
            // If the response dropped right after the new masterkey landed on Drive, treat it as succeeded (P-05).
            StorageTarget? target = null;
            var restoreOriginal = false;
            try
            {
                storage.Forget(MasterkeyFile);
                if (storage.Find(MasterkeyFile) is { } found) target = StorageTarget.Of(MasterkeyFile, found);
                var current = storage.ReadAllBytes(MasterkeyFile);
                restoreOriginal = current.AsSpan().SequenceEqual(next);
                if (MatchesKey(current, rawKey, newPassword))
                {
                    if (storage.IsRemote) CacheFile(vaultFolder, MasterkeyFile, current);
                    return;
                }
            }
            catch (CryptographicException invalid) when (invalid.InnerException is System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
            {
                restoreOriginal = true;
            }
            catch (Exception check) when (check is CryptographicException or IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException or HttpRequestException or OperationCanceledException) { }
            // The new file could not be confirmed: put the old password back.
            if (restoreOriginal && old is not null && target is not null)
            {
                try
                {
                    var write = new StorageMutation.Write(old.Length, null, output => output.WriteAsync(old).AsTask());
                    Task.Run(() => storage.MutateAsync(target, write, CancellationToken.None)).GetAwaiter().GetResult().Required(MasterkeyFile);
                }
                catch (Exception restore) when (restore is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
                {
                    // (neither the new key file nor the old one is in place: the backup holds the old one, and its name is said)
                    Console.Error.WriteLine($"masterkey.cryptomator could not be put back ({Windows.AppLog.Describe(restore)}); the backup is {Windows.AppLog.Redacted(backup)}.");
                    throw new IOException(Loc.F("新しい鍵ファイルを確認できず、元の鍵ファイルにも復元できませんでした。保管庫フォルダーの「{0}」に元の鍵ファイルが残っています。このファイルを masterkey.cryptomator に名前変更すると、元のパスワードで開けます。", backup!), error);
                }
            }
            throw;
        }
    }

    private static bool MatchesKey(byte[] masterkeyFile, byte[] rawKey, string password)
    {
        var (encKey, macKey) = CryptomatorVaultCreator.Unlock(Encoding.UTF8.GetString(masterkeyFile), password);
        try { return CryptographicOperations.FixedTimeEquals(encKey, rawKey.AsSpan(0, 32)) && CryptographicOperations.FixedTimeEquals(macKey, rawKey.AsSpan(32)); }
        finally { CryptographicOperations.ZeroMemory(encKey); CryptographicOperations.ZeroMemory(macKey); }
    }

    /// <summary>"masterkey.cryptomator.XXXXXXXX.bkup": the first four bytes of the file's SHA-256 in hexadecimal, as Cryptomator names it.</summary>
    internal static string BackupName(byte[] masterkeyFile) =>
        $"{MasterkeyFile}.{Convert.ToHexString(SHA256.HashData(masterkeyFile).AsSpan(0, 4))}.bkup";

    /// <summary>A masterkey file (Cryptomator's format) protecting <paramref name="rawKey"/> with <paramref name="password"/>, checked by opening it.</summary>
    private static string CheckedMasterkeyFile(byte[] rawKey, string password)
    {
        // (the copies of the key's two halves are wiped once the file is made)
        var (encPart, macPart) = (rawKey[..32], rawKey[32..]);
        string json;
        try { json = CryptomatorVaultCreator.MasterkeyFile(password, encPart, macPart, RandomNumberGenerator.GetBytes(8)); }
        finally
        {
            CryptographicOperations.ZeroMemory(encPart);
            CryptographicOperations.ZeroMemory(macPart);
        }
        var (encKey, macKey) = CryptomatorVaultCreator.Unlock(json, password);
        var same = CryptographicOperations.FixedTimeEquals(encKey, rawKey.AsSpan(0, 32)) && CryptographicOperations.FixedTimeEquals(macKey, rawKey.AsSpan(32));
        CryptographicOperations.ZeroMemory(encKey);
        CryptographicOperations.ZeroMemory(macKey);
        if (!same) throw new CryptographicException(Loc.T("鍵ファイルを確認できませんでした。"));
        return json;
    }

    // ---------------------------------------------------------------- the recovery key

    /// <summary>The vault's recovery key ("XXXX-XXXX-…", <see cref="Crypto.RecoveryKey"/>): the same every time, nothing written.</summary>
    public static string RecoveryKey(byte[] rawKey) => Crypto.RecoveryKey.Encode(rawKey);

    /// <summary>
    /// The vault key from a recovery key as typed; a mistyped one throws <see cref="CryptographicException"/>. Whether
    /// the key is this vault's is the caller's to check (the recovery key carries only a check of itself).
    /// </summary>
    public static byte[] KeyFromRecoveryKey(string typed) => Crypto.RecoveryKey.Decode(typed);

    // ---------------------------------------------------------------- this PC

    /// <summary>
    /// The tests keep their keys in files of a folder of their own, never in this PC's Credential Manager: this folder
    /// for the test that sets it (<see cref="RememberedFolderForTesting"/>), else the one of all tests
    /// (<see cref="AllTestsRememberedFolder"/>). CryptDrive itself keeps the keys in Windows' Credential Manager only.
    /// </summary>
    internal static string? RememberedFolder => RememberedFolderForTesting.Value ?? AllTestsRememberedFolder;

    /// <summary>For the tests: another folder for the keys, for the test that sets it only (it never touches this PC's keys).</summary>
    internal static readonly AsyncLocal<string?> RememberedFolderForTesting = new();

    /// <summary>For the tests: the folder of every test that sets none of its own (set once when the tests start).</summary>
    internal static string? AllTestsRememberedFolder;

    /// <summary>
    /// "CryptDrive: &lt;vault's name&gt;": the name of a vault's key in Windows' Credential Manager ("Windows 資格情報"),
    /// so its user sees which vault each one is. Which vault a key is is told by opening it: it is protected with DPAPI
    /// with the vault's id as its entropy, so it opens for that vault only (a renamed vault, or two of the same name,
    /// never mix up their keys).
    /// </summary>
    public const string CredentialPrefix = "CryptDrive: ";

    /// <summary>"CryptDrive:Vault:&lt;vault id&gt;": how earlier versions named a vault's key (renamed when it is next used).</summary>
    public const string LegacyCredentialPrefix = "CryptDrive:Vault:";

    /// <summary>Whether a credential is one of CryptDrive's vault keys (only these are ever read, renamed or deleted).</summary>
    internal static bool IsVaultCredential(string target) =>
        target.StartsWith(CredentialPrefix, StringComparison.Ordinal) || target.StartsWith(LegacyCredentialPrefix, StringComparison.Ordinal);

    /// <summary>Where the keys of automatic unlocking are kept: Windows' Credential Manager (a store of the test's own in the tests).</summary>
    internal interface ICredentialStore
    {
        /// <summary>CryptDrive's vault keys (<see cref="IsVaultCredential"/>), each with what it holds.</summary>
        IReadOnlyList<(string Target, byte[] Secret)> List();
        void Write(string target, byte[] secret, string userName, string comment);
        bool Delete(string target);
    }

    private sealed class WindowsCredentialStore : ICredentialStore
    {
        public static readonly WindowsCredentialStore Instance = new();
        public IReadOnlyList<(string Target, byte[] Secret)> List() =>
            WindowsCredentials.Entries("CryptDrive*").Where(entry => IsVaultCredential(entry.Target)).ToList();
        public void Write(string target, byte[] secret, string userName, string comment) => WindowsCredentials.Write(target, secret, userName, comment);
        public bool Delete(string target) => WindowsCredentials.Delete(target);
    }

    /// <summary>For the tests: a Credential Manager of the test's own (used before <see cref="RememberedFolder"/>).</summary>
    internal static readonly AsyncLocal<ICredentialStore?> CredentialStoreForTesting = new();

    /// <summary>The Credential Manager the keys are in; null when the tests keep them in files (<see cref="RememberedFolder"/>).</summary>
    private static ICredentialStore? Credentials => CredentialStoreForTesting.Value ?? (RememberedFolder is null ? WindowsCredentialStore.Instance : null);

    private static string TestPath(string folder, string vaultId) => Path.Combine(folder, vaultId + ".key");

    /// <summary>One change of the Credential Manager at a time (a key renamed in the background never comes back after it is deleted).</summary>
    private static readonly object CredentialGate = new();

    private static byte[] Entropy(string vaultId) => Encoding.UTF8.GetBytes(vaultId);

    /// <summary>
    /// The vault's keys in the Credential Manager (normally one; an earlier version's name too, until it is renamed), and
    /// the names the other vaults' keys have.
    /// </summary>
    private static (List<(string Target, byte[] Secret)> Mine, List<string> Others) Entries(ICredentialStore store, string vaultId)
    {
        var mine = new List<(string, byte[])>();
        var others = new List<string>();
        foreach (var (target, secret) in store.List())
        {
            if (OpensFor(secret, vaultId) || target.Equals(LegacyCredentialPrefix + vaultId, StringComparison.OrdinalIgnoreCase)) mine.Add((target, secret));
            else others.Add(target);
        }
        return (mine, others);
    }

    private static bool OpensFor(byte[] secret, string vaultId)
    {
        try
        {
            CryptographicOperations.ZeroMemory(DataProtection.Unprotect(secret, Entropy(vaultId)));
            return true;
        }
        catch (CryptographicException) { return false; }
    }

    /// <summary>
    /// The name a vault's key gets: "CryptDrive: &lt;name&gt;", or with the start of its id after it when another
    /// vault's key has that name already ("CryptDrive: 仕事 (a1b2c3)"). Should that name be taken too (another vault named
    /// "仕事 (a1b2c3)"), a number follows ("CryptDrive: 仕事 (a1b2c3) 2", 3, …) until a name is free: another entry is
    /// never overwritten. Credential names are compared ignoring case, as Windows does.
    /// </summary>
    internal static string CredentialTarget(string vaultId, string vaultName, IEnumerable<string> others)
    {
        var name = string.IsNullOrWhiteSpace(vaultName) ? vaultId : vaultName.Trim();
        var plain = CredentialPrefix + name;
        var taken = others.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!taken.Contains(plain)) return plain;
        var suffixed = $"{plain} ({vaultId[..Math.Min(6, vaultId.Length)]})";
        if (!taken.Contains(suffixed)) return suffixed;
        for (var number = 2; ; number++)
            if (!taken.Contains($"{suffixed} {number}")) return $"{suffixed} {number}";
    }

    private static IOException WriteFailed(System.ComponentModel.Win32Exception error) =>
        new(Loc.F("Windows の資格情報マネージャーに保存できませんでした：{0}", error.Message), error);

    /// <summary>
    /// Keeps the vault key on this PC, so it unlocks without asking again: protected with DPAPI for this Windows user,
    /// then kept in Windows' Credential Manager as "CryptDrive: &lt;vault's name&gt;" (for this user, on this PC only),
    /// where the user can see and delete it. A key kept before under another name (an earlier version's
    /// "CryptDrive:Vault:&lt;id&gt;", or the vault's former name) is replaced.
    /// </summary>
    public static void Remember(string vaultId, byte[] rawKey, string? vaultName = null)
    {
        var protectedKey = DataProtection.Protect(rawKey, Entropy(vaultId));
        if (Credentials is not { } store)
        {
            var folder = RememberedFolder!;
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(TestPath(folder, vaultId), protectedKey);
            return;
        }
        try
        {
            lock (CredentialGate)
            {
                var (mine, others) = Entries(store, vaultId);
                // (no name given: the name it has keeps)
                var target = vaultName is null && mine.FirstOrDefault(entry => entry.Target.StartsWith(CredentialPrefix, StringComparison.Ordinal)).Target is { } kept
                    ? kept
                    : CredentialTarget(vaultId, vaultName ?? vaultId, others);
                Store(store, target, protectedKey, vaultName);
                foreach (var (old, _) in mine.Where(entry => !entry.Target.Equals(target, StringComparison.OrdinalIgnoreCase))) store.Delete(old);
            }
        }
        catch (System.ComponentModel.Win32Exception error) { throw WriteFailed(error); }
    }

    private static void Store(ICredentialStore store, string target, byte[] protectedKey, string? vaultName) =>
        store.Write(target, protectedKey, string.IsNullOrWhiteSpace(vaultName) ? "CryptDrive" : vaultName.Trim(),
            Loc.T("CryptDrive 自動解錠キー（削除すると次回パスワード入力が必要になります）"));

    /// <summary>
    /// Gives the vault's key kept on this PC (if any) the vault's name in the Credential Manager: after the vault is
    /// renamed, and for a key an earlier version kept as "CryptDrive:Vault:&lt;id&gt;". Nothing changes when it has it.
    /// </summary>
    public static void Rename(string vaultId, string vaultName)
    {
        if (Credentials is not { } store) return;
        try
        {
            lock (CredentialGate)
            {
                var (mine, others) = Entries(store, vaultId);
                if (mine.Count == 0) return;
                var target = CredentialTarget(vaultId, vaultName, others);
                if (mine.Count == 1 && mine[0].Target == target) return;
                // (what it holds is protected for this vault already: it is moved as it is)
                var keep = mine.FirstOrDefault(entry => OpensFor(entry.Secret, vaultId));
                if (keep.Target is null) return;
                Store(store, target, keep.Secret, vaultName);
                foreach (var (old, _) in mine.Where(entry => !entry.Target.Equals(target, StringComparison.OrdinalIgnoreCase))) store.Delete(old);
            }
        }
        catch (System.ComponentModel.Win32Exception error) { throw WriteFailed(error); }
    }

    public static byte[]? Remembered(string vaultId)
    {
        if (Credentials is not { } store)
        {
            var folder = RememberedFolder!;
            var stored = File.Exists(TestPath(folder, vaultId)) ? File.ReadAllBytes(TestPath(folder, vaultId)) : null;
            if (stored is null) return null;
            try { return DataProtection.Unprotect(stored, Entropy(vaultId)); }
            catch (CryptographicException) { return null; }
        }
        try
        {
            foreach (var (_, secret) in Entries(store, vaultId).Mine)
            {
                try { return DataProtection.Unprotect(secret, Entropy(vaultId)); }
                catch (CryptographicException) { }
            }
        }
        catch (System.ComponentModel.Win32Exception error) { Console.Error.WriteLine($"{Windows.AppLog.Redacted(vaultId)}: the Credential Manager could not be read: {Windows.AppLog.Describe(error)}"); }
        return null;
    }

    /// <summary>Deletes the key this PC keeps for the vault (in the Credential Manager, under whatever name).</summary>
    public static void Forget(string vaultId)
    {
        if (Credentials is not { } store)
        {
            var folder = RememberedFolder!;
            if (File.Exists(TestPath(folder, vaultId))) File.Delete(TestPath(folder, vaultId));
            return;
        }
        try
        {
            lock (CredentialGate)
                foreach (var (target, _) in Entries(store, vaultId).Mine) store.Delete(target);
        }
        catch (System.ComponentModel.Win32Exception error) { throw new IOException(Loc.F("Windows の資格情報マネージャーから削除できませんでした：{0}", error.Message), error); }
    }

    /// <summary>
    /// Deletes every key this PC remembers (of every vault, listed or not: every "CryptDrive: …" and earlier version's
    /// "CryptDrive:Vault:…" in the Credential Manager; nothing else). Throws the last error when one could not be
    /// deleted, after trying all of them.
    /// </summary>
    public static void ForgetAll()
    {
        if (Credentials is not { } store)
        {
            var folder = RememberedFolder!;
            if (Directory.Exists(folder))
                foreach (var file in Directory.EnumerateFiles(folder, "*.key").ToList()) File.Delete(file);
            return;
        }
        Exception? problem = null;
        try
        {
            lock (CredentialGate)
                foreach (var (target, _) in store.List().Where(entry => IsVaultCredential(entry.Target)))
                {
                    try { store.Delete(target); }
                    catch (System.ComponentModel.Win32Exception error) { problem = new IOException(error.Message, error); }
                }
        }
        catch (System.ComponentModel.Win32Exception error) { problem = new IOException(error.Message, error); }
        if (problem is not null) throw problem;
    }

    /// <summary>Whether this PC keeps a key for the vault.</summary>
    public static bool IsRemembered(string vaultId)
    {
        if (Credentials is not { } store) return File.Exists(TestPath(RememberedFolder!, vaultId));
        try { return Entries(store, vaultId).Mine.Count > 0; }
        catch (System.ComponentModel.Win32Exception error)
        {
            Console.Error.WriteLine($"{Windows.AppLog.Redacted(vaultId)}: the Credential Manager could not be read: {Windows.AppLog.Describe(error)}");
            return false;
        }
    }
}
