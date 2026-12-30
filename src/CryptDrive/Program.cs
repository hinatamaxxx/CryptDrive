using CryptDrive.Vault;
using CryptDrive.Windows;

// Enforce Per-Monitor V2 DPI awareness as early as possible (fallback alongside app.manifest so 200%-300% 4K displays stay crisp).
_ = Program.SetProcessDpiAwarenessContext((nint)(-4));

// Cloud placeholders are seen as they are by this process, connected to their sync root or not (H-1, 2026-12-05): with
// Windows' default, a vault's kept files looked like plain files once its provider had disconnected and no other vault
// was connected, and the lock's note of them came out empty (PlaceholderCompatibility).
PlaceholderCompatibility.ExposeForProcess();

// Paths named on the command line are made full against the folder the command was started in, then the current folder
// becomes CryptDrive's own (sec-opus 4.1, N1): nothing is ever looked for in a folder another user may write to (a
// program started by a bare name, a library loaded later). Windows' own programs are started by their full path too
// (Windows.SystemPrograms).
args = Program.ApplyDevLaunchFlags(args, MsixPackage.HasStoreIdentity, AppUpdater.IsStoreBuild);
args = WithFullPaths(args);
Program.ApplySandboxDirectory(Environment.GetEnvironmentVariable(Program.SandboxDirVariable), MsixPackage.HasStoreIdentity, AppUpdater.IsStoreBuild);
try { Environment.CurrentDirectory = AppContext.BaseDirectory; }
catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Could not change the current folder: {AppLog.Describe(error)}"); }

if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
{
    Console.Error.WriteLine("CryptDrive requires Windows 11 (build 22000) or newer.");
    return 2;
}

// The language chosen in "全般" (Windows' display language unless one was chosen), for the windows and the commands alike.
try { Loc.UseLanguage(CryptDrive.Upload.AppSettings.Load().Language); }
catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { Loc.UseLanguage(""); }

try
{
    // A "cryptdrive:" link (the Google sign-in's page in the browser: cryptdrive://auth-complete): the running CryptDrive
    // brings its window to the front (started here when none runs). Nothing of the link is acted on but that (UriProtocol).
    if (args.Length > 0 && UriProtocol.IsLink(args[0]))
    {
        AppLog.Start();
        // (started by the browser, this one may come forward: the running one is let to, as it brings its window up)
        UriProtocol.LetRunningComeForward();
        var linkRequest = UriProtocol.RequestFor(args[0]);
        if (TrayApplication.TryActivateRunningForLink(linkRequest)) return 0;
        return TrayApplication.Run(TrayStartMode.Hidden, RunVaultBridgeAsync, linkRequest);
    }
    if (args.Length == 0 || args[0] is "gui" or "tray" or "add-vault" or "settings" or "explore")
    {
        AppLog.Start();
        if (!TrayApplication.IsSandboxMode) DokanUsbDriveProvider.CleanupStaleDriveIcons();
        // "cryptdrive:" links (the Google sign-in's page) come back to this CryptDrive.exe: registered for this Windows
        // user when it is not yet, or points elsewhere (not in the Store's package, whose manifest declares it).
        UriProtocol.Register();
    }
    if (args.Length == 0 || args[0] is "gui" or "tray")
    {
        // Store MSIX primary app activation (uap10:Parameters="gui", or 0-arg non-sign-in fallback): opens CryptDrive's main/settings window.
        // Store startup task at sign-in stays hidden in the tray; standalone unpackaged exe double-click retains TrayStartMode.Open.
        var mode = Program.ResolveStartMode(args, MsixPackage.IsStorePackage, PackageStartupTask.LaunchedAtSignIn);
        return TrayApplication.Run(mode, RunVaultBridgeAsync);
    }
    if (args[0] is "add-vault" or "settings" or "explore")
    {
        // (paths named on the command line are full already, see WithFullPaths: the running CryptDrive has its own current folder)
        return TrayApplication.Run(TrayStartMode.Hidden, RunVaultBridgeAsync, args);
    }
    // Commands answer in UTF-8 (vault names, messages), whatever code page the calling shell uses.
    // (Written to the standard handles directly: a window app has no console whose code page could be set.)
    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
    Console.SetError(new StreamWriter(Console.OpenStandardError(), new System.Text.UTF8Encoding(false)) { AutoFlush = true });
    return await Program.RunCliAsync(args);
}
catch (Exception error)
{
    // A command's own refusal is said plainly; anything else with where it happened.
    Console.Error.WriteLine(error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException ? error.Message : error);
    return 1;
}

