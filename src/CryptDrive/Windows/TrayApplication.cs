using System.Windows.Threading;
using CryptDrive.Upload;
using Forms = System.Windows.Forms;

namespace CryptDrive.Windows;

/// <summary>How CryptDrive.exe was started.</summary>
public enum TrayStartMode
{
    /// <summary>At sign-in: only the notification-area icon.</summary>
    Hidden,
    /// <summary>"gui": open CryptDrive's own window.</summary>
    Window,
    /// <summary>Double-clicked: CryptDrive's explorer opens on the first vault (CryptDrive's window when there is none yet).</summary>
    Open
}

/// <summary>
/// Runs one Explorer bridge per vault with a notification-area icon, its OneDrive-like flyout (what is moving, the
/// space, the vaults, the commands; <see cref="TrayFlyoutWindow"/>) and CryptDrive's settings window (the vaults and
/// their settings, the mirrors, the account, general). What the icon's left click, right click and double-click do is
/// chosen in "全般" (<see cref="TrayClickSettings"/>, <see cref="TrayClickGate"/>). The UI runs as a WPF application with
/// Windows 11's Fluent theme; the tray icon itself is WinForms.
/// </summary>
public sealed class TrayApplication : IDisposable
{
    private const string MutexName = @"Local\CryptDrive.Tray";
    private const string ShowEventName = @"Local\CryptDrive.ShowWindow";
    private const string RequestEventName = @"Local\CryptDrive.Request";
    private readonly System.Windows.Application _app;
    private readonly Forms.NotifyIcon _tray;
    private readonly System.Drawing.Icon _idleIcon = AppIcon.LoadSmall();
    private readonly System.Drawing.Icon _busyIcon = AppIcon.LoadSmallSyncing();
    private readonly CryptDriveWindow _window;
    private readonly System.Windows.Interop.HwndSource? _windowSource;
    private readonly TransferShutdownGuard _shutdownGuard;
    private readonly Func<VaultProfile, CancellationToken, Action<CloudFilesProvider?>, Task> _bridge;
    private readonly Dictionary<string, Bridge> _bridges = new();
    private readonly object _providersGate = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CloudFilesProvider> _providers = new();
    private readonly EventWaitHandle _showEvent;
    private readonly EventWaitHandle _quitEvent;
    private readonly EventWaitHandle _requestEvent;
    private readonly DispatcherTimer _signalTimer;
    private readonly SemaphoreSlim _applying = new(1, 1);
    private readonly TrayFlyoutWindow _flyout;
    private readonly TrayClickGate _clicks;
    /// <summary>Windows' double-click time after a first left click (when a double-click has an action of its own).</summary>
    private readonly DispatcherTimer _clickWait;
    /// <summary>The second line of the tooltip (what CryptDrive is doing).</summary>
    private string _status = Loc.T("起動しています");
    private bool _busy;
    private bool _exiting;
    private bool _disposed;
    /// <summary>The handlers of other classes' static events, taken off again when the tray goes (none outlives it).</summary>
    private readonly Action _languageChanged, _googleChanged, _licenseChanged;
    private readonly Action<CryptDrive.Google.GoogleAccountChange> _accountChanged;

    /// <summary>A running bridge and the vault settings it was started with.</summary>
    private sealed record Bridge(VaultProfile Vault, CancellationTokenSource Stop, Task Task);

