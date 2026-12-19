using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Unit tests for the 3 OS-standard transfer safety protections:
/// - Rule A: <see cref="TransferPowerGuard"/> (<c>SetThreadExecutionState</c>)
/// - Rule B: <see cref="FreeSpaceChecks"/> (local disk free space &amp; Google Drive quota pre-flight)
/// - Rule C: <see cref="TransferShutdownGuard"/> (<c>ShutdownBlockReasonCreate</c> + <c>WM_QUERYENDSESSION</c> / <c>WM_ENDSESSION</c>)
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class TransferSafetyGuardsTests : IDisposable
{
    private const uint EsDisplayRequired = 0x00000002u;
    private readonly string _root = Path.Combine(TestIsolation.Root, "safety-" + Guid.NewGuid().ToString("N")[..8]);

    public TransferSafetyGuardsTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        TransferPowerGuard.ExecutionStateSinkForTesting = null;
        FreeSpaceChecks.LocalFreeBytesForTesting = null;
        DriveSpace.SetForTesting(null);
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ---------------------------------------------------------------- Rule A: TransferPowerGuard

    [Fact]
    public void RuleA_PowerGuard_tracks_idle_running_paused_resumed_completed_and_disposed_transitions()
    {
        WindowPagesTests.OnSta(() =>
        {
            var calls = new List<uint>();
            using var guard = new TransferPowerGuard(Dispatcher.CurrentDispatcher, calls.Add);

            // Idle -> idle emits no redundant P/Invoke.
            guard.Update(false);
            Assert.Empty(calls);
            Assert.False(guard.IsPreventingSleep);

            // Idle -> running enables ES_CONTINUOUS | ES_SYSTEM_REQUIRED (never ES_DISPLAY_REQUIRED).
            guard.Update(true);
            Assert.Single(calls);
            Assert.Equal(TransferPowerGuard.EsContinuous | TransferPowerGuard.EsSystemRequired, calls[0]);
            Assert.True(guard.IsPreventingSleep);

            // Repeated running emits no redundant P/Invoke.
            guard.Update(true);
            Assert.Single(calls);

            // Running -> paused clears immediately to ES_CONTINUOUS.
            guard.Update(false);
            Assert.Equal(2, calls.Count);
            Assert.Equal(TransferPowerGuard.EsContinuous, calls[1]);
            Assert.False(guard.IsPreventingSleep);

            // Paused -> resumed re-enables sleep prevention.
            guard.Update(true);
            Assert.Equal(3, calls.Count);
            Assert.Equal(TransferPowerGuard.EsContinuous | TransferPowerGuard.EsSystemRequired, calls[2]);

            // Completed clears to ES_CONTINUOUS.
            guard.Update(false);
            Assert.Equal(4, calls.Count);
            Assert.Equal(TransferPowerGuard.EsContinuous, calls[3]);

            // Dispose unconditionally resets to ES_CONTINUOUS and ignores subsequent updates.
            guard.Dispose();
            Assert.Equal(5, calls.Count);
            Assert.Equal(TransferPowerGuard.EsContinuous, calls[4]);

            guard.Update(true);
            Assert.Equal(5, calls.Count);

            // Display sleep must never be blocked.
            Assert.All(calls, flags => Assert.Equal(0u, flags & EsDisplayRequired));
        });
    }

    [Fact]
    public void RuleA_CryptDriveWindow_toggles_power_guard_on_job_start_pause_resume_and_complete()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "power-settings.json");
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var calls = new List<uint>();
            TransferPowerGuard.ExecutionStateSinkForTesting = calls.Add;
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                Assert.Empty(calls);
                var job = win.Queue.Enqueue(new TransferJob("Power test", "", async (_, token) => await gate.Task.WaitAsync(token)));
                PumpUntil(() => calls.Count >= 1, TimeSpan.FromSeconds(5));
                Assert.Equal(TransferPowerGuard.EsContinuous | TransferPowerGuard.EsSystemRequired, calls[^1]);

                // Pausing releases sleep prevention immediately.
                Assert.True(job.Pause());
                PumpUntil(() => calls.Count >= 2, TimeSpan.FromSeconds(5));
                Assert.Equal(TransferPowerGuard.EsContinuous, calls[^1]);

                // Resuming re-enables sleep prevention immediately.
                Assert.True(job.Resume());
                PumpUntil(() => calls.Count >= 3, TimeSpan.FromSeconds(5));
                Assert.Equal(TransferPowerGuard.EsContinuous | TransferPowerGuard.EsSystemRequired, calls[^1]);

                // Completing releases sleep prevention.
                gate.TrySetResult();
                PumpUntil(() => job.Finished.IsCompleted && calls.Count >= 4, TimeSpan.FromSeconds(5));
                Assert.Equal(TransferPowerGuard.EsContinuous, calls[^1]);
                Assert.All(calls, flags => Assert.Equal(0u, flags & EsDisplayRequired));
            }
            finally
            {
                gate.TrySetCanceled();
                win.Close();
            }
        });
    }

    // ---------------------------------------------------------------- Rule B: FreeSpaceChecks & Pre-Flight

    [Fact]
    public void RuleB_CiphertextSize_matches_Cryptomator_Format8_and_TryGetAvailableFreeSpace_handles_UNC_gracefully()
    {
        Assert.Equal(CryptomatorFormat.HeaderSize, FreeSpaceChecks.CiphertextSize(0));
        Assert.Equal(CryptomatorFormat.HeaderSize, FreeSpaceChecks.CiphertextSize(-42));
        Assert.Equal(CryptomatorFormat.HeaderSize + 1 + CryptomatorFormat.ChunkOverhead, FreeSpaceChecks.CiphertextSize(1));
        Assert.Equal(CryptomatorFormat.CiphertextSize(32768), FreeSpaceChecks.CiphertextSize(32768));
        Assert.Equal(CryptomatorFormat.CiphertextSize(32769), FreeSpaceChecks.CiphertextSize(32769));

        // UNC paths and empty/invalid paths must return null (never throw, never false-block).
        Assert.Null(FreeSpaceChecks.TryGetAvailableFreeSpace(@"\\fileserver\share\folder"));
        Assert.Null(FreeSpaceChecks.TryGetAvailableFreeSpace(""));
        Assert.Null(FreeSpaceChecks.TryGetAvailableFreeSpace("   "));

        // Local path returns a non-negative byte count.
        var localFree = FreeSpaceChecks.TryGetAvailableFreeSpace(_root);
        Assert.NotNull(localFree);
        Assert.True(localFree!.Value >= 0);
    }

    [Fact]
    public void RuleB_SaveToPc_fails_before_creating_folders_or_files_when_disk_space_is_insufficient()
    {
        FreeSpaceChecks.LocalFreeBytesForTesting = _ => 50L;
        var destination = Path.Combine(_root, "save-dest");
        Directory.CreateDirectory(destination);

        WindowPagesTests.OnSta(() =>
        {
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var fs = new MemoryFs(new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
            {
                ["docs"] = [new("docs/big.bin", "big.bin", false, 1024, DateTime.UtcNow)]
            });

            var job = queue.SaveToPc(fs, [new("docs", "docs", true, 0, DateTime.UtcNow)], destination);
            PumpUntil(() => job.Finished.IsCompleted, TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Failed, job.State);
            Assert.Contains("保存先のドライブの空き容量が不足しています", job.Detail);
            Assert.Empty(Directory.EnumerateFileSystemEntries(destination));
        });
    }

    [Fact]
    public async Task RuleB_Upload_blocks_when_Drive_quota_exceeded_and_never_blocks_unlimited_accounts()
    {
        var accountsFolder = Path.Combine(_root, "quota-accounts");
        var clientFile = Path.Combine(_root, "quota-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c1","client_secret":"s1","project_id":"p1"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var session = (await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("quota@example.com", "sub-q", "c1", "a1", "r1", 3600),
            CancellationToken.None)).Session;

        var srcFile = Path.Combine(_root, "payload.bin");
        File.WriteAllBytes(srcFile, new byte[200]);

        WindowPagesTests.OnSta(() =>
        {
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);

            // 1) Limited account with only 100 bytes free: CiphertextSize(200) = 296 > 100 -> blocked before writing.
            DriveSpace.SetForTesting((Limit: 1000L, Usage: 900L));
            var limitedFs = new MemoryFs();
            var blocked = queue.Upload(
                limitedFs,
                [new LocalTransferSource(srcFile)],
                "",
                ExistingFilePolicy.Overwrite,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                deleteSources: false,
                quotaAccount: session);
            PumpUntil(() => blocked.Finished.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Failed, blocked.State);
            Assert.Contains("アップロード先の Google ドライブの空き容量が不足しています", blocked.Detail);
            Assert.Empty(limitedFs.WrittenPaths);

            // 2) Skip policy when the conflicting file already exists -> requiredCipher is 0, never false-blocked.
            var skipFs = new MemoryFs(new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
            {
                [""] = [new("payload.bin", "payload.bin", false, 200, DateTime.UtcNow)]
            });
            var skipped = queue.Upload(
                skipFs,
                [new LocalTransferSource(srcFile)],
                "",
                ExistingFilePolicy.Skip,
                new HashSet<string>(["payload.bin"], StringComparer.OrdinalIgnoreCase),
                deleteSources: false,
                quotaAccount: session);
            PumpUntil(() => skipped.Finished.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Completed, skipped.State);
            Assert.Empty(skipFs.WrittenPaths);

            // 3) Unlimited Workspace account (Limit == null) -> NEVER blocked.
            DriveSpace.SetForTesting((Limit: null, Usage: 500_000L));
            var unlimitedNullFs = new MemoryFs();
            var okNull = queue.Upload(
                unlimitedNullFs,
                [new LocalTransferSource(srcFile)],
                "",
                ExistingFilePolicy.Overwrite,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                deleteSources: false,
                quotaAccount: session);
            PumpUntil(() => okNull.Finished.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Completed, okNull.State);
            Assert.Single(unlimitedNullFs.WrittenPaths);

            // 4) Unlimited Workspace account (Limit == 0) -> NEVER blocked.
            DriveSpace.SetForTesting((Limit: 0L, Usage: 500_000L));
            var unlimitedZeroFs = new MemoryFs();
            var okZero = queue.Upload(
                unlimitedZeroFs,
                [new LocalTransferSource(srcFile)],
                "",
                ExistingFilePolicy.Overwrite,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                deleteSources: false,
                quotaAccount: session);
            PumpUntil(() => okZero.Finished.IsCompleted, TimeSpan.FromSeconds(5));
            Assert.Equal(TransferState.Completed, okZero.State);
            Assert.Single(unlimitedZeroFs.WrittenPaths);
        });
    }

    // ---------------------------------------------------------------- Rule C: TransferShutdownGuard

    [Fact]
    public void RuleC_ShutdownGuard_blocks_query_when_active_preserves_on_cancel_and_cleans_up_on_forced_end()
    {
        var mainHwnd = new IntPtr(0x1001);
        var progressHwnd = new IntPtr(0x2002);
        var hasUnfinished = false;
        var exiting = false;
        var endSessionCalls = 0;
        var created = new List<(IntPtr Hwnd, string Reason)>();
        var destroyed = new List<IntPtr>();

        using var guard = new TransferShutdownGuard(
            () => hasUnfinished,
            () => exiting,
            () => [mainHwnd, progressHwnd],
            () => endSessionCalls++,
            (h, r) => { created.Add((h, r)); return true; },
            h => { destroyed.Add(h); return true; });

        // Idle: WM_QUERYENDSESSION is NOT blocked, ShouldCancelSessionEnding is false.
        var handled = false;
        _ = guard.HandleWindowMessage(mainHwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.False(handled);
        Assert.False(guard.ShouldCancelSessionEnding());
        Assert.Empty(created);

        // Active (including paused unfinished transfers): registers ShutdownBlockReasonCreate on both HWNDs.
        hasUnfinished = true;
        guard.Update();
        Assert.True(guard.IsBlocking);
        Assert.Equal(2, created.Count);
        Assert.Equal(TransferShutdownGuard.ReasonText, created[0].Reason);
        Assert.Equal(mainHwnd, created[0].Hwnd);
        Assert.Equal(progressHwnd, created[1].Hwnd);

        // WM_QUERYENDSESSION returns FALSE (IntPtr.Zero) with handled = true, and does NOT end session.
        handled = false;
        var queryResult = guard.HandleWindowMessage(mainHwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.True(handled);
        Assert.Equal(IntPtr.Zero, queryResult);
        Assert.True(guard.ShouldCancelSessionEnding());
        Assert.Equal(0, endSessionCalls);

        // User clicks Cancel on Windows' shutdown screen -> WM_ENDSESSION(wParam == 0) preserves active transfers!
        handled = false;
        _ = guard.HandleWindowMessage(mainHwnd, TransferShutdownGuard.WmEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.Equal(0, endSessionCalls);
        Assert.True(guard.IsBlocking);
        Assert.Empty(destroyed);

        // User clicks Shut down anyway -> WM_ENDSESSION(wParam != 0) releases block reasons and runs EndSession cleanup!
        _ = guard.HandleWindowMessage(mainHwnd, TransferShutdownGuard.WmEndSession, new IntPtr(1), IntPtr.Zero, ref handled);
        Assert.Equal(1, endSessionCalls);
        Assert.False(guard.IsBlocking);
        Assert.Contains(mainHwnd, destroyed);
        Assert.Contains(progressHwnd, destroyed);
    }

    [Fact]
    public void RuleC_ShutdownGuard_does_not_block_on_ENDSESSION_CRITICAL_and_runs_cleanup_immediately()
    {
        var hwnd = new IntPtr(0x4004);
        var endSessionCalls = 0;
        var destroyed = new List<IntPtr>();

        using var guard = new TransferShutdownGuard(
            () => true,
            () => false,
            () => [hwnd],
            () => endSessionCalls++,
            (_, _) => true,
            h => { destroyed.Add(h); return true; });

        guard.Update();
        Assert.True(guard.IsBlocking);

        var handled = false;
        _ = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, new IntPtr(TransferShutdownGuard.EndSessionCritical), ref handled);
        Assert.False(handled);
        Assert.False(guard.IsBlocking);
        Assert.Equal(1, endSessionCalls);
        Assert.Contains(hwnd, destroyed);
    }

    [Fact]
    public void RuleC_ShutdownGuard_handles_ENDSESSION_CLOSEAPP_for_intentional_update_restart_and_blocks_unexpected_transfers()
    {
        var hwnd = new IntPtr(0x5005);
        var hasUnfinished = true;
        var applyingUpdate = false;
        var events = new List<string>();

        using var guard = new TransferShutdownGuard(
            () => hasUnfinished,
            () => false,
            () => [hwnd],
            () => events.Add("EndSession"),
            (_, _) => true,
            _ => true,
            isApplyingUpdate: () => applyingUpdate,
            onCloseAppRestart: () => events.Add("CloseAppRestart"));

        guard.Update();
        Assert.True(guard.IsBlocking);

        // 1. External Restart Manager CLOSEAPP while transfers are active and NOT applying in-app update -> BLOCKED (returns 0).
        var handled = false;
        var blockedResult = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, new IntPtr(TransferShutdownGuard.EndSessionCloseApp), ref handled);
        Assert.True(handled);
        Assert.Equal(IntPtr.Zero, blockedResult);
        Assert.True(guard.ShouldCancelSessionEnding());
        Assert.Empty(events);

        // 2. Even while ApplyingUpdate is true, unfinished transfers MUST still veto BOTH WM_QUERYENDSESSION and ShouldCancelSessionEnding (Astra HIGH-1):
        //    - Unexpected full system shutdown (lParam == 0) is blocked.
        applyingUpdate = true;
        handled = false;
        var sysShutdownResult = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
        Assert.True(handled);
        Assert.Equal(IntPtr.Zero, sysShutdownResult);
        Assert.True(guard.ShouldCancelSessionEnding());

        //    - ENDSESSION_CLOSEAPP query is ALSO vetoed while unfinished transfers exist (100% agreement with SessionEnding).
        handled = false;
        var closeAppBlocked = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, new IntPtr(TransferShutdownGuard.EndSessionCloseApp), ref handled);
        Assert.True(handled);
        Assert.Equal(IntPtr.Zero, closeAppBlocked);
        Assert.True(guard.ShouldCancelSessionEnding());
        Assert.True(guard.IsBlocking);
        Assert.Empty(events);

        // 3. Canceled WM_ENDSESSION (wParam == 0) while unfinished transfers exist restores IsBlocking via Update() (Astra LOW-3)
        //    and runs neither EndSession nor CloseAppRestart.
        guard.Release();
        Assert.False(guard.IsBlocking);
        handled = false;
        _ = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmEndSession, IntPtr.Zero, new IntPtr(TransferShutdownGuard.EndSessionCloseApp), ref handled);
        Assert.True(guard.IsBlocking);
        Assert.Empty(events);

        // 4. Once unfinished transfers finish (hasUnfinished == false) during intentional ApplyingUpdate:
        //    - ShouldCancelSessionEnding is false, and ENDSESSION_CLOSEAPP explicitly returns TRUE (1) and releases block reason.
        hasUnfinished = false;
        Assert.False(guard.ShouldCancelSessionEnding());
        handled = false;
        var closeAppAllowed = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, new IntPtr(TransferShutdownGuard.EndSessionCloseApp), ref handled);
        Assert.True(handled);
        Assert.Equal(new IntPtr(1), closeAppAllowed);
        Assert.False(guard.IsBlocking);
        Assert.Empty(events);

        // 5. Confirmed WM_ENDSESSION (wParam != 0) with ENDSESSION_CLOSEAPP runs EndSession first, then CloseAppRestart.
        _ = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmEndSession, new IntPtr(1), new IntPtr(TransferShutdownGuard.EndSessionCloseApp), ref handled);
        Assert.Equal(["EndSession", "CloseAppRestart"], events);

        // 6. Confirmed WM_ENDSESSION (wParam != 0) WITHOUT ENDSESSION_CLOSEAPP runs EndSession only (not CloseAppRestart).
        events.Clear();
        _ = guard.HandleWindowMessage(hwnd, TransferShutdownGuard.WmEndSession, new IntPtr(1), IntPtr.Zero, ref handled);
        Assert.Equal(["EndSession"], events);
    }

    // ---------------------------------------------------------------- Helpers

    private sealed class MemoryFs(Dictionary<string, List<VaultFsItem>>? folders = null) : IVaultFileSystem
    {
        private readonly Dictionary<string, List<VaultFsItem>> _folders = folders ?? [];
        public List<string> WrittenPaths { get; } = [];
        public string FsId => "mem-fs";
        public string DisplayName => "Memory";
        public event Action<string>? Changed { add { } remove { } }

        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(_folders.TryGetValue(folder, out var items) ? items.ToList() : []);

        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(_folders.Values.SelectMany(l => l).FirstOrDefault(i => i.Path == path));

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public async Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            await using var stream = await source.OpenReadAsync(cancellationToken);
            var buffer = new byte[4096];
            long total = 0;
            int read;
            while ((read = await stream.ReadAsync(buffer, cancellationToken)) > 0)
            {
                total += read;
                progress?.Invoke(total);
            }
            lock (WrittenPaths) WrittenPaths.Add(path);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private static void PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }
}