/// <summary>
/// Shows one vault in Explorer, decrypted by CryptDrive with the key unlocked in this session (see NativeUnlock):
/// it waits until the vault is unlocked and its cloud folder is reachable, and closes when it is locked.
/// </summary>
static async Task RunVaultBridgeAsync(CryptDrive.Upload.VaultProfile vault, bool virtualUsb, CancellationToken stop, Action<CloudFilesProvider?> changed)
{
    // Exclusive mount mode: TrayApplication is the sole authority deciding virtualUsb vs. deferred Explorer Sync.
    var cliMode = vault.CliMode;
    var usbWanted = !cliMode && virtualUsb;
    var explorer = !cliMode && !usbWanted && vault.ExplorerSync && vault.SyncFolder.Length > 0;
    var syncRoot = explorer ? Path.GetFullPath(vault.SyncFolder) : "";
    using var wake = new SemaphoreSlim(0);
    // (an event raised from a snapshot of its handlers can still reach this one after the bridge ended: neon M-06)
    Action<string> onChange = id =>
    {
        if (id != vault.Id) return;
        try { wake.Release(); }
        catch (ObjectDisposedException) { }
    };
    CryptDrive.Upload.NativeUnlock.Changed += onChange;
    // A Google account signed in, signed in again or out: the bridge looks again at once (no 30 seconds' wait, E-6).
    Action<CryptDrive.Google.GoogleAccountChange> onAccount = _ =>
    {
        try { wake.Release(); }
        catch (ObjectDisposedException) { }
    };
    CryptDrive.Google.GoogleAccounts.Changed += onAccount;
    // Whether the vault's folder was shown (unlocked) in this run and has not been hidden since, and whether every
    // provider this run started was confirmed disconnected (Fable V-1: only then is the folder hidden on the way out).
    var shownSinceHidden = false;
    var tornDown = true;
    byte[]? key = null;
    try
    {
        if ((usbWanted || cliMode) && vault.SyncFolder.Length > 0)
        {
            var formerSyncRoot = Path.GetFullPath(vault.SyncFolder);
            if (ShellSyncRootRegistration.IsRegistered(formerSyncRoot))
            {
                try { await Task.Run(() => LockedExplorerFolder.HideWhileLocked(formerSyncRoot, vault.Name, vault.Id)); }
                catch (Exception error) { Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: could not hide former Explorer sync root: {AppLog.Describe(error)}"); }
            }
        }
        if (cliMode) return;
        Console.WriteLine($"Waiting for {AppLog.Redacted(vault.Id)} to be unlocked.");
        // Whether the vault's Explorer folder was taken out of Explorer for this time locked (at start too: a registration
        // left by an earlier run, or by one that ended abruptly, does not stay in the navigation pane while locked).
        var hidden = false;
        while (!stop.IsCancellationRequested)
        {
            key = CryptDrive.Upload.NativeUnlock.Key(vault);
            // (a vault in Google Drive is used only while its own account is signed in: never prepared, shown in the
            // navigation pane or connected meanwhile, E-6; another account's sign-in is never used for it, 案A)
            var session = AccountSession(vault);
            // (post-audit P0-2a: the account's admission is taken now, before anything is prepared, and the bridge goes on
            // only while it holds; one that ends while it is taken is the account not being there)
            CryptDrive.Google.GoogleAccountSession.Admission? admission = null;
            if (session is not null)
            {
                try { admission = session.CaptureAdmission(); }
                catch (CryptDrive.Google.GoogleSignInRequiredException) { session = null; }
            }
            var accountReady = !VaultStorage.IsGoogleDrive(vault.EncryptedFolder) || session is not null;
            if ((key is null || !accountReady) && explorer && !hidden)
            {
                if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                hidden = true;
                shownSinceHidden = false;
                await Task.Run(() => LockedExplorerFolder.HideWhileLocked(syncRoot, vault.Name, vault.Id));
                continue;
            }
            // (the folder may have been removed while locked, with nothing of this PC left in it: it is made again, unless
            // its drive is not there yet)
            var isCloudDrive = VaultStorage.IsGoogleDrive(vault.EncryptedFolder) && session is not null && !VaultStorage.IsRegistered(vault.EncryptedFolder);
            var ready = key is not null && accountReady && (!explorer || LockedExplorerFolder.PrepareForUnlock(syncRoot));
            if (ready)
            {
                if (isCloudDrive)
                {
                    using var unlockProbeCts = CancellationTokenSource.CreateLinkedTokenSource(stop, admission?.Ended ?? CancellationToken.None);
                    unlockProbeCts.CancelAfter(TimeSpan.FromSeconds(10));
                    Action<string> cancelUnlockProbeIfLocked = _ =>
                    {
                        if (!CryptDrive.Upload.NativeUnlock.HasKeyInMemory(vault))
                        {
                            try { unlockProbeCts.Cancel(); } catch (ObjectDisposedException) { }
                        }
                    };
                    CryptDrive.Upload.NativeUnlock.Changed += cancelUnlockProbeIfLocked;
                    try
                    {
                        cancelUnlockProbeIfLocked(vault.Id);
                        var presence = await CryptDrive.Upload.VaultCloudStatus.ProbeAndRecordAsync(vault, session!, unlockProbeCts.Token);
                        ready = presence == CryptDrive.Upload.VaultCloudPresence.Available;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                    catch (OperationCanceledException) when (unlockProbeCts.IsCancellationRequested)
                    {
                        ready = false;
                    }
                    finally
                    {
                        CryptDrive.Upload.NativeUnlock.Changed -= cancelUnlockProbeIfLocked;
                    }
                }
                else
                {
                    ready = await Task.Run(() => Reachable(vault.EncryptedFolder, session));
                }
                if (ready && (!CryptDrive.Upload.NativeUnlock.HasKeyInMemory(vault) || (admission is { } adm && adm.Ended.IsCancellationRequested)))
                    ready = false;
            }
            else if (key is null && isCloudDrive && CryptDrive.Upload.VaultCloudStatus.For(vault, CryptDrive.Upload.VaultCloudStatus.AccountScope(session))
                is CryptDrive.Upload.VaultCloudPresence.InTrash or CryptDrive.Upload.VaultCloudPresence.Missing)
            {
                using var lockedProbeCts = CancellationTokenSource.CreateLinkedTokenSource(stop, admission?.Ended ?? CancellationToken.None);
                lockedProbeCts.CancelAfter(TimeSpan.FromSeconds(10));
                Action<string> cancelLockedProbeIfUnlocked = _ =>
                {
                    if (CryptDrive.Upload.NativeUnlock.HasKeyInMemory(vault))
                    {
                        try { lockedProbeCts.Cancel(); } catch (ObjectDisposedException) { }
                    }
                };
                CryptDrive.Upload.NativeUnlock.Changed += cancelLockedProbeIfUnlocked;
                try
                {
                    cancelLockedProbeIfUnlocked(vault.Id);
                    await CryptDrive.Upload.VaultCloudStatus.ProbeAndRecordAsync(vault, session!, lockedProbeCts.Token);
                }
                catch (OperationCanceledException) when (lockedProbeCts.IsCancellationRequested)
                {
                    if (stop.IsCancellationRequested) break;
                    if (CryptDrive.Upload.NativeUnlock.HasKeyInMemory(vault)) continue;
                }
                finally
                {
                    CryptDrive.Upload.NativeUnlock.Changed -= cancelLockedProbeIfUnlocked;
                }
            }
            if (!ready || key is null)
            {
                if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                // A vault in Google Drive is asked for over the network: less often.
                try { await wake.WaitAsync(VaultStorage.IsGoogleDrive(vault.EncryptedFolder) ? TimeSpan.FromSeconds(30) : TimeSpan.FromSeconds(5), stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                if (vault.UsbDriveMount) _ = DokanUsbDriveProvider.IsDriverInstalled;
                continue;
            }
            // Unlocked: locked again later (or the key proves wrong below), the folder leaves Explorer again.
            hidden = false;
            shownSinceHidden = explorer;
            if (CryptDrive.Upload.NativeUnlock.IsWrong(vault, key))
            {
                System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                // A key remembered while the cloud drive was not ready is checked now that the vault can be read.
                Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the key remembered on this PC does not open this vault; locking it.");
                CryptDrive.Upload.NativeUnlock.Lock(vault, forgetRemembered: true);
                continue;
            }
            // (the account's admission ends the preparation and the recovery too: post-audit P0-2a)
            using var unlocked = CancellationTokenSource.CreateLinkedTokenSource(stop, admission?.Ended ?? CancellationToken.None);
            // Closed (its keys wiped) only after Explorer's folder has stopped.
            NativeVaultBackend? backend = null;
            var failed = false;
            try
            {
                // (the storage opened with the very session admitted above, explicitly: post-audit P0-1b)
                IVaultStorage? storage = null;
                try
                {
                    storage = session is not null ? VaultStorage.Open(vault.EncryptedFolder, session) : VaultStorage.Open(vault.EncryptedFolder);
                    backend = new NativeVaultBackend(new NativeVault(storage, key));
                }
                catch
                {
                    storage?.Dispose();
                    throw;
                }
                finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
                CloudFilesProvider? provider = null;
                if (explorer)
                {
                    provider = new CloudFilesProvider(syncRoot, backend)
                    {
                        DisplayName = vault.Name, LocalOnlyFolders = CryptDrive.Upload.VaultCatalog.LocalOnlyFolders(vault),
                        // (what is done in the folder shows in the notification area's "最近のアクティビティ")
                        VaultId = vault.Id, Activity = CryptDrive.Upload.ActivityLog.Shared
                    };
                }
                DokanUsbDriveProvider? usbProvider = null;
                if (usbWanted)
                {
                    Func<CancellationToken, Task<(long Total, long Free)?>>? quotaProvider = session is null
                        ? null
                        : async ct =>
                        {
                            var (_, limit, usage) = await session.Api.AboutAsync(ct).ConfigureAwait(false);
                            if (limit is not > 0) return null;
                            return (limit.Value, Math.Max(0L, limit.Value - usage));
                        };
                    usbProvider = new DokanUsbDriveProvider(backend, vault.Id, vault.Name, vault.UsbDriveLetter, quotaProvider, allowOtherSessions: vault.UsbAllowOtherSessions);
                }
                // Whether the bridge is still this account's admitted one (always, outside Google Drive).
                bool Admitted() => session is null || admission is { } admitted && session.TryAdmit(admitted, () => true, out _);
                bool StillWanted() => CryptDrive.Upload.NativeUnlock.HasKeyInMemory(vault) && SameAccount(vault, session);
                try
                {
                    // Looked at again right before Windows is told about the folder (opus M-9, run-5-opus N2): the vault
                    // locked, or taken off the list (its folder about to be emptied), while it was being opened; and its
                    // account's admission checked before the start, right before the connection, and as it is published
                    // (post-audit P0-2a: a sign-out begun meanwhile never sees it published).
                    var current = provider is null
                        ? !stop.IsCancellationRequested && StillWanted() && Admitted()
                        : TrayApplication.StartBridgeIfCurrent(session, admission, stop, StillWanted,
                            () => provider.Start(canConnect: session is null ? null : Admitted),
                            () => changed(provider));
                    if (provider is not null && current) Console.WriteLine($"{AppLog.Redacted(vault.Id)} is shown in Explorer.");
                    if (current && usbProvider is not null)
                    {
                        try
                        {
                            if (!TrayApplication.StartBridgeIfCurrent(session, admission, stop, StillWanted, usbProvider.Start, () => { }))
                                current = false;
                        }
                        catch (Exception error) when (!stop.IsCancellationRequested)
                        {
                            Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: virtual USB drive mount failed: {AppLog.Describe(error)}");
                            await usbProvider.StopAsync();
                            usbProvider = null;
                            if (!explorer) throw;
                        }
                    }
                    // (a sign-in Google no longer accepts disconnects the folder too: it waits, as at start, for one, fable #13)
                    // (its own account signed out, needing a sign-in again, or another session since: disconnected, Sol P0-2;
                    //  except a mounted virtual USB drive holding unsent RAM saves on NeedsReauth, retained so re-sign-in flushes them)
                    bool RetainedForPendingReauth() => usbProvider is not null && TrayApplication.ShouldRetainUsbOnNeedsReauth(vault, session);
                    var nextPresenceCheck = Environment.TickCount64 + 30_000L;
                    while (current && !stop.IsCancellationRequested &&
                           Program.ShouldKeepBridgeMounted(vault, session, Admitted(), usbProvider is not null) &&
                           (VaultStorage.IsGoogleDrive(vault.EncryptedFolder) || Directory.Exists(vault.EncryptedFolder)) &&
                           (!explorer || Directory.Exists(syncRoot)))
                    {
                        if (usbProvider is not null && !usbProvider.IsFileSystemRunning)
                        {
                            Console.WriteLine($"{AppLog.Redacted(vault.Id)}: virtual USB drive was unmounted externally; cleaning up before remount.");
                            failed = true;
                            break;
                        }
                        try { await wake.WaitAsync(TimeSpan.FromSeconds(2), stop); }
                        catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                        if (vault.UsbDriveMount) _ = DokanUsbDriveProvider.IsDriverInstalled;

                        if (usbProvider is not null && session is not null && !Admitted() && SameAccount(vault, session))
                        {
                            try
                            {
                                admission = session.CaptureAdmission();
                                await DokanUsbDriveProvider.FlushPendingSavesForAsync(vault.Id, stop);
                            }
                            catch (CryptDrive.Google.GoogleSignInRequiredException) { }
                            catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
                            catch (Exception flushErr) { Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: virtual USB flush after re-auth deferred: {AppLog.Describe(flushErr)}"); }
                        }

                        if (!Program.ShouldKeepBridgeMounted(vault, session, Admitted(), usbProvider is not null))
                            break;
                        if (usbProvider is not null && !usbProvider.IsFileSystemRunning)
                        {
                            Console.WriteLine($"{AppLog.Redacted(vault.Id)}: virtual USB drive was unmounted externally; cleaning up before remount.");
                            failed = true;
                            break;
                        }

                        if (isCloudDrive && !RetainedForPendingReauth() && Environment.TickCount64 >= nextPresenceCheck)
                        {
                            nextPresenceCheck = Environment.TickCount64 + 30_000L;
                            using var probeCts = CancellationTokenSource.CreateLinkedTokenSource(unlocked.Token);
                            probeCts.CancelAfter(TimeSpan.FromSeconds(10));
                            Action<string> cancelProbeIfLocked = _ =>
                            {
                                if (!CryptDrive.Upload.NativeUnlock.IsUnlocked(vault))
                                {
                                    try { probeCts.Cancel(); } catch (ObjectDisposedException) { }
                                }
                            };
                            CryptDrive.Upload.NativeUnlock.Changed += cancelProbeIfLocked;
                            try
                            {
                                cancelProbeIfLocked(vault.Id);
                                var livePresence = await CryptDrive.Upload.VaultCloudStatus.ProbeFolderAndRecordAsync(vault, session!, probeCts.Token);
                                if (livePresence is CryptDrive.Upload.VaultCloudPresence.InTrash or CryptDrive.Upload.VaultCloudPresence.Missing)
                                    break;
                            }
                            catch (OperationCanceledException) when (probeCts.IsCancellationRequested)
                            {
                                if (!CryptDrive.Upload.NativeUnlock.IsUnlocked(vault) || unlocked.Token.IsCancellationRequested) break;
                            }
                            finally
                            {
                                CryptDrive.Upload.NativeUnlock.Changed -= cancelProbeIfLocked;
                            }
                        }
                    }
                }
                finally
                {
                    if (usbProvider is not null)
                    {
                        try { await usbProvider.StopAsync(); }
                        catch (Exception error)
                        {
                            tornDown = false;
                            var pendingUsb = usbProvider;
                            var pendingCloud = provider;
                            var pendingBackend = backend;
                            Func<Task> retryTeardown = async () =>
                            {
                                try { await pendingUsb.StopAsync().ConfigureAwait(false); }
                                catch (BridgeTeardownException) { throw; }
                                catch (Exception retryError) { throw new BridgeTeardownException($"{AppLog.Redacted(vault.Id)}: virtual USB drive could not be unmounted.", retryError); }
                                if (pendingCloud is not null)
                                {
                                    try { await pendingCloud.StopBridgeAsync().ConfigureAwait(false); }
                                    catch (BridgeTeardownException) { throw; }
                                    catch (Exception retryError) { throw new BridgeTeardownException($"{AppLog.Redacted(vault.Id)}: the provider could not be stopped.", retryError); }
                                }
                                if (pendingBackend is not null) await pendingBackend.DisposeAsync().ConfigureAwait(false);
                            };
                            throw error is BridgeTeardownException bte
                                ? new BridgeTeardownException(bte.Message, bte.InnerException ?? bte, retryTeardown)
                                : new BridgeTeardownException($"{AppLog.Redacted(vault.Id)}: virtual USB drive could not be unmounted.", error, retryTeardown);
                        }
                    }
                    // Disconnected from Windows (tried again until it is confirmed) and every worker drained before the vault
                    // behind it is closed; a teardown that cannot be confirmed keeps the bridge unsettled (post-audit P0-2a).
                    if (provider is not null)
                    {
                        try { await provider.StopBridgeAsync(); }
                        catch (Exception error)
                        {
                            tornDown = false;
                            var pendingCloud = provider;
                            var pendingBackend = backend;
                            var hideOnDone = TrayApplication.LeavesExplorerWhenStopped(vault, shownSinceHidden, virtualUsb: usbWanted);
                            Func<Task> retryTeardown = async () =>
                            {
                                try { await pendingCloud.StopBridgeAsync().ConfigureAwait(false); }
                                catch (BridgeTeardownException) { throw; }
                                catch (Exception retryError) { throw new BridgeTeardownException($"{AppLog.Redacted(vault.Id)}: the provider could not be stopped.", retryError); }
                                if (pendingBackend is not null) await pendingBackend.DisposeAsync().ConfigureAwait(false);
                                if (hideOnDone)
                                {
                                    try { await Task.Run(() => LockedExplorerFolder.HideWhileLocked(syncRoot, vault.Name, vault.Id)).ConfigureAwait(false); }
                                    catch (Exception hideError) { Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the folder could not be taken out of Explorer: {AppLog.Describe(hideError)}"); }
                                }
                            };
                            throw error is BridgeTeardownException bte
                                ? new BridgeTeardownException(bte.Message, bte.InnerException ?? bte, retryTeardown)
                                : new BridgeTeardownException($"{AppLog.Redacted(vault.Id)}: the provider could not be stopped.", error, retryTeardown);
                        }
                    }
                }
                await unlocked.CancelAsync();
            }
            catch (Exception error) when (!stop.IsCancellationRequested && error is not BridgeTeardownException)
            {
                Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)} unavailable: {AppLog.Describe(error)}");
                failed = true;
            }
            finally
            {
                await unlocked.CancelAsync();
                if (tornDown && backend is not null) await backend.DisposeAsync();
                changed(null);
            }
            if (failed)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(10), stop); }
                catch (OperationCanceledException) when (stop.IsCancellationRequested) { break; }
            }
        }
    }
    finally
    {
        if (key is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        // Fable V-1: stopped while its vault is no longer to be shown (locked, or its account signed out: a sign-out stops
        // the bridge the moment it begins, before the loop above could look again), its folder leaves Explorer as a locked
        // vault's, its cloud-only placeholders removed (no list of the vault's names is left in it). Only once every
        // provider of this run was confirmed disconnected (a teardown not confirmed leaves the folder as it is).
        if (tornDown && TrayApplication.LeavesExplorerWhenStopped(vault, shownSinceHidden, virtualUsb: usbWanted))
        {
            try { await Task.Run(() => LockedExplorerFolder.HideWhileLocked(syncRoot, vault.Name, vault.Id)); }
            catch (Exception error) { Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the folder could not be taken out of Explorer: {AppLog.Describe(error)}"); }
        }
        CryptDrive.Upload.NativeUnlock.Changed -= onChange;
        CryptDrive.Google.GoogleAccounts.Changed -= onAccount;
    }
}

/// <summary>
/// The signed-in session of a vault's own Google account (null: not Google Drive, or its account is not signed in),
/// resolved with the account the settings saved last record for the vault, not the profile the bridge started with
/// (Fable V-2: a vault of an earlier version recorded meanwhile keeps its account when another one is added).
/// </summary>
static CryptDrive.Google.GoogleAccountSession? AccountSession(CryptDrive.Upload.VaultProfile vault) =>
    CryptDrive.Upload.VaultAccounts.BridgeSession(vault);

/// <summary>Whether the vault is still reached with the very session it was connected with (always, outside Google Drive).</summary>
static bool SameAccount(CryptDrive.Upload.VaultProfile vault, CryptDrive.Google.GoogleAccountSession? session) =>
    !VaultStorage.IsGoogleDrive(vault.EncryptedFolder) || session is not null && ReferenceEquals(AccountSession(vault), session);

/// <summary>
/// The command line with the paths it names made full, against the folder the command was started in (before the current
/// folder becomes CryptDrive's own): "add-mirror &lt;folder&gt;", "settings &lt;vault folder&gt;" and
/// "register-google &lt;client JSON&gt;". Everything else is as given.
/// </summary>
static string[] WithFullPaths(string[] args)
{
#if !STORE_BUILD
    if (args.Length >= 3 && args[0].Equals("--build-demo-vault", StringComparison.OrdinalIgnoreCase))
    {
        var resolved = (string[])args.Clone();
        for (var i = 1; i <= 2; i++)
        {
            try { resolved[i] = Path.GetFullPath(args[i]); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
        }
        return resolved;
    }
#endif
    if (args.Length >= 2)
    {
        var cmd = args[0].ToLowerInvariant();
        if (cmd is "settings" or "register-google")
        {
            var full = (string[])args.Clone();
            try { full[1] = Path.GetFullPath(args[1]); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
            return full;
        }
        if (cmd is "put" or "get")
        {
            var targetPositional = cmd == "put" ? 0 : 1;
            var positional = 0;
            for (var i = 1; i < args.Length; i++)
            {
                if (args[i].StartsWith('-')) continue;
                if (positional == targetPositional)
                {
                    var full = (string[])args.Clone();
                    try { full[i] = Path.GetFullPath(args[i]); }
                    catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { }
                    return full;
                }
                positional++;
            }
        }
    }
    return args;
}

/// <summary>Whether the vault can be read now: Google Drive answers (signed in), with the very session the bridge admitted.</summary>
static bool Reachable(string location, CryptDrive.Google.GoogleAccountSession? session)
{
    try
    {
        // (a vault in Google Drive opens with its own account's sign-in only, the one resolved for the bridge: signed out,
        // not known, or another binding saved meanwhile, it is not reachable; post-audit P0-1b)
        using var storage = session is not null ? VaultStorage.Open(location, session) : VaultStorage.Open(location);
        return storage.FileExists("vault.cryptomator");
    }
    catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or TaskCanceledException)
    {
        Console.Error.WriteLine($"Vault not reachable ({AppLog.Redacted(location)}): {AppLog.Describe(error)}");
        return false;
    }
}

internal partial class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    internal static extern bool SetProcessDpiAwarenessContext(nint value);

    /// <summary>
    /// Whether the active bridge mount loop should keep the vault mounted: either unlocked with the same active
    /// admitted session, or retaining a mounted virtual USB drive with active dirty edits or unsent RAM saves while
    /// awaiting re-sign-in (<see cref="CryptDrive.Google.GoogleAccountState.NeedsReauth"/>).
    /// </summary>
    internal static bool ShouldKeepBridgeMounted(
        CryptDrive.Upload.VaultProfile vault,
        CryptDrive.Google.GoogleAccountSession? session,
        bool admitted,
        bool hasUsbProvider,
        IReadOnlyList<CryptDrive.Google.GoogleAccountSession>? sessions = null)
    {
        var sameAccount = !VaultStorage.IsGoogleDrive(vault.EncryptedFolder)
            || (session is not null && ReferenceEquals(CryptDrive.Upload.VaultAccounts.BridgeSession(vault, sessions), session));
        var unlocked = sessions is null
            ? CryptDrive.Upload.NativeUnlock.IsUnlocked(vault)
            : !CryptDrive.Upload.NativeUnlock.IsLockedThisSession(vault) && !CryptDrive.Upload.NativeUnlock.IsAccountHeld(vault);
        if (unlocked && sameAccount && admitted)
            return true;
        return hasUsbProvider && TrayApplication.ShouldRetainUsbOnNeedsReauth(vault, session, sessions);
    }

    /// <summary>Environment variable redirecting profile data to an isolated folder in non-Store dev runs (ignored in Store packages and STORE_BUILD).</summary>
    internal const string SandboxDirVariable = "CRYPTDRIVE_SANDBOX_DIR";

    /// <summary>
    /// Resolves the initial <see cref="TrayStartMode"/> for <c>[]</c>, <c>["gui"]</c>, or <c>["tray"]</c>.
    /// Store MSIX 0-arg launches open the main/settings window unless activated by the sign-in startup task;
    /// unpackaged 0-arg double-clicks retain <see cref="TrayStartMode.Open"/>.
    /// </summary>
    internal static TrayStartMode ResolveStartMode(string[] args, bool isStorePackage, Func<bool> launchedAtSignIn) =>
        args.Length == 0
            ? isStorePackage
                ? (launchedAtSignIn() ? TrayStartMode.Hidden : TrayStartMode.Window)
                : TrayStartMode.Open
            : args[0] == "tray" ? TrayStartMode.Hidden : TrayStartMode.Window;

    /// <summary>
    /// Strips dev-only launch flags (<c>--dev-relaunch</c>, <c>--dev-clean</c>, <c>--dev-sandbox</c>, <c>--dev-experimental</c>, <c>--dev-no-dokan</c>, <c>--dev-license=*</c>) from
    /// <paramref name="args"/> in all builds, and applies them only in non-Store dev builds without Store identity.
    /// </summary>
    internal static string[] ApplyDevLaunchFlags(string[] args, bool hasStoreIdentity, bool storeBuild)
    {
        if (args.Length == 0) return args;

        List<string>? filtered = null;
#if !STORE_BUILD
        var devRelaunch = false;
        var devClean = false;
        var devSandbox = false;
        var devExperimental = false;
        var devNoDokan = false;
        string? devLicense = null;
#endif
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var isDevFlag = arg.Equals("--dev-relaunch", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--dev-clean", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--dev-sandbox", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--dev-experimental", StringComparison.OrdinalIgnoreCase)
                || arg.Equals("--dev-no-dokan", StringComparison.OrdinalIgnoreCase)
                || arg.StartsWith("--dev-license=", StringComparison.OrdinalIgnoreCase);

            if (!isDevFlag)
            {
                filtered?.Add(arg);
                continue;
            }

            if (filtered is null)
            {
                filtered = new List<string>(args.Length - 1);
                for (var j = 0; j < i; j++) filtered.Add(args[j]);
            }

#if !STORE_BUILD
            if (arg.Equals("--dev-relaunch", StringComparison.OrdinalIgnoreCase))
            {
                devRelaunch = true;
            }
            else if (arg.Equals("--dev-clean", StringComparison.OrdinalIgnoreCase))
            {
                devClean = true;
            }
            else if (arg.Equals("--dev-sandbox", StringComparison.OrdinalIgnoreCase))
            {
                devSandbox = true;
            }
            else if (arg.Equals("--dev-experimental", StringComparison.OrdinalIgnoreCase))
            {
                devExperimental = true;
            }
            else if (arg.Equals("--dev-no-dokan", StringComparison.OrdinalIgnoreCase))
            {
                devNoDokan = true;
            }
            else if (arg.StartsWith("--dev-license=", StringComparison.OrdinalIgnoreCase))
            {
                var value = arg["--dev-license=".Length..].Trim().ToLowerInvariant();
                if (value is "unlicensed" or "licensed")
                    devLicense = value;
            }
#endif
        }

        if (filtered is null) return args;

#if !STORE_BUILD
        if (!hasStoreIdentity && !storeBuild)
        {
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", "1");

            if (devExperimental)
            {
                Environment.SetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL", "1");
            }

            if (devNoDokan)
            {
                DokanUsbDriveProvider.SimulateDriverMissing = true;
            }

            if (devLicense is not null)
            {
                Environment.SetEnvironmentVariable("CRYPTDRIVE_LICENSE_MODE", devLicense);
            }

            if (devRelaunch)
            {
                StopOtherDevInstances();
            }

            if (devClean)
            {
                PruneStaleCleanTestFolders();
                var cleanDir = Path.Combine(
                    Path.GetTempPath(),
                    "cryptdrive-clean-test-" + DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
                Directory.CreateDirectory(cleanDir);
                try { File.WriteAllText(Path.Combine(cleanDir, CleanTestOwnershipMarkerFile), "CryptDrive --dev-clean sandbox"); }
                catch (Exception) { }
                Environment.SetEnvironmentVariable(SandboxDirVariable, cleanDir);
            }
            else if (devSandbox)
            {
                var devProfileDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "CryptDrive-DevProfile");
                Directory.CreateDirectory(devProfileDir);
                Environment.SetEnvironmentVariable(SandboxDirVariable, devProfileDir);
            }
        }
#endif

        return filtered.ToArray();
    }

#if !STORE_BUILD
    internal static bool HoldsModeOwnerMutex(string prefix, int pid)
    {
        try
        {
            if (!Mutex.TryOpenExisting(prefix + pid, out var existing)) return false;
            existing.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void StopOtherDevInstances()
    {
        var normalOwnerPrefix = TrayApplication.DevOwnerMutexPrefix(false);
        var sandboxOwnerPrefix = TrayApplication.DevOwnerMutexPrefix(true);
        var selfId = Environment.ProcessId;
        int currentSessionId;
        using (var current = System.Diagnostics.Process.GetCurrentProcess())
            currentSessionId = current.SessionId;
        var selfPath = Environment.ProcessPath;
        if (string.IsNullOrEmpty(selfPath)) return;

        static (bool Normal, bool Sandbox) MatchDevModes(
            System.Diagnostics.Process process,
            int selfId,
            int sessionId,
            string selfPath,
            string normalOwnerPrefix,
            string sandboxOwnerPrefix)
        {
            if (process.Id == selfId || process.HasExited || process.SessionId != sessionId)
                return (false, false);
            var isNormal = HoldsModeOwnerMutex(normalOwnerPrefix, process.Id);
            var isSandbox = HoldsModeOwnerMutex(sandboxOwnerPrefix, process.Id);
            if (!isNormal && !isSandbox) return (false, false);
            var modulePath = process.MainModule?.FileName;
            if (string.IsNullOrEmpty(modulePath) || !modulePath.Equals(selfPath, StringComparison.OrdinalIgnoreCase))
                return (false, false);
            return (isNormal, isSandbox);
        }

        static List<(int Pid, bool Normal, bool Sandbox)> FindRunningTargets(
            int selfId,
            int sessionId,
            string selfPath,
            string normalOwnerPrefix,
            string sandboxOwnerPrefix)
        {
            var targets = new List<(int Pid, bool Normal, bool Sandbox)>();
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("CryptDrive"))
            {
                try
                {
                    var (normal, sandbox) = MatchDevModes(p, selfId, sessionId, selfPath, normalOwnerPrefix, sandboxOwnerPrefix);
                    if (normal || sandbox)
                        targets.Add((p.Id, normal, sandbox));
                }
                catch (Exception) { }
                finally
                {
                    p.Dispose();
                }
            }
            return targets;
        }

        static bool SignalQuitEvent(string quitEventName)
        {
            try
            {
                if (EventWaitHandle.TryOpenExisting(quitEventName, out var quitEvent))
                {
                    using (quitEvent)
                    {
                        try { return quitEvent.Set(); }
                        catch (Exception) { return false; }
                    }
                }
            }
            catch (UnauthorizedAccessException) { }
            return false;
        }

        // Never signal Quit or kill anything if zero matching dev instances of this executable are running
        // (protects running Store apps and instances launched from other directories).
        var targets = FindRunningTargets(selfId, currentSessionId, selfPath, normalOwnerPrefix, sandboxOwnerPrefix);
        if (targets.Count == 0) return;

        // Signal only the verified target dev PID's per-PID Quit event; never open or signal NormalKernelPrefix + "Quit"
        // (shared with Store). Pre-upgrade sandbox targets may still fall back to SandboxKernelPrefix + "Quit" (never
        // listened to by Store), while any legacy normal dev binary without DevQuit.<pid> is terminated after 2500 ms.
        var needLegacySandboxQuit = false;
        foreach (var (targetPid, _, sandbox) in targets)
        {
            var signaled = SignalQuitEvent(TrayApplication.DevQuitEventName(targetPid));
            if (!signaled && sandbox)
                needLegacySandboxQuit = true;
        }
        if (needLegacySandboxQuit)
            SignalQuitEvent(TrayApplication.SandboxKernelPrefix + "Quit");

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < TimeSpan.FromMilliseconds(2500))
        {
            if (FindRunningTargets(selfId, currentSessionId, selfPath, normalOwnerPrefix, sandboxOwnerPrefix).Count == 0)
                return;
            Thread.Sleep(50);
        }

        foreach (var p in System.Diagnostics.Process.GetProcessesByName("CryptDrive"))
        {
            try
            {
                var (normal, sandbox) = MatchDevModes(p, selfId, currentSessionId, selfPath, normalOwnerPrefix, sandboxOwnerPrefix);
                if (!normal && !sandbox) continue;
                p.Kill();
                p.WaitForExit(1500);
            }
            catch (Exception) { }
            finally
            {
                p.Dispose();
            }
        }
    }

    internal static bool HasActiveSandboxProcess()
    {
        var sandboxOwnerPrefix = TrayApplication.DevOwnerMutexPrefix(true);
        int currentSessionId;
        using (var current = System.Diagnostics.Process.GetCurrentProcess())
            currentSessionId = current.SessionId;
        foreach (var p in System.Diagnostics.Process.GetProcessesByName("CryptDrive"))
        {
            try
            {
                if (p.HasExited || p.SessionId != currentSessionId) continue;
                if (HoldsModeOwnerMutex(sandboxOwnerPrefix, p.Id)) return true;
            }
            catch (Exception) { }
            finally
            {
                p.Dispose();
            }
        }
        return false;
    }

    internal const string CleanTestOwnershipMarkerFile = ".cryptdrive-clean-sandbox";
    private static readonly System.Text.RegularExpressions.Regex CleanTestGeneratedDirNameRegex =
        new(@"^cryptdrive-clean-test-\d{8}-\d{6}-\d{3}$", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    internal static void PruneStaleCleanTestFolders(string? tempRoot = null, TimeSpan? maxAge = null, Func<bool>? hasActiveSandbox = null)
    {
        try
        {
            if ((hasActiveSandbox ?? HasActiveSandboxProcess)()) return;
            var root = tempRoot ?? Path.GetTempPath();
            var cutoff = DateTime.UtcNow - (maxAge ?? TimeSpan.FromHours(2));
            foreach (var dir in Directory.EnumerateDirectories(root, "cryptdrive-clean-test-*"))
            {
                try
                {
                    var leaf = Path.GetFileName(dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                    if (!CleanTestGeneratedDirNameRegex.IsMatch(leaf)) continue;
                    var longPath = CryptDrive.Windows.FileHandles.LongPath(dir);
                    FileAttributes attr;
                    try { attr = File.GetAttributes(longPath); }
                    catch (Exception) { continue; }
                    if ((attr & FileAttributes.ReparsePoint) != 0) continue;
                    if (!File.Exists(Path.Combine(longPath, CleanTestOwnershipMarkerFile))) continue;
                    if (Directory.GetLastWriteTimeUtc(longPath) >= cutoff) continue;
                    TryDeleteStaleDirectory(longPath);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }
    }

    private static void TryDeleteStaleDirectory(string longDir)
    {
        FileAttributes attr;
        try { attr = File.GetAttributes(longDir); }
        catch (Exception) { return; }

        if ((attr & FileAttributes.ReparsePoint) != 0)
        {
            try
            {
                if ((attr & FileAttributes.ReadOnly) != 0)
                    File.SetAttributes(longDir, attr & ~FileAttributes.ReadOnly);
                Directory.Delete(longDir, recursive: false);
            }
            catch (Exception) { }
            return;
        }

        if ((attr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
        {
            try { File.SetAttributes(longDir, FileAttributes.Directory); }
            catch (Exception) { }
        }

        try
        {
            foreach (var longFile in Directory.EnumerateFiles(longDir))
            {
                try
                {
                    FileAttributes fileAttr;
                    try { fileAttr = File.GetAttributes(longFile); }
                    catch (Exception) { continue; }
                    if ((fileAttr & FileAttributes.ReparsePoint) == 0
                        && (fileAttr & (FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System)) != 0)
                    {
                        File.SetAttributes(longFile, FileAttributes.Normal);
                    }
                    File.Delete(longFile);
                }
                catch (Exception) { }
            }
        }
        catch (Exception) { }

        try
        {
            foreach (var sub in Directory.EnumerateDirectories(longDir))
                TryDeleteStaleDirectory(sub);
        }
        catch (Exception) { }

        try
        {
            Directory.Delete(longDir, recursive: false);
        }
        catch (Exception) { }
    }
#endif

    /// <summary>
    /// Redirects <see cref="CryptDrive.Upload.AppSettings"/>, Google OAuth/account stores, and remembered vault keys
    /// to an isolated sandbox directory during local non-Store testing. Completely ignored when
    /// <paramref name="hasStoreIdentity"/> or <paramref name="storeBuild"/> is true.
    /// </summary>
    internal static string? ApplySandboxDirectory(string? envValue, bool hasStoreIdentity, bool storeBuild)
    {
        if (hasStoreIdentity || storeBuild || string.IsNullOrWhiteSpace(envValue)) return null;
        var dir = Path.GetFullPath(envValue.Trim());
        Directory.CreateDirectory(dir);
        CryptDrive.Upload.AppSettings.SandboxFolder = dir;
        CryptDrive.Google.GoogleAuth.AllTestsFolder = dir;
        CryptDrive.Google.GoogleAccountStore.AllTestsFolder = Path.Combine(dir, "google-accounts");
        CryptDrive.Crypto.VaultKeys.AllTestsRememberedFolder = Path.Combine(dir, "keys");
        CryptDrive.Vault.NativeVault.SearchIndexFolder = Path.Combine(dir, "vault-index");
        SyncState.Folder = Path.Combine(dir, "sync");
        return dir;
    }

    /// <summary>Runs a CLI command with consistent error formatting and exit code (exposed for unit tests).</summary>
    internal static async Task<int> RunCliAsync(string[] args, TextWriter? output = null, TextWriter? error = null)
    {
        var stdout = output ?? Console.Out;
        var stderr = error ?? Console.Error;
        try
        {
            return await RunAsync(args, stdout, stderr);
        }
        catch (Exception ex)
        {
            // A command's own refusal is said plainly; anything else with where it happened.
            stderr.WriteLine(ex is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException ? ex.Message : ex);
            return 1;
        }
    }

    private static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr)
    {
        switch (args[0].ToLowerInvariant())
        {
            case "quit":
                if (EventWaitHandle.TryOpenExisting(TrayApplication.QuitEventName, out var quit))
                {
                    using (quit) quit.Set();
                }
                return 0;

            // The user's own Google API client (a desktop app's client JSON from Google Cloud).
            case "register-google":
                if (args.Length != 2) throw new ArgumentException("register-google requires: <client-json-path>");
                CryptDrive.Google.GoogleAuth.RegisterClient(args[1]);
                stdout.WriteLine($"Registered the Google API client (project {CryptDrive.Google.GoogleAuth.ClientProject ?? "?"}).");
                stdout.WriteLine("The downloaded file is no longer needed. Next: sign-in");
                TrayApplication.Ask(["reload"]);
                return 0;

            case "status":
                await PrintStatusAsync(stdout, stderr);
                return 0;

            // For a setup by an AI agent: the sign-in address goes to the output too (the browser opens as well), to open in
            // the browser the agent uses. "sign-in" uses the user's own Google API client, registered with register-google.
            case "sign-in":
            {
                if (!CryptDrive.Google.GoogleAuth.HasClient)
                    throw new InvalidOperationException("No Google API client is registered. Run register-google <client-json-path> first (the desktop app's OAuth client JSON from your own Google Cloud project).");
                // (案A: adds the account chosen in the browser, or signs one in again; --account <address> signs in that one only)
                var wanted = OptionValue(args, "--account");
                // (an account kept here of that address: its own slot, by its key, once Google proves its subject; none, or one
                // not known by subject: the address filters what is chosen in the browser, and the sign-in is kept under the
                // subject Google proves: post-audit P0-1a)
                var stored = wanted is null ? null : CommandTarget(wanted);
                var request = stored is { } target
                    ? new CryptDrive.Google.GoogleSignInRequest(target.Identity, ExpectedKey: target.Identity.HasSubject ? target.Key : null)
                    : new CryptDrive.Google.GoogleSignInRequest(wanted is null ? null : new CryptDrive.Google.GoogleAccountIdentity(null, wanted), EmailHintOnly: wanted is not null);
                var result = await CryptDrive.Google.GoogleAccounts.Current.SignInAsync(request, url =>
                {
                    stdout.WriteLine(url);
                    stdout.Flush();
                    try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
                    catch (System.ComponentModel.Win32Exception error) { stderr.WriteLine($"Could not open the browser: {error.Message}"); }
                }, null, CancellationToken.None);
                stdout.WriteLine($"Signed in: {result.Email} ({result.Outcome}); {CryptDrive.Google.GoogleAccount.Describe()}");
                TrayApplication.Ask(["reload"]);
                return 0;
            }

            case "drive-vaults":
            {
                var account = CommandAccount(args);
                foreach (var found in await CryptDrive.Google.GoogleDriveVaults.FindAsync(account, CancellationToken.None))
                    stdout.WriteLine($"{found.Location}\t{found.Name}\t{found.DrivePath}\t{found.AccountEmail}");
                return 0;
            }

            case "add-drive-vault":
            {
                await RefreshLicenseForCliAsync(stderr);
                if (!StoreLicense.IsLicensed)
                    throw new InvalidOperationException("Adding a vault requires the CryptDrive full license. Open CryptDrive, complete the Google Drive connection check, and purchase the full license.");
                // (--shared: a vault another account owns, or one in a shared drive, added on purpose; sec-opus N6)
                var shared = args.Contains("--shared", StringComparer.OrdinalIgnoreCase);
                var account = CommandAccount(args);
                var given = WithoutOption(args, "--account").Where(arg => !arg.Equals("--shared", StringComparison.OrdinalIgnoreCase)).ToArray();
                if (given.Length is < 2 or > 3) throw new ArgumentException("add-drive-vault requires: <location from drive-vaults> [name] [--shared] [--account <address>]");
                var found = (await CryptDrive.Google.GoogleDriveVaults.FindAsync(account, CancellationToken.None)).FirstOrDefault(vault => vault.Location == given[1])
                            ?? throw new ArgumentException($"No vault at {given[1]}.");
                if (!found.OwnedByMe && !shared)
                    throw new InvalidOperationException($"The vault at {given[1]} is not owned by the signed-in Google account (shared by someone else, or in a shared drive). Add it only if you know whose it is: add-drive-vault {given[1]} [name] --shared");
                var name = found.Name.Trim();
                if (given.Length == 3 && given[2].Trim().Length > 0 && !string.Equals(given[2].Trim(), name, StringComparison.Ordinal))
                    throw new ArgumentException($"Vault display name must match its Google Drive folder name ('{name}'). Rename the vault folder in Google Drive or omit the custom name.");
                // (the name becomes the name of a folder and of Explorer's entry: checked as one typed in the window, sec-opus N7)
                if (CryptDrive.Upload.VaultCatalog.NameProblem(name) is { } problem) throw new ArgumentException($"{problem} Rename the folder in Google Drive before adding it.");
                var already = false;
                var profile = new CryptDrive.Upload.VaultProfile
                {
                    Name = name, EncryptedFolder = found.Location, DrivePath = found.DrivePath, ExplorerSync = true,
                    // (the account it was found in, never "the one signed in now": 案A, E-9)
                    AccountEmail = account.Email, AccountSub = account.Identity.Sub ?? ""
                };
                // (the window's own registration planner, under the settings' cross-process lock: a physical root already on
                // the list, also one registered meanwhile by the window, is never added twice; post-audit P0-1b)
                CryptDrive.Upload.AppSettings.Update(current =>
                {
                    if (already = current.Vaults.Any(vault => VaultStorage.SameRoot(vault.EncryptedFolder, found.Location))) return current;
                    return CryptDrive.Upload.CryptDriveWindow.AddNewProfile(current, profile);
                }, required: true);
                if (already) { stdout.WriteLine("Already added."); return 0; }
                // The running CryptDrive shows it now (it reads the settings again).
                TrayApplication.Ask(["reload"]);
                stdout.WriteLine($"Added {name}. Unlock it in CryptDrive's window.");
                return 0;
            }

#if !STORE_BUILD
            case "--build-demo-vault":
            {
                if (MsixPackage.HasStoreIdentity || AppUpdater.IsStoreBuild)
                    throw new ArgumentException($"Unknown command: {args[0]}");
                if (args.Length < 3)
                    throw new ArgumentException("--build-demo-vault requires: <input-plaintext-dir> <output-encrypted-vault-dir> [--prefetch <relative-plaintext-path>]...");
                var prefetch = new List<string>();
                for (var i = 3; i < args.Length; i++)
                {
                    if (args[i].Equals("--prefetch", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
                        prefetch.Add(args[++i]);
                    else
                        throw new ArgumentException($"Unknown --build-demo-vault option: {args[i]}");
                }
                await BuildDemoVaultAsync(args[1], args[2], stdout, prefetch);
                return 0;
            }
#endif

            case "ls":
                await RunCliLsAsync(args, stdout, stderr, CancellationToken.None);
                return 0;

            case "put":
                await RunCliPutAsync(args, stdout, stderr, CancellationToken.None);
                return 0;

            case "get":
                await RunCliGetAsync(args, stdout, stderr, CancellationToken.None);
                return 0;

            case "mv":
                await RunCliMvAsync(args, stdout, stderr, CancellationToken.None);
                return 0;

            case "rm":
                await RunCliRmAsync(args, stdout, stderr, CancellationToken.None);
                return 0;

            case "help" or "--help" or "-h":
                PrintHelp(stdout);
                return 0;

            default:
                throw new ArgumentException($"Unknown command: {args[0]}");
        }
    }

    /// <summary>Refreshes the Microsoft Store durable add-on license (bounded to 5 seconds) before CLI commands that report or require it.</summary>
    private static async Task RefreshLicenseForCliAsync(TextWriter stderr)
    {
        try { await StoreLicense.RefreshAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { stderr.WriteLine("Store license check did not finish within 5 seconds."); }
    }

    /// <summary>The value after <paramref name="option"/> on the command line ("--account a@example.com"), or null.</summary>
    private static string? OptionValue(string[] args, string option)
    {
        var at = Array.FindIndex(args, arg => arg.Equals(option, StringComparison.OrdinalIgnoreCase));
        return at >= 0 && at + 1 < args.Length ? args[at + 1].Trim() : null;
    }

    /// <summary>The command line without <paramref name="option"/> and its value.</summary>
    private static string[] WithoutOption(string[] args, string option)
    {
        var at = Array.FindIndex(args, arg => arg.Equals(option, StringComparison.OrdinalIgnoreCase));
        return at < 0 ? args : args.Where((_, index) => index != at && index != at + 1).ToArray();
    }

    /// <summary>
    /// The Google account a command works in (案A): "--account &lt;address&gt;", or the only account signed in; with several
    /// and none named, the command lists them and stops (never "the first one").
    /// </summary>
    private static CryptDrive.Google.GoogleAccountSession CommandAccount(string[] args)
    {
        var active = CryptDrive.Google.GoogleAccounts.Active;
        if (OptionValue(args, "--account") is { } wanted)
        {
            // (by address explicitly: two accounts of one address are never guessed between, post-audit P0-1a)
            var matching = active.Where(session => session.Identity.SameEmail(new CryptDrive.Google.GoogleAccountIdentity(null, wanted))).Take(2).ToArray();
            if (matching.Length > 1)
                throw new InvalidOperationException($"Several signed-in Google accounts have the address {wanted}: choose the account in CryptDrive's window.");
            return matching.FirstOrDefault()
                   ?? throw new InvalidOperationException($"{wanted} is not signed in. Signed in: {string.Join(", ", active.Select(session => session.Email))}. Run: sign-in --account {wanted}");
        }
        return active.Count switch
        {
            1 => active[0],
            0 => throw new InvalidOperationException("No Google account is signed in. Run: sign-in"),
            _ => throw new InvalidOperationException($"Several Google accounts are signed in ({string.Join(", ", active.Select(session => session.Email))}): name one with --account <address>.")
        };
    }

    /// <summary>
    /// The account kept on this PC that "sign-in --account &lt;address&gt;" signs in again (null: none of that address);
    /// several of one address need a choice in the window (post-audit P0-1a).
    /// </summary>
    private static CryptDrive.Google.GoogleAccountSession? CommandTarget(string wanted)
    {
        var matching = CryptDrive.Google.GoogleAccounts.All
            .Where(session => session.Identity.SameEmail(new CryptDrive.Google.GoogleAccountIdentity(null, wanted))).Take(2).ToArray();
        return matching.Length > 1
            ? throw new InvalidOperationException($"Several Google accounts kept on this PC have the address {wanted}: choose the account in CryptDrive's window.")
            : matching.FirstOrDefault();
    }

    /// <summary>
    /// What a setup (by a person or an AI agent, see AGENTS.md) needs to know: whether each step is done. No secrets.
    /// </summary>
    private static async Task PrintStatusAsync(TextWriter stdout, TextWriter stderr)
    {
        await RefreshLicenseForCliAsync(stderr);
        var running = System.Diagnostics.Process.GetProcessesByName("CryptDrive").Any(process => process.Id != Environment.ProcessId);
        var settings = CryptDrive.Upload.AppSettings.Load();
        stdout.WriteLine($"version: {AppUpdater.CurrentVersion}");
        stdout.WriteLine($"package: {MsixPackage.Describe()}");
        stdout.WriteLine($"edition: {(StoreLicense.IsLicensed ? "full" : "unlicensed")} ({StoreLicense.Current.Source})");
        stdout.WriteLine("updates: Microsoft Store");
        stdout.WriteLine($"running: {(running ? "yes" : "no")}");
        // How Google Drive is reached: CryptDrive's own Drive API code with the user's own Google API client.
        stdout.WriteLine($"transport: {CryptDrive.Google.GoogleAccount.Describe()}");
        stdout.WriteLine($"google-client: {(CryptDrive.Google.GoogleAuth.HasClient ? $"yes (project {CryptDrive.Google.GoogleAuth.ClientProject ?? "?"}{(CryptDrive.Google.GoogleAccount.IsSignedIn ? "" : ", not signed in yet")})" : "no")}");
        stdout.WriteLine($"google-sign-in: {(CryptDrive.Google.GoogleAccount.IsSignedIn ? "yes" : "no")}");
        // (案A: every account of this PC and its state; no tokens)
        foreach (var account in CryptDrive.Google.GoogleAccounts.All)
            stdout.WriteLine($"- google-account: {(account.Email.Length > 0 ? account.Email : "(unreadable record)")}: {account.State}{(account.Reason is { } reason ? $" ({reason})" : "")}");
        stdout.WriteLine($"vaults: {settings.Vaults.Count}");
        foreach (var vault in settings.Vaults)
        {
            stdout.WriteLine($"- {vault.Name}: {vault.DrivePath}; auto-unlock: {(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(vault) ? "on (key kept on this PC, DPAPI)" : "off")}; " +
                             $"explorer: {(vault.ExplorerSync && !vault.CliMode ? vault.SyncFolder : "no")}; cli-mode: {(vault.CliMode ? "on" : "off")}");
        }
    }

    private static void PrintHelp(TextWriter stdout)
    {
        var help = """
            CryptDrive - Cryptomator-format vaults in Google Drive, in CryptDrive's own explorer and in Windows Explorer

            cryptdrive gui        open CryptDrive's window (the vaults, their settings and the transfers; stays in the notification area)
            cryptdrive explore [vault-name]   open CryptDrive's explorer on a vault (browse, upload, move, save to this PC)
            cryptdrive tray       start in the notification area
            cryptdrive quit       quit the running CryptDrive
            cryptdrive settings [vault-folder]   open the window on the vaults (with that vault's settings open)
            cryptdrive add-vault  open the page for bringing in an existing vault (with none yet, the vaults page with every way to get one)
            cryptdrive status     what is set up: how Google Drive is reached (transport), your Google API client, sign-in, vaults (no secrets)
            cryptdrive register-google <client-json-path>   register your own Google API client (a desktop app's client JSON; see AGENTS.md)
            cryptdrive sign-in [--account <address>]   sign in to Google with your own Google API client (registered with
                                            register-google; prints the sign-in address and opens the browser; waits for it, 5 minutes
                                            at most). Adds the account chosen (several accounts stay signed in at once); with
                                            --account, signs in that account only
            cryptdrive drive-vaults [--account <address>]   list the vaults in Google Drive (location, name, path, account)
            cryptdrive add-drive-vault <location> [--shared] [--account <address>]   add a vault from Google Drive to CryptDrive
                                            (--shared: a vault another Google account owns, or one in a shared drive; --account:
                                            which signed-in account's Drive, needed when several are signed in)
            cryptdrive ls <vault>[:<path>] [<path>] [--recursive] [--json]   list encrypted vault entries (CLI-mode vaults only)
            cryptdrive put <local-path> <vault>:<remote-path> [--skip-unchanged]   encrypt & upload a local file or folder (CLI-mode vaults only)
            cryptdrive get <vault>:<remote-path> <local-path>   download & decrypt a file or folder from a CLI-mode vault
            cryptdrive mv <vault>:<src-path> [<vault>:]<dst-path>   move or rename an item inside a CLI-mode vault
            cryptdrive rm <vault>:<remote-path>   safely trash a file or delete an empty folder inside a CLI-mode vault
            """;
        stdout.WriteLine(help);
    }

    private sealed record CliLsEntry(string Name, string Path, bool IsDirectory, long Size, string LastWriteTimeUtc);

    private static (string VaultSpec, string RemotePath, bool HasColon, string RawRemote) ParseVaultPathArg(string arg)
    {
        var colon = arg.IndexOf(':');
        if (colon < 0)
            return (arg.Trim(), "", false, "");
        var vaultSpec = arg[..colon].Trim();
        var rawRemote = arg[(colon + 1)..];
        return (vaultSpec, NormalizeCliRemotePath(rawRemote), true, rawRemote);
    }

    private static string NormalizeCliRemotePath(string rawPath)
    {
        var replaced = rawPath.Replace('\\', '/').Trim();
        var trimmed = replaced.Trim('/');
        if (trimmed.Length == 0) return "";
        var segments = trimmed.Split('/', StringSplitOptions.RemoveEmptyEntries);
        foreach (var seg in segments)
        {
            if (seg is "." or "..")
                throw new ArgumentException($"Invalid remote path segment '{seg}' in '{rawPath}'.");
        }
        return NativeVault.Normalize(string.Join('/', segments));
    }

    private static CryptDrive.Upload.VaultProfile ResolveCliVaultProfile(string vaultSpec)
    {
        if (string.IsNullOrWhiteSpace(vaultSpec))
            throw new ArgumentException("Vault name or ID is required.");
        var vaults = CryptDrive.Upload.AppSettings.Load().Vaults;
        var byId = vaults.FirstOrDefault(v => string.Equals(v.Id, vaultSpec, StringComparison.Ordinal));
        if (byId is not null) return byId;
        var byNameInsensitive = vaults.Where(v => string.Equals(v.Name, vaultSpec, StringComparison.OrdinalIgnoreCase)).ToList();
        if (byNameInsensitive.Count == 1) return byNameInsensitive[0];
        if (byNameInsensitive.Count > 1)
        {
            var exact = byNameInsensitive.Where(v => string.Equals(v.Name, vaultSpec, StringComparison.Ordinal)).ToList();
            if (exact.Count == 1) return exact[0];
            throw new InvalidOperationException($"Multiple vaults match '{vaultSpec}'. Specify the exact vault name or ID.");
        }
        throw new InvalidOperationException($"Vault '{vaultSpec}' was not found.");
    }

    private static async Task<NativeVaultBackend> OpenCliVaultAsync(string vaultSpec, TextWriter stderr, CancellationToken ct)
    {
        await RefreshLicenseForCliAsync(stderr).ConfigureAwait(false);
        if (!StoreLicense.IsLicensed)
            throw new InvalidOperationException("CLI vault access requires the CryptDrive full license.");

        var vault = ResolveCliVaultProfile(vaultSpec);
        if (!vault.CliMode)
            throw new InvalidOperationException($"CLI access is disabled for vault '{vault.Name}'. Turn on 'CLI / Automated Backup Mode' in the vault's settings in CryptDrive.");

        CryptDrive.Google.GoogleAccountSession? session = null;
        if (VaultStorage.IsGoogleDrive(vault.EncryptedFolder) && !VaultStorage.IsRegistered(vault.EncryptedFolder))
        {
            session = CryptDrive.Upload.VaultAccounts.BridgeSession(vault)
                ?? throw new InvalidOperationException($"The Google account for vault '{vault.Name}' is not signed in. Sign in from CryptDrive first.");
            _ = session.CaptureAdmission();
        }

        var key = CryptDrive.Upload.NativeUnlock.Key(vault);
        if (key is null)
            throw new InvalidOperationException($"Vault '{vault.Name}' does not have automatic unlock enabled on this PC. Unlock it once in CryptDrive with automatic unlock turned on.");

        IVaultStorage? storage = null;
        try
        {
            storage = session is not null
                ? VaultStorage.Open(vault.EncryptedFolder, session)
                : VaultStorage.Open(vault.EncryptedFolder);
            return new NativeVaultBackend(new NativeVault(storage, key));
        }
        catch
        {
            storage?.Dispose();
            throw;
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }
    }

    private static async Task RunCliLsAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var recursive = false;
        var json = false;
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--recursive", StringComparison.OrdinalIgnoreCase) || a.Equals("-r", StringComparison.OrdinalIgnoreCase))
                recursive = true;
            else if (a.Equals("--json", StringComparison.OrdinalIgnoreCase))
                json = true;
            else if (a.StartsWith('-'))
                throw new ArgumentException($"Unknown option for ls: {a}");
            else
                positional.Add(a);
        }
        if (positional.Count is < 1 or > 2)
            throw new ArgumentException("ls requires: <vault>[:<path>] [<path>] [--recursive] [--json]");

        var (vaultSpec, parsedPath, hasColon, _) = ParseVaultPathArg(positional[0]);
        var remotePath = positional.Count == 2
            ? (hasColon && parsedPath.Length > 0
                ? throw new ArgumentException("Specify the remote path either after ':' or as a second argument, not both.")
                : NormalizeCliRemotePath(positional[1]))
            : parsedPath;

        await using var backend = await OpenCliVaultAsync(vaultSpec, stderr, ct).ConfigureAwait(false);
        var results = new List<CliLsEntry>();

        if (remotePath.Length > 0)
        {
            var target = await backend.Vault.FindNowAsync(remotePath, ct).ConfigureAwait(false)
                ?? throw new FileNotFoundException($"Remote path not found: {remotePath}", remotePath);
            if (!target.IsDirectory)
            {
                results.Add(new CliLsEntry(
                    target.Name,
                    target.Path,
                    false,
                    target.Size,
                    DateTime.SpecifyKind(target.ModifiedUtc, DateTimeKind.Utc).ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
            }
            else
            {
                await CollectCliLsAsync(backend, target.Path, recursive, results, ct).ConfigureAwait(false);
            }
        }
        else
        {
            await CollectCliLsAsync(backend, "", recursive, results, ct).ConfigureAwait(false);
        }

        if (json)
        {
            var serialized = System.Text.Json.JsonSerializer.Serialize(
                results,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
            stdout.WriteLine(serialized);
        }
        else
        {
            foreach (var entry in results)
                stdout.WriteLine($"{(entry.IsDirectory ? "dir" : "file")}\t{entry.Size}\t{entry.LastWriteTimeUtc}\t{entry.Path}");
        }
    }

    private static async Task CollectCliLsAsync(
        NativeVaultBackend backend,
        string startDir,
        bool recursive,
        List<CliLsEntry> output,
        CancellationToken ct)
    {
        var queue = new Queue<string>();
        queue.Enqueue(startDir);
        while (queue.TryDequeue(out var dir))
        {
            var children = await backend.ListChildrenNowAsync(dir, ct).ConfigureAwait(false);
            foreach (var child in children.OrderBy(e => e.Path, StringComparer.Ordinal))
            {
                var slash = child.Path.LastIndexOf('/');
                var name = slash >= 0 ? child.Path[(slash + 1)..] : child.Path;
                output.Add(new CliLsEntry(
                    name,
                    child.Path,
                    child.IsDirectory,
                    child.PlaintextSize,
                    child.ModifiedUtc.UtcDateTime.ToString("O", System.Globalization.CultureInfo.InvariantCulture)));
                if (recursive && child.IsDirectory)
                    queue.Enqueue(child.Path);
            }
        }
    }

    private static async Task RunCliPutAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var skipUnchanged = false;
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            var a = args[i];
            if (a.Equals("--skip-unchanged", StringComparison.OrdinalIgnoreCase))
                skipUnchanged = true;
            else if (a.StartsWith('-'))
                throw new ArgumentException($"Unknown option for put: {a}");
            else
                positional.Add(a);
        }
        if (positional.Count != 2)
            throw new ArgumentException("put requires: <local-path> <vault>:<remote-path> [--skip-unchanged]");

        var localPath = Path.GetFullPath(positional[0]);
        var (vaultSpec, remotePath, hasColon, rawRemote) = ParseVaultPathArg(positional[1]);
        if (!hasColon || vaultSpec.Length == 0)
            throw new ArgumentException("Destination must use <vault>:<remote-path> syntax.");

        var longLocal = FileHandles.LongPath(localPath);
        if (FileHandles.HasReparsePointInChain(localPath))
            throw new IOException($"Refusing to read through a reparse point or symbolic link: {localPath}");

        FileAttributes rootAttrs;
        try { rootAttrs = File.GetAttributes(longLocal); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new FileNotFoundException($"Local path not found: {localPath}", localPath);
        }
        if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to upload a reparse point or symbolic link: {localPath}");

        await using var backend = await OpenCliVaultAsync(vaultSpec, stderr, ct).ConfigureAwait(false);
        var uploaded = 0;
        var skipped = 0;

        if ((rootAttrs & FileAttributes.Directory) == 0)
        {
            var fileName = Path.GetFileName(localPath);
            string targetRemote;
            if (remotePath.Length == 0)
            {
                targetRemote = fileName;
            }
            else if (rawRemote.EndsWith('/') || rawRemote.EndsWith('\\'))
            {
                targetRemote = remotePath + "/" + fileName;
            }
            else
            {
                var probe = await backend.Vault.FindNowAsync(remotePath, ct).ConfigureAwait(false);
                targetRemote = probe is { IsDirectory: true } ? remotePath + "/" + fileName : remotePath;
            }

            if (await PutCliFileAsync(backend, localPath, targetRemote, skipUnchanged, ct).ConfigureAwait(false))
                uploaded++;
            else
                skipped++;
        }
        else
        {
            if (remotePath.Length > 0)
                await backend.AddDirectoryAsync(remotePath, ct).ConfigureAwait(false);

            var queue = new Queue<(string LocalDir, string RemoteDir)>();
            queue.Enqueue((localPath, remotePath));
            var enumOptions = new EnumerationOptions { RecurseSubdirectories = false, AttributesToSkip = 0 };
            while (queue.TryDequeue(out var cur))
            {
                var dirInfo = new DirectoryInfo(FileHandles.LongPath(cur.LocalDir));
                foreach (var entry in dirInfo.EnumerateFileSystemInfos("*", enumOptions).OrderBy(e => e.Name, StringComparer.Ordinal))
                {
                    if ((entry.Attributes & FileAttributes.ReparsePoint) != 0 || entry.LinkTarget is not null)
                    {
                        stderr.WriteLine($"Skipping reparse point: {entry.FullName}");
                        continue;
                    }
                    var childRemote = cur.RemoteDir.Length == 0 ? entry.Name : cur.RemoteDir + "/" + entry.Name;
                    if (entry is DirectoryInfo subDir)
                    {
                        await backend.AddDirectoryAsync(childRemote, ct).ConfigureAwait(false);
                        queue.Enqueue((subDir.FullName, childRemote));
                    }
                    else if (entry is FileInfo)
                    {
                        if (await PutCliFileAsync(backend, entry.FullName, childRemote, skipUnchanged, ct).ConfigureAwait(false))
                            uploaded++;
                        else
                            skipped++;
                    }
                }
            }
        }

        stdout.WriteLine($"put: {uploaded} uploaded, {skipped} skipped");
    }

    private static async Task<bool> PutCliFileAsync(
        NativeVaultBackend backend,
        string localFile,
        string remotePath,
        bool skipUnchanged,
        CancellationToken ct)
    {
        var longFile = FileHandles.LongPath(localFile);
        if ((File.GetAttributes(longFile) & FileAttributes.ReparsePoint) != 0)
            throw new IOException($"Refusing to upload a reparse point or symbolic link: {localFile}");
        var localInfo = new FileInfo(longFile);
        var existing = await backend.Vault.FindNowAsync(remotePath, ct).ConfigureAwait(false);
        if (existing is { IsDirectory: true })
            throw new IOException($"Remote path '{remotePath}' is a directory.");
        if (skipUnchanged && existing is { IsDirectory: false }
            && existing.Size == localInfo.Length
            && Math.Abs((DateTime.SpecifyKind(existing.ModifiedUtc, DateTimeKind.Utc) - localInfo.LastWriteTimeUtc).TotalSeconds) <= 2.0)
        {
            return false;
        }
        VaultEntry? expectedEntry = existing is { IsDirectory: false }
            ? new VaultEntry(existing.Path, false, existing.Size, new DateTimeOffset(DateTime.SpecifyKind(existing.ModifiedUtc, DateTimeKind.Utc)), existing.Version, existing.ObjectId)
            : null;
        await using var stream = new FileStream(longFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 65536, useAsync: true);
        await backend.PutVersionAsync(remotePath, stream, expectedEntry, localInfo.LastWriteTimeUtc, ct).ConfigureAwait(false);
        return true;
    }

    private static string SafeCliLocalChildPath(string baseDir, string leafName)
    {
        if (string.IsNullOrWhiteSpace(leafName)
            || leafName is "." or ".."
            || leafName.IndexOfAny(['/', '\\', ':']) >= 0)
            throw new IOException($"Unsafe remote entry name: '{leafName}'.");
        var baseFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDir));
        var combined = Path.GetFullPath(Path.Combine(baseFull, leafName));
        if (!combined.StartsWith(baseFull + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"Remote entry escapes destination directory: '{leafName}'.");
        return combined;
    }

    private static async Task RunCliGetAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith('-'))
                throw new ArgumentException($"Unknown option for get: {args[i]}");
            positional.Add(args[i]);
        }
        if (positional.Count != 2)
            throw new ArgumentException("get requires: <vault>:<remote-path> <local-path>");

        var (vaultSpec, remotePath, hasColon, _) = ParseVaultPathArg(positional[0]);
        if (!hasColon || vaultSpec.Length == 0)
            throw new ArgumentException("Source must use <vault>:<remote-path> syntax.");
        var localPath = Path.GetFullPath(positional[1]);
        if (FileHandles.HasReparsePointInChain(localPath))
            throw new IOException($"Refusing to write through a reparse point or symbolic link: {localPath}");

        await using var backend = await OpenCliVaultAsync(vaultSpec, stderr, ct).ConfigureAwait(false);
        var downloaded = 0;

        NativeVault.Entry? item = null;
        if (remotePath.Length > 0)
        {
            item = await backend.Vault.FindNowAsync(remotePath, ct).ConfigureAwait(false)
                ?? throw new FileNotFoundException($"Remote path not found: {remotePath}", remotePath);
        }

        if (item is { IsDirectory: false })
        {
            var destFile = Directory.Exists(FileHandles.LongPath(localPath))
                ? SafeCliLocalChildPath(localPath, item.Name)
                : localPath;
            await WriteCliDownloadedFileAsync(backend, item.Path, destFile, DateTime.SpecifyKind(item.ModifiedUtc, DateTimeKind.Utc), ct).ConfigureAwait(false);
            downloaded++;
        }
        else
        {
            var startRemote = item is null ? "" : item.Path;
            Directory.CreateDirectory(FileHandles.LongPath(localPath));
            var queue = new Queue<(string RemoteDir, string LocalDir)>();
            queue.Enqueue((startRemote, localPath));
            while (queue.TryDequeue(out var cur))
            {
                var children = await backend.ListChildrenNowAsync(cur.RemoteDir, ct).ConfigureAwait(false);
                foreach (var child in children.OrderBy(e => e.Path, StringComparer.Ordinal))
                {
                    var slash = child.Path.LastIndexOf('/');
                    var leaf = slash >= 0 ? child.Path[(slash + 1)..] : child.Path;
                    var destChild = SafeCliLocalChildPath(cur.LocalDir, leaf);
                    if (FileHandles.HasReparsePointInChain(destChild))
                        throw new IOException($"Refusing to write through a reparse point or symbolic link: {destChild}");
                    var longDest = FileHandles.LongPath(destChild);
                    if (child.IsDirectory)
                    {
                        Directory.CreateDirectory(longDest);
                        queue.Enqueue((child.Path, destChild));
                    }
                    else
                    {
                        await WriteCliDownloadedFileAsync(backend, child.Path, destChild, child.ModifiedUtc.UtcDateTime, ct).ConfigureAwait(false);
                        downloaded++;
                    }
                }
            }
        }

        stdout.WriteLine($"get: {downloaded} file(s) downloaded");
    }

    private static async Task WriteCliDownloadedFileAsync(
        NativeVaultBackend backend,
        string remotePath,
        string destFile,
        DateTime modifiedUtc,
        CancellationToken ct)
    {
        if (FileHandles.HasReparsePointInChain(destFile))
            throw new IOException($"Refusing to write through a reparse point or symbolic link: {destFile}");
        if (Path.GetDirectoryName(destFile) is { Length: > 0 } parentDir)
            Directory.CreateDirectory(FileHandles.LongPath(parentDir));
        if (FileHandles.HasReparsePointInChain(destFile))
            throw new IOException($"Refusing to write through a reparse point or symbolic link: {destFile}");

        var longDest = FileHandles.LongPath(destFile);
        await using (var fs = new FileStream(longDest, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, useAsync: true))
        {
            await backend.ReadFileAsync(remotePath, fs, ct).ConfigureAwait(false);
        }
        File.SetLastWriteTimeUtc(longDest, modifiedUtc);
    }

    private static async Task RunCliMvAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith('-'))
                throw new ArgumentException($"Unknown option for mv: {args[i]}");
            positional.Add(args[i]);
        }
        if (positional.Count != 2)
            throw new ArgumentException("mv requires: <vault>:<src-path> [<vault>:]<dst-path>");

        var (srcVault, srcPath, srcHasColon, _) = ParseVaultPathArg(positional[0]);
        if (!srcHasColon || srcVault.Length == 0 || srcPath.Length == 0)
            throw new ArgumentException("Source must use <vault>:<src-path> syntax.");

        var (dstVault, dstPath, dstHasColon, _) = ParseVaultPathArg(positional[1]);
        if (dstHasColon)
        {
            if (!string.Equals(dstVault, srcVault, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Moving items across different vaults is not supported.");
        }
        else
        {
            dstPath = NormalizeCliRemotePath(positional[1]);
        }
        if (dstPath.Length == 0)
            throw new ArgumentException("Destination path is required.");

        await using var backend = await OpenCliVaultAsync(srcVault, stderr, ct).ConfigureAwait(false);
        var srcItem = await backend.Vault.FindNowAsync(srcPath, ct).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"Remote path not found: {srcPath}", srcPath);
        var dstItem = await backend.Vault.FindNowAsync(dstPath, ct).ConfigureAwait(false);
        if (dstItem is { IsDirectory: true })
        {
            dstPath = dstItem.Path + "/" + srcItem.Name;
            dstItem = await backend.Vault.FindNowAsync(dstPath, ct).ConfigureAwait(false);
        }

        bool moved;
        if (dstItem is { IsDirectory: false } && !srcItem.IsDirectory)
        {
            if (string.IsNullOrEmpty(dstItem.Version))
                throw new InvalidOperationException($"Cannot safely replace '{dstItem.Path}': missing live version.");
            moved = await backend.ReplaceAsync(srcItem.Path, dstItem.Path, dstItem.Version, srcItem.ObjectId, srcItem.Version, ct).ConfigureAwait(false);
        }
        else
        {
            moved = await backend.MoveAsync(srcItem.Path, dstPath, srcItem.ObjectId, srcItem.Version, ct).ConfigureAwait(false);
        }
        if (!moved)
            throw new IOException($"Could not move '{srcItem.Path}' to '{dstPath}'.");
        stdout.WriteLine($"mv: {srcItem.Path} -> {dstPath}");
    }

    private static async Task RunCliRmAsync(string[] args, TextWriter stdout, TextWriter stderr, CancellationToken ct)
    {
        var positional = new List<string>();
        for (var i = 1; i < args.Length; i++)
        {
            if (args[i].StartsWith('-'))
                throw new ArgumentException($"Unknown option for rm: {args[i]}");
            positional.Add(args[i]);
        }
        if (positional.Count != 1)
            throw new ArgumentException("rm requires: <vault>:<remote-path>");

        var (vaultSpec, remotePath, hasColon, _) = ParseVaultPathArg(positional[0]);
        if (!hasColon || vaultSpec.Length == 0 || remotePath.Length == 0)
            throw new ArgumentException("Target must use <vault>:<remote-path> syntax.");

        await using var backend = await OpenCliVaultAsync(vaultSpec, stderr, ct).ConfigureAwait(false);
        var item = await backend.Vault.FindNowAsync(remotePath, ct).ConfigureAwait(false)
            ?? throw new FileNotFoundException($"Remote path not found: {remotePath}", remotePath);
        if (item.IsDirectory)
        {
            var dirId = await backend.DirectoryObjectIdAsync(item.Path, ct).ConfigureAwait(false);
            if (string.IsNullOrEmpty(dirId))
                throw new InvalidOperationException($"Cannot safely delete directory '{item.Path}': missing live directory ID.");
            var deleted = await backend.DeleteEmptyDirectoryAsync(item.Path, dirId, ct).ConfigureAwait(false);
            if (!deleted)
                throw new IOException($"Could not delete directory '{item.Path}' (directory is not empty or changed).");
        }
        else
        {
            if (string.IsNullOrEmpty(item.Version) || string.IsNullOrEmpty(item.ObjectId))
                throw new InvalidOperationException($"Cannot safely delete '{item.Path}': missing live version or object ID.");
            var deleted = await backend.DeleteVersionAsync(item.Path, item.Version, item.ObjectId, ct).ConfigureAwait(false);
            if (!deleted)
                throw new IOException($"Could not delete '{item.Path}' (version conflict).");
        }
        stdout.WriteLine($"rm: {item.Path}");
    }

#if !STORE_BUILD
    /// <summary>
    /// Maintainer CLI helper (<c>--build-demo-vault &lt;inputDir&gt; &lt;outputDir&gt; [--prefetch &lt;relPlainPath&gt;]...</c>):
    /// creates a fresh Cryptomator Format 8 vault with password <c>"demo"</c>, encrypts all plaintext files/folders
    /// from <paramref name="inputDir"/>, resolves any <paramref name="prefetchPlaintextPaths"/> to their encrypted
    /// <c>.c9r</c> paths, and writes a deterministic ciphertext-only <c>manifest.json</c>.
    /// </summary>
    internal static async Task BuildDemoVaultAsync(string inputDir, string outputDir, TextWriter stdout, IReadOnlyList<string>? prefetchPlaintextPaths = null)
    {
        static string NormalizeComparablePath(string path)
        {
            var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (full.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase)) return @"\\" + full[8..];
            if (full.StartsWith(@"\\?\", StringComparison.Ordinal)) return full[4..];
            return full;
        }
        var sourceRoot = NormalizeComparablePath(inputDir);
        var outputRoot = NormalizeComparablePath(outputDir);
        if (!Directory.Exists(sourceRoot))
            throw new DirectoryNotFoundException($"Input directory was not found: {sourceRoot}");
        if (string.Equals(sourceRoot, outputRoot, StringComparison.OrdinalIgnoreCase)
            || sourceRoot.StartsWith(outputRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            || outputRoot.StartsWith(sourceRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Input and output directories must not overlap: input={sourceRoot}, output={outputRoot}");

        // Wipe existing output directory safely without recursive Directory.Delete (ArchitectureInvariantTests).
        if (Directory.Exists(outputRoot))
        {
            var existingFolders = CryptDrive.Upload.LocalCleanup.FoldersOf(outputRoot);
            foreach (var folder in existingFolders)
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    if (file.LinkTarget is null && file.IsReadOnly) file.IsReadOnly = false;
                    file.Delete();
                }
            }
            CryptDrive.Upload.LocalCleanup.RemoveEmptyFolders(existingFolders);
        }
        Directory.CreateDirectory(outputRoot);

        using (var createStorage = new LocalVaultStorage(outputRoot))
            CryptDrive.Crypto.CryptomatorVaultCreator.Create(createStorage, "demo");

        var key = CryptDrive.Crypto.VaultKeys.UnlockWithPassword(outputRoot, "demo");
        var encryptedInputCount = 0;
        var prefetchCipherPaths = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            using var vault = new NativeVault(new LocalVaultStorage(outputRoot), key);
            var dirs = new Queue<(string FullPath, string RelativePath)>();
            dirs.Enqueue((sourceRoot, ""));
            while (dirs.TryDequeue(out var current))
            {
                var info = new DirectoryInfo(current.FullPath);
                foreach (var childDir in info.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
                {
                    if (childDir.LinkTarget is not null) continue;
                    var rel = current.RelativePath.Length == 0 ? childDir.Name : current.RelativePath + "/" + childDir.Name;
                    await vault.EnsureDirectoryAsync(rel, CancellationToken.None).ConfigureAwait(false);
                    dirs.Enqueue((childDir.FullName, rel));
                }
                foreach (var childFile in info.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
                {
                    if (childFile.LinkTarget is not null) continue;
                    var rel = current.RelativePath.Length == 0 ? childFile.Name : current.RelativePath + "/" + childFile.Name;
                    await using var stream = new FileStream(childFile.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, useAsync: true);
                    await vault.WriteAsync(rel, stream, CancellationToken.None, childFile.LastWriteTimeUtc, stream.Length).ConfigureAwait(false);
                    encryptedInputCount++;
                }
            }

            if (prefetchPlaintextPaths is { Count: > 0 })
            {
                foreach (var rawPlain in prefetchPlaintextPaths)
                {
                    var normalizedPlain = NativeVault.Normalize(rawPlain);
                    var cipherPath = vault.CiphertextFile(normalizedPlain);
                    if (cipherPath is null)
                        throw new FileNotFoundException($"Prefetch target was not found in the built demo vault: {rawPlain}", normalizedPlain);
                    prefetchCipherPaths.Add(cipherPath.Replace('\\', '/').Trim('/'));
                }
            }
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
        }

        // Collect all encrypted files (zero plaintext names) in deterministic ordinal order for manifest.json.
        var manifestFiles = new List<HttpDemoVaultStorage.ManifestFile>();
        var outDirs = new Queue<string>();
        outDirs.Enqueue(outputRoot);
        while (outDirs.TryDequeue(out var dir))
        {
            var info = new DirectoryInfo(dir);
            foreach (var sub in info.EnumerateDirectories().OrderBy(d => d.Name, StringComparer.Ordinal))
            {
                if (sub.LinkTarget is not null) continue;
                outDirs.Enqueue(sub.FullName);
            }
            foreach (var file in info.EnumerateFiles().OrderBy(f => f.Name, StringComparer.Ordinal))
            {
                if (file.LinkTarget is not null) continue;
                var rel = Path.GetRelativePath(outputRoot, file.FullName).Replace('\\', '/');
                if (string.Equals(rel, "manifest.json", StringComparison.OrdinalIgnoreCase)) continue;
                manifestFiles.Add(new HttpDemoVaultStorage.ManifestFile(
                    rel,
                    file.Length,
                    DateTime.SpecifyKind(file.LastWriteTimeUtc, DateTimeKind.Utc),
                    prefetchCipherPaths.Contains(rel)));
            }
        }
        manifestFiles.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));

        var manifestPath = Path.Combine(outputRoot, "manifest.json");
        var json = System.Text.Json.JsonSerializer.Serialize(
            new HttpDemoVaultStorage.ManifestDocument(manifestFiles),
            new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
        await File.WriteAllTextAsync(manifestPath, json + "\n", new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);

        stdout.WriteLine($"Built encrypted demo vault: {encryptedInputCount} source file(s), {manifestFiles.Count} encrypted manifest entries ({prefetchCipherPaths.Count} prefetch) -> {manifestPath}");
    }
#endif
}
