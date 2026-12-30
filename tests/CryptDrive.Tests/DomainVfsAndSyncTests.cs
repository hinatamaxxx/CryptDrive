#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
#pragma warning disable WPF0001

// ============================================================================
// Consolidated from: CloudCallbackPathTests.cs (3 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Windows;
using Xunit;

public sealed class CloudCallbackPathTests
{
    [Theory]
    [InlineData(@"X:\Cryptomator", @"\Cryptomator", "")]
    [InlineData(@"X:\Cryptomator", @"\Cryptomator\docs\note.txt", "docs/note.txt")]
    [InlineData(@"C:\Users\test\Vault", @"\Users\test\Vault\note.txt", "note.txt")]
    public void ConvertsVolumeRelativeCallbackPaths(string syncRoot, string pathOnVolume, string expected)
    {
        Assert.Equal(expected, CloudCallbackPath.RelativePath(syncRoot, pathOnVolume));
    }

    [Fact]
    public void RejectsPathsOutsideTheSyncRoot()
    {
        Assert.Throws<IOException>(() => CloudCallbackPath.RelativePath(@"X:\Cryptomator", @"\Other\note.txt"));
    }

    [Theory]
    [InlineData(@"\Users\test\Vault\a\note.txt", true)]
    [InlineData(@"\$Recycle.Bin\S-1-5-21-1\$R60LPY2.txt", false)]
    [InlineData(@"\Users\test\Vault2\note.txt", false)]
    public void AMoveToTheRecycleBinLeavesTheSyncRoot(string target, bool inside) =>
        Assert.Equal(inside, CloudCallbackPath.IsInside(@"C:\Users\test\Vault", target));
}
}

// ============================================================================
// Consolidated from: CloudHydrationPolicyTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Windows;
using Xunit;

public sealed class CloudHydrationPolicyTests
{
    [Theory]
    [InlineData(@"C:\Windows\System32\SearchIndexer.exe", null)]
    [InlineData(@"\Device\HarddiskVolume3\Windows\System32\SearchProtocolHost.exe", "\"C:\\Windows\\system32\\SearchProtocolHost.exe\"")]
    [InlineData(@"C:\Windows\System32\searchfilterhost.exe", null)]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", null)]
    [InlineData(@"C:\Program Files\Windows Defender\MpCmdRun.exe", null)]
    [InlineData(@"C:\Windows\System32\prevhost.exe", null)]
    public void BlocksKnownBackgroundIndexersAndScannersOnImplicitHydration(string imagePath, string? commandLine)
    {
        Assert.True(CloudHydrationPolicy.ShouldBlockImplicitHydration(imagePath, commandLine, isExplicitHydration: false));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\dllhost.exe", @"/Processid:{AB8902B4-09CA-4BB6-B78D-A8F59079A8D5}")]
    [InlineData(@"\Device\HarddiskVolume3\Windows\System32\dllhost.exe", @"/Processid:{3eb3c877-1f16-487c-9050-104dbcd66683}")]
    [InlineData(@"C:\Windows\System32\DLLHOST.EXE", @"/Processid:{9AA2F32D-362A-42D9-9328-24A483E2CCC3}")]
    public void BlocksDllHostThumbnailAndPropertyHostsOnImplicitHydration(string imagePath, string commandLine)
    {
        Assert.True(CloudHydrationPolicy.ShouldBlockImplicitHydration(imagePath, commandLine, isExplicitHydration: false));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\dllhost.exe", null)]
    [InlineData(@"C:\Windows\System32\dllhost.exe", @"/Processid:{00000000-0000-0000-0000-000000000000}")]
    [InlineData(@"C:\Windows\System32\notepad.exe", null)]
    [InlineData(@"C:\Program Files\VideoLAN\VLC\vlc.exe", null)]
    [InlineData(@"C:\Windows\explorer.exe", null)]
    [InlineData(@"C:\Program Files\dotnet\dotnet.exe", null)]
    [InlineData("UNKNOWN", null)]
    [InlineData(null, null)]
    [InlineData("", null)]
    public void AllowsNormalApplicationsAndUnknownProcesses(string? imagePath, string? commandLine)
    {
        Assert.False(CloudHydrationPolicy.ShouldBlockImplicitHydration(imagePath, commandLine, isExplicitHydration: false));
    }

    [Theory]
    [InlineData(@"C:\Windows\System32\SearchIndexer.exe", null)]
    [InlineData(@"C:\Windows\System32\dllhost.exe", @"/Processid:{AB8902B4-09CA-4BB6-B78D-A8F59079A8D5}")]
    [InlineData(@"C:\ProgramData\Microsoft\Windows Defender\Platform\4.18\MsMpEng.exe", null)]
    public void NeverBlocksExplicitHydrationRequests(string imagePath, string? commandLine)
    {
        Assert.False(CloudHydrationPolicy.ShouldBlockImplicitHydration(imagePath, commandLine, isExplicitHydration: true));
    }
}
}

// ============================================================================
// Consolidated from: CloudSyncRefinementsTests.cs (6 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Text;
using System.Windows.Threading;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Unit tests for cloud-sync refinements and audit fixes:
/// - <see cref="TransientSyncFiles"/> exclusion in <see cref="CloudFilesProvider"/> and OS metadata skip in <see cref="VaultFilesInUse"/>
/// - <see cref="VaultFilesInUse"/> transient handle retry (150ms x 2)
/// - P1-1: <see cref="CloudFilesProvider.IsActivelyMovingData"/> excludes deferred <c>_retryUploads</c> from sleep/shutdown guards
/// - P2-1: <see cref="OpenedFiles.FindInUseForVault"/> exact vault-relative path and folder-prefix matching
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class CloudSyncRefinementsTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "cloud-ref-" + Guid.NewGuid().ToString("N")[..8]);

    public CloudSyncRefinementsTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    [Fact]
    public void V1112_VaultFilesInUse_LeadingSlashNoRootEscape_And_ShellSyncRootRegistration_TrailingSlashNormalization()
    {
        var syncFolder = Path.Combine(_root, "sync-root");
        var sub = Path.Combine(syncFolder, "sub");
        Directory.CreateDirectory(sub);
        var file = Path.Combine(sub, "locked.bin");
        File.WriteAllText(file, "abc");

        Assert.Equal(
            ShellSyncRootRegistration.SyncRootId(syncFolder),
            ShellSyncRootRegistration.SyncRootId(syncFolder + Path.DirectorySeparatorChar));

        var vault = new VaultProfile { Id = "v1112-lock", Name = "V1112", SyncFolder = syncFolder };
        using var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);
        var prevDelay = VaultFilesInUse.TransientRetryDelayMs;
        VaultFilesInUse.TransientRetryDelayMs = 0;
        try
        {
            var found = VaultFilesInUse.FindInVaultTarget(vault, "/sub/locked.bin");
            Assert.NotNull(found);
            Assert.Equal(file, found!.Value.FilePath);
        }
        finally
        {
            VaultFilesInUse.TransientRetryDelayMs = prevDelay;
        }
    }

    public void Dispose()
    {
        VaultFilesInUse.TransientRetryDelayMs = 150;
        TransferPowerGuard.ExecutionStateSinkForTesting = null;
        AppSettings.PathForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ---------------------------------------------------------------- Enhancement 1: TransientSyncFiles

    [Fact]
    public async Task Transient_and_OS_metadata_files_are_ignored_on_upload_and_preserved_on_sync_while_rename_to_final_uploads()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "sync")).FullName;
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(syncRoot, vault)
        {
            VaultId = "vlt-transient",
            BaselineFile = Path.Combine(_root, "transient.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };

        string[] ignoredNames =
        [
            "desktop.ini",
            "Thumbs.db",
            "ehthumbs.db",
            ".DS_Store",
            "~$doc.docx",
            ".~lock.file#",
            "a.tmp",
            "b.temp",
            "video.mp4.crdownload",
            "archive.zip.part",
            "item.partial"
        ];

        foreach (var name in ignoredNames)
        {
            Assert.True(TransientSyncFiles.IsIgnoredForCloudSync(name), $"Expected ignored: {name}");
            var fullPath = Path.Combine(syncRoot, name);
            File.WriteAllText(fullPath, "temp-payload");
            await provider.LocalCreatedAsync(new FileSystemEventArgs(WatcherChangeTypes.Created, syncRoot, name));
            await provider.UploadWhenReadyAsync(fullPath);
        }

        // None of the ignored files were uploaded to the vault.
        Assert.Empty(vault.Puts);
        Assert.Empty(vault.Paths);

        // Remote directory reconciliation must NOT delete local transient files from disk.
        Assert.True(await provider.FirstRefreshAsync());
        foreach (var name in ignoredNames)
            Assert.True(File.Exists(Path.Combine(syncRoot, name)), $"Transient local file must stay on disk: {name}");

        // Renaming a completed browser download (video.mp4.crdownload -> video.mp4) uploads cleanly!
        var crdownload = Path.Combine(syncRoot, "video.mp4.crdownload");
        var finalVideo = Path.Combine(syncRoot, "video.mp4");
        File.Move(crdownload, finalVideo);
        await provider.LocalRenamedAsync(new RenamedEventArgs(WatcherChangeTypes.Renamed, syncRoot, "video.mp4", "video.mp4.crdownload"));

        Assert.True(vault.Has("video.mp4"));
        Assert.Equal("temp-payload", vault.Text("video.mp4"));
        Assert.False(vault.Has("video.mp4.crdownload"));
    }

    [Fact]
    public void HasUnsentFiles_ignores_transient_and_OS_metadata_files_until_a_real_unsent_file_exists()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "unsent-transient")).FullName;
        var subDir = Directory.CreateDirectory(Path.Combine(syncRoot, "docs")).FullName;

        File.WriteAllText(Path.Combine(syncRoot, "desktop.ini"), "[.ShellClassInfo]");
        File.WriteAllText(Path.Combine(syncRoot, "Thumbs.db"), "thumbs");
        File.WriteAllText(Path.Combine(subDir, "~$doc.docx"), "owner");
        File.WriteAllText(Path.Combine(subDir, "scratch.tmp"), "tmp");

        Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, []));

        // Once a real unsent file is added, HasUnsentFiles detects it immediately.
        File.WriteAllText(Path.Combine(subDir, "notes.txt"), "hello");
        Assert.True(CloudFilesProvider.HasUnsentFiles(syncRoot, []));
    }

    [Fact]
    public void VaultFilesInUse_skips_OS_shell_metadata_but_still_blocks_active_Office_or_download_files()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "meta-check")).FullName;
        var desktopIni = Path.Combine(dir, "desktop.ini");
        var thumbsDb = Path.Combine(dir, "Thumbs.db");
        var officeLock = Path.Combine(dir, "~$doc.docx");
        var crdownload = Path.Combine(dir, "video.mp4.crdownload");
        File.WriteAllText(desktopIni, "[.ShellClassInfo]");
        File.WriteAllText(thumbsDb, "thumbs");
        File.WriteAllText(officeLock, "owner");
        File.WriteAllText(crdownload, "downloading");

        VaultFilesInUse.TransientRetryDelayMs = 5;

        // Open handles on desktop.ini & Thumbs.db MUST be ignored by VaultFilesInUse.
        using (new FileStream(desktopIni, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        using (new FileStream(thumbsDb, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.Null(VaultFilesInUse.FindInFile(desktopIni));
            Assert.Null(VaultFilesInUse.FindInFile(thumbsDb));
            Assert.Null(VaultFilesInUse.FindInDirectory(dir, []));
        }

        // Open handle on ~$doc.docx MUST still block vault lock/operations.
        using (new FileStream(officeLock, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var found = VaultFilesInUse.FindInDirectory(dir, []);
            Assert.NotNull(found);
            Assert.Equal("~$doc.docx", found!.Value.FileName);
        }

        // Open handle on video.mp4.crdownload MUST still block vault lock/operations.
        using (new FileStream(crdownload, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            var found = VaultFilesInUse.FindInDirectory(dir, []);
            Assert.NotNull(found);
            Assert.Equal("video.mp4.crdownload", found!.Value.FileName);
        }
    }

    // ---------------------------------------------------------------- Enhancement 2: Transient Handle Retry (150ms x 2)

    [Fact]
    public async Task VaultFilesInUse_retries_transient_locks_and_blocks_persistent_locks()
    {
        var file = Path.Combine(_root, "retry-target.bin");
        File.WriteAllText(file, "payload");
        VaultFilesInUse.TransientRetryDelayMs = 150;

        // 1) Brief lock released within ~80 ms (< 200 ms) settles during retry -> NOT reported in use.
        var handle = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var releaser = Task.Run(async () =>
        {
            await Task.Delay(80);
            handle.Dispose();
        });
        try
        {
            Assert.False(VaultFilesInUse.IsFileInUse(file));
        }
        finally
        {
            await releaser;
        }

        // 2) Continuously held lock still reports in use after retries.
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            Assert.True(VaultFilesInUse.IsFileInUse(file));
        }
    }

    // ---------------------------------------------------------------- P1-1: IsActivelyMovingData excludes _retryUploads

    [Fact]
    public async Task P1_1_Deferred_retryUploads_does_not_activate_sleep_or_shutdown_guards()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "p1-sync")).FullName;
        var doc = Path.Combine(syncRoot, "notes.docx");
        File.WriteAllText(doc, "draft");
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(syncRoot, vault)
        {
            VaultId = "vlt-p1",
            BaselineFile = Path.Combine(_root, "p1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };

        // Hold file open for writing (simulating Word keeping a document open) -> UploadWhenReadyAsync defers to _retryUploads.
        using (new FileStream(doc, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            await provider.UploadWhenReadyAsync(doc);

            Assert.True(provider.IsTransferring);
            Assert.False(provider.IsActivelyMovingData);

            AppSettings.PathForTesting.Value = Path.Combine(_root, "p1-settings.json");
            new AppSettings().Save();

            WindowPagesTests.OnSta(() =>
            {
                var powerCalls = new List<uint>();
                TransferPowerGuard.ExecutionStateSinkForTesting = powerCalls.Add;
                var win = new CryptDriveWindow(_ => provider, () => [provider]) { AllowClose = true };
                try
                {
                    Assert.False(win.HasRunningUnpausedTransfers);
                    Assert.False(win.HasUnfinishedTransfers);

                    using var powerGuard = new TransferPowerGuard(Dispatcher.CurrentDispatcher, powerCalls.Add);
                    powerGuard.Update(win.HasRunningUnpausedTransfers);
                    Assert.False(powerGuard.IsPreventingSleep);
                    Assert.Empty(powerCalls);

                    var shutdownReasons = new List<IntPtr>();
                    using var shutdownGuard = new TransferShutdownGuard(
                        () => win.HasUnfinishedTransfers,
                        () => false,
                        () => [new IntPtr(0x3003)],
                        () => { },
                        (h, _) => { shutdownReasons.Add(h); return true; },
                        _ => true);
                    shutdownGuard.Update();
                    Assert.False(shutdownGuard.IsBlocking);
                    Assert.Empty(shutdownReasons);
                }
                finally { win.Close(); }
            });
        }
    }

    // ---------------------------------------------------------------- P2-1: OpenedFiles path & folder-prefix matching

    [Fact]
    public async Task P2_1_OpenedFiles_blocks_matching_path_and_parent_folder_without_blocking_same_name_sibling()
    {
        var vaultId = "vlt-p2-" + Guid.NewGuid().ToString("N")[..8];
        var windowId = "win-p2-" + Guid.NewGuid().ToString("N")[..8];
        var fs = new SingleItemFs(vaultId, "B/report.pdf", Encoding.UTF8.GetBytes("pdf-content"));
        var item = new VaultFsItem("B/report.pdf", "report.pdf", false, 11, DateTime.UtcNow);
        var vault = new VaultProfile { Id = vaultId, Name = "TempVault", SyncFolder = "" };

        VaultFilesInUse.TransientRetryDelayMs = 5;
        string? extracted = null;
        try
        {
            extracted = await OpenedFiles.ExtractAsync(fs, item, windowId);
            using (new FileStream(extracted, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                // Exact path "B/report.pdf" is blocked.
                var exact = VaultFilesInUse.FindInVaultTarget(vault, "B/report.pdf");
                Assert.NotNull(exact);
                Assert.Equal("report.pdf", exact!.Value.FileName);

                // Parent folder "B" is blocked.
                var folder = VaultFilesInUse.FindInVaultTarget(vault, "B");
                Assert.NotNull(folder);
                Assert.Equal("report.pdf", folder!.Value.FileName);

                // Whole-vault check is blocked.
                Assert.NotNull(VaultFilesInUse.FindInVault(vault));

                // Same-named file in another folder "A/report.pdf" and prefix-similar folder "B2" are NOT blocked!
                Assert.Null(VaultFilesInUse.FindInVaultTarget(vault, "A/report.pdf"));
                Assert.Null(VaultFilesInUse.FindInVaultTarget(vault, "B2"));
            }

            // Once closed, nothing is blocked.
            Assert.Null(VaultFilesInUse.FindInVaultTarget(vault, "B/report.pdf"));
            Assert.Null(VaultFilesInUse.FindInVaultTarget(vault, "B"));
        }
        finally
        {
            OpenedFiles.CleanUp(windowId);
            if (extracted is not null && File.Exists(extracted))
            {
                try { File.SetAttributes(extracted, FileAttributes.Normal); File.Delete(extracted); }
                catch (IOException) { }
            }
        }
    }

    private sealed class SingleItemFs(string fsId, string path, byte[] data) : IVaultFileSystem
    {
        public string FsId => fsId;
        public string DisplayName => "SingleItem";
        public event Action<string>? Changed { add { } remove { } }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public Task<VaultFsItem?> FindAsync(string target, CancellationToken cancellationToken = default) => Task.FromResult<VaultFsItem?>(null);
        public Task CreateFolderAsync(string target, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string target, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string target, CancellationToken cancellationToken = default) =>
            Task.FromResult<Stream>(new MemoryStream(string.Equals(target, path, StringComparison.OrdinalIgnoreCase) ? data : [], writable: false));
        public Task WriteAsync(string target, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
}

// ============================================================================
// Consolidated from: KeptInSyncTests.cs (7 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Locking a vault unregisters its Explorer folder, and Windows turns the placeholders kept on this PC (files opened or
/// kept here, in the vault) into plain files. Live check, 2026-12-02: taking the locked vault off this PC was then
/// refused ("未送信のファイルがあります"), and the next unlock sent an 87 MB video again. What was in sync at the lock is
/// noted first, and those files, unchanged, are not "unsent".
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class KeptInSyncTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "kept-in-sync", Guid.NewGuid().ToString("N"));
    private string Vault => Path.Combine(_root, "E2E検証保管庫_改");

    public KeptInSyncTests()
    {
        Directory.CreateDirectory(Vault);
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
    }

    public void Dispose()
    {
        LockedExplorerFolder.MarkFolderForTesting = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string File(string relative, string text)
    {
        var full = Path.Combine(Vault, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, text);
        return full;
    }

    /// <summary>The files as placeholders kept here (a reparse point with its data here), in sync but "made.txt".</summary>
    private void Lock(params string[] notInSync) =>
        LockedExplorerFolder.RecordKeptInSync(Vault, "test",
            isInSync: path => !notInSync.Contains(Path.GetFileName(path)),
            attributesOf: info => info is DirectoryInfo ? info.Attributes : info.Attributes | FileAttributes.ReparsePoint);

    [Fact]
    public void FilesThatWereInTheVaultAtTheLockAreNotUnsent()
    {
        File("魔女の宅急便 (1989).sample600+480f.mkv", "video");
        File("テスト動画/copy.mkv", "video");
        File("made.txt", "changed here, not sent");
        Lock("made.txt");

        var kept = LockedExplorerFolder.KeptInSync(Vault);
        Assert.Equal(2, kept.Count);
        Assert.Contains("テスト動画/copy.mkv", kept.Keys);
        Assert.DoesNotContain("made.txt", kept.Keys);

        // Unlocked again later, the placeholders are plain files now: only the one never sent counts.
        Assert.True(CloudFilesProvider.HasUnsentFiles(Vault, []));
        System.IO.File.Delete(Path.Combine(Vault, "made.txt"));
        Assert.False(CloudFilesProvider.HasUnsentFiles(Vault, []));
    }

    [Fact]
    public void AFileChangedOrMadeAfterTheLockIsStillUnsent()
    {
        var video = File("video.mkv", "video");
        Lock();
        Assert.False(CloudFilesProvider.HasUnsentFiles(Vault, []));
        Assert.True(LockedExplorerFolder.WasKeptInSync(LockedExplorerFolder.KeptInSync(Vault), Vault, new FileInfo(video)));

        System.IO.File.WriteAllText(video, "video, edited while locked");
        Assert.False(LockedExplorerFolder.WasKeptInSync(LockedExplorerFolder.KeptInSync(Vault), Vault, new FileInfo(video)));
        Assert.True(CloudFilesProvider.HasUnsentFiles(Vault, []));

        System.IO.File.WriteAllText(video, "video");
        System.IO.File.SetLastWriteTimeUtc(video, DateTime.UtcNow.AddHours(1));
        Assert.True(CloudFilesProvider.HasUnsentFiles(Vault, []));
        File("new.txt", "made while locked");
        Assert.True(CloudFilesProvider.HasUnsentFiles(Vault, []));
    }

    /// <summary>The note holds the names of the vault's files: it goes with the lock's mark (shown again, or the folder deleted).</summary>
    [Fact]
    public void TheNoteGoesWithTheMark()
    {
        File("video.mkv", "video");
        Lock();
        Assert.Single(LockedExplorerFolder.KeptInSync(Vault));
        LockedExplorerFolder.TakeHiddenMark(Vault);
        Assert.Empty(LockedExplorerFolder.KeptInSync(Vault));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "marks"), "*.in-sync.txt"));
    }

    /// <summary>
    /// Live check 2026-12-05: the folder shown again (unlocked) keeps the note, and a lock that comes before a kept file
    /// was made a placeholder again (a plain file still, as the first lock left it) notes it again with what the first
    /// lock noted (its SHA-256 too). A file changed since, or made since, is not noted for it; a placeholder in sync now is
    /// noted as before.
    /// </summary>
    [Fact]
    public void ALockBeforeTheKeptFilesWerePlaceholdersAgainKeepsThemNoted()
    {
        var video = File("video.mkv", "the vault's video");
        var edited = File("edited.txt", "as noted");
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("the vault's video"u8));
        Lock();
        Assert.Equal(sha, LockedExplorerFolder.KeptInSync(Vault)["video.mkv"].Sha256);
        // Shown again: the mark goes, the note stays.
        LockedExplorerFolder.TakeHiddenMark(Vault, keepKeptNote: true);
        Assert.True(LockedExplorerFolder.HasKeptNote(Vault));

        // Locked again before they were placeholders again (plain files now, as Windows left them).
        System.IO.File.WriteAllText(edited, "changed since, a size of its own");
        var made = File("made.txt", "made while unlocked");
        var inSync = File("placeholder.txt", "a placeholder in sync now");
        LockedExplorerFolder.RecordKeptInSync(Vault, "test", isInSync: path => path == inSync,
            attributesOf: info => info is FileInfo { Name: "placeholder.txt" } ? info.Attributes | FileAttributes.ReparsePoint : info.Attributes);
        var kept = LockedExplorerFolder.KeptInSync(Vault);
        Assert.Equal(["placeholder.txt", "video.mkv"], kept.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(sha, kept["video.mkv"].Sha256);
        Assert.True(LockedExplorerFolder.WasKeptInSync(kept, Vault, new FileInfo(video)));
        Assert.False(LockedExplorerFolder.WasKeptInSync(kept, Vault, new FileInfo(made)));
        // (unchanged, it is not unsent; the edited file and the new one are)
        System.IO.File.Delete(edited);
        System.IO.File.Delete(made);
        Assert.False(CloudFilesProvider.HasUnsentFiles(Vault, []));
    }

    /// <summary>
    /// While the folder is shown, the note keeps only the files it names that are still plain files as noted: one made a
    /// placeholder again, one changed and one gone leave it, and it goes once none is left. After the provider has begun
    /// to stop (the lock's own note comes next), nothing is written.
    /// </summary>
    [Fact]
    public void TheNoteIsPrunedOnceItsFilesArePlaceholdersAgain()
    {
        var placeholder = File("a.txt", "made a placeholder again");
        var waiting = File("b.txt", "still being checked");
        var gone = File("c.txt", "deleted since");
        var changed = File("d.txt", "changed since");
        Lock();
        Assert.Equal(4, LockedExplorerFolder.KeptInSync(Vault).Count);
        System.IO.File.Delete(gone);
        System.IO.File.WriteAllText(changed, "changed since, and longer");
        Func<FileInfo, FileAttributes> attributes = info => info.FullName == placeholder ? info.Attributes | FileAttributes.ReparsePoint : info.Attributes;

        // (the provider stopping: nothing written)
        using (var stopped = new CancellationTokenSource())
        {
            stopped.Cancel();
            Assert.False(LockedExplorerFolder.PruneKeptInSync(Vault, stop: stopped.Token, attributesOf: attributes));
            Assert.Equal(4, LockedExplorerFolder.KeptInSync(Vault).Count);
        }
        Assert.True(LockedExplorerFolder.PruneKeptInSync(Vault, attributesOf: attributes));
        Assert.Equal(["b.txt"], LockedExplorerFolder.KeptInSync(Vault).Keys.ToArray());
        Assert.NotNull(LockedExplorerFolder.KeptInSync(Vault)["b.txt"].Sha256);

        System.IO.File.WriteAllText(waiting, "made a placeholder, and edited");
        Assert.False(LockedExplorerFolder.PruneKeptInSync(Vault, attributesOf: attributes));
        Assert.False(LockedExplorerFolder.HasKeptNote(Vault));
        Assert.Empty(Directory.GetFiles(Path.Combine(_root, "marks"), "*.in-sync.txt"));
    }

    [Fact]
    public void NothingNotedMeansEveryPlainFileIsUnsent()
    {
        File("a.txt", "a");
        Assert.Empty(LockedExplorerFolder.KeptInSync(Vault));
        Assert.True(CloudFilesProvider.HasUnsentFiles(Vault, []));
    }

    /// <summary>
    /// Neon H-04 (final audit, first half): a file kept since the lock, edited with its size and time put back (an edit
    /// within the same tick), is not taken for the vault's by the list a removal works from: its bytes are compared with
    /// the SHA-256 the lock's note recorded, not its size and time alone.
    /// </summary>
    [Fact]
    public void AnEditThatKeptItsSizeAndTimeIsNotTakenForTheVaultsFile()
    {
        var doc = File("doc.txt", "ABCD");
        Lock();
        Assert.Single(CloudFilesProvider.InSyncFiles(Vault, []));
        var time = System.IO.File.GetLastWriteTimeUtc(doc);
        System.IO.File.WriteAllText(doc, "WXYZ");
        System.IO.File.SetLastWriteTimeUtc(doc, time);
        Assert.True(LockedExplorerFolder.WasKeptInSync(LockedExplorerFolder.KeptInSync(Vault), Vault, new FileInfo(doc)));
        Assert.Empty(CloudFilesProvider.InSyncFiles(Vault, []));
    }
}
}

// ============================================================================
// Consolidated from: LockedExplorerFolderTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// A locked vault leaves Windows Explorer: its entry leaves the navigation pane, and the cloud-only placeholders of its
/// folder (names whose data is not on this PC) go, while anything with data on this PC stays, byte for byte. All in
/// folders of the tests' own (never a vault folder of this PC).
/// </summary>
// (the marks' folder is shared with KeptInSyncTests: not side by side)
[Collection(LanguageCollection.Name)]
public sealed class LockedExplorerFolderTests : IDisposable
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes Pinned = (FileAttributes)0x00080000;
    private readonly string _root = Path.Combine(TestIsolation.Root, "locked-explorer", Guid.NewGuid().ToString("N"));

    public LockedExplorerFolderTests() => Directory.CreateDirectory(_root);

    /// <summary>
    /// Placeholders cannot be made without a registered sync root: here files and folders whose names end in ".cloud"
    /// stand for cloud-only ones (a reparse point recalled on access, or a folder never opened), everything else is as
    /// Windows says.
    /// </summary>
    private static FileAttributes Simulated(FileSystemInfo info)
    {
        var attributes = info.Attributes;
        if (!info.Name.Contains(".cloud", StringComparison.Ordinal)) return attributes;
        // (a folder never opened is marked RECALL_ON_DATA_ACCESS and OFFLINE, as Windows marks a Cloud Files folder: never
        // RECALL_ON_OPEN, which the product tested up to Wave 3, Fable R-1)
        return info is DirectoryInfo
            ? attributes | FileAttributes.ReparsePoint | RecallOnDataAccess | FileAttributes.Offline
            : attributes | FileAttributes.ReparsePoint | RecallOnDataAccess | (info.Name.Contains("pinned", StringComparison.Ordinal) ? Pinned : 0);
    }

    private string Write(string relative, string text)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void OnlyCloudOnlyPlaceholdersAndFoldersLeftEmptyGoAndEveryFileWithDataStays()
    {
        var vault = Path.Combine(_root, "Vault");
        Directory.CreateDirectory(vault);
        Write(@"Vault\top.cloud.txt", "");
        Write(@"Vault\Docs\a.cloud.pdf", "");
        Write(@"Vault\Docs\pinned.cloud.docx", "");
        var kept = Write(@"Vault\Docs\kept.txt", "kept on this PC");
        var made = Write(@"Vault\made here.txt", "made while locked, not sent yet");
        var hidden = Write(@"Vault\Photos\2026\desktop.ini", "[.ShellClassInfo]");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        var readOnly = Write(@"Vault\Code\.git\objects\ab", "git object");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        Write(@"Vault\Music\Album\track.cloud.flac", "");
        Directory.CreateDirectory(Path.Combine(vault, "Empty", "Inside"));
        Directory.CreateDirectory(Path.Combine(vault, "Never opened.cloud"));
        // A link (junction or symbolic link) is never followed nor removed; what it points at stays.
        var outside = Path.Combine(_root, "Outside");
        var outsideFile = Path.Combine(outside, "x.cloud.txt");
        Directory.CreateDirectory(outside);
        File.WriteAllText(outsideFile, "not the vault's");
        var link = Path.Combine(vault, "Link");
        var hasLink = false;
        try { Directory.CreateSymbolicLink(link, outside); hasLink = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        var result = LockedExplorerFolder.RemoveCloudOnlyPlaceholders(vault, Simulated);

        Assert.False(File.Exists(Path.Combine(vault, "top.cloud.txt")));
        Assert.False(File.Exists(Path.Combine(vault, @"Docs\a.cloud.pdf")));
        Assert.False(File.Exists(Path.Combine(vault, @"Docs\pinned.cloud.docx")));
        Assert.False(Directory.Exists(Path.Combine(vault, "Music")));
        Assert.False(Directory.Exists(Path.Combine(vault, "Empty")));
        Assert.False(Directory.Exists(Path.Combine(vault, "Never opened.cloud")));
        Assert.Equal("kept on this PC", File.ReadAllText(kept));
        Assert.Equal("made while locked, not sent yet", File.ReadAllText(made));
        Assert.Equal("[.ShellClassInfo]", File.ReadAllText(hidden));
        Assert.Equal("git object", File.ReadAllText(readOnly));
        Assert.True((File.GetAttributes(readOnly) & FileAttributes.ReadOnly) != 0);
        if (hasLink) Assert.True(Directory.Exists(link));
        Assert.Equal("not the vault's", File.ReadAllText(outsideFile));
        Assert.True(Directory.Exists(vault));
        Assert.False(result.FolderRemoved);
        Assert.Equal(4, result.FilesRemoved);
        Assert.Equal(4 + (hasLink ? 1 : 0), result.Kept);
    }

    [Fact]
    public void AFolderWithNothingOfThisPcGoesAndIsMadeAgainWhenUnlocked()
    {
        var vault = Path.Combine(_root, "Only cloud");
        Write(@"Only cloud\a.cloud.txt", "");
        Write(@"Only cloud\Sub\b.cloud.txt", "");

        var result = LockedExplorerFolder.RemoveCloudOnlyPlaceholders(vault, Simulated);

        Assert.True(result.FolderRemoved);
        Assert.False(Directory.Exists(vault));
        // Unlocked again: the bridge makes the folder and goes on at once (it never waits for a folder removed while locked).
        Assert.True(LockedExplorerFolder.PrepareForUnlock(vault));
        Assert.True(Directory.Exists(vault));
        // A drive that is not there (a virtual disk not mounted yet) is waited for, and nothing is made.
        var missingDrive = Enumerable.Range('D', 23).Select(letter => $"{(char)letter}:\\").FirstOrDefault(drive => !Directory.Exists(drive));
        if (missingDrive is not null) Assert.False(LockedExplorerFolder.PrepareForUnlock(Path.Combine(missingDrive, "CryptDrive", "Vault")));
    }

    [Fact]
    public void PlainFilesAreNeverTakenForPlaceholders()
    {
        // Without a cloud reparse point nothing is cloud-only, offline or not.
        Assert.False(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.Archive));
        Assert.False(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.Offline));
        Assert.False(LockedExplorerFolder.IsCloudOnlyFile(RecallOnDataAccess));
        Assert.False(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.ReparsePoint));
        Assert.False(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.Directory | FileAttributes.ReparsePoint | RecallOnDataAccess));
        Assert.True(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.ReparsePoint | RecallOnDataAccess));
        Assert.True(LockedExplorerFolder.IsCloudOnlyFile(FileAttributes.ReparsePoint | FileAttributes.Offline));

        // Real files under the tests' folder, as Windows reports them: all stay.
        var vault = Path.Combine(_root, "Plain");
        var files = new[] { Write(@"Plain\a.txt", "a"), Write(@"Plain\Sub\b.bin", "b") };
        File.SetAttributes(files[1], FileAttributes.Offline);
        var result = LockedExplorerFolder.RemoveCloudOnlyPlaceholders(vault);
        Assert.All(files, file => Assert.True(File.Exists(file)));
        Assert.Equal(0, result.FilesRemoved);
        Assert.False(result.FolderRemoved);
        // A drive's root, or a folder that is not there: nothing done.
        Assert.False(LockedExplorerFolder.RemoveCloudOnlyPlaceholders(Path.GetPathRoot(_root)!).FolderRemoved);
        Assert.False(LockedExplorerFolder.RemoveCloudOnlyPlaceholders(Path.Combine(_root, "missing")).FolderRemoved);
    }

    [Fact]
    public void PartialDirty_cloud_placeholder_is_preserved_by_HideWhileLocked_IsUnsentReparseFile_and_CloudOnlyFiles()
    {
        const uint partialDirtyTag = 0x9000001Au; // IO_REPARSE_TAG_CLOUD: PARTIAL | PARTIALLY_ON_DISK, IN_SYNC = 0
        const uint inSyncCloudTag = 0x9000601Au;  // IO_REPARSE_TAG_CLOUD_6: IN_SYNC = 1, PARTIAL = 1
        const uint recallAttrs = 0x00403620u;     // Archive | SparseFile | ReparsePoint | Offline | RecallOnDataAccess
        const uint pinnedBit = 0x00080000u;

        // 1. CloudFilesProvider.IsUnsentReparseFile MUST inspect IN_SYNC even when RecallOnDataAccess|Offline are set.
        Assert.True(CloudFilesProvider.IsUnsentReparseFile(
            (FileAttributes)recallAttrs,
            linkTarget: null,
            () => FileHandles.IsInSyncState(recallAttrs, partialDirtyTag)));
        Assert.False(CloudFilesProvider.IsUnsentReparseFile(
            (FileAttributes)recallAttrs,
            linkTarget: null,
            () => FileHandles.IsInSyncState(recallAttrs, inSyncCloudTag)));

        var prevAttr = FileHandles.AttributeTagExForTesting.Value;
        var prevMark = LockedExplorerFolder.MarkFolderForTesting;
        try
        {
            LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "partial-marks");

            // 2. LockedExplorerFolder.HideWhileLocked MUST keep a partial-dirty placeholder (IN_SYNC = 0) and a pinned placeholder,
            //    while genuinely deleting a clean IN_SYNC cloud-only placeholder on the same code path.
            var dirtyDir = Directory.CreateDirectory(Path.Combine(_root, "hide-dirty")).FullName;
            var dirtyFile = Path.Combine(dirtyDir, "partial-dirty.bin");
            File.WriteAllBytes(dirtyFile, "unsent local edit"u8.ToArray());
            File.SetAttributes(dirtyFile, FileAttributes.Archive | FileAttributes.Offline);

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, partialDirtyTag);
            var dirtyResult = LockedExplorerFolder.HideWhileLocked(dirtyDir, "dirty-test");
            Assert.NotNull(dirtyResult);
            Assert.Equal(0, dirtyResult!.FilesRemoved);
            Assert.True(File.Exists(dirtyFile));

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs | pinnedBit, inSyncCloudTag);
            var pinnedResult = LockedExplorerFolder.HideWhileLocked(dirtyDir, "pinned-test");
            Assert.NotNull(pinnedResult);
            Assert.Equal(0, pinnedResult!.FilesRemoved);
            Assert.True(File.Exists(dirtyFile));

            var cleanDir = Directory.CreateDirectory(Path.Combine(_root, "hide-clean")).FullName;
            var cleanFile = Path.Combine(cleanDir, "clean-stub.bin");
            File.WriteAllBytes(cleanFile, []);
            File.SetAttributes(cleanFile, FileAttributes.Archive | FileAttributes.Offline);

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, inSyncCloudTag);
            var cleanResult = LockedExplorerFolder.HideWhileLocked(cleanDir, "clean-test");
            Assert.NotNull(cleanResult);
            Assert.Equal(1, cleanResult!.FilesRemoved);
            Assert.False(File.Exists(cleanFile));

            // 3. VaultCatalog.CloudOnlyFiles & RemoveRenamedLeftover MUST require IN_SYNC and preserve partial-dirty placeholders.
            var renameDir = Directory.CreateDirectory(Path.Combine(_root, "rename-dirty")).FullName;
            var renameDirty = Path.Combine(renameDir, "partial-dirty.bin");
            File.WriteAllBytes(renameDirty, "unsent rename edit"u8.ToArray());
            File.SetAttributes(renameDirty, FileAttributes.Archive | FileAttributes.Offline);

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, partialDirtyTag);
            Assert.Empty(CryptDrive.Upload.VaultCatalog.CloudOnlyFiles(renameDir, []));
            var emptySnap = new CryptDrive.Upload.VaultCatalog.RenamedFolderSnapshot([], [], []);
            Assert.False(CryptDrive.Upload.VaultCatalog.RemoveRenamedLeftover(renameDir, emptySnap));
            Assert.True(File.Exists(renameDirty));

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, inSyncCloudTag);
            var cleanReceipts = CryptDrive.Upload.VaultCatalog.CloudOnlyFiles(renameDir, []);
            Assert.Single(cleanReceipts);
            Assert.True(CryptDrive.Upload.VaultCatalog.RemoveRenamedLeftover(renameDir, emptySnap));
            Assert.False(File.Exists(renameDirty));
        }
        finally
        {
            FileHandles.AttributeTagExForTesting.Value = prevAttr;
            LockedExplorerFolder.MarkFolderForTesting = prevMark;
        }
    }

    [Fact]
    public async Task Folder_move_out_and_null_baseline_delete_never_delete_remote_file_in_NativeVaultBackend()
    {
        var vaultDir = Path.Combine(_root, "nv-typeflip");
        var created = CryptDrive.Crypto.CryptomatorVaultCreator.Create(vaultDir, "pass-1234");
        using var vault = new NativeVault(created.Folder, CryptDrive.Crypto.VaultKeys.UnlockWithPassword(created.Folder, "pass-1234"));
        await using var backend = new NativeVaultBackend(vault);

        // 1. C-1 #4: A folder F1 is moved out locally, while remotely F1 was replaced by a regular file.
        //    Both CompleteOutOfRootRenameAsync(isDirectory: true) and DeleteDirectoryFromSyncRootAsync MUST refuse to delete the file.
        await backend.AddDirectoryAsync("Target");
        await backend.DeleteAsync("Target");
        await using (var ms = new MemoryStream("precious file bytes"u8.ToArray()))
            await backend.PutFileAsync("Target", ms);

        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "nv-sync-root")).FullName;
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-nv-c1",
            BaselineFile = Path.Combine(_root, "nv-c1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };
        provider.SyncState.SetBaseline("seed.txt", new SyncBaseline("v-nv-c1", "seed-id", "seed-rev", null, 1, null), flushNow: true);

        Assert.False(await backend.DeleteDirectoryFromSyncRootAsync("Target"));
        await provider.CompleteOutOfRootRenameAsync(Path.Combine(syncRoot, "Target"), Path.Combine(_root, "outside", "Target"), isDirectory: true);

        var stillFile = await backend.CurrentFileAsync("Target");
        Assert.NotNull(stillFile);
        Assert.False(stillFile!.IsDirectory);
        using (var readBack = new MemoryStream())
        {
            await backend.ReadFileAsync("Target", readBack);
            Assert.Equal("precious file bytes", System.Text.Encoding.UTF8.GetString(readBack.ToArray()));
        }

        // 2. C-1 #4 happy & missing paths: moving out a genuine synced folder deletes it cleanly, and a missing folder is idempotent.
        await backend.AddDirectoryAsync("RealFolder");
        await backend.ListChildrenNowAsync("RealFolder");
        await provider.CompleteOutOfRootRenameAsync(Path.Combine(syncRoot, "RealFolder"), Path.Combine(_root, "outside", "RealFolder"), isDirectory: true);
        Assert.DoesNotContain(await backend.ListChildrenNowAsync(""), e => e.Path == "RealFolder");
        Assert.True(await backend.DeleteDirectoryFromSyncRootAsync("MissingFolder"));

        // 3. C-1 #3 / HIGH-1: Null baseline MUST NOT delete even when Index.Entries is warm from a prior listing.
        await using (var ms = new MemoryStream("remote-B"u8.ToArray()))
            await backend.PutFileAsync("unseen.txt", ms);
        backend.Index.Entries.TryRemove("unseen.txt", out _);
        Assert.False(await provider.DeleteFromVaultAsync("unseen.txt", isDirectory: false));
        Assert.NotNull(await backend.CurrentFileAsync("unseen.txt"));

        // Warm Index.Entries via ListChildrenNowAsync: still MUST NOT delete without a recorded SyncState baseline.
        _ = await backend.ListChildrenNowAsync("");
        Assert.True(backend.Index.Entries.ContainsKey("unseen.txt"));
        Assert.False(await provider.DeleteFromVaultAsync("unseen.txt", isDirectory: false));
        Assert.NotNull(await backend.CurrentFileAsync("unseen.txt"));

        // 4. HIGH-2: DeleteDirectoryFromSyncRootAsync refuses any non-empty folder (even ordinary files), and
        //    CompleteOutOfRootRenameAsync deletes verified files individually and removes folders bottom-up only when empty.
        await backend.AddDirectoryAsync("Tree");
        await backend.AddDirectoryAsync("Tree/Sub");
        await using (var ms = new MemoryStream("ordinary-file"u8.ToArray()))
            await backend.PutFileAsync("Tree/Sub/ordinary.txt", ms);
        Assert.False(await backend.DeleteDirectoryFromSyncRootAsync("Tree/Sub"));
        Assert.False(await backend.DeleteDirectoryFromSyncRootAsync("Tree"));
        Assert.NotNull(await backend.CurrentFileAsync("Tree/Sub/ordinary.txt"));

        // Inject an unseen concurrent remote file into Tree/Sub right during DeleteVersionAsync of a synced sibling.
        var knownEntry = await backend.CurrentFileAsync("Tree/Sub/ordinary.txt");
        Assert.NotNull(knownEntry);
        provider.SyncState.SetBaseline("Tree/Sub/ordinary.txt", new SyncBaseline("v-nv-c1", knownEntry!.ObjectId ?? "", knownEntry.Revision ?? "", null, knownEntry.PlaintextSize, null), flushNow: true);
        await using var racingBackend = new InjectOnDeleteBackend(backend, async () =>
        {
            await using var injected = new MemoryStream("concurrent-remote-arrival"u8.ToArray());
            await backend.PutFileAsync("Tree/Sub/new-remote.txt", injected);
        });
        using var racingProvider = new CloudFilesProvider(syncRoot, racingBackend)
        {
            VaultId = "v-nv-c1-race",
            BaselineFile = Path.Combine(_root, "nv-c1-race.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };
        racingProvider.SyncState.SetBaseline("Tree/Sub/ordinary.txt", new SyncBaseline("v-nv-c1-race", knownEntry.ObjectId ?? "", knownEntry.Revision ?? "", null, knownEntry.PlaintextSize, null), flushNow: true);
        Directory.CreateDirectory(Path.Combine(syncRoot, "Tree", "Sub"));
        await racingProvider.LocalCreatedAsync(new FileSystemEventArgs(WatcherChangeTypes.Created, Path.Combine(syncRoot, "Tree"), "Sub"));
        Directory.Delete(Path.Combine(syncRoot, "Tree"), recursive: true);
        await racingProvider.CompleteOutOfRootRenameAsync(Path.Combine(syncRoot, "Tree"), Path.Combine(_root, "outside", "Tree"), isDirectory: true);

        var survivedUnseen = await backend.CurrentFileAsync("Tree/Sub/new-remote.txt");
        Assert.NotNull(survivedUnseen);
        Assert.Contains(await backend.ListChildrenNowAsync("Tree"), e => e.Path == "Tree/Sub");
    }

    private sealed class InjectOnDeleteBackend(IVaultBackend inner, Func<Task> onFirstDeleteVersion) : IVaultBackend
    {
        private int _injected;
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteDirectoryFromSyncRootAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteDirectoryFromSyncRootAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, cancellationToken);
        public async Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default)
        {
            var deleted = await inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
            if (deleted && Interlocked.Exchange(ref _injected, 1) == 0)
                await onFirstDeleteVersion();
            return deleted;
        }
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// With Windows' Cloud Files for real (it registers a sync root of the tests' own, so it runs only when
    /// CRYPTDRIVE_CLOUD_FILES_TESTS=1): unlocked, the vault's names are placeholders and a file kept on this PC has its
    /// data; locked, the entry leaves Explorer and only the kept file (and a file made while locked) stays; unlocked again,
    /// every name is back, and the kept file is as it was.
    /// </summary>
    [Fact]
    public async Task LockingAndUnlockingWithWindowsCloudFiles()
    {
        Assert.True(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
            && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal),
            "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI lock/unlock tests.");
        var syncRoot = Path.Combine(Path.GetTempPath(), "CryptDriveLockTest-" + Guid.NewGuid().ToString("N")[..8], "Vault");
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
        var vault = new FakeVault();
        vault.Add("top.txt", "top");
        vault.AddDirectory("Docs");
        vault.Add("Docs/a.txt", "kept: the data of a");
        vault.Add("Docs/b.txt", "bbb");
        vault.AddDirectory("Empty");
        try
        {
            using (var provider = new CloudFilesProvider(syncRoot, vault) { DisplayName = "CryptDrive lock test" })
            {
                provider.Start();
                Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
                // (the root's names are made by the provider's first look at the vault, a moment after it starts: Windows does
                // not ask the provider for its own process's listing)
                for (var wait = 0; wait < 150 && Names(syncRoot).Length < 3; wait++) await Task.Delay(100);
                Assert.Equal(["Docs", "Empty", "top.txt"], Names(syncRoot));
                // (opened as Explorer would, from another process: Windows does not ask the provider for its own process)
                Assert.Equal(["a.txt", "b.txt"], NamesSeenByAnotherProcess(Path.Combine(syncRoot, "Docs")));
                // "Always keep on this device" on a: its data comes to this PC.
                provider.Pin("Docs/a.txt");
                var a = Path.Combine(syncRoot, "Docs", "a.txt");
                for (var wait = 0; wait < 100 && (File.GetAttributes(a) & RecallOnDataAccess) != 0; wait++) await Task.Delay(100);
                Assert.Equal(0, (int)(File.GetAttributes(a) & RecallOnDataAccess));
                Assert.NotEqual(0, (int)(File.GetAttributes(Path.Combine(syncRoot, "top.txt")) & RecallOnDataAccess));
            }
            // Locked (the provider has disconnected): out of Explorer, and only what has data here stays.
            var result = LockedExplorerFolder.HideWhileLocked(syncRoot, "CryptDrive lock test");
            Assert.NotNull(result);
            Assert.False(ShellSyncRootRegistration.IsRegistered(syncRoot));
            Assert.Equal(["Docs"], Names(syncRoot));
            // Out of Explorer, the folder is a plain one: a file can be saved in it while locked (sent when unlocked).
            File.WriteAllText(Path.Combine(syncRoot, "made while locked.txt"), "new");
            Assert.Equal(["Docs", "made while locked.txt"], Names(syncRoot));
            Assert.Equal(["a.txt"], Names(Path.Combine(syncRoot, "Docs")));
            Assert.Equal("kept: the data of a", File.ReadAllText(Path.Combine(syncRoot, "Docs", "a.txt")));
            Assert.Equal("new", File.ReadAllText(Path.Combine(syncRoot, "made while locked.txt")));

            // Unlocked again: registered, every name back, the kept file as it was (and still kept), the new file sent.
            Assert.True(LockedExplorerFolder.PrepareForUnlock(syncRoot));
            using (var provider = new CloudFilesProvider(syncRoot, vault) { DisplayName = "CryptDrive lock test" })
            {
                provider.Start();
                Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
                for (var wait = 0; wait < 150 && (Names(syncRoot).Length < 4 || Names(Path.Combine(syncRoot, "Docs")).Length < 2 || !vault.Has("made while locked.txt")); wait++) await Task.Delay(100);
                Assert.Equal(["Docs", "Empty", "made while locked.txt", "top.txt"], Names(syncRoot));
                Assert.Equal(["a.txt", "b.txt"], Names(Path.Combine(syncRoot, "Docs")));
                var a = Path.Combine(syncRoot, "Docs", "a.txt");
                Assert.Equal(0, (int)(File.GetAttributes(a) & RecallOnDataAccess));
                Assert.NotEqual(0, (int)(File.GetAttributes(a) & Pinned));
                Assert.Equal("kept: the data of a", File.ReadAllText(a));
                Assert.True(vault.Has("made while locked.txt"));
                Assert.Equal(0, vault.Deletes);
            }
            // Removed as when the app ends locked: nothing left of the test in Explorer.
            LockedExplorerFolder.HideWhileLocked(syncRoot, "CryptDrive lock test");
            Assert.False(ShellSyncRootRegistration.IsRegistered(syncRoot));
        }
        finally
        {
            LockedExplorerFolder.MarkFolderForTesting = null;
            try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); }
            catch (COMException) { }
            try { Directory.Delete(Path.GetDirectoryName(syncRoot)!, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    [Fact]
    public async Task DehydratedCloudPlaceholder_LastWriteTimeTouch_RecoversInSyncAndCleansOnLock()
    {
        Assert.True(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
            && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal),
            "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        var syncRoot = Path.Combine(Path.GetTempPath(), "CryptDriveTouchTest-" + Guid.NewGuid().ToString("N")[..8], "Vault");
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks-touch");
        var vault = new FakeVault();
        vault.Add("secret-report.txt", "top-secret-payload-content");
        try
        {
            var stub = Path.Combine(syncRoot, "secret-report.txt");
            using (var provider = new CloudFilesProvider(syncRoot, vault) { DisplayName = "CryptDrive touch test", VaultId = "v-med2" })
            {
                provider.Start();
                for (var wait = 0; wait < 150 && !File.Exists(stub); wait++) await Task.Delay(100);
                Assert.True(File.Exists(stub));
                Assert.NotEqual(0, (int)(File.GetAttributes(stub) & RecallOnDataAccess));
                Assert.True(CloudFilesProvider.IsInSyncPlaceholder(stub));

                // 1. Touch LastWriteTime on the dehydrated cloud-only placeholder while connected:
                //    Windows clears IN_SYNC (CF_INSYNC_POLICY_FILE_LAST_WRITE_TIME), and the provider must
                //    re-mark IN_SYNC and never wedge HasUnsentFiles.
                File.SetLastWriteTimeUtc(stub, DateTime.UtcNow.AddMinutes(-5));
                Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], "v-med2"));
                for (var wait = 0; wait < 100 && !CloudFilesProvider.IsInSyncPlaceholder(stub); wait++) await Task.Delay(100);
                Assert.True(CloudFilesProvider.IsInSyncPlaceholder(stub), "Dehydrated placeholder must recover IN_SYNC after LastWriteTime touch.");
                Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], "v-med2"));

                // 2. Touch LastWriteTime again immediately before disconnecting (before 750ms debounce runs):
                //    even with IN_SYNC cleared on NTFS, OnDiskDataSize == 0 && ModifiedDataSize == 0 confirms
                //    zero local bytes so HasUnsentFiles stays false and lock cleanup removes the stub cleanly!
                File.SetLastWriteTimeUtc(stub, DateTime.UtcNow.AddMinutes(-10));
            }

            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], "v-med2"));
            var result = LockedExplorerFolder.HideWhileLocked(syncRoot, "CryptDrive touch test", "v-med2");
            Assert.NotNull(result);
            Assert.False(File.Exists(stub), "0-byte dehydrated placeholder with touched LastWriteTime must be removed on vault lock.");
            Assert.Equal(0, vault.Deletes);
        }
        finally
        {
            LockedExplorerFolder.MarkFolderForTesting = null;
            try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); }
            catch (COMException) { }
            try { Directory.Delete(Path.GetDirectoryName(syncRoot)!, recursive: true); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    private static string[] Names(string folder) => Directory.EnumerateFileSystemEntries(folder).Select(entry => Path.GetFileName(entry)!).Order(StringComparer.Ordinal).ToArray();

    /// <summary>The names in a folder as another process lists them (cmd's dir, no window).</summary>
    private static string[] NamesSeenByAnotherProcess(string folder)
    {
        using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", $"/d /c dir /b /a \"{folder}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(30_000);
        return output.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal).ToArray();
    }

    /// <summary>A vault in memory: what the provider lists, reads and stores.</summary>
    private sealed class FakeVault : IVaultBackend
    {
        private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.OrdinalIgnoreCase);
        private readonly DateTimeOffset _time = DateTimeOffset.UtcNow.AddDays(-1);
        public VaultIndex Index { get; } = new();
        public int Deletes;

        public void Add(string path, string text)
        {
            _files[path] = System.Text.Encoding.UTF8.GetBytes(text);
            Index.Entries[path] = new VaultEntry(path, false, _files[path].Length, _time);
        }

        public void AddDirectory(string path) => Index.Entries[path] = new VaultEntry(path, true, 0, _time);

        public bool Has(string path) => _files.ContainsKey(path);

        private static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>(Index.Entries.Values.Where(entry => Parent(entry.Path).Equals(directory.Trim('/'), StringComparison.OrdinalIgnoreCase)).ToList());

        public async Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) =>
            await destination.WriteAsync(_files[vaultPath], cancellationToken);

        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            var data = _files[vaultPath];
            var count = (int)Math.Max(0, Math.Min(destination.Length, data.Length - offset));
            data.AsMemory((int)offset, count).CopyTo(destination);
            return Task.FromResult(count);
        }

        public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default)
        {
            using var copy = new MemoryStream();
            await plaintext.CopyToAsync(copy, cancellationToken);
            _files[vaultPath] = copy.ToArray();
            Index.Entries[vaultPath] = new VaultEntry(vaultPath, false, copy.Length, DateTimeOffset.UtcNow);
        }

        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
        {
            AddDirectory(vaultPath);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Deletes);
            _files.TryRemove(vaultPath, out _);
            Index.Entries.TryRemove(vaultPath, out _);
            return Task.CompletedTask;
        }

        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Index.Entries.TryGetValue(vaultPath, out var entry) && !entry.IsDirectory ? entry : null);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
}

// ============================================================================
// Consolidated from: RenameLeftoverTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// A renamed vault's former Explorer folder (live check, 2026-12-02): files that had been opened or kept on this PC
/// stayed there decrypted, in a folder no longer CryptDrive's. It now goes with the copies of the vault's files it held
/// at the rename; only what was put there (or changed) since stays.
/// </summary>
public sealed class RenameLeftoverTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "rename-leftover", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private string Folder(params (string Path, string Text)[] files)
    {
        var folder = Path.Combine(_root, "E2E検証保管庫");
        foreach (var (path, text) in files)
        {
            var full = Path.Combine(folder, path.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }
        return folder;
    }

    [Fact]
    public void TheVaultsDecryptedCopiesGoWithTheFolder()
    {
        var folder = Folder(("test.txt", "UPPER CASE REPLACEMENT"), ("魔女の宅急便 (1989).mkv", "video"), ("テスト動画/copy.mkv", "video"));
        File.SetAttributes(Path.Combine(folder, "test.txt"), FileAttributes.ReadOnly);
        var snapshot = VaultCatalog.SnapshotRenamedFolder(folder, [], isVaults: _ => true);
        Assert.Equal(3, snapshot.Files.Count);
        Assert.Contains(Path.Combine(folder, "テスト動画", "copy.mkv"), snapshot.Files.Select(file => file.Path));

        Assert.True(VaultCatalog.RemoveRenamedLeftover(folder, snapshot));
        Assert.False(Directory.Exists(folder));
    }

    [Fact]
    public void WhatWasPutThereOrChangedSinceStays()
    {
        var folder = Folder(("a.txt", "in the vault"), ("sub/b.txt", "in the vault"), ("sub/c.txt", "in the vault"));
        var snapshot = VaultCatalog.SnapshotRenamedFolder(folder, [], isVaults: _ => true);
        File.WriteAllText(Path.Combine(folder, "new.txt"), "put there after the rename");
        File.WriteAllText(Path.Combine(folder, "sub", "c.txt"), "changed after the rename");
        File.SetLastWriteTimeUtc(Path.Combine(folder, "sub", "c.txt"), DateTime.UtcNow.AddMinutes(5));

        Assert.False(VaultCatalog.RemoveRenamedLeftover(folder, snapshot));
        Assert.False(File.Exists(Path.Combine(folder, "a.txt")));
        Assert.False(File.Exists(Path.Combine(folder, "sub", "b.txt")));
        Assert.Equal("put there after the rename", File.ReadAllText(Path.Combine(folder, "new.txt")));
        Assert.Equal("changed after the rename", File.ReadAllText(Path.Combine(folder, "sub", "c.txt")));
    }

    [Fact]
    public void OnlyWhatWasTheVaultsAtTheRenameGoes()
    {
        // (astra 02: a file saved while the rename's dialog was open, not sent yet, is no placeholder in sync: it stays,
        // and so does a folder kept on this PC only on purpose, with what is in it)
        var folder = Folder(("a.txt", "in the vault"), ("saved-meanwhile.txt", "not sent yet"), (".venv/pyvenv.cfg", "home"), ("sub/b.txt", "in the vault"));
        Directory.CreateDirectory(Path.Combine(folder, ".venv", "empty"));
        var snapshot = VaultCatalog.SnapshotRenamedFolder(folder, [".venv"], isVaults: file => file.Name is "a.txt" or "b.txt" or "pyvenv.cfg");
        Assert.Equal(2, snapshot.Files.Count);

        Assert.False(VaultCatalog.RemoveRenamedLeftover(folder, snapshot));
        Assert.False(File.Exists(Path.Combine(folder, "a.txt")));
        Assert.False(Directory.Exists(Path.Combine(folder, "sub")));
        Assert.Equal("not sent yet", File.ReadAllText(Path.Combine(folder, "saved-meanwhile.txt")));
        Assert.Equal("home", File.ReadAllText(Path.Combine(folder, ".venv", "pyvenv.cfg")));
        Assert.True(Directory.Exists(Path.Combine(folder, ".venv", "empty")));
    }

    [Fact]
    public void AFolderThatIsGoneAlreadyIsDone()
    {
        var snapshot = VaultCatalog.SnapshotRenamedFolder(Path.Combine(_root, "missing"), []);
        Assert.Empty(snapshot.Files);
        Assert.True(VaultCatalog.RemoveRenamedLeftover(Path.Combine(_root, "missing"), snapshot));
    }
}
}

// ============================================================================
// Consolidated from: ContractVerificationTests.FinalAudit.cs (12 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Collections.Concurrent;
using System.Windows.Input;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The final release audit (the private audit report final-master-audit-fable52.md) through the real paths:
/// T0-4 (another PC's changes reach every folder shown, through the provider and the vault's change feed), T1-1 (deletes
/// bound to the version seen, in CryptDrive's explorer, Windows Explorer's folder and Google Drive's storage), T1-3 (the
/// status bar's notices and a replacing stopped half way), T1-4 (the list's keys), T1-6 (a lock while a transfer's vault
/// is opened) and T1-7 (Windows' light and dark).
/// </summary>
public sealed partial class ContractVerificationTests
{
    // ================================================================= T0-4: another PC's changes, every folder shown

    /// <summary>
    /// A vault folder of this PC that a vault takes for one in Google Drive, with a change feed the test fills as Drive's
    /// does (the encrypted folders whose items changed, "d/XX/YYYY"; null the first time: look at everything).
    /// </summary>
    private sealed class FeedFolder(string location, string folder) : IVaultStorage
    {
        private readonly LocalVaultStorage _local = new(folder);
        private bool _asked;
        public readonly ConcurrentQueue<string> Changes = new();
        public string Location => location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => _local.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => _local.List(directory);
        public byte[] ReadAllBytes(string path) => _local.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            _local.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => _local.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            _local.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => _local.CreateDirectory(path);
        public void Delete(string path) => _local.Delete(path);
        public void Move(string oldPath, string newPath) => _local.Move(oldPath, newPath);
        public Task<IReadOnlyCollection<string>?> ChangedFoldersAsync(CancellationToken cancellationToken)
        {
            if (!_asked)
            {
                _asked = true;
                return Task.FromResult<IReadOnlyCollection<string>?>(null);
            }
            var changed = new List<string>();
            while (Changes.TryDequeue(out var changedFolder)) changed.Add(changedFolder);
            return Task.FromResult<IReadOnlyCollection<string>?>(changed);
        }
        public void Dispose() { }
    }

    /// <summary>A vault behind a provider whose look at one folder fails once (no connection for a moment).</summary>
    private sealed class FailingOnce(IVaultBackend inner, string folder) : IVaultBackend
    {
        private int _failed;
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            directory == folder && Interlocked.Exchange(ref _failed, 1) == 0 ? throw new IOException("no answer for a moment (test)") : inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => inner.ChangedDirectoriesAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>
    /// A vault whose items another PC changes (<c>Other</c>, writing to its folder), shown in a folder of this PC by a
    /// provider that reads it through a change feed the test fills (<c>Feed</c>), with the given folders opened here.
    /// </summary>
    private async Task<(CloudFilesProvider Provider, NativeVault Other, FeedFolder Feed, string Root)> FeedProvider(string[] opened, Func<IVaultBackend, IVaultBackend>? wrap = null)
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "feed-" + Guid.NewGuid().ToString("N")[..8]), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var other = new NativeVault(created.Folder, key.ToArray());
        foreach (var folder in opened) await other.CreateDirectoryAsync(folder);
        var location = VaultStorage.GoogleDrivePrefix + "feed-" + Guid.NewGuid().ToString("N");
        var feed = new FeedFolder(location, created.Folder);
        VaultStorage.Register(feed);
        IVaultBackend backend = new NativeVaultBackend(new NativeVault(location, key));
        if (wrap is not null) backend = wrap(backend);
        var root = Directory.CreateDirectory(Path.Combine(_root, "feed-explorer-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        // (folders Windows populated here before: they hold no RECALL_ON_OPEN mark)
        foreach (var folder in opened) Directory.CreateDirectory(Path.Combine(root, folder.Replace('/', '\\')));
        var provider = new CloudFilesProvider(root, backend)
        {
            VaultId = "vault-feed", BaselineFile = Path.Combine(_root, "baselines", Guid.NewGuid().ToString("N") + ".baseline"), Placeholders = new StandInPlaceholders()
        };
        return (provider, other, feed, root);
    }

    private static Task Written(NativeVault vault, string path) => vault.WriteAsync(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes("written by another PC: " + path)));

    private static string Shown(string root, string path) => Path.Combine(root, path.Replace('/', '\\'));

    /// <summary>
    /// T0-4 (path B): a change in folder A makes the vault forget where it saw A and everything below it. The provider
    /// looked at A alone, so a change in A/B afterwards could no longer be placed, and was lost for good. Now the folders
    /// shown below a changed one are looked at with it (which reads them again), and A/B's change reaches this PC.
    /// </summary>
    [Fact]
    public async Task T0_4_a_change_below_a_folder_that_changed_still_reaches_this_pc()
    {
        var (provider, other, feed, root) = await FeedProvider(["A", "A/B"]);
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/first.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.True(File.Exists(Shown(root, "A/B/first.txt")));
        await Written(other, "A/new-in-a.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/new-in-a.txt")));
        await Written(other, "A/B/new-in-b.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A/B")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/new-in-b.txt")), "a change in A/B after A changed was lost");
    }

    /// <summary>T0-4 (path B at the top): a change at the vault's top made it forget every folder; every folder shown is looked at with it, and a deep change later still reaches this PC.</summary>
    [Fact]
    public async Task T0_4_a_change_at_the_top_then_deep_down_reaches_this_pc()
    {
        var (provider, other, feed, root) = await FeedProvider(["A", "A/B", "A/B/C"]);
        using var _p = provider;
        using var _o = other;
        Assert.True(await provider.FirstRefreshAsync());
        await Written(other, "top.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "top.txt")));
        await Written(other, "A/B/C/deep.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A/B/C")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/C/deep.txt")), "a deep change after a change at the top was lost");
    }

    /// <summary>
    /// T0-4 (path A, with T0-5): right after start, before the pinned scan has found anything, the feed's first answer
    /// ("look at everything") reaches every folder Windows populated here: they are remembered before the first look.
    /// </summary>
    [Fact]
    public async Task T0_4_the_first_look_after_start_reaches_every_folder_shown()
    {
        var (provider, other, _, root) = await FeedProvider(["A", "A/B"]);
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/while-closed.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.True(File.Exists(Shown(root, "A/B/while-closed.txt")));
    }

    /// <summary>T0-4 (Astra S3 H06): a folder whose look failed once is looked at again with the next round, though the feed names it no more.</summary>
    [Fact]
    public async Task T0_4_a_folder_whose_look_failed_is_looked_at_again()
    {
        var (provider, other, _, root) = await FeedProvider(["A", "A/B"], backend => new FailingOnce(backend, "A/B"));
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/late.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.False(File.Exists(Shown(root, "A/B/late.txt")));
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/late.txt")), "a folder whose look failed was never looked at again");
    }

    /// <summary>T0-4: which folders a round looks at (shallowest first): a changed folder with every shown folder below it, all of them for the top, and those that failed.</summary>
    [Fact]
    public void T0_4_a_round_looks_at_the_folders_below_a_changed_one()
    {
        string[] known = ["", "A", "A/B", "A/B/C", "AB", "X"];
        Assert.Equal(["A", "A/B", "A/B/C"], CloudFilesProvider.FoldersToLookAt(["A"], known, []));
        Assert.Equal(["", "A", "AB", "X", "A/B", "A/B/C"], CloudFilesProvider.FoldersToLookAt([""], known, []));
        Assert.Equal(["X", "A/B/C"], CloudFilesProvider.FoldersToLookAt(["unknown", "A/B/C"], known, ["X", "gone"]));
        Assert.Equal(known.Length, CloudFilesProvider.FoldersToLookAt(null, known, []).Count);
    }

    // ================================================================= T1-1: deletes bound to the version seen

    /// <summary>
    /// T1-1: a file deleted from a listing older than another PC's change (CryptDrive's explorer) is a conflict: the newer
    /// version stays. A search result (no version) is looked up again: deleted at its version now while it is as shown,
    /// not at all once it changed. Windows Explorer's delete is bound to the ancestor's version the same way: the newer
    /// version stays (and comes back in Explorer's folder), the ancestor's version is deleted, and its ancestor forgotten.
    /// </summary>
    [Fact]
    public async Task T1_1_a_delete_from_an_old_listing_is_a_conflict_and_the_newer_version_stays()
    {
        var (mine, folder) = LocalVault();
        await mine.WriteAsync("doc.txt", new MemoryStream("first"u8.ToArray()));
        await using var fileSystem = new NativeVaultFileSystem("contracts-t11", "V", mine);
        var shown = (await fileSystem.ListAsync("")).Single(item => item.Name == "doc.txt");
        Assert.NotNull(shown.Version);
        using (var other = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "password")))
            await other.WriteAsync("doc.txt", new MemoryStream("newer, from another PC"u8.ToArray()));
        await Assert.ThrowsAsync<StorageConflictException>(() => VaultExplorerWindow.DeleteShownFileAsync(fileSystem, shown));
        Assert.Equal("newer, from another PC", System.Text.Encoding.UTF8.GetString(await ReadAll(mine, "doc.txt")));
        var now = (await fileSystem.FindAsync("doc.txt"))!;
        Assert.False(await VaultExplorerWindow.DeleteShownFileAsync(fileSystem, now with { Version = null, Size = now.Size + 1 }));
        Assert.NotNull(await fileSystem.FindAsync("doc.txt"));
        Assert.True(await VaultExplorerWindow.DeleteShownFileAsync(fileSystem, now with { Version = null }));
        Assert.Null(await fileSystem.FindAsync("doc.txt"));

        // Windows Explorer's folder: its delete is bound to the version this PC last shared (the ancestor).
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        using var check = new NativeVault(folder, key.ToArray());
        await check.WriteAsync("report.txt", new MemoryStream("as this PC had it"u8.ToArray()));
        var shared = (await check.FindNowAsync("report.txt"))!;
        using var provider = new CloudFilesProvider(Directory.CreateDirectory(Path.Combine(_root, "t11-explorer")).FullName, new NativeVaultBackend(new NativeVault(folder, key)))
        {
            VaultId = "vault-t11", BaselineFile = Path.Combine(_root, "baselines", "t11.baseline"), Placeholders = new StandInPlaceholders()
        };
        provider.SyncState.SetBaseline("report.txt", new SyncBaseline("vault-t11", shared.ObjectId ?? "", shared.Version!, null, shared.Size, "file-1"), flushNow: true);
        await check.WriteAsync("report.txt", new MemoryStream("changed on another PC"u8.ToArray()));
        Assert.False(await provider.DeleteFromVaultAsync("report.txt", isDirectory: false));
        Assert.Equal("changed on another PC", System.Text.Encoding.UTF8.GetString(await ReadAll(check, "report.txt")));
        var current = (await check.FindNowAsync("report.txt"))!;
        provider.SyncState.SetBaseline("report.txt", new SyncBaseline("vault-t11", current.ObjectId ?? "", current.Version!, null, current.Size, "file-2"), flushNow: true);
        Assert.True(await provider.DeleteFromVaultAsync("report.txt", isDirectory: false));
        Assert.Null(await check.FindNowAsync("report.txt"));
        Assert.Null(provider.SyncState.GetBaseline("report.txt"));
    }

    /// <summary>
    /// T1-1 (Neon C-01, interference 7): the object chosen was moved away (another PC renamed it) and another item took its
    /// path: deleting the path's item bound to the object chosen is a conflict, and neither of them goes to the trash.
    /// The id chosen is never followed to where it is now.
    /// </summary>
    [Fact]
    public async Task T1_1_an_object_moved_away_is_never_deleted_for_the_item_now_at_its_path()
    {
        var drive = new MemoryDrive();
        var chosen = drive.Add(MemoryDrive.RootId, "a.c9r", false, "the file chosen"u8.ToArray());
        var looked = (await DriveStorage(drive).FindAsync("a.c9r"))!;
        Assert.Equal(chosen.Id, looked.ObjectId);
        lock (drive.Items) chosen.Name = "moved.c9r";
        var taken = drive.Add(MemoryDrive.RootId, "a.c9r", false, "another item at the path"u8.ToArray());
        var result = await DriveStorage(drive).MutateAsync(new StorageTarget("a.c9r", looked.ObjectId, looked.ParentId, "a.c9r", looked.Version), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, result.Outcome);
        Assert.False(chosen.Trashed, "the object chosen was followed to where it was moved, and trashed");
        Assert.False(taken.Trashed);
        Assert.Empty(drive.Destructive);
    }

    /// <summary>T1-1 (interference 8): a file shown under a name of the storage's making (two files of one name in Drive) is deleted bound to its object and version as before (no name of the path is compared).</summary>
    [Fact]
    public async Task T1_1_a_file_shown_under_a_name_of_the_storage_s_making_is_still_deleted()
    {
        var drive = new MemoryDrive();
        var older = drive.Add(MemoryDrive.RootId, "a.c9r", false, "old"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        var newer = drive.Add(MemoryDrive.RootId, "a.c9r", false, "new"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var storage = DriveStorage(drive);
        var rival = (await storage.ListAsync("")).Single(entry => entry.ConflictOf == "a.c9r");
        Assert.NotEqual("a.c9r", rival.Name);
        var result = await storage.MutateAsync(new StorageTarget(rival.Name, rival.ObjectId, rival.ParentId, rival.Name, rival.Version), new StorageMutation.Delete(), CancellationToken.None);
        Assert.True(result.Applied);
        Assert.True(older.Trashed);
        Assert.False(newer.Trashed);
    }

    // ================================================================= T1-3: status bar notices

    /// <summary>
    /// T1-3: a notice of the status bar (a folder replaced, or a leftover .cryptdrive-replaced- file) stays when the list
    /// is drawn again, and goes once another folder is shown.
    /// </summary>
    [Fact]
    public async Task T1_3_the_status_bar_s_notices_stay_until_another_folder_is_shown()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key.ToArray())) await open.CreateDirectoryAsync("Docs");
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                var here = window.LocationForTesting;
                window.ShowAttentionForTesting(here, "a notice of the test");
                Wait(window.LoadForTesting());
                Assert.Contains("a notice of the test", window.NoticeForTesting.Status);
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                Assert.DoesNotContain("a notice of the test", window.NoticeForTesting.Status);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ================================================================= T1-4: the list's keys

    /// <summary>
    /// T1-4: Enter, Delete, F2 and Ctrl+X/C/A act on what the list has selected only while the list has the keys: with a
    /// button of the command bar focused, Enter is the button's (it never opened, decrypted, the file selected in the list),
    /// and the others do nothing to the list. The folder's own keys (Ctrl+V, Backspace, Escape) act on the folder shown
    /// wherever the keys are (post-fix R-1: a folder chosen in the folders' pane, then Ctrl+V, pastes there). With the
    /// list's keys (or none focused), they all act as before.
    /// </summary>
    [Fact]
    public async Task T1_4_the_list_s_keys_act_only_while_the_list_has_them()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key.ToArray())) await open.WriteAsync("secret.txt", new MemoryStream("a file"u8.ToArray()));
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                window.ListForTesting.SelectedItem = window.RowsForTesting.Single(row => row.Name == "secret.txt");
                var button = new System.Windows.Controls.Button();
                window.FocusedElementForTesting = () => button;
                Assert.False(Press(window, Key.Enter));
                Assert.False(Press(window, Key.Delete));
                Assert.False(Press(window, Key.F2));
                Assert.False(Press(window, Key.X, ModifierKeys.Control));
                Assert.False(Press(window, Key.C, ModifierKeys.Control));
                Assert.False(Press(window, Key.A, ModifierKeys.Control));
                Assert.Null(window.ClipboardForTesting.Cut);
                Assert.Null(window.ClipboardForTesting.Copy);
                // (the window's own keys stay wherever the focus is)
                Assert.True(Press(window, Key.F5));
                // The folder's own keys act on the folder shown wherever the keys are (R-1): Backspace goes up (at the
                // vault's root: nothing to go up to, and nothing else is done).
                Assert.True(Press(window, Key.Back));
                // The list's keys: they act (Ctrl+A selects every item).
                window.ListForTesting.SelectedItems.Clear();
                window.FocusedElementForTesting = () => window.ListForTesting;
                Assert.True(Press(window, Key.A, ModifierKeys.Control));
                Assert.Equal(window.RowsForTesting.Count, window.ListForTesting.SelectedItems.Count);
                window.FocusedElementForTesting = () => null;
                Assert.True(Press(window, Key.F2));
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ================================================================= T1-6: a lock while a transfer's vault is opened

    /// <summary>
    /// T1-6: the vault opened for a transfer (an upload, a save to this PC) takes a moment (its replacings are settled over
    /// the network first). Locked meanwhile, or locked and unlocked again, nothing is handed to a job: the transfer never
    /// starts after the lock. Not locked, it is opened as before.
    /// </summary>
    [Fact]
    public void T1_6_a_lock_while_a_transfer_s_vault_is_opened_starts_nothing()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                // (once: the window's own look at the vault opens it the same way, and must not lock it again)
                window.WhileOpeningForTesting = async () =>
                {
                    window.WhileOpeningForTesting = null;
                    NativeUnlock.Lock(vault);
                    await Task.Delay(50);
                };
                Assert.Null(Result(window.TransferFileSystemForTestingAsync(vault.Id)));
                NativeUnlock.Unlock(vault, key, remember: false);
                Wait(Task.Delay(50));
                window.WhileOpeningForTesting = async () =>
                {
                    window.WhileOpeningForTesting = null;
                    NativeUnlock.Lock(vault);
                    await Task.Delay(50);
                    NativeUnlock.Unlock(vault, key, remember: false);
                    await Task.Delay(50);
                };
                Assert.Null(Result(window.TransferFileSystemForTestingAsync(vault.Id)));
                Wait(Task.Delay(50));
                Assert.True(NativeUnlock.HasKeyInMemory(vault));
                var opened = Result(window.TransferFileSystemForTestingAsync(vault.Id));
                Assert.NotNull(opened);
                Wait(opened!.DisposeAsync().AsTask());
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    private static T Result<T>(Task<T> task)
    {
        Wait(task);
        return task.Result;
    }

    // ================================================================= T1-7: Windows' light and dark

    /// <summary>
    /// T1-7 (interference 10): Windows' light or dark changes while the explorer is open (the look following Windows): its
    /// layout is built again with the new look's brushes. Windows says "a setting changed" for many other settings too:
    /// with the same look, nothing is built again (a name being typed, what is selected, stay).
    /// </summary>
    [Fact]
    public void T1_7_the_explorer_follows_windows_light_and_dark_only_when_it_changes()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                var dark = false;
                window.IsDarkForTesting = () => dark;
                window.FollowWindowsTheme();
                var before = window.LayoutForTesting;
                Assert.False(window.FollowWindowsTheme());
                Assert.Same(before, window.LayoutForTesting);
                dark = true;
                Assert.True(window.FollowWindowsTheme());
                Assert.NotSame(before, window.LayoutForTesting);
                var after = window.LayoutForTesting;
                Assert.False(window.FollowWindowsTheme());
                Assert.Same(after, window.LayoutForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}
}

// ============================================================================
// Consolidated from: AuditFixesTests.cs (19 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The fixes of the owner's four items and of the audits: where a finished job opens Explorer, the Google account each
/// vault is in, the Store's license that no environment variable changes, the times Explorer's folder compares, the
/// sources that are kept when not all of them was sent, the temporary names of a save, the sign-in that a late answer
/// never revives, names compared as Windows does, the settings read again, and the open explorer and vault settings
/// following the settings.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class AuditFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "audit-" + Guid.NewGuid().ToString("N"));

    public AuditFixesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        MsixPackage.KindForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static TransferJob Job(TransferKind kind, string destination, string vaultId = "v1") =>
        new("job", destination, (_, _) => Task.CompletedTask, vaultId) { Kind = kind };

    // ---------------------------------------------------------------- A-1: a finished job's line opens Explorer

    [Fact]
    public void A_finished_upload_opens_the_vault_folder_under_its_sync_root_and_a_save_its_own_folder()
    {
        var sync = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "Vault")).FullName;
        Directory.CreateDirectory(Path.Combine(sync, "docs", "2026"));
        var vault = new VaultProfile { Id = "v1", Name = "Vault", EncryptedFolder = "googledrive:x", ExplorerSync = true, SyncFolder = sync };

        // The sync root and the folder inside it, apart (the shell finds the vault's "☁" entry by the root).
        Assert.Equal(new ExplorerTarget(sync, "docs\\2026", false), CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Upload, "docs/2026"), [vault]));
        Assert.Equal(new ExplorerTarget(sync, "", false), CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Upload, ""), [vault]));
        // Not on disk yet (still a cloud-only folder): the vault's root opens.
        Assert.Equal(new ExplorerTarget(sync, "", false), CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Upload, "not/yet"), [vault]));
        // Not shown in Explorer, or another vault: nothing to open.
        Assert.Null(CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Upload, "docs"), [vault with { ExplorerSync = false }]));
        Assert.Null(CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Upload, "docs", "other"), [vault]));

        // A save: the folder of this PC it saved into, whatever the vault's folder is.
        var saved = Directory.CreateDirectory(Path.Combine(_root, "Downloads")).FullName;
        Assert.Equal(new ExplorerTarget(saved, "", true), CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Download, saved), [vault]));
        Assert.Null(CryptDriveWindow.ExplorerTargetOf(Job(TransferKind.Download, Path.Combine(_root, "gone")), [vault]));
    }

    // ---------------------------------------------------------------- A-3: the Google account of each vault

    [Fact]
    public void Vaults_are_grouped_by_their_google_account_and_another_accounts_vault_is_not_usable()
    {
        var mine = new VaultProfile { Id = "a", Name = "A", EncryptedFolder = "googledrive:a", AccountEmail = "Me@Example.com" };
        var old = new VaultProfile { Id = "b", Name = "B", EncryptedFolder = "googledrive:b" };
        var theirs = new VaultProfile { Id = "c", Name = "C", EncryptedFolder = "googledrive:c", AccountEmail = "other@example.com" };

        // 案A: every Google account's group is "gdrive:" and its address (whether it is signed in or not); the vaults of
        // before (no account recorded) are the only account's of this PC.
        GoogleAccount.SignedInForTesting.Value = "me@example.com";
        Assert.Equal("gdrive:me@example.com", CryptDriveWindow.AccountKey(mine));
        Assert.Equal("gdrive:me@example.com", CryptDriveWindow.AccountKey(old));
        Assert.Equal("gdrive:other@example.com", CryptDriveWindow.AccountKey(theirs));
        Assert.Equal("gdrive:me@example.com", CryptDriveWindow.AccountKey("  ME@example.com "));

        Assert.False(CryptDriveWindow.IsOtherAccounts(mine));
        Assert.False(CryptDriveWindow.IsOtherAccounts(old));
        Assert.True(CryptDriveWindow.IsOtherAccounts(theirs));
        Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(theirs));
        Assert.False(CryptDriveWindow.IsUsable(theirs));
        Loc.SetForTesting(Loc.Source);
        Assert.True(VaultAccounts.Resolve(theirs) is VaultAccount.SignedOut { Identity.Email: "other@example.com" });
    }

    [Fact]
    public void A_vault_bound_to_another_account_restarts_its_bridge_and_an_account_filled_in_does_not()
    {
        var old = new VaultProfile { Id = "b", Name = "B", EncryptedFolder = "googledrive:b", SyncFolder = "C:\\x" };
        var filled = old with { AccountEmail = "me@example.com", AccountSub = "sub-me" };
        var other = old with { AccountEmail = "other@example.com" };
        // The account is not what makes two profiles differ (the settings saved again do not restart a bridge)...
        Assert.Equal(old, filled);
        // ...but a vault bound to another account than its bridge was started with is started again (Fable M-17); an
        // account filled in where none was recorded, the same one, leaves it running.
        Assert.False(CryptDrive.Windows.TrayApplication.AccountChanged(old, filled));
        Assert.False(CryptDrive.Windows.TrayApplication.AccountChanged(filled, filled with { AccountEmail = "ME@example.com " }));
        Assert.True(CryptDrive.Windows.TrayApplication.AccountChanged(filled, other));
        Assert.True(CryptDrive.Windows.TrayApplication.AccountChanged(filled, old));

        // Kept in the settings file.
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [filled] }.Save();
        Assert.Equal(("me@example.com", "sub-me"), (AppSettings.Load().Vaults[0].AccountEmail, AppSettings.Load().Vaults[0].AccountSub));
    }

    // ---------------------------------------------------------------- Part II-2: the recovery key

    [Fact]
    public void A_recovery_key_is_never_written_unverified()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var recovery = VaultKeys.RecoveryKey(key);
        var profile = new VaultProfile { Id = Guid.NewGuid().ToString("N")[..12], EncryptedFolder = created.Folder };
        Assert.Equal(key, NativeUnlock.KeyOfRecoveryKey(profile, recovery));

        // vault.cryptomator cannot be read: the key is not proven, and masterkey.cryptomator stays as it was.
        var copy = Directory.CreateDirectory(Path.Combine(_root, "copy")).FullName;
        foreach (var file in Directory.GetFiles(created.Folder)) File.Copy(file, Path.Combine(copy, Path.GetFileName(file)));
        File.Delete(Path.Combine(copy, "vault.cryptomator"));
        var unreadable = new VaultProfile { Id = Guid.NewGuid().ToString("N")[..12], EncryptedFolder = copy };
        var masterkey = File.ReadAllBytes(Path.Combine(copy, "masterkey.cryptomator"));
        Assert.Throws<IOException>(() => NativeUnlock.ResetPasswordWithRecoveryKey(unreadable, recovery, "new password"));
        Assert.Equal(masterkey, File.ReadAllBytes(Path.Combine(copy, "masterkey.cryptomator")));
    }

    // ---------------------------------------------------------------- Part II-3: Explorer's folder

    /// <summary>
    /// (Round 3, contract D: the same size and time no longer make a file "the vault's". What a file holds is told by
    /// the SHA-256 of its bytes against the ancestor both sides last shared; see ContractVerificationTests.)
    /// </summary>
    [Fact]
    public void A_file_is_the_vaults_only_by_its_bytes_never_by_its_size_and_time()
    {
        var file = Path.Combine(_root, "report.txt");
        File.WriteAllText(file, "12345");
        var written = new DateTime(2026, 5, 1, 10, 0, 0, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, written);
        var before = CloudFilesProvider.LocalEvidenceOf(file);
        Assert.Equal(LocalKind.Content, before.Kind);
        // Other bytes of the same length, the time put back: another content all the same.
        File.WriteAllText(file, "54321");
        File.SetLastWriteTimeUtc(file, written);
        var after = CloudFilesProvider.LocalEvidenceOf(file);
        Assert.NotEqual(before.Sha256, after.Sha256);
        var ancestor = new SyncBaseline("vault", "o1", "v1", before.Sha256, 5, before.FileId);
        Assert.Equal(SyncAction.SendLocal, SyncDecision.Decide(ancestor, after, new RemoteEvidence("v1", null, "o1")));
        Assert.Equal(SyncAction.CompareContent, SyncDecision.Decide(ancestor, after, new RemoteEvidence("v2", null, "o2")));
    }

    [Fact]
    public async Task A_file_of_this_pc_keeps_its_own_time_in_the_vault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        await using var backend = new NativeVaultBackend(new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")));
        var file = Path.Combine(_root, "old.txt");
        File.WriteAllText(file, "old copy");
        var written = new DateTime(2025, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, written);
        Assert.Equal(written, NativeVaultBackend.SourceModifiedUtc(new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)));
        Assert.Null(NativeVaultBackend.SourceModifiedUtc(new MemoryStream()));
        await using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            await backend.PutFileAsync("docs/old.txt", input);
        var stored = backend.Index.Entries["docs/old.txt"];
        Assert.True(Math.Abs((stored.ModifiedUtc.UtcDateTime - written).TotalSeconds) < 2, $"stored {stored.ModifiedUtc:o}, written {written:o}");
        // (and the vault's version of it is named, for the sync baseline: contract D)
        Assert.NotNull(stored.Revision);
    }

    [Fact]
    public void A_folder_that_holds_a_vaults_folder_is_not_sent()
    {
        var profile = Directory.CreateDirectory(Path.Combine(_root, "Users", "me")).FullName;
        var sync = Directory.CreateDirectory(Path.Combine(profile, "CryptDrive", "Vault")).FullName;
        var documents = Directory.CreateDirectory(Path.Combine(profile, "Documents")).FullName;
        var vault = new VaultProfile { Name = "Vault", EncryptedFolder = "googledrive:x", ExplorerSync = true, SyncFolder = sync };
        Loc.SetForTesting(Loc.Source);
        Assert.Equal("保管庫のフォルダーを含むフォルダーは送れません", UploadChecks.SourceProblem([profile], [vault])?.Title);
        Assert.Equal("保管庫のフォルダーを含むフォルダーは送れません", UploadChecks.SourceProblem([profile + "\\"], [vault])?.Title);
        Assert.Null(UploadChecks.SourceProblem([documents], [vault]));
        Assert.Equal("すでに保管庫の中にあります", UploadChecks.SourceProblem([sync], [vault])?.Title);
    }

    [Fact]
    public async Task Links_inside_a_folder_are_not_sent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "source")).FullName;
        File.WriteAllText(Path.Combine(folder, "a.txt"), "a");
        var link = Path.Combine(folder, "loop");
        if (!TryMakeJunction(link, folder)) return;
        var children = await new LocalTransferSource(folder).ChildrenAsync(CancellationToken.None);
        Assert.Equal(["a.txt"], children.Select(child => child.Name));
        // (a folder holding one never goes to the Recycle Bin after a cut and paste)
        Assert.True(TransferQueue.HoldsLeftOut(folder, []));
        Directory.Delete(link);
        Assert.False(TransferQueue.HoldsLeftOut(folder, []));
    }

    /// <summary>A junction (no administrator needed), made without a window; false when this PC cannot make one.</summary>
    private static bool TryMakeJunction(string link, string target)
    {
        try
        {
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target }, CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true
            })!;
            process.WaitForExit(10_000);
            return Directory.Exists(link) && new DirectoryInfo(link).LinkTarget is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    // ---------------------------------------------------------------- Part II-5: transfers

    private NativeVaultFileSystem OpenVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..6]), "password");
        return new NativeVaultFileSystem("vault-id", "Vault", new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")));
    }

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, () => dispatcher!.InvokeShutdown());
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var wait = 0; job.IsActive && wait < 600; wait++) await Task.Delay(50);
        Assert.False(job.IsActive, "the transfer did not end");
        return job;
    }

    [Fact]
    public async Task A_cut_folder_with_a_file_skipped_inside_stays_on_this_pc()
    {
        await using var fileSystem = OpenVault();
        var source = Directory.CreateDirectory(Path.Combine(_root, "cut", "src")).FullName;
        File.WriteAllText(Path.Combine(source, "a.txt"), "new a");
        File.WriteAllText(Path.Combine(source, "b.txt"), "new b");
        await fileSystem.CreateFolderAsync("src");
        await fileSystem.WriteAsync("src/b.txt", new LocalTransferSource(Path.Combine(source, "b.txt")), CancellationToken.None);
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            // (the folder itself was no conflict when asked: the file inside is found to be there as it is sent)
            var job = queue.Upload(fileSystem, [new LocalTransferSource(source)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true);
            Assert.Equal(TransferState.Completed, (await Finished(job)).State);
            Assert.True(Directory.Exists(source), "the cut folder went to the Recycle Bin though a file of it was skipped");
            Assert.True(File.Exists(Path.Combine(source, "b.txt")));
        }
        finally { stop(); }
    }

    [Fact]
    public async Task Overwriting_takes_a_name_of_another_case_as_the_same_name()
    {
        await using var fileSystem = OpenVault();
        var old = Path.Combine(_root, "report.txt");
        File.WriteAllText(old, "old");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(old)], "", ExistingFilePolicy.Skip, new HashSet<string>(), false));
            var newer = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "newer")).FullName, "Report.txt");
            File.WriteAllText(newer, "newer");
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(newer)], "", ExistingFilePolicy.Overwrite, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Report.txt" }, false));
            var item = Assert.Single(await fileSystem.ListAsync(""));
            Assert.Equal("report.txt", item.Name);
            Assert.Equal(5, item.Size);

            // Keeping both: a number, never a second name that differs only in case.
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(newer)], "", ExistingFilePolicy.KeepBoth, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Report.txt" }, false));
            Assert.Equal(["Report (2).txt", "report.txt"], (await fileSystem.ListAsync("")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
        }
        finally { stop(); }
    }

    [Fact]
    public void Names_in_a_vault_folder_are_compared_as_windows_does()
    {
        var items = new[] { new VaultFsItem("Report.pdf", "Report.pdf", false, 1, DateTime.UtcNow), new VaultFsItem("report.PDF", "report.PDF", false, 2, DateTime.UtcNow) };
        var byName = VaultExplorerWindow.ByName(items);
        Assert.Single(byName);
        Assert.Equal("Report.pdf", byName["REPORT.pdf"].Path);
    }

    [Fact]
    public async Task Saving_to_this_pc_never_replaces_a_file_that_was_there()
    {
        await using var fileSystem = OpenVault();
        var file = Path.Combine(_root, "a.txt");
        File.WriteAllText(file, "from the vault");
        var target = Directory.CreateDirectory(Path.Combine(_root, "saved")).FullName;
        var unrelated = Path.Combine(target, "a.txt.cryptdrive-partial");
        File.WriteAllText(unrelated, "someone else's");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(file)], "", ExistingFilePolicy.Skip, new HashSet<string>(), false));
            var save = queue.SaveToPc(fileSystem, [(await fileSystem.FindAsync("a.txt"))!], target);
            Assert.Equal(TransferState.Completed, (await Finished(save)).State);
            Assert.Equal("from the vault", File.ReadAllText(Path.Combine(target, "a.txt")));
            Assert.Equal("someone else's", File.ReadAllText(unrelated));
            Assert.Equal([unrelated], Directory.GetFiles(target, "*.cryptdrive-partial"));
        }
        finally { stop(); }

        // The temporary name is beside the file, unique, and holds nothing of the file's own name (so a name near
        // Windows' limit of 255 characters is saved like any other: bug-audit-astra.md 16).
        var one = TransferQueue.PartialPath(Path.Combine(target, "b.txt"));
        Assert.StartsWith(Path.Combine(target, ".cryptdrive-part-"), one);
        Assert.DoesNotContain("b.txt", one);
        Assert.NotEqual(one, TransferQueue.PartialPath(Path.Combine(target, "b.txt")));
        var longName = new string('n', 251) + ".bin";
        Assert.Equal(Path.GetFileName(one).Length, Path.GetFileName(TransferQueue.PartialPath(Path.Combine(target, longName))).Length);
    }

    // ---------------------------------------------------------------- Part II-6: the sign-in

    /// <summary>An account signed in (案A: a session of its own), with the test's client and token endpoint.</summary>
    private GoogleAccountSession SignedIn(GoogleAccountRegistry registry, string email, string refresh, string? sub = null)
    {
        registry.ClientForTesting = () => ("client-id", "client-secret");
        registry.DriveCheckForTesting = (_, _) => Task.CompletedTask;
        return registry.AddForTesting(email, sub: sub, clientId: "client-id", refreshToken: refresh, accessToken: null);
    }

    private static Task<(TokenReply, JsonNode?)> Token(string access) =>
        Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.Granted, JsonNode.Parse($$"""{"access_token":"{{access}}","expires_in":3600}""")!));

    [Fact]
    public async Task A_refresh_answered_after_signing_out_does_not_sign_in_again()
    {
        var registry = new GoogleAccountRegistry(null, null);
        var session = SignedIn(registry, "a@example.com", "refresh-a");
        var answer = new TaskCompletionSource<(TokenReply, JsonNode?)>();
        registry.PostTokenForTesting = (_, _) => answer.Task;
        var pending = session.AccessTokenAsync(CancellationToken.None);
        Assert.True(registry.BeginSignOut(session));
        registry.CompleteSignOut(session);
        answer.SetResult((TokenReply.Granted, JsonNode.Parse("""{"access_token":"token-a","expires_in":3600}""")!));
        await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => pending);
        Assert.Equal(GoogleAccountState.Removed, session.State);
        Assert.Null(session.AccessTokenForTesting);
    }

    [Fact]
    public async Task A_refusal_of_the_old_sign_in_does_not_sign_out_the_new_one()
    {
        var registry = new GoogleAccountRegistry(null, null);
        // (the same principal on both sides: a sign-in is kept only under a subject Google proved, post-audit P0-1a)
        var session = SignedIn(registry, "a@example.com", "refresh-a", sub: "sub-a");
        var refusal = new TaskCompletionSource<(TokenReply, JsonNode?)>();
        registry.PostTokenForTesting = (form, _) => form["refresh_token"] == "refresh-a" ? refusal.Task : Token("token-b");
        var pending = session.AccessTokenAsync(CancellationToken.None);
        // Signed in again meanwhile (a new grant of the same account), then Google refuses the old grant.
        await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("a@example.com", "sub-a", "client-id", "token-new", "refresh-b", 3600), CancellationToken.None);
        session.InvalidateAccessToken("token-new");
        refusal.SetResult((TokenReply.GrantRevoked, null));
        Assert.Equal("token-b", await pending);
        Assert.True(session.IsActive);

        // A token Google refuses (401) is dropped; the next one is fresh.
        session.InvalidateAccessToken("token-b");
        registry.PostTokenForTesting = (_, _) => Token("token-c");
        Assert.Equal("token-c", await session.AccessTokenAsync(CancellationToken.None));
    }

    /// <summary>401 to the first token, a list to the next.</summary>
    private sealed class RefusesFirstToken : HttpMessageHandler
    {
        public readonly List<string> Tokens = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var token = request.Headers.Authorization?.Parameter ?? "";
            Tokens.Add(token);
            if (token == "stale") return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("""{"error":{"code":401,"message":"Invalid Credentials"}}""") });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"files":[{"id":"1","name":"one","mimeType":"text/plain","size":"3","modifiedTime":"2026-03-04T05:06:07.000Z","parents":["p"]}]}""", Encoding.UTF8, "application/json")
            });
        }
    }

    [Fact]
    public async Task Drive_sends_a_request_refused_with_401_once_more_with_a_fresh_token_and_reads_times_in_any_region()
    {
        var handler = new RefusesFirstToken();
        var current = "stale";
        var rejected = new List<string>();
        var api = new DriveApi(_ => Task.FromResult(current), handler, token => { rejected.Add(token); current = "fresh"; }) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var culture = CultureInfo.CurrentCulture;
        try
        {
            // (a region whose calendar is not the Gregorian one)
            CultureInfo.CurrentCulture = new CultureInfo("th-TH");
            var item = Assert.Single(await api.ListAsync("p", CancellationToken.None));
            Assert.Equal(new DateTime(2026, 3, 4, 5, 6, 7, DateTimeKind.Utc), item.ModifiedUtc);
            Assert.Equal(DateTimeKind.Utc, item.ModifiedUtc.Kind);
        }
        finally { CultureInfo.CurrentCulture = culture; }
        Assert.Equal(["stale", "fresh"], handler.Tokens);
        Assert.Equal(["stale"], rejected);
    }

    // ---------------------------------------------------------------- Part II-4: the settings file

    [Fact]
    public void A_damaged_settings_file_is_kept_aside_before_starting_empty()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        File.WriteAllText(AppSettings.SettingsPath, """{ "Vaults": [ { "Name": "大事な保管庫", """);
        Assert.Empty(AppSettings.Load().Vaults);
        var kept = Assert.Single(Directory.GetFiles(_root, "settings.broken-*.json"));
        Assert.Contains("大事な保管庫", File.ReadAllText(kept));
    }

    // ---------------------------------------------------------------- the open windows follow the settings

    [Fact]
    public void An_open_explorer_follows_the_vaults_changed_in_the_window_and_the_gear_opens_the_list_of_vaults()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        var a = new VaultProfile { Id = "va", Name = "A", EncryptedFolder = "googledrive:a" };
        var b = new VaultProfile { Id = "vb", Name = "B", EncryptedFolder = "googledrive:b" };
        new AppSettings { Vaults = [a, b] }.Save();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            GoogleAccount.SignedInForTesting.Value = "me@example.com";
            var opened = new List<string?>();
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = opened.Add
            };
            var window = new VaultExplorerWindow(host, "vb") { ThemeMode = ThemeMode.Light, ShowActivated = false };
            try
            {
                // ⚙ shows CryptDrive's window on "保管庫" (the list of the vaults), whichever vault is shown: no vault's own
                // settings (owner, 2026-12-05). Signed out, the same (the host opens "アカウント" then).
                window.ClickSettingsForTesting();
                Assert.Equal([null], opened);
                GoogleAccount.SignedInForTesting.Value = null;
                // (no Google API client either: this PC's own sign-in is never looked at)
                GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
                window.ClickSettingsForTesting();
                Assert.Equal([null, null], opened);
                Assert.Equal("保管庫の一覧を開く", window.SearchBoxForTesting.Settings!.ToolTip);
                GoogleAuth.ClientFileForTesting.Value = null;
                GoogleAccount.SignedInForTesting.Value = "me@example.com";

                window.ClipboardForTesting = (new VaultCut("vb", ["x.txt"], uint.MaxValue), null);
                new AppSettings { Vaults = [a with { Name = "A renamed" }] }.Save();
                host.RaiseSettingsChanged();
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                Dispatcher.PushFrame(frame);

                Assert.Equal(["A renamed"], window.VaultsForTesting.Select(vault => vault.Name));
                Assert.Equal(["va"], window.PanesForTesting.Select(tab => tab.FsId).ToList());
                Assert.Null(window.ClipboardForTesting.Cut);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void The_open_vault_settings_turn_to_the_vault_asked_for()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        var a = new VaultProfile { Id = "va", Name = "A", EncryptedFolder = "googledrive:a", DrivePath = "/My Drive/A" };
        var b = new VaultProfile { Id = "vb", Name = "B", EncryptedFolder = "googledrive:b", DrivePath = "/My Drive/B" };
        new AppSettings { Vaults = [a, b] }.Save();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            GoogleAccount.SignedInForTesting.Value = "me@example.com";
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            try
            {
                var settings = window.BuildVaultSettingsWindow("va")!;
                Assert.Equal("保管庫の設定 - A", settings.Title);
                window.OpenVaultSettingsForTesting("vb");
                Assert.Equal("vb", window.OpenVaultSettingsIdForTesting);
                Assert.Equal("保管庫の設定 - B", settings.Title);
                window.CloseVaultSettingsForTesting();
            }
            finally
            {
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    [Fact]
    public void The_account_page_shows_each_account_on_its_own_with_the_guide_and_a_signed_out_accounts_vaults()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        var mine = new VaultProfile { Id = "va", Name = "A", EncryptedFolder = "googledrive:a", AccountEmail = "me@example.com" };
        var theirs = new VaultProfile { Id = "vb", Name = "B", EncryptedFolder = "googledrive:b", AccountEmail = "other@example.com" };
        new AppSettings { Vaults = [mine, theirs] }.Save();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            GoogleAccount.SignedInForTesting.Value = "me@example.com";
            DriveSpace.SetForTesting((2L << 40, 200L << 30));
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            try
            {
                var page = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                var buttons = Descendants<Button>(page).Select(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button)).ToList();
                // (案A: no "switching": adding an account, signing in or out of one account, and the common JSON key)
                Assert.DoesNotContain("SwitchGoogleAccount", buttons);
                Assert.Contains("AddGoogleAccount", buttons);
                Assert.Contains("ReplaceGoogleClient", buttons);
                Assert.DoesNotContain("SignOutGoogle", buttons);
                var moreButtons = Descendants<Button>(page)
                    .Where(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "AccountMoreButton")
                    .ToList();
                Assert.Equal(2, moreButtons.Count);
                var activeMenuItems = moreButtons[0].ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.Contains(activeMenuItems, item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "SignOutGoogle" && item.IsEnabled);
                Assert.Contains(activeMenuItems, item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "RemoveGoogleAccount" && item.IsEnabled);
                var signedOutMenuItems = moreButtons[1].ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.DoesNotContain(signedOutMenuItems, item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "SignOutGoogle");
                Assert.Contains(signedOutMenuItems, item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "RemoveGoogleAccount" && item.IsEnabled);
                // the signed-out account with a vault on the list: "未ログイン" and "ログインする…"
                Assert.Contains("SignInGoogleAccount", buttons);
                var texts = Descendants<TextBlock>(page).Select(block => block.Inlines.Count > 0 ? string.Concat(block.Inlines.Select(InlineText)) : block.Text).ToList();
                Assert.True(texts.Any(text => text.StartsWith("1 個", StringComparison.Ordinal)), string.Join(" | ", texts));
                Assert.Contains("1 個（ログインすると利用できます）", texts);
                Assert.Contains("未ログインのアカウント", texts);
                Assert.Contains("未ログイン", texts);
                var apiCard = Descendants<StackPanel>(page)
                    .Single(panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "GoogleApiCard");
                Assert.DoesNotContain(Descendants<System.Windows.Documents.Hyperlink>(apiCard),
                    link => System.Windows.Automation.AutomationProperties.GetAutomationId(link) == "OpenGoogleApiGuide");
                Assert.DoesNotContain(texts, text => text.Contains("接続キー（JSON）の設定ガイドを開く", StringComparison.Ordinal));
                Assert.Contains(Descendants<Button>(apiCard),
                    button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "ReplaceGoogleClient");
                Assert.DoesNotContain(texts, text => text.Contains("他のアカウント", StringComparison.Ordinal));

                // "保管庫": the other account's vault in a group of its own ("（未ログイン）"), saying whom to sign in to.
                var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var words = Descendants<TextBlock>(vaults).Select(block => block.Text).ToList();
                Assert.Contains("Google ドライブ · other@example.com（未ログイン）", words);
                Assert.Contains("other@example.com にログインしていません（ログインすると利用できます）", words);
                Assert.DoesNotContain(words, text => text.Contains("ログインしていないアカウント", StringComparison.Ordinal));
            }
            finally
            {
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    /// <summary>The words of a run of text, of a link and of a span, as read.</summary>
    private static string InlineText(System.Windows.Documents.Inline inline) => inline switch
    {
        System.Windows.Documents.Run run => run.Text,
        System.Windows.Documents.Span span => string.Concat(span.Inlines.Select(InlineText)),
        _ => ""
    };

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in Descendants<T>(child)) yield return inner;
        }
    }
}
}

// ============================================================================
// Consolidated from: AuditRound2Tests.cs (12 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Diagnostics;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The fixes of the release audit's second round that a test of its own can hold (specs/CRYPTDRIVE-BACKEND-SPEC.md
/// chapter 15, UI spec chapter 19): settings never written over from a stand-in, the drive's root never sent, names
/// Explorer would load as resources refused, the note of the files kept in sync never in plain text, a vault moved to
/// Google Drive without what its links lead to, notifications that name no file, Windows' programs by their full path.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class AuditRound2Tests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "audit-round2", Guid.NewGuid().ToString("N"));

    public AuditRound2Tests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        LockedExplorerFolder.MarkFolderForTesting = null;
        MsixPackage.KindForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A junction (no privilege needed), made without a window; false when it could not be made.</summary>
    private static bool Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        mklink.WaitForExit(10_000);
        return Directory.Exists(link);
    }

    // ---------------------------------------------------------------- settings.json (neon C-06, astra 19, opus L-12)

    [Fact]
    public void A_settings_file_held_by_another_process_is_never_written_over()
    {
        var path = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = path;
        var vault = new VaultProfile { Name = "仕事", EncryptedFolder = "local:x" };
        new AppSettings { Vaults = [vault] }.Save();
        Assert.Single(AppSettings.Load().Vaults);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Shown: the last settings read, marked as not the file's.
            var shown = AppSettings.Load();
            Assert.True(shown.Unread);
            Assert.Single(shown.Vaults);
            // Never written: neither the stand-in changed nor a change made from it.
            Assert.Throws<IOException>(() => (shown with { Theme = "Dark" }).Save());
            Assert.ThrowsAny<IOException>(() => AppSettings.Update(settings => settings with { Theme = "Dark" }));
        }
        var after = AppSettings.Load();
        Assert.False(after.Unread);
        Assert.Equal("仕事", Assert.Single(after.Vaults).Name);
        Assert.Equal("", after.Theme);
    }

    [Fact]
    public void A_settings_file_with_a_list_that_is_null_is_read_and_kept_aside()
    {
        var path = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = path;
        File.WriteAllText(path, """{"Vaults":null,"CollapsedAccounts":[null,"gdrive"],"Language":null}""");

        var read = AppSettings.Load();

        Assert.Empty(read.Vaults);
        Assert.Equal(["gdrive"], read.CollapsedAccounts);
        Assert.Equal("", read.Language);
        Assert.NotEmpty(Directory.GetFiles(_root, "settings.broken-*.json"));
    }

    [Fact]
    public void Changes_made_at_the_same_moment_are_all_kept_and_no_temporary_file_stays()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings().Save();
        var path = AppSettings.PathForTesting.Value;
        Parallel.For(0, 12, index =>
        {
            AppSettings.PathForTesting.Value = path;
            AppSettings.Update(settings => settings with { Vaults = [.. settings.Vaults, new VaultProfile { Name = $"v{index}", EncryptedFolder = $"local:{index}" }] });
        });
        Assert.Equal(12, AppSettings.Load().Vaults.Count);
        Assert.Empty(Directory.GetFiles(_root, "settings.*.tmp"));
    }

    // ---------------------------------------------------------------- what is sent, and what a vault may be called

    [Theory]
    [InlineData("C:\\")]
    [InlineData("C:")]
    [InlineData("c:/")]
    public void A_whole_drive_is_never_sent(string drive)
    {
        Assert.True(UploadChecks.IsDriveRoot(drive));
        Assert.Equal(Loc.T("ドライブ全体は送れません"), UploadChecks.SourceProblem([drive], [])?.Title);
    }

    [Fact]
    public void A_folder_is_not_a_drive() => Assert.False(UploadChecks.IsDriveRoot(_root));

    [Theory]
    [InlineData("@shell32.dll,-8964")]
    [InlineData(" @resource")]
    [InlineData("ms-resource:AppName")]
    [InlineData("MS-RESOURCE:x")]
    public void A_name_explorer_would_load_as_a_resource_is_refused(string name) => Assert.NotNull(VaultCatalog.NameProblem(name));

    [Theory]
    [InlineData("仕事 @ home")]
    [InlineData("resource")]
    public void A_name_with_those_words_inside_is_taken(string name) => Assert.Null(VaultCatalog.NameProblem(name));

    // ---------------------------------------------------------------- the note of the files kept in sync (run-5-neon §7.1)

    [Fact]
    public void The_note_of_the_files_kept_in_sync_is_never_on_disk_in_plain_text()
    {
        var marks = Path.Combine(_root, "marks");
        LockedExplorerFolder.MarkFolderForTesting = marks;
        var vault = Path.Combine(_root, "vault");
        Directory.CreateDirectory(Path.Combine(vault, "機密"));
        File.WriteAllText(Path.Combine(vault, "機密", "給与明細-2026.pdf"), "kept on this PC");
        LockedExplorerFolder.RecordKeptInSync(vault, "test", isInSync: _ => true,
            attributesOf: info => info is DirectoryInfo ? info.Attributes : info.Attributes | FileAttributes.ReparsePoint, vaultId: "vault-a");

        var note = Assert.Single(Directory.GetFiles(marks, "*.in-sync.txt"));
        var bytes = File.ReadAllBytes(note);
        Assert.DoesNotContain("給与明細", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.Contains("機密/給与明細-2026.pdf", LockedExplorerFolder.KeptInSync(vault, "vault-a").Keys);
        // Read for another vault (or none), it says nothing: more files count as not sent, none as sent.
        Assert.Empty(LockedExplorerFolder.KeptInSync(vault, "vault-b"));
        Assert.Empty(LockedExplorerFolder.KeptInSync(vault));
    }

    [Fact]
    public void An_unprotected_plain_text_note_is_refused_and_never_trusted()
    {
        var marks = Path.Combine(_root, "marks");
        LockedExplorerFolder.MarkFolderForTesting = marks;
        var vault = Path.Combine(_root, "vault");
        Directory.CreateDirectory(vault);
        var file = new FileInfo(Path.Combine(vault, "video.mkv"));
        File.WriteAllText(file.FullName, "video");
        file.Refresh();
        LockedExplorerFolder.RecordKeptInSync(vault, "test", isInSync: _ => true,
            attributesOf: info => info is DirectoryInfo ? info.Attributes : info.Attributes | FileAttributes.ReparsePoint, vaultId: "vault-a");
        var note = Assert.Single(Directory.GetFiles(marks, "*.in-sync.txt"));
        // Overwriting the DPAPI note with plain text is rejected fail-closed (no legacy plaintext downgrade).
        File.WriteAllText(note, $"{file.Length}\t{file.LastWriteTimeUtc.Ticks}\tvideo.mkv\n");

        Assert.False(LockedExplorerFolder.TryReadKept(vault, "vault-a", out var kept));
        Assert.Empty(kept);
        Assert.False(LockedExplorerFolder.WasKeptInSync(LockedExplorerFolder.KeptInSync(vault, "vault-a"), vault, file));
    }

    // ---------------------------------------------------------------- a vault moved to Google Drive (run-5-opus 4.2, neon M-11)

    [Fact]
    public void A_vault_moved_to_google_drive_is_its_format_8_files_and_folders_only_never_what_a_link_leads_to()
    {
        var vault = Path.Combine(_root, "LocalVault");
        Directory.CreateDirectory(Path.Combine(vault, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567", "name.c9r"));
        Directory.CreateDirectory(Path.Combine(vault, "d", "EF", "EMPTYEMPTYEMPTYEMPTYEMPTYEMPTY"));
        foreach (var name in new[] { "vault.cryptomator", "masterkey.cryptomator", "masterkey.cryptomator.ABCDEF01.bkup", "notes.txt" })
            File.WriteAllText(Path.Combine(vault, name), name);
        File.WriteAllText(Path.Combine(vault, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567", "name.c9r", "dir.c9r"), "id");
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "家計簿.xlsx"), "not encrypted, not the vault's");
        var linked = Junction(Path.Combine(vault, "d", "ZZ"), outside);

        var (files, empty) = TransferQueue.VaultFilesOf(vault);

        var relative = files.Select(file => Path.GetRelativePath(vault, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["d/AB/CDEFGHIJKLMNOPQRSTUVWXYZ234567/name.c9r/dir.c9r", "masterkey.cryptomator", "masterkey.cryptomator.ABCDEF01.bkup", "vault.cryptomator"], relative);
        Assert.Contains(empty, folder => Path.GetRelativePath(vault, folder).Replace('\\', '/') == "d/EF/EMPTYEMPTYEMPTYEMPTYEMPTYEMPTY");
        Assert.DoesNotContain(files.Concat(empty), path => path.Contains("Outside") || path.Contains("家計簿") || Path.GetFileName(path) == "ZZ");
        Assert.True(linked, "the junction of the test could not be made");
    }

    // ---------------------------------------------------------------- notifications and Windows' programs

    [Fact]
    public async Task A_notification_names_no_file()
    {
        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.VaultItems(TransferKind.Move, "vault", "to", [new VaultItemStep("退職届_下書き.docx", _ => Task.CompletedTask)], _ => { }));
            // (the job's own title names it, in the transfer window; what a notification says does not: sec-opus N4)
            Assert.Contains("退職届", job.Title);
            Assert.DoesNotContain("退職届", job.NotifiedTitle);
            Assert.Equal(Loc.F("{0} を移動", Loc.T("1 個の項目")), job.NotifiedTitle);
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public void Windows_programs_are_started_by_their_full_path_with_each_argument_apart()
    {
        var explorer = SystemPrograms.Explorer("/select,", @"C:\Users\me\a b, c.txt");
        Assert.True(Path.IsPathFullyQualified(explorer.FileName));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), explorer.FileName, ignoreCase: true);
        Assert.False(explorer.UseShellExecute);
        Assert.Equal(["/select,", @"C:\Users\me\a b, c.txt"], explorer.ArgumentList);
        Assert.Equal("", explorer.Arguments);
        var control = SystemPrograms.ControlPanel(WindowsCredentials.WindowsCredentialsPage.Split(' '));
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "control.exe"), control.FileName, ignoreCase: true);
        Assert.Equal(["/name", "Microsoft.CredentialManager", "/page", "?SelectedVault=CredmanVault"], control.ArgumentList);
    }
}
}

// ============================================================================
// Consolidated from: FinalAuditTests.cs (21 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The fixes of the final release audit before v1.0 (the private audit report final-master-audit-fable52.md,
/// Tier 0, Tier 1 and appendix B), each tried where it is made: the public sync and the release workflow, the license
/// and the prices shown, drives without file ids, a rename's in-sync mark, the Store's license at start, EFS left alone,
/// "両方残す" looked at again, the copies of a locked vault, the account of an earlier version's vault, a shared vault's
/// revisions, the user's special folders, a listing's reads at once, a migration whose vault is gone, settings of a later
/// version, a sign-in made by a command, and the key file's damaged forms. (The Explorer window's and the provider's
/// round trips are in <see cref="ContractVerificationTests"/>.) In the language collection: these tests release held keys
/// and build windows, never beside another test that does.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class FinalAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "final-audit", Guid.NewGuid().ToString("N"));

    public FinalAuditTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static DirectoryInfo Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return folder!;
    }

    private static string RepositoryText(params string[] parts) => File.ReadAllText(Path.Combine([Repository().FullName, .. parts]));

    /// <summary>
    /// A file of the development repository only (the public sync leaves specs/, .github/ and the agent guide's source
    /// out, or puts the guide elsewhere): null when it is not there, so the public repository's own tests pass without it.
    /// </summary>
    private static string? PrivateRepositoryText(params string[] parts) =>
        File.Exists(Path.Combine([Repository().FullName, .. parts])) ? RepositoryText(parts) : null;

    private (string Folder, byte[] Key) LocalVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password");
        return (created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password"));
    }

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, () => dispatcher!.InvokeShutdown());
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var wait = 0; job.IsActive && wait < 600; wait++) await Task.Delay(50);
        Assert.False(job.IsActive, "the transfer did not end");
        return job;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    /// <summary>A vault behind a provider: what it is asked, answered from what the test says, and the files sent to it.</summary>
    private sealed class RecordingVault : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public readonly List<string> Sent = [];
        public VaultEntry? Current;
        public byte[] CurrentContent = [];
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>(Current is { } entry ? [entry] : []);
        public async Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => await destination.WriteAsync(CurrentContent, cancellationToken);
        // (Wave 3: the vault's version is compared by range reads of the one version opened, GPT W-05)
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Max(0, Math.Min(destination.Length, CurrentContent.Length - offset));
            CurrentContent.AsMemory((int)Math.Min(offset, CurrentContent.Length), count).CopyTo(destination);
            return Task.FromResult(count);
        }
        public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default)
        {
            await plaintext.CopyToAsync(Stream.Null, cancellationToken);
            lock (Sent) Sent.Add(vaultPath);
        }
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current is { } entry && entry.Path == vaultPath ? entry : null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ================================================================= T0-1: the public repository and the license

    /// <summary>
    /// T0-1: the public sync only publishes the read-only verification workflow (<c>.github/workflows/verify.yml</c>)
    /// and never publishes release/packaging workflows (which could release the non-Store build for free): its copy filter
    /// excludes every <c>.github/*</c> file except <c>verify.yml</c>, a second check stops before pushing if any workflow
    /// other than <c>verify.yml</c> or any release/artifact upload step is in the tree, and the development repository must
    /// be clean. The release workflow runs only by hand, only in the development repository.
    /// </summary>
    [Fact]
    public void T0_1_the_public_sync_never_publishes_a_workflow_and_the_release_runs_only_by_hand()
    {
        // (the public repository has neither the sync script nor the workflow: nothing to check there)
        if (PrivateRepositoryText("specs", "tools", "Sync-PublicRepository.ps1") is not { } script) return;
        var excluded = Regex.Match(script, @"\$excludedDirs\s*=\s*'(?<pattern>[^']+)'").Groups["pattern"].Value;
        Assert.NotEmpty(excluded);
        // (PowerShell's -match: .NET's regular expressions, case aside)
        var folders = new Regex(excluded, RegexOptions.IgnoreCase);
        Assert.Matches(folders, ".git/config");
        Assert.Matches(folders, "specs/internal.md");
        Assert.Matches(folders, "tools/Build-DemoVault.ps1");
        Assert.DoesNotMatch(folders, "src/CryptDrive/Program.cs");
        Assert.DoesNotMatch(folders, "docs/privacy.html");
        Assert.DoesNotMatch(folders, ".gitattributes");
        // Only .github/workflows/verify.yml may pass the copy filter; release.yml and dependabot.yml stay excluded.
        Assert.Contains("if ($file -match '^\\.github/' -and $file -ne '.github/workflows/verify.yml') { continue }", script);
        // The second guard, after the tree is written: no workflow other than verify.yml, and no release/artifact steps inside verify.yml.
        Assert.Contains(@"Join-Path $work '.github\workflows'", script);
        Assert.Contains("throw '公開するツリーに verify.yml 以外の .github/workflows ファイルがあります。何も push していません。'", script);
        Assert.Contains(@"if ($wfContent -match '(?i)(gh\s+release|action-gh-release|upload-artifact|msixbundle|StorePackage)')", script);
        Assert.Contains("リリース／成果物配布ステップが含まれています。何も push していません。", script);
        // Nothing uncommitted or untracked is published.
        Assert.Contains("git -C $SourceRepo -c core.longpaths=true status --porcelain", script);
        Assert.DoesNotContain("release.yml) が動き", script);
        // The exported tree itself builds and passes every test before anything is committed or pushed (Tier 0-1).
        var gate = script.IndexOf("dotnet test (Join-Path $testTree 'CryptDrive.slnx') -c Release --nologo", StringComparison.Ordinal);
        Assert.True(gate > 0);
        Assert.Contains("throw \"公開するツリーで dotnet test が失敗しました", script);
        Assert.True(gate < script.IndexOf("git -C $work -c core.longpaths=true add -A", StringComparison.Ordinal));
        Assert.True(gate < script.IndexOf("git -C $work push origin main", StringComparison.Ordinal));

        // The repository's .github/workflows must contain ONLY verify.yml (zero release workflows).
        string? repoRoot = null;
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx"))) { repoRoot = dir.FullName; break; }
        Assert.NotNull(repoRoot);
        var workflowsDir = Path.Combine(repoRoot!, ".github", "workflows");
        Assert.True(Directory.Exists(workflowsDir), $".github/workflows missing at '{workflowsDir}'.");
        var workflowNames = Directory.GetFiles(workflowsDir, "*", SearchOption.AllDirectories)
            .Select(p => Path.GetFileName(p)!)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.Equal(["verify.yml"], workflowNames);
    }

    /// <summary>
    /// T0-1 (B-1, B-6) with the owner's self-build rule: the license covers the upfront paid official distribution (no
    /// trial or free edition); anyone may read and audit the public source and build it to use it themselves (personal or
    /// business use alike), while the executables, installers, packages and modified versions built are never handed to a
    /// third party; it keeps what the Consumer Contract Act does not let go (intent or gross negligence) and names Japanese
    /// law; the app's terms page still reads it clause by clause. The guard of T0-1 stays as it is: no built package is
    /// published (the public sync leaves `.github` out and the release workflow runs only by hand). The public setup guide
    /// keeps the Microsoft Store as the way in, names no fixed price and no installer of its own.
    /// </summary>
    [Fact]
    public void T0_1_the_license_grants_official_distribution_and_a_build_for_one_s_own_use_only()
    {
        var raw = RepositoryText("LICENSE.txt");
        var flat = Regex.Replace(raw.Replace("\r\n", "\n"), @"\s*\n\s*", "");
        var english = Regex.Replace(raw.Replace("\r\n", "\n"), @"\s*\n\s*", " ");
        // Official upfront paid purchase (no trial or free edition).
        Assert.DoesNotContain("体験版", flat);
        Assert.DoesNotContain("trial and free versions", english);
        Assert.Contains("著作権者が公式の販売窓口（Microsoft Store 等）で提供する製品版を購入した利用者", flat);
        // A build for one's own use: free, personal or business use alike.
        Assert.Contains("公開リポジトリのソースコードは、誰でも閲覧・監査できます。", flat);
        Assert.Contains("利用者自身が使用する PC の上で、ソースコードから自らビルドして使用することを許諾します（個人用途・業務用途を問いません）。", flat);
        Assert.Contains("build the Software from the source code yourself and use it on the PCs you use, for personal or business purposes alike", english);
        // What is built is never handed on.
        Assert.Contains("ビルドした実行ファイル・インストーラー・パッケージまたは改変版を、第三者へ配布・公開・共有・販売することは禁止します（第2条）。", flat);
        Assert.Contains("you may not distribute, publish, share, or sell the executables, installers, packages, or modified versions you build to any third party", english);
        // (the earlier rule, review and verification only, is gone)
        Assert.DoesNotContain("日常の利用", flat);
        Assert.DoesNotContain("セキュリティの確認・監査と動作の検証の目的に限り", flat);
        Assert.DoesNotContain("everyday use", english);
        Assert.Contains("著作権者の故意または重大な過失による損害", flat);
        Assert.Contains("本ライセンスは日本法に準拠し", flat);
        Assert.Contains("the laws of Japan", raw);

        var (_, languages) = CryptDriveWindow.ParseLicense(raw);
        var japanese = languages["日本語"];
        Assert.Equal(7, japanese.Clauses.Count);
        Assert.Equal(["公式配布版の利用（個人・法人・業務利用可）", "ソースコードの閲覧・監査と自分用のビルド"],
            japanese.Clauses[0].Items.Select(item => item.Title));
        Assert.Equal("7. 準拠法", japanese.Clauses[6].Title);
        Assert.Equal(7, languages["English"].Clauses.Count);
        Assert.Equal("Source Code Review and Building It for Your Own Use", languages["English"].Clauses[0].Items[1].Title);

        // T0-1's guard is not loosened by the self-build rule: no built package is published by the official repositories.
        // (files of the development repository only: checked where they are, never failing the public repository's tests)
        if (PrivateRepositoryText("specs", "tools", "Sync-PublicRepository.ps1") is { } script)
        {
            Assert.Contains("if ($file -match '^\\.github/' -and $file -ne '.github/workflows/verify.yml') { continue }", script);
            Assert.Contains("throw '公開するツリーに verify.yml 以外の .github/workflows ファイルがあります。何も push していません。'", script);
            Assert.Contains(@"if ($wfContent -match '(?i)(gh\s+release|action-gh-release|upload-artifact|msixbundle|StorePackage)')", script);
        }
        if (PrivateRepositoryText(".github", "workflows", "release.yml") is { } workflow)
        {
            Assert.Contains("workflow_dispatch:", workflow);
            Assert.Contains("if: github.repository == 'hinatamaxxx/CryptDrive-dev'", workflow);
        }

        // The public setup guide: the Microsoft Store is the way in; a build is the user's own, never handed on; no fixed
        // price, no installer or build command of its own. (In the public repository it is AGENTS.md at the top.)
        if (PrivateRepositoryText("docs", "agent-setup-guide.md") is { } guide)
        {
            Assert.Contains("公式配布は **Microsoft Store** です。", guide);
            Assert.Contains("自分で使うためのビルドは、個人・業務を問わず自由です。", guide);
            Assert.Contains("ほかの人へ配る・共有する・販売することはできません", guide);
            Assert.DoesNotContain("手順は案内しません", guide);
            Assert.DoesNotContain("Pack-CryptDrive.ps1", guide);
            Assert.DoesNotContain("CryptDriveApp-win-Setup.exe", guide);
            Assert.DoesNotContain("dotnet build", guide);
            Assert.DoesNotMatch(new Regex(@"[¥$＄]\s?\d|\d[\d,]*\s?円"), guide);
        }
        // README and llms.txt say the same rule.
        var readme = RepositoryText("README.md");
        Assert.Contains("自分で使うためにソースコードからビルドすることは、個人・業務を問わず自由です", readme);
        Assert.DoesNotContain("日常の利用に使うこと", readme);
        Assert.Contains("build it themselves for their own use (personal or business)", RepositoryText("docs", "llms.txt"));
    }

    // ================================================================= T0-7: no fixed price

    /// <summary>
    /// T0-7 (B-5): no fixed price anywhere the app or its public pages show one (the Store shows the buyer's own, sales and
    /// other markets included). The landing page (docs/index.html) is the one exception: it may name the Japanese Store's
    /// standard reference price ("3,980"), but only together with the note that the Microsoft Store's purchase screen shows
    /// the current price (including any active limited-time launch sale).
    /// </summary>
    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "DocsCodeTruthInvariantTests", reason: "Scans src/*.cs as raw text outside Z5 static suite")]
    public void T0_7_no_fixed_price_is_left_in_the_app_its_translations_or_its_public_pages()
    {
        var repository = Repository().FullName;
        var source = Path.Combine(repository, "src", "CryptDrive");
        var guidesDir = Path.Combine(repository, "docs", "guides");
        var guideFiles = Directory.Exists(guidesDir)
            ? Directory.EnumerateFiles(guidesDir, "*.html", SearchOption.TopDirectoryOnly)
            : [];
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".json", StringComparison.Ordinal))
            .Where(file => !Path.GetRelativePath(source, file).StartsWith("bin", StringComparison.Ordinal) && !Path.GetRelativePath(source, file).StartsWith("obj", StringComparison.Ordinal))
            // (docs/agent-setup-guide.md is the development repository's: the public one has it as AGENTS.md)
            .Concat(new[] { "README.md", "docs/agent-setup-guide.md", "docs/privacy.html", "docs/support.html", "docs/google-api-setup-guide.html", "docs/llms.txt" }.Select(file => Path.Combine(repository, file)).Where(File.Exists))
            .Concat(guideFiles)
            .ToList();
        Assert.True(files.Count > 50);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.False(
                text.Contains("3,980", StringComparison.Ordinal)
                || text.Contains("2,980", StringComparison.Ordinal)
                || text.Contains("1,980", StringComparison.Ordinal)
                || text.Contains("29.99", StringComparison.Ordinal)
                || text.Contains("22.49", StringComparison.Ordinal)
                || text.Contains("19.99", StringComparison.Ordinal),
                $"a fixed price is left in {Path.GetRelativePath(repository, file)}");
        }
        // (llms.txt compares other apps' prices: CryptDrive's own is no longer among them)
        var llms = File.ReadAllText(Path.Combine(repository, "docs", "llms.txt"));
        Assert.DoesNotContain("3,980", llms);
        Assert.DoesNotContain("2,980", llms);
        Assert.DoesNotContain("1,980", llms);
        Assert.DoesNotContain("one-time ¥", llms);

        // The landing page: forbid retired prices ("1,980", "22.49") everywhere; allow official CryptDrive regular/cross-grade prices ("3,980", "29.99", "19.99") only with the Store price disclaimer.
        var landing = File.ReadAllText(Path.Combine(repository, "docs", "index.html"));
        Assert.DoesNotContain("1,980", landing);
        Assert.DoesNotContain("2,980", landing);
        Assert.DoesNotContain("22.49", landing);
        if (landing.Contains("3,980", StringComparison.Ordinal) || landing.Contains("29.99", StringComparison.Ordinal) || landing.Contains("19.99", StringComparison.Ordinal))
            Assert.Contains("最新の販売価格は Microsoft Store 購入画面に表示されます", landing);
    }

    // ================================================================= T0-2: drives without file ids

    /// <summary>
    /// T0-2: a file on a volume that gives no 128-bit file ids (exFAT and FAT32 USB sticks, SD cards, Samba shares: Windows
    /// refuses FileIdInfo there) is read and sent all the same, with no receipt: a cut of it is a copy. Nothing else stands
    /// in for the id. A file of NTFS still gets its receipt.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T0_2_a_file_on_a_volume_without_file_ids_is_read_and_gets_no_receipt(bool denied)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "usb")).FullName, "photo.jpg");
        File.WriteAllText(file, "the picture's bytes");
        LocalTransferSource.IdentityForTesting.Value = _ => denied ? throw new UnauthorizedAccessException("refused (test)") : throw new IOException("FileIdInfo is not supported on this volume (test)");
        try
        {
            var source = new LocalTransferSource(file);
            await using (var stream = await source.OpenReadAsync(CancellationToken.None))
            using (var reader = new StreamReader(stream))
                Assert.Equal("the picture's bytes", await reader.ReadToEndAsync());
            Assert.Null(source.Opened);
        }
        finally { LocalTransferSource.IdentityForTesting.Value = null; }
        var ntfs = new LocalTransferSource(file);
        await using (await ntfs.OpenReadAsync(CancellationToken.None)) { }
        Assert.NotNull(ntfs.Opened);
    }

    [Theory]
    [InlineData(false, ExistingFilePolicy.Skip)]
    [InlineData(true, ExistingFilePolicy.Skip)]
    [InlineData(false, ExistingFilePolicy.Overwrite)]
    public async Task Unconfirmed_upload_never_reports_success_or_removes_the_source(bool cut, ExistingFilePolicy policy)
    {
        using var drive = new MemoryDrive { OmitChecksums = true };
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "page") };
        await using var fs = new NativeVaultFileSystem("unconfirmed", "Vault", new NativeVault(storage, RandomNumberGenerator.GetBytes(64)));
        var file = Path.Combine(_root, "original.txt");
        File.WriteAllText(file, "original");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var job = await Finished(new TransferQueue(dispatcher).Upload(fs, [new LocalTransferSource(file)], "",
                policy, conflictingNames: null, deleteSources: cut));
            Assert.Equal(TransferState.Failed, job.State);
            Assert.Equal(Loc.T("アップロード結果を確認できませんでした。元のファイルを削除せず、保存先を確認してください。"), job.Detail);
            Assert.Equal("original", File.ReadAllText(file));
        }
        finally { stop(); }
    }

    /// <summary>T0-2: a cut from such a drive leaves the file where it was, and the job says how many it kept (never silent); a cut on NTFS goes as before.</summary>
    [Fact]
    public async Task T0_2_a_cut_from_a_drive_without_file_ids_keeps_the_file_and_says_so()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-cut"), "password");
        await using var fileSystem = new NativeVaultFileSystem("vault-cut", "Vault", new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")));
        var usb = Directory.CreateDirectory(Path.Combine(_root, "usb-cut")).FullName;
        var kept = Path.Combine(usb, "from-usb.txt");
        File.WriteAllText(kept, "from a USB stick");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            LocalTransferSource.IdentityForTesting.Value = _ => throw new IOException("no file ids (test)");
            TransferJob job;
            try { job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(kept)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true)); }
            finally { LocalTransferSource.IdentityForTesting.Value = null; }
            Assert.Equal(TransferState.Completed, job.State);
            Assert.True(File.Exists(kept), "a file whose sending could not be bound to it was taken away");
            Assert.Equal(1, job.KeptSources);
            Assert.Equal(Loc.F("暗号化してクラウドへアップロードしました。{0} 件は元の場所に残しました（送ったファイルと同じものか確かめられなかったため）。", 1), job.Detail);
            Assert.Contains(await fileSystem.ListAsync(""), item => item.Name == "from-usb.txt");

            // NTFS: the very file sent goes, and nothing is said to be kept.
            var moved = Path.Combine(usb, "from-ntfs.txt");
            File.WriteAllText(moved, "from NTFS");
            job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(moved)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.False(File.Exists(moved));
            Assert.Equal(0, job.KeptSources);
        }
        finally { stop(); }
    }

    // ================================================================= T0-3: a rename's in-sync mark

    /// <summary>
    /// T0-3 (interference 1, Option B): while Windows asks for a rename, the program renaming holds the file with DELETE
    /// access. CaptureRenameTicket reads only an O(1) stamp (0 bytes hashed inside the 60s callback), sharing deleting,
    /// while Contract E receipts keep sharing reading alone and are still refused. TryMarkRenamedInSync succeeds under
    /// the new name while bytes match and rejects any edit made after the rename.
    /// </summary>
    [Fact]
    public void T0_3_the_rename_s_read_is_made_while_the_renamer_holds_the_file_and_contract_e_s_reads_are_not()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "rename")).FullName;
        var path = Path.Combine(folder, "report.txt");
        File.WriteAllText(path, "the content in sync");
        var sha = Convert.ToHexString(SHA256.HashData("the content in sync"u8));
        var fileId = FileHandles.IdentityOf(path, directory: false)!.Value.ToString();
        var baseline = new SyncBaseline("v1", "o1", "r1", sha, 19, fileId);
        CloudFilesProvider.RenameTicket? ticket;
        using (var renamer = FileHandles.Open(path, FileHandles.Delete, FileShare.ReadWrite | FileShare.Delete))
        {
            ticket = CloudFilesProvider.CaptureRenameTicket(path, requireInSync: false, baseline);
            Assert.NotNull(ticket);
            Assert.Equal(sha, ticket!.KnownSha256);
            // Contract E still shares reading alone and is refused while DELETE is held.
            Assert.Null(LocalCleanup.Verified.InSync(path));
        }
        var renamed = Path.Combine(folder, "renamed.txt");
        File.Move(path, renamed);
        Assert.True(CloudFilesProvider.TryMarkRenamedInSync(renamed, ticket!, applyCfApi: false));
        // Written to after the rename: rejected.
        File.WriteAllText(renamed, "edited after the rename");
        Assert.False(CloudFilesProvider.TryMarkRenamedInSync(renamed, ticket!, applyCfApi: false));
    }

    /// <summary>
    /// T0-3: a file of Explorer's folder whose data is not on this PC (cloud only) is never sent, whatever way it reached
    /// the upload (a watcher event, a rename whose mark was not put back): no PutFileAsync, no failure to try every minute.
    /// A file with its data is sent as before.
    /// </summary>
    [Fact]
    public async Task T0_3_a_placeholder_without_data_here_is_never_sent()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-nodata")).FullName;
        var vault = new RecordingVault();
        using var provider = new CloudFilesProvider(root, vault) { VaultId = "vault-nodata", BaselineFile = Path.Combine(_root, "nodata.baseline") };
        var cloudOnly = Path.Combine(root, "cloud-only.bin");
        File.WriteAllBytes(cloudOnly, new byte[16]);
        File.SetAttributes(cloudOnly, FileAttributes.Offline);
        Assert.True(CloudFilesProvider.HoldsNoDataHere(cloudOnly));
        await provider.UploadWhenReadyAsync(cloudOnly);
        Assert.Empty(vault.Sent);
        // (nothing left to try again every minute, nothing keeping the vault "busy")
        for (var wait = 0; provider.IsTransferring && wait < 40; wait++) await Task.Delay(25);
        Assert.False(provider.IsTransferring);

        var here = Path.Combine(root, "made-here.txt");
        File.WriteAllText(here, "made on this PC");
        await provider.UploadWhenReadyAsync(here);
        Assert.Equal(["made-here.txt"], vault.Sent);
        File.SetAttributes(cloudOnly, FileAttributes.Normal);
    }

    // ================================================================= T0-6: EFS left alone

    // ================================================================= T1-2: names taken meanwhile

    /// <summary>
    /// T1-2: "両方残す" for a name that was free when the user was asked, taken by another PC before the file was written:
    /// looked at again right before writing, the file gets a name of its own, and the other PC's file stays as it was.
    /// </summary>
    [Fact]
    public async Task T1_2_keep_both_looks_again_right_before_writing()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-keep-both"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        await using var fileSystem = new NativeVaultFileSystem("vault-keep", "Vault", new NativeVault(created.Folder, key.ToArray()));
        var local = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "keep-both")).FullName, "report.txt");
        File.WriteAllText(local, "this PC's report");
        // (asked when nothing had the name: no conflict then; another PC puts its own report there before the write)
        using (var other = new NativeVault(created.Folder, key.ToArray())) await other.WriteAsync("report.txt", new MemoryStream("the other PC's report"u8.ToArray()));
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(local)], "", ExistingFilePolicy.KeepBoth, new HashSet<string>(), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            var names = (await fileSystem.ListAsync("")).Select(item => item.Name).Order().ToList();
            Assert.Equal(["report (2).txt", "report.txt"], names);
            Assert.Equal("the other PC's report", await Text(fileSystem, "report.txt"));
            Assert.Equal("this PC's report", await Text(fileSystem, "report (2).txt"));
            // (the history names the file under the name it got)
            Assert.Equal(new[] { ("report (2).txt", false) }, job.MadeItems.ToArray());
        }
        finally { stop(); }
    }

    private static async Task<string> Text(IVaultFileSystem fileSystem, string path)
    {
        await using var stream = await fileSystem.OpenReadAsync(path);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// T1-2: a new file in Explorer's folder whose name the vault has by now (another PC put it there, not yet listed
    /// here) is never sent over it: the vault is asked, the contents differ, and this PC's file goes under a name of its
    /// own. Before, a name this PC did not know was sent without asking, and replaced the other PC's file.
    /// </summary>
    [Fact]
    public async Task T1_2_a_new_file_in_explorer_s_folder_never_replaces_the_vault_s_file_of_its_name()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-new")).FullName;
        var vault = new RecordingVault
        {
            Current = new VaultEntry("plan.txt", false, 22, DateTimeOffset.UtcNow, "r1", "o1"),
            CurrentContent = "the other PC's plan.txt"u8.ToArray()
        };
        using var provider = new CloudFilesProvider(root, vault) { VaultId = "vault-new", BaselineFile = Path.Combine(_root, "new.baseline") };
        var path = Path.Combine(root, "plan.txt");
        File.WriteAllText(path, "this PC's plan");
        await provider.UploadWhenReadyAsync(path);
        Assert.DoesNotContain("plan.txt", vault.Sent);
        var copy = Assert.Single(vault.Sent);
        Assert.StartsWith("plan (", copy, StringComparison.Ordinal);
        Assert.EndsWith(").txt", copy, StringComparison.Ordinal);
        Assert.Equal("this PC's plan", File.ReadAllText(path));
    }

    // ================================================================= T1-5: one vault's copies

    /// <summary>T1-5: locking one vault deletes the read-only copies opened from that vault only; another vault's, still open in a program perhaps, stay.</summary>
    [Fact]
    public void T1_5_locking_one_vault_keeps_the_copies_opened_from_another()
    {
        var (folderA, keyA) = LocalVault();
        var (folderB, keyB) = LocalVault();
        var a = new VaultProfile { Name = "A", EncryptedFolder = folderA };
        var b = new VaultProfile { Name = "B", EncryptedFolder = folderB };
        var window = "test-window-" + Guid.NewGuid().ToString("N");
        var copyA = Path.Combine(Directory.CreateDirectory(Path.Combine(OpenedFiles.Folder, window, a.Id)).FullName, "a.txt");
        var copyB = Path.Combine(Directory.CreateDirectory(Path.Combine(OpenedFiles.Folder, window, b.Id)).FullName, "b.txt");
        File.WriteAllText(copyA, "opened from A");
        File.WriteAllText(copyB, "opened from B");
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-copies.json");
                new AppSettings { Vaults = [a, b] }.Save();
                GoogleAccount.SignedInForTesting.Value = "someone@example.com";
                var shown = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                try
                {
                    NativeUnlock.Unlock(a, keyA, remember: false);
                    NativeUnlock.Unlock(b, keyB, remember: false);
                    NativeUnlock.Lock(a);
                    for (var wait = 0; File.Exists(copyA) && wait < 100; wait++) Thread.Sleep(50);
                    Assert.False(File.Exists(copyA));
                    Assert.True(File.Exists(copyB), "locking A deleted what was opened from B");
                }
                finally
                {
                    shown.Close();
                    NativeUnlock.Lock(b);
                }
            });
        }
        finally { OpenedFiles.CleanUp(window); }
    }

    // ================================================================= T1-8: the account of an earlier version's vault

    /// <summary>
    /// T1-8 (interference 11): a vault of an earlier version (no account recorded), opened here only by the key this PC
    /// remembers, was not reached with the account signed in now (nothing was asked of Google): it is not recorded as
    /// that account's. Once its Explorer folder is connected (vault.cryptomator read with this sign-in), it is.
    /// </summary>
    [Fact]
    public void T1_8_only_a_vault_reached_with_the_account_signed_in_gets_its_address()
    {
        var (folder, key) = LocalVault();
        var location = VaultStorage.GoogleDrivePrefix + "final-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = "Earlier", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/Earlier", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Earlier") };
        VaultKeys.Remember(vault.Id, key);
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-account")).FullName;
        using var provider = new CloudFilesProvider(root, new RecordingVault());
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-account.json");
                new AppSettings { Vaults = [vault] }.Save();
                GoogleAccount.SignedInForTesting.Value = "second@example.com";
                // (what the old rule took for "opened with this account": the remembered key alone)
                Assert.True(NativeUnlock.IsUnlocked(vault));
                var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { AllowClose = true };
                try
                {
                    window.BackfillAccountEmails();
                    Assert.Equal("", AppSettings.Load().Vaults.Single().AccountEmail);
                    provider.Connected = true;
                    window.BackfillAccountEmails();
                    Assert.Equal("second@example.com", AppSettings.Load().Vaults.Single().AccountEmail);
                }
                finally
                {
                    provider.Connected = false;
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Lock(vault, forgetRemembered: true);
            NativeUnlock.ForgetSessionForTesting(vault);
        }
    }

    // ================================================================= T1-9: a shared vault's revisions

    /// <summary>
    /// T1-9: Drive refuses a viewer reading a file's revision (403, no limit): the opening reads the file without it, in
    /// one answer checked against its checksum (contract C still holds), and never takes the refusal for a change of the
    /// file (read again and refused again).
    /// </summary>
    [Fact]
    public async Task T1_9_a_file_whose_revision_drive_refuses_is_read_without_it()
    {
        var drive = new MemoryDrive();
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("shared with a viewer. ", 200)));
        drive.Add(MemoryDrive.RootId, "a.c9r", false, content);
        var refused = 0;
        drive.Intercept = (request, _, _) =>
        {
            if (request.RequestUri?.AbsolutePath.Contains("/revisions/", StringComparison.Ordinal) != true) return null;
            Interlocked.Increment(ref refused);
            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("""{"error":{"code":403,"message":"The user does not have sufficient permissions for this file.","errors":[{"reason":"insufficientFilePermissions"}]}}""", Encoding.UTF8, "application/json")
            };
        };
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "page-token.txt") };
        var session = await storage.OpenReadSessionAsync("a.c9r", null, CancellationToken.None);
        try
        {
            var read = new byte[content.Length];
            var first = await session.ReadAtAsync(0, read.AsMemory(0, 100), CancellationToken.None);
            var rest = await session.ReadAtAsync(100, read.AsMemory(100), CancellationToken.None);
            Assert.Equal(content.Length, first + rest);
            Assert.Equal(content, read);
            Assert.Equal(1, refused);
        }
        finally { await session.DisposeAsync(); }
        Assert.True(DriveVaultStorage.RefusesRevision(new DriveApiException("forbidden", HttpStatusCode.Forbidden, "insufficientFilePermissions")));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveApiException("limit", HttpStatusCode.Forbidden, "rateLimitExceeded")));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveLimitException("limit", TimeSpan.FromSeconds(1))));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveApiException("gone", HttpStatusCode.NotFound, "notFound")));
    }

    // ================================================================= T1-10: the user's special folders

    /// <summary>T1-10: a cut of a folder Windows keeps for the user (or of one that holds such a folder) is refused; a copy of it, and a cut of what is inside it, are not.</summary>
    [Fact]
    public void T1_10_moving_a_special_folder_is_refused_and_copying_it_is_not()
    {
        var profile = Directory.CreateDirectory(Path.Combine(_root, "Users", "someone")).FullName;
        var desktop = Directory.CreateDirectory(Path.Combine(profile, "Desktop")).FullName;
        var inside = Directory.CreateDirectory(Path.Combine(desktop, "project")).FullName;
        var file = Path.Combine(desktop, "note.txt");
        File.WriteAllText(file, "a note");
        UploadChecks.SpecialFoldersForTesting.Value = [desktop, Path.Combine(profile, "Documents")];
        try
        {
            Assert.NotNull(UploadChecks.MoveProblem([desktop]));
            Assert.NotNull(UploadChecks.MoveProblem([desktop + "\\"]));
            Assert.NotNull(UploadChecks.MoveProblem([profile]));
            Assert.NotNull(UploadChecks.MoveProblem([Path.Combine(_root, "Users")]));
            Assert.Equal(Loc.T("Windows の特別なフォルダーは移動できません"), UploadChecks.MoveProblem([file, desktop])!.Value.Title);
            Assert.Null(UploadChecks.MoveProblem([inside]));
            Assert.Null(UploadChecks.MoveProblem([file]));
            // A copy of it is sent as before.
            Assert.Null(UploadChecks.SourceProblem([desktop], []));
        }
        finally { UploadChecks.SpecialFoldersForTesting.Value = null; }
        // This PC's own: its desktop and its user folder are among them.
        var special = UploadChecks.SpecialFolders();
        Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Desktop, Environment.SpecialFolderOption.DoNotVerify), special);
        Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify), special);
        Assert.True(special.Count >= 6, $"{special.Count} special folders");
    }

    // ================================================================= T1-11: a listing's reads at once

    /// <summary>T1-11: a listing reads its entries side by side, never more than 16 at once (long names each need small reads of their own).</summary>
    [Fact]
    public async Task T1_11_a_listing_reads_at_most_16_entries_at_once()
    {
        var (folder, key) = LocalVault();
        using var vault = new NativeVault(folder, key);
        for (var index = 0; index < 48; index++) await vault.WriteAsync($"file-{index:00}.txt", new MemoryStream([(byte)index]));
        using var fresh = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "password"));
        var (now, most) = (0, 0);
        fresh.DuringEntryReadForTesting = async () =>
        {
            var running = Interlocked.Increment(ref now);
            for (var seen = Volatile.Read(ref most); running > seen && Interlocked.CompareExchange(ref most, running, seen) != seen; seen = Volatile.Read(ref most)) { }
            await Task.Delay(20);
            Interlocked.Decrement(ref now);
        };
        Assert.Equal(48, (await fresh.ListAsync("")).Count);
        Assert.InRange(most, 2, NativeVault.MaxEntryReads);
    }

    // ================================================================= T1-12: a migration whose vault is gone

    /// <summary>T1-12: moving a vault of this PC to Google Drive fails when the vault is not there when it runs (an external drive taken out): nothing is made in Drive, and nothing is added.</summary>
    [Fact]
    public async Task T1_12_a_migration_whose_vault_is_gone_fails_and_adds_nothing()
    {
        var (folder, _) = LocalVault();
        Assert.True(TransferQueue.IsVaultFolder(folder));
        var missing = Path.Combine(_root, "unplugged", "Vault");
        Assert.False(TransferQueue.IsVaultFolder(missing));
        var partial = Directory.CreateDirectory(Path.Combine(_root, "partial")).FullName;
        File.Copy(Path.Combine(folder, "vault.cryptomator"), Path.Combine(partial, "vault.cryptomator"));
        Assert.False(TransferQueue.IsVaultFolder(partial));
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var arrived = false;
            // (案A: the account the move goes to is given when it is asked for; nothing reaches it here)
            var account = new GoogleAccountRegistry(null, null).AddForTesting("someone@example.com");
            var job = await Finished(queue.CopyVaultToDrive(missing, "Unplugged", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job.State);
            Assert.Contains(missing, job.Detail);
            Assert.False(arrived);
        }
        finally { stop(); }
    }

    // ================================================================= T1-13: a later version's settings

    /// <summary>
    /// T1-13 (interference 4): a location in a cloud a later version added is kept whole ("webdav:https://h:8443/v" is never
    /// split at its ':' nor taken for a folder here), never opened, unlocked or bridged (a key remembered for it is not
    /// even read), and its row says a newer CryptDrive is needed; the locations of this version read as before.
    /// </summary>
    [Fact]
    public void T1_13_a_later_version_s_cloud_is_kept_as_it_is_and_never_opened()
    {
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        foreach (var location in new[] { "onedrive:abc", "webdav:https://h:8443/v", "dropbox:id:xxxx", "s3:bucket/vault" })
        {
            var parsed = VaultLocation.Parse(location);
            Assert.True(parsed.IsUnsupported, location);
            Assert.False(parsed.IsLocal);
            Assert.Null(parsed.Account);
            Assert.Equal(location, parsed.ToString());
            Assert.True(VaultStorage.IsUnsupportedCloud(location));
            Assert.False(VaultStorage.IsGoogleDrive(location));
            Assert.Throws<NotSupportedException>(() => VaultStorage.Open(location));
            var vault = new VaultProfile { Name = "Later", EncryptedFolder = location, ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Later") };
            VaultKeys.Remember(vault.Id, RandomNumberGenerator.GetBytes(64));
            try
            {
                Assert.Null(NativeUnlock.Key(vault));
                Assert.False(NativeUnlock.IsUnlocked(vault));
                Assert.False(NativeUnlock.IsNative(vault));
                Assert.False(TrayApplication.WantsBridge(vault));
            }
            finally { VaultKeys.Forget(vault.Id); }
        }
        foreach (var location in new[] { @"C:\vault", "C:", @"\\server\share\v", @"\\?\C:\x", "Webdav:x", "my vault:x", "local" })
        {
            var parsed = VaultLocation.Parse(location);
            Assert.True(parsed.IsLocal, location);
            Assert.False(parsed.IsUnsupported);
            Assert.Equal(location, parsed.ToString());
        }
        Assert.Equal(new VaultLocation("googledrive", null, "1AbC_x-9"), VaultLocation.Parse("googledrive:1AbC_x-9"));
        Assert.Equal(new VaultLocation("googledrive", "work@example.com", "1AbC"), VaultLocation.Parse("googledrive:work@example.com:1AbC"));
        // The vaults' page is drawn with it (no exception), and says what it needs.
        WindowPagesTests.OnSta(() =>
        {
            AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-later-page.json");
            GoogleAccount.SignedInForTesting.Value = "someone@example.com";
            new AppSettings { Vaults = [new VaultProfile { Name = "Later", EncryptedFolder = "webdav:https://h:8443/v", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Later") }] }.Save();
            var window = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                var texts = All<TextBlock>(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth)).Select(block => block.Text).ToList();
                Assert.Contains(CryptDriveWindow.NewerVersionNeeded, texts);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// T1-13 (interference 9): what a later version wrote in settings.json that this one does not know is kept and written
    /// back with a change made here (at the top and in a vault), its location too; reading the file again gives equal
    /// vaults (the bridges are not started again). A later version's file is not tidied up and written back on its own.
    /// </summary>
    [Fact]
    public void T1_13_settings_keep_what_a_later_version_wrote()
    {
        var path = Path.Combine(_root, "settings-later.json");
        AppSettings.PathForTesting.Value = path;
        try
        {
            File.WriteAllText(path, """
                {
                  "SchemaVersion": 1,
                  "Language": "",
                  "FutureThing": { "kept": [1, 2, 3] },
                  "Vaults": [
                    { "Id": "abc123def456", "Name": "Later", "EncryptedFolder": "webdav:https://h:8443/v", "ExplorerSync": true, "SyncFolder": "C:\\Users\\someone\\CryptDrive\\Later", "Cloud2": { "region": "eu" } }
                  ]
                }
                """);
            Assert.Equal(AppSettings.Load().Vaults.Single(), AppSettings.Load().Vaults.Single());
            AppSettings.Update(settings => settings with { Language = "en" });
            var written = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal("en", (string?)written["Language"]);
            Assert.Equal("[1,2,3]", written["FutureThing"]!["kept"]!.ToJsonString());
            Assert.Equal("eu", (string?)written["Vaults"]![0]!["Cloud2"]!["region"]);
            Assert.Equal("webdav:https://h:8443/v", (string?)written["Vaults"]![0]!["EncryptedFolder"]);
            Assert.Equal(1, (int?)written["SchemaVersion"]);

            // A file of a later version, which this version would tidy up (a vault of Google Drive not shown in Explorer):
            // read as far as it is understood, never written back on its own. This version's file is, as before.
            const string Later = """{ "SchemaVersion": 2, "Vaults": [ { "Id": "fed321cba654", "Name": "Drive", "EncryptedFolder": "googledrive:abc", "ExplorerSync": false } ] }""";
            File.WriteAllText(path, Later);
            Assert.True(AppSettings.Load().Vaults.Single().ExplorerSync);
            Assert.Equal(Later, File.ReadAllText(path));
            File.WriteAllText(path, Later.Replace("\"SchemaVersion\": 2", "\"SchemaVersion\": 1", StringComparison.Ordinal));
            AppSettings.Load();
            Assert.True((bool?)JsonNode.Parse(File.ReadAllText(path))!["Vaults"]![0]!["ExplorerSync"]);
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    // ================================================================= T1-14: a sign-in made by a command

    /// <summary>
    /// T1-14 (案A): "sign-in" run by an AI agent's setup writes an account's record and asks the running CryptDrive to
    /// "reload": read again, the account is taken (signed in, its address), a change is raised; read again unchanged,
    /// nothing happens; signed in again (another token), the same account goes on; its record gone (signed out
    /// elsewhere), that account goes too, and only it.
    /// </summary>
    [Fact]
    public async Task T1_14_a_sign_in_made_by_another_process_is_taken_on_reload()
    {
        var folder = Path.Combine(_root, "google-accounts");
        var client = Path.Combine(_root, "google-client.json");
        GoogleAuth.ClientFileForTesting.Value = client;
        File.WriteAllText(client, """{"installed":{"client_id":"client-1","client_secret":"s","project_id":"p"}}""");
        var running = new GoogleAccountRegistry(folder, null);
        var command = new GoogleAccountRegistry(folder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var raised = 0;
        Action<GoogleAccountChange> changed = _ => Interlocked.Increment(ref raised);
        GoogleAccounts.Changed += changed;
        try
        {
            Assert.Empty(running.Sessions);
            var signedIn = await command.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("agent@example.com", "sub-agent", "client-1", "access", "refresh-token-1", 3600), CancellationToken.None);
            Assert.Equal(GoogleSignInOutcome.Added, signedIn.Outcome);
            Assert.True(running.Reload());
            Assert.Equal("agent@example.com", Assert.Single(running.ActiveSessions).Email);
            Assert.True(raised >= 1);
            Assert.False(running.Reload());
            // Signed in again with the same account (another token): taken, the account is the same.
            var again = await command.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("agent@example.com", "sub-agent", "client-1", "access-2", "refresh-token-2", 3600), CancellationToken.None);
            Assert.Equal(GoogleSignInOutcome.AlreadySignedIn, again.Outcome);
            Assert.True(running.Reload());
            Assert.Equal(signedIn.Session.Key, Assert.Single(running.ActiveSessions).Key);
            // Signed out elsewhere: the account goes.
            command.BeginSignOut(again.Session);
            command.CompleteSignOut(again.Session);
            Assert.True(running.Reload());
            Assert.Empty(running.Sessions);
        }
        finally
        {
            GoogleAccounts.Changed -= changed;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ================================================================= appendix B: Crypto

    /// <summary>
    /// Appendix B #1: a key file that is not one (a part missing, a part of another kind, not JSON, not Base64, scrypt's N
    /// not a power of two) is a CryptographicException, which every caller tells apart (the vault's own file is read again);
    /// a wrong password is still one, and the right one still opens it.
    /// </summary>
    [Fact]
    public void AppendixB_a_damaged_key_file_is_a_cryptographic_error()
    {
        var (enc, mac) = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        var good = CryptomatorVaultCreator.MasterkeyFile("password", enc, mac, RandomNumberGenerator.GetBytes(8), cost: 1024);
        var (openedEnc, openedMac) = CryptomatorVaultCreator.Unlock(good, "password");
        Assert.Equal(enc, openedEnc);
        Assert.Equal(mac, openedMac);
        var wrong = Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.Unlock(good, "not the password"));
        Assert.Equal(Loc.T("パスワードが違います。"), wrong.Message);

        string Changed(Action<JsonObject> change)
        {
            var json = JsonNode.Parse(good)!.AsObject();
            change(json);
            return json.ToJsonString();
        }
        foreach (var damaged in new[]
        {
            Changed(json => json.Remove("scryptSalt")),
            Changed(json => json.Remove("primaryMasterKey")),
            Changed(json => json["scryptCostParam"] = "many"),
            Changed(json => json["hmacMasterKey"] = 5),
            Changed(json => json["primaryMasterKey"] = "not base64 !"),
            Changed(json => json["scryptCostParam"] = 3000),
            "[1, 2, 3]",
            "not json at all"
        })
            Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.Unlock(damaged, "password"));
    }

    /// <summary>
    /// Appendix B #2–7: the key's wrapping and unwrapping (RFC 3394's own test vector), the format made of the two halves
    /// and of the whole, and vault.cryptomator's signature are as they were, with their working copies wiped.
    /// </summary>
    [Fact]
    public void AppendixB_keys_wrap_unwrap_and_sign_as_before()
    {
        var kek = Convert.FromHexString("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F");
        var key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F");
        var wrapped = CryptomatorVaultCreator.AesKeyWrap(kek, key);
        Assert.Equal("28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21", Convert.ToHexString(wrapped));
        Assert.Equal(key, CryptomatorVaultCreator.AesKeyUnwrap(kek, wrapped));
        var otherKek = kek.ToArray();
        otherKek[0] ^= 1;
        Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.AesKeyUnwrap(otherKek, wrapped));

        var (enc, mac) = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        using (var halves = new CryptomatorFormat(enc, mac))
        using (var whole = new CryptomatorFormat([.. enc, .. mac]))
            Assert.Equal(whole.DirectoryPath("some-id"), halves.DirectoryPath("some-id"));
        Assert.Throws<ArgumentException>(() => new CryptomatorFormat(enc, mac[..16]));
        var config = CryptomatorVaultCreator.VaultConfig(enc, mac, "vault-id");
        Assert.True(CryptomatorVaultCreator.VerifyVaultConfig(config, [.. enc, .. mac]));
        // (the caller's keys are not wiped by signing with them)
        Assert.Contains(enc, value => value != 0);
    }
}
}

// ============================================================================
// Consolidated from: Gate1And2P01ToP08Tests.cs (10 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Regression tests for Option-B aligned minimal fixes P-01 through P-08 and Gate 2 live visible-HWND UI checks.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Gate1And2P01ToP08Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveGate12", Guid.NewGuid().ToString("N"));

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void PumpOnce()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    // ---------------------------------------------------------------- P-01

    [Fact]
    public async Task P01_CreateDirectory_never_overwrites_active_dir_c9r_and_EnsureDirectoryIn_reuses_winner()
    {
        var drive = new MemoryDrive();
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "p01.token") };
        var key = RandomNumberGenerator.GetBytes(64);
        using (var init = new NativeVault(storage, key))
            await init.WriteAsync("seed.txt", new MemoryStream("ok"u8.ToArray()));

        // Simulate another PC winning the race right before dir.c9r is written.
        using var winner = new NativeVault(storage, key);
        string? winnerId = null;
        var racingStorage = new RaceDirStorage(storage, async _ =>
        {
            if (winnerId is not null) return;
            winnerId = await winner.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
            await winner.WriteAsync("Shared/precious.txt", new MemoryStream("keep-me"u8.ToArray()));
        });

        using var delayed = new NativeVault(racingStorage, key);
        var adoptedId = await delayed.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
        Assert.Equal(winnerId, adoptedId);

        using var readBack = new MemoryStream();
        await winner.ReadAsync("Shared/precious.txt", readBack);
        Assert.Equal("keep-me", Encoding.UTF8.GetString(readBack.ToArray()));

        // Explicit CreateDirectoryAsync under the same race throws IOException and preserves the winner's file.
        winnerId = null;
        var racingCreate = new RaceDirStorage(storage, async _ =>
        {
            if (winnerId is not null) return;
            winnerId = await winner.EnsureDirectoryInAsync("Exclusive", ChangeBinding.None);
            await winner.WriteAsync("Exclusive/data.txt", new MemoryStream("untouched"u8.ToArray()));
        });
        using var creator = new NativeVault(racingCreate, key);
        await Assert.ThrowsAsync<IOException>(() => creator.CreateDirectoryAsync("Exclusive"));
        using var check = new MemoryStream();
        await winner.ReadAsync("Exclusive/data.txt", check);
        Assert.Equal("untouched", Encoding.UTF8.GetString(check.ToArray()));
    }

    private sealed class RaceDirStorage(DriveVaultStorage inner, Func<string, Task> onBeforeDirMarker) : IVaultStorage
    {
        private readonly IVaultStorage _iface = inner;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task<bool> FileExistsAsync(string path, CancellationToken ct = default) => _iface.FileExistsAsync(path, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) => _iface.DirectoryExistsAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct = default)
        {
            if (expected.ExpectedName == "dir.c9r" && expected.ObjectId is null && expected.Version is null)
                await onBeforeDirMarker(expected.Path);
            return await inner.MutateAsync(expected, change, ct);
        }
        public void Dispose() { }
    }

    // ---------------------------------------------------------------- P-02

    [Fact]
    public void P02_AppSettings_LoadStrict_throws_when_locked_and_TryReadKept_distinguishes_absent_from_locked()
    {
        Directory.CreateDirectory(_root);
        var settingsPath = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        var prevMarks = LockedExplorerFolder.MarkFolderForTesting;
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
        try
        {
            var first = AppSettings.LoadStrict();
            Assert.False(first.Unread);
            Assert.Empty(first.Vaults);

            new AppSettings { Language = "en" }.Save();
            Assert.Equal("en", AppSettings.LoadStrict().Language);

            using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => AppSettings.LoadStrict());
                var unread = AppSettings.Load();
                Assert.True(unread.Unread);
                Assert.Throws<IOException>(() => unread.Save());
            }

            var syncRoot = Path.Combine(_root, "VaultSync");
            Directory.CreateDirectory(syncRoot);
            Assert.True(LockedExplorerFolder.TryReadKept(syncRoot, "v1", out var emptyKept));
            Assert.Empty(emptyKept);
            Assert.False(LockedExplorerFolder.HasHiddenMark(syncRoot));
            Assert.False(LockedExplorerFolder.TakeHiddenMark(syncRoot));

            var noteFile = Path.Combine(LockedExplorerFolder.MarkFolderForTesting, ShellSyncRootRegistration.SyncRootId(Path.GetFullPath(syncRoot)).Replace('!', '_') + ".in-sync.txt");
            Directory.CreateDirectory(LockedExplorerFolder.MarkFolderForTesting);
            File.WriteAllBytes(noteFile, [1, 2, 3]);
            using (new FileStream(noteFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(LockedExplorerFolder.TryReadKept(syncRoot, "v1", out _));
            }
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            LockedExplorerFolder.MarkFolderForTesting = prevMarks;
        }
    }

    // ---------------------------------------------------------------- P-03

    [Fact]
    public void P03_CloudSyncRules_Decide_checks_sameFile_and_TryDeleteFile_verifies_cloud_handle_tag()
    {
        var ancestor = new SyncBaseline("vault-1", "obj-1", "rev-1", "sha-1", 10, LocalFileId: "id-old");
        var remoteSame = new RemoteEvidence("rev-1", ObjectId: "obj-1");

        Assert.Equal(SyncAction.Nothing, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.InSync, FileId: "id-old"), remoteSame));
        Assert.Equal(SyncAction.Nothing, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.NoData, FileId: "id-old"), remoteSame));

        Assert.Equal(SyncAction.TakeVault, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.NoData, FileId: "id-new"), remoteSame));
        Assert.Equal(SyncAction.Pending, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.InSync, FileId: "id-new"), remoteSame));

        var dir = Path.Combine(_root, "p03-locked");
        Directory.CreateDirectory(dir);
        var plainOffline = Path.Combine(dir, "plain.txt");
        File.WriteAllText(plainOffline, "local unsent");
        File.SetAttributes(plainOffline, FileAttributes.Offline);
        var keptResult = LockedExplorerFolder.RemoveCloudOnlyPlaceholders(dir);
        Assert.Equal(0, keptResult.FilesRemoved);
        Assert.True(File.Exists(plainOffline));
    }

    // ---------------------------------------------------------------- P-04

    [Fact]
    public async Task P04_DriveApi_body_idle_timeout_converts_to_IOException_and_retries_read()
    {
        var calls = 0;
        var handler = new DelegateHandler((request, ct) =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1)
            {
                var stalled = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream())
                };
                return Task.FromResult(stalled);
            }
            var ok = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent("hello-drive"u8.ToArray())
            };
            ok.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 10, 11);
            return Task.FromResult(ok);
        });

        var api = new DriveApi(_ => Task.FromResult("token"), handler)
        {
            BodyIdleTimeout = TimeSpan.FromMilliseconds(150),
            RetryDelay = TimeSpan.FromMilliseconds(10)
        };

        var buf = new byte[11];
        var read = await api.ReadAsync("file-1", 0, buf, CancellationToken.None, expectedSize: 11);
        Assert.Equal(11, read);
        Assert.Equal("hello-drive", Encoding.UTF8.GetString(buf));
        Assert.Equal(2, calls);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 11;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---------------------------------------------------------------- P-05

    [Fact]
    public void P05_VaultKeys_preferOnline_bypasses_stale_cache_and_ChangePassword_recovers_dropped_response()
    {
        Directory.CreateDirectory(_root);
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("p05-" + Guid.NewGuid().ToString("N"));
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "p05.token") };

        var localSeed = CryptomatorVaultCreator.Create(Path.Combine(_root, "seed"), "old-pass").Folder;
        var oldMasterkey = File.ReadAllBytes(Path.Combine(localSeed, VaultKeys.MasterkeyFile));
        var vaultConfig = File.ReadAllBytes(Path.Combine(localSeed, VaultKeys.VaultConfigFile));
        storage.WriteAllBytes(VaultKeys.MasterkeyFile, oldMasterkey);
        storage.WriteAllBytes(VaultKeys.VaultConfigFile, vaultConfig);

        var prevRemembered = VaultKeys.RememberedFolderForTesting.Value;
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        VaultStorage.Register(storage);
        try
        {
            VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);
            var rawKey = VaultKeys.UnlockWithPassword(location, "old-pass");

            VaultKeys.ChangePassword(location, rawKey, "new-pass");
            // Overwrite local cache back with stale old-pass file.
            VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);

            Assert.Throws<CryptographicException>(() => VaultKeys.UnlockWithPassword(location, "old-pass", preferOnline: true));
            var verified = VaultKeys.UnlockWithPassword(location, "new-pass", preferOnline: true);
            Assert.Equal(rawKey, verified);

            // Simulate dropped response AFTER Drive already wrote the new masterkey.
            VaultStorage.Register(new DropAfterMasterkeyWriteStorage(storage));
            VaultKeys.ChangePassword(location, rawKey, "third-pass");
            VaultStorage.Register(storage);
            var finalKey = VaultKeys.UnlockWithPassword(location, "third-pass", preferOnline: true);
            Assert.Equal(rawKey, finalKey);
        }
        finally
        {
            VaultKeys.RememberedFolderForTesting.Value = prevRemembered;
        }
    }

    private sealed class DropAfterMasterkeyWriteStorage(DriveVaultStorage inner) : IVaultStorage
    {
        private bool _dropped;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content)
        {
            inner.WriteAllBytes(path, content);
            if (path == VaultKeys.MasterkeyFile && !_dropped)
            {
                _dropped = true;
                throw new IOException("Simulated response drop after commit.");
            }
        }
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Forget(string path) => inner.Forget(path);
        public void Dispose() { }
    }

    [Fact]
    public async Task P05_GoogleAccounts_ConfirmRevoked_still_fires_Changed_when_disk_write_throws()
    {
        Directory.CreateDirectory(_root);
        var folder = Directory.CreateDirectory(Path.Combine(_root, "accounts")).FullName;
        var clientFile = Path.Combine(_root, "client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"cid-1","client_secret":"sec-1","project_id":"p"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;

        var raised = new List<GoogleAccountChange>();
        Action<GoogleAccountChange> onChanged = c => { lock (raised) raised.Add(c); };
        GoogleAccounts.Changed += onChanged;
        try
        {
            var registry = new GoogleAccountRegistry(folder, null)
            {
                DriveCheckForTesting = (_, _) => Task.CompletedTask,
                ClientForTesting = () => ("cid-1", "sec-1")
            };
            var candidate = new GoogleSignInCandidate("a@example.com", "sub-1", "cid-1", "access-1", "refresh-1", 3600);
            var signedIn = await registry.CommitSignInAsync(new GoogleSignInRequest(), candidate, CancellationToken.None);
            var session = signedIn.Session;
            var recordFile = Directory.EnumerateFiles(folder, "*.bin").Single();
            var (_, rec) = GoogleAccountStore.Read(folder, session.Key);
            var origin = new RefreshOrigin(session.Generation, rec!.Rev, "cid-1", "refresh-1");

            // Lock account file with FileShare.Read so GoogleAccountStore.Write fails with IOException on File.Move/Replace.
            using (new FileStream(recordFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var demoted = registry.ConfirmRevoked(session, origin);
                Assert.True(demoted);
            }

            Assert.Equal(GoogleAccountState.NeedsReauth, session.State);
            lock (raised) Assert.Contains(raised, c => c.Key == session.Key && c.Kind == GoogleAccountChangeKind.NeedsReauth);
        }
        finally
        {
            GoogleAccounts.Changed -= onChanged;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- P-07

    [Fact]
    public async Task P07_DriveVaultStorage_StartOver_invalidates_items_notifies_Explorer_and_MoveCore_uses_RemoveUnfinished()
    {
        var drive = new MemoryDrive();
        var tokenFile = Path.Combine(_root, "p07.token");
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = tokenFile };
        var key = RandomNumberGenerator.GetBytes(64);

        using var providerVault = new NativeVault(storage, key);
        using var explorerVault = new NativeVault(storage, key);
        await using var explorerFs = new NativeVaultFileSystem("v-p07", "P07", explorerVault);

        await providerVault.CreateDirectoryAsync("Docs");
        await providerVault.WriteAsync("Docs/a.txt", new MemoryStream("v1"u8.ToArray()));
        _ = await explorerVault.ListAsync("Docs");

        var notifications = new List<string>();
        explorerFs.Changed += folder => { lock (notifications) notifications.Add(folder); };

        // First call initializes feed (StartOverAsync -> null -> "*" and invalidates _items/_paths/_directories).
        var initial = await providerVault.ChangedDirectoriesAsync();
        Assert.Null(initial);
        lock (notifications) Assert.Contains("*", notifications);
        notifications.Clear();

        // Re-list "Docs" after the feed reset (populates _paths and explorerVault's directory table, as real clients do).
        _ = await providerVault.ListAsync("Docs");
        _ = await explorerVault.ListAsync("Docs");

        // Another PC writes a new file through a separate storage instance so Drive's change feed advances.
        var remoteStorage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "remote.token") };
        using var remoteVault = new NativeVault(remoteStorage, key);
        await remoteVault.WriteAsync("Docs/b.txt", new MemoryStream("v2"u8.ToArray()));

        // Provider polls change feed -> shared DriveVaultStorage notifies explorerFs of "Docs".
        var changed = await providerVault.ChangedDirectoriesAsync();
        Assert.NotNull(changed);
        Assert.Contains("Docs", changed!);
        lock (notifications) Assert.Contains("Docs", notifications);

        // Long-name MoveCoreAsync succeeds and cleans up empty .c9s shell via RemoveUnfinishedAsync.
        var longName = new string('L', 200) + ".txt";
        await providerVault.WriteAsync(longName, new MemoryStream("long-body"u8.ToArray()));
        await providerVault.MoveAsync(longName, "short.txt");
        Assert.Contains(await providerVault.ListAsync(""), e => e.Name == "short.txt");
    }

    // ---------------------------------------------------------------- P-08

    [Fact]
    public void P08_Drop_sets_effects_synchronously_and_dispatches_transfer_asynchronously()
    {
        Directory.CreateDirectory(_root);
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "p08-vault"), "pw").Folder;
        var rawKey = VaultKeys.UnlockWithPassword(vaultFolder, "pw");
        var vault = new VaultProfile { Id = "p08-" + Guid.NewGuid().ToString("N")[..8], Name = "P08", EncryptedFolder = vaultFolder };
        var sampleFile = Path.Combine(_root, "drop-me.txt");
        File.WriteAllText(sampleFile, "payload");

        AppSettings.PathForTesting.Value = Path.Combine(_root, "p08-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        NativeUnlock.Unlock(vault, rawKey, remember: false);
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var transfersShown = 0;
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => transfersShown++,
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id) { Left = 80, Top = 80, Width = 800, Height = 500, ShowInTaskbar = false, ShowActivated = false };
                window.Show();
                try
                {
                    PumpUntil(() => window.FileSystemForTesting(vault.Id) is not null);
                    var data = new DataObject(DataFormats.FileDrop, new[] { sampleFile });
                    var ctor = typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)[0];
                    var args = (DragEventArgs)ctor.Invoke([data, DragDropKeyStates.None, DragDropEffects.Copy | DragDropEffects.Move, window.ListForTesting, new Point(10, 10)]);
                    args.RoutedEvent = DragDrop.DropEvent;
                    window.ListForTesting.RaiseEvent(args);

                    // OLE Drop returns Copy synchronously (never Move) and does NOT start transfer synchronously inside Drop.
                    Assert.Equal(DragDropEffects.Copy, args.Effects);
                    Assert.Equal(0, transfersShown);

                    // Next frame dispatches DropFilesAsync cleanly.
                    PumpUntil(() => transfersShown == 1);
                    Assert.Equal(1, transfersShown);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Lock(vault, forgetRemembered: true);
            NativeUnlock.ForgetSessionForTesting(vault);
            AppSettings.PathForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- Gate 2: Live Visible-HWND Verification

    [Fact]
    public void Gate2_LiveVisibleHwnd_FittedComboBox_opens_visible_popup_hittests_item_and_selects()
    {
        WindowPagesTests.OnSta(() =>
        {
            var box = new FittedComboBox { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(16) };
            box.Items.Add(new ComboBoxItem { Content = "日本語" });
            box.Items.Add(new ComboBoxItem { Content = "English" });
            box.Items.Add(new ComboBoxItem { Content = "Deutsch" });
            box.SelectedIndex = 0;
            CryptDriveWindow.GuardDropDown(box);

            var window = new Window
            {
                Width = 360,
                Height = 200,
                Left = 60,
                Top = 60,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = new StackPanel { Children = { box } }
            };
            window.Show();
            try
            {
                Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.True(window.IsVisible);
                window.UpdateLayout();
                PumpOnce();

                box.IsDropDownOpen = true;
                PumpUntil(() => box.IsDropDownOpen && box.Template.FindName("PART_Popup", box) is Popup { IsOpen: true });

                var popup = Assert.IsType<Popup>(box.Template.FindName("PART_Popup", box));
                Assert.True(popup.IsOpen);
                Assert.NotNull(popup.Child);

                var secondItem = Assert.IsType<ComboBoxItem>(box.Items[1]);
                PumpUntil(() => secondItem.ActualWidth > 0 && secondItem.ActualHeight > 0);
                var itemOrigin = secondItem.TransformToAncestor(popup.Child).Transform(new Point(secondItem.ActualWidth / 2, secondItem.ActualHeight / 2));
                var hit = VisualTreeHelper.HitTest(popup.Child, itemOrigin);
                Assert.NotNull(hit?.VisualHit);
                Assert.True(IsDescendantOf(hit!.VisualHit, secondItem), "HitTest inside visible popup did not hit ComboBoxItem.");

                box.SelectedIndex = 1;
                box.IsDropDownOpen = false;
                PumpOnce();
                Assert.Equal(1, box.SelectedIndex);
                Assert.False(popup.IsOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Gate2_LiveVisibleHwnd_VaultExplorerWindow_command_menus_and_locked_unlock_button_hittest_and_click()
    {
        Directory.CreateDirectory(_root);
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("live-" + Guid.NewGuid().ToString("N"));
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "live.token") };
        var seedFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "live-vault"), "pw").Folder;
        storage.WriteAllBytes(VaultKeys.MasterkeyFile, File.ReadAllBytes(Path.Combine(seedFolder, VaultKeys.MasterkeyFile)));
        storage.WriteAllBytes(VaultKeys.VaultConfigFile, File.ReadAllBytes(Path.Combine(seedFolder, VaultKeys.VaultConfigFile)));
        VaultStorage.Register(storage);

        var vault = new VaultProfile { Id = "live-" + Guid.NewGuid().ToString("N")[..8], Name = "LiveVault", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/LiveVault" };
        var key = VaultKeys.UnlockWithPassword(seedFolder, "pw");
        VaultKeys.Remember(vault.Id, key, vault.Name);
        NativeUnlock.Lock(vault, forgetRemembered: false);

        AppSettings.PathForTesting.Value = Path.Combine(_root, "live-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = "owner@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id)
                {
                    Left = 80,
                    Top = 80,
                    Width = 1040,
                    Height = 640,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();
                try
                {
                    Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                    Assert.True(window.IsVisible);
                    window.UpdateLayout();
                    PumpOnce();

                    // ② Command bar "並べ替え ▾" and "表示 ▾" open visible hit-testable ContextMenus.
                    var sortBtn = FindButtonByText(window, Loc.T("並べ替え"));
                    var viewBtn = FindButtonByText(window, Loc.T("表示"));
                    Assert.NotNull(sortBtn);
                    Assert.NotNull(viewBtn);

                    foreach (var btn in new[] { sortBtn!, viewBtn! })
                    {
                        btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        PumpUntil(() => window.OpenCommandMenuForTesting is { IsOpen: true, ActualWidth: > 0, ActualHeight: > 0 });
                        var menu = window.OpenCommandMenuForTesting!;
                        Assert.True(menu.IsOpen);
                        Assert.Equal(PlacementMode.Bottom, menu.Placement);
                        var firstMenuItem = menu.Items.OfType<MenuItem>().First();
                        PumpUntil(() => firstMenuItem.ActualWidth > 0 && firstMenuItem.ActualHeight > 0);
                        var pt = firstMenuItem.TransformToAncestor(menu).Transform(new Point(firstMenuItem.ActualWidth / 2, firstMenuItem.ActualHeight / 2));
                        var hit = VisualTreeHelper.HitTest(menu, pt);
                        Assert.NotNull(hit?.VisualHit);
                        Assert.True(IsDescendantOf(hit!.VisualHit, firstMenuItem), $"HitTest inside {btn.ToolTip} ContextMenu missed MenuItem.");
                        menu.IsOpen = false;
                        PumpOnce();
                    }

                    // ③ Loading (non-interactive) -> Locked tab transition: _noticeScroller.IsHitTestVisible == true,
                    // [解錠する] hits via VisualTreeHelper.HitTest on live visible HWND, and Click fires unlock!
                    window.PaneForTesting.Loading = true;
                    window.PaneForTesting.Problem = null;
                    window.RenderAllForTesting();
                    window.UpdateLayout();
                    Assert.False(window.NoticeScrollerForTesting.IsHitTestVisible);

                    window.PaneForTesting.Loading = false;
                    window.PaneForTesting.Problem = Loc.T("保管庫はロックされています");
                    window.RenderAllForTesting();
                    window.UpdateLayout();
                    PumpOnce();

                    Assert.True(window.NoticeScrollerForTesting.IsHitTestVisible);
                    var unlockBtn = FindByAutomationId<Button>(window.NoticeBorderForTesting, "ExplorerUnlockButton");
                    Assert.NotNull(unlockBtn);
                    PumpUntil(() => unlockBtn!.ActualWidth > 0 && unlockBtn.ActualHeight > 0);

                    var unlockCenter = unlockBtn!.TransformToAncestor(window).Transform(new Point(unlockBtn.ActualWidth / 2, unlockBtn.ActualHeight / 2));
                    var unlockHit = VisualTreeHelper.HitTest(window, unlockCenter);
                    Assert.NotNull(unlockHit?.VisualHit);
                    Assert.True(IsDescendantOf(unlockHit!.VisualHit, unlockBtn), "VisualTreeHelper.HitTest on live HWND missed ExplorerUnlockButton.");

                    var clicked = false;
                    unlockBtn.Click += (_, _) => clicked = true;
                    unlockBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpUntil(() => clicked && NativeUnlock.HasKeyInMemory(vault.Id));
                    Assert.True(clicked);
                    Assert.True(NativeUnlock.HasKeyInMemory(vault.Id));
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Forget(vault);
            NativeUnlock.ForgetSessionForTesting(vault);
            GoogleAccount.SignedInForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
        }
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (var cur = node; cur is not null; cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static Button? FindButtonByText(DependencyObject root, string text)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button btn && btn.Visibility == Visibility.Visible && ContainsText(btn, text)) return btn;
            if (FindButtonByText(child, text) is { } found) return found;
        }
        return null;
    }

    private static bool ContainsText(DependencyObject root, string text)
    {
        if (root is TextBlock tb && tb.Text == text) return true;
        if (root is ContentControl cc && cc.Content is string s && s == text) return true;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            if (ContainsText(VisualTreeHelper.GetChild(root, i), text)) return true;
        return false;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
}

// ============================================================================
// Consolidated from: Gate4AuditFixesTests.cs (20 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Gate 4 regression tests covering accepted minimal fixes from the 4 Gate 3 blind audits
/// (Neon P1-1..P1-5/P2-1..P2-2, Fable P1-2/P2-3/P2-5/P2-6, Opus F1..F5, Sol P1-01..P1-06/P2-01..P2-10).
/// </summary>
public sealed class Gate4AuditFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDrive-Gate4-" + Guid.NewGuid().ToString("N")[..8]);

    private (NativeVault Vault, NativeVaultFileSystem Fs, LocalVaultStorage Storage) MakeLocalVault(string name)
    {
        var dir = Path.Combine(_root, name);
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var storage = new LocalVaultStorage(created.Folder);
        var vault = new NativeVault(storage, key);
        var fs = new NativeVaultFileSystem("v-" + name, name, vault);
        return (vault, fs, storage);
    }

    private static async Task<TransferJob> RunOnQueueAsync(Func<TransferQueue, TransferJob> start)
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => start(queue));
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(15));
            return job;
        }
        finally
        {
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Normal);
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static string ReadAll(NativeVault vault, string path)
    {
        using var ms = new MemoryStream();
        vault.ReadAsync(path, ms).GetAwaiter().GetResult();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // ---------------------------------------------------------------- Opus F2: SessionEnding with production SyncContext

    private sealed class TrackedOwned : IAsyncDisposable
    {
        public bool Disposed;
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Disposed = true;
        }
    }

    [Fact]
    public void OpusF2_StopAllForSessionEnding_with_DispatcherSynchronizationContext_completes_under_1s()
    {
        WindowPagesTests.OnSta(() =>
        {
            var prev = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var started = new TaskCompletionSource();
                var owned = new TrackedOwned();
                var job = queue.Enqueue(new TransferJob("session-ending-test", "", async (_, token) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }, "v") { Owned = owned });
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
                sw.Stop();

                Assert.True(job.WorkStopped.IsCompleted);
                Assert.True(owned.Disposed);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected <1s, took {sw.Elapsed}");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prev);
            }
        });
    }

    // ---------------------------------------------------------------- Opus F3 + Sol P2-07 + Fable P2-6: SyncState

    [Fact]
    public void OpusF3_SyncState_treats_CryptographicException_as_transient_and_recovers_when_readable()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "transient-dpapi.sync");
        using (var seed = new SyncState(file, "v-f3"))
            seed.SetBaseline("existing.txt", new SyncBaseline("v-f3", "o1", "r1", "AA", 1, "id-1"));
        var originalBytes = File.ReadAllBytes(file);

        // Simulate a transient DPAPI failure (NTE_BAD_KEY_STATE 0x8009000B, not a corrupt/truncated payload).
        SyncState.ReadDiskForTesting.Value = (_, _) => throw new System.Security.Cryptography.CryptographicException("Key not valid for use in specified state.") { HResult = unchecked((int)0x8009000B) };
        try
        {
            using var state = new SyncState(file, "v-f3");
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("added.txt", new SyncBaseline("v-f3", "o2", "r2", "BB", 2, "id-2"));
            Assert.Equal(originalBytes, File.ReadAllBytes(file)); // Untouched while unreadable
            Assert.True(state.PendingCount > 0); // Queued as transient overlay, NOT discarded as permanently corrupt

            // DPAPI key becomes available again.
            SyncState.ReadDiskForTesting.Value = null;

            state.Flush();
            Assert.Equal(RecordRead.Read, state.State);
            Assert.Equal(0, state.PendingCount);
            Assert.Equal("AA", state.GetBaseline("existing.txt")?.PlainSha256);
            Assert.Equal("BB", state.GetBaseline("added.txt")?.PlainSha256);
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
        }
    }

    [Fact]
    public void SolP207_SyncState_replays_ForgetBaselines_before_Move_in_order()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "ordered-ops.sync");
        using (var initial = new SyncState(file, "v-ord"))
            initial.SetBaseline("A/doc.txt", new SyncBaseline("v-ord", "o1", "r1", "AA", 1, "id-a"));

        SyncState state;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            state = new SyncState(file, "v-ord");
            Assert.Equal(RecordRead.Unread, state.State);
            state.ForgetBaselines("A");
            state.Move("A", "B");
        }
        using (state)
        {
            state.Flush();
            Assert.Equal(RecordRead.Read, state.State);
            Assert.Null(state.GetBaseline("A/doc.txt"));
            Assert.Null(state.GetBaseline("B/doc.txt"));
        }
        using var reloaded = new SyncState(file, "v-ord");
        Assert.Null(reloaded.GetBaseline("B/doc.txt"));
    }

    [Fact]
    public async Task FableP26_SyncState_rearms_timer_after_failed_debounced_save()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "retry-save.sync");
        using (var initial = new SyncState(file, "v-retry"))
            initial.SetBaseline("old.txt", new SyncBaseline("v-retry", "o1", "r1", "AA", 1, "id-1"));

        var previousRetry = SyncState.RetryEvery;
        SyncState.RetryEvery = TimeSpan.FromMilliseconds(150);
        try
        {
            using var state = new SyncState(file, "v-retry", TimeSpan.FromMilliseconds(50));
            // Hold the file without delete sharing so DurableFile's 5 swap attempts fail while the debounce timer fires.
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                state.SetBaseline("new.txt", new SyncBaseline("v-retry", "o2", "r2", "BB", 2, "id-2"));
                // Wait long enough for the 50ms debounce + 5 retries (~1.5s max) to fail while held.
                await Task.Delay(TimeSpan.FromMilliseconds(1800));
            }
            // Now released: do NOT call Flush() or mutate again — the re-armed retry timer MUST persist "new.txt".
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            var persisted = false;
            while (DateTime.UtcNow < deadline)
            {
                using var probe = new SyncState(file, "v-retry");
                if (probe.GetBaseline("new.txt")?.PlainSha256 == "BB") { persisted = true; break; }
                await Task.Delay(100);
            }
            Assert.True(persisted, "Expected SyncState retry timer to re-arm and persist after transient save failure.");
        }
        finally
        {
            SyncState.RetryEvery = previousRetry;
        }
    }

    // ---------------------------------------------------------------- Fable P1-2: Drive PATCH pre-commit check

    [Fact]
    public async Task FableP12_DriveVaultStorage_PATCH_precommit_check_detects_concurrent_remote_edit()
    {
        using var drive = new MemoryDrive();
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "changes-f12.txt")
        };

        await storage.WriteAllBytesAsync("doc.c9r", "v1-bytes"u8.ToArray());
        var initial = await storage.FindAsync("doc.c9r");
        Assert.NotNull(initial);
        var id = initial!.ObjectId!;

        // Overwrite starts, streams bytes, and another PC commits v2 on Drive right before PATCH commits.
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.WriteAsync("doc.c9r", 10, null, async stream =>
            {
                await stream.WriteAsync("pc-a-stale"u8.ToArray());
                drive.Overwrite(id, "pc-b-winner!"u8.ToArray());
            }, CancellationToken.None));

        // PC B's content MUST still be intact on Drive!
        Assert.Equal("pc-b-winner!"u8.ToArray(), drive.Items[id].Content);

        // And via MutateAsync with expected target, returns Conflict outcome cleanly.
        var fresh = await storage.FindAsync("doc.c9r");
        Assert.NotNull(fresh);
        var res = await storage.MutateAsync(
            StorageTarget.Of("doc.c9r", fresh!),
            new StorageMutation.Write(10, null, async stream =>
            {
                await stream.WriteAsync("pc-a-again"u8.ToArray());
                drive.Overwrite(id, "pc-b-second"u8.ToArray());
            }),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, res.Outcome);
        Assert.Equal("pc-b-second"u8.ToArray(), drive.Items[id].Content);
    }

    // ---------------------------------------------------------------- Fable P2-5 / Sol P2-10: ByHandleFileInformation 52-byte layout

    [Fact]
    public void FableP25_ByHandleFileInformation_is_52_bytes_with_LastWriteTime_at_offset_20()
    {
        Assert.Equal(52, Marshal.SizeOf<FileHandles.ByHandleFileInformation>());
        Assert.Equal((nint)4, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.CreationTime)));
        Assert.Equal((nint)12, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.LastAccessTime)));
        Assert.Equal((nint)20, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.LastWriteTime)));
        Assert.Equal((nint)28, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.VolumeSerialNumber)));
    }

    // ---------------------------------------------------------------- Neon P1-1 + Sol P1-01: MergeVaultFolderAsync given set

    [Fact]
    public async Task NeonP11_MergeVaultFolderAsync_protects_numbered_and_case_variant_siblings()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p11");
        using var _ = vault;

        // Repro A: Dest/Docs/backup is a FILE; Src/Docs has DIR backup/a.txt ("v1") and DIR backup (2)/a.txt ("v2").
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Docs");
        await vault.WriteAsync("Dest/Docs/backup", new MemoryStream("existing-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src");
        await vault.CreateDirectoryAsync("Src/Docs");
        await vault.CreateDirectoryAsync("Src/Docs/backup");
        await vault.WriteAsync("Src/Docs/backup/a.txt", new MemoryStream("v1"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src/Docs/backup (2)");
        await vault.WriteAsync("Src/Docs/backup (2)/a.txt", new MemoryStream("v2"u8.ToArray()));

        var destDocsKey = await fs.DirectoryKeyAsync("Dest/Docs");
        var movedAll = await VaultExplorerWindow.MergeVaultFolderAsync(
            fs, fs.FsId, "Src/Docs", "Dest/Docs", destDocsKey, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        Assert.True(movedAll);
        Assert.Equal("existing-file", ReadAll(vault, "Dest/Docs/backup"));
        // Both folders and both a.txt versions must survive without clobbering each other.
        var children = (await vault.ListAsync("Dest/Docs")).Where(e => e.IsDirectory).Select(e => ReadAll(vault, e.Path + "/a.txt")).OrderBy(x => x).ToList();
        Assert.Equal(["v1", "v2"], children);

        // Repro B: Case-variant siblings Report.txt ("upper") and report.txt ("lower") merged with Overwrite over existing Dest2/report.txt.
        await vault.CreateDirectoryAsync("Dest2");
        await vault.WriteAsync("Dest2/report.txt", new MemoryStream("old"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src2");
        await vault.WriteAsync("Src2/Report.txt", new MemoryStream("upper"u8.ToArray()));
        await vault.WriteAsync("Src2/report.txt", new MemoryStream("lower"u8.ToArray()));

        var dest2Key = await fs.DirectoryKeyAsync("Dest2");
        await VaultExplorerWindow.MergeVaultFolderAsync(
            fs, fs.FsId, "Src2", "Dest2", dest2Key, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        var dest2Files = (await vault.ListAsync("Dest2")).Select(e => ReadAll(vault, e.Path)).OrderBy(x => x).ToList();
        Assert.Equal(["lower", "upper"], dest2Files);
    }

    // ---------------------------------------------------------------- Neon P1-2: TransferQueue subfolder given set

    [Fact]
    public async Task NeonP12_TransferQueue_Upload_protects_subfolder_siblings_from_overwrite_and_cut_loss()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p12");
        using var _ = vault;
        await vault.CreateDirectoryAsync("Docs");
        await vault.WriteAsync("Docs/backup", new MemoryStream("vault-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("Docs/v1.0.bak");

        // Local Docs has BOTH folder mismatch + numbered sibling AND file mismatch + numbered sibling!
        var localDocs = Path.Combine(_root, "local-p12", "Docs");
        Directory.CreateDirectory(Path.Combine(localDocs, "backup"));
        Directory.CreateDirectory(Path.Combine(localDocs, "backup (2)"));
        File.WriteAllText(Path.Combine(localDocs, "backup", "a.txt"), "dir-v1");
        File.WriteAllText(Path.Combine(localDocs, "backup (2)", "a.txt"), "dir-v2");
        File.WriteAllText(Path.Combine(localDocs, "v1.0.bak"), "file-v1");
        File.WriteAllText(Path.Combine(localDocs, "v1.0 (2).bak"), "file-v2");

        var job = await RunOnQueueAsync(queue => queue.Upload(fs, [new LocalTransferSource(localDocs)], "",
            ExistingFilePolicy.Overwrite, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: true));
        Assert.Equal(TransferState.Completed, job.State);

        // Existing vault file & folder stay intact.
        Assert.Equal("vault-file", ReadAll(vault, "Docs/backup"));
        Assert.True((await vault.FindAsync("Docs/v1.0.bak"))?.IsDirectory);

        // Both uploaded directories' a.txt survived in distinct folders.
        var dirContents = (await vault.ListAsync("Docs"))
            .Where(e => e.IsDirectory && e.Name.StartsWith("backup", StringComparison.OrdinalIgnoreCase))
            .Select(e => ReadAll(vault, e.Path + "/a.txt"))
            .OrderBy(x => x)
            .ToList();
        Assert.Equal(["dir-v1", "dir-v2"], dirContents);

        // Both uploaded files survived without clobbering each other.
        var fileContents = (await vault.ListAsync("Docs"))
            .Where(e => !e.IsDirectory && e.Name.StartsWith("v1.0", StringComparison.OrdinalIgnoreCase))
            .Select(e => ReadAll(vault, e.Path))
            .OrderBy(x => x)
            .ToList();
        Assert.Equal(["file-v1", "file-v2"], fileContents);
    }

    // ---------------------------------------------------------------- Neon P1-3 + Sol P1-06: Contract A on merge & copy

    [Fact]
    public async Task NeonP13_SolP106_FolderMerge_and_RecursiveCopy_enforce_ContractA_DirectoryKey()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p13");
        using var _ = vault;

        await vault.CreateDirectoryAsync("Src");
        await vault.CreateDirectoryAsync("Src/Box");
        await vault.WriteAsync("Src/Box/item.txt", new MemoryStream("hello"u8.ToArray()));
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Box");

        var originalDestKey = await fs.DirectoryKeyAsync("Dest");
        // Another PC replaces Dest with a brand-new folder also containing Box.
        await vault.MoveAsync("Dest", "Dest-old");
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Box");

        await Assert.ThrowsAsync<DirectoryReplacedException>(() =>
            VaultExplorerWindow.ResolveVerifiedMergeTargetAsync(fs, "Dest", originalDestKey, "Dest/Box", CancellationToken.None));
        // Nothing written into replacement Dest/Box!
        Assert.Empty(await vault.ListAsync("Dest/Box"));

        // Direct stale expectedIntoKey into MergeVaultFolderAsync also throws DirectoryReplacedException.
        var oldBoxKey = await fs.DirectoryKeyAsync("Dest-old/Box");
        await Assert.ThrowsAsync<DirectoryReplacedException>(() =>
            VaultExplorerWindow.MergeVaultFolderAsync(fs, fs.FsId, "Src/Box", "Dest/Box", oldBoxKey, move: false, ExistingFilePolicy.Overwrite, null, CancellationToken.None));
        Assert.Empty(await vault.ListAsync("Dest/Box"));
    }

    // ---------------------------------------------------------------- Sol P1-02: Empty-only directory delete on merge

    private sealed class LateArrivalFs(NativeVaultFileSystem inner, Func<Task> onBeforeEmptyDelete) : IVaultFileSystem
    {
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken ct = default) => inner.ListAsync(folder, ct);
        public Task<(IReadOnlyList<VaultFsItem>? Items, DirectoryKey? Key)> ListVerifiedAsync(string folder, DirectoryKey? expected, CancellationToken ct = default) => inner.ListVerifiedAsync(folder, expected, ct);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task CreateFolderAsync(string path, CancellationToken ct = default) => inner.CreateFolderAsync(path, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task MoveAsync(string from, string to, CancellationToken ct = default) => inner.MoveAsync(from, to, ct);
        public Task MoveAsync(string from, string to, DirectoryKey? into, CancellationToken ct) => inner.MoveAsync(from, to, into, ct);
        public Task CopyAsync(string from, string to, CancellationToken ct = default) => inner.CopyAsync(from, to, ct);
        public Task CopyAsync(string from, string to, DirectoryKey? into, CancellationToken ct) => inner.CopyAsync(from, to, into, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken ct = default, Action<long>? progress = null) => inner.WriteAsync(path, source, ct, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken ct = default) => inner.DirectoryKeyAsync(folder, ct);
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken ct = default)
        {
            await onBeforeEmptyDelete();
            return await inner.DeleteEmptyDirectoryAsync(path, expectedKey, ct);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SolP102_MergeVaultFolderAsync_retains_source_folder_when_late_child_arrives()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p102");
        using var _ = vault;

        await vault.CreateDirectoryAsync("Source");
        await vault.CreateDirectoryAsync("Source/Pack");
        await vault.WriteAsync("Source/Pack/first.txt", new MemoryStream("first"u8.ToArray()));
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Pack");

        var lateArrived = false;
        var wrapped = new LateArrivalFs(fs, async () =>
        {
            if (!lateArrived)
            {
                lateArrived = true;
                await vault.WriteAsync("Source/Pack/late.txt", new MemoryStream("late-data"u8.ToArray()));
            }
        });

        var destPackKey = await fs.DirectoryKeyAsync("Dest/Pack");
        var movedAll = await VaultExplorerWindow.MergeVaultFolderAsync(
            wrapped, fs.FsId, "Source/Pack", "Dest/Pack", destPackKey, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        Assert.False(movedAll);
        Assert.Equal("first", ReadAll(vault, "Dest/Pack/first.txt"));
        // The late-arriving file MUST NOT be recursively deleted with Source/Pack!
        Assert.Equal("late-data", ReadAll(vault, "Source/Pack/late.txt"));
    }

    // ---------------------------------------------------------------- Sol P1-03 + P1-04: ReplaceAsync guards

    [Fact]
    public async Task SolP103_P104_ReplaceAsync_rejects_directory_type_change_and_retains_edited_aside()
    {
        var (vault, _, _) = MakeLocalVault("sol-p103");
        using var _ = vault;

        // P1-03: Destination became a populated directory -> ReplaceAsync rejects with StorageConflictException and preserves it.
        await vault.CreateDirectoryAsync("From");
        await vault.WriteAsync("From/notes", new MemoryStream("src-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("To");
        await vault.CreateDirectoryAsync("To/notes");
        await vault.WriteAsync("To/notes/keep.txt", new MemoryStream("precious"u8.ToArray()));

        await Assert.ThrowsAsync<StorageConflictException>(() =>
            vault.ReplaceAsync("From/notes", "To/notes", move: true, expectedVersion: "v1"));
        Assert.Equal("precious", ReadAll(vault, "To/notes/keep.txt"));
        Assert.Equal("src-file", ReadAll(vault, "From/notes"));

        // P1-03 reverse: Source became a directory -> ReplaceAsync rejects and rolls back Step 1!
        await vault.CreateDirectoryAsync("FromDir");
        await vault.WriteAsync("FromDir/child.txt", new MemoryStream("c"u8.ToArray()));
        await vault.WriteAsync("To/target.txt", new MemoryStream("original-target"u8.ToArray()));
        var targetEntry = await vault.FindAsync("To/target.txt");
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            vault.ReplaceAsync("FromDir", "To/target.txt", move: true, expectedVersion: targetEntry!.Version));
        Assert.Equal("original-target", ReadAll(vault, "To/target.txt"));
        Assert.Equal("c", ReadAll(vault, "FromDir/child.txt"));
    }

    private sealed class EditAsideMidSwapStorage(IVaultStorage inner, Func<string, Task> afterAsideMove) : IVaultStorage
    {
        private bool _edited;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct)
        {
            var result = await inner.MutateAsync(expected, change, ct);
            if (!_edited && change is StorageMutation.Move move && result.Applied)
            {
                _edited = true;
                await afterAsideMove(move.NewPath);
            }
            return result;
        }
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task SolP104_ReplaceAsync_retains_aside_file_if_edited_concurrently_before_step3_delete()
    {
        var dir = Path.Combine(_root, "sol-p104");
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var inner = new LocalVaultStorage(created.Folder);
        NativeVault? vault = null;
        var wrapped = new EditAsideMidSwapStorage(inner, async _ =>
        {
            // Another client discovers the visible .cryptdrive-replaced-* aside file and edits it mid-swap.
            var aside = (await vault!.ListAsync("")).Single(e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
            await vault.WriteAsync(aside.Path, new MemoryStream("edited-aside-content"u8.ToArray()));
        });
        using (vault = new NativeVault(wrapped, key))
        {
            await vault.WriteAsync("old.txt", new MemoryStream("old-v1"u8.ToArray()));
            await vault.WriteAsync("new.txt", new MemoryStream("new-v2"u8.ToArray()));
            var oldEntry = await vault.FindAsync("old.txt");

            await vault.ReplaceAsync("new.txt", "old.txt", move: true, expectedVersion: oldEntry!.Version);

            Assert.Equal("new-v2", ReadAll(vault, "old.txt"));
            var asideKept = (await vault.ListAsync("")).SingleOrDefault(e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
            Assert.NotNull(asideKept);
            Assert.Equal("edited-aside-content", ReadAll(vault, asideKept!.Path));
        }
    }

    // ---------------------------------------------------------------- Sol P1-05: Create-only Skip / KeepBoth

    private sealed class ConcurrentArrivalFs(NativeVaultFileSystem inner, Func<string, Task> beforeFirstWrite) : IVaultFileSystem
    {
        private bool _injected;
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken ct = default) => inner.ListAsync(folder, ct);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task CreateFolderAsync(string path, CancellationToken ct = default) => inner.CreateFolderAsync(path, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task MoveAsync(string from, string to, CancellationToken ct = default) => inner.MoveAsync(from, to, ct);
        public Task CopyAsync(string from, string to, CancellationToken ct = default) => inner.CopyAsync(from, to, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken ct = default, Action<long>? progress = null) => inner.WriteAsync(path, source, ct, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken ct = default) => inner.DirectoryKeyAsync(folder, ct);
        public Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? parent, CancellationToken ct) => inner.CreateFolderInAsync(path, parent, ct);
        public Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken ct = default, Action<long>? progress = null) =>
            inner.WriteConfirmedAsync(path, source, into, ct, progress);
        public async Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken ct = default, Action<long>? progress = null)
        {
            if (!_injected)
            {
                _injected = true;
                await beforeFirstWrite(path);
            }
            return await inner.WriteConfirmedCreateOnlyAsync(path, source, into, ct, progress);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SolP105_TransferQueue_Skip_and_KeepBoth_never_overwrite_concurrent_remote_file()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p105");
        using var _ = vault;
        // Case 1: Skip + cut — remote new.txt arrives after listing; must NOT overwrite remote, and local cut file stays!
        var localSkip = Path.Combine(_root, "p105-skip", "new.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(localSkip)!);
        File.WriteAllText(localSkip, "local-skip");
        var fsSkip = new ConcurrentArrivalFs(fs, async path =>
            await vault.WriteAsync(path, new MemoryStream("remote-first"u8.ToArray())));

        var jobSkip = await RunOnQueueAsync(queue => queue.Upload(fsSkip, [new LocalTransferSource(localSkip)], "",
            ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: true));
        Assert.Equal(TransferState.Completed, jobSkip.State);
        Assert.Equal("remote-first", ReadAll(vault, "new.txt"));
        Assert.True(File.Exists(localSkip), "Skipped cut source must stay on disk");

        // Case 2: KeepBoth — remote arrived.txt arrives after listing; must NOT overwrite remote and lands as arrived (2).txt!
        var localKeep = Path.Combine(_root, "p105-keep", "arrived.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(localKeep)!);
        File.WriteAllText(localKeep, "local-keep");
        var fsKeep = new ConcurrentArrivalFs(fs, async path =>
            await vault.WriteAsync(path, new MemoryStream("remote-arrived"u8.ToArray())));

        var jobKeep = await RunOnQueueAsync(queue => queue.Upload(fsKeep, [new LocalTransferSource(localKeep)], "",
            ExistingFilePolicy.KeepBoth, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: false));
        Assert.Equal(TransferState.Completed, jobKeep.State);
        Assert.Equal("remote-arrived", ReadAll(vault, "arrived.txt"));
        Assert.Equal("local-keep", ReadAll(vault, "arrived (2).txt"));
    }

    // ---------------------------------------------------------------- Sol P2-04, P2-06, P2-09 & P3

    [Fact]
    public void SolP204_FreeSyncFolder_skips_path_occupied_by_existing_file()
    {
        Directory.CreateDirectory(_root);
        var previousParent = VaultCatalog.DefaultSyncParent;
        var fileAtRoot = Path.Combine(_root, "Reports");
        File.WriteAllText(fileAtRoot, "ordinary-file");
        var oldSub = Path.Combine(_root, "OldVault");
        Directory.CreateDirectory(oldSub);

        var allocated = VaultCatalog.RenamedSyncFolder(oldSub, "Reports", []);
        Assert.Equal(Path.Combine(_root, "Reports (2)"), allocated);
    }

    [Fact]
    public async Task SolP206_EnsureDirectoryInAsync_reuses_live_directory_in_early_occupied_branch()
    {
        var (vault, _, _) = MakeLocalVault("sol-p206");
        using var _ = vault;
        await vault.CreateDirectoryAsync("Shared");
        var existingId = await vault.DirectoryIdAsync("Shared");
        Assert.NotNull(existingId);

        var reusedId = await vault.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
        Assert.Equal(existingId, reusedId);
    }

    [Fact]
    public async Task SolP209_TransferQueue_Upload_keeps_empty_cut_folder_when_provenOutside_is_false()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p209");
        using var _ = vault;
        var emptyDir = Path.Combine(_root, "p209-empty-cut");
        Directory.CreateDirectory(emptyDir);

        var job = await RunOnQueueAsync(queue => queue.Upload(fs, [new LocalTransferSource(emptyDir, requireReceipt: false)], "",
            ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            deleteSources: true, provenOutside: false));

        Assert.Equal(TransferState.Completed, job.State);
        Assert.True(Directory.Exists(emptyDir), "Empty cut folder must stay when provenOutside is false");
        Assert.True(job.KeptSources >= 1);
    }

    // ---------------------------------------------------------------- Gate 5: Final Surgical Seal

    private sealed class RefusingPlaceholders : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => CloudFilesProvider.LocalEvidenceOf(path);
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => false;
    }

    private sealed class TrackingBackend(IVaultBackend inner) : IVaultBackend
    {
        public readonly List<string> Puts = [];
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) { Puts.Add(vaultPath); await inner.PutFileAsync(vaultPath, plaintext, ct); }
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) { Puts.Add(vaultPath); return inner.PutVersionAsync(vaultPath, plaintext, expected, ct); }
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => inner.CurrentFileAsync(vaultPath, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Gate5_Unread_SyncState_defers_without_overwriting_or_spamming_conflict_copies()
    {
        var (vault, _, _) = MakeLocalVault("g5-unread");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "g5-unread-sync")).FullName;
        var syncFile = Path.Combine(_root, "g5-unread.sync");
        File.WriteAllBytes(syncFile, RandomNumberGenerator.GetBytes(256)); // DPAPI ERROR_INVALID_DATA -> Unread

        await vault.WriteAsync("plan.txt", new MemoryStream("the other PC's plan"u8.ToArray()));
        await using var backend = new TrackingBackend(new NativeVaultBackend(vault));
        await backend.ListChildrenAsync("");
        using var provider = new CloudFilesProvider(folder, backend)
        {
            VaultId = "v-g5-unread", BaselineFile = syncFile, Placeholders = new RefusingPlaceholders()
        };
        var local = Path.Combine(folder, "plan.txt");
        File.WriteAllText(local, "this PC's plan");

        await provider.UploadWhenReadyAsync(local);
        await provider.UploadWhenReadyAsync(local);
        await provider.UploadWhenReadyAsync(local);

        Assert.Equal(RecordRead.Unread, provider.SyncState.State);
        Assert.False(provider.SyncState.TryGetCopy("plan.txt", out _));
        Assert.Empty(backend.Puts);
        Assert.Equal("this PC's plan", File.ReadAllText(local));
        using var remote = new MemoryStream();
        await vault.ReadAsync("plan.txt", remote);
        Assert.Equal("the other PC's plan", System.Text.Encoding.UTF8.GetString(remote.ToArray()));
    }

    [Fact]
    public void Gate5_SyncState_treats_corrupt_DPAPI_payload_and_empty_file_as_permanently_corrupt()
    {
        Directory.CreateDirectory(_root);
        // 1) Corrupt DPAPI blob (flipped byte -> ERROR_INVALID_DATA 0x0000000D) -> permanent fail-closed, PendingCount == 0.
        var tampered = Path.Combine(_root, "g5-tampered.sync");
        using (var seed = new SyncState(tampered, "v-g5"))
            seed.SetBaseline("a.txt", new SyncBaseline("v-g5", "o1", "r1", "AA", 1, "id-1"));
        var bytes = File.ReadAllBytes(tampered);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);

        using (var state = new SyncState(tampered, "v-g5", TimeSpan.FromMilliseconds(50)))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("b.txt", new SyncBaseline("v-g5", "o2", "r2", "BB", 2, "id-2"));
            state.ForgetBaselines("a.txt");
            state.Move("b.txt", "c.txt");
            Assert.Equal(0, state.PendingCount);
            Assert.Equal(bytes, File.ReadAllBytes(tampered));
        }

        // 2) Empty 0-byte .sync file -> permanent fail-closed, PendingCount == 0.
        var empty = Path.Combine(_root, "g5-empty.sync");
        File.WriteAllBytes(empty, []);
        using (var state = new SyncState(empty, "v-g5"))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("x.txt", new SyncBaseline("v-g5", "o3", "r3", "CC", 3, "id-3"));
            Assert.Equal(0, state.PendingCount);
            Assert.Empty(File.ReadAllBytes(empty));
        }
    }

    [Fact]
    public async Task Gate5_NativeVaultBackend_CurrentFileAsync_resolves_case_via_AsLastListed()
    {
        var (vault, _, _) = MakeLocalVault("g5-case");
        await vault.WriteAsync("Foo.txt", new MemoryStream("remote-v2"u8.ToArray()));
        await using var backend = new NativeVaultBackend(vault);
        await backend.ListChildrenAsync("");

        var found = await backend.CurrentFileAsync("foo.txt");
        Assert.NotNull(found);
        Assert.Equal("Foo.txt", found!.Path);

        Assert.True(await backend.CopyAsync("foo.txt", "FooCopy.txt"));
        Assert.Equal("remote-v2", ReadAll(vault, "FooCopy.txt"));
    }

    private sealed class FailPostMoveFindStorage(IVaultStorage inner) : IVaultStorage
    {
        private readonly HashSet<string> _movedTargets = new(StringComparer.Ordinal);
        public bool InjectFailure = true;
        public int PostMoveFindCalls;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default)
        {
            if (InjectFailure && _movedTargets.Remove(path))
            {
                PostMoveFindCalls++;
                throw new IOException("Transient read hiccup after move");
            }
            return inner.FindAsync(path, ct);
        }
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public async Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default)
        {
            await inner.MoveAsync(oldPath, newPath, ct);
            _movedTargets.Add(newPath);
        }
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task Gate5_MoveAsync_and_ReplaceAsync_succeed_when_post_move_FindAsync_throws_transiently()
    {
        var dir = Path.Combine(_root, "g5-move");
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var storage = new FailPostMoveFindStorage(new LocalVaultStorage(created.Folder));
        using var vault = new NativeVault(storage, key);

        await vault.WriteAsync("a.txt", new MemoryStream("alpha"u8.ToArray()));
        await vault.MoveAsync("a.txt", "b.txt");
        Assert.Equal(0, storage.PostMoveFindCalls); // Normal MoveAsync does not even query post-move FindAsync.

        await vault.WriteAsync("src.txt", new MemoryStream("new-body"u8.ToArray()));
        await vault.WriteAsync("dst.txt", new MemoryStream("old-body"u8.ToArray()));
        // Step 1 MoveReturningEntryAsync tolerates post-move FindAsync IOException so ReplaceAsync finishes cleanly.
        await vault.ReplaceAsync("src.txt", "dst.txt", move: true);
        Assert.Equal(1, storage.PostMoveFindCalls);
        storage.InjectFailure = false;
        Assert.Equal("new-body", ReadAll(vault, "dst.txt"));
        Assert.DoesNotContain(await vault.ListAsync(""), e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
}

// ============================================================================
// Consolidated from: Gate6SeamFixesTests.cs (45 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Gate 6 regression tests covering frontend-backend seam fixes (A-P1-1, A-P2-2, B-P2-1, B-P2-2, C-02, C-04, C-07).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Gate6SeamFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "gate6-" + Guid.NewGuid().ToString("N")[..8]);

    public Gate6SeamFixesTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.TokenFileForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static void WriteClient(string path, string id) =>
        File.WriteAllText(path, $$$"""{"installed":{"client_id":"{{{id}}}","client_secret":"secret-of-{{{id}}}","project_id":"test"}}""");

    // ---------------------------------------------------------------- A-P1-1: Same-account re-sign-in preserves generation

    [Fact]
    public async Task A_P1_1_Same_account_re_signin_and_reload_preserve_generation_while_demotion_and_client_change_advance_it()
    {
        var accountsFolder = Path.Combine(_root, "google-accounts");
        var clientFile = Path.Combine(_root, "google-client.json");
        WriteClient(clientFile, "client-1");
        GoogleAuth.ClientFileForTesting.Value = clientFile;

        var registry = new GoogleAccountRegistry(accountsFolder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var first = await registry.CommitSignInAsync(new GoogleSignInRequest(),
            new GoogleSignInCandidate("a@example.com", "sub-a", "client-1", "access-1", "refresh-1", 3600), CancellationToken.None);
        var session = first.Session;
        var initialGen = session.Generation;
        var admission = session.CaptureAdmission();

        // 1. In-process re-sign-in of the same active principal & client rotates tokens WITHOUT advancing generation.
        var again = await registry.CommitSignInAsync(new GoogleSignInRequest(),
            new GoogleSignInCandidate("a@example.com", "sub-a", "client-1", "access-2", "refresh-2", 3600), CancellationToken.None);
        Assert.Same(session, again.Session);
        Assert.Equal(GoogleSignInOutcome.AlreadySignedIn, again.Outcome);
        Assert.Equal(initialGen, session.Generation);
        Assert.False(admission.Ended.IsCancellationRequested);
        Assert.Equal("access-2", session.AccessTokenForTesting);

        // 2. Cross-process reload (e.g. CLI `cryptdrive sign-in` + `reload`) for the same active principal & client also preserves generation.
        var disk = GoogleAccountStore.Read(accountsFolder, session.Key).Record!;
        GoogleAccountStore.Write(accountsFolder, disk with { RefreshToken = "refresh-3" }, expectedRev: disk.Rev, replaceUnread: false);
        registry.Reload();
        Assert.Equal(initialGen, session.Generation);
        Assert.False(admission.Ended.IsCancellationRequested);
        Assert.Null(session.AccessTokenForTesting);

        // 3. Changing client id still advances generation (NeedsReauth / ClientChanged).
        WriteClient(clientFile, "client-2");
        registry.Reload();
        Assert.Equal(GoogleAccountState.NeedsReauth, session.State);
        Assert.True(session.Generation > initialGen);
        Assert.True(admission.Ended.IsCancellationRequested);
        var demotedGen = session.Generation;

        // 4. Restoring from NeedsReauth to Active still advances generation.
        var restored = await registry.CommitSignInAsync(new GoogleSignInRequest(),
            new GoogleSignInCandidate("a@example.com", "sub-a", "client-2", "access-3", "refresh-4", 3600), CancellationToken.None);
        Assert.Equal(GoogleSignInOutcome.Reauthenticated, restored.Outcome);
        Assert.True(session.Generation > demotedGen);
    }

    // ---------------------------------------------------------------- A-P2-2: Drive folder picker keeps initial selection without double fetch

    [Fact]
    public void A_P2_2_Drive_folder_picker_keeps_initial_subfolder_selection_without_double_fetch()
    {
        WindowPagesTests.OnSta(() =>
        {
            var root = new DriveFolder("root-id", "/My Drive");
            var cryptDrive = new DriveFolder("cd-id", "/My Drive/CryptDrive");
            var other = new DriveFolder("other-id", "/My Drive/Other");
            var folderCalls = 0;
            var source = new Dialogs.DriveFolderSource(
                _ => Task.FromResult(root),
                (parent, _) =>
                {
                    Interlocked.Increment(ref folderCalls);
                    IReadOnlyList<DriveFolder> list = parent.Id == root.Id ? [cryptDrive, other] : [];
                    return Task.FromResult(list);
                },
                (_, _, _) => throw new NotSupportedException());

            var window = Dialogs.BuildDriveFolderPicker(null, "/My Drive/CryptDrive", source, out _);
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20000;
            window.Top = -20000;
            window.ShowInTaskbar = false;
            window.ShowActivated = false;
            try
            {
                window.Show();
                PumpUntil(() => FindByAutomationId<TextBlock>(window, "DriveFolderSelected")?.Text == "選択中：/My Drive/CryptDrive", TimeSpan.FromSeconds(5));
                // Give any spurious Expanded handler time to run if it were attached.
                PumpFor(TimeSpan.FromMilliseconds(150));

                Assert.Equal(1, Volatile.Read(ref folderCalls));
                Assert.Equal("選択中：/My Drive/CryptDrive", FindByAutomationId<TextBlock>(window, "DriveFolderSelected")?.Text);
            }
            finally
            {
                window.Close();
            }
        });
    }

    // ---------------------------------------------------------------- B-P2-2: AppLog FILE_APPEND_DATA atomic EOF append

    [Fact]
    public void B_P2_2_AppLog_OpenAppend_interleaved_writers_preserve_all_lines_without_overwrite()
    {
        var path = Path.Combine(_root, "concurrent.log");
        using (var a = new StreamWriter(AppLog.OpenAppend(path), new UTF8Encoding(false)) { AutoFlush = true })
        using (var b = new StreamWriter(AppLog.OpenAppend(path), new UTF8Encoding(false)) { AutoFlush = true })
        {
            a.WriteLine("A1 tray line one");
            b.WriteLine("B1 second process diagnostic line");
            a.WriteLine("A2 tray line two");
            b.WriteLine("B2 second process line two");
        }
        var lines = File.ReadAllLines(path, Encoding.UTF8);
        Assert.Equal(
        [
            "A1 tray line one",
            "B1 second process diagnostic line",
            "A2 tray line two",
            "B2 second process line two"
        ], lines);
    }

    // ---------------------------------------------------------------- C-02: ChangePassword keeps remembered key without rewriting

    [Fact]
    public void C_02_ChangePassword_updates_masterkey_without_rewriting_or_recreating_remembered_credential()
    {
        var dir = Path.Combine(_root, "pw-vault");
        var created = CryptomatorVaultCreator.Create(dir, "old-pass");
        var profile = new VaultProfile { Id = "g6c02" + Guid.NewGuid().ToString("N")[..7], Name = "Gate6C02", EncryptedFolder = created.Folder };
        try
        {
            NativeUnlock.UnlockWithPassword(profile, "old-pass", remember: false);
            Assert.False(VaultKeys.IsRemembered(profile.Id));

            // Changing password when not remembered never creates a credential entry.
            NativeUnlock.ChangePassword(profile, "old-pass", "new-pass");
            Assert.False(VaultKeys.IsRemembered(profile.Id));
            var verified = VaultKeys.UnlockWithPassword(profile.EncryptedFolder, "new-pass");
            CryptographicOperations.ZeroMemory(verified);

            // Remembering once, then changing password again, leaves the existing 64-byte master key valid and remembered.
            NativeUnlock.UnlockWithPassword(profile, "new-pass", remember: true);
            Assert.True(VaultKeys.IsRemembered(profile.Id));
            NativeUnlock.ChangePassword(profile, "new-pass", "third-pass");
            Assert.True(VaultKeys.IsRemembered(profile.Id));
            var remembered = VaultKeys.Remembered(profile.Id);
            Assert.NotNull(remembered);
            CryptographicOperations.ZeroMemory(remembered!);
        }
        finally
        {
            NativeUnlock.Forget(profile);
        }
    }

    // ---------------------------------------------------------------- C-04: TransferQueue.UiAsync shutdown safety

    [Fact]
    public async Task C_04_TransferQueue_UiAsync_does_not_invoke_UI_callbacks_off_thread_when_dispatcher_shuts_down()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var uiThreadId = 0;
        var thread = new Thread(() =>
        {
            uiThreadId = Environment.CurrentManagedThreadId;
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var offThreadCallback = false;
        TransferJob job;
        try
        {
            var queue = new TransferQueue(dispatcher!);
            queue.JobFinished += _ =>
            {
                if (Environment.CurrentManagedThreadId != uiThreadId) offThreadCallback = true;
            };
            job = dispatcher!.Invoke(() => queue.Enqueue(new TransferJob("Shutdown test", "", async (_, _) =>
            {
                started.TrySetResult();
                await release.Task;
            })));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            // Shut down the dispatcher BEFORE the job finishes.
            dispatcher.InvokeShutdown();
            Assert.True(thread.Join(TimeSpan.FromSeconds(5)));
            release.TrySetResult();
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            release.TrySetResult();
            if (thread.IsAlive)
            {
                dispatcher?.BeginInvokeShutdown(DispatcherPriority.Normal);
                thread.Join(TimeSpan.FromSeconds(5));
            }
        }
        Assert.False(offThreadCallback);
        Assert.Equal(TransferState.Completed, job.State);
    }

    // ---------------------------------------------------------------- C-07: VaultFilesOf places vault.cryptomator last

    [Fact]
    public void C_07_VaultFilesOf_places_vault_cryptomator_last_as_commit_marker()
    {
        var dir = Path.Combine(_root, "migrate-vault");
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        Directory.CreateDirectory(Path.Combine(created.Folder, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567"));
        File.WriteAllText(Path.Combine(created.Folder, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567", "sample.c9r"), "cipher");

        var (files, _) = TransferQueue.VaultFilesOf(created.Folder);
        Assert.NotEmpty(files);
        Assert.Equal("masterkey.cryptomator", Path.GetFileName(files[0]));
        Assert.Equal("vault.cryptomator", Path.GetFileName(files[^1]));
        var masterkeyIndex = files.Select((f, i) => (Name: Path.GetFileName(f), Index: i)).Single(x => x.Name == "masterkey.cryptomator").Index;
        var dataIndex = files.Select((f, i) => (Name: Path.GetFileName(f), Index: i)).Single(x => x.Name == "sample.c9r").Index;
        Assert.True(masterkeyIndex == 0 && masterkeyIndex < dataIndex && dataIndex < files.Count - 1,
            $"Expected masterkey.cryptomator first, d/* next, and vault.cryptomator last: [{string.Join(", ", files.Select(Path.GetFileName))}]");
    }

    // ---------------------------------------------------------------- Support & sanitized diagnostics

    [Fact]
    public void Support_SupportDocument_does_not_modify_clipboard_on_open()
    {
        var logDir = Directory.CreateDirectory(Path.Combine(_root, "support-logs-open")).FullName;
        var todayLog = Path.Combine(logDir, $"CryptDrive-{DateTime.Now:yyyy-MM-dd}.log");
        File.WriteAllText(todayLog, "2026-12-06 12:00:00 [100] Ready\n", new UTF8Encoding(false));
        var sentinel = "CLIPBOARD-SENTINEL-" + Guid.NewGuid().ToString("N");

        WindowPagesTests.OnSta(() =>
        {
            SetClipboardTextWithRetry(sentinel);
            var doc = CryptDriveWindow.SupportDocument(logFolder: logDir);
            Assert.Equal(sentinel, GetClipboardTextWithRetry());
            // Design rule: Documents.cs uses TextBlocks on cards, never TextBoxes.
            Assert.Empty(AllLogical<TextBox>(doc));
            var preview = FindByAutomationId<TextBlock>(doc, "DiagnosticReportPreview");
            Assert.NotNull(preview);
            Assert.Contains("Ready", preview!.Text);
            Assert.NotNull(FindByAutomationId<Button>(doc, "CopyAiSupportPromptButton"));
            Assert.NotNull(FindByAutomationId<Button>(doc, "OpenContactFormButton"));
            Assert.NotNull(FindByAutomationId<Button>(doc, "OpenGitHubIssuesButton"));
            Assert.NotNull(FindByAutomationId<Button>(doc, "CopyDiagnosticReportButton"));
            var texts = Texts(doc);
            Assert.Contains(texts, t => t.Contains("1. まずは AI に聞いて原因と対処法を確認する（推奨）", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("2. お問い合わせフォーム・不具合報告", StringComparison.Ordinal));
            Assert.Contains(texts, t => t == "診断情報と動作ログ");
            Assert.Contains(texts, t => t.Contains("メールアドレス・パスワード・保管庫名・ファイル名などの個人情報は含まれません。", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("AI相談用テキストをコピー", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("トラブル対処ガイドを開く", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("お問い合わせフォームを開く", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("GitHub Issues を開く", StringComparison.Ordinal));
            var contactButton = FindByAutomationId<Button>(doc, "OpenContactFormButton");
            Assert.Contains("お問い合わせフォームを開く", Texts(contactButton!));
            var issuesButton = FindByAutomationId<Button>(doc, "OpenGitHubIssuesButton");
            Assert.Contains("GitHub Issues を開く", Texts(issuesButton!));
            var issuesPath = Assert.Single(AllLogical<System.Windows.Shapes.Path>(issuesButton!));
            Assert.Equal(System.Windows.Media.Stretch.Uniform, issuesPath.Stretch);
            Assert.NotNull(issuesPath.Data);
            Assert.False(issuesPath.Data.IsEmpty());
            Assert.Contains(texts, t => t.Contains("診断ログのみコピー", StringComparison.Ordinal));
            Assert.Contains(texts, t => t.Contains("ログフォルダーを開く", StringComparison.Ordinal));
            Assert.DoesNotContain(texts, t => t.Contains("Google フォーム", StringComparison.Ordinal) || t.Contains("非公開フォーム", StringComparison.Ordinal));
        });
    }

    [Fact]
    public void Support_BuildDiagnosticReport_scrubs_pii_and_secrets_while_keeping_metadata_and_tail()
    {
        var settingsPath = Path.Combine(_root, "support-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        var vault = new VaultProfile
        {
            Id = "vlt-secret-id-999",
            Name = "MyTax2026",
            EncryptedFolder = "googledrive:1AbCdEfGhIjKlMnOpQrStUv",
            DrivePath = "/My Drive/Private/MyTax2026",
            SyncFolder = @"C:\Users\bob\CryptDrive\MyTax2026",
            ExplorerSync = true,
            AccountEmail = "bob@corp.test"
        };
        new AppSettings { Theme = AppTheme.Dark, Vaults = [vault] }.Save();

        var logDir = Directory.CreateDirectory(Path.Combine(_root, "support-logs-scrub")).FullName;
        var todayLog = Path.Combine(logDir, $"CryptDrive-{DateTime.Now:yyyy-MM-dd}.log");
        var fakeClientSecret = "GOCSPX-" + "SecretClientValue123456";

        // Keep today's log open via AppLog.OpenAppend while BuildDiagnosticReport reads it (FileShare.ReadWrite | FileShare.Delete).
        using var writer = new StreamWriter(AppLog.OpenAppend(todayLog), new UTF8Encoding(false)) { AutoFlush = true };
        for (var i = 1; i <= 65; i++)
            writer.WriteLine($"2026-12-06 12:00:{i % 60:00} [42] LINE-{i:000} ok");
        writer.WriteLine(@"2026-12-06 12:01:01 [42] Path C:\Users\alice\Documents\notes.txt for alice@example.com");
        writer.WriteLine(@"2026-12-06 12:01:02 [42] Sync C:\Users\bob\CryptDrive\MyTax2026 id=vlt-secret-id-999 loc=googledrive:1AbCdEfGhIjKlMnOpQrStUv");
        writer.WriteLine($"2026-12-06 12:01:03 [42] Auth Bearer ya29.a0SecretTokenValue {fakeClientSecret} password=TopSecret123");
        writer.WriteLine("2026-12-06 12:01:04 [42] Startup finished cleanly");

        var report = CryptDriveWindow.BuildDiagnosticReport(logDir);

        Assert.Contains($"CryptDrive: {AppUpdater.CurrentVersion} (", report);
        Assert.Contains($"OS: Windows {Environment.OSVersion.Version} (", report);
        Assert.Contains("Language / Theme: ja / Dark", report);
        Assert.Contains("Google API client: ", report);
        Assert.Contains("Active accounts: ", report);
        Assert.Contains("Vaults: 1 (unlocked: 0, Explorer sync enabled: 1)", report);
        Assert.Contains("Recent log (last <= 60 sanitized lines):", report);
        Assert.Contains(@"C:\Users\<user>\Documents\notes.txt", report);
        Assert.Contains("<email>", report);
        Assert.Contains("Startup finished cleanly", report);

        // Must never leak usernames, emails, vault names/IDs, Drive IDs, or tokens/passwords.
        foreach (var secret in new[]
        {
            "alice", "alice@example.com", "bob", "bob@corp.test",
            "MyTax2026", "vlt-secret-id-999", "1AbCdEfGhIjKlMnOpQrStUv",
            "ya29.a0SecretTokenValue", fakeClientSecret, "TopSecret123"
        })
        {
            Assert.DoesNotContain(secret, report, StringComparison.OrdinalIgnoreCase);
        }

        // Only last 60 lines are kept (69 lines written -> LINE-001..LINE-009 dropped).
        Assert.DoesNotContain("LINE-001", report);
        Assert.DoesNotContain("LINE-009", report);
        Assert.Contains("LINE-010", report);
    }

    [Fact]
    public void Support_CopyButtons_explicit_click_copies_ai_prompt_and_diagnostic_report()
    {
        var logDir = Directory.CreateDirectory(Path.Combine(_root, "support-logs-copy")).FullName;
        var todayLog = Path.Combine(logDir, $"CryptDrive-{DateTime.Now:yyyy-MM-dd}.log");
        File.WriteAllText(todayLog, "2026-12-06 12:34:56 [99] Diagnostic copy check for alice@example.com\n", new UTF8Encoding(false));
        var sentinel = "BEFORE-CLICK-" + Guid.NewGuid().ToString("N");

        WindowPagesTests.OnSta(() =>
        {
            SetClipboardTextWithRetry(sentinel);
            var doc = CryptDriveWindow.SupportDocument(logFolder: logDir);
            Assert.Equal(sentinel, GetClipboardTextWithRetry());

            var preview = FindByAutomationId<TextBlock>(doc, "DiagnosticReportPreview");
            var aiCopyButton = FindByAutomationId<Button>(doc, "CopyAiSupportPromptButton");
            var diagCopyButton = FindByAutomationId<Button>(doc, "CopyDiagnosticReportButton");
            Assert.NotNull(preview);
            Assert.NotNull(aiCopyButton);
            Assert.NotNull(diagCopyButton);

            // 1. Clicking CopyAiSupportPromptButton copies the AI prompt + sanitized diagnostics without changing button width.
            aiCopyButton!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var aiMinWidthBefore = aiCopyButton.MinWidth;
            var aiDesiredWidthBefore = aiCopyButton.DesiredSize.Width;
            Assert.True(aiMinWidthBefore > 0);
            aiCopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            aiCopyButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(aiMinWidthBefore, aiCopyButton.MinWidth);
            Assert.Equal(aiDesiredWidthBefore, aiCopyButton.DesiredSize.Width);
            var aiCopied = GetClipboardTextWithRetry();
            var expectedAi = CryptDriveWindow.BuildAiSupportPrompt(preview!.Text).Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            Assert.Equal(expectedAi, aiCopied);
            Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/llms.txt", aiCopied);
            Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.md", aiCopied);
            Assert.Contains("[起きている症状 / Describe what happened]: ", aiCopied);
            Assert.Contains("Diagnostic copy check for <email>", aiCopied);
            Assert.DoesNotContain("alice@example.com", aiCopied);
            Assert.Contains(Texts(aiCopyButton), t => t == "コピーしました");

            // 2. Clicking CopyDiagnosticReportButton copies ONLY the sanitized diagnostic report without changing button width.
            diagCopyButton!.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var diagMinWidthBefore = diagCopyButton.MinWidth;
            var diagDesiredWidthBefore = diagCopyButton.DesiredSize.Width;
            Assert.True(diagMinWidthBefore > 0);
            diagCopyButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            diagCopyButton.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Assert.Equal(diagMinWidthBefore, diagCopyButton.MinWidth);
            Assert.Equal(diagDesiredWidthBefore, diagCopyButton.DesiredSize.Width);
            var diagCopied = GetClipboardTextWithRetry();
            var expectedDiag = preview.Text.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            Assert.Equal(expectedDiag, diagCopied);
            Assert.Contains("Diagnostic copy check for <email>", diagCopied);
            Assert.DoesNotContain("alice@example.com", diagCopied);
            Assert.DoesNotContain("[起きている症状 / Describe what happened]:", diagCopied);
            Assert.Contains(Texts(diagCopyButton), t => t == "コピーしました");
        });

        // 3. BuildAiSupportPrompt switches cleanly to English for non-Japanese UI languages.
        try
        {
            Loc.SetForTesting("en");
            var englishPrompt = CryptDriveWindow.BuildAiSupportPrompt("CryptDrive: 1.0.0");
            Assert.Contains("I need help troubleshooting CryptDrive", englishPrompt);
            Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/llms.txt", englishPrompt);
            Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.md", englishPrompt);
            Assert.Contains("[起きている症状 / Describe what happened]: ", englishPrompt);
            Assert.Contains("CryptDrive: 1.0.0", englishPrompt);
        }
        finally { Loc.SetForTesting(Loc.Source); }
    }

    [Fact]
    public void Support_docs_and_urls_are_wired_cleanly()
    {
        Assert.Equal("https://hinatamaxxx.github.io/CryptDrive/support.html", AppUpdater.SupportUrl);
        Assert.Equal("https://hinatamaxxx.github.io/CryptDrive/contact.html", AppUpdater.ContactUrl);
        Assert.Equal("https://github.com/hinatamaxxx/CryptDrive/issues", AppUpdater.IssuesUrl);

        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "CryptDrive.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);
        var supportHtml = File.ReadAllText(Path.Combine(repo!.FullName, "docs", "support.html"));
        var contactPath = Path.Combine(repo.FullName, "docs", "contact.html");
        Assert.True(File.Exists(contactPath), "docs/contact.html must exist.");
        var contactHtml = File.ReadAllText(contactPath);
        var privacyHtml = File.ReadAllText(Path.Combine(repo.FullName, "docs", "privacy.html"));
        var sitemapXml = File.ReadAllText(Path.Combine(repo.FullName, "docs", "sitemap.xml"));
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/llms.txt", supportHtml);
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.md", supportHtml);
        Assert.Contains("https://github.com/hinatamaxxx/CryptDrive/issues", supportHtml);
        Assert.Contains("https://github.com/hinatamaxxx/CryptDrive/security/advisories/new", supportHtml);
        Assert.Contains("https://account.microsoft.com/billing/orders", supportHtml);
        Assert.Contains("redirect_uri_mismatch", supportHtml);
        Assert.Contains("access_denied", supportHtml);
        Assert.Contains("750 GB", supportHtml);
        Assert.Contains("SUPPORT_FORM_URL", supportHtml);
        Assert.Contains("https://forms.gle/TPs9FR4PQVHrJYfE9", supportHtml);
        Assert.DoesNotContain("TODO(Release)", supportHtml);
        Assert.Contains("./contact.html", supportHtml);
        Assert.Contains("SUPPORT_FORM_URL", contactHtml);
        Assert.Contains("https://forms.gle/TPs9FR4PQVHrJYfE9", contactHtml);
        Assert.DoesNotContain("<iframe", contactHtml, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("embedded=true", contactHtml, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("https://account.microsoft.com/billing/orders", contactHtml);
        Assert.Contains("https://github.com/hinatamaxxx/CryptDrive/issues", contactHtml);
        foreach (var forbidden in new[] { "CryptDrive-dev", "CryptDrive-Public" })
        {
            Assert.DoesNotContain(forbidden, supportHtml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, contactHtml, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, privacyHtml, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Contains("./support.html", File.ReadAllText(Path.Combine(repo.FullName, "docs", "index.html")));
        Assert.Contains("./support.html", privacyHtml);
        Assert.Contains("./contact.html", privacyHtml);
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/support.html", sitemapXml);
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/contact.html", sitemapXml);
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/support.html", File.ReadAllText(Path.Combine(repo.FullName, "docs", "llms.txt")));
    }

    [Fact]
    public void Public_docs_support_all_six_languages_and_contain_zero_banned_marketing_phrases()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "CryptDrive.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);

        var pages = new[] { "index.html", "google-api-setup-guide.html", "support.html", "privacy.html", "contact.html" };
        var requiredLanguages = new[] { "ja", "en", "zh-Hans", "zh-Hant", "ko", "de" };
        var bannedPhrases = new[]
        {
            "正直に", "体験してみませんか", "マルチAI", "マルチ AI", "AI監査",
            "3値分離原則", "3 値分離原則", "startViewTransition", "保險庫",
            "CryptDrive-dev", "CryptDrive-Public"
        };

        foreach (var page in pages)
        {
            var html = File.ReadAllText(Path.Combine(repo!.FullName, "docs", page));
            Assert.Contains("id=\"lang-select\"", html);
            Assert.Contains("cryptdrive-theme", html);
            Assert.Contains("cryptdrive-lang", html);
            foreach (var code in requiredLanguages)
                Assert.Contains($"data-pane=\"{code}\"", html);
            foreach (var banned in bannedPhrases)
                Assert.DoesNotContain(banned, html, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---------------------------------------------------------------- S-1..S-4: Support diagnostics audit polish

    [Fact]
    public void Support_S1_S2_S3_S4_short_vault_word_boundary_spaces_in_profile_gcp_project_and_msix_log_folder()
    {
        var settings = new AppSettings
        {
            Vaults =
            [
                new VaultProfile { Id = "vlt-short-001", Name = "on", EncryptedFolder = "googledrive:1ShortVaultIdABC" },
                new VaultProfile { Id = "vlt-short-002", Name = "old", EncryptedFolder = "googledrive:2ShortVaultIdDEF" }
            ]
        };
        var scrubbers = CryptDriveWindow.BuildDiagnosticScrubbers(
            settings,
            userProfile: @"C:\Users\Jane Doe",
            gcpProject: "my-private-gcp-42");

        // S-1: Short vault names (< 6 chars) scrub at non-alphanumeric boundaries without corrupting English words.
        var line1 = CryptDriveWindow.SanitizeDiagnosticLine("Connection reset in folder: vault 'on' failed for \"old\"", scrubbers);
        Assert.Equal("Connection reset in folder: vault '<vault>' failed for \"<vault>\"", line1);

        // S-2: User profile path containing spaces is fully scrubbed (both backslash and forward-slash forms).
        var line2 = CryptDriveWindow.SanitizeDiagnosticLine(@"Error reading C:\Users\Jane Doe\Documents\notes.txt and C:/Users/Jane Doe/Desktop/a.txt", scrubbers);
        Assert.Contains(@"<user-profile>\Documents\notes.txt", line2);
        Assert.Contains("<user-profile>/Desktop/a.txt", line2);
        Assert.DoesNotContain("Jane", line2, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Doe", line2, StringComparison.OrdinalIgnoreCase);

        // S-3: Google Cloud project ID is scrubbed.
        var line3 = CryptDriveWindow.SanitizeDiagnosticLine("OAuth client project my-private-gcp-42 ready", scrubbers);
        Assert.Equal("OAuth client project <gcp-project> ready", line3);

        // S-4: MSIX virtualized log folder resolves when present under Packages\<FamilyName>\LocalCache\Local\CryptDrive\logs.
        var fakeLocal = Path.Combine(_root, "msix-local");
        var fallbackLog = Path.Combine(fakeLocal, "CryptDrive", "logs");
        var virtualizedLog = Path.Combine(fakeLocal, "Packages", MsixPackage.StoreFamilyName, "LocalCache", "Local", "CryptDrive", "logs");
        Assert.Equal(fallbackLog, CryptDriveWindow.ResolveLogFolderForExplorer(fallbackLog, fakeLocal, MsixPackage.StoreFamilyName, isStorePackage: true));
        Directory.CreateDirectory(virtualizedLog);
        Assert.Equal(virtualizedLog, CryptDriveWindow.ResolveLogFolderForExplorer(fallbackLog, fakeLocal, MsixPackage.StoreFamilyName, isStorePackage: true));
        Assert.Equal(fallbackLog, CryptDriveWindow.ResolveLogFolderForExplorer(fallbackLog, fakeLocal, MsixPackage.StoreFamilyName, isStorePackage: false));
    }

    // ---------------------------------------------------------------- Google Drive files.list eventual-consistency filter

    [Fact]
    public async Task DriveVaultStorage_consistency_filter_blocks_stale_trash_and_move_hits_and_unmarks_on_untrash_change()
    {
        var handler = new LaggingListDriveHandler();
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, LaggingListDriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "lag-token.txt")
        };

        // Initial listing returns both files.
        var initial = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "keep.c9r"], initial.Select(e => e.Name).Order().ToArray());
        // Initialize change feed page token.
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));

        // Trash ghost.c9r while Drive's files.list index STILL lags and returns ghost.c9r as trashed=false.
        handler.LagTrashedIds.Add("f1");
        await storage.DeleteAsync("ghost.c9r");
        storage.Forget("");
        var afterDelete = await storage.ListAsync("");
        Assert.Equal(["keep.c9r"], afterDelete.Select(e => e.Name).ToArray());
        storage.Forget("ghost.c9r");
        Assert.Null(await storage.FindAsync("ghost.c9r"));

        // Restore ghost.c9r on Google Drive Web: Change Feed reports trashed=false, unmarking _trashedAt immediately.
        handler.LagTrashedIds.Remove("f1");
        handler.Untrash("f1");
        var changedFolders = await storage.ChangedFoldersAsync(CancellationToken.None);
        Assert.NotNull(changedFolders);
        var afterRestore = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "keep.c9r"], afterRestore.Select(e => e.Name).Order().ToArray());

        // Rename keep.c9r -> renamed.c9r while files.list index lags and still reports name="keep.c9r".
        handler.StaleNames["f2"] = "keep.c9r";
        await storage.MoveAsync("keep.c9r", "renamed.c9r");
        storage.Forget("");
        var afterRename = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "renamed.c9r"], afterRename.Select(e => e.Name).Order().ToArray());
        storage.Forget("keep.c9r");
        Assert.Null(await storage.FindAsync("keep.c9r"));

        // Change feed echoing this PC's own rename (same ParentId & Name) keeps the 30s _movedAt protection.
        handler.EchoChange("f2");
        await storage.ChangedFoldersAsync(CancellationToken.None);
        var afterOwnEcho = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "renamed.c9r"], afterOwnEcho.Select(e => e.Name).Order().ToArray());

        // Another PC renaming f2 to a different name clears _movedAt so the remote name is respected immediately.
        handler.StaleNames.Remove("f2");
        handler.RemoteRename("f2", "remote.c9r");
        await storage.ChangedFoldersAsync(CancellationToken.None);
        var afterRemoteRename = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "remote.c9r"], afterRemoteRename.Select(e => e.Name).Order().ToArray());

        // Move remote.c9r into subfolder "sub" while files.list on root still lags and lists f2 under root.
        await storage.CreateDirectoryAsync("sub");
        handler.StaleOldParent["f2"] = LaggingListDriveHandler.RootId;
        await storage.MoveAsync("remote.c9r", "sub/remote.c9r");
        storage.Forget("");
        var rootAfterMove = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "sub"], rootAfterMove.Select(e => e.Name).Order().ToArray());

        // Echoing this PC's own move (same target ParentId & Name) also preserves _movedAt against stale root listings.
        handler.EchoChange("f2");
        await storage.ChangedFoldersAsync(CancellationToken.None);
        var rootAfterMoveEcho = await storage.ListAsync("");
        Assert.Equal(["ghost.c9r", "sub"], rootAfterMoveEcho.Select(e => e.Name).Order().ToArray());
    }

    // ---------------------------------------------------------------- Non-Optimistic Delete & Optimistic Rename with Rollback

    [Fact]
    public void VaultExplorerWindow_non_optimistic_delete_keeps_row_until_deleted_and_on_conflict()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "opt-del-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-opt-del", Name = "OptDel", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "opt-del-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var messages = new List<string>();
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Button>(dialog, "ConfirmOkButton") is { } ok)
                    ok.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                else if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } close)
                {
                    messages.Add(string.Join(" ", Texts(dialog)));
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var deleteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var deleteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var items = new List<VaultFsItem>
                {
                    new("a.txt", "a.txt", false, 10, DateTime.UtcNow, Version: "v1"),
                    new("b.txt", "b.txt", false, 20, DateTime.UtcNow, Version: "v2")
                };
                var fakeFs = new GatedVaultFileSystem(vault.Id, vault.Name, items,
                    onDelete: (path, _) =>
                    {
                        deleteStarted.TrySetResult();
                        return deleteGate.Task.ContinueWith(t =>
                        {
                            t.GetAwaiter().GetResult();
                            items.RemoveAll(i => i.Path == path);
                        }, TaskScheduler.Default);
                    });
                window.SetFileSystemForTesting(vault.Id, fakeFs);

                var initialLoad = window.LoadForTesting();
                PumpUntil(() => initialLoad.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(["a.txt", "b.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());

                // 1. Failing delete: row stays visible while pending AND stays visible after StorageConflictException.
                window.SelectForTesting([window.RowsForTesting.Single(r => r.Name == "a.txt")]);
                var deleteTask = window.DeleteSelectionForTestingAsync();

                PumpUntil(() => deleteStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.False(deleteTask.IsCompleted);
                Assert.Equal(["a.txt", "b.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());

                deleteGate.TrySetException(new StorageConflictException("a.txt"));
                PumpUntil(() => deleteTask.IsCompleted, TimeSpan.FromSeconds(5));
                deleteTask.GetAwaiter().GetResult();

                Assert.Equal(["a.txt", "b.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());
                Assert.Single(messages);
                Assert.Contains("削除できなかった項目があります", messages[0]);

                // 2. Succeeding delete: row stays visible while pending and vanishes once deleteGate completes.
                deleteStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                deleteGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                window.SelectForTesting([window.RowsForTesting.Single(r => r.Name == "a.txt")]);
                var deleteOkTask = window.DeleteSelectionForTestingAsync();

                PumpUntil(() => deleteStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(["a.txt", "b.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());

                deleteGate.TrySetResult();
                PumpUntil(() => deleteOkTask.IsCompleted, TimeSpan.FromSeconds(5));
                deleteOkTask.GetAwaiter().GetResult();
                PumpUntil(() => window.RowsForTesting.Select(r => r.Name).SequenceEqual(["b.txt"]), TimeSpan.FromSeconds(5));
                Assert.Equal(["b.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                window.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
            }
        });
    }

    [Fact]
    public void VaultExplorerWindow_optimistic_rename_updates_row_immediately_and_rolls_back_on_failure()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "opt-ren-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-opt-ren", Name = "OptRen", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "opt-ren-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var messages = new List<string>();
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } close)
                {
                    messages.Add(string.Join(" ", Texts(dialog)));
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var moveStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var moveGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var items = new List<VaultFsItem>
                {
                    new("old.txt", "old.txt", false, 10, DateTime.UtcNow, Version: "v1")
                };
                var fakeFs = new GatedVaultFileSystem(vault.Id, vault.Name, items,
                    onMove: (_, _) => { moveStarted.TrySetResult(); return moveGate.Task; });
                window.SetFileSystemForTesting(vault.Id, fakeFs);

                var initialLoad = window.LoadForTesting();
                PumpUntil(() => initialLoad.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(["old.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());

                window.SelectForTesting([window.RowsForTesting[0]]);
                var renameTask = window.RenameForTestingAsync("old.txt", "new.txt");

                // 0 ms optimistic rename: new name appears BEFORE cloud MoveAsync completes.
                PumpUntil(() => moveStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.False(renameTask.IsCompleted);
                Assert.Equal(["new.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());

                // Cloud MoveAsync fails with IOException -> rolls back cleanly to old.txt.
                moveGate.TrySetException(new IOException("Simulated network failure"));
                PumpUntil(() => renameTask.IsCompleted, TimeSpan.FromSeconds(5));
                renameTask.GetAwaiter().GetResult();

                Assert.Equal(["old.txt"], window.RowsForTesting.Select(r => r.Name).ToArray());
                Assert.Single(messages);
                Assert.Contains("名前を変更できませんでした", messages[0]);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                window.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
            }
        });
    }

    [Fact]
    public async Task SharedFoundation_Fix1_Stale_InFlight_Listing_Never_Piggybacks_Or_Drops_Concurrently_Created_File()
    {
        var handler = new GatedListingDriveHandler();
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, GatedListingDriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "fix1-token.txt")
        };

        // Pre-warm root so ListAsync("") goes straight into the gated api.ListAsync call.
        Assert.NotNull(await storage.FindAsync(""));

        // t=0: Thread 1 starts ListAsync("") and blocks inside api.ListAsync with pre-mutation snapshot [fileA.c9r].
        var staleListTask = storage.ListAsync("");
        await handler.FirstListStarted.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(staleListTask.IsCompleted);

        // t=1: Thread 2 writes fileB.c9r while Thread 1's listing is still in flight.
        await storage.WriteAllBytesAsync("fileB.c9r", Encoding.UTF8.GetBytes("hello-b"));

        // t=2: Thread 3 calls ListAsync("") while Thread 1 is STILL blocked.
        // It must NOT piggyback onto Thread 1's stale Lazy<Task> and must return [fileA.c9r, fileB.c9r].
        var freshList = await storage.ListAsync("").WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(staleListTask.IsCompleted);
        Assert.Equal(["fileA.c9r", "fileB.c9r"], freshList.Select(e => e.Name).Order().ToArray());
        Assert.True(handler.WholeListCount >= 2);

        // t=3: Release Thread 1's stale pre-mutation listing [fileA.c9r].
        // ListNowAsync detects the epoch mismatch and retries once, returning the fresh listing [fileA.c9r, fileB.c9r].
        handler.ReleaseFirstList.TrySetResult();
        var staleResult = await staleListTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["fileA.c9r", "fileB.c9r"], staleResult.Select(e => e.Name).Order().ToArray());

        // t=4: Thread 1's late Listed writeback MUST NOT have dropped fileB.c9r from DriveVaultStorage's cache!
        var foundB = await storage.FindAsync("fileB.c9r");
        Assert.NotNull(foundB);
        Assert.Equal("fileB.c9r", foundB.Name);

        var afterList = await storage.ListAsync("");
        Assert.Equal(["fileA.c9r", "fileB.c9r"], afterList.Select(e => e.Name).Order().ToArray());
    }

    [Fact]
    public void SharedFoundation_Fix2_Url_Shortcut_Validation_Allows_Only_Safe_Https_And_Blocks_Crafted_Files()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "fix2-url")).FullName;

        // Valid https:// shortcut, even when paired with an untrusted UNC IconFile= field:
        // must extract ONLY the https:// URL and never pass the .url file path to ShellExecute.
        var validPath = Path.Combine(dir, "valid.url");
        File.WriteAllText(validPath, "[InternetShortcut]\r\nURL=https://example.com/path?a=1#top\r\nIconFile=\\\\attacker\\share\\evil.ico\r\n", new UTF8Encoding(false));
        Assert.True(SystemPrograms.TryReadSafeHttpsShortcut(validPath, out var validUrl));
        Assert.Equal("https://example.com/path?a=1#top", validUrl);
        Assert.True(SystemPrograms.TryResolveSafeLaunchTarget(validPath, out var resolvedValid));
        Assert.Equal("https://example.com/path?a=1#top", resolvedValid);
        Assert.DoesNotContain(validPath, resolvedValid, StringComparison.OrdinalIgnoreCase);

        var openValidInfo = TrayFlyoutWindow.ResolveOpenOnPcStartInfo(validPath, select: false);
        Assert.NotNull(openValidInfo);
        Assert.True(openValidInfo.UseShellExecute);
        Assert.Equal("https://example.com/path?a=1#top", openValidInfo.FileName);

        // Crafted / unsafe .url payloads must all be rejected and never ShellExecuted.
        var craftedCases = new (string Name, string Content)[]
        {
            ("unc-file.url", "[InternetShortcut]\r\nURL=file://\\\\attacker\\share\\x\r\n"),
            ("http.url", "[InternetShortcut]\r\nURL=http://example.com/insecure\r\n"),
            ("search-ms.url", "[InternetShortcut]\r\nURL=search-ms:query=passwords\r\n"),
            ("javascript.url", "[InternetShortcut]\r\nURL=javascript:alert(1)\r\n"),
            ("userinfo.url", "[InternetShortcut]\r\nURL=https://user:pass@example.com/secret\r\n"),
            ("ctrl-char.url", "[InternetShortcut]\r\nURL=https://example.com/a\tb\r\n"),
            ("duplicate-url.url", "[InternetShortcut]\r\nURL=https://example.com/one\r\nURL=https://example.com/two\r\n"),
            ("wrong-section.url", "[OtherSection]\r\nURL=https://example.com/hidden\r\n"),
            ("oversized.url", "[InternetShortcut]\r\nURL=https://example.com/" + new string('a', 9000) + "\r\n")
        };

        foreach (var (name, content) in craftedCases)
        {
            var craftedPath = Path.Combine(dir, name);
            File.WriteAllText(craftedPath, content, new UTF8Encoding(false));
            Assert.False(SystemPrograms.TryReadSafeHttpsShortcut(craftedPath, out _), $"Expected TryReadSafeHttpsShortcut to reject {name}");
            Assert.False(SystemPrograms.TryResolveSafeLaunchTarget(craftedPath, out _), $"Expected TryResolveSafeLaunchTarget to reject {name}");

            var openCraftedInfo = TrayFlyoutWindow.ResolveOpenOnPcStartInfo(craftedPath, select: false);
            Assert.NotNull(openCraftedInfo);
            Assert.False(openCraftedInfo.UseShellExecute);
            Assert.Equal(SystemPrograms.ExplorerPath, openCraftedInfo.FileName);
            Assert.Equal(["/select,", craftedPath], openCraftedInfo.ArgumentList.ToArray());
        }
    }

    [Fact]
    public async Task SharedFoundation_Fix2_VaultExplorerWindow_Never_ShellExecutes_Url_Path_Directly()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "fix2-exp-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var safeBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=https://example.com/vault\r\nIconFile=\\\\attacker\\share\\a.ico\r\n");
        var badBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=file://\\\\attacker\\share\\x\r\n");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("safe.url", new MemoryStream(safeBytes));
            await open.WriteAsync("evil.url", new MemoryStream(badBytes));
        }
        var vault = new VaultProfile { Id = "vlt-fix2-url", Name = "UrlTest", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "fix2-exp-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            var messages = new List<string>();
            window.StartFile = started.Add;
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } close)
                {
                    messages.Add(string.Join(" ", Texts(dialog)));
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var load = window.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                load.GetAwaiter().GetResult();

                var safeOpen = window.OpenForTesting(window.RowsForTesting.Single(r => r.Name == "safe.url"));
                PumpUntil(() => safeOpen.IsCompleted, TimeSpan.FromSeconds(5));
                safeOpen.GetAwaiter().GetResult();
                Assert.Equal(["https://example.com/vault"], started);
                Assert.Empty(messages);

                var evilOpen = window.OpenForTesting(window.RowsForTesting.Single(r => r.Name == "evil.url"));
                PumpUntil(() => evilOpen.IsCompleted, TimeSpan.FromSeconds(5));
                evilOpen.GetAwaiter().GetResult();
                Assert.Equal(["https://example.com/vault"], started); // evil.url NEVER passed to StartFile!
                Assert.Single(messages);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                window.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
            }
        });
    }

    [Fact]
    public void SharedFoundation_Fix3_And_Fix4_Sanitizer_Scrubs_Windows_Sid_And_DiagnosticReport_Reflects_StoreLicense()
    {
        var settingsPath = Path.Combine(_root, "fix34-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings { Theme = AppTheme.Light, Vaults = [] }.Save();

        var logDir = Directory.CreateDirectory(Path.Combine(_root, "fix34-logs")).FullName;
        var todayLog = Path.Combine(logDir, $"CryptDrive-{DateTime.Now:yyyy-MM-dd}.log");
        File.WriteAllText(todayLog,
            "2026-12-17 10:00:00 [99] Removed old Explorer registration CryptDrive!S-1-5-21-3623811015-3361044348-30300820-1013!ABCDEF1234567890.\r\n",
            new UTF8Encoding(false));

        // Fix 3: Both local/AD (S-1-5-21-...) and Entra ID (S-1-12-1-...) Windows user SIDs are scrubbed to <sid>.
        var scrubbers = CryptDriveWindow.BuildDiagnosticScrubbers(new AppSettings());
        var scrubbed = CryptDriveWindow.SanitizeDiagnosticLine(
            "SyncRoot CryptDrive!S-1-5-21-3623811015-3361044348-30300820-1013!ABCDEF1234567890",
            scrubbers);
        Assert.Contains("<sid>", scrubbed);
        Assert.DoesNotContain("S-1-5-21-", scrubbed, StringComparison.OrdinalIgnoreCase);

        var scrubbedEntra = CryptDriveWindow.SanitizeDiagnosticLine(
            "SyncRoot CryptDrive!S-1-12-1-2492184928-1153928174-3192847510-1001!FEDCBA9876543210",
            scrubbers);
        Assert.Contains("<sid>", scrubbedEntra);
        Assert.DoesNotContain("S-1-12-1-", scrubbedEntra, StringComparison.OrdinalIgnoreCase);

        // Fix 4: Edition reflects StoreLicense.IsLicensed ("Full" vs "Unlicensed").
        var previousLicense = StoreLicense.LicensedForTesting.Value;
        try
        {
            StoreLicense.LicensedForTesting.Value = false;
            var unlicensedReport = CryptDriveWindow.BuildDiagnosticReport(logDir);
            Assert.Contains("Edition: Unlicensed)", unlicensedReport);
            Assert.DoesNotContain("Edition: Trial)", unlicensedReport);
            Assert.DoesNotContain("S-1-5-21-", unlicensedReport);
            Assert.Contains("<sid>", unlicensedReport);

            StoreLicense.LicensedForTesting.Value = true;
            var fullReport = CryptDriveWindow.BuildDiagnosticReport(logDir);
            Assert.Contains("Edition: Full)", fullReport);
        }
        finally
        {
            StoreLicense.LicensedForTesting.Value = previousLicense;
        }
    }

    [Fact]
    public async Task Round2_MoveCoreAsync_Invalidates_Source_Descendant_Epochs_Preventing_Stale_Child_Listing()
    {
        var handler = new Round2DriveHandler();
        var dirA = handler.AddItem("dirA", "A", Round2DriveHandler.RootId, isFolder: true);
        var dirB = handler.AddItem("dirB", "B", dirA.Id, isFolder: true);
        var doc1 = handler.AddItem("doc1", "doc.c9r", dirB.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r2-move-token.txt")
        };

        // Pre-resolve A and A/B into cache.
        Assert.NotNull(await storage.FindAsync("A/B"));

        // Gate the first whole listing of dirB ("A/B").
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains($"'{dirB.Id}' in parents", StringComparison.Ordinal) && !req.Query.Contains("and name =", StringComparison.Ordinal),
            listStarted, releaseList);

        var staleListTask = storage.ListAsync("A/B");
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(staleListTask.IsCompleted);

        // Concurrently move A -> C while ListAsync("A/B") is in flight.
        await storage.MoveAsync("A", "C");

        // Release the pre-move listing of dirB; epoch mismatch must stop it from committing under "A/B" or corrupting _paths.
        releaseList.TrySetResult();
        var staleResult = await staleListTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(staleResult);
        Assert.Null(await storage.FindAsync("A/B/doc.c9r"));

        // C/B/doc.c9r is intact and change-feed lookup for doc1 maps to "C/B", never "A/B".
        var movedDoc = await storage.FindAsync("C/B/doc.c9r");
        Assert.NotNull(movedDoc);
        Assert.Equal(doc1.Id, movedDoc.ObjectId);
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None)); // initialize token
        handler.RecordChange(doc1.Id);
        var changedFolders = await storage.ChangedFoldersAsync(CancellationToken.None);
        Assert.NotNull(changedFolders);
        Assert.Contains("C/B", changedFolders);
        Assert.DoesNotContain("A/B", changedFolders);
    }

    [Fact]
    public async Task Round2_Parent_Listing_Folder_Replacement_Invalidates_InFlight_Child_Listing()
    {
        var handler = new Round2DriveHandler();
        var dOld = handler.AddItem("dOld", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("old1", "old.c9r", dOld.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r2-replace-token.txt")
        };

        Assert.NotNull(await storage.FindAsync("D"));

        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseList = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains($"'{dOld.Id}' in parents", StringComparison.Ordinal) && !req.Query.Contains("and name =", StringComparison.Ordinal),
            listStarted, releaseList);

        var staleChildList = storage.ListAsync("D");
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Remotely replace D (dOld) with a brand-new folder dNew containing new.c9r.
        handler.RemoveItem(dOld.Id);
        var dNew = handler.AddItem("dNew", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("new1", "new.c9r", dNew.Id, isFolder: false);

        // Parent listing observes D replaced with dNew -> must bump D's epoch even with bumpParentEpoch=false.
        var rootEntries = await storage.ListAsync("");
        Assert.Contains(rootEntries, e => e.Name == "D" && e.ObjectId == dNew.Id);

        // Release old listing of dOld: must detect epoch mismatch, retry against dNew, and never cache old.c9r.
        releaseList.TrySetResult();
        var result = await staleChildList.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["new.c9r"], result.Select(e => e.Name).ToArray());
        Assert.Null(await storage.FindAsync("D/old.c9r"));
        Assert.NotNull(await storage.FindAsync("D/new.c9r"));
    }

    [Fact]
    public async Task Round2_Forgotten_ItemAsync_Superseded_By_Concurrent_Write_Never_Clobbers_New_Item()
    {
        var handler = new Round2DriveHandler();
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r2-forgotten-token.txt")
        };

        Assert.NotNull(await storage.FindAsync(""));
        storage.Forget("target.c9r");

        // Gate ONLY the first by-name lookup for target.c9r (from Thread 1).
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseLookup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains("and name = 'target.c9r'", StringComparison.Ordinal),
            lookupStarted, releaseLookup);

        var staleFindTask = storage.FindAsync("target.c9r");
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(staleFindTask.IsCompleted);

        // Thread 2 writes target.c9r (bumps _forgotten stamp, resolves it, uploads, and calls Remember).
        await storage.WriteAllBytesAsync("target.c9r", Encoding.UTF8.GetBytes("fresh-content"));

        // Release Thread 1's superseded pre-write NamedNowAsync (which captured empty snapshot []).
        releaseLookup.TrySetResult();
        var staleFindResult = await staleFindTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Thread 1 must NOT clobber _items["target.c9r"] with null, and must return the live written item.
        Assert.NotNull(staleFindResult);
        Assert.Equal("target.c9r", staleFindResult.Name);
        var afterFind = await storage.FindAsync("target.c9r");
        Assert.NotNull(afterFind);
        Assert.Equal(staleFindResult.ObjectId, afterFind.ObjectId);
    }

    [Fact]
    public async Task Round2_AskedNow_Does_Not_Bump_Parent_Epoch_DirEpoch_Bounded_And_ListMany_Falls_Back_To_ListAsync()
    {
        var handler = new Round2DriveHandler();
        var sub = handler.AddItem("sub1", "sub", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("f1", "existing.c9r", sub.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r2-epoch-token.txt")
        };

        // List "sub" so it is cached, then check that an in-flight Read/Ask without change does not bump sub's epoch.
        var initial = await storage.ListAsync("sub");
        Assert.Equal(["existing.c9r"], initial.Select(e => e.Name).ToArray());
        var epochBefore = storage.DirEpochForTesting("sub");

        // Trigger Asked.NowAsync on an existing file via MutateAsync with a conflicting Write (expecting absence) ->
        // Asked.NowAsync runs MarkForgotten + ItemAsync, finds no change, returns Conflict without mutating Drive:
        // parent "sub" epoch MUST NOT advance!
        var conflict = await storage.MutateAsync(
            new StorageTarget("sub/existing.c9r", ObjectId: null, ParentId: null, ExpectedName: "existing.c9r", Version: null),
            new StorageMutation.Write(3, null, s => s.WriteAsync("abc"u8.ToArray()).AsTask()),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, conflict.Outcome);
        Assert.Equal(epochBefore, storage.DirEpochForTesting("sub"));

        // Verify _dirEpoch hard cap (4,096) via _globalEpoch rollover.
        for (var i = 0; i < 4_200; i++)
            storage.Forget($"dir-{i}");
        Assert.True(storage.DirEpochCountForTesting <= 4_096, $"Expected _dirEpoch <= 4096, got {storage.DirEpochCountForTesting}");

        // Verify Fable L-1: ListManyAsync falls back unconditionally to ListAsync when a folder is Forgotten mid-flight.
        storage.Forget("sub");
        var togetherStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseTogether = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains($"'{sub.Id}' in parents", StringComparison.Ordinal) && !req.Query.Contains("and name =", StringComparison.Ordinal),
            togetherStarted, releaseTogether);

        var listManyTask = storage.ListManyAsync(["sub"]);
        await togetherStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Concurrently Forget("sub") while ListTogetherAsync is in flight so _items["sub"] is removed and epoch advances.
        storage.Forget("sub");
        releaseTogether.TrySetResult();

        var many = await listManyTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(many.TryGetValue("sub", out var subEntries));
        Assert.Equal(["existing.c9r"], subEntries.Select(e => e.Name).ToArray());
    }

    [Fact]
    public void Round2_SystemPrograms_Rejects_Ntfs_Ads_And_Decodes_Cp932_Japanese_Url()
    {
        var dir = Directory.CreateDirectory(Path.Combine(_root, "r2-ads-cp932")).FullName;

        // ADS classification and fail-closed rejection (Astra MEDIUM-03).
        Assert.True(SystemPrograms.IsInternetShortcutPath("foo.url::$DATA"));
        Assert.True(SystemPrograms.IsInternetShortcutPath(@"C:\dir\foo.url:stream"));
        Assert.True(SystemPrograms.IsInternetShortcutPath(@"\\?\C:\dir\foo.url::$DATA"));
        Assert.True(SystemPrograms.HasAlternateDataStreamOrSchemeColon(@"C:\dir\doc.txt:evil"));
        Assert.False(SystemPrograms.HasAlternateDataStreamOrSchemeColon(@"C:\dir\doc.txt"));
        Assert.False(SystemPrograms.HasAlternateDataStreamOrSchemeColon(@"\\?\C:\dir\doc.txt"));
        Assert.False(SystemPrograms.HasAlternateDataStreamOrSchemeColon(@"\\?\UNC\server\share\doc.txt"));

        var validPath = Path.Combine(dir, "valid.url");
        File.WriteAllText(validPath, "[InternetShortcut]\r\nURL=https://example.com/ok\r\n", new UTF8Encoding(false));
        Assert.False(SystemPrograms.TryReadSafeHttpsShortcut(validPath + "::$DATA", out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget(validPath + "::$DATA", out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget(Path.Combine(dir, "doc.txt:evil"), out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget("http://example.com/plain", out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget(@"file://\\attacker\share\x", out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget("search-ms:query=pw", out _));
        Assert.False(SystemPrograms.TryResolveSafeLaunchTarget("https://user:pass@example.com/", out _));

        // Literal U+FFFD replacement character must be rejected (Opus L-3).
        var fffdPath = Path.Combine(dir, "fffd.url");
        File.WriteAllText(fffdPath, "[InternetShortcut]\r\nURL=https://example.com/\uFFFD\r\n", new UTF8Encoding(false));
        Assert.False(SystemPrograms.TryReadSafeHttpsShortcut(fffdPath, out _));

        // CP932 / active ANSI fallback for non-UTF-8 Japanese .url file (Opus L-3).
        var ansi = CodePagesEncodingProvider.Instance.GetEncoding(0);
        if (ansi is not null && ansi.CodePage == 932)
        {
            var cp932Path = Path.Combine(dir, "jp-cp932.url");
            var cp932Bytes = ansi.GetBytes("[InternetShortcut]\r\nURL=https://example.com/日本語\r\n");
            File.WriteAllBytes(cp932Path, cp932Bytes);
            Assert.True(SystemPrograms.TryReadSafeHttpsShortcut(cp932Path, out var decodedUrl));
            Assert.Equal("https://example.com/%E6%97%A5%E6%9C%AC%E8%AA%9E", decodedUrl);
            Assert.DoesNotContain('\uFFFD', decodedUrl);
        }
    }

    [Fact]
    public async Task Round2_VaultExplorerWindow_Url_Dialog_And_PostAwait_Lock_Suppression()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "r2-exp-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var safeUrlBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=https://example.com/ok\r\n");
        var httpUrlBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=http://example.com/plain\r\n");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("safe.url", new MemoryStream(safeUrlBytes));
            await open.WriteAsync("insecure.url", new MemoryStream(httpUrlBytes));
        }
        var vault = new VaultProfile { Id = "vlt-r2-url", Name = "R2UrlTest", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "r2-exp-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            var messages = new List<string>();
            window.StartFile = started.Add;
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } close)
                {
                    messages.Add(string.Join(" ", Texts(dialog)));
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var load = window.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                load.GetAwaiter().GetResult();

                // 1) Unlocked http:// .url shows the unified https://-only explanation dialog (Fable M-2).
                var openBad = window.OpenForTesting(window.RowsForTesting.Single(r => r.Name == "insecure.url"));
                PumpUntil(() => openBad.IsCompleted, TimeSpan.FromSeconds(5));
                openBad.GetAwaiter().GetResult();
                Assert.Empty(started);
                Assert.Single(messages);
                Assert.Contains("ファイルを開けませんでした", messages[0]);
                Assert.Contains("安全のため、インターネット ショートカット（.url）は有効な https:// リンクのみ開けます。", messages[0]);

                // 2) Locking the vault during LaunchOpenedFileAsync's Task.Run suppresses StartFile for safe.url (Astra HIGH-03).
                messages.Clear();
                window.BeforeResolveLaunchTargetForTesting = () => NativeUnlock.Lock(vault);
                var openSafeWhileLocking = window.OpenForTesting(window.RowsForTesting.Single(r => r.Name == "safe.url"));
                PumpUntil(() => openSafeWhileLocking.IsCompleted, TimeSpan.FromSeconds(5));
                openSafeWhileLocking.GetAwaiter().GetResult();
                Assert.Empty(started);
                Assert.Empty(messages);

                // 3) Re-unlock and lock during Task.Run for insecure.url: suppresses error dialog too (Fable M-1).
                window.BeforeResolveLaunchTargetForTesting = null;
                NativeUnlock.Unlock(vault, key, remember: false);
                var reload = window.LoadForTesting();
                PumpUntil(() => reload.IsCompleted, TimeSpan.FromSeconds(5));
                reload.GetAwaiter().GetResult();

                window.BeforeResolveLaunchTargetForTesting = () => NativeUnlock.Lock(vault);
                var openBadWhileLocking = window.OpenForTesting(window.RowsForTesting.Single(r => r.Name == "insecure.url"));
                PumpUntil(() => openBadWhileLocking.IsCompleted, TimeSpan.FromSeconds(5));
                openBadWhileLocking.GetAwaiter().GetResult();
                Assert.Empty(started);
                Assert.Empty(messages);
            }
            finally
            {
                window.BeforeResolveLaunchTargetForTesting = null;
                Dialogs.ShowForTesting = null;
                window.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
            }
        });
    }

    // ---------------------------------------------------------------- Round-3 Final Knock-Out Regressions

    [Fact]
    public async Task Round3_Astra_High01_ListNow_FolderReplacedBeforeSnapshot_NeverPairsOldFolderIdWithNewEpoch()
    {
        var handler = new Round2DriveHandler();
        var dOld = handler.AddItem("dOld", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("old1", "old.c9r", dOld.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r3-high01-token.txt")
        };

        Assert.NotNull(await storage.FindAsync(""));
        storage.Forget("D");

        // Gate attempt 0 and attempt 1 of ItemAsync("D")'s by-name lookup while "D" is forgotten/replaced
        // before ListNowAsync snapshots (folder.Id, expectedEpoch).
        var lookup0Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup0Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(req => req.Method == HttpMethod.Get && req.Query.Contains("and name = 'D'", StringComparison.Ordinal), lookup0Started, lookup0Release);
        handler.GateOnce(req => req.Method == HttpMethod.Get && req.Query.Contains("and name = 'D'", StringComparison.Ordinal), lookup1Started, lookup1Release);

        var listTask = storage.ListAsync("D");
        await lookup0Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Advance stamp while attempt 0 is in flight so attempt 0 retries -> attempt 1 (still seeing dOld snapshot).
        storage.Forget("D");
        lookup0Release.TrySetResult();

        await lookup1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        // Now replace dOld -> dNew remotely AND advance stamp again: exhausted invalidated lookup must fail with
        // DirectoryChangingException instead of returning transient dOld or pairing dOld with dNew's epoch.
        handler.RemoveItem(dOld.Id);
        var dNew = handler.AddItem("dNew", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("new1", "new.c9r", dNew.Id, isFolder: false);
        storage.Forget("D");
        lookup1Release.TrySetResult();

        await Assert.ThrowsAsync<DirectoryChangingException>(() => listTask.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(0, handler.GetListCallsForParent(dOld.Id));

        var entries = await storage.ListAsync("D");
        Assert.Equal(["new.c9r"], entries.Select(e => e.Name).ToArray());
        Assert.Null(await storage.FindAsync("D/old.c9r"));
        Assert.NotNull(await storage.FindAsync("D/new.c9r"));
    }

    [Fact]
    public async Task Round3_Astra_High02_And_Fable_F3_Forgotten_Write_And_Ancestor_Forget_Consistency()
    {
        var handler = new Round2DriveHandler();
        var doc = handler.AddItem("doc1", "doc.c9r", Round2DriveHandler.RootId, isFolder: false);
        var p1 = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("x1", "x.c9r", p1.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r3-high02-token.txt")
        };

        Assert.NotNull(await storage.FindAsync("doc.c9r"));

        // Part A (Astra HIGH-02): WriteAllBytesAsync starts upload, THEN Forget("doc.c9r") + slow FindAsync("doc.c9r")
        // starts before the upload finishes Remember("doc.c9r", v2). Remember MUST clear _forgotten so the slow pre-write
        // NamedNowAsync returning v1 can NEVER overwrite v2.
        var patchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var patchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(req => req.Method == HttpMethod.Patch && req.Path.Contains("/upload/drive/v3/files", StringComparison.Ordinal), patchStarted, patchRelease);

        var newBytes = Encoding.UTF8.GetBytes("brand-new-v2-bytes");
        var writeTask = storage.WriteAllBytesAsync("doc.c9r", newBytes);
        await patchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        storage.Forget("doc.c9r");
        var staleLookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleLookupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(req => req.Method == HttpMethod.Get && req.Query.Contains("and name = 'doc.c9r'", StringComparison.Ordinal), staleLookupStarted, staleLookupRelease);

        var slowFindTask = storage.FindAsync("doc.c9r");
        await staleLookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Complete the upload -> Remember("doc.c9r", v2) clears _forgotten["doc.c9r"].
        patchRelease.TrySetResult();
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));

        // Release stale pre-write NamedNowAsync (which captured v1, size=4).
        staleLookupRelease.TrySetResult();
        var slowFindResult = await slowFindTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(slowFindResult);
        Assert.Equal(doc.Id, slowFindResult.ObjectId);
        Assert.Equal(newBytes.Length, slowFindResult.Size);

        var cachedAfter = await storage.FindAsync("doc.c9r");
        Assert.NotNull(cachedAfter);
        Assert.Equal(newBytes.Length, cachedAfter.Size);

        // Part B (Fable F-3): Ancestor Forget("P") while forgotten child FindAsync("P/x.c9r") is in flight clears both
        // _forgotten["P/x.c9r"] and _items["P/x.c9r"]; ItemAsync must re-resolve parent "P" and retry instead of
        // returning a false null.
        Assert.NotNull(await storage.FindAsync("P/x.c9r"));
        storage.Forget("P/x.c9r");
        var childLookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var childLookupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains($"'{p1.Id}' in parents", StringComparison.Ordinal) && req.Query.Contains("and name = 'x.c9r'", StringComparison.Ordinal),
            childLookupStarted, childLookupRelease);

        var childFindTask = storage.FindAsync("P/x.c9r");
        await childLookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem(p1.Id);
        var p2 = handler.AddItem("p2", "P", Round2DriveHandler.RootId, isFolder: true);
        var x2 = handler.AddItem("x2", "x.c9r", p2.Id, isFolder: false);
        x2.Size = 9;
        storage.Forget("P");

        childLookupRelease.TrySetResult();
        var foundAfterAncestorForget = await childFindTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(foundAfterAncestorForget);
        Assert.Equal("x2", foundAfterAncestorForget.ObjectId);
        Assert.Equal(9, foundAfterAncestorForget.Size);
    }

    [Fact]
    public async Task Round3_Astra_Medium02_Fable_F1_F2_Transient_Prefers_Fresher_Cache_And_ListMany_Atomic_Snapshot()
    {
        var handler = new Round2DriveHandler();
        var f1 = handler.AddItem("f1", "file.c9r", Round2DriveHandler.RootId, isFolder: false);
        var dirA = handler.AddItem("dirA", "A", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("a1", "a1.c9r", dirA.Id, isFolder: false);
        handler.AddItem("a2", "a2.c9r", dirA.Id, isFolder: false);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r3-med02-token.txt")
        };

        Assert.NotNull(await storage.FindAsync("file.c9r"));

        // Part A (Astra MEDIUM-02 / Fable F-1): Exhaust MaxListEpochRetries (4 attempts total) so ListNowAsync falls
        // into BuildTransientEntriesLocked with a stale v1 snapshot while _items["file.c9r"] already holds v2 (size=11).
        var gates = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in gates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get && req.Query.Contains($"'{Round2DriveHandler.RootId}' in parents", StringComparison.Ordinal) && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var listTask = storage.ListAsync("");
        var v2Bytes = Encoding.UTF8.GetBytes("newer-v2-11");
        for (var i = 0; i < 4; i++)
        {
            await gates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            if (i < 3)
            {
                // Bump root epoch on attempts 0..2 without touching file.c9r yet so attempt 3 still snapshots v1 (size=4).
                storage.Forget($"bump-{i}.c9r");
            }
            else
            {
                // On attempt 3 (after v1 snapshot is captured), overwrite file.c9r to v2 (size=11, version=2) AND bump epoch.
                await storage.WriteAllBytesAsync("file.c9r", v2Bytes);
            }
            gates[i].Release.TrySetResult();
        }

        var transientEntries = await listTask.WaitAsync(TimeSpan.FromSeconds(5));
        var fileEntry = Assert.Single(transientEntries, e => e.Name == "file.c9r");
        Assert.Equal(f1.Id, fileEntry.ObjectId);
        Assert.Equal(v2Bytes.Length, fileEntry.Size);

        // Part B (Astra MEDIUM-04 / Fable F-2): Concurrent ListManyAsync alongside rapid MoveAsync/Forget never returns
        // torn empty results for folder "A".
        Assert.Equal(2, (await storage.ListAsync("A")).Count);
        using var cts = new CancellationTokenSource();
        var mutator = Task.Run(async () =>
        {
            var renamed = false;
            for (var i = 0; i < 12; i++)
            {
                if (!renamed) await storage.MoveAsync("A/a1.c9r", "A/a1_alt.c9r");
                else await storage.MoveAsync("A/a1_alt.c9r", "A/a1.c9r");
                renamed = !renamed;
            }
        });
        for (var i = 0; i < 20; i++)
        {
            var result = await storage.ListManyAsync(["A"]);
            Assert.True(result.TryGetValue("A", out var entries));
            Assert.Contains(entries, e => e.Name == "a2.c9r");
            Assert.True(entries.Count >= 2, $"Expected >= 2 entries in A, got {entries.Count}");
        }
        await mutator.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Round3_Astra_High03_And_Medium03_Rapid_LockUnlock_Suppresses_Explorer_Launch_And_CryptDriveWindow_Usb_Fallback()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "r3-lockunlock-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var safeUrlBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=https://example.com/ok\r\n");
        var httpUrlBytes = Encoding.UTF8.GetBytes("[InternetShortcut]\r\nURL=http://example.com/plain\r\n");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("safe.url", new MemoryStream(safeUrlBytes));
            await open.WriteAsync("insecure.url", new MemoryStream(httpUrlBytes));
        }
        var vault = new VaultProfile { Id = "vlt-r3-lu", Name = "R3LockUnlock", EncryptedFolder = vaultDir, UsbDriveMount = true };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "r3-lu-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            var prevLicensed = StoreLicense.LicensedForTesting.Value;
            StoreLicense.LicensedForTesting.Value = true;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            var messages = new List<string>();
            explorer.StartFile = started.Add;
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } close)
                {
                    messages.Add(string.Join(" ", Texts(dialog)));
                    close.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            var mainWindow = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            var explorerOpenedCount = 0;
            var mainStarted = new List<string>();
            var explorerHookCalls = 0;
            var usbHookCalls = 0;
            mainWindow.ShowExplorerForTesting = w => { explorerOpenedCount++; w.Close(); };
            mainWindow.StartFileForTesting = mainStarted.Add;
            try
            {
                // Part A (Astra HIGH-03): Rapid Lock + Unlock on background thread during VaultExplorerWindow .url launch
                // resolution suppresses BOTH safe launch and invalid-.url dialog even though HasKeyInMemory is true again.
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                load.GetAwaiter().GetResult();

                explorer.BeforeResolveLaunchTargetForTesting = () =>
                {
                    Interlocked.Increment(ref explorerHookCalls);
                    NativeUnlock.Lock(vault);
                    NativeUnlock.Unlock(vault, key, remember: false);
                };
                var openSafe = explorer.OpenForTesting(explorer.RowsForTesting.Single(r => r.Name == "safe.url"));
                PumpUntil(() => openSafe.IsCompleted, TimeSpan.FromSeconds(5));
                openSafe.GetAwaiter().GetResult();
                Assert.Equal(1, Volatile.Read(ref explorerHookCalls));
                Assert.Empty(started);
                Assert.Empty(messages);

                // Let OnUnlockChanged tear down stale session & reload at new epoch, then test rapid Lock+Unlock on insecure.url.
                explorer.BeforeResolveLaunchTargetForTesting = null;
                PumpUntil(() => explorer.RowsForTesting.Any(r => r.Name == "insecure.url"), TimeSpan.FromSeconds(5));
                explorer.BeforeResolveLaunchTargetForTesting = () =>
                {
                    Interlocked.Increment(ref explorerHookCalls);
                    NativeUnlock.Lock(vault);
                    NativeUnlock.Unlock(vault, key, remember: false);
                };
                var openBad = explorer.OpenForTesting(explorer.RowsForTesting.Single(r => r.Name == "insecure.url"));
                PumpUntil(() => openBad.IsCompleted, TimeSpan.FromSeconds(5));
                openBad.GetAwaiter().GetResult();
                Assert.Equal(2, Volatile.Read(ref explorerHookCalls));
                Assert.Empty(started);
                Assert.Empty(messages);

                // Part B (Astra MEDIUM-03): Locking (and rapid Lock+Unlock) during CryptDriveWindow.OpenVaultFileAsync's
                // USB existence check (File.Exists == false) MUST NOT fall through to OpenExplorer.
                mainWindow.ResolveMountedUsbFilePathForTesting = (_, rel) => Path.Combine(_root, "non-existent-usb", rel.Replace('/', '\\'));
                mainWindow.BeforeResolveUsbFileForTesting = () =>
                {
                    Interlocked.Increment(ref usbHookCalls);
                    NativeUnlock.Lock(vault);
                };
                var openUsbLock = mainWindow.OpenVaultFileAsync(vault.Id, "missing.txt");
                PumpUntil(() => openUsbLock.IsCompleted, TimeSpan.FromSeconds(5));
                openUsbLock.GetAwaiter().GetResult();
                Assert.Equal(1, Volatile.Read(ref usbHookCalls));
                Assert.Equal(0, explorerOpenedCount);
                Assert.Empty(mainStarted);

                NativeUnlock.Unlock(vault, key, remember: false);
                mainWindow.BeforeResolveUsbFileForTesting = () =>
                {
                    Interlocked.Increment(ref usbHookCalls);
                    NativeUnlock.Lock(vault);
                    NativeUnlock.Unlock(vault, key, remember: false);
                };
                var openUsbRapid = mainWindow.OpenVaultFileAsync(vault.Id, "missing.txt");
                PumpUntil(() => openUsbRapid.IsCompleted, TimeSpan.FromSeconds(5));
                openUsbRapid.GetAwaiter().GetResult();
                Assert.Equal(2, Volatile.Read(ref usbHookCalls));
                Assert.Equal(0, explorerOpenedCount);
                Assert.Empty(mainStarted);
            }
            finally
            {
                explorer.BeforeResolveLaunchTargetForTesting = null;
                mainWindow.BeforeResolveUsbFileForTesting = null;
                mainWindow.ResolveMountedUsbFilePathForTesting = null;
                Dialogs.ShowForTesting = null;
                explorer.Close();
                mainWindow.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
                StoreLicense.LicensedForTesting.Value = prevLicensed;
            }
        });
    }

    // ---------------------------------------------------------------- Round-4 shared-foundation convergence regressions

    [Fact]
    public async Task Round4_Astra_High01_High03_Fable_L1_Folder_Replacement_And_Duplicate_Copy_Change_Invalidate_Listed_And_Epoch()
    {
        var handler = new Round2DriveHandler();
        var dA = handler.AddItem("dA", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("old1", "old.c9r", dA.Id, isFolder: false);
        var dup1 = handler.AddItem("dup1", "Dup", Round2DriveHandler.RootId, isFolder: true);
        var dup2 = handler.AddItem("dup2", "Dup", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("c1", "from1.c9r", dup1.Id, isFolder: false);
        handler.AddItem("c2", "from2.c9r", dup2.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r4-high01-token.txt")
        };

        // Part A (Astra HIGH-01 / Fable L-1): Replacing a listed folder D (dA -> dB) via parent re-list clears _listed["D"].
        Assert.Equal(["old.c9r"], (await storage.ListAsync("D")).Select(e => e.Name).ToArray());
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));

        handler.RemoveItem(dA.Id);
        handler.RemoveItem("old1");
        var dB = handler.AddItem("dB", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("new1", "new.c9r", dB.Id, isFolder: false);
        // Unrelated sibling change in root clears _listed[""] without calling Forget("D").
        var sib = handler.AddItem("sib1", "sib.c9r", Round2DriveHandler.RootId, isFolder: false);
        handler.RecordChange(sib.Id);
        await storage.ChangedFoldersAsync(CancellationToken.None);

        // Re-listing root updates _items["D"] from dA -> dB through RememberLocked (must clear _listed["D"]).
        await storage.ListAsync("");
        var foundNew = await storage.FindAsync("D/new.c9r");
        Assert.NotNull(foundNew);
        Assert.Equal("new1", foundNew.ObjectId);
        var many = await storage.ListManyAsync(["D"]);
        Assert.Equal(["new.c9r"], many["D"].Select(e => e.Name).ToArray());

        // Part B (Astra HIGH-03): Removing duplicate folder copy dup2 from Dup ([dup1, dup2] -> [dup1])
        // bumps Dup's epoch and rejects a suspended listing containing dup2's child.
        var initialDup = await storage.ListAsync("Dup");
        Assert.Equal(["from1.c9r", "from2.c9r"], initialDup.Select(e => e.Name).Order().ToArray());
        var epochBefore = storage.DirEpochForTesting("Dup");

        // Clear _listed["Dup"] via child forget (leaving _items["Dup"]=dup1 and _copies["Dup"]=[dup2] intact).
        storage.Forget("Dup/trigger.c9r");
        var dupListStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var dupListRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains("'dup1' in parents", StringComparison.Ordinal)
                && req.Query.Contains("'dup2' in parents", StringComparison.Ordinal),
            dupListStarted, dupListRelease);

        var dupListTask = storage.ListAsync("Dup");
        await dupListStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While the [dup1, dup2] listing is suspended, remove dup2 remotely and refresh root so RememberLocked sees [dup1] only.
        handler.RemoveItem(dup2.Id);
        handler.RemoveItem("c2");
        var sib2 = handler.AddItem("sib2", "sib2.c9r", Round2DriveHandler.RootId, isFolder: false);
        handler.RecordChange(sib2.Id);
        await storage.ChangedFoldersAsync(CancellationToken.None);
        await storage.ListAsync("");

        Assert.True(storage.DirEpochForTesting("Dup") > epochBefore);
        dupListRelease.TrySetResult();

        var afterDupRemoval = await dupListTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["from1.c9r"], afterDupRemoval.Select(e => e.Name).ToArray());
    }

    [Fact]
    public async Task Round4_Astra_High02_WriteAllBytes_Binds_To_Verified_Parent_When_Parent_Replaced_During_Preflight()
    {
        var handler = new Round2DriveHandler();
        var p1 = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r4-high02-token.txt")
        };

        Assert.NotNull(await storage.FindAsync("P"));

        var preflightStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preflightRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{p1.Id}' in parents", StringComparison.Ordinal)
                && req.Query.Contains("and name = 'x.c9r'", StringComparison.Ordinal),
            preflightStarted, preflightRelease);

        var writeTask = storage.WriteAllBytesAsync("P/x.c9r", Encoding.UTF8.GetBytes("payload-under-p2"));
        await preflightStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Replace parent P (p1 -> p2) and Forget("P") while Asked.NowAsync preflight is suspended.
        handler.RemoveItem(p1.Id);
        var p2 = handler.AddItem("p2", "P", Round2DriveHandler.RootId, isFolder: true);
        storage.Forget("P");

        preflightRelease.TrySetResult();
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Empty(handler.ChildrenOf(p1.Id));
        var p2Child = Assert.Single(handler.ChildrenOf(p2.Id));
        Assert.Equal("x.c9r", p2Child.Name);

        var found = await storage.FindAsync("P/x.c9r");
        Assert.NotNull(found);
        Assert.Equal(p2.Id, found.ParentId);
    }

    [Fact]
    public async Task Round4_Opus_Medium1_Fable_M1_ItemAsync_Fallback_Caches_Child_And_List_Exhaustion_Throws_DirectoryChangingException()
    {
        var handler = new Round2DriveHandler();
        var p = handler.AddItem("p", "P", Round2DriveHandler.RootId, isFolder: true);
        var d = handler.AddItem("d", "D", p.Id, isFolder: true);
        handler.AddItem("inside", "inside.c9r", d.Id, isFolder: false);
        var dirF = handler.AddItem("dirF", "F", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("childF", "c.c9r", dirF.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r4-opmed1-token.txt")
        };

        // Part A (Opus MEDIUM-1): Un-listed parent P under continuous sibling mutations falls back to ItemAsync's
        // name-lookup path and caches P/D atomically so ListAsync("P/D") succeeds cleanly without a 36x list storm.
        Assert.NotNull(await storage.FindAsync("P"));
        var parentGates = Enumerable.Range(0, 8).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in parentGates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{p.Id}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var listChildTask = storage.ListAsync("P/D");
        for (var i = 0; i < parentGates.Length; i++)
        {
            await parentGates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget($"P/sib-{i}.c9r");
            parentGates[i].Release.TrySetResult();
        }

        var childEntries = await listChildTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["inside.c9r"], childEntries.Select(e => e.Name).ToArray());
        Assert.True(handler.GetListCallsForParent(p.Id) <= 10,
            $"Expected <= 10 list calls for P (cached fallback), got {handler.GetListCallsForParent(p.Id)}");

        // Part B (Fable M-1): Exhausting ListAsync("F") retries via concurrent Forget("F") throws DirectoryChangingException
        // instead of returning an empty listing [].
        Assert.NotNull(await storage.FindAsync("F"));
        var fGates = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in fGates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{dirF.Id}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var listFTask = storage.ListAsync("F");
        for (var i = 0; i < fGates.Length; i++)
        {
            await fGates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget("F");
            fGates[i].Release.TrySetResult();
        }

        await Assert.ThrowsAsync<DirectoryChangingException>(() => listFTask.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Round4_Astra_Medium02_Transient_List_Retains_Fresh_Replacement_Over_PreSnapshot_Cache()
    {
        var handler = new Round2DriveHandler();
        var oldA = handler.AddItem("idA", "target.c9r", Round2DriveHandler.RootId, isFolder: false);
        oldA.Size = 4;
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r4-med02-token.txt")
        };

        var cachedBefore = await storage.FindAsync("target.c9r");
        Assert.NotNull(cachedBefore);
        Assert.Equal("idA", cachedBefore.ObjectId);

        // Replace target.c9r remotely (idA -> idB) without touching local cache for target.c9r.
        handler.RemoveItem("idA");
        var newB = handler.AddItem("idB", "target.c9r", Round2DriveHandler.RootId, isFolder: false);
        newB.Size = 7;

        var gates = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in gates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{Round2DriveHandler.RootId}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var listTask = storage.ListAsync("");
        for (var i = 0; i < gates.Length; i++)
        {
            await gates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget($"unrelated-{i}.c9r");
            gates[i].Release.TrySetResult();
        }

        var entries = await listTask.WaitAsync(TimeSpan.FromSeconds(5));
        var target = Assert.Single(entries, e => e.Name == "target.c9r");
        Assert.Equal("idB", target.ObjectId);
        Assert.Equal(7, target.Size);
    }

    [Fact]
    public async Task Round4_Astra_Medium01_Rapid_LockUnlock_While_Opening_Does_Not_Share_Stale_Pending_Null()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "r4-open-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var open = new NativeVault(vaultDir, key))
            await open.WriteAsync("hello.txt", new MemoryStream(Encoding.UTF8.GetBytes("hi")));

        var vault = new VaultProfile { Id = "vlt-r4-open", Name = "R4Open", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "r4-open-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            var prevLicensed = StoreLicense.LicensedForTesting.Value;
            StoreLicense.LicensedForTesting.Value = true;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var firstOpenStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var firstOpenRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var openCalls = 0;
            explorer.WhileOpeningForTesting = async () =>
            {
                if (Interlocked.Increment(ref openCalls) == 1)
                {
                    firstOpenStarted.TrySetResult();
                    await firstOpenRelease.Task;
                }
            };
            try
            {
                var firstLoad = explorer.LoadForTesting();
                PumpUntil(() => firstOpenStarted.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.True(firstOpenStarted.Task.IsCompleted);

                // Rapid Lock + Unlock while the first open is still suspended must start a fresh open for the new LockToken.
                NativeUnlock.Lock(vault);
                NativeUnlock.Unlock(vault, key, remember: false);

                // The new unlocked reload must populate rows BEFORE the old suspended open even releases!
                PumpUntil(() => explorer.RowsForTesting.Any(r => r.Name == "hello.txt"), TimeSpan.FromSeconds(5));
                Assert.Equal(["hello.txt"], explorer.RowsForTesting.Select(r => r.Name).ToArray());

                firstOpenRelease.TrySetResult();
                PumpUntil(() => firstLoad.IsCompleted, TimeSpan.FromSeconds(5));
                firstLoad.GetAwaiter().GetResult();
                Assert.Equal(["hello.txt"], explorer.RowsForTesting.Select(r => r.Name).ToArray());
                Assert.True(Volatile.Read(ref openCalls) >= 2);
            }
            finally
            {
                firstOpenRelease.TrySetResult();
                explorer.WhileOpeningForTesting = null;
                explorer.Close();
                NativeUnlock.Lock(vault);
                GoogleAccount.SignedInForTesting.Value = null;
                StoreLicense.LicensedForTesting.Value = prevLicensed;
            }
        });
    }

    [Fact]
    public async Task Round4_Astra_A5_VaultReadStream_Follows_Standard_Seek_And_Position_Contract()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "r4-seek-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var data = Enumerable.Range(0, 16).Select(i => (byte)i).ToArray();
        using var vault = new NativeVault(vaultDir, key);
        await vault.WriteAsync("seek.bin", new MemoryStream(data));
        await vault.WriteAsync("empty.bin", new MemoryStream([]));

        var file = await vault.OpenFileAsync("seek.bin");
        await using (var stream = new VaultReadStream(vault, file))
        {
            Assert.Equal(16, stream.Length);
            Assert.Equal(26, stream.Seek(10, SeekOrigin.End));
            Assert.Equal(26, stream.Position);

            var buf = new byte[4];
            Assert.Equal(0, await stream.ReadAsync(buf));

            Assert.Equal(16, stream.Seek(-10, SeekOrigin.Current));
            Assert.Equal(16, stream.Position);
            Assert.Equal(12, stream.Seek(-4, SeekOrigin.Current));
            Assert.Equal(4, await stream.ReadAsync(buf));
            Assert.Equal(new byte[] { 12, 13, 14, 15 }, buf);

            Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
            Assert.Throws<IOException>(() => stream.Seek(-100, SeekOrigin.Current));
            Assert.Throws<IOException>(() => stream.Seek(-17, SeekOrigin.End));
            Assert.Throws<ArgumentOutOfRangeException>(() => stream.Position = -1);
        }

        var emptyFile = await vault.OpenFileAsync("empty.bin");
        await using (var emptyStream = new VaultReadStream(vault, emptyFile))
        {
            Assert.Equal(5, emptyStream.Seek(5, SeekOrigin.End));
            Assert.Equal(5, emptyStream.Position);
            Assert.Equal(0, await emptyStream.ReadAsync(new byte[4]));
        }
    }

    // ---------------------------------------------------------------- Round-5 shared-foundation final convergence regressions

    [Fact]
    public async Task Round5_Astra_High01_Upload_Finishing_After_Parent_Replacement_Does_Not_Contaminate_New_Parent_Cache()
    {
        var handler = new Round2DriveHandler();
        var p1 = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r5-high01-token.txt")
        };

        Assert.Equal("p1", (await storage.FindAsync("P"))!.ObjectId);

        var uploadStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var uploadRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Post && req.Path.Contains("/upload/drive/v3/files", StringComparison.Ordinal),
            uploadStarted, uploadRelease);

        var writeTask = storage.WriteAllBytesAsync("P/x.c9r", Encoding.UTF8.GetBytes("under-p1"));
        await uploadStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // While the POST to p1 is in flight, replace P (p1 -> p2) and refresh cache so _items["P"] = p2.
        handler.RemoveItem(p1.Id);
        var p2 = handler.AddItem("p2", "P", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("y1", "y.c9r", p2.Id, isFolder: false);
        storage.Forget("P");
        Assert.Equal("p2", (await storage.FindAsync("P"))!.ObjectId);

        uploadRelease.TrySetResult();
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));

        // The finished p1 upload MUST NOT contaminate p2's _items["P/x.c9r"].
        Assert.Null(await storage.FindAsync("P/x.c9r"));
        var listed = await storage.ListAsync("P");
        Assert.Equal(["y.c9r"], listed.Select(e => e.Name).ToArray());
    }

    [Fact]
    public async Task Round5_Astra_High02_Concurrent_Winner_Change_Never_Pairs_Stale_Item_With_Other_Winners_Copy_Or_Trashes_It()
    {
        var handler = new Round2DriveHandler();
        var md5A = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("AAA"))).ToLowerInvariant();
        var md5B = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("BBB"))).ToLowerInvariant();
        var itemA = handler.AddItem("idA", "doc.c9r", Round2DriveHandler.RootId, isFolder: false);
        itemA.Size = 3;
        itemA.Md5 = md5A;
        itemA.ModifiedTime = "2026-12-17T00:00:01.000Z";

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r5-high02-token.txt")
        };

        Assert.Equal("idA", (await storage.FindAsync("doc.c9r"))!.ObjectId);

        // Part A: Asked.NowAsync resolves idA atomically with Copies=[], then while PATCH idA is suspended,
        // another winner idB1 + copy idB2 (content BBB) takes over in cache. Completing PATCH idA MUST NOT trash idB2.
        var patchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var patchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Patch && req.Path.Contains("/upload/drive/v3/files/idA", StringComparison.Ordinal),
            patchStarted, patchRelease);

        var writeTask = storage.WriteAllBytesAsync("doc.c9r", Encoding.UTF8.GetBytes("updated-A"));
        await patchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var itemB1 = handler.AddItem("idB1", "doc.c9r", Round2DriveHandler.RootId, isFolder: false);
        itemB1.Size = 3;
        itemB1.Md5 = md5B;
        itemB1.ModifiedTime = "2026-12-17T00:00:10.000Z";
        var itemB2 = handler.AddItem("idB2", "doc.c9r", Round2DriveHandler.RootId, isFolder: false);
        itemB2.Size = 3;
        itemB2.Md5 = md5B;
        itemB2.ModifiedTime = "2026-12-17T00:00:09.000Z";

        await storage.ListAsync("");
        Assert.Equal("idB1", (await storage.FindAsync("doc.c9r"))!.ObjectId);

        patchRelease.TrySetResult();
        await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(handler.IsTrashed("idB2"));

        // Part B: While Asked.NowAsync's name lookup for doc.c9r is paused before committing, another thread
        // resolves doc.c9r to idB1 + copy idB2. Targeted MutateAsync expecting idA observes coherent (idB1, [idB2])
        // and returns Conflict without touching idB1 or idB2.
        storage.Forget("doc.c9r");
        var lookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Query.Contains("and name = 'doc.c9r'", StringComparison.Ordinal),
            lookupStarted, lookupRelease);

        var expectedA = new StorageTarget("doc.c9r", "idA", Round2DriveHandler.RootId, "doc.c9r", null);
        var mutateTask = storage.MutateAsync(expectedA, new StorageMutation.Write(4, null, s => s.WriteAsync(Encoding.UTF8.GetBytes("test")).AsTask()), CancellationToken.None);
        await lookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var fresh = await storage.FindAsync("doc.c9r");
        Assert.Equal("idB1", fresh!.ObjectId);

        lookupRelease.TrySetResult();
        var result = await mutateTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MutationOutcome.Conflict, result.Outcome);
        Assert.False(handler.IsTrashed("idB1"));
        Assert.False(handler.IsTrashed("idB2"));
    }

    [Fact]
    public async Task Round5_Astra_Medium01_Exhausted_Stale_Listing_Never_Resurrects_Remotely_Deleted_File_After_Newer_Listing()
    {
        var handler = new Round2DriveHandler();
        var dirD = handler.AddItem("d1", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("k1", "keep.c9r", dirD.Id, isFolder: false);
        handler.AddItem("del1", "deleted.c9r", dirD.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r5-med01-token.txt")
        };

        Assert.Equal("d1", (await storage.FindAsync("D"))!.ObjectId);

        // Sub-case A: Newer authoritative listing commits (confirming del1 gone) and stays live in _listed["D"].
        var gatesA = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in gatesA)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var staleTaskA = storage.ListAsync("D");
        for (var i = 0; i < 3; i++)
        {
            await gatesA[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget($"D/sibA-{i}.c9r");
            gatesA[i].Release.TrySetResult();
        }
        await gatesA[3].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem("del1");
        storage.Forget("D/sibA-3.c9r");
        var freshA = await storage.ListAsync("D");
        Assert.Equal(["keep.c9r"], freshA.Select(e => e.Name).ToArray());

        gatesA[3].Release.TrySetResult();
        var resultA = await staleTaskA.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["keep.c9r"], resultA.Select(e => e.Name).ToArray());

        // Sub-case B: Newer authoritative listing commits (confirming del2 gone), THEN _listed["D"] is cleared again.
        // The suspended 4th attempt MUST throw DirectoryChangingException rather than resurrecting deleted2.c9r.
        handler.AddItem("del2", "deleted2.c9r", dirD.Id, isFolder: false);
        storage.Forget("D/reset.c9r");
        var gatesB = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in gatesB)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var staleTaskB = storage.ListAsync("D");
        for (var i = 0; i < 3; i++)
        {
            await gatesB[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget($"D/sibB-{i}.c9r");
            gatesB[i].Release.TrySetResult();
        }
        await gatesB[3].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem("del2");
        storage.Forget("D/sibB-3.c9r");
        var freshB = await storage.ListAsync("D");
        Assert.Equal(["keep.c9r"], freshB.Select(e => e.Name).ToArray());
        storage.Forget("D/sibB-4.c9r");

        gatesB[3].Release.TrySetResult();
        await Assert.ThrowsAsync<DirectoryChangingException>(() => staleTaskB.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Round5_Astra_Medium02_Fable_L1_Double_Invalidated_Name_Lookup_Throws_DirectoryChangingException_Instead_Of_Empty_Or_Null()
    {
        var handler = new Round2DriveHandler();
        var dirD = handler.AddItem("d1", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("in1", "inside.c9r", dirD.Id, isFolder: false);
        var dirP = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("x1", "x.c9r", dirP.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r5-med02-token.txt")
        };

        Assert.Equal("d1", (await storage.FindAsync("D"))!.ObjectId);
        Assert.Equal("p1", (await storage.FindAsync("P"))!.ObjectId);

        // Part A (Astra MEDIUM-02): Double-invalidated Forget("D") during ListAsync("D") throws DirectoryChangingException instead of returning [].
        storage.Forget("D");
        var dGates = Enumerable.Range(0, 2).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in dGates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{Round2DriveHandler.RootId}' in parents", StringComparison.Ordinal)
                    && req.Query.Contains("and name = 'D'", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var listTask = storage.ListAsync("D");
        for (var i = 0; i < dGates.Length; i++)
        {
            await dGates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget("D");
            dGates[i].Release.TrySetResult();
        }
        await Assert.ThrowsAsync<DirectoryChangingException>(() => listTask.WaitAsync(TimeSpan.FromSeconds(5)));

        // Part B (Fable L-1): Double-invalidated parent Forget("P") during FindAsync("P/x.c9r") throws DirectoryChangingException instead of returning null.
        storage.Forget("P/x.c9r");
        var pGates = Enumerable.Range(0, 2).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in pGates)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{dirP.Id}' in parents", StringComparison.Ordinal)
                    && req.Query.Contains("and name = 'x.c9r'", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var findTask = storage.FindAsync("P/x.c9r");
        for (var i = 0; i < pGates.Length; i++)
        {
            await pGates[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget("P");
            pGates[i].Release.TrySetResult();
        }
        await Assert.ThrowsAsync<DirectoryChangingException>(() => findTask.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    // ---------------------------------------------------------------- Round-6 shared-foundation final knock-out regressions

    [Fact]
    public async Task Round6_Fable_M1_Large_Batch_ListTogether_Exceeding_4096_Folders_Commits_All_Without_GlobalEpoch_Invalidation()
    {
        const int folderCount = 4_200;
        var handler = new Round2DriveHandler();
        var folderPaths = new string[folderCount];
        var folderIds = new string[folderCount];
        for (var i = 0; i < folderCount; i++)
        {
            var id = $"d{i:D4}";
            var name = $"dir-{i:D4}";
            handler.AddItem(id, name, Round2DriveHandler.RootId, isFolder: true);
            handler.AddItem($"f{i:D4}", $"file-{i:D4}.c9r", id, isFolder: false);
            folderPaths[i] = name;
            folderIds[i] = id;
        }

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r6-fable-m1-token.txt")
        };

        // Pre-list root once so every folder id is resolved before the batch ListManyAsync call.
        var rootEntries = await storage.ListAsync("");
        Assert.Equal(folderCount, rootEntries.Count);

        var firstBatch = await storage.ListManyAsync(folderPaths);
        Assert.Equal(folderCount, firstBatch.Count);
        for (var i = 0; i < folderCount; i++)
        {
            Assert.True(firstBatch.TryGetValue(folderPaths[i], out var entries));
            var only = Assert.Single(entries);
            Assert.Equal($"file-{i:D4}.c9r", only.Name);
            Assert.Equal(1, handler.GetListCallsForParent(folderIds[i]));
        }

        // Second ListManyAsync must be served 100% from _listed with zero additional files.list calls.
        var secondBatch = await storage.ListManyAsync(folderPaths);
        Assert.Equal(folderCount, secondBatch.Count);
        for (var i = 0; i < folderCount; i++)
            Assert.Equal(1, handler.GetListCallsForParent(folderIds[i]));
    }

    [Fact]
    public async Task Round6_Astra_High01_Move_SourceParentReplacedDuringDestinationLookup_NeverTrashesReplacementParentsCopy()
    {
        var handler = new Round2DriveHandler();
        var md5A = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("AAA"))).ToLowerInvariant();
        var md5B = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("BBB"))).ToLowerInvariant();
        var p1 = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        var q1 = handler.AddItem("q1", "Q", Round2DriveHandler.RootId, isFolder: true);
        var a1 = handler.AddItem("idA", "x.c9r", p1.Id, isFolder: false);
        a1.Size = 3;
        a1.Md5 = md5A;
        a1.ModifiedTime = "2026-12-17T00:00:01.000Z";

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r6-astra-high01-token.txt")
        };

        Assert.Single(await storage.ListAsync("P"));
        Assert.Equal("q1", (await storage.FindAsync("Q"))!.ObjectId);

        // Suspend MoveAsync("P/x.c9r", "Q/x.c9r") during destination Asked.NowAsync lookup in Q.
        var destLookupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var destLookupRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{q1.Id}' in parents", StringComparison.Ordinal)
                && req.Query.Contains("and name = 'x.c9r'", StringComparison.Ordinal),
            destLookupStarted, destLookupRelease);

        var moveTask = storage.MoveAsync("P/x.c9r", "Q/x.c9r");
        await destLookupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Replace source parent P (p1 -> p2) with winner B1 + identical-content duplicate B2 and populate cache.
        handler.RemoveItem(p1.Id);
        var p2 = handler.AddItem("p2", "P", Round2DriveHandler.RootId, isFolder: true);
        var b1 = handler.AddItem("idB1", "x.c9r", p2.Id, isFolder: false);
        b1.Size = 3;
        b1.Md5 = md5B;
        b1.ModifiedTime = "2026-12-17T00:00:10.000Z";
        var b2 = handler.AddItem("idB2", "x.c9r", p2.Id, isFolder: false);
        b2.Size = 3;
        b2.Md5 = md5B;
        b2.ModifiedTime = "2026-12-17T00:00:09.000Z";
        storage.Forget("P");
        var listedP2 = await storage.ListAsync("P");
        Assert.Equal("idB1", Assert.Single(listedP2).ObjectId);

        // Release destination lookup: MoveCoreAsync must NOT trash B2 belonging to replacement parent p2.
        destLookupRelease.TrySetResult();
        await moveTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(handler.ChildrenOf(q1.Id), item => item.Id == "idA");
        Assert.False(handler.IsTrashed("idB1"));
        Assert.False(handler.IsTrashed("idB2"));
    }

    [Fact]
    public async Task Round6_Astra_Medium01ab_SameEpoch_Batch_Commit_And_PostForget_Watermark_Never_Resurrect_Deleted_File()
    {
        var handler = new Round2DriveHandler();
        var dirD = handler.AddItem("d1", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("k1", "keep.c9r", dirD.Id, isFolder: false);
        handler.AddItem("gA1", "goneA1.c9r", dirD.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r6-astra-med01ab-token.txt")
        };

        Assert.Equal("d1", (await storage.FindAsync("D"))!.ObjectId);

        // Part A1 (MEDIUM-01a): ListManyAsync commits deletion at the SAME epoch while ListAsync("D") is suspended.
        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                && !req.Query.Contains("and name =", StringComparison.Ordinal),
            listStarted, listRelease);

        var staleListTask = storage.ListAsync("D");
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem("gA1");
        var epochBeforeBatch = storage.DirEpochForTesting("D");
        var batchFresh = await storage.ListManyAsync(["D"]);
        Assert.Equal(["keep.c9r"], batchFresh["D"].Select(e => e.Name).ToArray());
        Assert.Equal(epochBeforeBatch, storage.DirEpochForTesting("D"));

        listRelease.TrySetResult();
        var staleListResult = await staleListTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["keep.c9r"], staleListResult.Select(e => e.Name).ToArray());
        Assert.Null(await storage.FindAsync("D/goneA1.c9r"));

        // Part A2 (MEDIUM-01a reverse): ListAsync commits deletion at the SAME epoch while ListManyAsync(["D"]) is suspended.
        handler.AddItem("gA2", "goneA2.c9r", dirD.Id, isFolder: false);
        storage.Forget("D/reset-a2.c9r");
        var batchStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var batchRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                && !req.Query.Contains("and name =", StringComparison.Ordinal),
            batchStarted, batchRelease);

        var staleBatchTask = storage.ListManyAsync(["D"]);
        await batchStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem("gA2");
        var epochBeforeSingle = storage.DirEpochForTesting("D");
        var singleFresh = await storage.ListAsync("D");
        Assert.Equal(["keep.c9r"], singleFresh.Select(e => e.Name).ToArray());
        Assert.Equal(epochBeforeSingle, storage.DirEpochForTesting("D"));

        batchRelease.TrySetResult();
        var staleBatchResult = await staleBatchTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(["keep.c9r"], staleBatchResult["D"].Select(e => e.Name).ToArray());
        Assert.Null(await storage.FindAsync("D/goneA2.c9r"));

        // Part B (MEDIUM-01b): Forget("D") + FindAsync("D") after deletion confirmation before suspended 4th ListAsync finishes
        // must preserve _lastListedStamp watermark and throw DirectoryChangingException instead of resurrecting goneB.c9r.
        handler.AddItem("gB", "goneB.c9r", dirD.Id, isFolder: false);
        storage.Forget("D/reset-b.c9r");
        var gatesB = Enumerable.Range(0, 4).Select(_ => (
            Started: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously),
            Release: new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously))).ToArray();
        foreach (var gate in gatesB)
        {
            handler.GateOnce(
                req => req.Method == HttpMethod.Get
                    && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                    && !req.Query.Contains("and name =", StringComparison.Ordinal),
                gate.Started, gate.Release);
        }

        var staleTaskB = storage.ListAsync("D");
        for (var i = 0; i < 3; i++)
        {
            await gatesB[i].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            storage.Forget($"D/bumpB-{i}.c9r");
            gatesB[i].Release.TrySetResult();
        }
        await gatesB[3].Started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem("gB");
        storage.Forget("D/bumpB-3.c9r");
        var freshB = await storage.ListAsync("D");
        Assert.Equal(["keep.c9r"], freshB.Select(e => e.Name).ToArray());

        // Forget("D") + re-resolve "D" via FindAsync("D") must NOT erase the listing watermark for "D".
        storage.Forget("D");
        Assert.Equal("d1", (await storage.FindAsync("D"))!.ObjectId);

        gatesB[3].Release.TrySetResult();
        await Assert.ThrowsAsync<DirectoryChangingException>(() => staleTaskB.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task Round7_MultiParent_Duplicate_Folders_And_Files_Move_Together_While_PostNowAsync_ParentReplacement_Aborts_CopyTidy()
    {
        var handler = new Round2DriveHandler();
        var md5Dup = Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes("SAME"))).ToLowerInvariant();

        // Part 1: Two same-name physical parents P1 and P2 form logical parent P.
        var p1 = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        p1.ModifiedTime = "2026-12-17T00:00:01.000Z";
        var p2 = handler.AddItem("p2", "P", Round2DriveHandler.RootId, isFolder: true);
        p2.ModifiedTime = "2026-12-17T00:00:02.000Z";
        var q1 = handler.AddItem("q1", "Q", Round2DriveHandler.RootId, isFolder: true);

        // Logical folder P/X spans x1 (in p1, winner) and x2 (in p2, copy holding child.c9r).
        var x1 = handler.AddItem("x1", "X", p1.Id, isFolder: true);
        x1.ModifiedTime = "2026-12-17T00:00:05.000Z";
        var x2 = handler.AddItem("x2", "X", p2.Id, isFolder: true);
        x2.ModifiedTime = "2026-12-17T00:00:03.000Z";
        handler.AddItem("c1", "child.c9r", x2.Id, isFolder: false);

        // Logical file P/dup.c9r spans dup1 (in p1, winner) and identical-content dup2 (in p2, copy).
        var dup1 = handler.AddItem("dup1", "dup.c9r", p1.Id, isFolder: false);
        dup1.Size = 4;
        dup1.Md5 = md5Dup;
        dup1.ModifiedTime = "2026-12-17T00:00:06.000Z";
        var dup2 = handler.AddItem("dup2", "dup.c9r", p2.Id, isFolder: false);
        dup2.Size = 4;
        dup2.Md5 = md5Dup;
        dup2.ModifiedTime = "2026-12-17T00:00:04.000Z";

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r7-multiparent-move-token.txt")
        };

        var pInitial = await storage.ListAsync("P");
        Assert.Equal(["X", "dup.c9r"], pInitial.Select(e => e.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("q1", (await storage.FindAsync("Q"))!.ObjectId);

        await storage.MoveAsync("P/X", "Q/X");
        Assert.Contains(handler.ChildrenOf(q1.Id), item => item.Id == "x1");
        Assert.Contains(handler.ChildrenOf(q1.Id), item => item.Id == "x2");
        var qxChildren = await storage.ListAsync("Q/X");
        Assert.Equal(["child.c9r"], qxChildren.Select(e => e.Name).ToArray());

        await storage.MoveAsync("P/dup.c9r", "Q/dup.c9r");
        Assert.Contains(handler.ChildrenOf(q1.Id), item => item.Id == "dup1");
        Assert.True(handler.IsTrashed("dup2"));
        Assert.Empty(await storage.ListAsync("P"));

        // Part 2a: Folder copy under old parent R1 must NOT be moved if R is replaced by R_new while NowAsync(copy) is suspended,
        // and destination S/F must not claim un-moved children from R/F.
        var r1 = handler.AddItem("r1", "R", Round2DriveHandler.RootId, isFolder: true);
        var s1 = handler.AddItem("s1", "S", Round2DriveHandler.RootId, isFolder: true);
        var f1 = handler.AddItem("f1", "F", r1.Id, isFolder: true);
        f1.ModifiedTime = "2026-12-17T00:00:05.000Z";
        var f2 = handler.AddItem("f2", "F", r1.Id, isFolder: true);
        f2.ModifiedTime = "2026-12-17T00:00:03.000Z";
        handler.AddItem("stay1", "stay.c9r", f2.Id, isFolder: false);
        storage.Forget("R");
        storage.Forget("S");

        Assert.Single(await storage.ListAsync("R"));
        Assert.Equal(["stay.c9r"], (await storage.ListAsync("R/F")).Select(e => e.Name).ToArray());
        Assert.Equal("s1", (await storage.FindAsync("S"))!.ObjectId);

        var folderNowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var folderNowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Path.EndsWith("/f2", StringComparison.Ordinal),
            folderNowStarted, folderNowRelease);

        var moveFolderTask = storage.MoveAsync("R/F", "S/F");
        await folderNowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem(r1.Id);
        handler.AddItem("r_new", "R", Round2DriveHandler.RootId, isFolder: true);
        storage.Forget("R");
        Assert.Equal("r_new", (await storage.FindAsync("R"))!.ObjectId);

        folderNowRelease.TrySetResult();
        await moveFolderTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(handler.ChildrenOf(s1.Id), item => item.Id == "f1");
        Assert.DoesNotContain(handler.ChildrenOf(s1.Id), item => item.Id == "f2");
        Assert.Contains(handler.ChildrenOf(r1.Id), item => item.Id == "f2");
        Assert.Empty(await storage.ListAsync("S/F"));

        // Part 2b: File copy under old parent T1 must NOT be trashed if T is replaced by T_new while NowAsync(copy) is suspended.
        var t1 = handler.AddItem("t1", "T", Round2DriveHandler.RootId, isFolder: true);
        var u1 = handler.AddItem("u1", "U", Round2DriveHandler.RootId, isFolder: true);
        var y1 = handler.AddItem("y1", "y.c9r", t1.Id, isFolder: false);
        y1.Size = 4;
        y1.Md5 = md5Dup;
        y1.ModifiedTime = "2026-12-17T00:00:05.000Z";
        var y2 = handler.AddItem("y2", "y.c9r", t1.Id, isFolder: false);
        y2.Size = 4;
        y2.Md5 = md5Dup;
        y2.ModifiedTime = "2026-12-17T00:00:03.000Z";
        storage.Forget("T");
        storage.Forget("U");

        Assert.Single(await storage.ListAsync("T"));
        Assert.Equal("u1", (await storage.FindAsync("U"))!.ObjectId);

        var fileNowStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var fileNowRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Path.EndsWith("/y2", StringComparison.Ordinal),
            fileNowStarted, fileNowRelease);

        var moveFileTask = storage.MoveAsync("T/y.c9r", "U/y.c9r");
        await fileNowStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        handler.RemoveItem(t1.Id);
        handler.AddItem("t_new", "T", Round2DriveHandler.RootId, isFolder: true);
        storage.Forget("T");
        Assert.Equal("t_new", (await storage.FindAsync("T"))!.ObjectId);

        fileNowRelease.TrySetResult();
        await moveFileTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Contains(handler.ChildrenOf(u1.Id), item => item.Id == "y1");
        Assert.False(handler.IsTrashed("y2"));
    }

    [Fact]
    public async Task Round7_Unrelated_GlobalEpoch_Or_Floor_Pruning_Retries_Fresh_Listing_Instead_Of_Returning_Stale_Cached_List()
    {
        var handler = new Round2DriveHandler();
        var dirD = handler.AddItem("d1", "D", Round2DriveHandler.RootId, isFolder: true);
        handler.AddItem("k1", "keep.c9r", dirD.Id, isFolder: false);
        handler.AddItem("g1", "gone.c9r", dirD.Id, isFolder: false);

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r7-global-epoch-retry-token.txt")
        };

        var initial = await storage.ListAsync("D");
        Assert.Equal(["gone.c9r", "keep.c9r"], initial.Select(e => e.Name).Order().ToArray());

        // Remote mutation: gone.c9r removed, new.c9r added.
        handler.RemoveItem("g1");
        handler.AddItem("n1", "new.c9r", dirD.Id, isFolder: false);

        var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var listRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{dirD.Id}' in parents", StringComparison.Ordinal)
                && !req.Query.Contains("and name =", StringComparison.Ordinal),
            listStarted, listRelease);

        var epochBeforeRollover = storage.DirEpochForTesting("D");
        var refreshTask = storage.ListAsync("D");
        await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // Forget 4,200 unrelated paths while ListAsync("D") is in flight to force _globalEpoch rollover without re-listing "D".
        for (var i = 0; i < 4_200; i++)
            storage.Forget($"unrelated-{i}/item.c9r");
        Assert.True(storage.DirEpochForTesting("D") > epochBeforeRollover);

        listRelease.TrySetResult();
        var refreshed = await refreshTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(["keep.c9r", "new.c9r"], refreshed.Select(e => e.Name).Order().ToArray());
        Assert.Equal(3, handler.GetListCallsForParent(dirD.Id));
        Assert.Null(await storage.FindAsync("D/gone.c9r"));
        Assert.NotNull(await storage.FindAsync("D/new.c9r"));
    }

    [Fact]
    public async Task Round8_Concurrent_FolderCopy_Discovery_Or_Unsnapshotted_Copies_During_Move_Never_Rekeys_Unmoved_Child_Or_Marks_Source_Gone()
    {
        var handler = new Round2DriveHandler();
        var dirP = handler.AddItem("p1", "P", Round2DriveHandler.RootId, isFolder: true);
        var dirQ = handler.AddItem("q1", "Q", Round2DriveHandler.RootId, isFolder: true);
        var x1 = handler.AddItem("x1", "X", dirP.Id, isFolder: true);
        x1.ModifiedTime = "2026-12-17T00:00:00.000Z";

        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var storage = new DriveVaultStorage(api, Round2DriveHandler.RootId)
        {
            PageTokenFile = Path.Combine(_root, "r8-move-concurrent-copy-token.txt")
        };

        // Case 1: P/X (x1) is cached with empty copies snapshot, then a concurrent ListAsync("P") + ListAsync("P/X")
        // discovers an older duplicate folder x2 (containing stay.c9r) while MoveAsync("P/X", "Q/X") is suspended.
        Assert.Single(await storage.ListAsync("P"));
        Assert.Empty(await storage.ListAsync("Q"));
        Assert.Empty(await storage.ListAsync("P/X"));

        var askedDestStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var askedDestRelease = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get
                && req.Query.Contains($"'{dirQ.Id}' in parents", StringComparison.Ordinal)
                && req.Query.Contains("and name = 'X'", StringComparison.Ordinal),
            askedDestStarted, askedDestRelease);

        var moveTask = storage.MoveAsync("P/X", "Q/X");
        await askedDestStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var x2 = handler.AddItem("x2", "X", dirP.Id, isFolder: true);
        x2.ModifiedTime = "2026-12-16T00:00:00.000Z";
        handler.AddItem("s1", "stay.c9r", x2.Id, isFolder: false);
        storage.Forget("P");
        Assert.Single(await storage.ListAsync("P"));
        Assert.Equal(["stay.c9r"], (await storage.ListAsync("P/X")).Select(e => e.Name).ToArray());

        askedDestRelease.TrySetResult();
        await moveTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(await storage.FindAsync("Q/X/stay.c9r"));
        var remainingSource = await storage.FindAsync("P/X");
        Assert.NotNull(remainingSource);
        Assert.Equal(x2.Id, remainingSource!.ObjectId);
        Assert.Equal(["stay.c9r"], (await storage.ListAsync("P/X")).Select(e => e.Name).ToArray());

        // Case 2: Unsnapshotted copies (Forget ran before the copies snapshot in MoveCoreAsync) also never marks P/U gone.
        var u1 = handler.AddItem("u1", "U", dirP.Id, isFolder: true);
        u1.ModifiedTime = "2026-12-17T00:00:00.000Z";
        var u2 = handler.AddItem("u2", "U", dirP.Id, isFolder: true);
        u2.ModifiedTime = "2026-12-16T00:00:00.000Z";
        handler.AddItem("us1", "unsnap-stay.c9r", u2.Id, isFolder: false);
        storage.Forget("P");
        Assert.Contains(await storage.ListAsync("P"), e => e.Name == "U");

        var getU1Started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var getU1Release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        handler.GateOnce(
            req => req.Method == HttpMethod.Get && req.Path.EndsWith("/u1", StringComparison.Ordinal),
            getU1Started, getU1Release);

        var moveUTask = storage.MoveAsync("P/U", "Q/U");
        await getU1Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        storage.Forget("P/U");
        getU1Release.TrySetResult();
        await moveUTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Null(await storage.FindAsync("Q/U/unsnap-stay.c9r"));
        var remainingU = await storage.FindAsync("P/U");
        Assert.NotNull(remainingU);
        Assert.Equal(u2.Id, remainingU!.ObjectId);
        Assert.Equal(["unsnap-stay.c9r"], (await storage.ListAsync("P/U")).Select(e => e.Name).ToArray());
    }

    private sealed class GatedVaultFileSystem(
        string fsId,
        string displayName,
        List<VaultFsItem> items,
        Func<string, string?, Task>? onDelete = null,
        Func<string, string, Task>? onMove = null,
        Func<string, Task<Stream>>? onOpenRead = null) : IVaultFileSystem
    {
        public string FsId { get; } = fsId;
        public string DisplayName { get; } = displayName;
        public event Action<string>? Changed { add { } remove { } }

        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());

        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) =>
            onDelete is not null ? onDelete(path, null) : Task.CompletedTask;

        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken) =>
            onDelete is not null ? onDelete(path, expectedVersion) : Task.CompletedTask;

        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) =>
            onMove is not null ? onMove(from, to) : Task.CompletedTask;

        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
            onOpenRead is not null ? onOpenRead(path) : throw new NotSupportedException();
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class Round2DriveHandler : HttpMessageHandler
    {
        public const string RootId = "r2-root";

        public sealed class FakeItem
        {
            public required string Id;
            public required string Name;
            public required string Parent;
            public bool IsFolder;
            public bool Trashed;
            public long Size = 4;
            public string Md5 = "098f6bcd4621d373cade4e832627b4f6";
            public string ModifiedTime = "2026-12-17T00:00:00.000Z";
            public long Version = 1;
        }

        public sealed record RequestInfo(HttpMethod Method, string Path, string Query);

        private sealed class GateRule(Func<RequestInfo, bool> match, TaskCompletionSource started, TaskCompletionSource release)
        {
            public Func<RequestInfo, bool> Match { get; } = match;
            public TaskCompletionSource Started { get; } = started;
            public TaskCompletionSource Release { get; } = release;
            public bool Consumed;
        }

        private readonly Dictionary<string, FakeItem> _items = new(StringComparer.Ordinal)
        {
            [RootId] = new() { Id = RootId, Name = "vault", Parent = "my-drive", IsFolder = true }
        };
        private readonly List<GateRule> _gates = [];
        private readonly List<string> _changes = [];
        private readonly Dictionary<string, int> _listCallsByParent = new(StringComparer.Ordinal);
        private int _nextId = 100;

        public FakeItem[] ChildrenOf(string parentId)
        {
            lock (_items) return _items.Values.Where(i => i.Id != RootId && i.Parent == parentId).ToArray();
        }

        public int GetListCallsForParent(string parentId)
        {
            lock (_items) return _listCallsByParent.GetValueOrDefault(parentId);
        }

        public FakeItem AddItem(string id, string name, string parent, bool isFolder)
        {
            lock (_items)
            {
                var item = new FakeItem { Id = id, Name = name, Parent = parent, IsFolder = isFolder };
                _items[id] = item;
                return item;
            }
        }

        public void RemoveItem(string id)
        {
            lock (_items) _items.Remove(id);
        }

        public bool IsTrashed(string id)
        {
            lock (_items) return _items.TryGetValue(id, out var item) && item.Trashed;
        }

        public void RecordChange(string id)
        {
            lock (_items) _changes.Add(id);
        }

        public void GateOnce(Func<RequestInfo, bool> match, TaskCompletionSource started, TaskCompletionSource release)
        {
            lock (_items) _gates.Add(new GateRule(match, started, release));
        }

        private static JsonObject ToJson(FakeItem item) => new()
        {
            ["id"] = item.Id,
            ["name"] = item.Name,
            ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
            ["size"] = item.IsFolder ? null : item.Size.ToString(),
            ["modifiedTime"] = item.ModifiedTime,
            ["parents"] = new JsonArray(item.Parent),
            ["trashed"] = item.Trashed,
            ["md5Checksum"] = item.IsFolder ? null : item.Md5,
            ["version"] = item.Version.ToString()
        };

        private static HttpResponseMessage Ok(JsonNode json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var q = query["q"] ?? "";

            if (path.EndsWith("/changes/startPageToken"))
            {
                lock (_items) return Ok(new JsonObject { ["startPageToken"] = _changes.Count.ToString() });
            }

            if (path.EndsWith("/changes"))
            {
                var from = int.Parse(query["pageToken"]!);
                lock (_items)
                {
                    var arr = new JsonArray(_changes.Skip(from).Select(id => (JsonNode)new JsonObject
                    {
                        ["fileId"] = id,
                        ["removed"] = false,
                        ["file"] = ToJson(_items[id])
                    }).ToArray());
                    return Ok(new JsonObject { ["changes"] = arr, ["newStartPageToken"] = _changes.Count.ToString() });
                }
            }

            if (path.EndsWith("/files") && request.Method == HttpMethod.Get)
            {
                var parentMatches = System.Text.RegularExpressions.Regex.Matches(q, @"'([^']+)' in parents")
                    .Select(m => m.Groups[1].Value).ToHashSet(StringComparer.Ordinal);
                var nameMatch = System.Text.RegularExpressions.Regex.Match(q, @"and name = '([^']+)'");
                var askedName = nameMatch.Success ? nameMatch.Groups[1].Value : null;

                JsonArray snapshot;
                GateRule? hitGate = null;
                lock (_items)
                {
                    if (askedName is null)
                    {
                        foreach (var pid in parentMatches)
                            _listCallsByParent[pid] = _listCallsByParent.GetValueOrDefault(pid) + 1;
                    }
                    var info = new RequestInfo(request.Method, path, q);
                    hitGate = _gates.FirstOrDefault(g => !g.Consumed && g.Match(info));
                    if (hitGate is not null) hitGate.Consumed = true;

                    snapshot = new JsonArray();
                    foreach (var item in _items.Values)
                    {
                        if (item.Id == RootId || item.Trashed) continue;
                        if (parentMatches.Count > 0 && !parentMatches.Contains(item.Parent)) continue;
                        if (askedName is not null && item.Name != askedName) continue;
                        snapshot.Add(ToJson(item));
                    }
                }
                if (hitGate is not null)
                {
                    hitGate.Started.TrySetResult();
                    await hitGate.Release.Task.WaitAsync(cancellationToken);
                }
                return Ok(new JsonObject { ["files"] = snapshot });
            }

            if (path.Contains("/upload/drive/v3/files") && request.Method == HttpMethod.Post && request.Content is MultipartContent multipart)
            {
                GateRule? hitGate = null;
                lock (_items)
                {
                    var info = new RequestInfo(request.Method, path, q);
                    hitGate = _gates.FirstOrDefault(g => !g.Consumed && g.Match(info));
                    if (hitGate is not null) hitGate.Consumed = true;
                }
                if (hitGate is not null)
                {
                    hitGate.Started.TrySetResult();
                    await hitGate.Release.Task.WaitAsync(cancellationToken);
                }
                var parts = multipart.ToList();
                var metaJson = await parts[0].ReadAsStringAsync(cancellationToken);
                var payload = await parts[1].ReadAsByteArrayAsync(cancellationToken);
                var meta = JsonNode.Parse(metaJson)!;
                var md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload)).ToLowerInvariant();
                FakeItem created;
                lock (_items)
                {
                    created = new FakeItem
                    {
                        Id = "f" + (++_nextId),
                        Name = (string)meta["name"]!,
                        Parent = (string)meta["parents"]![0]!,
                        Size = payload.Length,
                        Md5 = md5
                    };
                    _items[created.Id] = created;
                }
                return Ok(ToJson(created));
            }

            if (path.Contains("/upload/drive/v3/files") && request.Method == HttpMethod.Patch && request.Content is MultipartContent patchMultipart)
            {
                var fileId = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                GateRule? hitGate = null;
                lock (_items)
                {
                    var info = new RequestInfo(request.Method, path, q);
                    hitGate = _gates.FirstOrDefault(g => !g.Consumed && g.Match(info));
                    if (hitGate is not null) hitGate.Consumed = true;
                }
                if (hitGate is not null)
                {
                    hitGate.Started.TrySetResult();
                    await hitGate.Release.Task.WaitAsync(cancellationToken);
                }
                var parts = patchMultipart.ToList();
                var payload = await parts[1].ReadAsByteArrayAsync(cancellationToken);
                var md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload)).ToLowerInvariant();
                lock (_items)
                {
                    var target = _items[fileId];
                    target.Size = payload.Length;
                    target.Md5 = md5;
                    target.Version++;
                    return Ok(ToJson(target));
                }
            }

            var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            if (request.Method == HttpMethod.Get)
            {
                GateRule? hitGate = null;
                JsonObject? foundJson = null;
                lock (_items)
                {
                    var info = new RequestInfo(request.Method, path, q);
                    hitGate = _gates.FirstOrDefault(g => !g.Consumed && g.Match(info));
                    if (hitGate is not null) hitGate.Consumed = true;
                    if (_items.TryGetValue(id, out var found)) foundJson = ToJson(found);
                }
                if (hitGate is not null)
                {
                    hitGate.Started.TrySetResult();
                    await hitGate.Release.Task.WaitAsync(cancellationToken);
                }
                return foundJson is not null ? Ok(foundJson) : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Patch)
            {
                var body = request.Content is null ? "{}" : await request.Content.ReadAsStringAsync(cancellationToken);
                var patch = JsonNode.Parse(body)!;
                lock (_items)
                {
                    var target = _items[id];
                    if ((bool?)patch["trashed"] == true) target.Trashed = true;
                    if ((string?)patch["name"] is { } newName) target.Name = newName;
                    if (query["addParents"] is { } newParent) target.Parent = newParent;
                    target.Version++;
                    return Ok(ToJson(target));
                }
            }

            throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
        }
    }

    private sealed class GatedListingDriveHandler : HttpMessageHandler
    {
        public const string RootId = "gated-root";

        private sealed class FakeItem
        {
            public required string Id;
            public required string Name;
            public required string Parent;
            public bool IsFolder;
            public long Size = 4;
            public string Md5 = "098f6bcd4621d373cade4e832627b4f6";
        }

        private readonly Dictionary<string, FakeItem> _items = new(StringComparer.Ordinal)
        {
            [RootId] = new() { Id = RootId, Name = "vault", Parent = "my-drive", IsFolder = true },
            ["fA"] = new() { Id = "fA", Name = "fileA.c9r", Parent = RootId }
        };
        private int _nextId = 1;
        private int _wholeListCount;
        private readonly TaskCompletionSource _firstListStarted = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task FirstListStarted => _firstListStarted.Task;
        public TaskCompletionSource ReleaseFirstList { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int WholeListCount => Volatile.Read(ref _wholeListCount);

        private static JsonObject ToJson(FakeItem item) => new()
        {
            ["id"] = item.Id,
            ["name"] = item.Name,
            ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
            ["size"] = item.IsFolder ? null : item.Size.ToString(),
            ["modifiedTime"] = "2026-12-17T00:00:00.000Z",
            ["parents"] = new JsonArray(item.Parent),
            ["trashed"] = false,
            ["md5Checksum"] = item.IsFolder ? null : item.Md5,
            ["version"] = "1"
        };

        private static HttpResponseMessage Ok(JsonNode json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);

            if (path.EndsWith("/files") && request.Method == HttpMethod.Get)
            {
                var q = query["q"] ?? "";
                var parentMatch = System.Text.RegularExpressions.Regex.Match(q, @"'([^']+)' in parents");
                var askedParent = parentMatch.Success ? parentMatch.Groups[1].Value : RootId;
                var nameMatch = System.Text.RegularExpressions.Regex.Match(q, @"and name = '([^']+)'");
                var askedName = nameMatch.Success ? nameMatch.Groups[1].Value : null;

                JsonArray snapshot;
                var isFirstWholeList = false;
                lock (_items)
                {
                    if (askedName is null)
                    {
                        var count = Interlocked.Increment(ref _wholeListCount);
                        isFirstWholeList = count == 1;
                    }
                    snapshot = new JsonArray();
                    foreach (var item in _items.Values)
                    {
                        if (item.Id == RootId || item.Parent != askedParent) continue;
                        if (askedName is not null && item.Name != askedName) continue;
                        snapshot.Add(ToJson(item));
                    }
                }
                if (isFirstWholeList)
                {
                    _firstListStarted.TrySetResult();
                    await ReleaseFirstList.Task.WaitAsync(cancellationToken);
                }
                return Ok(new JsonObject { ["files"] = snapshot });
            }

            if (path.Contains("/upload/drive/v3/files") && request.Method == HttpMethod.Post && request.Content is MultipartContent multipart)
            {
                var parts = multipart.ToList();
                var metaJson = await parts[0].ReadAsStringAsync(cancellationToken);
                var payload = await parts[1].ReadAsByteArrayAsync(cancellationToken);
                var meta = JsonNode.Parse(metaJson)!;
                var md5 = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(payload)).ToLowerInvariant();
                FakeItem created;
                lock (_items)
                {
                    created = new FakeItem
                    {
                        Id = "f" + (++_nextId),
                        Name = (string)meta["name"]!,
                        Parent = (string)meta["parents"]![0]!,
                        Size = payload.Length,
                        Md5 = md5
                    };
                    _items[created.Id] = created;
                }
                return Ok(ToJson(created));
            }

            if (request.Method == HttpMethod.Get)
            {
                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                lock (_items)
                {
                    if (_items.TryGetValue(id, out var found)) return Ok(ToJson(found));
                }
            }

            throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
        }
    }

    private sealed class LaggingListDriveHandler : HttpMessageHandler
    {
        public const string RootId = "lag-root";

        private sealed class FakeItem
        {
            public required string Id;
            public required string Name;
            public required string Parent;
            public bool IsFolder;
            public bool Trashed;
            public long Version = 1;
        }

        private readonly Dictionary<string, FakeItem> _items = new(StringComparer.Ordinal)
        {
            [RootId] = new() { Id = RootId, Name = "vault", Parent = "my-drive", IsFolder = true },
            ["f1"] = new() { Id = "f1", Name = "ghost.c9r", Parent = RootId },
            ["f2"] = new() { Id = "f2", Name = "keep.c9r", Parent = RootId }
        };
        private readonly List<string> _changes = [];
        private int _nextId = 10;

        public HashSet<string> LagTrashedIds { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> StaleNames { get; } = new(StringComparer.Ordinal);
        public Dictionary<string, string> StaleOldParent { get; } = new(StringComparer.Ordinal);

        public void Untrash(string id)
        {
            lock (_items)
            {
                _items[id].Trashed = false;
                _items[id].Version++;
                _changes.Add(id);
            }
        }

        public void EchoChange(string id)
        {
            lock (_items) _changes.Add(id);
        }

        public void RemoteRename(string id, string newName)
        {
            lock (_items)
            {
                _items[id].Name = newName;
                _items[id].Version++;
                _changes.Add(id);
            }
        }

        private static JsonObject ToJson(FakeItem item, string? nameOverride = null, string? parentOverride = null, bool? trashedOverride = null) => new()
        {
            ["id"] = item.Id,
            ["name"] = nameOverride ?? item.Name,
            ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
            ["size"] = item.IsFolder ? null : "4",
            ["modifiedTime"] = "2026-12-06T00:00:00.000Z",
            ["parents"] = new JsonArray(parentOverride ?? item.Parent),
            ["trashed"] = trashedOverride ?? item.Trashed,
            ["md5Checksum"] = item.IsFolder ? null : "098f6bcd4621d373cade4e832627b4f6",
            ["version"] = item.Version.ToString()
        };

        private static HttpResponseMessage Ok(JsonNode json) =>
            new(HttpStatusCode.OK) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri!;
            var path = uri.AbsolutePath;
            var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);

            lock (_items)
            {
                if (path.EndsWith("/changes/startPageToken"))
                    return Ok(new JsonObject { ["startPageToken"] = _changes.Count.ToString() });

                if (path.EndsWith("/changes"))
                {
                    var from = int.Parse(query["pageToken"]!);
                    var arr = new JsonArray(_changes.Skip(from).Select(id => (JsonNode)new JsonObject
                    {
                        ["fileId"] = id,
                        ["removed"] = false,
                        ["file"] = ToJson(_items[id])
                    }).ToArray());
                    return Ok(new JsonObject { ["changes"] = arr, ["newStartPageToken"] = _changes.Count.ToString() });
                }

                if (path.EndsWith("/files") && request.Method == HttpMethod.Get)
                {
                    var q = query["q"] ?? "";
                    var parentMatch = System.Text.RegularExpressions.Regex.Match(q, @"'([^']+)' in parents");
                    var askedParent = parentMatch.Success ? parentMatch.Groups[1].Value : RootId;
                    var nameMatch = System.Text.RegularExpressions.Regex.Match(q, @"and name = '([^']+)'");
                    var askedName = nameMatch.Success ? nameMatch.Groups[1].Value : null;

                    var files = new JsonArray();
                    foreach (var item in _items.Values)
                    {
                        if (item.Id == RootId) continue;
                        var reportedTrashed = LagTrashedIds.Contains(item.Id) ? false : item.Trashed;
                        if (reportedTrashed) continue;
                        var reportedParent = StaleOldParent.TryGetValue(item.Id, out var staleParent) ? staleParent : item.Parent;
                        if (reportedParent != askedParent) continue;
                        var reportedName = StaleNames.TryGetValue(item.Id, out var staleName) ? staleName : item.Name;
                        if (askedName is not null && reportedName != askedName) continue;
                        files.Add(ToJson(item, nameOverride: reportedName, parentOverride: reportedParent, trashedOverride: false));
                    }
                    return Ok(new JsonObject { ["files"] = files });
                }

                if (path.EndsWith("/files") && request.Method == HttpMethod.Post)
                {
                    var meta = JsonNode.Parse(body!)!;
                    var created = new FakeItem
                    {
                        Id = "f" + (++_nextId),
                        Name = (string)meta["name"]!,
                        Parent = (string)meta["parents"]![0]!,
                        IsFolder = (string?)meta["mimeType"] == DriveApi.FolderType
                    };
                    _items[created.Id] = created;
                    return Ok(ToJson(created));
                }

                var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
                var target = _items[id];
                if (request.Method == HttpMethod.Get) return Ok(ToJson(target));
                if (request.Method == HttpMethod.Patch)
                {
                    var patch = JsonNode.Parse(body!)!;
                    if ((bool?)patch["trashed"] == true) target.Trashed = true;
                    if ((string?)patch["name"] is { } newName) target.Name = newName;
                    if (query["addParents"] is { } newParent) target.Parent = newParent;
                    target.Version++;
                    return Ok(ToJson(target));
                }
            }
            throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
        }
    }

    private static void SetClipboardTextWithRetry(string text)
    {
        for (var attempt = 0; ; attempt++)
        {
            try { Clipboard.SetText(text); return; }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < 10) { Thread.Sleep(25); }
        }
    }

    private static string GetClipboardTextWithRetry()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var text = Clipboard.GetText();
                if (text.Length > 0 || attempt >= 10) return text;
                Thread.Sleep(25);
            }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < 10) { Thread.Sleep(25); }
        }
    }

    private static IEnumerable<T> AllLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in AllLogical<T>(child)) yield return inner;
        }
    }

    // ---------------------------------------------------------------- WPF helpers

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

    private static void PumpFor(TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return match;
        var visualCount = root is Visual ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (var i = 0; i < visualCount; i++)
            if (FindByAutomationId<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static List<string> Texts(DependencyObject root)
    {
        var list = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) list.Add(tb.Text);
            else if (node is ContentControl cc && cc.Content is string s && !string.IsNullOrEmpty(s)) list.Add(s);
            var visualCount = node is Visual ? VisualTreeHelper.GetChildrenCount(node) : 0;
            if (visualCount > 0)
            {
                for (var i = 0; i < visualCount; i++) Walk(VisualTreeHelper.GetChild(node, i));
            }
            else
            {
                foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
            }
        }
        Walk(root);
        return list;
    }
}
}

// ============================================================================
// Consolidated from: PerformanceHardeningRound2Tests.cs (24 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using DokanNet;
using Xunit;
using DokanFileAccess = DokanNet.FileAccess;

/// <summary>
/// Deterministic regression tests for Round 2 performance &amp; fault-hardening items:
/// A1 (+ D1, D3), A2, A8, D10, D8, B9, B1, B4, and D2.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class PerformanceHardeningRound2Tests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "perf-r2-" + Guid.NewGuid().ToString("N")[..8]);

    public PerformanceHardeningRound2Tests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = false;
        DokanUsbDriveProvider.MountDriveForTesting.Value = null;
        DokanUsbDriveProvider.DirectoryUpdatedNotificationForTesting.Value = null;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private (NativeVaultBackend Backend, NativeVault Vault, string Folder) CreateLocalVault(string name)
    {
        var folder = Path.Combine(_root, name);
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        var vault = new NativeVault(new LocalVaultStorage(folder), key);
        CryptographicOperations.ZeroMemory(key);
        return (new NativeVaultBackend(vault), vault, folder);
    }

    private sealed class FakeFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => 1234;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private sealed class InterceptingBackend(IVaultBackend inner) : IVaultBackend
    {
        public Func<string, Stream, VaultEntry?, DateTime?, CancellationToken, Task<VaultEntry?>>? OnPutVersionEntryAsync;
        public Func<string, DateTime, string?, string?, CancellationToken, Task<VaultEntry?>>? OnSetModifiedTimeAsync;
        public Func<string, long, string?, CancellationToken, Task<VaultReadHandle>>? OnOpenReadAsync;
        public Func<CancellationToken, Task<IReadOnlyCollection<string>?>>? OnChangedDirectoriesAsync;
        public Func<CancellationToken, Task<bool>>? OnCanWriteAsync;
        public Action? OnDropIdleReadAhead;
        public int PutCalls;
        public int CurrentFileCalls;

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) =>
            OnOpenReadAsync is not null ? OnOpenReadAsync(vaultPath, expectedSize, expectedVersion, ct) : inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => inner.PutFileAsync(vaultPath, plaintext, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default)
        {
            Interlocked.Increment(ref PutCalls);
            if (OnPutVersionEntryAsync is not null)
                return await OnPutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
            return await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
        }
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken ct = default) =>
            SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, null, ct);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken ct = default) =>
            OnSetModifiedTimeAsync is not null ? OnSetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct) : inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref CurrentFileCalls);
            return inner.CurrentFileAsync(vaultPath, ct);
        }
        public Task<bool> CanWriteAsync(CancellationToken ct = default) => OnCanWriteAsync is not null ? OnCanWriteAsync(ct) : inner.CanWriteAsync(ct);
        public void DropIdleReadAhead() { OnDropIdleReadAhead?.Invoke(); inner.DropIdleReadAhead(); }
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken ct = default) =>
            OnChangedDirectoriesAsync is not null ? OnChangedDirectoriesAsync(ct) : inner.ChangedDirectoriesAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // ---------------------------------------------------------------- A1: Cleanup failure RAM rescue, R3-117, R3-43, notifications

    [Fact]
    public async Task A1_8KiB_Cleanup_transient_lost_response_completes_without_duplicate_on_retry_R3_117()
    {
        var (inner, _, _) = CreateLocalVault("a1-lost-response");
        await using var backend = new InterceptingBackend(inner);
        var payload = new byte[8192];
        RandomNumberGenerator.Fill(payload);

        var dropResponseOnce = true;
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            var entry = await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
            if (dropResponseOnce)
            {
                dropResponseOnce = false;
                throw new IOException("Simulated lost response after server persisted bytes.");
            }
            return entry;
        };

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1LostResp", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\notes.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\notes.bin", payload, out var written, 0, info));
        Assert.Equal(payload.Length, written);

        ops.Cleanup("\\notes.bin", info);
        ops.CloseFile("\\notes.bin", info);

        // Must be queued in RAM without falsely claiming an active write or open handle while idle.
        Assert.True(ops.HasPendingSaves);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(payload.Length, ops.PendingSaveBytes);
        Assert.False(ops.HasActiveWrites);
        Assert.Null(ops.FindFileInUse('Z', "notes.bin"));

        var putsBeforeRetry = backend.PutCalls;
        await ops.FlushPendingSavesAsync(cts.Token);

        // R3-117: remote SHA-256 already matched -> zero extra Put calls, zero duplicates, pending cleared.
        Assert.Equal(putsBeforeRetry, backend.PutCalls);
        Assert.False(ops.HasPendingSaves);
        Assert.False(ops.HasActiveWrites);
        Assert.Null(ops.FindFileInUse('Z', "notes.bin"));
        Assert.Contains("", notifiedDirs);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Single(children);
        Assert.Equal("notes.bin", children[0].Path);
        using var verifyMs = new MemoryStream();
        await inner.ReadFileAsync("notes.bin", verifyMs);
        Assert.Equal(payload, verifyMs.ToArray());
    }

    [Fact]
    public async Task A1_8KiB_Cleanup_transient_error_then_remote_edit_saves_conflict_copy_protecting_both()
    {
        var (inner, _, _) = CreateLocalVault("a1-remote-conflict");
        await using var backend = new InterceptingBackend(inner);

        var v1 = new byte[8192];
        var v2Local = new byte[8192];
        var v3Remote = new byte[8192];
        RandomNumberGenerator.Fill(v1);
        RandomNumberGenerator.Fill(v2Local);
        RandomNumberGenerator.Fill(v3Remote);

        using (var seed = new MemoryStream(v1))
            await inner.PutFileAsync("report.bin", seed);

        var failTransient = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failTransient)
                throw new HttpRequestException("Simulated temporary network outage.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1ConflictRetry", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\report.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\report.bin", v2Local, out _, 0, info));
        ops.Cleanup("\\report.bin", info);
        ops.CloseFile("\\report.bin", info);

        Assert.Equal(1, ops.PendingSaveCount);

        // Another PC updates report.bin while we were offline.
        using (var remoteMs = new MemoryStream(v3Remote))
            await inner.PutFileAsync("report.bin", remoteMs);

        // Network recovers -> retry must preserve v3Remote at report.bin AND save v2Local as conflict copy!
        failTransient = false;
        await ops.FlushPendingSavesAsync(cts.Token);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Contains("", notifiedDirs);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "report.bin");
        Assert.Contains("(このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("report.bin", origMs);
        Assert.Equal(v3Remote, origMs.ToArray());

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal(v2Local, conflictMs.ToArray());
    }

    [Fact]
    public async Task A1_direct_conflict_in_Cleanup_saves_conflict_copy_and_falls_back_to_root_if_parent_gone()
    {
        var (inner, _, _) = CreateLocalVault("a1-direct-conflict");
        await using var backend = new InterceptingBackend(inner);
        await inner.AddDirectoryAsync("work");
        using (var seed = new MemoryStream("v1"u8.ToArray()))
            await inner.PutFileAsync("work/doc.txt", seed);

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1DirectConflict", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\work\\doc.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\work\\doc.txt", "local-rescue"u8.ToArray(), out _, 0, info));

        // Remote deletes the entire parent folder before Cleanup commits, and the stale versioned write rejects without recreating "work"!
        await inner.DeleteAsync("work");
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (expected is not null && path.Equals("work/doc.txt", StringComparison.OrdinalIgnoreCase))
                throw new StorageConflictException(path, "parent removed");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        ops.Cleanup("\\work\\doc.txt", info);
        ops.CloseFile("\\work\\doc.txt", info);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Contains("", notifiedDirs);
        var rootChildren = await inner.ListChildrenNowAsync("");
        var rescued = Assert.Single(rootChildren);
        Assert.StartsWith("doc (このPCで変更 ", rescued.Path);
        using var ms = new MemoryStream();
        await inner.ReadFileAsync(rescued.Path, ms);
        Assert.Equal("local-rescue", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public async Task A1_R3_43_subsequent_commit_same_sha256_discards_pending_while_different_sha256_keeps_as_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-r3-43");
        await using var backend = new InterceptingBackend(inner);

        var failNext = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failNext) throw new IOException("Transient drop.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1R343", cts.Token);

        // 1. First edit "alpha" fails transiently -> queued.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\same.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\same.txt", "alpha"u8.ToArray(), out _, 0, h1));
        ops.Cleanup("\\same.txt", h1);
        ops.CloseFile("\\same.txt", h1);
        Assert.Equal(1, ops.PendingSaveCount);

        // 2. Subsequent save of IDENTICAL content "alpha" succeeds -> pending entry must be discarded & zeroed.
        failNext = false;
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\same.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\same.txt", "alpha"u8.ToArray(), out _, 0, h2));
        ops.Cleanup("\\same.txt", h2);
        ops.CloseFile("\\same.txt", h2);
        Assert.Equal(0, ops.PendingSaveCount);

        // 3. First edit "old-version" to diff.txt fails transiently -> queued.
        failNext = true;
        var h3 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\diff.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h3));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\diff.txt", "old-version"u8.ToArray(), out _, 0, h3));
        ops.Cleanup("\\diff.txt", h3);
        ops.CloseFile("\\diff.txt", h3);
        Assert.Equal(1, ops.PendingSaveCount);

        // 4. Subsequent save of DIFFERENT content "new-version" succeeds -> pending entry stays marked conflict-copy-only.
        failNext = false;
        var h4 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\diff.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h4));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\diff.txt", "new-version"u8.ToArray(), out _, 0, h4));
        ops.Cleanup("\\diff.txt", h4);
        ops.CloseFile("\\diff.txt", h4);
        Assert.Equal(1, ops.PendingSaveCount);

        // 5. Flush -> diff.txt keeps "new-version", and "old-version" is saved as conflict copy!
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        var children = await inner.ListChildrenNowAsync("");
        var diffConflict = Assert.Single(children, c => c.Path.StartsWith("diff (このPCで変更 ", StringComparison.Ordinal));
        using var newerMs = new MemoryStream();
        await inner.ReadFileAsync("diff.txt", newerMs);
        Assert.Equal("new-version", Encoding.UTF8.GetString(newerMs.ToArray()));
        using var olderMs = new MemoryStream();
        await inner.ReadFileAsync(diffConflict.Path, olderMs);
        Assert.Equal("old-version", Encoding.UTF8.GetString(olderMs.ToArray()));
    }

    [Fact]
    public async Task A1_unrecoverable_failures_and_presized_32MiB_stream_are_not_queued_and_notify_user()
    {
        var (inner, _, _) = CreateLocalVault("a1-unrecoverable");
        await using var backend = new InterceptingBackend(inner);

        var notifications = new List<(string Title, string Message)>();
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1Unrec", cts.Token) { MaxPendingSaveBytes = 4096 };

        // Case 1: 32 MiB pre-sized incomplete stream (declaredEof > ram.Length) -> NOT queued, notifies user.
        var presized = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\incomplete32m.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, presized));
        Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\incomplete32m.bin", 32L * 1024 * 1024, presized));
        ops.Cleanup("\\incomplete32m.bin", presized);
        ops.CloseFile("\\incomplete32m.bin", presized);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.False(ops.HasActiveWrites);
        Assert.Single(notifications);

        // Case 2: UnauthorizedAccessException (403) within 64 MiB cap -> retained in RAM, notifies ONCE, does not spam on retries, recovers when permission restored.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new UnauthorizedAccessException("403 Forbidden");
        var perm = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\perm.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, perm));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\perm.bin", new byte[1024], out _, 0, perm));
        ops.Cleanup("\\perm.bin", perm);
        ops.CloseFile("\\perm.bin", perm);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(2, notifications.Count);

        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(2, notifications.Count); // No repeated notification spam on retry!

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("perm.bin"));

        // Case 3: DriveLimitException (storageQuotaExceeded) within cap -> retained in RAM, notifies ONCE, recovers once quota is freed.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new DriveLimitException("Quota full", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");
        var quota = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\quota.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, quota));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\quota.bin", new byte[1024], out _, 0, quota));
        ops.Cleanup("\\quota.bin", quota);
        ops.CloseFile("\\quota.bin", quota);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(3, notifications.Count);

        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(3, notifications.Count);

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token, respectBackoff: false);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("quota.bin"));

        // Case 3b: DriveApiException(403, "rateLimitExceeded") -> treated as transient (retained in RAM, notifies ONCE immediately per HIGH-3, then recovers).
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new DriveApiException("Rate limit", HttpStatusCode.Forbidden, "rateLimitExceeded");
        var rateLimited = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\rate.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, rateLimited));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\rate.bin", new byte[512], out _, 0, rateLimited));
        ops.Cleanup("\\rate.bin", rateLimited);
        ops.CloseFile("\\rate.bin", rateLimited);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(4, notifications.Count);

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("rate.bin"));

        // Case 4: Pending RAM cap exceeded (> 4096 bytes) on transient error -> NOT queued, notifies user.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new IOException("Transient error");
        var overCap = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\overcap.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, overCap));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\overcap.bin", new byte[8192], out _, 0, overCap));
        ops.Cleanup("\\overcap.bin", overCap);
        ops.CloseFile("\\overcap.bin", overCap);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(5, notifications.Count);

        // Case 5: Body already committed (IsDirty == false), post-commit timestamp sync throws -> NO conflict copy, NOT queued.
        backend.OnPutVersionEntryAsync = null;
        backend.OnSetModifiedTimeAsync = (_, _, _, _, _) => throw new IOException("Timestamp update failed");
        var tsOnly = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-only.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, tsOnly));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-only.txt", "body-ok"u8.ToArray(), out _, 0, tsOnly));
        Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-only.txt", null, null, new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), tsOnly));
        ops.Cleanup("\\ts-only.txt", tsOnly);
        ops.CloseFile("\\ts-only.txt", tsOnly);
        Assert.Equal(0, ops.PendingSaveCount);
        var files = await inner.ListChildrenNowAsync("");
        Assert.Contains(files, f => f.Path == "ts-only.txt");
        Assert.DoesNotContain(files, f => f.Path.StartsWith("ts-only (このPCで変更 ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A1_StopCoreAsync_flushes_pending_saves_before_cancelling_stop_token()
    {
        var (inner, _, _) = CreateLocalVault("a1-stop-flush");
        await using var backend = new InterceptingBackend(inner);
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;

        var failTransient = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failTransient) throw new IOException("Offline during Cleanup.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var provider = new DokanUsbDriveProvider(backend, "v-a1-stop", "StopFlushVault");
        provider.Start();

        var ops = provider.OperationsForTestingInternal;
        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\saved-on-unmount.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\saved-on-unmount.txt", "last-chance-payload"u8.ToArray(), out _, 0, info));
        ops.Cleanup("\\saved-on-unmount.txt", info);
        ops.CloseFile("\\saved-on-unmount.txt", info);

        Assert.Equal(1, ops.PendingSaveCount);
        Assert.True(provider.IsTransferring);

        failTransient = false;
        await provider.StopAsync();

        using var ms = new MemoryStream();
        await inner.ReadFileAsync("saved-on-unmount.txt", ms);
        Assert.Equal("last-chance-payload", Encoding.UTF8.GetString(ms.ToArray()));
    }

    // ---------------------------------------------------------------- D1 & D3

    [Fact]
    public void D1_EnsureRamCapacityZeroingOld_zeroes_previous_backing_array_on_growth()
    {
        var secret = Encoding.UTF8.GetBytes("TOP-SECRET-PLAINTEXT-BUFFER-PAYLOAD-0123456789");
        var ms = new MemoryStream(64);
        ms.Write(secret, 0, secret.Length);
        Assert.True(ms.TryGetBuffer(out var oldSegment));
        var oldBackingArray = oldSegment.Array!;
        Assert.Contains(oldBackingArray, b => b != 0);

        using var grown = VaultDokanOperations.EnsureRamCapacityZeroingOld(ms, 8192);
        Assert.True(grown.Capacity >= 8192);
        Assert.Equal(secret, grown.ToArray());
        // Old backing array must be completely wiped to 0x00!
        Assert.All(oldBackingArray, b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public async Task D3_MapError_returns_DiskFull_for_storageQuotaExceeded_and_Error_for_uploadLimitExceeded()
    {
        var (inner, _, _) = CreateLocalVault("d3-diskfull");
        await using var backend = new InterceptingBackend(inner);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "D3Test", cts.Token);

        backend.OnPutVersionEntryAsync = (_, _, _, _, _) =>
            throw new DriveLimitException("Storage quota exceeded", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");

        var quotaInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\q.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, quotaInfo));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\q.txt", "hello"u8.ToArray(), out _, 0, quotaInfo));
        Assert.Equal(DokanResult.DiskFull, ops.FlushFileBuffers("\\q.txt", quotaInfo));
        ops.Cleanup("\\q.txt", quotaInfo);
        ops.CloseFile("\\q.txt", quotaInfo);

        backend.OnPutVersionEntryAsync = (_, _, _, _, _) =>
            throw new DriveLimitException("750GB daily limit", TimeSpan.FromHours(1), HttpStatusCode.Forbidden, "uploadLimitExceeded");

        var dailyInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\d.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, dailyInfo));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\d.txt", "hello"u8.ToArray(), out _, 0, dailyInfo));
        Assert.Equal(DokanResult.Error, ops.FlushFileBuffers("\\d.txt", dailyInfo));
        ops.Cleanup("\\d.txt", dailyInfo);
        ops.CloseFile("\\d.txt", dailyInfo);
    }

    // ---------------------------------------------------------------- A2: WriteProtection for read-only shared vaults

    private sealed class CapabilitiesHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task A2_DriveApi_CanEditFolderAsync_and_DokanUsbDriveProvider_WriteProtection()
    {
        var readOnlyApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"capabilities":{"canEdit":false,"canAddChildren":false}}""", Encoding.UTF8, "application/json")
            }));
        Assert.False(await readOnlyApi.CanEditFolderAsync("folder-ro", CancellationToken.None));

        var writableApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"capabilities":{"canEdit":true,"canAddChildren":true}}""", Encoding.UTF8, "application/json")
            }));
        Assert.True(await writableApi.CanEditFolderAsync("folder-rw", CancellationToken.None));

        var failingApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        Assert.True(await failingApi.CanEditFolderAsync("folder-err", CancellationToken.None));

        var (inner, _, _) = CreateLocalVault("a2-write-protect");
        await using var backend = new InterceptingBackend(inner) { OnCanWriteAsync = _ => Task.FromResult(false) };
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;

        using var provider = new DokanUsbDriveProvider(backend, "v-a2-ro", "SharedReadOnly");
        provider.Start();
        Assert.True((provider.EffectiveMountOptions & DokanOptions.WriteProtection) != 0);
        await provider.StopAsync();
    }

    // ---------------------------------------------------------------- A8: Live ancestor physical-node verification on delete

    private sealed class HookedStorage(IVaultStorage inner) : IVaultStorage
    {
        public Action<string>? BeforeDelete;

        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Forget(string path) => inner.Forget(path);
        public void Delete(string path) { BeforeDelete?.Invoke(path); inner.Delete(path); }
        public Task DeleteAsync(string path, CancellationToken ct = default) { BeforeDelete?.Invoke(path); return inner.DeleteAsync(path, ct); }
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task A8_planned_delete_aborts_immediately_when_ancestor_moves_after_first_file_deleted()
    {
        var (_, vault, _) = CreateLocalVault("a8-planned");
        using var _ = vault;
        await vault.EnsureDirectoryAsync("a/b/sub");
        await vault.WriteAsync("a/b/f1.txt", new MemoryStream("1"u8.ToArray()));
        await vault.WriteAsync("a/b/f2.txt", new MemoryStream("2"u8.ToArray()));
        await vault.WriteAsync("a/b/sub/f3.txt", new MemoryStream("3"u8.ToArray()));
        await vault.EnsureDirectoryAsync("safe");

        var plan = await vault.CollectFolderDeletePlanAsync("a/b");
        Assert.Equal(3, plan.Files.Count);

        // Delete 1st planned file normally.
        await vault.DeletePhysicalFileAsync(plan.Files[0]);

        // Move grandparent "a" out to "safe/a" immediately (no 2s cache reuse allowed!).
        await vault.MoveAsync("a", "safe/a");

        // Remaining planned files and subdirectories MUST refuse to trash moved items!
        for (var i = 1; i < plan.Files.Count; i++)
            await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(plan.Files[i]));
        foreach (var sub in plan.SubfoldersPostOrder)
            Assert.False(await vault.DeletePhysicalEmptyDirectoryAsync(sub));
        Assert.False(await vault.DeletePhysicalEmptyDirectoryAsync(plan.Root!));

        // Verify the remaining files survived intact at their new location!
        var remainingFiles = plan.Files.Skip(1).Select(f => "safe/" + f.Path).ToList();
        foreach (var movedPath in remainingFiles)
            Assert.NotNull(await vault.FindNowAsync(movedPath));
    }

    [Fact]
    public async Task A8_recursive_delete_stops_and_protects_remaining_files_when_ancestor_moves_mid_delete()
    {
        var folder = Path.Combine(_root, "a8-recursive");
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        var hooked = new HookedStorage(new LocalVaultStorage(folder));
        using var vault = new NativeVault(hooked, key);
        CryptographicOperations.ZeroMemory(key);

        await vault.EnsureDirectoryAsync("outer/target");
        await vault.WriteAsync("outer/target/one.txt", new MemoryStream("one"u8.ToArray()));
        await vault.WriteAsync("outer/target/two.txt", new MemoryStream("two"u8.ToArray()));
        await vault.WriteAsync("outer/target/three.txt", new MemoryStream("three"u8.ToArray()));
        await vault.EnsureDirectoryAsync("safe");

        var deletes = 0;
        var moved = false;
        hooked.BeforeDelete = _ =>
        {
            if (Interlocked.Increment(ref deletes) == 2 && !moved)
            {
                // Move outer -> safe/outer BEFORE 2nd file's delete completes? Wait: we want the move to happen
                // AFTER 1st file is deleted so 2nd file's pre-delete ancestor check catches it!
            }
        };
        // Trigger move immediately after the 1st delete completes by moving inside BeforeDelete on call 1?
        // Wait: BeforeDelete runs right before DeleteAsync(file1). To simulate moving AFTER file1 is deleted and
        // BEFORE file2 is deleted, we wrap via a second vault handle right after delete #1 finishes!
        hooked.BeforeDelete = null;
        var deletedNodes = 0;
        var moveDone = false;
        var outerNode = vault.DirectoryId("outer");
        Assert.NotNull(outerNode);
        // Move "outer" to "safe/outer" after 1st child file is deleted (via a separate NativeVault instance on same storage).
        var key2 = VaultKeys.UnlockWithPassword(folder, "password");
        using var mover = new NativeVault(new LocalVaultStorage(folder), key2);
        CryptographicOperations.ZeroMemory(key2);

        hooked.BeforeDelete = nodePath =>
        {
            if (!moveDone && Interlocked.Increment(ref deletedNodes) == 1)
            {
                // After file 1 is deleted, move outer -> safe/outer asynchronously? Do it synchronously right after file 1?
                // Wait: doing it BEFORE file 1 is deleted tests that even file 1 is caught if moved before its check,
                // whereas we want to verify DeleteDirectoryNodeRecursiveAsync's check before file 2!
                // Simply move right before file 1 is deleted? Wait: AreAncestorsIntactAsync runs BEFORE BeforeDelete.
                // So if we move during file 1's DeleteAsync, file 2's AreAncestorsIntactAsync will catch it and abort!
                moveDone = true;
                mover.Move("outer", "safe/outer");
            }
        };

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("outer/target"));

        // At least 2 of the 3 files (file 2 and file 3) MUST have survived inside safe/outer/target!
        var survived = await mover.ListAsync("safe/outer/target");
        Assert.True(survived.Count >= 2, $"Expected >= 2 surviving files after mid-delete move, got {survived.Count}");
    }

    [Fact]
    public async Task A8_single_file_delete_aborts_when_ancestor_moved_before_delete()
    {
        var folder = Path.Combine(_root, "a8-single");
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        using var vault = new NativeVault(new LocalVaultStorage(folder), key);
        using var mover = new NativeVault(new LocalVaultStorage(folder), key);
        CryptographicOperations.ZeroMemory(key);

        await vault.EnsureDirectoryAsync("dir/sub");
        await vault.WriteAsync("dir/sub/keep.txt", new MemoryStream("precious"u8.ToArray()));
        await vault.EnsureDirectoryAsync("escaped");

        var entry = await vault.FindNowAsync("dir/sub/keep.txt");
        Assert.NotNull(entry);
        Assert.NotNull(entry!.Version);

        // Hook right after DirectoryTable resolves "dir/sub" so "dir" is moved before DeleteVersionedNodeAsync runs!
        var moved = false;
        vault.BeforeDirectoryRegistration = () =>
        {
            if (!moved)
            {
                moved = true;
                mover.Move("dir", "escaped/dir");
            }
            return Task.CompletedTask;
        };

        // DeleteVersionedAsync (versioned single delete) must NOT trash escaped/dir/sub/keep.txt!
        await Assert.ThrowsAnyAsync<IOException>(() => vault.DeleteAsync("dir/sub/keep.txt", entry.Version, CancellationToken.None));
        Assert.NotNull(await mover.FindNowAsync("escaped/dir/sub/keep.txt"));

        // Also test unversioned DeleteAsync on another file!
        vault.BeforeDirectoryRegistration = null;
        await mover.EnsureDirectoryAsync("dir2/sub2");
        await mover.WriteAsync("dir2/sub2/keep2.txt", new MemoryStream("precious2"u8.ToArray()));
        var moved2 = false;
        vault.BeforeDirectoryRegistration = () =>
        {
            if (!moved2)
            {
                moved2 = true;
                mover.Move("dir2", "escaped/dir2");
            }
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<IOException>(() => vault.DeleteAsync("dir2/sub2/keep2.txt"));
        Assert.NotNull(await mover.FindNowAsync("escaped/dir2/sub2/keep2.txt"));
    }

    // ---------------------------------------------------------------- B4 & D2 & B1 integration on DokanUsbDriveProvider

    [Fact]
    public async Task B4_ReadFile_StorageFileChangedException_invalidates_parent_directory_cache()
    {
        var (inner, _, _) = CreateLocalVault("b4-read-invalidate");
        await inner.AddDirectoryAsync("docs");
        using (var ms = new MemoryStream("content-v1"u8.ToArray()))
            await inner.PutFileAsync("docs/a.txt", ms);

        await using var backend = new InterceptingBackend(inner);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "B4Test", cts.Token) { CacheTtlMs = 60_000 };

        // Populate directory cache for "docs".
        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\a.txt", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));
        var callsAfterOpen = ops.DirectoryListCalls;

        // Force StorageFileChangedException during ReadFile.
        backend.OnOpenReadAsync = (_, _, _, _) => throw new StorageFileChangedException("docs/a.txt");
        var buf = new byte[16];
        Assert.Equal(DokanResult.SharingViolation, ops.ReadFile("\\docs\\a.txt", buf, out _, 0, info));
        ops.Cleanup("\\docs\\a.txt", info);
        ops.CloseFile("\\docs\\a.txt", info);

        // Next lookup in "docs" must re-list "docs" because B4 invalidated its directory cache!
        var info2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\a.txt", DokanFileAccess.ReadAttributes, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info2));
        Assert.True(ops.DirectoryListCalls > callsAfterOpen, "Parent directory cache should have been invalidated on StorageFileChangedException.");
        ops.Cleanup("\\docs\\a.txt", info2);
        ops.CloseFile("\\docs\\a.txt", info2);
    }

    [Fact]
    public async Task B1_and_D2_RefreshTick_drops_idle_readahead_and_notifies_individually_up_to_16_dirs()
    {
        var (inner, _, _) = CreateLocalVault("b1-d2-tick");
        var droppedCalls = 0;
        IReadOnlyCollection<string>? nextChanged = ["a", "b", "c"];
        await using var backend = new InterceptingBackend(inner)
        {
            OnDropIdleReadAhead = () => Interlocked.Increment(ref droppedCalls),
            OnChangedDirectoriesAsync = _ => Task.FromResult<IReadOnlyCollection<string>?>(nextChanged)
        };

        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        var notifications = new List<string>();
        DokanUsbDriveProvider.DirectoryUpdatedNotificationForTesting.Value = path => notifications.Add(path);

        using var provider = new DokanUsbDriveProvider(backend, "v-b1-d2", "TickTest");
        provider.Start();
        var letter = provider.MountedLetter!.Value;

        // 3 changed dirs (<= 16) -> 3 individual notifications, and DropIdleReadAhead called.
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(1, droppedCalls);
        Assert.Equal(3, notifications.Count);
        Assert.Contains($"{letter}:\\a", notifications);
        Assert.Contains($"{letter}:\\b", notifications);
        Assert.Contains($"{letter}:\\c", notifications);

        // 17 changed dirs (> 16) -> single root notification.
        notifications.Clear();
        nextChanged = Enumerable.Range(0, 17).Select(i => $"d{i}").ToArray();
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(2, droppedCalls);
        Assert.Single(notifications);
        Assert.Equal($"{letter}:\\", notifications[0]);

        // Even when ChangedDirectoriesAsync throws, DropIdleReadAhead was still called!
        backend.OnChangedDirectoriesAsync = _ => throw new IOException("Simulated feed failure");
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(3, droppedCalls);

        await provider.StopAsync();
    }

    // ---------------------------------------------------------------- D10, D8, B9: CloudFilesProvider

    private sealed class ScriptedCloudBackend : IVaultBackend
    {
        public Func<string, CancellationToken, Task<IReadOnlyList<VaultEntry>>>? OnListChildren;
        public Func<string, CancellationToken, Task>? OnAddDirectory;
        public VaultIndex Index { get; } = new();

        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) =>
            OnListChildren is not null ? OnListChildren(directory, ct) : Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => Task.FromResult(0);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) =>
            OnAddDirectory is not null ? OnAddDirectory(vaultPath, ct) : Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => Task.FromResult(true);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => Task.FromResult<VaultEntry?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task D10_AddLocalDirectoryAsync_sets_rescan_flag_when_vault_directory_creation_fails()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d10-sync")).FullName;
        var movedDir = Directory.CreateDirectory(Path.Combine(syncRoot, "moved-folder")).FullName;
        File.WriteAllText(Path.Combine(movedDir, "child.txt"), "unsent");

        await using var backend = new ScriptedCloudBackend
        {
            OnAddDirectory = (_, _) => throw new IOException("Temporary network error")
        };
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-d10",
            BaselineFile = Path.Combine(_root, "d10.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };

        Assert.False(provider.RescanChangesPendingForTesting);
        await Assert.ThrowsAsync<IOException>(() => provider.AddLocalDirectoryForTestingAsync(movedDir));
        Assert.True(provider.RescanChangesPendingForTesting);
    }

    [Fact]
    public async Task D8_Error363_0x8007016B_is_not_added_to_failed_directories_while_other_errors_are()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d8-sync")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "err363"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "otherErr"));

        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = (dir, _) => dir switch
            {
                "err363" => throw new IOException("Cloud file unsuccessful", unchecked((int)0x8007016B)),
                "otherErr" => throw new IOException("Generic transient I/O error"),
                _ => Task.FromResult<IReadOnlyList<VaultEntry>>([])
            }
        };
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-d8",
            BaselineFile = Path.Combine(_root, "d8.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ => Task.FromResult<IReadOnlyCollection<string>?>(null)
        };

        Assert.True(await provider.FirstRefreshAsync());
        var failed = provider.FailedDirectoriesForTesting;
        Assert.DoesNotContain("err363", failed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("otherErr", failed, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task B9_long_refresh_round_prioritizes_changed_folder_once_prevents_loop_and_resets_on_null()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "b9-sync")).FullName;
        foreach (var name in new[] { "a", "b", "c", "d", "e" })
            Directory.CreateDirectory(Path.Combine(syncRoot, name));

        var visitOrder = new List<string>();
        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = async (dir, ct) =>
            {
                visitOrder.Add(dir);
                await Task.Delay(15, ct);
                return [];
            }
        };

        var feedCalls = 0;
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-b9",
            BaselineFile = Path.Combine(_root, "b9.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangesInterval = TimeSpan.FromMilliseconds(10),
            ChangedDirectories = _ =>
            {
                var call = Interlocked.Increment(ref feedCalls);
                return call switch
                {
                    1 => Task.FromResult<IReadOnlyCollection<string>?>(null), // initial full look: queue is ["", "a", "b", "c", "d", "e"]
                    2 => Task.FromResult<IReadOnlyCollection<string>?>(["e"]), // after "": prioritize "e" ahead of a,b,c,d
                    3 => Task.FromResult<IReadOnlyCollection<string>?>([]) ,   // after "e": let "a" run normally
                    4 => Task.FromResult<IReadOnlyCollection<string>?>(["a"]), // after "a": re-prioritize already-passed "a" once
                    5 => Task.FromResult<IReadOnlyCollection<string>?>(["a"]), // after 2nd "a": repeated "a" -> MUST NOT loop, defer to _failedDirectories!
                    6 => Task.FromResult<IReadOnlyCollection<string>?>(null), // feed reset -> reset _lastFullLookUtc to null
                    _ => Task.FromResult<IReadOnlyCollection<string>?>([])
                };
            }
        };

        Assert.True(await provider.FirstRefreshAsync());

        // "e" must have been prioritized ahead of "c" and "d".
        var idxE = visitOrder.IndexOf("e");
        var idxC = visitOrder.IndexOf("c");
        Assert.True(idxE >= 0 && idxC >= 0 && idxE < idxC, $"Expected 'e' before 'c', order was: [{string.Join(", ", visitOrder)}]");

        // "a" was visited initially + prioritized at most ONCE (total 2 visits), never an infinite loop!
        Assert.Equal(2, visitOrder.Count(d => d == "a"));
        Assert.Contains("a", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

        // Mid-round null feed reset _lastFullLookUtc to null.
        Assert.Null(provider.LastFullLookUtcForTesting);
    }

    // ---------------------------------------------------------------- Audit fix regressions (Items 1, 2, 4, 5, 9)

    [Fact]
    public async Task A1_pending_retry_sending_race_with_same_path_commit_does_not_create_all_zero_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-sending-race");
        await using var backend = new InterceptingBackend(inner);
        var payload = Encoding.UTF8.GetBytes("NON-ZERO-PLAINTEXT-MUST-NOT-BE-ZEROED-IN-FLIGHT-0123456789");

        var failInitial = true;
        var blockRetryPut = false;
        var retryEnteredPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRetryPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedRetryBytes = Array.Empty<byte>();

        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            if (failInitial)
                throw new IOException("Initial transient network outage.");
            if (blockRetryPut && path.Equals("race.txt", StringComparison.OrdinalIgnoreCase))
            {
                blockRetryPut = false;
                retryEnteredPut.TrySetResult();
                await releaseRetryPut.Task.WaitAsync(ct);
                // Read stream AFTER concurrent commit ran ReconcilePendingSavesAfterCommit -> buffer MUST NOT be zeroed while Sending == true!
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, ct);
                observedRetryBytes = copy.ToArray();
                throw new StorageConflictException(path, "Concurrent commit already landed.");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1SendingRace", cts.Token);

        // 1. Initial save fails transiently -> queued in RAM.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\race.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\race.txt", payload, out _, 0, h1));
        ops.Cleanup("\\race.txt", h1);
        ops.CloseFile("\\race.txt", h1);
        Assert.Equal(1, ops.PendingSaveCount);

        var queuedBuffers = ops.SnapshotPendingSaveBuffersForTesting();
        Assert.Single(queuedBuffers);
        Assert.Equal(payload, queuedBuffers[0]);

        // 2. Start FlushPendingSavesAsync and pause it mid-PutVersionEntryAsync.
        failInitial = false;
        blockRetryPut = true;
        var flushTask = Task.Run(() => ops.FlushPendingSavesAsync(cts.Token));
        await retryEnteredPut.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 3. While FlushPendingSavesAsync is in-flight, another handle saves the EXACT same payload to race.txt and succeeds!
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\race.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\race.txt", payload, out _, 0, h2));
        ops.Cleanup("\\race.txt", h2);
        ops.CloseFile("\\race.txt", h2);

        // Pending entry was removed from queue, but its plaintext MUST NOT have been zeroed while Sending == true!
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(payload, queuedBuffers[0]);

        // 4. Release the blocked PutVersionEntryAsync -> throws StorageConflictException -> MUST NOT create an all-zero conflict copy, and MUST zero in finally!
        releaseRetryPut.TrySetResult();
        await flushTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(payload, observedRetryBytes);
        Assert.All(queuedBuffers[0], b => Assert.Equal((byte)0, b));

        var children = await inner.ListChildrenNowAsync("");
        var onlyFile = Assert.Single(children);
        Assert.Equal("race.txt", onlyFile.Path);
        using var verifyMs = new MemoryStream();
        await inner.ReadFileAsync("race.txt", verifyMs);
        Assert.Equal(payload, verifyMs.ToArray());
    }

    [Fact]
    public async Task A1_StopAsync_with_unflushed_offline_pending_save_records_activity_notifies_and_zeroes_plaintext()
    {
        var (inner, _, folder) = CreateLocalVault("a1-stop-offline-notify");
        await using var backend = new InterceptingBackend(inner)
        {
            OnPutVersionEntryAsync = (_, _, _, _, _) => throw new IOException("Still offline during unmount.")
        };

        var vaultId = "v-a1-offline-stop-" + Guid.NewGuid().ToString("N")[..8];
        var profile = new VaultProfile
        {
            Id = vaultId,
            Name = "OfflineStopVault",
            EncryptedFolder = folder,
            SyncFolder = Path.Combine(_root, "sync-" + vaultId)
        };
        var rawKey = VaultKeys.UnlockWithPassword(folder, "password");
        NativeUnlock.Unlock(profile, rawKey, remember: false);
        CryptographicOperations.ZeroMemory(rawKey);

        var notifications = new List<(string Title, string Message)>();
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));

        try
        {
            var provider = new DokanUsbDriveProvider(backend, vaultId, "OfflineStopVault");
            provider.Start();

            var ops = provider.OperationsForTestingInternal;
            var secret = Encoding.UTF8.GetBytes("UNSAVED-OFFLINE-SECRET-DATA-9876543210");
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\offline.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\offline.txt", secret, out _, 0, info));
            ops.Cleanup("\\offline.txt", info);
            ops.CloseFile("\\offline.txt", info);

            Assert.Equal(1, ops.PendingSaveCount);
            Assert.Single(notifications); // HIGH-3: immediate notification on transient offline save failure.
            var buffers = ops.SnapshotPendingSaveBuffersForTesting();
            Assert.Single(buffers);
            Assert.Equal(secret, buffers[0]);

            // Stop while still offline -> final flush still fails -> DrainAndDisposeCoreAsync MUST log ActivityKind.Failed, keep notification, AND wipe RAM!
            await provider.StopAsync();

            Assert.NotEmpty(notifications);
            var failedRecord = Assert.Single(ActivityLog.Shared.Snapshot(), r => r.VaultId == vaultId && r.Kind == ActivityKind.Failed && r.Path == "offline.txt");
            Assert.Contains("Still offline", failedRecord.ErrorMessage);
            Assert.All(buffers[0], b => Assert.Equal((byte)0, b));
        }
        finally
        {
            NativeUnlock.Forget(profile);
            ActivityLog.Shared.Purge(vaultId);
        }
    }

    [Fact]
    public async Task A1_offline_sequential_saves_v1_then_v2_keeps_latest_v2_at_original_path_and_v1_as_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-v1-v2-order");
        await using var backend = new InterceptingBackend(inner);

        var offline = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (offline) throw new HttpRequestException("Offline.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1Order", cts.Token);

        // 1. Offline save v1.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.txt", "version-1-older"u8.ToArray(), out _, 0, h1));
        ops.Cleanup("\\draft.txt", h1);
        ops.CloseFile("\\draft.txt", h1);

        // 2. Offline save v2 to the exact same path.
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.txt", "version-2-latest"u8.ToArray(), out _, 0, h2));
        ops.Cleanup("\\draft.txt", h2);
        ops.CloseFile("\\draft.txt", h2);

        Assert.Equal(2, ops.PendingSaveCount);

        // 3. Network recovers -> latest v2 MUST take "draft.txt", older v1 MUST become the conflict copy!
        offline = false;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "draft.txt");
        Assert.StartsWith("draft (このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("draft.txt", origMs);
        Assert.Equal("version-2-latest", Encoding.UTF8.GetString(origMs.ToArray()));

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal("version-1-older", Encoding.UTF8.GetString(conflictMs.ToArray()));
    }

    [Fact]
    public async Task A1_lost_response_on_FlushFileBuffers_then_Cleanup_conflict_dedups_via_R3_117_without_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-flush-lost-resp-conflict");
        await using var backend = new InterceptingBackend(inner);
        using (var seed = new MemoryStream("v1-initial"u8.ToArray()))
            await inner.PutFileAsync("memo.txt", seed);

        var updatedPayload = "v2-persisted-despite-lost-response"u8.ToArray();
        var putAttempt = 0;
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            var attempt = Interlocked.Increment(ref putAttempt);
            if (attempt == 1)
            {
                // FlushFileBuffers PUT actually persists on the server, then loses the HTTP response!
                await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
                throw new IOException("Connection reset after server committed v2.");
            }
            if (attempt == 2)
            {
                // Subsequent Cleanup retries with stale expected version -> server rejects with StorageConflictException!
                throw new StorageConflictException(path, "Version already advanced by lost-response PUT.");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1FlushLostResp", cts.Token);

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\memo.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\memo.txt", updatedPayload, out _, 0, info));
        Assert.NotEqual(DokanResult.Success, ops.FlushFileBuffers("\\memo.txt", info));

        // Cleanup hits StorageConflictException -> unified pending queue + FlushPendingSavesAsync runs R3-117 SHA-256 check -> zero conflict copy!
        ops.Cleanup("\\memo.txt", info);
        ops.CloseFile("\\memo.txt", info);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(2, backend.PutCalls); // No 3rd PUT for a redundant conflict copy!

        var children = await inner.ListChildrenNowAsync("");
        var single = Assert.Single(children);
        Assert.Equal("memo.txt", single.Path);
        using var ms = new MemoryStream();
        await inner.ReadFileAsync("memo.txt", ms);
        Assert.Equal(updatedPayload, ms.ToArray());
    }

    [Fact]
    public async Task Opus_A2_pending_RAM_save_hitting_404_NotFound_salvages_bytes_as_conflict_copy_instead_of_discarding()
    {
        var (inner, _, _) = CreateLocalVault("opus-a2-404-salvage");
        await using var backend = new InterceptingBackend(inner);
        using (var seed = new MemoryStream("remote-v1"u8.ToArray()))
            await inner.PutFileAsync("report.txt", seed);

        var salvagedPayload = "user-unsaved-edit-must-survive-404"u8.ToArray();
        var phase = 0; // 0: offline transient, 1: 404 on original PUT during FlushPendingSavesAsync, 2: conflict copy succeeds
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            if (phase == 0)
                throw new HttpRequestException("Offline during initial Cleanup.");
            if (phase == 1 && string.Equals(path, "report.txt", StringComparison.Ordinal))
            {
                phase = 2;
                throw new Google.DriveApiException("Not Found", System.Net.HttpStatusCode.NotFound, "notFound");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "OpusA2Salvage", cts.Token);

        var h = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\report.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\report.txt", salvagedPayload, out _, 0, h));
        ops.Cleanup("\\report.txt", h);
        ops.CloseFile("\\report.txt", h);
        Assert.Equal(1, ops.PendingSaveCount);

        // FlushPendingSavesAsync hits HTTP 404 NotFound on the original file/revision -> must salvage as conflict copy!
        phase = 1;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);

        var children = await inner.ListChildrenNowAsync("");
        var salvaged = Assert.Single(children, c => c.Path.StartsWith("report (このPCで変更 ", StringComparison.Ordinal));
        using var savedMs = new MemoryStream();
        await inner.ReadFileAsync(salvaged.Path, savedMs);
        Assert.Equal(salvagedPayload, savedMs.ToArray());

        // Direct Cleanup hitting HTTP 404 NotFound also salvages immediately without discarding RAM bytes!
        var directPayload = "direct-cleanup-404-salvage"u8.ToArray();
        var direct404Once = true;
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            if (direct404Once && string.Equals(path, "direct.txt", StringComparison.Ordinal))
            {
                direct404Once = false;
                throw new Google.DriveApiException("Upload session expired", System.Net.HttpStatusCode.NotFound, "notFound");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\direct.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\direct.txt", directPayload, out _, 0, h2));
        ops.Cleanup("\\direct.txt", h2);
        ops.CloseFile("\\direct.txt", h2);
        Assert.Equal(0, ops.PendingSaveCount);
        var directSalvaged = Assert.Single(await inner.ListChildrenNowAsync(""), c => c.Path.StartsWith("direct (このPCで変更 ", StringComparison.Ordinal));
        using var directMs = new MemoryStream();
        await inner.ReadFileAsync(directSalvaged.Path, directMs);
        Assert.Equal(directPayload, directMs.ToArray());
    }

    [Fact]
    public async Task Program_RunVaultBridgeAsync_unlock_lock_and_teardown_lifecycle_is_clean()
    {
        Assert.True(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
            && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal),
            "Windows Cloud Files API (cldapi.dll) is required to verify RunVaultBridgeAsync.");

        // Verify SyncRootManager WinRT contract constants, StartupRegistration read-only status, and TrayApplication bridge lifecycle predicates.
        Assert.Equal((2, 4, 1, 0x100), (SyncRootManager.HydrationFull, SyncRootManager.HydrationAutoDehydrationAllowed, SyncRootManager.PopulationFull, SyncRootManager.InSyncFileLastWriteTime));
        Assert.EndsWith("CryptDrive.lnk", StartupRegistration.LinkPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(StartupRegistration.Read(), await StartupRegistration.ReadAsync());
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "bridge-vault"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var syncRoot = Path.Combine(Path.GetTempPath(), "CryptDriveBridgeTest-" + Guid.NewGuid().ToString("N")[..8], "Vault");
        var vault = new VaultProfile { Id = "bridge-" + Guid.NewGuid().ToString("N")[..8], Name = "BridgeTest", EncryptedFolder = created.Folder, ExplorerSync = true, SyncFolder = syncRoot };
        Assert.False(TrayApplication.LeavesExplorerWhenStopped(vault, shownSinceHidden: false, virtualUsb: false));
        Assert.True(TrayApplication.LeavesExplorerWhenStopped(vault, shownSinceHidden: true, virtualUsb: false));
        Assert.False(TrayApplication.LeavesExplorerWhenStopped(vault, shownSinceHidden: true, virtualUsb: true));

        var prevMarks = LockedExplorerFolder.MarkFolderForTesting;
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "bridge-marks");
        var runBridge = typeof(Program).GetMethods(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)
            .Single(m => m.Name.Contains("RunVaultBridgeAsync", StringComparison.Ordinal));
        var published = new TaskCompletionSource<CloudFilesProvider>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleared = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        try
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var bridgeTask = (Task)runBridge.Invoke(null, [vault, false, stop.Token, (Action<CloudFilesProvider?>)(p =>
            {
                if (p is not null) published.TrySetResult(p);
                else if (published.Task.IsCompleted) cleared.TrySetResult(true);
            })])!;

            var liveProvider = await published.Task.WaitAsync(TimeSpan.FromSeconds(20));
            Assert.NotNull(liveProvider);
            Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));

            // Locking the vault wakes RunVaultBridgeAsync, drains & disconnects CloudFilesProvider, hides sync root, and clears callback.
            NativeUnlock.Lock(vault);
            Assert.True(await cleared.Task.WaitAsync(TimeSpan.FromSeconds(20)));
            var hideDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
            while (ShellSyncRootRegistration.IsRegistered(syncRoot) && DateTime.UtcNow < hideDeadline) await Task.Delay(50);
            Assert.False(ShellSyncRootRegistration.IsRegistered(syncRoot));

            stop.Cancel();
            await bridgeTask.WaitAsync(TimeSpan.FromSeconds(15));
        }
        finally
        {
            stop.Cancel();
            NativeUnlock.Lock(vault);
            LockedExplorerFolder.MarkFolderForTesting = prevMarks;
            try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); } catch { }
            try { var parent = Path.GetDirectoryName(syncRoot); if (parent is not null && Directory.Exists(parent)) Directory.Delete(parent, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task CloudFilesProvider_DehydrateFile_dehydrates_hydrated_in_sync_placeholder_to_RecallOnDataAccess()
    {
        const FileAttributes recallOnDataAccess = (FileAttributes)0x00400000;
        Assert.True(
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
            && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
            && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal),
            "Windows Cloud Files API (cldapi.dll) is required to test DehydrateFile.");

        var syncRoot = Path.Combine(Path.GetTempPath(), "CryptDriveDehydrate-" + Guid.NewGuid().ToString("N")[..8], "Vault");
        var (backend, _, _) = CreateLocalVault("cfapi-dehydrate");
        var payload = RandomNumberGenerator.GetBytes(128 * 1024);
        using (var ms = new MemoryStream(payload))
            await backend.PutFileAsync("dehydrate-me.bin", ms);
        var filePath = Path.Combine(syncRoot, "dehydrate-me.bin");
        try
        {
            using var provider = new CloudFilesProvider(syncRoot, backend)
            {
                DisplayName = "CryptDrive dehydrate test",
                VaultId = "vault-dehydrate",
                BaselineFile = Path.Combine(_root, "dehydrate.baseline")
            };
            provider.Start();
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while ((!File.Exists(filePath) || (File.GetAttributes(filePath) & recallOnDataAccess) == 0) && DateTime.UtcNow < deadline)
                await Task.Delay(50);
            Assert.True(File.Exists(filePath), "Cloud placeholder was not materialized.");
            Assert.NotEqual(0, (int)(File.GetAttributes(filePath) & recallOnDataAccess));

            // Hydrate placeholder -> local bytes present, RecallOnDataAccess cleared.
            Assert.True(Wave3RootCauseTests.Hydrate(filePath).Succeeded);
            var hydratedDeadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
            while ((File.GetAttributes(filePath) & recallOnDataAccess) != 0 && DateTime.UtcNow < hydratedDeadline)
                await Task.Delay(50);
            Assert.Equal(0, (int)(File.GetAttributes(filePath) & recallOnDataAccess));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(filePath));
            Assert.Equal(payload, File.ReadAllBytes(filePath));

            // "空き領域を増やす" (DehydrateFile) -> dehydrated back to RecallOnDataAccess while staying in-sync with exact logical length.
            CloudFilesProvider.DehydrateFile(filePath, "dehydrate-me.bin");
            Assert.NotEqual(0, (int)(File.GetAttributes(filePath) & recallOnDataAccess));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(filePath));
            Assert.Equal(payload.Length, new FileInfo(filePath).Length);
        }
        finally
        {
            await backend.DisposeAsync();
            try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); } catch { }
            try { var parent = Path.GetDirectoryName(syncRoot); if (parent is not null && Directory.Exists(parent)) Directory.Delete(parent, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task B9_partial_refresh_round_exceeding_ChangesInterval_queues_out_of_queue_descendants_for_next_round()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "b9-partial-descendants")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "A", "sub"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "B", "sub1"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "B", "sub2"));

        var visitedRound2 = new List<string>();
        var visitedRound3 = new List<string>();
        var currentRound = 1;

        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = async (dir, ct) =>
            {
                if (currentRound == 2)
                {
                    visitedRound2.Add(dir);
                    await Task.Delay(15, ct);
                }
                else if (currentRound == 3)
                {
                    visitedRound3.Add(dir);
                }
                return [];
            }
        };

        var feedCalls = 0;
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-b9-partial",
            BaselineFile = Path.Combine(_root, "b9-partial.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangesInterval = TimeSpan.FromMinutes(1),
            ChangedDirectories = _ =>
            {
                var call = Interlocked.Increment(ref feedCalls);
                return call switch
                {
                    1 => Task.FromResult<IReadOnlyCollection<string>?>(null),  // Round 1: initial full look populates _knownDirectories & sets _lastFullLookUtc
                    2 => Task.FromResult<IReadOnlyCollection<string>?>(["B"]), // Round 2 (everything == false): queue is ["B", "B/sub1", "B/sub2"]
                    3 => Task.FromResult<IReadOnlyCollection<string>?>(["A"]), // Mid-round 2 poll: "A" changed while "A/sub" was neither in queue nor processed!
                    _ => Task.FromResult<IReadOnlyCollection<string>?>([])
                };
            }
        };

        // Round 1: initial full look (keep normal ChangesInterval so Round 1 never steals Round 2's scripted mid-round feed calls under cold JIT).
        Assert.True(await provider.FirstRefreshAsync());
        Assert.NotNull(provider.LastFullLookUtcForTesting);

        // Round 2: partial refresh (everything == false) exceeds ChangesInterval; mid-round change arrives for "A".
        provider.ChangesInterval = TimeSpan.FromMilliseconds(10);
        currentRound = 2;
        Assert.True(await provider.RefreshRoundAsync());

        Assert.Contains("A", visitedRound2, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("A/sub", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

        // Round 3: "A/sub" queued in _failedDirectories MUST be reconciled on the next round!
        currentRound = 3;
        Assert.True(await provider.RefreshRoundAsync());
        Assert.Contains("A/sub", visitedRound3, StringComparer.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Convergence Round 2 fixes

    [Fact]
    public async Task A1_offline_sequential_saves_A_B_A_keeps_latest_A_at_original_path_and_B_as_sole_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-a-b-a-order");
        await using var backend = new InterceptingBackend(inner);

        var offline = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (offline) throw new HttpRequestException("Offline.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var payloadA = "content-A-latest-reverted"u8.ToArray();
        var payloadB = "content-B-intermediate"u8.ToArray();

        using var cts = new CancellationTokenSource();
        // Exact cap for A + B: retiring old A must reclaim its bytes so A -> B -> A fits within MaxPendingSaveBytes.
        using var ops = new VaultDokanOperations(backend, "A1ABA", cts.Token)
        {
            MaxPendingSaveBytes = payloadA.Length + payloadB.Length
        };

        // 1. Offline save A.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadA, out _, 0, h1));
        ops.Cleanup("\\cycle.txt", h1);
        ops.CloseFile("\\cycle.txt", h1);
        var initialABuffer = Assert.Single(ops.SnapshotPendingSaveBuffersForTesting());

        // 2. Offline save B (marks old A as ConflictCopyOnly).
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadB, out _, 0, h2));
        ops.Cleanup("\\cycle.txt", h2);
        ops.CloseFile("\\cycle.txt", h2);
        Assert.Equal(2, ops.PendingSaveCount);

        // 3. Offline revert & save A again -> must retire & zero old A, mark B as ConflictCopyOnly, and enqueue latest A!
        var h3 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h3));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadA, out _, 0, h3));
        ops.Cleanup("\\cycle.txt", h3);
        ops.CloseFile("\\cycle.txt", h3);

        Assert.Equal(2, ops.PendingSaveCount);
        Assert.Equal(payloadA.Length + payloadB.Length, ops.PendingSaveBytes);
        Assert.All(initialABuffer, b => Assert.Equal((byte)0, b));

        // 4. Network recovers -> original path MUST hold A, sole conflict copy MUST hold B, no redundant A conflict copy!
        offline = false;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "cycle.txt");
        Assert.StartsWith("cycle (このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("cycle.txt", origMs);
        Assert.Equal(payloadA, origMs.ToArray());

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal(payloadB, conflictMs.ToArray());
    }

    [Fact]
    public async Task A1_idle_pending_save_does_not_block_sleep_or_FindFileInUse_respects_DriveLimit_backoff_and_defers_for_write_open_handle()
    {
        var (inner, _, _) = CreateLocalVault("a1-idle-backoff-busy");
        await using var backend = new InterceptingBackend(inner);
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (_, _) => { };

        using (var seed = new MemoryStream("seed-v0"u8.ToArray()))
            await inner.PutFileAsync("limited.txt", seed);

        var vaultId = "v-a1-idle-" + Guid.NewGuid().ToString("N")[..8];
        var throwQuotaLimit = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (throwQuotaLimit)
                throw new DriveLimitException("Quota exceeded", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var provider = new DokanUsbDriveProvider(backend, vaultId, "IdleBackoffVault");
        provider.Start();
        var ops = provider.OperationsForTestingInternal;

        try
        {
            // 1. Save fails with DriveLimitException -> queued in RAM, idle.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\limited.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\limited.txt", "quota-pending"u8.ToArray(), out _, 0, h1));
            ops.Cleanup("\\limited.txt", h1);
            ops.CloseFile("\\limited.txt", h1);

            Assert.Equal(1, ops.PendingSaveCount);
            // Idle pending save MUST NOT report active data movement (sleep guard) or file-in-use (lock guard),
            // while IsTransferring / AnyTransferring remain true (shutdown / delete / rename guard).
            Assert.False(ops.HasActiveWrites);
            Assert.False(provider.IsActivelyMovingData);
            Assert.False(DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId));
            Assert.False(DokanUsbDriveProvider.AnyActivelyMovingData);
            Assert.Null(ops.FindFileInUse(provider.MountedLetter, "limited.txt"));
            Assert.Null(DokanUsbDriveProvider.FindFileInUse(vaultId, "limited.txt"));
            Assert.True(provider.IsTransferring);
            Assert.True(DokanUsbDriveProvider.IsVaultTransferring(vaultId));
            Assert.True(DokanUsbDriveProvider.AnyTransferring);

            // 2. Periodic flush (respectBackoff: true) before WaitBeforeRetry elapses MUST skip without hitting Drive API.
            var putsBeforeBackoffFlush = backend.PutCalls;
            var currentBeforeBackoffFlush = backend.CurrentFileCalls;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: true);
            Assert.Equal(putsBeforeBackoffFlush, backend.PutCalls);
            Assert.Equal(currentBeforeBackoffFlush, backend.CurrentFileCalls);
            Assert.Equal(1, ops.PendingSaveCount);

            // 3. Open an existing file for write BEFORE its first WriteFile (dirty == false, not in _activeWrites) ->
            //    IsPendingTargetBusy MUST still defer flush even with respectBackoff: false!
            throwQuotaLimit = false;
            var openWriteInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\limited.txt", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, openWriteInfo));
            Assert.False(ops.HasActiveWrites);
            var putsWhileWriteOpen = backend.PutCalls;
            var currentWhileWriteOpen = backend.CurrentFileCalls;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(putsWhileWriteOpen, backend.PutCalls);
            Assert.Equal(currentWhileWriteOpen, backend.CurrentFileCalls);
            Assert.Equal(1, ops.PendingSaveCount);

            // Close the un-written handle without writing.
            ops.Cleanup("\\limited.txt", openWriteInfo);
            ops.CloseFile("\\limited.txt", openWriteInfo);

            // 4. Now flush with respectBackoff: false (e.g. final unmount flush) -> actively moves data and commits cleanly.
            var enteredPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
            {
                enteredPut.TrySetResult();
                await releasePut.Task.WaitAsync(ct);
                return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
            };

            var flushTask = Task.Run(() => ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false));
            await enteredPut.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(provider.IsActivelyMovingData);
            Assert.True(DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId));
            Assert.True(DokanUsbDriveProvider.AnyActivelyMovingData);

            releasePut.TrySetResult();
            await flushTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, ops.PendingSaveCount);
            Assert.False(provider.IsActivelyMovingData);
            Assert.False(provider.IsTransferring);
            using var verifyMs = new MemoryStream();
            await inner.ReadFileAsync("limited.txt", verifyMs);
            Assert.Equal("quota-pending", Encoding.UTF8.GetString(verifyMs.ToArray()));
        }
        finally
        {
            await provider.StopAsync();
        }
    }
}
}

// ============================================================================
// Consolidated from: Stage4FinalAuditFixesTests.cs (14 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Regression tests for the Stage 4 Wave 2 final-audit fixes:
/// CB-02/FIX-11 (NativeVaultBackend.ListChildrenNowAsync absent-cache bypass &amp; remote deletion),
/// CB-05 &amp; CB-08 (NativeVault vault.cryptomator transient IOException propagation &amp; symlink.c9r preservation),
/// CB-06, CB-07 &amp; CB-10(1) (DriveApi Shared Drive changes, DriveVaultStorage DeleteEmptyDirectoryAsync binding &amp; Forget root listing invalidation),
/// CB-01 &amp; NN-03 (CopyVaultToDrive conflict rejection / same-vault resume / upload order &amp; dotfile auto-rename),
/// CB-13(1) &amp; FIX-25 (NativeUnlock.ImportAndUnlock epoch fence &amp; VaultKeys.RefreshCachedSoon deleted-cache guard),
/// CB-15, CB-16, CB-22, CB-24(1), FB-02 &amp; CB-28 (CFAPI status constant, ExplorerPane.Rebase filter clear, SecretBox re-mask caret, AltGr shortcut guard, GlideScroll termination &amp; General page subtitle).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Stage4FinalAuditFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "stage4-" + Guid.NewGuid().ToString("N")[..8]);

    public Stage4FinalAuditFixesTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        NativeUnlock.BeforeUnlockCommitForTesting = null;
        VaultKeys.RememberedFolderForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private (string Folder, byte[] Key) MakeLocalVault(string name, string password = "pw")
    {
        var dir = Path.Combine(_root, name);
        CryptomatorVaultCreator.Create(dir, password);
        return (dir, VaultKeys.UnlockWithPassword(dir, password));
    }

    private (MemoryDrive Drive, DriveVaultStorage Storage, byte[] Key) MakeDriveVault(string password = "pw")
    {
        var (local, key) = MakeLocalVault("seed-" + Guid.NewGuid().ToString("N")[..6], password);
        var drive = new MemoryDrive();
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-" + Guid.NewGuid().ToString("N")[..6] + ".txt")
        };
        var (files, emptyFolders) = TransferQueue.VaultFilesOf(local);
        foreach (var empty in emptyFolders)
            storage.CreateDirectory(Path.GetRelativePath(local, empty).Replace('\\', '/'));
        foreach (var file in files)
            storage.WriteAllBytes(Path.GetRelativePath(local, file).Replace('\\', '/'), File.ReadAllBytes(file));
        return (drive, storage, key);
    }

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
        return (dispatcher!, () =>
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(10));
        });
    }

    private static async Task<TransferJob> WaitFinishedAsync(TransferJob job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.IsActive && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.False(job.IsActive, $"Transfer job did not finish: {job.State} ({job.Detail})");
        return job;
    }

    // ---------------------------------------------------------------- 1. CB-02 / FIX-11

    [Fact]
    public async Task CB02_FIX11_ListChildrenNow_bypasses_absent_cache_and_handles_remote_deletion_cleanly()
    {
        var (drive, storageA, key) = MakeDriveVault();
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-b-" + Guid.NewGuid().ToString("N")[..6] + ".txt")
        };
        using var vaultA = new NativeVault(storageA, key.ToArray());
        using var vaultB = new NativeVault(storageB, key.ToArray());
        await using var backendA = new NativeVaultBackend(vaultA);

        // Prime PC-A's caches while "docs" and "docs/sub" do not exist yet.
        Assert.Empty(await backendA.ListChildrenAsync(""));
        Assert.Empty(await backendA.ListChildrenAsync("docs"));
        Assert.Empty(await backendA.ListChildrenAsync("docs/sub"));

        // PC-B creates case-mismatched "Docs/sub/hello.txt" remotely.
        await vaultB.CreateDirectoryAsync("Docs");
        await vaultB.CreateDirectoryAsync("Docs/sub");
        await vaultB.WriteAsync("Docs/sub/hello.txt", new MemoryStream(Encoding.UTF8.GetBytes("hi")));

        // ListChildrenNowAsync ("now: true") must bypass the negative cache for both nested and case-mismatched paths.
        var subChildren = await backendA.ListChildrenNowAsync("docs/sub");
        Assert.Equal(["Docs/sub/hello.txt"], subChildren.Select(e => e.Path).ToArray());

        var docsChildren = await backendA.ListChildrenNowAsync("docs");
        Assert.Equal(["Docs/sub"], docsChildren.Select(e => e.Path).ToArray());

        // PC-B deletes "Docs" remotely; PC-A must return [] (never DirectoryNotFoundException) and clear stale index entries.
        await vaultB.DeleteAsync("Docs");
        Assert.Empty(await backendA.ListChildrenNowAsync("docs"));
        Assert.Empty(await backendA.ListChildrenNowAsync("docs/sub"));
        Assert.DoesNotContain(backendA.Index.Entries.Keys, path => path.StartsWith("Docs", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- 2. CB-05 & CB-08

    private sealed class FaultingConfigStorage(string location, LocalVaultStorage inner, Func<Exception>? onConfigRead) : IVaultStorage
    {
        public string Location => location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path)
        {
            if (string.Equals(path, VaultKeys.VaultConfigFile, StringComparison.Ordinal) && onConfigRead is not null)
                throw onConfigRead();
            return inner.ReadAllBytes(path);
        }
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            inner.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void CB05_NativeVault_propagates_transient_IOException_when_reading_vault_config()
    {
        var (dir, key) = MakeLocalVault("cb05");
        var uniqueLocation = "test-cb05://" + Guid.NewGuid().ToString("N");
        using var failing = new FaultingConfigStorage(uniqueLocation, new LocalVaultStorage(dir), () => new IOException("transient read error"));

        var error = Assert.Throws<IOException>(() => new NativeVault(failing, key.ToArray()));
        Assert.Contains("transient read error", error.Message);

        // FileNotFoundException still falls back cleanly to the default threshold.
        using var missing = new FaultingConfigStorage(uniqueLocation + "-missing", new LocalVaultStorage(dir), () => new FileNotFoundException("missing"));
        using var opened = new NativeVault(missing, key.ToArray());
        Assert.NotNull(opened);
    }

    private sealed class FailingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 64;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("aborted write");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("aborted write");
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CB08_RemoveUnfinishedAsync_preserves_c9s_directory_containing_symlink_c9r()
    {
        var (dir, key) = MakeLocalVault("cb08");
        using var format = new CryptomatorFormat(key.ToArray());
        var longName = new string('s', 190) + ".txt";
        var encrypted = format.EncryptName(longName, "") + ".c9r";
        Assert.True(encrypted.Length > CryptomatorFormat.ShorteningThreshold);
        var shortenedNode = format.DirectoryPath("") + "/" + CryptomatorFormat.ShortenedName(encrypted);

        using var localStorage = new LocalVaultStorage(dir);
        localStorage.CreateDirectory(shortenedNode);
        localStorage.WriteAllBytes(shortenedNode + "/name.c9s", Encoding.UTF8.GetBytes(encrypted));
        localStorage.WriteAllBytes(shortenedNode + "/symlink.c9r", Encoding.UTF8.GetBytes("target"));

        using var vault = new NativeVault(dir, key.ToArray());
        // Trigger WriteAsync failure on the same shortened node so its catch block runs RemoveUnfinishedAsync(node).
        await Assert.ThrowsAsync<IOException>(() => vault.WriteAsync(longName, new FailingReadStream()));

        Assert.True(localStorage.DirectoryExists(shortenedNode));
        Assert.True(localStorage.FileExists(shortenedNode + "/symlink.c9r"));

        // Control: a genuinely unfinished .c9s folder holding only name.c9s is still removed on write failure.
        var emptyLongName = new string('e', 190) + ".txt";
        var emptyEncrypted = format.EncryptName(emptyLongName, "") + ".c9r";
        var emptyNode = format.DirectoryPath("") + "/" + CryptomatorFormat.ShortenedName(emptyEncrypted);
        await Assert.ThrowsAsync<IOException>(() => vault.WriteAsync(emptyLongName, new FailingReadStream()));
        Assert.False(localStorage.DirectoryExists(emptyNode));
    }

    // ---------------------------------------------------------------- 3. CB-06, CB-07, CB-10(1)

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    [Fact]
    public async Task CB06_ChangesCoreAsync_skips_shared_drive_entries_without_fileId()
    {
        const string payload = """
            {
              "newStartPageToken": "tok-2",
              "changes": [
                { "changeType": "drive", "driveId": "0ADrive123", "removed": false },
                { "changeType": "file", "fileId": "", "removed": false },
                { "changeType": "file", "fileId": "file-1", "removed": false, "file": { "id": "file-1", "name": "a.c9r", "mimeType": "application/octet-stream", "size": "12", "modifiedTime": "2026-11-01T00:00:00.000Z", "parents": ["p1"] } }
              ]
            }
            """;
        var api = new DriveApi(_ => Task.FromResult("token"), new StaticJsonHandler(payload)) { RetryDelay = TimeSpan.FromMilliseconds(1) };

        var (changes, next) = await api.ChangesAsync("tok-1", CancellationToken.None);

        Assert.Equal("tok-2", next);
        var single = Assert.Single(changes);
        Assert.Equal("file-1", single.FileId);
        Assert.Equal("a.c9r", single.Item?.Name);
    }

    [Fact]
    public async Task CB07_DeleteEmptyDirectoryAsync_binds_to_expected_item_id_and_returns_false_when_missing_or_replaced()
    {
        var drive = new MemoryDrive();
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-cb07.txt")
        };

        // Missing folder returns false cleanly.
        Assert.False(await storage.DeleteEmptyDirectoryAsync("nonexistent"));

        // Replaced folder after emptiness check must not trash the replacement folder.
        var original = drive.Add(MemoryDrive.RootId, "target", folder: true);
        MemoryDrive.Item? replacement = null;
        var originalGets = 0;
        drive.Intercept = (request, id, _) =>
        {
            if (request.Method == HttpMethod.Get && id == original.Id && ++originalGets == 2 && replacement is null)
            {
                // On DeleteCoreAsync's strongly-consistent files.get(original.Id), simulate concurrent trash + replacement.
                lock (drive.Items)
                {
                    if (drive.Items[original.Id] is { Trashed: false } cur)
                    {
                        cur.Trashed = true;
                        replacement = drive.Add(MemoryDrive.RootId, "target", folder: true);
                    }
                }
            }
            return null;
        };

        var deleted = await storage.DeleteEmptyDirectoryAsync("target");

        Assert.False(deleted);
        Assert.NotNull(replacement);
        Assert.False(replacement!.Trashed);
        Assert.DoesNotContain(replacement.Id, drive.Destructive);
    }

    [Fact]
    public async Task CB10_Forget_top_level_file_invalidates_root_directory_listing_cache()
    {
        var drive = new MemoryDrive();
        drive.Add(MemoryDrive.RootId, "masterkey.cryptomator", folder: false, content: "mk"u8.ToArray());
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-cb10.txt")
        };

        // Populate _listed[""] via root listing.
        var initial = await storage.ListAsync("");
        Assert.Single(initial);

        // Another client adds a new root-level file.
        drive.Add(MemoryDrive.RootId, "vault.cryptomator", folder: false, content: "vc"u8.ToArray());
        Assert.Null(await storage.FindAsync("vault.cryptomator"));

        // Forgetting a root-level file ("masterkey.cryptomator") must also invalidate _listed[""].
        storage.Forget("masterkey.cryptomator");
        var found = await storage.FindAsync("vault.cryptomator");
        Assert.NotNull(found);
        Assert.Equal("vault.cryptomator", found!.Name);
    }

    // ---------------------------------------------------------------- 4. CB-01 & NN-03

    [Fact]
    public async Task CB01_CopyVaultToDrive_orders_files_rejects_collisions_and_resumes_matching_vault()
    {
        var (vaultA, _) = MakeLocalVault("vault-a", "pw-a");
        var (vaultB, _) = MakeLocalVault("vault-b", "pw-b");

        // Verify VaultFilesOf places masterkey.cryptomator first and vault.cryptomator last.
        var (orderedFiles, _) = TransferQueue.VaultFilesOf(vaultA);
        Assert.True(orderedFiles.Count >= 2);
        Assert.Equal("masterkey.cryptomator", Path.GetFileName(orderedFiles[0]));
        Assert.Equal("vault.cryptomator", Path.GetFileName(orderedFiles[^1]));

        var drive = new MemoryDrive();
        drive.Items["root"] = new MemoryDrive.Item { Id = "root", Name = "My Drive", IsFolder = true };
        var cloudFolder = drive.Add("root", VaultCatalog.CloudFolderName, folder: true);

        // Collision 1: remote folder holds a different vault's masterkey.cryptomator.
        var collidingVault = drive.Add(cloudFolder.Id, "OtherVault", folder: true);
        drive.Add(collidingVault.Id, "masterkey.cryptomator", folder: false, content: File.ReadAllBytes(Path.Combine(vaultB, "masterkey.cryptomator")));

        // Collision 2: remote folder holds arbitrary non-vault files.
        var collidingPlain = drive.Add(cloudFolder.Id, "PlainFolder", folder: true);
        drive.Add(collidingPlain.Id, "notes.txt", folder: false, content: "unrelated"u8.ToArray());

        // Resume: remote folder holds vaultA's own masterkey.cryptomator (interrupted before vault.cryptomator).
        var resumeFolder = drive.Add(cloudFolder.Id, "ResumeVault", folder: true);
        drive.Add(resumeFolder.Id, "masterkey.cryptomator", folder: false, content: File.ReadAllBytes(Path.Combine(vaultA, "masterkey.cryptomator")));

        var registry = new GoogleAccountRegistry(null, null, drive);
        var account = registry.AddForTesting("owner@example.com");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var arrived = false;

            var job1 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "OtherVault", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job1.State);
            Assert.Equal(0, drive.ContentBytesSent);
            Assert.False(arrived);

            var job2 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "PlainFolder", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job2.State);
            Assert.Equal(0, drive.ContentBytesSent);
            Assert.False(arrived);

            var arrivedDone = new TaskCompletionSource<DriveVault>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job3 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "ResumeVault", account, v => arrivedDone.TrySetResult(v)));
            Assert.Equal(TransferState.Completed, job3.State);
            var landed = await arrivedDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(resumeFolder.Id, landed.FolderId);
            Assert.Contains(drive.Children(resumeFolder.Id), item => item.Name == "vault.cryptomator");
        }
        finally { stop(); }
    }

    [Fact]
    public void NN03_Dotfile_auto_rename_keeps_leading_dot_before_counter()
    {
        Assert.Equal(".gitignore (2)", TransferQueue.UniqueName(".gitignore", isDirectory: false, name => name == ".gitignore"));

        var folder = Directory.CreateDirectory(Path.Combine(_root, "dotfiles")).FullName;
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "bin/\n");
        var nextLocal = TransferQueue.FreeLocalName(folder, ".gitignore");
        Assert.Equal(".gitignore (2)", Path.GetFileName(nextLocal));

        Assert.Equal(".gitignore - コピー", VaultExplorerWindow.CopyName([".gitignore"], ".gitignore", isDirectory: false));
    }

    // ---------------------------------------------------------------- 5. CB-13(1) & FIX-25

    [Fact]
    public void CB13_ImportAndUnlock_epoch_fence_prevents_key_resurrection_on_concurrent_LockAll()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cb13-settings.json");
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "cb13-keys");
        new AppSettings().Save();

        var (localVault, _) = MakeLocalVault("cb13-vault", "secret-pw");
        var drive = new MemoryDrive();
        var registry = new GoogleAccountRegistry(null, null, drive);
        var session = registry.AddForTesting("owner@example.com");

        var provisional = new VaultProfile
        {
            Id = "vlt-cb13-" + Guid.NewGuid().ToString("N")[..6],
            Name = "ImportVault",
            EncryptedFolder = localVault
        };

        try
        {
            // Simulate concurrent LockAll firing after key verification and right before ImportAndUnlock commits.
            NativeUnlock.BeforeUnlockCommitForTesting = () => NativeUnlock.LockAll([provisional], forgetRemembered: true);
            var imported = NativeUnlock.ImportAndUnlock(
                provisional,
                session,
                "secret-pw",
                isRecoveryKey: false,
                remember: true,
                (settings, profile) => settings with { Vaults = [.. settings.Vaults, profile] });

            Assert.False(imported.Unlocked);
            Assert.False(NativeUnlock.HasKeyInMemory(imported.Profile));
            Assert.False(VaultKeys.IsRemembered(imported.Profile.Id));
        }
        finally
        {
            NativeUnlock.BeforeUnlockCommitForTesting = null;
            NativeUnlock.LockAll([provisional], forgetRemembered: true);
        }
    }

    private sealed class GatedRemoteMasterkeyStorage(string location, byte[] latestBytes, ManualResetEventSlim enteredRead, ManualResetEventSlim releaseRead, ManualResetEventSlim readReturned) : IVaultStorage
    {
        public string Location => location;
        public bool IsRemote => true;
        public StorageEntry? Find(string path) => null;
        public IReadOnlyList<StorageEntry> List(string directory) => [];
        public byte[] ReadAllBytes(string path)
        {
            enteredRead.Set();
            releaseRead.Wait(TimeSpan.FromSeconds(5));
            try { return latestBytes; }
            finally { readReturned.Set(); }
        }
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void WriteAllBytes(string path, byte[] content) => throw new NotSupportedException();
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void CreateDirectory(string path) => throw new NotSupportedException();
        public void Delete(string path) => throw new NotSupportedException();
        public void Move(string oldPath, string newPath) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void FIX25_RefreshCachedSoon_does_not_recreate_deleted_cache_file()
    {
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "fix25-keys");
        var (vault1, _) = MakeLocalVault("fix25-v1", "pw");
        var (vault2, _) = MakeLocalVault("fix25-v2", "pw");
        var oldMasterkey = File.ReadAllBytes(Path.Combine(vault1, VaultKeys.MasterkeyFile));
        var newMasterkey = File.ReadAllBytes(Path.Combine(vault2, VaultKeys.MasterkeyFile));
        Assert.False(oldMasterkey.AsSpan().SequenceEqual(newMasterkey));

        var location = VaultStorage.GoogleDrivePrefix + "fix25-" + Guid.NewGuid().ToString("N");
        VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);
        var cachePath = VaultKeys.MetaPath(location, VaultKeys.MasterkeyFile);
        Assert.True(File.Exists(cachePath));

        using var enteredRead = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        using var readReturned = new ManualResetEventSlim(false);
        VaultStorage.Register(new GatedRemoteMasterkeyStorage(location, newMasterkey, enteredRead, releaseRead, readReturned));

        // UnlockWithPassword uses the cached copy and starts RefreshCachedSoon in the background.
        var key = VaultKeys.UnlockWithPassword(location, "pw");
        CryptographicOperations.ZeroMemory(key);

        Assert.True(enteredRead.Wait(TimeSpan.FromSeconds(5)), "RefreshCachedSoon did not start reading masterkey");
        // Vault is removed / forgotten while RefreshCachedSoon is in flight.
        VaultKeys.ForgetCachedFiles(location);
        Assert.False(File.Exists(cachePath));

        releaseRead.Set();
        Assert.True(readReturned.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(150);

        Assert.False(File.Exists(cachePath));
        Assert.Null(VaultKeys.CachedFile(location, VaultKeys.MasterkeyFile));
    }

    // ---------------------------------------------------------------- 6. CB-15, CB-16, CB-22, CB-24(1), FB-02, CB-28

    [Fact]
    public void CB15_and_CB16_CfapiStatus_constant_and_ExplorerPane_Rebase_clears_filter()
    {
        Assert.Equal(0xC000CF1Bu, CloudFilesProvider.StatusCloudFileRequestCanceled);

        var pane = new ExplorerPane(new ExplorerLocation("v1", "docs/sub"))
        {
            Filter = "report"
        };
        Assert.True(pane.ShowsSearch);

        Assert.True(pane.Rebase("v1", "docs", "archive"));
        Assert.Equal("archive/sub", pane.Path);
        Assert.Equal("", pane.Filter);
        Assert.False(pane.ShowsSearch);
    }

    [Fact]
    public void CB22_SecretBox_eye_toggle_remask_keeps_caret_at_end()
    {
        WindowPagesTests.OnSta(() =>
        {
            var box = new SecretBox();
            var host = new Window
            {
                Content = box,
                Width = 300,
                Height = 100,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                host.Show();
                box.Password = "secret";
                box.Reveal(true);
                Assert.True(box.IsRevealed);
                box.Reveal(false);
                Assert.False(box.IsRevealed);

                // Typing a character into the re-masked PasswordBox must append at Password.Length, not prepend at index 0.
                var hidden = box.Children.OfType<PasswordBox>().Single();
                var composition = new TextComposition(InputManager.Current, hidden, "!");
                var args = new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, composition)
                {
                    RoutedEvent = TextCompositionManager.TextInputEvent
                };
                hidden.RaiseEvent(args);

                Assert.Equal("secret!", box.Password);
            }
            finally { host.Close(); }
        });
    }

    [Fact]
    public void CB24_VaultExplorerWindow_AltGr_does_not_trigger_Ctrl_only_shortcuts()
    {
        var (vaultDir, key) = MakeLocalVault("cb24");
        var vault = new VaultProfile { Id = "vlt-cb24-" + Guid.NewGuid().ToString("N")[..6], Name = "AltGrTest", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cb24-settings.json");
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                static bool Press(VaultExplorerWindow w, Key k, ModifierKeys mods)
                {
                    w.ModifiersForTesting = () => mods;
                    using var source = new HwndSource(new HwndSourceParameters("keys"));
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    w.RaiseEvent(args);
                    return args.Handled;
                }

                // AltGr (Ctrl+Alt) must not fire Ctrl-only or Alt-only shortcuts.
                foreach (var k in new[] { Key.T, Key.W, Key.L, Key.F, Key.E, Key.N, Key.C, Key.V, Key.A, Key.D })
                    Assert.False(Press(window, k, ModifierKeys.Control | ModifierKeys.Alt), $"AltGr+{k} should not be handled");

                // Control check: pure Ctrl+T still works.
                Assert.True(Press(window, Key.T, ModifierKeys.Control));
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    [Fact]
    public void FB02_and_CB28_GlideScroll_terminates_on_shrink_or_hide_and_General_subtitle_excludes_license()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "fb02-settings.json");
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            var window = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                // CB-28: General page has heading only (no subtitle, no "ライセンス、" reference).
                var general = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                var texts = AllVisuals<TextBlock>(general).Select(t => t.Text).ToList();
                Assert.Contains("全般", texts);
                Assert.DoesNotContain("表示と言語、自動開始、通知領域アイコン、自動解錠の鍵を設定します。", texts);
                Assert.DoesNotContain(texts, t => t.Contains("ライセンス、", StringComparison.Ordinal));

                // FB-02: GlideScroll terminates both when !IsVisible and when ScrollableHeight shrinks below target.
                var scrollTargetField = typeof(CryptDriveWindow).GetField("_scrollTarget", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var scrollField = typeof(CryptDriveWindow).GetField("_scroll", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var glideMethod = typeof(CryptDriveWindow).GetMethod("GlideScroll", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // 1) When window is not visible, GlideScroll immediately clears _scrollTarget and stops.
                scrollTargetField.SetValue(window, 250.0);
                glideMethod.Invoke(window, [null, EventArgs.Empty]);
                Assert.Null(scrollTargetField.GetValue(window));

                // 2) When window is visible and ScrollableHeight shrinks to 0 (below target), GlideScroll clamps and terminates.
                window.Show();
                var scroll = (ScrollViewer)scrollField.GetValue(window)!;
                scroll.Content = new Border { Height = 20 }; // ScrollableHeight == 0
                scroll.UpdateLayout();
                Assert.Equal(0.0, scroll.ScrollableHeight);

                scrollTargetField.SetValue(window, 500.0);
                glideMethod.Invoke(window, [null, EventArgs.Empty]);
                Assert.Null(scrollTargetField.GetValue(window));
            }
            finally { window.Close(); }
        });
    }

    private static IEnumerable<T> AllVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
                foreach (var child in AllVisuals<T>(VisualTreeHelper.GetChild(root, i)))
                    yield return child;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in AllVisuals<T>(child))
                yield return nested;
    }
}
}

// ============================================================================
// Consolidated from: Wave3RootCauseTests.cs (26 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Vanara.PInvoke;
using Xunit;
using static Vanara.PInvoke.CldApi;
using static Vanara.PInvoke.Kernel32;
using FileAccess = System.IO.FileAccess;
using ActivityKind = CryptDrive.Upload.ActivityKind;

/// <summary>
/// Wave 3 (2026-12-05): the root causes the Fable 5.2 live probes, Microsoft's and the open-source sync engines' lessons
/// and GPT-6.2-sol's audits found under the Wave 2 fixes — above all the three-valued verification principle: a check,
/// a look at the vault or a record that cannot be read now is "not known now", never "changed", "gone" or "empty".
/// <para>
/// The tests marked so run against Windows' Cloud Files for real (sync roots of their own, in the temporary folder): only
/// when CRYPTDRIVE_CLOUD_FILES_TESTS=1. Some start this test assembly again as a second process (a program that is no
/// sync provider saving a document; a provider killed while its vault is unlocked): <see cref="Wave3Child"/>. The
/// others use stand-ins and always run.
/// </para>
/// </summary>
// (the marks' folder is shared with KeptInSyncTests, LockedExplorerFolderTests and ConflictCopyLoopTests: not side by side)
[Collection(LanguageCollection.Name)]
public sealed class Wave3RootCauseTests : IDisposable
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes Pinned = (FileAttributes)0x00080000;
    private readonly string _root = Path.Combine(TestIsolation.Root, "wave3", Guid.NewGuid().ToString("N"));

    public Wave3RootCauseTests()
    {
        Directory.CreateDirectory(_root);
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
    }

    public void Dispose()
    {
        LockedExplorerFolder.MarkFolderForTesting = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool WithCloudFiles =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
        && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
        && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal);

    private static string Sha256Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Notes the plain files of a folder as kept in sync at a lock (the stand-in of a placeholder in sync, as the other tests do).</summary>
    private static void NoteKept(string folder, string vaultId) =>
        LockedExplorerFolder.RecordKeptInSync(folder, "test", isInSync: _ => true,
            attributesOf: info => info is FileInfo ? info.Attributes | FileAttributes.ReparsePoint : info.Attributes, vaultId: vaultId);

    // ================================================================= R-1: the one test for a cloud folder never opened

    [Fact]
    public void R1_a_cloud_folder_never_opened_is_known_by_recall_on_data_access_or_offline()
    {
        // (the attributes Windows gave such a folder in the live probes: exposed, and disguised)
        Assert.True(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00403410));
        Assert.True(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00402010));
        Assert.True(FileHandles.IsUnopenedCloudFolder(FileAttributes.Directory | FileAttributes.Offline));
        // (a populated folder, a file recalled on access, and RECALL_ON_OPEN alone: no)
        Assert.False(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00002410));
        Assert.False(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00403620));
        Assert.False(FileHandles.IsUnopenedCloudFolder(FileAttributes.Directory | (FileAttributes)0x00040000));
        // (the errors of a provider not running, or ended: a folder whose names are in the cloud only)
        Assert.True(FileHandles.IsCloudFileError(new IOException("not running", unchecked((int)0x8007016A))));
        Assert.True(FileHandles.IsCloudFileError(new IOException("terminated", unchecked((int)0x80070194))));
        Assert.False(FileHandles.IsCloudFileError(new IOException("sharing", unchecked((int)0x80070020))));
        Assert.False(FileHandles.IsCloudFileError(new UnauthorizedAccessException()));
    }

    // ================================================================= R-6 / N-6 / W-06: records that cannot be read now

    /// <summary>
    /// R-6 (GPT SYNC-08): the sync baselines that cannot be read now (another program holds them) are "not known now",
    /// never "empty": nothing is written over them while they cannot be read, and once they can, the changes made meanwhile
    /// are kept with what they held. Up to Wave 2 the first change wrote one ancestor over every file's.
    /// </summary>
    [Fact]
    public void R6_baselines_that_cannot_be_read_now_are_never_written_over()
    {
        var file = Path.Combine(_root, "held.sync");
        using (var first = new SyncState(file, "vault-r6"))
        {
            first.SetBaseline("a.txt", new SyncBaseline("vault-r6", "o1", "r1", "AA", 1, "id-a"));
            first.SetBaseline("b.txt", new SyncBaseline("vault-r6", "o2", "r2", "BB", 2, "id-b"));
        }
        var before = File.ReadAllBytes(file);
        SyncState second;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = new SyncState(file, "vault-r6");
            Assert.Equal(RecordRead.Unread, second.State);
            Assert.Null(second.GetBaseline("a.txt"));
            second.SetBaseline("c.txt", new SyncBaseline("vault-r6", "o3", "r3", "CC", 3, "id-c"));
            second.ForgetBaselines("b.txt");
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        // Readable again: the next change reads it, and the bounded overlays are merged onto what it holds.
        using (second)
        {
            second.SetBaseline("d.txt", new SyncBaseline("vault-r6", "o4", "r4", "DD", 4, "id-d"));
            Assert.Equal(RecordRead.Read, second.State);
            Assert.Equal(0, second.PendingCount);
        }
        using var third = new SyncState(file, "vault-r6");
        Assert.Equal("AA", third.GetBaseline("a.txt")?.PlainSha256);
        Assert.Null(third.GetBaseline("b.txt"));
        Assert.Equal("CC", third.GetBaseline("c.txt")?.PlainSha256);
        Assert.Equal("DD", third.GetBaseline("d.txt")?.PlainSha256);
    }

    /// <summary>R-6 + Option B + Opus F3: a damaged record stays untouched; permanent JSON corruption never leaks _pending* memory.</summary>
    [Fact]
    public void R6_a_damaged_record_is_never_replaced()
    {
        var jsonCorrupt = Path.Combine(_root, "damaged-json.sync");
        DurableFile.Write(jsonCorrupt, "not-valid-json"u8.ToArray(), "CryptDrive sync state v1"u8.ToArray());
        var beforeJson = File.ReadAllBytes(jsonCorrupt);
        using (var state = new SyncState(jsonCorrupt, "vault-r6d"))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            for (var i = 0; i < 200; i++)
                state.SetBaseline($"x-{i}.txt", new SyncBaseline("vault-r6d", "o", "r", "XX", 1, null));
            Assert.Equal(beforeJson, File.ReadAllBytes(jsonCorrupt));
            // Permanent JSON corruption never accumulates pending overlays (0 memory leak).
            Assert.Equal(0, state.PendingCount);
            // This session still remembers what it set in memory, while TryGetKnownBaseline stays fail-closed (false).
            Assert.Equal("XX", state.GetBaseline("x-0.txt")?.PlainSha256);
            Assert.False(state.TryGetKnownBaseline("x-0.txt", out _));
        }
        // Undecryptable DPAPI blob is also kept untouched and stays fail-closed (transiently retryable, Opus F3).
        var dpapiFile = Path.Combine(_root, "damaged.sync");
        File.WriteAllBytes(dpapiFile, [1, 2, 3, 4, 5]);
        using (var unread = new SyncState(dpapiFile, "vault-r6d"))
        {
            Assert.Equal(RecordRead.Unread, unread.State);
            unread.SetBaseline("x-0.txt", new SyncBaseline("vault-r6d", "o", "r", "XX", 1, null));
            Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(dpapiFile));
            Assert.False(unread.TryGetKnownBaseline("x-0.txt", out _));
        }
        // Nothing there: a first start, read, empty.
        using var fresh = new SyncState(Path.Combine(_root, "none", "fresh.sync"), "vault-r6d");
        Assert.Equal(RecordRead.Read, fresh.State);
    }

    /// <summary>N-6: unified SyncState protects conflict copies while locked, and ForgetRecordsOf removes .sync plus legacy files.</summary>
    [Fact]
    public void N6_conflict_copies_that_cannot_be_read_now_are_never_written_over_and_go_with_the_vault()
    {
        var root = Path.Combine(_root, "folder-n6");
        var previous = SyncState.Folder;
        SyncState.Folder = Path.Combine(_root, "sync");
        try
        {
            var stateFile = SyncState.FileFor(root, "vault-n6");
            var legacyBaseline = Path.ChangeExtension(stateFile, ".baseline");
            var legacyCopies = Path.ChangeExtension(stateFile, ".copies");
            using (var initial = new SyncState(stateFile, "vault-n6"))
            {
                initial.SetBaseline("a.txt", new SyncBaseline("vault-n6", "o", "r", "AA", 1, null));
                initial.SetCopy("plan.txt", new KeptCopy("plan (copy).txt", "AB", 2, "o9", "r9"));
            }
            File.WriteAllBytes(legacyBaseline, [1]);
            File.WriteAllBytes(legacyCopies, [2]);
            var before = File.ReadAllBytes(stateFile);
            using (new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                using var unread = new SyncState(stateFile, "vault-n6");
                Assert.Equal(RecordRead.Unread, unread.State);
                unread.SetCopy("other.txt", new KeptCopy("other (copy).txt", "CD", 3));
                unread.RemoveCopy("other.txt");
            }
            Assert.Equal(before, File.ReadAllBytes(stateFile));
            using (var check = new SyncState(stateFile, "vault-n6"))
                Assert.True(check.ContainsCopy("plan.txt"));
            SyncState.ForgetRecordsOf(root, "vault-n6");
            Assert.False(File.Exists(stateFile));
            Assert.False(File.Exists(legacyBaseline));
            Assert.False(File.Exists(legacyCopies));
        }
        finally { SyncState.Folder = previous; }
    }

    /// <summary>Option B: 500ms debounced SyncState coalesces routine writes and persists reliably on Flush() / Dispose().</summary>
    [Fact]
    public void OptionB_SyncState_debounced_writes_coalesce_and_flush_on_Flush_and_Dispose()
    {
        var file = Path.Combine(_root, "debounced.sync");
        using (var state = new SyncState(file, "vault-db", TimeSpan.FromSeconds(10)))
        {
            state.SetBaseline("a.txt", new SyncBaseline("vault-db", "o1", "r1", "AA", 1, "id-a"));
            state.SetBaseline("b.txt", new SyncBaseline("vault-db", "o2", "r2", "BB", 2, "id-b"));
            // Debounced: not flushed to disk yet until Flush() or Dispose().
            Assert.False(File.Exists(file));
            state.Flush();
            Assert.True(File.Exists(file));
            // Immediate critical write (flushNow: true) persists right away.
            state.SetCopy("c.txt", new KeptCopy("c (copy).txt", "CC", 3), flushNow: true);
            using var mid = new SyncState(file, "vault-db");
            Assert.Equal("AA", mid.GetBaseline("a.txt")?.PlainSha256);
            Assert.True(mid.ContainsCopy("c.txt"));
            // Deferred write persisted automatically on Dispose().
            state.SetBaseline("d.txt", new SyncBaseline("vault-db", "o4", "r4", "DD", 4, "id-d"));
        }
        using var reloaded = new SyncState(file, "vault-db");
        Assert.Equal("DD", reloaded.GetBaseline("d.txt")?.PlainSha256);
    }

    /// <summary>Option B: FileHandles.CaptureStamp captures NTFS USN on both sync and async handles and detects edits or timestamp tampers.</summary>
    [Fact]
    public void OptionB_CaptureStamp_tracks_NTFS_USN_on_sync_and_async_handles_and_detects_edits()
    {
        var file = Path.Combine(_root, "stamp.bin");
        File.WriteAllText(file, "12345");
        var time = File.GetLastWriteTimeUtc(file);
        LocalFileStamp syncStamp, asyncStamp;
        using (var handle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete))
            syncStamp = FileHandles.CaptureStamp(handle);
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
            asyncStamp = FileHandles.CaptureStamp(fs.SafeFileHandle);

        Assert.Equal(5, syncStamp.Length);
        Assert.Equal(syncStamp.FileId, asyncStamp.FileId);
        Assert.Equal(syncStamp.Usn, asyncStamp.Usn);
        if (syncStamp.Usn is > 0)
        {
            Assert.True(asyncStamp.MatchesUnchanged(syncStamp));
            // Same-length overwrite with restored LastWriteTime still advances NTFS USN & ChangeTime -> MatchesUnchanged is false.
            File.WriteAllText(file, "54321");
            File.SetLastWriteTimeUtc(file, time);
            using var afterHandle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete);
            var editedStamp = FileHandles.CaptureStamp(afterHandle);
            Assert.False(editedStamp.MatchesUnchanged(syncStamp));
        }
    }

    /// <summary>DurableFile: no record is null (a first start); a record that is there but cannot be read throws, never null.</summary>
    [Fact]
    public async Task A_durable_record_tells_none_from_unreadable()
    {
        var entropy = "test"u8.ToArray();
        Assert.Null(DurableFile.Read(Path.Combine(_root, "absent", "none.bin"), entropy));
        var file = Path.Combine(_root, "record.bin");
        DurableFile.Write(file, "hello"u8.ToArray(), entropy);
        Assert.Equal("hello"u8.ToArray(), DurableFile.Read(file, entropy));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => DurableFile.Read(file, entropy));
        // (written while another program reads it a moment: tried again, and kept)
        var holder = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () => { await Task.Delay(150); holder.Dispose(); });
        DurableFile.Write(file, "again"u8.ToArray(), entropy);
        await release;
        Assert.Equal("again"u8.ToArray(), DurableFile.Read(file, entropy));
    }

    // ================================================================= IO-03 / IO-01

    /// <summary>IO-03: a vault's file is taken for sent before only when Drive holds those very bytes (its MD5), never for its length alone.</summary>
    [Fact]
    public void IO3_a_migrated_file_counts_as_sent_only_on_its_checksum()
    {
        var file = Path.Combine(_root, "dir.c9r");
        File.WriteAllBytes(file, "the new directory id ...."u8.ToArray());
        var md5 = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        var length = new FileInfo(file).Length;
        Assert.True(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow, Content: $"md5:{md5}:{length}"), file, CancellationToken.None));
        var other = Convert.ToHexString(MD5.HashData("the old directory id ...."u8.ToArray())).ToLowerInvariant();
        Assert.False(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow, Content: $"md5:{other}:{length}"), file, CancellationToken.None));
        Assert.False(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow), file, CancellationToken.None));
    }

    /// <summary>IO-01: a new file whose content Drive cannot confirm (no checksum) is written, but gives no receipt (a cut file stays).</summary>
    [Fact]
    public async Task IO1_a_new_file_drive_cannot_confirm_gives_no_receipt()
    {
        var confirmed = new MemoryDrive();
        var storage = new DriveVaultStorage(confirmed.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "t1.txt") };
        var landed = await storage.WriteConfirmedAsync("a.c9r", 3, null, stream => stream.WriteAsync("abc"u8.ToArray()).AsTask(), CancellationToken.None);
        Assert.NotNull(landed);
        var blind = new MemoryDrive { OmitChecksums = true };
        var unconfirmed = new DriveVaultStorage(blind.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "t2.txt") };
        Assert.Null(await unconfirmed.WriteConfirmedAsync("b.c9r", 3, null, stream => stream.WriteAsync("abc"u8.ToArray()).AsTask(), CancellationToken.None));
        Assert.NotNull(await unconfirmed.FindAsync("b.c9r"));
    }

    // ================================================================= MS/OSS: the safety valves

    /// <summary>MS/OSS 3.13, 3.14: a name Windows cannot take, or a time before 1601, never stops a folder.</summary>
    [Fact]
    public void A_name_windows_cannot_take_or_a_time_out_of_range_never_stops_a_folder()
    {
        foreach (var good in new[] { "a.txt", "#notes", "日本語.docx", ".hidden", "CONSOLE.txt" }) Assert.True(CloudFilesProvider.IsShowableName(good), good);
        foreach (var bad in new[] { "a:b", "what?", "trailing.", "trailing ", "CON", "nul.txt", "COM1", "lpt9.log", "tab\tname", "" }) Assert.False(CloudFilesProvider.IsShowableName(bad), bad);
        var earliest = CloudFilesProvider.ToFileTime(default);
        Assert.NotEqual(0, earliest.dwHighDateTime | earliest.dwLowDateTime);
        CloudFilesProvider.ToFileTime(new DateTimeOffset(1500, 1, 1, 0, 0, 0, TimeSpan.Zero));
        CloudFilesProvider.ToFileTime(DateTimeOffset.MaxValue);
    }

    /// <summary>
    /// P0-1: a placeholder is never filled from a vault's file of another size (another version there now): a backend
    /// that cannot tell versions apart says so (StorageFileChangedException), and the provider answers Windows with
    /// STATUS_CLOUD_FILE_NOT_IN_SYNC.
    /// </summary>
    [Fact]
    public async Task P0_1_a_placeholder_is_never_filled_from_another_size()
    {
        IVaultBackend vault = new Wave3Vault();
        ((Wave3Vault)vault).Add("grown.bin", RandomNumberGenerator.GetBytes(150));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.OpenReadAsync("grown.bin", 100));
        using var read = await vault.OpenReadAsync("grown.bin", 150);
        Assert.Equal(150, await read.ReadAsync(0, new byte[200], CancellationToken.None));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.OpenReadAsync("gone.bin", 10));
        Assert.Equal(0xC000CF08u, CloudFilesProvider.StatusCloudFileNotInSync);
    }

    /// <summary>P0-4: a deletion called off (NOTIFY_DELETE with IS_UNDELETE) deletes nothing in the vault, and Windows is told yes; actual vault delete runs only on NOTIFY_DELETE_COMPLETION after NTFS removes the file.</summary>
    [Fact]
    public async Task P0_4_a_deletion_called_off_deletes_nothing_in_the_vault()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "undelete")).FullName;
        var full = Path.Combine(folder, "kept.txt");
        File.WriteAllText(full, "kept");
        var vault = new Wave3Vault();
        var entry = vault.Add("kept.txt", "kept"u8.ToArray());
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-undelete", BaselineFile = Path.Combine(_root, "undelete.baseline"), Placeholders = new StandIn(() => true) };
        provider.SyncState.SetBaseline("kept.txt", new SyncBaseline("vault-undelete", entry.ObjectId!, entry.Revision!, null, 4, null), flushNow: true);
        Assert.True((await provider.DeleteDecisionAsync(full, undelete: true)).Succeeded);
        Assert.False(await provider.CompleteDeleteAsync(full, isDirectory: false));
        Assert.True(vault.Has("kept.txt"));
        Assert.Equal(CloudFilesProvider.DeleteFlagIsUndelete, 0x2u);
        // Pre-validation succeeds without deleting yet; while NTFS still holds the file, completion skips vault delete.
        Assert.True((await provider.DeleteDecisionAsync(full, undelete: false)).Succeeded);
        Assert.True(vault.Has("kept.txt"));
        Assert.False(await provider.CompleteDeleteAsync(full, isDirectory: false));
        Assert.True(vault.Has("kept.txt"));
        // Once NTFS removes the file, completion deletes the shared version from the vault.
        File.Delete(full);
        Assert.True(await provider.CompleteDeleteAsync(full, isDirectory: false));
        Assert.False(vault.Has("kept.txt"));
    }

    /// <summary>HIGH-1: Moving an online-only placeholder outside sync root must hydrate and complete NTFS move BEFORE deleting from vault.</summary>
    [Fact]
    public async Task High1_moving_online_only_placeholder_outside_sync_root_hydrates_first_and_deletes_only_on_completion()
    {
        // 1. Unit-level 2-phase completion guard: while source still exists on NTFS, CompleteOutOfRootRenameAsync does NOT delete from vault.
        var unitRoot = Directory.CreateDirectory(Path.Combine(_root, "high1-unit")).FullName;
        var srcFile = Path.Combine(unitRoot, "online.txt");
        File.WriteAllText(srcFile, "payload");
        var outsideDir = Directory.CreateDirectory(Path.Combine(_root, "high1-outside")).FullName;
        var unitVault = new Wave3Vault();
        var unitEntry = unitVault.Add("online.txt", "payload"u8.ToArray());
        using (var unitProvider = new CloudFilesProvider(unitRoot, unitVault) { VaultId = "v-h1-u", BaselineFile = Path.Combine(_root, "h1-u.baseline"), Placeholders = new StandIn(() => true) })
        {
            unitProvider.SyncState.SetBaseline("online.txt", new SyncBaseline("v-h1-u", unitEntry.ObjectId!, unitEntry.Revision!, null, 7, null), flushNow: true);
            await unitProvider.CompleteOutOfRootRenameAsync(srcFile, Path.Combine(outsideDir, "online.txt"), isDirectory: false);
            Assert.True(unitVault.Has("online.txt"), "Vault item must NOT be deleted while source still exists on NTFS.");
            File.Move(srcFile, Path.Combine(outsideDir, "online.txt"));
            await unitProvider.CompleteOutOfRootRenameAsync(srcFile, Path.Combine(outsideDir, "online.txt"), isDirectory: false);
            Assert.False(unitVault.Has("online.txt"), "Vault item must be deleted once NTFS move out of sync root completed.");
        }

        // 2. Real Windows CFAPI end-to-end check: moving an online-only placeholder file AND a non-empty folder containing
        // an online-only placeholder outside sync root hydrates all content and then deletes from vault without resurrection.
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-high1-live";
        var syncRoot = SyncRootPath();
        var payload = RandomNumberGenerator.GetBytes(64 * 1024);
        var folderPayload = RandomNumberGenerator.GetBytes(32 * 1024);
        var vault = new Wave3Vault();
        vault.Add("cloud-only.bin", payload);
        vault.AddDirectory("MoveFolder");
        vault.Add("MoveFolder/inside.bin", folderPayload);
        var src = Path.Combine(syncRoot, "cloud-only.bin");
        var dst = Path.Combine(outsideDir, "moved-cloud-only.bin");
        var srcFolder = Path.Combine(syncRoot, "MoveFolder");
        var dstFolder = Path.Combine(outsideDir, "MoveFolderMoved");
        try
        {
            using var provider = Provider(syncRoot, vault, vaultId);
            provider.Start();
            await WaitUntilAsync(() => File.Exists(src) && (File.GetAttributes(src) & RecallOnDataAccess) != 0 && provider.SyncState.GetBaseline("cloud-only.bin") is not null);
            await WaitUntilAsync(() => Directory.Exists(srcFolder));
            await provider.RefreshDirectoryAsync("MoveFolder");
            var srcFolderChild = Path.Combine(srcFolder, "inside.bin");
            await WaitUntilAsync(() => File.Exists(srcFolderChild) && (File.GetAttributes(srcFolderChild) & RecallOnDataAccess) != 0);
            Assert.True(vault.Has("cloud-only.bin"));
            Assert.True(vault.Has("MoveFolder"));
            Assert.True(vault.Has("MoveFolder/inside.bin"));
            // Moving an ONLINE-ONLY placeholder file out of sync root from a real external process triggers
            // NOTIFY_RENAME (deferred, vault kept!) -> implicit FETCH_DATA hydration -> NOTIFY_RENAME_COMPLETION (vault deleted!).
            Wave3Child.MoveOut(src, dst, _root);
            Assert.Equal(payload, File.ReadAllBytes(dst));
            await WaitUntilAsync(() => !vault.Has("cloud-only.bin"), timeout: TimeSpan.FromSeconds(10));
            Assert.False(vault.Has("cloud-only.bin"));
            Assert.False(File.Exists(src));

            // Moving a NON-EMPTY folder containing an online-only placeholder out of sync root hydrates children
            // at the destination AND deletes the entire folder subtree from the vault without resurrecting!
            Wave3Child.MoveOut(srcFolder, dstFolder, _root);
            Assert.Equal(folderPayload, File.ReadAllBytes(Path.Combine(dstFolder, "inside.bin")));
            await WaitUntilAsync(() => !vault.Has("MoveFolder") && !vault.Has("MoveFolder/inside.bin"), timeout: TimeSpan.FromSeconds(10));
            Assert.False(vault.Has("MoveFolder"));
            Assert.False(vault.Has("MoveFolder/inside.bin"));
            Assert.False(Directory.Exists(srcFolder));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>HIGH-2: NOTIFY_DELETE on a non-empty directory or read-only file returns STATUS_DIRECTORY_NOT_EMPTY / STATUS_CANNOT_DELETE and never deletes vault items.</summary>
    [Fact]
    public async Task High2_notify_delete_rejects_non_empty_directory_and_read_only_file_without_deleting_vault_items()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "high2")).FullName;
        var sub = Directory.CreateDirectory(Path.Combine(folder, "NonEmpty")).FullName;
        File.WriteAllText(Path.Combine(sub, "keep.txt"), "precious");
        var roFile = Path.Combine(folder, "readonly.txt");
        File.WriteAllText(roFile, "locked");
        File.SetAttributes(roFile, FileAttributes.ReadOnly);

        var vault = new Wave3Vault();
        vault.AddDirectory("NonEmpty");
        vault.Add("NonEmpty/keep.txt", "precious"u8.ToArray());
        var roEntry = vault.Add("readonly.txt", "locked"u8.ToArray());
        vault.AddDirectory("EmptyDir");
        var emptyDir = Directory.CreateDirectory(Path.Combine(folder, "EmptyDir")).FullName;
        try
        {
            using var provider = new CloudFilesProvider(folder, vault) { VaultId = "v-h2", BaselineFile = Path.Combine(_root, "h2.baseline"), Placeholders = new StandIn(() => true) };
            provider.SyncState.SetBaseline("readonly.txt", new SyncBaseline("v-h2", roEntry.ObjectId!, roEntry.Revision!, null, 6, null), flushNow: true);

            // Non-empty directory: rejected with STATUS_DIRECTORY_NOT_EMPTY (0xC0000101), vault untouched.
            var dirStatus = await provider.DeleteDecisionAsync(sub, undelete: false, isDirectoryFromCallback: true);
            Assert.Equal(new NTStatus(0xC0000101), dirStatus);
            Assert.True(vault.Has("NonEmpty"));
            Assert.True(vault.Has("NonEmpty/keep.txt"));
            Assert.False(await provider.DeleteFromVaultAsync("NonEmpty", isDirectory: true));
            Assert.True(vault.Has("NonEmpty/keep.txt"));

            // Read-only file: rejected with STATUS_CANNOT_DELETE (0xC0000121), vault untouched.
            var roStatus = await provider.DeleteDecisionAsync(roFile, undelete: false, isDirectoryFromCallback: false);
            Assert.Equal(new NTStatus(0xC0000121), roStatus);
            Assert.True(vault.Has("readonly.txt"));

            // Empty directory: pre-validation succeeds, completion deletes empty directory once removed on NTFS.
            var emptyStatus = await provider.DeleteDecisionAsync(emptyDir, undelete: false, isDirectoryFromCallback: true);
            Assert.True(emptyStatus.Succeeded);
            Assert.True(vault.Has("EmptyDir"));
            Directory.Delete(emptyDir);
            Assert.True(await provider.CompleteDeleteAsync(emptyDir, isDirectory: true));
            Assert.False(vault.Has("EmptyDir"));
        }
        finally
        {
            if (File.Exists(roFile)) File.SetAttributes(roFile, FileAttributes.Normal);
        }

        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-high2-live";
        var syncRoot = SyncRootPath();
        var liveVault = new Wave3Vault();
        liveVault.AddDirectory("Docs");
        liveVault.Add("Docs/keep.txt", "keep-me"u8.ToArray());
        liveVault.AddDirectory("Docs/Nested");
        liveVault.Add("Docs/Nested/deep.txt", "deep-file"u8.ToArray());
        try
        {
            using var liveProvider = Provider(syncRoot, liveVault, vaultId);
            liveProvider.Start();
            var docsDir = Path.Combine(syncRoot, "Docs");
            await WaitUntilAsync(() => Directory.Exists(docsDir));
            await liveProvider.RefreshDirectoryAsync("Docs");
            await WaitUntilAsync(() => File.Exists(Path.Combine(docsDir, "keep.txt")) && Directory.Exists(Path.Combine(docsDir, "Nested")));
            await liveProvider.RefreshDirectoryAsync("Docs/Nested");
            await WaitUntilAsync(() => File.Exists(Path.Combine(docsDir, "Nested", "deep.txt"))
                && liveProvider.SyncState.GetBaseline("Docs/keep.txt") is not null
                && liveProvider.SyncState.GetBaseline("Docs/Nested/deep.txt") is not null);

            // 1) Non-recursive delete rejects non-empty directory and keeps both local & vault files intact.
            Assert.Throws<IOException>(() => Directory.Delete(docsDir, recursive: false));
            Assert.True(Directory.Exists(docsDir));
            Assert.True(File.Exists(Path.Combine(docsDir, "keep.txt")));
            Assert.True(liveVault.Has("Docs"));
            Assert.True(liveVault.Has("Docs/keep.txt"));
            Assert.True(liveVault.Has("Docs/Nested/deep.txt"));

            // 2) Recursive delete (rd /s) from an external OS process fires real CFAPI NOTIFY_DELETE / NOTIFY_DELETE_COMPLETION
            // and FIFO-serialized completions delete children BEFORE parent directories!
            Wave3Child.DeleteRecursive(docsDir, _root);
            await WaitUntilAsync(() => !liveVault.Has("Docs") && !liveVault.Has("Docs/keep.txt") && !liveVault.Has("Docs/Nested") && !liveVault.Has("Docs/Nested/deep.txt"),
                timeout: TimeSpan.FromSeconds(10));
            Assert.False(Directory.Exists(docsDir));
            Assert.False(liveVault.Has("Docs"));
            Assert.False(liveVault.Has("Docs/keep.txt"));
            Assert.False(liveVault.Has("Docs/Nested"));
            Assert.False(liveVault.Has("Docs/Nested/deep.txt"));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>HIGH-3: PendingSaveCountFor/TotalPendingSaveCount/FlushPendingSavesForAsync, NeedsReauth retention, and ExpectedParentObjectId rescue on replaced parent directory.</summary>
    [Fact]
    public async Task High3_dokan_pending_save_count_needs_reauth_retention_and_expected_parent_object_id_rescue()
    {
        var vaultDir = Path.Combine(_root, "h3-vault");
        CryptDrive.Crypto.CryptomatorVaultCreator.Create(vaultDir, "pass-high3-test");
        var key = CryptDrive.Crypto.VaultKeys.UnlockWithPassword(vaultDir, "pass-high3-test");
        using var nv = new NativeVault(vaultDir, key);
        CryptographicOperations.ZeroMemory(key);
        nv.CreateDirectory("Sub");
        var origSubId = await nv.DirectoryIdAsync("Sub");
        Assert.False(string.IsNullOrEmpty(origSubId));

        await using var inner = new NativeVaultBackend(nv);
        var failPuts = true;
        var faultBackend = new High3FaultBackend(inner, () => failPuts);
        var notifications = new List<(string Title, string Message)>();
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));
        using var ops = new VaultDokanOperations(faultBackend, "H3", CancellationToken.None, "v-h3");
        DokanUsbDriveProvider.OperationsForTesting.Value = new Dictionary<string, VaultDokanOperations> { ["v-h3"] = ops };
        try
        {
            // Trigger directory listing so Sub's DirectoryId is cached on NativeVaultBackend.Index.
            var dirInfo = new High3DokanInfo { IsDirectory = true };
            Assert.Equal(DokanNet.DokanResult.Success, ops.CreateFile("\\Sub", DokanNet.FileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, dirInfo));
            Assert.Equal(DokanNet.DokanResult.Success, ops.FindFiles("\\Sub", out _, dirInfo));
            ops.Cleanup("\\Sub", dirInfo);
            ops.CloseFile("\\Sub", dirInfo);

            // Create and write a file inside Sub while offline (transient error): must enqueue PendingSave AND notify immediately!
            var fileInfo = new High3DokanInfo();
            Assert.Equal(DokanNet.DokanResult.Success, ops.CreateFile("\\Sub\\note.txt", DokanNet.FileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, fileInfo));
            var payload = "offline-edit-must-rescue"u8.ToArray();
            Assert.Equal(DokanNet.DokanResult.Success, ops.WriteFile("\\Sub\\note.txt", payload, out var written, 0, fileInfo));
            Assert.Equal(payload.Length, written);
            ops.Cleanup("\\Sub\\note.txt", fileInfo);
            ops.CloseFile("\\Sub\\note.txt", fileInfo);

            Assert.Equal(1, DokanUsbDriveProvider.PendingSaveCountFor("v-h3"));
            Assert.True(DokanUsbDriveProvider.TotalPendingSaveCount >= 1);
            Assert.Single(notifications);

            // Verify NeedsReauth retention predicate keeps virtual USB mounted when pending saves > 0.
            var reg = new Google.GoogleAccountRegistry(null, null);
            var session = reg.AddForTesting("h3@example.com", sub: "sub-h3", state: Google.GoogleAccountState.NeedsReauth);
            var profile = new VaultProfile
            {
                Id = "v-h3",
                Name = "H3",
                EncryptedFolder = "googledrive:H3",
                AccountEmail = "h3@example.com",
                AccountSub = "sub-h3",
                UsbDriveMount = true
            };
            Assert.True(TrayApplication.ShouldRetainUsbOnNeedsReauth(profile, session, reg.Sessions));

            // Replace Sub directory remotely with a brand-new folder of the same name (new Cryptomator DirectoryId)!
            await nv.DeleteEmptyDirectoryAsync("Sub");
            nv.CreateDirectory("Sub");
            var replacedSubId = await nv.DirectoryIdAsync("Sub");
            Assert.NotEqual(origSubId, replacedSubId);

            // Restore connectivity and flush: ExpectedParentObjectId mismatch must rescue to vault ROOT as conflict copy, NOT inside replaced Sub!
            failPuts = false;
            await DokanUsbDriveProvider.FlushPendingSavesForAsync("v-h3");
            Assert.Equal(0, DokanUsbDriveProvider.PendingSaveCountFor("v-h3"));
            Assert.False(TrayApplication.ShouldRetainUsbOnNeedsReauth(profile, session));
            Assert.Empty(await nv.ListAsync("Sub"));
            var rootEntries = await nv.ListAsync("");
            var rescued = Assert.Single(rootEntries, e => !e.IsDirectory && e.Name.StartsWith("note", StringComparison.Ordinal));
            using var ms = new MemoryStream();
            await nv.ReadAsync(rescued.Path, ms);
            Assert.Equal(payload, ms.ToArray());
        }
        finally
        {
            DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = null;
            DokanUsbDriveProvider.OperationsForTesting.Value = null;
        }
    }

    private sealed class High3DokanInfo : DokanNet.IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => Environment.ProcessId;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => System.Security.Principal.WindowsIdentity.GetCurrent();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private sealed class High3FaultBackend(IVaultBackend inner, Func<bool> shouldFail) : IVaultBackend
    {
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) =>
            shouldFail() ? throw new HttpRequestException("offline") : inner.PutFileAsync(vaultPath, plaintext, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) =>
            shouldFail() ? throw new HttpRequestException("offline") : inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) =>
            shouldFail() ? throw new HttpRequestException("offline") : inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) =>
            shouldFail() ? throw new HttpRequestException("offline") : inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct, string? expectedParentObjectId) =>
            shouldFail() ? throw new HttpRequestException("offline") : inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct, expectedParentObjectId);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => inner.CurrentFileAsync(vaultPath, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // ================================================================= the upload's side (stand-ins)

    /// <summary>
    /// W-03: a file kept since the lock whose vault file is gone now (deleted elsewhere while locked) is never marked in
    /// sync on its own hash (it was, and the next look took it for a file the vault had deleted): it is this PC's file,
    /// and it is sent.
    /// </summary>
    [Fact]
    public async Task W3_a_kept_file_gone_from_the_vault_is_never_marked_in_sync_and_is_sent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "w3")).FullName;
        var path = Path.Combine(folder, "plan.txt");
        File.WriteAllText(path, "the plan at the lock");
        NoteKept(folder, "vault-w3");
        var vault = new Wave3Vault();
        var placeholders = new StandIn(() => true);
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-w3", BaselineFile = Path.Combine(_root, "w3.baseline"), Placeholders = placeholders };
        await provider.UploadWhenReadyAsync(path);
        Assert.Equal(["plan.txt"], vault.Puts.ToArray());
        Assert.Equal("the plan at the lock", vault.Text("plan.txt"));
        Assert.Equal(0, placeholders.Calls);
    }

    /// <summary>
    /// N-1 / W-01: a file kept since the lock, without an ancestor, too large to compare at once (as the 712 MB video):
    /// compared in the background, once (nothing waits for good, and the file is not read again at each look meanwhile).
    /// Other bytes in the vault: both kept (one copy). The same bytes in the vault and the file edited here since the lock:
    /// the edit is sent as the edit it is (it was held back for good, or kept as a copy while the file took back the
    /// vault's old version).
    /// </summary>
    [Fact]
    public async Task N1_a_large_kept_file_without_an_ancestor_is_compared_in_the_background_once()
    {
        // Other bytes of the same length in the vault: compared in the background, then both kept.
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, "n1-other")).FullName;
            var path = Path.Combine(folder, "video.bin");
            var mine = RandomNumberGenerator.GetBytes(8192);
            File.WriteAllBytes(path, mine);
            NoteKept(folder, "vault-n1-other");
            var vault = new Wave3Vault();
            var entry = vault.Add("video.bin", RandomNumberGenerator.GetBytes(8192));
            var gate = new TaskCompletionSource();
            vault.BeforeRead = gate.Task;
            var placeholders = new StandIn(() => true);
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-n1-other", BaselineFile = Path.Combine(_root, "n1-other.baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            await provider.UploadWhenReadyAsync(path);
            Assert.True(provider.IsDirty(path));
            Assert.True(provider.IsTransferring);
            // (looked at again and again meanwhile: the file is not read, nothing is sent)
            for (var look = 0; look < 5; look++) await provider.ApplyRemoteEntryAsync("video.bin", entry);
            for (var look = 0; look < 3; look++) await provider.UploadWhenReadyAsync(path);
            Assert.Equal(0, placeholders.Evidences);
            Assert.Empty(vault.Puts);
            Assert.Equal(1, vault.ReadsStarted);
            gate.SetResult();
            Assert.True(await provider.WaitForKeptChecksAsync(TimeSpan.FromSeconds(30)));
            var copy = Assert.Single(vault.Puts);
            Assert.StartsWith("video (", copy, StringComparison.Ordinal);
            Assert.Equal(mine, vault.Bytes(copy));
            Assert.Equal(1, placeholders.Calls);
            Assert.Equal(entry, placeholders.LastEntry);
        }
        // The same bytes in the vault, the file edited here since the lock: sent as an edit (no copy, the vault not taken back).
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, "n1-edited")).FullName;
            var path = Path.Combine(folder, "video.bin");
            var atLock = RandomNumberGenerator.GetBytes(8192);
            File.WriteAllBytes(path, atLock);
            NoteKept(folder, "vault-n1-edited");
            var vault = new Wave3Vault();
            vault.Add("video.bin", atLock);
            var placeholders = new StandIn(() => true);
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-n1-edited", BaselineFile = Path.Combine(_root, "n1-edited.baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            var edited = atLock.Concat("one more"u8.ToArray()).ToArray();
            File.WriteAllBytes(path, edited);
            await provider.UploadWhenReadyAsync(path);
            Assert.True(await provider.WaitForKeptChecksAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(["video.bin"], vault.Puts.ToArray());
            Assert.Equal(edited, vault.Bytes("video.bin"));
            Assert.Equal(0, placeholders.Calls);
            Assert.Equal(edited, File.ReadAllBytes(path));
            Assert.Equal(Sha256Of(edited), provider.SyncState.GetBaseline("video.bin")?.PlainSha256);
        }
    }

    /// <summary>
    /// R-5: a file gone before it is sent (a program's temporary file, deleted as its save ends) leaves no "upload failed"
    /// line, and is not tried again. R-2: a file sent but not made a placeholder yet, deleted here, leaves the vault too —
    /// only the version this PC shared (another PC's newer one stays).
    /// </summary>
    [Fact]
    public async Task R2_R5_files_deleted_here_before_they_are_placeholders()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "r2")).FullName;
        var vault = new Wave3Vault();
        var activity = new ActivityLog();
        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "vault-r2", BaselineFile = Path.Combine(_root, "r2.baseline"), Placeholders = new StandIn(() => true), Activity = activity
        };
        // R-5: gone during the wait before it is sent.
        var temporary = Path.Combine(folder, "~WRD0001.tmp");
        File.WriteAllText(temporary, "a moment");
        var sending = provider.UploadWhenReadyAsync(temporary);
        File.Delete(temporary);
        await sending;
        Assert.Empty(vault.Puts);
        Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
        Assert.False(provider.IsTransferring);

        // R-2: sent (its mark could not be set: no sync root here, as a file held open stays a plain file), then deleted here.
        var note = Path.Combine(folder, "note.txt");
        File.WriteAllText(note, "sent");
        await provider.UploadWhenReadyAsync(note);
        Assert.True(vault.Has("note.txt"));
        File.Delete(note);
        await provider.LocalDeletedAsync(note);
        Assert.False(vault.Has("note.txt"));
        Assert.Contains(activity.Snapshot(), record => record.Kind == ActivityKind.Deleted && record.Path == "note.txt");

        // Another PC's newer version there by then: it stays.
        var plan = Path.Combine(folder, "plan.txt");
        File.WriteAllText(plan, "mine");
        await provider.UploadWhenReadyAsync(plan);
        vault.Add("plan.txt", "another PC's newer plan"u8.ToArray());
        File.Delete(plan);
        await provider.LocalDeletedAsync(plan);
        Assert.True(vault.Has("plan.txt"));
        Assert.Equal("another PC's newer plan", vault.Text("plan.txt"));
    }

    /// <summary>
    /// R-4 / R-2: Word's owner file ("~$…"), written and held open for writing while the document is edited, then deleted
    /// as it is closed, never reaches the vault (it was sent at once, and came back on every PC); a file that grows while a
    /// program writes it is sent once, when it is done, never again and again.
    /// </summary>
    [Fact]
    public async Task R4_a_file_held_open_for_writing_never_reaches_the_vault_half_written()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "r4")).FullName;
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-r4", BaselineFile = Path.Combine(_root, "r4.baseline"), Placeholders = new StandIn(() => true) };
        var owner = Path.Combine(folder, "~$c.docx");
        using (var held = new FileStream(owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
        {
            held.Write(new byte[162]);
            held.Flush(flushToDisk: true);
            for (var look = 0; look < 3; look++) await provider.UploadWhenReadyAsync(owner);
        }
        File.Delete(owner);
        await provider.LocalDeletedAsync(owner);
        await provider.UploadWhenReadyAsync(owner);
        Assert.Empty(vault.Puts);
        Assert.False(provider.IsTransferring);

        var growing = Path.Combine(folder, "recording.bin");
        using (var writer = new FileStream(growing, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            for (var chunk = 0; chunk < 4; chunk++)
            {
                writer.Write(RandomNumberGenerator.GetBytes(4096));
                writer.Flush(flushToDisk: true);
                await provider.UploadWhenReadyAsync(growing);
            }
        }
        Assert.Empty(vault.Puts);
        await provider.UploadWhenReadyAsync(growing);
        Assert.Equal(["recording.bin"], vault.Puts.ToArray());
        Assert.Equal(4 * 4096, vault.Bytes("recording.bin").Length);
    }

    /// <summary>
    /// W-04: a copy recorded without its object and version is not taken for this PC's bytes on its length alone (other
    /// bytes of the same length there: this PC's go up again as a copy of their own); and a copy whose version changed
    /// but holds the same bytes is not sent again for being too large to compare at once (712 MB went up again so).
    /// </summary>
    [Fact]
    public async Task W4_a_copy_is_proven_by_its_bytes_never_by_its_length_or_given_up_for_its_size()
    {
        foreach (var largeAndSame in new[] { false, true })
        {
            var name = largeAndSame ? "w4-large" : "w4-blind";
            var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
            var vault = new Wave3Vault();
            vault.Add("plan.bin", RandomNumberGenerator.GetBytes(4000));
            var answers = new Queue<bool>([false, true, true]);
            var placeholders = new StandIn(() => answers.Dequeue());
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-" + name, BaselineFile = Path.Combine(_root, name + ".baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            var path = Path.Combine(folder, "plan.bin");
            var mine = RandomNumberGenerator.GetBytes(5000);
            File.WriteAllBytes(path, mine);
            await provider.UploadWhenReadyAsync(path);
            var copy = Assert.Single(vault.Puts);
            if (largeAndSame)
            {
                // (the copy's version changes, its bytes stay: as a re-upload of the same content elsewhere)
                vault.Add(copy, mine);
            }
            else
            {
                // (recorded without its object and version, and other bytes of the same length there now)
                if (provider.SyncState.TryGetCopy("plan.bin", out var keptCopy))
                    provider.SyncState.SetCopy("plan.bin", keptCopy with { RemoteId = null, RemoteRevision = null });
                vault.Add(copy, RandomNumberGenerator.GetBytes(5000));
            }
            await provider.UploadWhenReadyAsync(path);
            if (largeAndSame) Assert.Single(vault.Puts);
            else
            {
                Assert.Equal(2, vault.Puts.Count);
                Assert.Equal(mine, vault.Bytes(vault.Puts.ToArray()[1]));
            }
            Assert.Equal(2, placeholders.Calls);
        }
    }

    /// <summary>
    /// W-07: a plain file kept since the lock counts as sent (and as the vault's, for a removal) only when the lock noted
    /// its bytes: a line without them (1.0's note, a file not read at the lock) matches an edit of the same size and time too.
    /// </summary>
    [Fact]
    public void W7_a_note_without_the_bytes_is_no_proof()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "w7")).FullName;
        var file = Path.Combine(folder, "kept.txt");
        File.WriteAllText(file, "kept");
        NoteKept(folder, "vault-w7");
        Assert.False(CloudFilesProvider.HasUnsentFiles(folder, [], "vault-w7"));
        Assert.Single(CloudFilesProvider.InSyncFiles(folder, [], vaultId: "vault-w7"));
        // (1.0's note: names, sizes and times in plain text, no bytes)
        var info = new FileInfo(file);
        var note = Directory.GetFiles(Path.Combine(_root, "marks"), "*.in-sync.txt").Single();
        File.WriteAllText(note, $"{info.Length}\t{info.LastWriteTimeUtc.Ticks}\tkept.txt");
        Assert.True(CloudFilesProvider.HasUnsentFiles(folder, [], "vault-w7"));
        Assert.Empty(CloudFilesProvider.InSyncFiles(folder, [], vaultId: "vault-w7"));
    }

    /// <summary>N-2: the lock's note takes a file's bytes from its ancestor (the same file, the same length) and reads only the others, up to its deadline.</summary>
    [Fact]
    public void N2_an_ancestors_bytes_are_the_receipts_own_only_for_that_file_and_length()
    {
        var baseline = new SyncBaseline("v", "o", "r", "AA", 10, "0000000000000001:00000000000000000000000000000002");
        Assert.Equal("AA", baseline.KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
        Assert.Null(baseline.KnownSha256For("0000000000000001:00000000000000000000000000000003", 10));
        Assert.Null(baseline.KnownSha256For("0000000000000001:00000000000000000000000000000002", 11));
        Assert.Null((baseline with { LocalFileId = null }).KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
        Assert.Null((baseline with { PlainSha256 = null }).KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
    }

    // ================================================================= Windows' Cloud Files for real

    /// <summary>
    /// N-3 / R-1 (live 2026-12-05): a vault with a folder never opened, its provider disconnected (the folder still
    /// registered, as a lock does just before it unregisters it). The lock's note is taken whole (it failed at the first
    /// such folder: 0x8007016A), the folders after it are still walked, and the kept file counts as sent.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_folder_never_opened_never_ends_the_note_after_a_disconnect()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-n3";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.AddDirectory("unpop");
        vault.Add("unpop/inner.bin", RandomNumberGenerator.GetBytes(1000));
        vault.AddDirectory("zfolder");
        var video = RandomNumberGenerator.GetBytes(300_000);
        vault.Add("video.bin", video);
        // (a folder made on this PC with a file in it, sent: walked after the folder never opened)
        var local = Path.Combine(syncRoot, "zlocal", "kept2.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        var kept2 = RandomNumberGenerator.GetBytes(200_000);
        File.WriteAllBytes(local, kept2);
        var mode = PlaceholderCompatibility.Set(PlaceholderCompatibility.Expose);
        try
        {
            var path = Path.Combine(syncRoot, "video.bin");
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                await WaitUntilAsync(() => File.Exists(path) && Directory.Exists(Path.Combine(syncRoot, "unpop")));
                Hydrate(path);
                await WaitUntilAsync(() => (File.GetAttributes(path) & RecallOnDataAccess) == 0 && CloudFilesProvider.IsInSyncPlaceholder(path) && CloudFilesProvider.IsInSyncPlaceholder(local));
                Assert.True(CloudFilesProvider.IsInSyncPlaceholder(local), "the file made here was never sent and marked in sync");
                // (Windows marks a folder made here, once converted with on-demand population, as it marks one never opened:
                // its attributes are no proof that nothing of this PC is in it, R-1)
            }
            Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
            Assert.True(FileHandles.IsUnopenedCloudFolder(File.GetAttributes(Path.Combine(syncRoot, "unpop"))));
            var note = LockedExplorerFolder.RecordKeptInSync(syncRoot, "test", vaultId: vaultId, baselines: SyncState.ReadOnce(Path.Combine(_root, vaultId + ".baseline"), vaultId));
            Assert.NotNull(note);
            Assert.True(note.CloudFolders >= 1);
            Assert.Equal(Sha256Of(video), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.Equal(Sha256Of(kept2), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["zlocal/kept2.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
            var folders = LocalCleanup.FoldersOf(syncRoot).Select(Path.GetFileName).ToList();
            Assert.Contains("unpop", folders);
            Assert.Contains("zfolder", folders);
            Assert.Contains("zlocal", folders);
            // And the lock itself: the note is kept with the bytes, and the file is a plain file of the vault's after it.
            Assert.NotNull(LockedExplorerFolder.HideWhileLocked(syncRoot, "test", vaultId, Path.Combine(_root, vaultId + ".baseline")));
            Assert.Equal(Sha256Of(video), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
        }
        finally
        {
            if (mode >= 0) PlaceholderCompatibility.Set(mode);
            CleanUp(syncRoot);
        }
    }

    /// <summary>
    /// N-3 (live 2026-12-05): CryptDrive killed while its vault is unlocked (a crash, a power cut, the Store's update),
    /// the next start finds it locked: the lock's note is taken whole, a folder never opened (0x80070194 now) aside, and
    /// the file kept on this PC is noted with its bytes (it was noted not at all, and sent again whole at the next unlock).
    /// </summary>
    [Fact]
    public void Cloud_files_the_note_is_taken_after_the_provider_was_killed()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-kill";
        var syncRoot = SyncRootPath();
        var baselineFile = Path.Combine(_root, vaultId + ".baseline");
        var mode = PlaceholderCompatibility.Set(PlaceholderCompatibility.Expose);
        try
        {
            var order = new Wave3Child.Order("provider", syncRoot, VaultId: vaultId, BaselineFile: baselineFile, Ready: Path.Combine(_root, "ready.txt"), Failed: Path.Combine(_root, "failed.txt"));
            Wave3Child.RunUntilReadyAndKill(order);
            var path = Path.Combine(syncRoot, "video.bin");
            Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path));
            var sha = Sha256Of(File.ReadAllBytes(path));
            Assert.NotNull(LockedExplorerFolder.HideWhileLocked(syncRoot, "test", vaultId, baselineFile));
            Assert.Equal(sha, LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
        }
        finally
        {
            if (mode >= 0) PlaceholderCompatibility.Set(mode);
            CleanUp(syncRoot);
        }
    }

    /// <summary>
    /// N-2: a file sent from this PC (its ancestor knows its bytes) is never read for the note as the provider disconnects;
    /// a file fetched from the vault is read once (its ancestor learns its bytes), and the second lock reads nothing. A
    /// file kept on this device learns them as it is fetched. With no time left (the deadline), the disconnect goes ahead,
    /// the files not read noted without their bytes.
    /// </summary>
    [Fact]
    public async Task Cloud_files_the_second_lock_reads_no_kept_file_and_the_deadline_never_holds_up_the_disconnect()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-n2";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("cloud.bin", RandomNumberGenerator.GetBytes(400_000));
        vault.Add("pinned.bin", RandomNumberGenerator.GetBytes(300_000));
        Directory.CreateDirectory(syncRoot);
        var mine = Path.Combine(syncRoot, "mine.bin");
        File.WriteAllBytes(mine, RandomNumberGenerator.GetBytes(350_000));
        var (cloud, pinned) = (Path.Combine(syncRoot, "cloud.bin"), Path.Combine(syncRoot, "pinned.bin"));
        try
        {
            LockedExplorerFolder.KeptNote? first, second;
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(mine) && File.Exists(cloud) && File.Exists(pinned));
                provider.Pin("pinned.bin");
                Hydrate(cloud);
                await WaitUntilAsync(() => HasData(cloud) && HasData(pinned) && provider.SyncState.GetBaseline("pinned.bin")?.PlainSha256 is not null && provider.SyncState.GetBaseline("cloud.bin")?.PlainSha256 is not null);
                Assert.NotNull(provider.SyncState.GetBaseline("mine.bin")?.PlainSha256);
                Assert.NotNull(provider.SyncState.GetBaseline("pinned.bin")?.PlainSha256);
                Assert.NotNull(provider.SyncState.GetBaseline("cloud.bin")?.PlainSha256);
                provider.Dispose();
                first = provider.LastKeptNote;
            }
            Assert.NotNull(first);
            Assert.Equal((3, 0, 3, 0), (first.Noted, first.Read, first.Known, first.WithoutSha));
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                Assert.NotNull(provider.SyncState.GetBaseline("cloud.bin")?.PlainSha256);
                await Task.Delay(1500);
                provider.Dispose();
                second = provider.LastKeptNote;
            }
            Assert.NotNull(second);
            Assert.Equal((3, 0, 3), (second.Noted, second.Read, second.Known));
            // No time left: the disconnect goes ahead; what the ancestors know is noted, a kept file whose ancestor lacks PlainSha256 is noted without its bytes.
            vault.Add("late.bin", RandomNumberGenerator.GetBytes(200_000));
            var late = Path.Combine(syncRoot, "late.bin");
            var provider3 = Provider(syncRoot, vault, vaultId, deadline: TimeSpan.Zero);
            provider3.Start();
            await WaitUntilAsync(() => File.Exists(late));
            Hydrate(late);
            await WaitUntilAsync(() => HasData(late) && provider3.SyncState.GetBaseline("late.bin")?.PlainSha256 is not null);
            var lateBaseline = provider3.SyncState.GetBaseline("late.bin")!;
            provider3.SyncState.SetBaseline("late.bin", lateBaseline with { PlainSha256 = null }, flushNow: true);
            provider3.Dispose();
            Assert.False(provider3.IsConnected);
            Assert.Equal((4, 0, 3, 1), (provider3.LastKeptNote!.Noted, provider3.LastKeptNote.Read, provider3.LastKeptNote.Known, provider3.LastKeptNote.WithoutSha));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// N-1 through the provider and Windows' Cloud Files: a file kept since the lock, without an ancestor, too large to
    /// compare at once (2 MB standing for the 712 MB video), the same bytes as the vault's: compared once in the
    /// background (its bytes not read again at each look at its folder meanwhile), then the vault's placeholder in sync
    /// again with its ancestor, nothing sent. It waited for good, read whole at each look.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_large_kept_file_without_an_ancestor_is_bound_after_its_background_check()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-n1";
        var syncRoot = SyncRootPath();
        var bytes = RandomNumberGenerator.GetBytes((2 << 20) + 5);
        var vault = new Wave3Vault();
        var entry = vault.Add("video.bin", bytes);
        var gate = new TaskCompletionSource();
        vault.BeforeRead = gate.Task;
        Directory.CreateDirectory(syncRoot);
        var path = Path.Combine(syncRoot, "video.bin");
        File.WriteAllBytes(path, bytes);
        try
        {
            NoteKept(syncRoot, vaultId);
            var counting = new CountingPlaceholders();
            using var provider = new CloudFilesProvider(syncRoot, vault)
            {
                DisplayName = "CryptDrive wave 3 test", VaultId = vaultId, BaselineFile = Path.Combine(_root, vaultId + ".baseline"), MaxCompareBytes = 1024, Placeholders = counting
            };
            provider.Start();
            await WaitUntilAsync(() => vault.ReadsStarted > 0);
            for (var look = 0; look < 5; look++) await provider.ApplyRemoteEntryAsync("video.bin", entry);
            Assert.Equal(0, counting.Evidences);
            Assert.True(provider.IsDirty(path));
            gate.SetResult();
            await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(path));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path), "the kept file was never bound after its background check");
            Assert.Empty(vault.Puts);
            var ancestor = provider.SyncState.GetBaseline("video.bin");
            Assert.Equal((entry.ObjectId, entry.Revision, Sha256Of(bytes)), (ancestor?.RemoteId, ancestor?.RemoteRevision, ancestor?.PlainSha256));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// N-4 (live 2026-12-05): right after an unlock, another reader holds a kept file (the look at the vault hashing it):
    /// making it the vault's placeholder again meets a sharing violation, which is tried again quietly — no "upload
    /// failed" line (there was one, and it stayed even after the file was in sync a minute later).
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_kept_file_read_elsewhere_at_the_unlock_leaves_no_failure()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-n4";
        var syncRoot = SyncRootPath();
        var bytes = RandomNumberGenerator.GetBytes(1 << 20);
        var vault = new Wave3Vault();
        var entry = vault.Add("video.bin", bytes);
        Directory.CreateDirectory(syncRoot);
        var path = Path.Combine(syncRoot, "video.bin");
        File.WriteAllBytes(path, bytes);
        var activity = new ActivityLog();
        try
        {
            NoteKept(syncRoot, vaultId);
            using var provider = Provider(syncRoot, vault, vaultId, activity: activity);
            provider.SyncState.SetBaseline("video.bin", new SyncBaseline(vaultId, entry.ObjectId!, entry.Revision!, Sha256Of(bytes), bytes.Length, null));
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                provider.Start();
                await Task.Delay(4000);
                Assert.False(CloudFilesProvider.IsInSyncPlaceholder(path));
                Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
            }
            await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(path), () => provider.UploadWhenReadyAsync(path));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path));
            Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
            Assert.Empty(vault.Puts);
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// P0-1 through Windows: a placeholder made for a vault's file of 100 000 bytes, the file grown to 150 000 elsewhere
    /// before the folder is looked at again. Fetching it fails (STATUS_CLOUD_FILE_NOT_IN_SYNC) instead of filling it with
    /// the newer version's start cut off at the old size; the folder is looked at again, and the placeholder follows.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_placeholder_is_never_filled_from_a_version_of_another_size()
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        const string vaultId = "vault-w3-fetch";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("grow.bin", RandomNumberGenerator.GetBytes(100_000));
        var path = Path.Combine(syncRoot, "grow.bin");
        try
        {
            using var provider = Provider(syncRoot, vault, vaultId);
            provider.Start();
            await WaitUntilAsync(() => File.Exists(path) && new FileInfo(path).Length == 100_000);
            var newer = RandomNumberGenerator.GetBytes(150_000);
            vault.Add("grow.bin", newer);
            var refused = Hydrate(path);
            // (refused as not in sync: nothing of the newer version cut off at the old size is written)
            Assert.True(refused.Failed);
            Assert.Equal(HRESULT.HRESULT_FROM_WIN32(377), refused);
            Assert.NotEqual(0, (int)(File.GetAttributes(path) & RecallOnDataAccess));
            // (the folder is looked at again: the placeholder follows the vault's version)
            await WaitUntilAsync(() => SizeOnHandle(path) == 150_000);
            Assert.Equal(150_000, SizeOnHandle(path));
            Assert.True(Hydrate(path).Succeeded);
            Assert.Equal(newer, File.ReadAllBytes(path));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// The ways programs save a document of a vault's folder (a program that is no sync provider: a second process):
    /// Word's (owner file, temporary file, the old one renamed away, then deleted), a temporary file moved over the
    /// document (MoveFileEx REPLACE_EXISTING: it failed when the temporary file was in the vault first, R-3), ReplaceFile
    /// (with and without a backup), and written in place, each fast and slow. Each time the vault holds what was saved,
    /// no owner or temporary file is left in the vault or here (R-2), and no "upload failed" line is left (R-5).
    /// </summary>
    [Theory]
    [InlineData("word")]
    [InlineData("word-slow")]
    [InlineData("moveover")]
    [InlineData("moveover-slow")]
    [InlineData("replace")]
    [InlineData("replace-slow")]
    [InlineData("replace-backup-slow")]
    [InlineData("inplace")]
    public async Task Cloud_files_a_document_saved_the_ways_programs_save(string how)
    {
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI tests.");
        var vaultId = "vault-w3-save-" + how;
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("doc.docx", RandomNumberGenerator.GetBytes(60_000));
        var path = Path.Combine(syncRoot, "doc.docx");
        var activity = new ActivityLog();
        try
        {
            using var provider = Provider(syncRoot, vault, vaultId, activity: activity);
            provider.Start();
            await WaitUntilAsync(() => File.Exists(path));
            Hydrate(path);
            await WaitUntilAsync(() => HasData(path));
            var saved = Wave3Child.Save(how, path, _root);
            await WaitUntilAsync(() => vault.Has("doc.docx") && Sha256Of(vault.Bytes("doc.docx")) == saved && !provider.IsTransferring && CloudFilesProvider.IsInSyncPlaceholder(path),
                timeout: TimeSpan.FromSeconds(60));
            await Task.Delay(2500);
            await provider.RefreshRoundAsync();
            await Task.Delay(1500);
            Assert.Equal(saved, Sha256Of(vault.Bytes("doc.docx")));
            Assert.Equal(saved, Sha256Of(File.ReadAllBytes(path)));
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "doc.docx", "doc.docx.bak" };
            Assert.All(vault.Paths, item => Assert.Contains(item, allowed));
            Assert.All(Directory.GetFiles(syncRoot).Select(Path.GetFileName), item => Assert.Contains(item!, allowed));
            Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
        }
        finally { CleanUp(syncRoot); }
    }

    // ================================================================= helpers

    private CloudFilesProvider Provider(string syncRoot, Wave3Vault vault, string vaultId, ActivityLog? activity = null, TimeSpan? deadline = null) =>
        new(syncRoot, vault)
        {
            DisplayName = "CryptDrive wave 3 test", VaultId = vaultId, BaselineFile = Path.Combine(_root, vaultId + ".baseline"), Activity = activity,
            KeptNoteDeadline = deadline ?? TimeSpan.FromSeconds(30)
        };

    internal static string SyncRootPath() => Path.Combine(Path.GetTempPath(), "CryptDriveWave3Test-" + Guid.NewGuid().ToString("N")[..8], "Vault");

    /// <summary>Takes the test's sync root out of Explorer and deletes it (the provider is disconnected by then).</summary>
    private static void CleanUp(string syncRoot)
    {
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) LockedExplorerFolder.HideWhileLocked(syncRoot, "test"); }
        catch (COMException) { }
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); }
        catch (COMException) { }
        try { LockedExplorerFolder.TakeHiddenMark(syncRoot); }
        catch (IOException) { }
        try { Directory.Delete(Path.GetDirectoryName(syncRoot)!, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A file's size as its own handle says (a directory's listing of it can be older).</summary>
    private static long SizeOnHandle(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return RandomAccess.GetLength(handle);
    }

    private static bool HasData(string path)
    {
        try { return (File.GetAttributes(path) & (RecallOnDataAccess | FileAttributes.Offline)) == 0; }
        catch (IOException) { return false; }
    }

    /// <summary>Fetches a placeholder's data, as a program asking for it would (explicitly: allowed in the provider's own process).</summary>
    internal static HRESULT Hydrate(string path)
    {
        using var handle = CreateFile(path, Kernel32.FileAccess.FILE_READ_DATA | Kernel32.FileAccess.FILE_READ_ATTRIBUTES,
            FileShare.Read | FileShare.Write | FileShare.Delete, null, FileMode.Open, FileFlagsAndAttributes.FILE_FLAG_BACKUP_SEMANTICS);
        if (handle.IsInvalid) return HRESULT.HRESULT_FROM_WIN32(unchecked((uint)Marshal.GetLastWin32Error()));
        return CfHydratePlaceholder(handle, 0, -1, CF_HYDRATE_FLAGS.CF_HYDRATE_FLAG_NONE, IntPtr.Zero);
    }

    /// <summary>Waits until <paramref name="done"/> holds (30 s at most, or <paramref name="timeout"/>), trying <paramref name="again"/> every 3 s meanwhile.</summary>
    internal static async Task WaitUntilAsync(Func<bool> done, Func<Task>? again = null, TimeSpan? timeout = null)
    {
        var started = DateTime.UtcNow;
        var tried = started;
        while (!Safe(done) && DateTime.UtcNow - started < (timeout ?? TimeSpan.FromSeconds(30)))
        {
            await Task.Delay(100);
            if (again is null || DateTime.UtcNow - tried < TimeSpan.FromSeconds(3)) continue;
            tried = DateTime.UtcNow;
            await again();
        }

        static bool Safe(Func<bool> check)
        {
            try { return check(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or KeyNotFoundException) { return false; }
        }
    }

    /// <summary>Windows' Cloud Files as the test says: each file read as it is, whether it gives way answered by <paramref name="takeVault"/>; each full read and each call counted.</summary>
    private sealed class StandIn(Func<bool> takeVault) : IPlaceholderSystem
    {
        public int Calls, Evidences;
        public VaultEntry? LastEntry;
        public LocalEvidence Evidence(string path)
        {
            Interlocked.Increment(ref Evidences);
            return CloudFilesProvider.LocalEvidenceOf(path);
        }
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected)
        {
            Interlocked.Increment(ref Calls);
            LastEntry = entry;
            return takeVault();
        }
    }

    /// <summary>Windows' own placeholders, each full read of a file counted.</summary>
    private sealed class CountingPlaceholders : IPlaceholderSystem
    {
        public int Evidences;
        public LocalEvidence Evidence(string path)
        {
            Interlocked.Increment(ref Evidences);
            return WindowsPlaceholders.Instance.Evidence(path);
        }
        // (a look at whether a file holds no data reads none of it: not counted)
        public LocalEvidence? NoDataEvidence(string path) => WindowsPlaceholders.Instance.NoDataEvidence(path);
        public LocalEvidence? MadeEvidence(string path, VaultEntry entry) => WindowsPlaceholders.Instance.MadeEvidence(path, entry);
        public string? FileId(string path) => WindowsPlaceholders.Instance.FileId(path);
        public void Create(string parent, VaultEntry entry) => WindowsPlaceholders.Instance.Create(parent, entry);
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => WindowsPlaceholders.Instance.TakeVault(path, entry, expected);
    }
}

/// <summary>
/// A vault in memory with objects and versions (each write a new version), as NativeVault behaves for the provider: a
/// move onto a name that is taken is refused, a deletion can be bound to a version, and the default reading of the
/// interface checks the size of the version it reads (<see cref="IVaultBackend.OpenReadAsync"/>). What was sent, and
/// how many reads began, are kept; reads can be held back (<see cref="BeforeRead"/>).
/// </summary>
internal sealed class Wave3Vault : IVaultBackend
{
    private readonly ConcurrentDictionary<string, (byte[]? Bytes, VaultEntry Entry)> _files = new(StringComparer.OrdinalIgnoreCase);
    private int _versions;
    public VaultIndex Index { get; } = new();
    public readonly ConcurrentQueue<string> Puts = new();
    public int ReadsStarted;
    /// <summary>Waited for before any read of a file's bytes.</summary>
    public Task? BeforeRead { get; set; }

    public VaultEntry Add(string path, byte[] bytes)
    {
        var version = Interlocked.Increment(ref _versions);
        var entry = new VaultEntry(path, false, bytes.Length, DateTimeOffset.UtcNow.AddHours(-1), "r" + version, "o:" + path + ":" + version);
        _files[path] = (bytes, entry);
        Index.Entries[path] = entry;
        return entry;
    }

    public VaultEntry AddDirectory(string path)
    {
        var entry = new VaultEntry(path, true, 0, DateTimeOffset.UtcNow.AddHours(-1));
        _files[path] = (null, entry);
        return entry;
    }

    public bool Has(string path) => _files.ContainsKey(path);
    public byte[] Bytes(string path) => _files[path].Bytes ?? [];
    public string Text(string path) => System.Text.Encoding.UTF8.GetString(Bytes(path));
    public IEnumerable<string> Paths => _files.Where(pair => !pair.Value.Entry.IsDirectory).Select(pair => pair.Key).ToList();

    private static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<VaultEntry> children = _files.Values.Select(file => file.Entry).Where(entry => Parent(entry.Path).Equals(directory.Trim('/'), StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var gone in Index.Entries.Keys.Where(key => Parent(key).Equals(directory.Trim('/'), StringComparison.OrdinalIgnoreCase) && !_files.ContainsKey(key)).ToList()) Index.Entries.TryRemove(gone, out _);
        foreach (var child in children) Index.Entries[child.Path] = child;
        return Task.FromResult(children);
    }

    public async Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref ReadsStarted);
        if (BeforeRead is { } gate) await gate.WaitAsync(cancellationToken);
        await destination.WriteAsync(Bytes(vaultPath), cancellationToken);
    }

    public async Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (offset == 0) Interlocked.Increment(ref ReadsStarted);
        if (BeforeRead is { } gate) await gate.WaitAsync(cancellationToken);
        var data = Bytes(vaultPath);
        var count = (int)Math.Max(0, Math.Min(destination.Length, data.Length - offset));
        data.AsMemory((int)Math.Min(offset, data.Length), count).CopyTo(destination);
        return count;
    }

    public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default)
    {
        using var copy = new MemoryStream();
        await plaintext.CopyToAsync(copy, cancellationToken);
        var version = Interlocked.Increment(ref _versions);
        var entry = new VaultEntry(vaultPath, false, copy.Length, DateTimeOffset.UtcNow, "r" + version, "o:" + vaultPath + ":" + version);
        _files[vaultPath] = (copy.ToArray(), entry);
        Index.Entries[vaultPath] = entry;
        Puts.Enqueue(vaultPath);
    }

    public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        AddDirectory(vaultPath);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        foreach (var key in _files.Keys.Where(key => key.Equals(vaultPath, StringComparison.OrdinalIgnoreCase) || key.StartsWith(vaultPath + "/", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _files.TryRemove(key, out _);
            Index.Entries.TryRemove(key, out _);
        }
        return Task.CompletedTask;
    }

    public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        if (!_files.TryGetValue(vaultPath, out var existing) || !existing.Entry.IsDirectory)
            return Task.FromResult(false);
        var prefix = vaultPath + "/";
        if (_files.Keys.Any(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            return Task.FromResult(false);
        _files.TryRemove(vaultPath, out _);
        Index.Entries.TryRemove(vaultPath, out _);
        return Task.FromResult(true);
    }

    public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default)
    {
        if (_files.TryGetValue(vaultPath, out var file) && file.Entry.Revision != expectedVersion) return Task.FromResult(false);
        _files.TryRemove(vaultPath, out _);
        Index.Entries.TryRemove(vaultPath, out _);
        return Task.FromResult(true);
    }

    public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
    {
        if (!_files.TryGetValue(oldPath, out var file)) return Task.FromResult(false);
        // (as NativeVault.MoveAsync: a name that is taken is refused)
        if (_files.ContainsKey(newPath) && !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) throw new IOException($"'{newPath}' is there already.");
        _files.TryRemove(oldPath, out _);
        var entry = file.Entry with { Path = newPath };
        _files[newPath] = (file.Bytes, entry);
        Index.Entries.TryRemove(oldPath, out _);
        Index.Entries[newPath] = entry;
        return Task.FromResult(true);
    }

    public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(_files.TryGetValue(vaultPath, out var file) ? file.Entry : null);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// The second process of <see cref="Wave3RootCauseTests"/>: this test assembly started again by itself, with what to do in
/// an environment variable. "save": a program that is no sync provider saves a document
/// the way a program does, and ends. "provider": a vault's provider with a file kept on this PC (fetched, in sync) and a
/// folder never opened, which waits to be killed. Without the variable (every test run) it does nothing.
/// </summary>
internal static class Wave3Child
{
    private const string Variable = "CRYPTDRIVE_TESTS_WAVE3_CHILD";

    internal sealed record Order(string Kind, string Path, string How = "", string VaultId = "", string BaselineFile = "", string Ready = "", string Failed = "", string Done = "");

    [ModuleInitializer]
    internal static void RunIfChild()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } json) return;
        var order = JsonSerializer.Deserialize<Order>(json)!;
        // (the work runs on a thread of its own, once this initializer has returned: a thread of the provider touching a
        // type of this assembly waits until the module's initializer is done, so blocking here would never end)
        new Thread(() =>
        {
            try
            {
                if (order.Kind == "save")
                {
                    var sha = SaveNow(order.How, order.Path);
                    File.WriteAllText(order.Done, sha);
                    Environment.Exit(0);
                }
                if (order.Kind == "move-out")
                {
                    for (var attempt = 0; ; attempt++)
                    {
                        try
                        {
                            if (Directory.Exists(order.Path)) Directory.Move(order.Path, order.How);
                            else File.Move(order.Path, order.How);
                            break;
                        }
                        catch (Exception ex) when (attempt < 30 && (ex is IOException or UnauthorizedAccessException))
                        {
                            Thread.Sleep(100);
                        }
                    }
                    File.WriteAllText(order.Done, "ok");
                    Environment.Exit(0);
                }
                if (order.Kind == "delete-recursive")
                {
                    Directory.Delete(order.Path, recursive: true);
                    File.WriteAllText(order.Done, "ok");
                    Environment.Exit(0);
                }
                RunProviderAsync(order).GetAwaiter().GetResult();
            }
            catch (Exception error) { File.WriteAllText(order.Failed.Length > 0 ? order.Failed : order.Done + ".failed", error.ToString()); }
            Environment.Exit(3);
        }) { IsBackground = false }.Start();
        // (returned at once: the test assembly's own entry point does nothing, and the thread above ends the process)
    }

    /// <summary>A program saves the document at <paramref name="path"/> the way <paramref name="how"/> names (in a second process); the SHA-256 of what it saved.</summary>
    internal static string Save(string how, string path, string work)
    {
        var done = Path.Combine(work, "saved-" + Guid.NewGuid().ToString("N") + ".txt");
        using var child = Start(new Order("save", path, How: how, Done: done));
        if (!child.WaitForExit(120_000)) { child.Kill(entireProcessTree: true); throw new Xunit.Sdk.XunitException("The saving program did not end in time."); }
        if (File.Exists(done + ".failed")) throw new Xunit.Sdk.XunitException("The saving program failed: " + File.ReadAllText(done + ".failed"));
        if (!File.Exists(done)) throw new Xunit.Sdk.XunitException($"The saving program ended ({child.ExitCode}) without saving.");
        return File.ReadAllText(done).Trim();
    }

    internal static void MoveOut(string sourcePath, string destinationPath, string work)
    {
        var done = Path.Combine(work, "moved-" + Guid.NewGuid().ToString("N") + ".txt");
        using var child = Start(new Order("move-out", sourcePath, How: destinationPath, Done: done));
        if (!child.WaitForExit(120_000)) { child.Kill(entireProcessTree: true); throw new Xunit.Sdk.XunitException("The move-out child did not end in time."); }
        if (File.Exists(done + ".failed")) throw new Xunit.Sdk.XunitException("The move-out child failed: " + File.ReadAllText(done + ".failed"));
        if (!File.Exists(done)) throw new Xunit.Sdk.XunitException($"The move-out child ended ({child.ExitCode}) without completing.");
    }

    internal static void DeleteRecursive(string directoryPath, string work)
    {
        var done = Path.Combine(work, "deleted-" + Guid.NewGuid().ToString("N") + ".txt");
        using var child = Start(new Order("delete-recursive", directoryPath, Done: done));
        if (!child.WaitForExit(120_000)) { child.Kill(entireProcessTree: true); throw new Xunit.Sdk.XunitException("The delete-recursive child did not end in time."); }
        if (File.Exists(done + ".failed")) throw new Xunit.Sdk.XunitException("The delete-recursive child failed: " + File.ReadAllText(done + ".failed"));
        if (!File.Exists(done)) throw new Xunit.Sdk.XunitException($"The delete-recursive child ended ({child.ExitCode}) without completing.");
    }

    /// <summary>Starts the provider's process, waits until it is ready (a file kept on this PC, in sync), and kills it there.</summary>
    internal static void RunUntilReadyAndKill(Order order)
    {
        using var child = Start(order);
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        try
        {
            while (!File.Exists(order.Ready))
            {
                if (File.Exists(order.Failed)) throw new Xunit.Sdk.XunitException("The provider's process failed: " + File.ReadAllText(order.Failed));
                if (child.HasExited) throw new Xunit.Sdk.XunitException($"The provider's process ended ({child.ExitCode}) before it was ready.");
                if (DateTime.UtcNow > until) throw new Xunit.Sdk.XunitException("The provider's process was not ready in time.");
                Thread.Sleep(50);
            }
            // Populate the sync root from outside the provider process (as Explorer does before opening video.bin)
            // so the root folder clears on-demand population while "sub" remains unopened, avoiding a race with Shell.
            _ = Directory.GetFileSystemEntries(order.Path);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            child.WaitForExit(30_000);
        }
    }

    private static Process Start(Order order)
    {
        var start = new ProcessStartInfo(DotnetHost())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        start.ArgumentList.Add(typeof(Wave3Child).Assembly.Location);
        start.Environment[Variable] = JsonSerializer.Serialize(order);
        var child = Process.Start(start) ?? throw new InvalidOperationException("The child process did not start.");
        child.OutputDataReceived += (_, _) => { };
        child.ErrorDataReceived += (_, _) => { };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        return child;
    }

    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dotnet = Path.GetFullPath(Path.Combine(runtime, "..", "..", "..", "dotnet.exe"));
        return File.Exists(dotnet) ? dotnet : "dotnet";
    }

    /// <summary>The program's save (the ways of Fable's live probes), in this process; the SHA-256 of the bytes saved.</summary>
    private static string SaveNow(string how, string path)
    {
        var slow = how.EndsWith("-slow", StringComparison.Ordinal);
        var kind = slow ? how[..^5] : how;
        var folder = Path.GetDirectoryName(path)!;
        var saved = RandomNumberGenerator.GetBytes(70_000);
        void Pause(int milliseconds) { if (slow) Thread.Sleep(milliseconds); }
        // (a program tries again a moment when another one holds the file for an instant, as Word does)
        static void Retry(Action act)
        {
            for (var attempt = 1; ; attempt++)
            {
                try { act(); return; }
                catch (IOException error) when (attempt < 20 && error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)) { Thread.Sleep(100); }
            }
        }
        switch (kind)
        {
            case "word":
            {
                var owner = Path.Combine(folder, "~$" + Path.GetFileName(path)[2..]);
                var temporary = Path.Combine(folder, "~WRD0001.tmp");
                var old = Path.Combine(folder, "~WRL0002.tmp");
                using (var ownerFile = new FileStream(owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
                {
                    ownerFile.Write(new byte[162]);
                    ownerFile.Flush();
                    File.SetAttributes(owner, File.GetAttributes(owner) | FileAttributes.Hidden);
                    Pause(4000);
                    File.WriteAllBytes(temporary, saved);
                    Pause(6000);
                    Retry(() => File.Move(path, old));
                    Pause(1500);
                    Retry(() => File.Move(temporary, path));
                    Pause(1500);
                    Retry(() => File.Delete(old));
                    Pause(3000);
                }
                File.SetAttributes(owner, FileAttributes.Normal);
                File.Delete(owner);
                break;
            }
            case "moveover":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Move(temporary, path, overwrite: true));
                break;
            }
            case "replace":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Replace(temporary, path, null));
                break;
            }
            case "replace-backup":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Replace(temporary, path, Path.Combine(folder, "doc.docx.bak")));
                break;
            }
            case "inplace":
                Retry(() => File.WriteAllBytes(path, saved));
                break;
            default: throw new ArgumentException(how);
        }
        return Convert.ToHexString(SHA256.HashData(saved));
    }

    /// <summary>
    /// A vault's provider (this process connected to the sync root, as CryptDrive is) with a file kept on this PC (fetched,
    /// in sync) and a folder never opened; then it waits for good, to be killed.
    /// </summary>
    private static async Task RunProviderAsync(Order order)
    {
        PlaceholderCompatibility.ExposeForProcess();
        var vault = new Wave3Vault();
        vault.AddDirectory("sub");
        vault.Add("sub/inner.bin", RandomNumberGenerator.GetBytes(1000));
        vault.Add("video.bin", RandomNumberGenerator.GetBytes(500_000));
        var provider = new CloudFilesProvider(order.Path, vault) { DisplayName = "CryptDrive wave 3 child", VaultId = order.VaultId, BaselineFile = order.BaselineFile };
        provider.Start();
        var video = Path.Combine(order.Path, "video.bin");
        await Wave3RootCauseTests.WaitUntilAsync(() => File.Exists(video) && Directory.Exists(Path.Combine(order.Path, "sub")));
        var hydrated = Wave3RootCauseTests.Hydrate(video);
        if (hydrated.Failed) throw new IOException($"The kept file could not be fetched: {hydrated}");
        await Wave3RootCauseTests.WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(video) && (File.GetAttributes(video) & (FileAttributes)0x00400000) == 0);
        File.WriteAllText(order.Ready, "ready");
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(provider);
    }
}
}