    private TrayApplication(System.Windows.Application app, TrayStartMode mode, Func<VaultProfile, CancellationToken, Action<CloudFilesProvider?>, Task> bridge, string[]? request)
    {
        _app = app;
        _bridge = bridge;
        // Create cross-process wait handles early so another CryptDrive.exe started right after Mutex acquisition can signal immediately.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        _quitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\CryptDrive.Quit");
        _requestEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RequestEventName);
        _window = new CryptDriveWindow(id => _providers.GetValueOrDefault(id), SnapshotProviders);
        // Ensure a Win32 HWND even when started hidden so ShutdownBlockReasonCreate and WM_QUERYENDSESSION/WM_ENDSESSION work reliably.
        var windowHwnd = new System.Windows.Interop.WindowInteropHelper(_window).EnsureHandle();
        _shutdownGuard = new TransferShutdownGuard(
            () => _window.HasUnfinishedTransfers,
            () => _exiting,
            ShutdownTargetHandles,
            EndSession);
        _windowSource = System.Windows.Interop.HwndSource.FromHwnd(windowHwnd);
        _windowSource?.AddHook(_shutdownGuard.HandleWindowMessage);
        _tray = new Forms.NotifyIcon { Icon = _idleIcon, Text = Tooltip(), Visible = true };
        _flyout = new TrayFlyoutWindow(_window, new TrayFlyoutActions(
            OpenSettings: ShowWindow,
            OpenPage: page => _window.Show(page),
            Exit: () => _ = ExitAsync(ask: true),
            OpenPrimaryVault: Open,
            // (a line of "最近のアクティビティ": its folder, with the item selected for 📁)
            OpenExplorer: (vaultId, path, select) => _window.OpenExplorer(vaultId, path, selectItemPath: select),
            OpenVaultFile: (vaultId, path) => _ = _window.OpenVaultFileAsync(vaultId, path)));
        // The clicks do what "全般" says (left and right: the progress, double-click: CryptDrive's explorer at first). With
        // a double-click action, a left click waits Windows' double-click time first, so a double-click never shows the
        // single click's action on the way.
        _clicks = new TrayClickGate(() => TrayClickSettings.From(AppSettings.Load()));
        _clickWait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Math.Max(1, Forms.SystemInformation.DoubleClickTime)) };
        _clickWait.Tick += (_, _) => Apply(_clicks.WaitOver());
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) Apply(_clicks.LeftClick(_flyout.IsOpenOrJustClosed));
            else if (e.Button == Forms.MouseButtons.Right) Apply(_clicks.RightClick(_flyout.IsOpenOrJustClosed));
        };
        _tray.MouseDoubleClick += (_, e) =>
        {
            if (e.Button == Forms.MouseButtons.Left) Apply(_clicks.LeftDoubleClick(_flyout.IsOpenOrJustClosed));
        };
        _window.ActivityChanged += activity =>
        {
            _busy = activity.IsBusy;
            _tray.Icon = activity.IsBusy ? _busyIcon : _idleIcon;
            SetStatus(activity.IsBusy ? activity.Summary : Loc.T("保管庫を表示しています"));
            _shutdownGuard.Update();
        };
        _window.Notify += (title, text) =>
        {
            if (!_window.IsVisible || !_window.IsActive) ShowBalloon(title, text);
        };
        _window.SettingsChanged += () => _ = ApplyVaultsAsync();
        // (what waits for a vault's bridge to stop before its folder is emptied: the settings applied, on this thread)
        _window.BridgesSettled = () => _app.Dispatcher.InvokeAsync(() => ApplyVaultsAsync(failWhenUnread: true)).Task.Unwrap();
        _window.ExitRequested += () => _ = ExitAsync(ask: false);
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        _signalTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _signalTimer.Tick += async (_, _) =>
        {
            if (_exiting) return;
            if (_showEvent.WaitOne(0)) ShowWindow();
            if (_quitEvent.WaitOne(0)) { await ExitAsync(ask: false); return; }
            if (_requestEvent.WaitOne(0)) foreach (var pending in TakeRequests()) Handle(pending);
        };
        // Start _signalTimer after StartAfterLicenseAsync finishes initial license wait so early IPC requests
        // (such as "explore") are not prematurely downgraded to unlicensed before StoreLicense.InitializeAsync resolves.
        // Files opened read-only from the explorer last time (a program still had them open then) go now.
        _ = Task.Run(Explorer.OpenedFiles.CleanUp);
        // Durable add-on license changed (initial Store read completed, or purchase completed): clean up trial demo data, refresh UI and start bridges.
        _licenseChanged = () => _app.Dispatcher.BeginInvoke(() =>
        {
            if (_exiting) return;
            if (StoreLicense.IsLicensed)
            {
                _window.CloseDemoExplorers();
                _ = Task.Run(DemoVault.LockAndCleanUpOnLicense);
            }
            _window.RefreshInBackground();
            _ = ApplyVaultsAsync();
        });
        StoreLicense.Changed += _licenseChanged;
        // Signed in or out, or Google no longer takes the sign-in kept (revoked, expired): the pages follow, and a
        // sign-in lost on its own is told (otherwise every request of the Explorer folders failed without a word, fable #13).
        _googleChanged = () => _app.Dispatcher.BeginInvoke(() =>
        {
            if (!_exiting) _window.RefreshInBackground();
        });
        CryptDrive.Google.GoogleAuth.Changed += _googleChanged;
        // An account added, signed in again, needing a sign-in again or signed out (案A): the pages follow, the bridges of
        // that account's vaults start or stop at once, and an account signed in again lets its vaults open by themselves
        // again (P1-6). A sign-in Google no longer takes is told, naming the account (otherwise every request of its
        // Explorer folders failed without a word, fable #13).
        _accountChanged = change => _app.Dispatcher.BeginInvoke(() =>
        {
            if (_exiting) return;
            // An account lost (removed on a reload, or demoted by a refresh: post-audit P0-2b): the keys it admitted leave
            // memory before anything else, even when a later change restored it meanwhile; a confirmed removal forgets its
            // storages and space too. Its own holds are then released by the current matching sign-in, if there is one.
            if (change.State is CryptDrive.Google.GoogleAccountState.Removed or CryptDrive.Google.GoogleAccountState.NeedsReauth)
            {
                SuspendLostAccount(change, AppSettings.Load().Vaults, CryptDrive.Google.GoogleAccounts.Current.Sessions);
                if (change.State == CryptDrive.Google.GoogleAccountState.Removed)
                {
                    CryptDrive.Vault.VaultStorage.Evict(change.Key);
                    DriveSpace.Forget(change.Key);
                }
                if (CryptDrive.Google.GoogleAccounts.Current.Find(change.Key) is { IsActive: true }) _window.AccountSignedIn(change.Key);
            }
            if (change.State == CryptDrive.Google.GoogleAccountState.Active) _window.AccountSignedIn(change.Key);
            if (StoreLicense.IsLicensed && change.Kind == CryptDrive.Google.GoogleAccountChangeKind.NeedsReauth)
            {
                var sign = Loc.T("Google にログインしてください（CryptDrive ウィンドウの「アカウント」）。");
                SetStatus(sign);
                ShowBalloon(change.Email.Length > 0 ? change.Email : "CryptDrive", sign);
            }
            _window.RefreshInBackground();
            _ = ApplyVaultsAsync();
        });
        CryptDrive.Google.GoogleAccounts.Changed += _accountChanged;
        SetStatus(Loc.T("保管庫を表示しています"));
        // Another language chosen in "全般": the tooltip follows (the flyout and the windows follow on their own).
        _languageChanged = () => _app.Dispatcher.BeginInvoke(() =>
        {
            SetStatus(_busy ? _window.Activity.Summary : Loc.T("保管庫を表示しています"));
            _shutdownGuard.Update();
        });
        Loc.Changed += _languageChanged;
        // Windows signs out, restarts or shuts down: block with an OS shutdown warning while transfers are unfinished
        // (if the user or another app cancels shutdown, transfers continue; EndSession() only runs on confirmed
        // WM_ENDSESSION(wParam != 0) via _shutdownGuard or Dispatcher.ShutdownStarted, never during WM_QUERYENDSESSION).
        _app.SessionEnding += (_, e) =>
        {
            if (_shutdownGuard.ShouldCancelSessionEnding()) e.Cancel = true;
        };
        _app.Dispatcher.ShutdownStarted += (_, _) => EndSession();
        if (mode == TrayStartMode.Window && request is null) _app.Dispatcher.BeginInvoke(DispatcherPriority.Send, ShowWindow);
        _ = StartAfterLicenseAsync(mode, request);
    }

    /// <summary>
    /// Initializes the Store durable add-on license check (bounded to 5 seconds so startup never stalls; a late completion
    /// still triggers <see cref="StoreLicense.Changed"/>) before auto-unlocking/mounting vaults or acting on startup open/CLI requests.
    /// </summary>
    private async Task StartAfterLicenseAsync(TrayStartMode mode, string[]? request)
    {
        try
        {
            try { await StoreLicense.InitializeAsync().WaitAsync(TimeSpan.FromSeconds(5)); }
            catch (TimeoutException) { Console.Error.WriteLine("Initial Store license read did not finish within 5 seconds; continuing in background."); }
            if (_exiting) return;
            if (StoreLicense.IsLicensed) _ = Task.Run(DemoVault.LockAndCleanUpOnLicense);
            await ApplyVaultsAsync();
            if (_exiting) return;
            if (request is not null) Handle(request);
            else if (mode == TrayStartMode.Open) Open();
            // Drain any CLI requests queued during startup before _signalTimer ticks.
            foreach (var pending in TakeRequests()) Handle(pending);
        }
        finally
        {
            if (!_exiting) _signalTimer.Start();
        }
    }

    private CloudFilesProvider[] SnapshotProviders()
    {
        lock (_providersGate) return _providers.Values.ToArray();
    }

    // Requests ("cryptdrive settings", "cryptdrive explore"…) passed from other CryptDrive.exe processes: a file each,
    // one line per argument.
    internal static string RequestFolder => AppSettings.SandboxFolder is { Length: > 0 } sandbox
        ? Path.Combine(sandbox, "requests")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive", "requests");

    private static void WriteRequest(string[] request)
    {
        Directory.CreateDirectory(RequestFolder);
        File.WriteAllLines(Path.Combine(RequestFolder, Guid.NewGuid().ToString("N") + ".txt"), request);
    }

    private static List<string[]> TakeRequests()
    {
        var requests = new List<string[]>();
        if (!Directory.Exists(RequestFolder)) return requests;
        foreach (var file in Directory.EnumerateFiles(RequestFolder, "*.txt").OrderBy(File.GetCreationTimeUtc).ToArray())
        {
            try
            {
                requests.Add(File.ReadAllLines(file));
                File.Delete(file);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Could not read the request {file}: {error.Message}"); }
        }
        return requests;
    }

    /// <summary>
    /// "add-vault" opens the page for adding a vault; "settings [vault folder]" opens the window on the vaults (on that vault's page);
    /// "explore [vault name]" opens CryptDrive's explorer (on that vault).
    /// </summary>
    private void Handle(string[] request)
    {
        if (request.Length == 0) return;
        // A "cryptdrive:" link (the Google sign-in's page: "CryptDrive を開く"): the window to the front, as it is.
        if (request[0] == UriProtocol.ActivateRequest)
        {
            if (!StoreLicense.IsLicensed && (request.Length < 2 || request[1] != "auth-complete"))
            {
                _window.Show(CryptDriveWindow.Page.Vaults);
                CryptDriveWindow.ComeToFront(_window);
                return;
            }
            _window.BringForwardFromBrowser();
            return;
        }
        // (with no vault yet, or while unlicensed, "保管庫" shows the onboarding card)
        if (request[0] == "add-vault")
        {
            _window.Show(!StoreLicense.IsLicensed || AppSettings.Load().Vaults.Count == 0 ? CryptDriveWindow.Page.Vaults : CryptDriveWindow.Page.AddVault);
            return;
        }
        if (request[0] == "explore")
        {
            if (!StoreLicense.IsLicensed) { _window.Show(CryptDriveWindow.Page.Vaults); return; }
            var named = request.Length > 1 ? AppSettings.Load().Vaults.FirstOrDefault(vault => vault.Name.Equals(request[1], StringComparison.CurrentCultureIgnoreCase)) : null;
            _window.OpenExplorer(named?.Id);
            return;
        }
        // The settings were changed by a command (such as add-drive-vault): read them again. And the sign-in: a command may
        // have signed in ("sign-in" of an AI agent's setup), which this running CryptDrive had not followed until it was
        // started again (final audit T1-14).
        if (request[0] == "reload")
        {
            // (signed in or out, or as another account: the space and the Drive's vaults remembered of the old sign-in go,
            // as after a sign-in in the window; post-fix S-3)
            if (ReloadGoogleSignIn()) _window.GoogleSignInReloaded();
            _window.ApplySettings();
            return;
        }
        string? folder = null;
        if (request.Length > 1 && !string.IsNullOrWhiteSpace(request[1]))
        {
            try { folder = Path.GetFullPath(request[1]).TrimEnd('\\'); }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException)
            {
                Console.Error.WriteLine($"Ignoring invalid folder path in request: {AppLog.Describe(error)}");
            }
        }
        var vault = folder is null ? null : AppSettings.Load().Vaults.FirstOrDefault(vault =>
            vault.SyncFolder.Length > 0 && Path.GetFullPath(vault.SyncFolder).TrimEnd('\\').Equals(folder, StringComparison.OrdinalIgnoreCase));
        _window.Show(CryptDriveWindow.Page.Vaults, vault?.Id);
    }

    /// <summary>
    /// The Google accounts kept on this PC read again (another CryptDrive.exe signed in or out, 案A: each account's record
    /// on its own; an account signed out elsewhere goes with its storages only). Returns whether anything changed.
    /// </summary>
    private static bool ReloadGoogleSignIn()
    {
        try
        {
            var before = CryptDrive.Google.GoogleAccounts.All.Select(session => session.Key).ToHashSet();
            var changed = CryptDrive.Google.GoogleAccounts.Current.Reload();
            foreach (var gone in before.Where(key => CryptDrive.Google.GoogleAccounts.Current.Find(key) is null))
                CryptDrive.Vault.VaultStorage.Evict(gone);
            return changed;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Console.Error.WriteLine($"Could not read the Google sign-in again: {AppLog.Describe(error)}");
            return false;
        }
    }

    /// <summary>
    /// Starts a bridge for every vault shown in Windows Explorer and stops the bridges of vaults that were
    /// removed, renamed or moved. Registrations of folders no longer used are removed from Explorer.
    /// </summary>
    private async Task ApplyVaultsAsync(bool failWhenUnread = false)
    {
        await _applying.WaitAsync();
        try { await ApplyVaultsCoreAsync(failWhenUnread); }
        finally { _applying.Release(); }
    }

    /// <summary>
    /// The vaults of an account lost (post-audit P0-2b: removed, seen on a reload, or demoted by a refresh): their keys
    /// leave memory, also the keys that account admitted whatever their profile says now, and they wait for it; a vault
    /// bound to another account is left alone. Taken from the change's own identity (a removed account is no longer in
    /// the registry). The keys kept on this PC and the user's own locks stay.
    /// </summary>
    internal static void SuspendLostAccount(CryptDrive.Google.GoogleAccountChange change, IReadOnlyList<VaultProfile> vaults,
        IReadOnlyList<CryptDrive.Google.GoogleAccountSession> sessions)
    {
        if (change.State is not (CryptDrive.Google.GoogleAccountState.Removed or CryptDrive.Google.GoogleAccountState.NeedsReauth)) return;
        var own = vaults.Where(vault => CryptDrive.Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder)
                                        && (VaultAccounts.Resolve(vault, sessions) is VaultAccount.Waiting waiting && waiting.Session.Key == change.Key
                                            || VaultAccounts.Recorded(vault) is { } recorded && change.Identity is { } previous && VaultAccounts.SameRecordedAccount(recorded, previous)))
            .Where(vault => VaultAccounts.Resolve(vault, sessions) is not VaultAccount.Bound bound || bound.Session.Key == change.Key)
            .ToList();
        NativeUnlock.SuspendForAccount(own, change.Key);
    }

    /// <summary>
    /// Starts a bridge's provider and publishes it only while it is still wanted and its account's admission is still the
    /// one it was prepared under (post-audit P0-2a): checked before the start, inside it right before Windows is told
    /// about the folder (the provider's <c>canConnect</c>), and again before publication, which runs under the account's
    /// admission. A vault on this PC (no session) is checked against the stop and <paramref name="stillWanted"/> only.
    /// </summary>
    internal static bool StartBridgeIfCurrent(CryptDrive.Google.GoogleAccountSession? session,
        CryptDrive.Google.GoogleAccountSession.Admission? admission, CancellationToken stop,
        Func<bool> stillWanted, Action start, Action publish)
    {
        if (stop.IsCancellationRequested || !stillWanted()) return false;
        if (session is null)
        {
            start();
            if (stop.IsCancellationRequested || !stillWanted()) return false;
            publish();
            return true;
        }
        if (admission is not { } expected) return false;
        if (!session.TryAdmit(expected, () => true, out _)) return false;
        start();
        if (stop.IsCancellationRequested || !stillWanted()) return false;
        return session.TryAdmit(expected, () =>
        {
            if (stop.IsCancellationRequested) return false;
            publish();
            return true;
        }, out var published) && published;
    }

    private async Task ApplyVaultsCoreAsync(bool failWhenUnread = false)
    {
        if (_exiting)
        {
            if (failWhenUnread)
            {
                bool any;
                lock (_bridges) any = _bridges.Count > 0;
                if (any) throw new IOException("CryptDrive is exiting; bridges are still stopping.");
            }
            return;
        }
        var current = AppSettings.Load();
        if (current.Unread)
        {
            if (failWhenUnread) throw new IOException("settings.json could not be read.");
            return;
        }
        var all = current.Vaults;
        if (StoreLicense.IsLicensed) _ = NativeUnlock.WarmUpAsync(all);
        var shown = all.Where(vault => vault.ExplorerSync && vault.SyncFolder.Length > 0).ToList();
        // A vault mirrored to folders of this PC runs too, shown in Explorer or not.
        // (another Google account's vaults wait until that account is signed in again: its sign-in would only be refused)
        var wanted = all.Where(WantsBridge).ToDictionary(vault => vault.Id);
        // Each vault shown in Explorer is an entry of its own in the navigation pane (the single "CryptDrive" entry of
        // earlier versions goes), while it is unlocked only: a locked vault's folder is taken out of Explorer by its bridge
        // (LockedExplorerFolder), also right after start and while unlicensed. (Only the
        // keys already in memory are asked about here: nothing is read from the Credential Manager or Google Drive. A vault
        // unlocked by itself a moment later is shown by its bridge, CloudFilesProvider.Start.)
        // (案A: and only while the vault's own Google account is signed in: never shown for an account signed out, E-6)
        try { ShellSyncRootRegistration.SetVaultFolders(StoreLicense.IsLicensed ? shown.Where(vault => NativeUnlock.HasKeyInMemory(vault) && CryptDrive.Google.GoogleAccount.IsVaultAccountSignedIn(vault)).Select(vault => vault.SyncFolder).ToList() : []); }
        catch (Exception error) { Console.Error.WriteLine($"Could not update the navigation pane: {error.Message}"); }
        List<Bridge> stopping;
        // (a vault bound to another account than its bridge was started with is started again, M-17; only an account filled
        // in where none was recorded, the same one, leaves it running)
        lock (_bridges) stopping = _bridges.Values.Where(running => !wanted.TryGetValue(running.Vault.Id, out var vault) || vault != running.Vault || AccountChanged(running.Vault, vault)).ToList();
        // Post-audit P0-2a: every stopping bridge stays owned (in _bridges) until its teardown is confirmed: first all are
        // told to stop, then each is joined (disconnected from Windows, its workers drained) and only then let go. One that
        // cannot confirm its teardown stays, is never replaced with a new connection, and fails the caller waiting for the
        // bridges to settle (a sign-out then keeps its grant).
        foreach (var running in stopping) SafeCancel(running.Stop);
        var unsettled = new List<Exception>();
        foreach (var running in stopping)
        {
            try { await running.Task; }
            catch (BridgeTeardownException error)
            {
                Console.Error.WriteLine($"{AppLog.Redacted(running.Vault.Id)}: the bridge's teardown is not confirmed: {AppLog.Describe(error)}");
                unsettled.Add(error);
                continue;
            }
            catch (Exception error) { Console.Error.WriteLine($"{AppLog.Describe(error)} {error.StackTrace}"); }
            lock (_bridges)
                if (_bridges.TryGetValue(running.Vault.Id, out var owned) && ReferenceEquals(owned, running)) _bridges.Remove(running.Vault.Id);
            lock (_providersGate) _providers.TryRemove(running.Vault.Id, out _);
            running.Stop.Dispose();
        }
        if (_exiting)
        {
            if (unsettled.Count > 0) throw new BridgeTeardownException(unsettled);
            return;
        }
        // (what is wanted is looked at again from the states now: an account may have signed out while the bridges stopped)
        var latest = AppSettings.Load();
        if (latest.Unread)
        {
            if (unsettled.Count > 0) throw new BridgeTeardownException(unsettled);
            if (failWhenUnread) throw new IOException("settings.json could not be read.");
            return;
        }
        wanted = latest.Vaults.Where(WantsBridge).ToDictionary(vault => vault.Id);
        List<string> keep, runningIds;
        lock (_bridges)
        {
            foreach (var vault in wanted.Values.Where(vault => !_bridges.ContainsKey(vault.Id))) _bridges[vault.Id] = Start(vault);
            keep = _bridges.Values.Where(bridge => bridge.Vault.ExplorerSync).Select(bridge => bridge.Vault.SyncFolder).ToList();
            runningIds = _bridges.Keys.ToList();
        }
        if (string.IsNullOrEmpty(AppSettings.SandboxFolder))
        {
            await Task.Run(() =>
            {
                try { ShellSyncRootRegistration.RemoveStaleRegistrations(keep); }
                catch (Exception error) { Console.Error.WriteLine($"{AppLog.Describe(error)} {error.StackTrace}"); }
                // The empty folders of vaults no longer shown (taken off the list, or turned off) are removed too.
                try { VaultCatalog.RemoveEmptyLeftoverFolders(VaultCatalog.DefaultSyncParent, all.Where(vault => vault.ExplorerSync || runningIds.Contains(vault.Id))); }
                catch (Exception error) { Console.Error.WriteLine($"{AppLog.Describe(error)} {error.StackTrace}"); }
            });
        }
        if (unsettled.Count > 0) throw new BridgeTeardownException(unsettled);
    }

    /// <summary>
    /// Whether a vault runs a bridge: shown in Windows Explorer, and not another Google account's (its sign-in
    /// would only be refused), nor in a cloud of a later version (nothing of it can be opened here, final audit T1-13).
    /// </summary>
    internal static bool WantsBridge(VaultProfile vault) =>
        vault.ExplorerSync && vault.SyncFolder.Length > 0
        // (案A: a vault whose account is on this PC, signed in or waiting for a sign-in again: its bridge waits and
        // connects the moment it is; a signed-out account's vaults, and those whose account is not known yet, run none.
        // While unlicensed, NativeUnlock.Key returns null so the bridge stays locked and hides via HideWhileLocked
        // instead of RemoveStaleRegistrations raw-unregistering the SyncRoot.)
        && VaultAccounts.Resolve(vault) is VaultAccount.Bound or VaultAccount.Waiting or VaultAccount.NotGoogle
        && !CryptDrive.Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder);

    /// <summary>
    /// Whether an ending bridge takes its vault's Explorer folder out of Explorer on its way out, as a locked vault's
    /// (<see cref="LockedExplorerFolder.HideWhileLocked"/>, Fable V-1): a folder it showed in this run and has not hidden
    /// since, while the vault is no longer to be shown: its key left memory (locked, or held for its account), or its
    /// Google account is no longer signed in for it (a sign-out stops the bridge the moment it begins, before its loop
    /// could look again and hide the folder: the placeholders, a list of the vault's names, stayed in the folder). A vault
    /// still unlocked with its account (its settings changed, CryptDrive quits) is left as it is. Called only after the
    /// bridge's provider disconnected.
    /// </summary>
    internal static bool LeavesExplorerWhenStopped(VaultProfile vault, bool shownSinceHidden) =>
        shownSinceHidden && vault.ExplorerSync && vault.SyncFolder.Length > 0
        && (!NativeUnlock.HasKeyInMemory(vault)
            || CryptDrive.Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder) && VaultAccounts.BridgeSession(vault) is null);

    /// <summary>Whether a vault's account changed since its bridge started (an account filled in where none was is no change).</summary>
    internal static bool AccountChanged(VaultProfile running, VaultProfile now) =>
        VaultAccounts.Recorded(running) is { } before && (VaultAccounts.Recorded(now) is not { } after || !VaultAccounts.SameRecordedAccount(before, after));

    private Bridge Start(VaultProfile vault)
    {
        var stop = new CancellationTokenSource();
        var task = Task.Run(async () =>
        {
            try
            {
                // Started from the startup apps, CryptDrive can run before the drive of its folders (such as a virtual disk) is
                // mounted. (The folder itself is made by the bridge once the vault is unlocked: a locked vault's folder may
                // have been removed, with nothing of this PC left in it.)
                if (vault.ExplorerSync && vault.SyncFolder.Length > 0)
                    while (Path.GetPathRoot(vault.SyncFolder) is { } drive && !Directory.Exists(drive)) await Task.Delay(TimeSpan.FromSeconds(2), stop.Token);
                await _bridge(vault, stop.Token, provider =>
                {
                    lock (_providersGate)
                    {
                        if (provider is null) _providers.TryRemove(vault.Id, out _);
                        else _providers[vault.Id] = provider;
                    }
                    // The vault's line ("Googleドライブに接続しています…") and its "エクスプローラーで開く" follow at once,
                    // without waiting for something else to build the page again. (Connected: the vault was reached with the
                    // account signed in now, and a vault of an earlier version gets that account's address: final audit T1-8.)
                    _ = _app.Dispatcher.BeginInvoke(() =>
                    {
                        if (provider is not null) _window.BackfillAccountEmails();
                        _window.RefreshInBackground();
                    });
                });
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
            // (a teardown that could not be confirmed while stopping is the caller's to know: never taken for a stop)
            catch (Exception error) when (error is not BridgeTeardownException)
            {
                Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the bridge stopped: {AppLog.Describe(error)}");
                _ = _app.Dispatcher.BeginInvoke(() =>
                {
                    if (_exiting) return;
                    SetStatus(Loc.F("{0} に接続できません", vault.Name));
                    ShowBalloon(Loc.F("{0} に接続できません", vault.Name), error.Message);
                });
            }
        });
        return new Bridge(vault, stop, task);
    }

    // ---------------------------------------------------------------- tooltip and notifications

    private void SetStatus(string status)
    {
        _status = status;
        UpdateTooltip();
    }

    /// <summary>The tooltip: name and version, and what CryptDrive is doing.</summary>
    private string Tooltip() => Truncate($"CryptDrive {AppUpdater.CurrentVersion}\n{_status}");

    private void UpdateTooltip()
    {
        if (_tray is not null) _tray.Text = Tooltip();
    }

    private void ShowBalloon(string title, string text)
    {
        if (string.IsNullOrEmpty(text)) text = string.IsNullOrEmpty(title) ? "CryptDrive" : title;
        _tray.ShowBalloonTip(5000, title, text, Forms.ToolTipIcon.None);
    }

    /// <summary>
    /// CryptDrive.exe double-clicked (or the flyout's "フォルダーを開く"): CryptDrive's explorer opens on the first vault;
    /// with none yet, the settings' "保管庫".
    /// </summary>
    private void Open()
    {
        if (!StoreLicense.IsLicensed) { _window.Show(CryptDriveWindow.Page.Vaults); return; }
        var vaults = AppSettings.Load().Vaults;
        if (VaultToOpen(vaults) is { } vault) _window.OpenExplorer(vault.Id);
        else _window.Show(CryptDriveWindow.Page.Vaults);
    }

    /// <summary>The vault the icon opens CryptDrive's explorer on: the first unlocked one, else the first of the list (null when there is none).</summary>
    internal static VaultProfile? VaultToOpen(IReadOnlyList<VaultProfile> vaults, Func<VaultProfile, bool>? unlocked = null) =>
        vaults.FirstOrDefault(unlocked ?? NativeUnlock.IsUnlocked) ?? vaults.FirstOrDefault();

    /// <summary>Does what a click on the icon decided (<see cref="TrayClickGate"/>).</summary>
    private void Apply(TrayClickDecision decision)
    {
        if (decision.StopWait) _clickWait.Stop();
        if (decision.StartWait)
        {
            // (Windows' setting is read each time: changed in the Control Panel, it applies at once)
            _clickWait.Interval = TimeSpan.FromMilliseconds(Math.Max(1, Forms.SystemInformation.DoubleClickTime));
            _clickWait.Start();
        }
        if (decision.CloseFlyout) _flyout.HideFlyout();
        switch (decision.Run)
        {
            case TrayClickAction.Flyout: _flyout.Toggle(); break;
            case TrayClickAction.Explorer: _flyout.HideFlyout(); Open(); break;
            case TrayClickAction.Settings: _flyout.HideFlyout(); ShowWindow(); break;
            case TrayClickAction.Menu: ShowMenu(); break;
        }
    }

    /// <summary>The icon's menu (Windows' own): open the settings, lock every vault, quit.</summary>
    private void ShowMenu()
    {
        _flyout.HideFlyout();
        TrayMenu.Show(_flyout.Handle, [
            new TrayMenu.Item(Loc.T("設定を開く"), ShowWindow, Default: true),
            new TrayMenu.Item(Loc.T("すべての保管庫をロックする"), () => _window.ConfirmAndLockAll(_window.IsVisible ? _window : null), Enabled: !StoreLicense.IsLicensed || CryptDriveWindow.AnyToLock(AppSettings.Load().Vaults)),
            null,
            new TrayMenu.Item(Loc.T("CryptDrive を終了"), () => _ = ExitAsync(ask: true))
        ]);
    }

    private void ShowWindow()
    {
        // What changed on other PCs shows within seconds, not at the next minute's look.
        foreach (var provider in SnapshotProviders()) provider.RefreshSoon();
        _window.ShowInitialSetupOrMainWindow();
    }

    /// <param name="ask">Quitting from the menu: says what stops working and how to start CryptDrive again.</param>
    private async Task ExitAsync(bool ask = true)
    {
        if (!_app.Dispatcher.CheckAccess())
        {
            await _app.Dispatcher.InvokeAsync(() => ExitAsync(ask)).Task.Unwrap();
            return;
        }
        if (_exiting) return;
        if (ask)
        {
            var unlocked = AppSettings.Load().Vaults.Where(NativeUnlock.IsUnlocked).ToList();
            if (await Task.Run(() => VaultFilesInUse.FindInAnyVault(unlocked)) is var (_, open))
            {
                Dialogs.Message(_window.IsVisible ? _window : null, Loc.T("ファイルが使用中です"), VaultFilesInUse.OperationBlockedMessage(open));
                return;
            }
            if (!Dialogs.Confirm(_window.IsVisible ? _window : null, Loc.T("CryptDrive を終了しますか？"),
                    Loc.F("終了すると、エクスプローラーの左側に表示されている保管庫を開けなくなります。{0}\n\nもう一度使うときはスタートメニューから CryptDrive を起動してください。{1}", (_window.Busy ? Loc.T("実行中の転送も中止されます（送信済みのファイルは Google ドライブに残ります）。") : ""), (StartupRegistration.IsEnabled ? Loc.T("次回 Windows にサインインしたときは自動で起動します。") : "")), Loc.T("終了する"), cancelFirst: true, cancelText: Loc.T("しない"))) return;
            var unlockedAfter = AppSettings.Load().Vaults.Where(NativeUnlock.IsUnlocked).ToList();
            if (await Task.Run(() => VaultFilesInUse.FindInAnyVault(unlockedAfter)) is var (_, openAfter))
            {
                Dialogs.Message(_window.IsVisible ? _window : null, Loc.T("ファイルが使用中です"), VaultFilesInUse.OperationBlockedMessage(openAfter));
                return;
            }
        }
        if (_exiting) return;
        // In this order (neon H-13): nothing new starts (no request handled, no bridge started by a change of the
        // settings: one being applied finishes first, and any after it sees the exit), then one list of the bridges.
        _exiting = true;
        try
        {
            _signalTimer.Stop();
            _clickWait.Stop();
            var applying = await _applying.WaitAsync(TimeSpan.FromSeconds(30));
            Bridge[] bridges;
            lock (_bridges) bridges = _bridges.Values.ToArray();
            if (applying) _applying.Release();
            // The transfers stop writing (and close the vaults they opened) before the vaults' views are closed.
            try { await _window.CancelAllAsync().WaitAsync(TimeSpan.FromSeconds(15)); }
            catch (TimeoutException) { Console.Error.WriteLine("Some transfers did not stop in time."); }
            foreach (var running in bridges) SafeCancel(running.Stop);
            var stopped = new List<Bridge>();
            var deadline = Environment.TickCount64 + 30_000;
            foreach (var running in bridges)
            {
                var left = Math.Max(0, deadline - Environment.TickCount64);
                try
                {
                    await running.Task.WaitAsync(TimeSpan.FromMilliseconds(left));
                    if (running.Task.IsCompletedSuccessfully) stopped.Add(running);
                }
                catch (TimeoutException) { Console.Error.WriteLine("A bridge did not stop in time."); }
                catch (Exception error) { Console.Error.WriteLine($"A bridge ended with {AppLog.Describe(error)}."); }
            }
            // A vault that will be locked at the next start (automatic unlocking off) leaves Explorer now, as when it is
            // locked: its entry is not left in the navigation pane while CryptDrive is not running. Only bridges confirmed
            // disconnected above are hidden (P-04).
            var leaving = LockedAtNextStart(stopped);
            if (leaving.Count > 0)
            {
                try { await Task.Run(() => { foreach (var vault in leaving) LockedExplorerFolder.HideWhileLocked(vault.SyncFolder, vault.Name, vault.Id); }).WaitAsync(TimeSpan.FromSeconds(30)); }
                catch (TimeoutException) { Console.Error.WriteLine("Taking the locked vaults out of Explorer did not finish in time."); }
            }
        }
        finally
        {
            _shutdownGuard.Release();
            _window.ReleaseTransferProtections();
            _flyout.Close();
            _window.AllowClose = true;
            _window.CloseSetupWizardForExit();
            _window.Close();
            _app.Shutdown();
        }
    }

    private static void SafeCancel(CancellationTokenSource stop)
    {
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>
    /// The vaults (of <paramref name="bridges"/>, all stopped) that will be locked at the next start: automatic unlocking
    /// off, or locked by hand in this session. They leave Explorer when CryptDrive ends
    /// (<see cref="LockedExplorerFolder.HideWhileLocked"/>), so their names do not stay in the navigation pane and their
    /// folders while CryptDrive is not running.
    /// </summary>
    private static List<VaultProfile> LockedAtNextStart(IEnumerable<Bridge> bridges) => bridges.Select(running => running.Vault)
        .Where(vault => vault.ExplorerSync && vault.SyncFolder.Length > 0
            && (NativeUnlock.IsLockedThisSession(vault) || !NativeUnlock.IsAutoUnlockEnabled(vault))).ToList();

    /// <summary>Window handles that carry the OS shutdown block reason while transfers are unfinished.</summary>
    private IReadOnlyList<IntPtr> ShutdownTargetHandles()
    {
        var handles = new List<IntPtr>(2);
        var mainHwnd = new System.Windows.Interop.WindowInteropHelper(_window).Handle;
        if (mainHwnd != IntPtr.Zero) handles.Add(mainHwnd);
        if (NativeTransferProgress.Window is { } progressWindow)
        {
            var progressHwnd = new System.Windows.Interop.WindowInteropHelper(progressWindow).Handle;
            if (progressHwnd != IntPtr.Zero && progressHwnd != mainHwnd) handles.Add(progressHwnd);
        }
        return handles;
    }

    /// <summary>
    /// Windows is signing out, restarting or shutting down (Application.SessionEnding, sec-opus 4.4): what quitting does,
    /// within the few seconds Windows waits. Nothing new starts; the transfers and the bridges are stopped; the vaults
    /// that will be locked at the next start leave Explorer — only those whose bridge has stopped in time (has
    /// disconnected its folder: a placeholder removed while connected would be removed from Google Drive too); the
    /// others are left to the next start, which hides a locked vault's folder before anything else.
    /// </summary>
    private void EndSession()
    {
        if (_exiting) return;
        _exiting = true;
        _shutdownGuard.Release();
        _window.ReleaseTransferProtections();
        _signalTimer.Stop();
        _clickWait.Stop();
        Bridge[] bridges;
        lock (_bridges) bridges = _bridges.Values.ToArray();
        // Cancel transfers and wait for their background work/vault disposal without blocking on the UI dispatcher.
        _window.Queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
        foreach (var running in bridges) SafeCancel(running.Stop);
        var stopped = new List<Bridge>();
        var until = Environment.TickCount64 + 5_000;
        foreach (var running in bridges)
        {
            var left = (int)Math.Max(0, until - Environment.TickCount64);
            try { if (running.Task.Wait(left) && running.Task.IsCompletedSuccessfully) stopped.Add(running); }
            catch (AggregateException) { }
        }
        var leaving = LockedAtNextStart(stopped);
        if (leaving.Count > 0)
        {
            var hiding = Task.Run(() => { foreach (var vault in leaving) LockedExplorerFolder.HideWhileLocked(vault.SyncFolder, vault.Name, vault.Id); });
            if (!hiding.Wait(TimeSpan.FromSeconds(8))) Console.Error.WriteLine("Taking the locked vaults out of Explorer did not finish before Windows ended the session.");
        }
        try { Explorer.OpenedFiles.CleanUp(); }
        catch { }
        Console.WriteLine($"The session ends: {stopped.Count} of {bridges.Length} bridge(s) stopped, {leaving.Count} vault(s) taken out of Explorer.");
    }

    /// <summary>
    /// Passes a request to the running CryptDrive; false when it is not running, or when the one running was started as
    /// administrator (its named objects cannot be opened from here, opus H-3: said in the log).
    /// </summary>
    public static bool Ask(string[] request)
    {
        try
        {
            if (!Mutex.TryOpenExisting(MutexName, out var running)) return false;
            running.Dispose();
            WriteRequest(request);
            if (!EventWaitHandle.TryOpenExisting(RequestEventName, out var pending)) return false;
            using (pending) pending.Set();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine("A CryptDrive started as administrator is running; it cannot be asked from here. Quit it and start CryptDrive normally.");
            return false;
        }
    }

    /// <param name="request">A request from the command line ("add-vault", "add-mirror", "upload" and paths, or "settings" and a vault folder).</param>
    public static int Run(TrayStartMode mode, Func<VaultProfile, CancellationToken, Action<CloudFilesProvider?>, Task> bridge, string[]? request = null)
    {
        var result = 0;
        var thread = new Thread(() =>
        {
            Forms.Application.EnableVisualStyles();
            // The saved look ("全般" > "外観（テーマ）") from the start, so no window is first drawn in the other one.
            var app = new System.Windows.Application
            {
                ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown,
                ThemeMode = AppTheme.Start(AppSettings.Load().Theme)
            };
            // Windows' light or dark changed while CryptDrive follows it: the frames Windows draws follow too (WPF's theme
            // follows by itself; the windows build their pages again, see their own handlers).
            Microsoft.Win32.UserPreferenceChangedEventHandler windowsTheme = (_, _) => app.Dispatcher.BeginInvoke(() =>
            {
                if (AppTheme.Current == AppTheme.FollowWindows) AppTheme.RefreshFrames();
            });
            Microsoft.Win32.SystemEvents.UserPreferenceChanged += windowsTheme;
            app.Exit += (_, _) => Microsoft.Win32.SystemEvents.UserPreferenceChanged -= windowsTheme;
            // A UI error must not take down the Explorer bridges running in this process.
            app.DispatcherUnhandledException += (_, e) =>
            {
                // (its kind and where, never its message: an error met handling a vault's items may quote one's name)
                Console.Error.WriteLine($"An error in the windows: {AppLog.Describe(e.Exception)} {e.Exception.StackTrace}");
                e.Handled = true;
                Dialogs.Message(null, Loc.T("CryptDrive でエラーが発生しました"), e.Exception.Message);
            };
            // A CryptDrive started as administrator made these named objects: one started normally cannot open them
            // (UnauthorizedAccessException, opus H-3). Said plainly, instead of ending without a word.
            Mutex mutex;
            bool owner;
            try { mutex = new Mutex(true, MutexName, out owner); }
            catch (UnauthorizedAccessException error)
            {
                Console.Error.WriteLine("A CryptDrive started as administrator is running; this one ends.");
                Dialogs.Message(null, Loc.T("CryptDrive でエラーが発生しました"), error.Message);
                result = 1;
                return;
            }
            using var held = mutex;
            if (!owner)
            {
                // Already running: open what was asked for and leave.
                void ShowRunning()
                {
                    try { if (EventWaitHandle.TryOpenExisting(ShowEventName, out var existing)) { using (existing) existing.Set(); } }
                    catch (UnauthorizedAccessException) { Console.Error.WriteLine("The running CryptDrive cannot be asked to show its window from here."); }
                }
                // (the running one may bring its window to the front: this one was started by the user or the browser)
                if (request is not null || mode is TrayStartMode.Open or TrayStartMode.Window) UriProtocol.LetRunningComeForward();
                if (request is not null)
                {
                    WriteRequest(request);
                    try { if (EventWaitHandle.TryOpenExisting(RequestEventName, out var pending)) { using (pending) pending.Set(); } }
                    catch (UnauthorizedAccessException) { Console.Error.WriteLine("The running CryptDrive cannot be asked from here."); }
                }
                else if (mode == TrayStartMode.Open) Ask(["explore"]);
                else if (mode == TrayStartMode.Window) ShowRunning();
                return;
            }
            try
            {
                // The window thread's context from the start (neon C-03): WPF sets it only once app.Run() pumps, so the
                // work the tray starts while it is made (the Store's license, the daily update check, applying the
                // vaults) would otherwise go on on the thread pool after its first await, and touch the windows there.
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(app.Dispatcher));
                using var tray = new TrayApplication(app, mode, bridge, request);
                app.Run();
            }
            catch (Exception error)
            {
                Console.Error.WriteLine($"{AppLog.Describe(error)} {error.StackTrace}");
                // (CryptDrive's own headless message, as every other window; Windows' plain box only if even that cannot be drawn)
                try { Dialogs.Message(null, Loc.T("CryptDrive でエラーが発生しました"), error.Message); }
                catch (Exception drawing) when (drawing is InvalidOperationException or System.ComponentModel.Win32Exception or System.Windows.Markup.XamlParseException)
                {
                    Forms.MessageBox.Show(error.Message, "CryptDrive", Forms.MessageBoxButtons.OK, Forms.MessageBoxIcon.Error);
                }
                result = 1;
            }
            finally
            {
                try { held.ReleaseMutex(); }
                catch (ApplicationException) { }
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        return result;
    }

    // NotifyIcon.Text is limited to 127 characters.
    private static string Truncate(string text) => text.Length > 127 ? text[..127] : text;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _signalTimer.Stop();
        _clickWait.Stop();
        _windowSource?.RemoveHook(_shutdownGuard.HandleWindowMessage);
        _shutdownGuard.Dispose();
        _window.ReleaseTransferProtections();
        Loc.Changed -= _languageChanged;
        StoreLicense.Changed -= _licenseChanged;
        CryptDrive.Google.GoogleAuth.Changed -= _googleChanged;
        CryptDrive.Google.GoogleAccounts.Changed -= _accountChanged;
        _showEvent.Dispose();
        _quitEvent.Dispose();
        _requestEvent.Dispose();
        Bridge[] bridges;
        lock (_bridges) bridges = _bridges.Values.ToArray();
        foreach (var running in bridges) { running.Stop.Cancel(); running.Stop.Dispose(); }
        _tray.Visible = false;
        _tray.Dispose();
        _idleIcon.Dispose();
        _busyIcon.Dispose();
    }
}

/// <summary>
/// A vault's bridge could not confirm that it stopped (post-audit P0-2a: its folder still connected to Windows, or a
/// worker of it not ended): it stays owned and is never replaced, and whoever waits for the bridges to settle (a
/// sign-out, a vault taken off the list) does not go on as if it had.
/// </summary>
public sealed class BridgeTeardownException : IOException
{
    public BridgeTeardownException(string message, Exception? inner = null) : base(message, inner) { }

    public BridgeTeardownException(IReadOnlyList<Exception> failures)
        : base("A vault's bridge could not confirm that it stopped.", failures.Count == 1 ? failures[0] : new AggregateException(failures)) { }
}
