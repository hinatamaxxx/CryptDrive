using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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

namespace CryptDrive.Tests;

/// <summary>
/// Regression tests for the 2026-12-06 v1.0 slimming &amp; real-device bug-fix overhaul:
/// all Windows filesystems (exFAT/FAT32/ReFS/SMB/WSL/UDF), Explorer-identical automatic folder merge,
/// Explorer locked unlock hit-testing, command-bar dropdown placement, 1-step vault import,
/// SessionEnding deadlock removal, 3-valued SealedRecords, and backend fixes.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class V1SlimmingAndFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveV1Fixes", Guid.NewGuid().ToString("N"));

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        var d = ready.Task.GetAwaiter().GetResult();
        return (d, () => { d.InvokeShutdown(); thread.Join(TimeSpan.FromSeconds(5)); });
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));
        return job;
    }

    private NativeVaultFileSystem OpenVault(string name = "vault", string password = "password")
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, name), password);
        var key = VaultKeys.UnlockWithPassword(created.Folder, password);
        return new NativeVaultFileSystem(name, "Vault", new NativeVault(created.Folder, key));
    }

    // ---------------------------------------------------------------- 1. All Windows Filesystems

    [Theory]
    [InlineData(1)]   // ERROR_INVALID_FUNCTION
    [InlineData(50)]  // ERROR_NOT_SUPPORTED (exFAT / SMB / WebDAV)
    [InlineData(87)]  // ERROR_INVALID_PARAMETER (FAT32 / UDF)
    [InlineData(120)] // ERROR_CALL_NOT_IMPLEMENTED
    [InlineData(124)] // ERROR_INVALID_LEVEL (WSL / redirectors)
    public void FileHandles_AttributeTag_falls_back_to_GetFileInformationByHandle_on_non_NTFS(int win32Error)
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, $"usb-{win32Error}.txt");
        File.WriteAllText(file, "from non-NTFS");
        FileHandles.AttributeTagExForTesting.Value = _ => (false, win32Error, 0, 0);
        try
        {
            using var handle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete);
            var (attributes, tag) = FileHandles.AttributeTag(handle);
            Assert.Equal(0u, tag);
            Assert.Equal(0u, attributes & FileHandles.AttributeDirectory);
        }
        finally { FileHandles.AttributeTagExForTesting.Value = null; }
    }

    [Fact]
    public async Task Normal_copy_LocalTransferSource_reads_via_FileStream_even_when_file_open_for_write_and_non_NTFS()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "shared-exfat.txt");
        File.WriteAllText(file, "hello exFAT");
        FileHandles.AttributeTagExForTesting.Value = _ => (false, 50, 0, 0);
        try
        {
            // Another program holds the file open for writing (sharing read/write/delete)
            using var writer = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var source = new LocalTransferSource(file, requireReceipt: false);
            await using var stream = await source.OpenReadAsync(CancellationToken.None);
            using var reader = new StreamReader(stream);
            Assert.Equal("hello exFAT", await reader.ReadToEndAsync());
            Assert.Null(source.Opened);
        }
        finally { FileHandles.AttributeTagExForTesting.Value = null; }
    }

    [Fact]
    public void FreeLocalName_preserves_dots_in_folder_names()
    {
        Directory.CreateDirectory(Path.Combine(_root, "v1.0"));
        var nextDir = TransferQueue.FreeLocalName(_root, "v1.0", isDirectory: true);
        Assert.Equal("v1.0 (2)", Path.GetFileName(nextDir));

        File.WriteAllText(Path.Combine(_root, "report.v1.pdf"), "x");
        var nextFile = TransferQueue.FreeLocalName(_root, "report.v1.pdf", isDirectory: false);
        Assert.Equal("report.v1 (2).pdf", Path.GetFileName(nextFile));
    }

    // ---------------------------------------------------------------- 2. Explorer-Identical Automatic Folder Merge

    [Fact]
    public async Task Empty_or_disjoint_destination_folder_reports_zero_conflicts_and_auto_merges()
    {
        await using var fs = OpenVault("merge-auto");
        await fs.CreateFolderAsync("Docs");
        await fs.CreateFolderAsync("Docs/Sub");

        var src = Directory.CreateDirectory(Path.Combine(_root, "src-auto", "Docs")).FullName;
        Directory.CreateDirectory(Path.Combine(src, "Sub"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(src, "Sub", "b.txt"), "beta");

        // Destination Docs is empty -> zero conflicts (no AskConflict prompt).
        var emptyConflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Empty(emptyConflicts);

        // Add disjoint file to vault Docs/old.txt -> still zero conflicts!
        var oldFile = Path.Combine(_root, "old.txt");
        File.WriteAllText(oldFile, "old");
        await fs.WriteAsync("Docs/old.txt", new LocalTransferSource(oldFile, requireReceipt: false), CancellationToken.None);
        var disjointConflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Empty(disjointConflicts);

        // Upload merges cleanly into existing Docs (no "Docs (2)").
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(src, requireReceipt: false)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["Docs"], (await fs.ListAsync("")).Select(i => i.Name));
            Assert.Equal(["Sub", "a.txt", "old.txt"], (await fs.ListAsync("Docs")).Select(i => i.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["b.txt"], (await fs.ListAsync("Docs/Sub")).Select(i => i.Name));
        }
        finally { stop(); }
    }

    [Fact]
    public async Task Folder_merge_with_leaf_collision_KeepBoth_suffixes_only_colliding_leaf_never_parent_folder()
    {
        await using var fs = OpenVault("merge-keepboth");
        await fs.CreateFolderAsync("Photos");
        var seed = Path.Combine(_root, "seed.txt");
        File.WriteAllText(seed, "v1");
        await fs.WriteAsync("Photos/same.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);
        await fs.WriteAsync("Photos/stay.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);

        var src = Directory.CreateDirectory(Path.Combine(_root, "src-kb", "Photos")).FullName;
        File.WriteAllText(Path.Combine(src, "same.txt"), "v2");
        File.WriteAllText(Path.Combine(src, "added.txt"), "new");

        // Conflict scan reports ONLY the colliding leaf path, not the folder itself.
        var conflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Equal(["Photos/same.txt"], conflicts);

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(src, requireReceipt: false)], "", ExistingFilePolicy.KeepBoth,
                conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            // Parent folder is still just "Photos" (NO "Photos (2)"!).
            Assert.Equal(["Photos"], (await fs.ListAsync("")).Select(i => i.Name));
            var children = (await fs.ListAsync("Photos")).Select(i => i.Name).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["added.txt", "same (2).txt", "same.txt", "stay.txt"], children);
        }
        finally { stop(); }
    }

    [Fact]
    public async Task File_folder_type_mismatch_is_detected_as_conflict_and_never_clobbers_existing_item()
    {
        await using var fs = OpenVault("merge-mismatch");
        var seed = Path.Combine(_root, "seed-m.txt");
        File.WriteAllText(seed, "existing file");
        await fs.WriteAsync("Item", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);
        await fs.CreateFolderAsync("Dir");

        var incomingDir = Directory.CreateDirectory(Path.Combine(_root, "src-m", "Item")).FullName;
        File.WriteAllText(Path.Combine(incomingDir, "inside.txt"), "x");
        var incomingFile = Path.Combine(_root, "src-m", "Dir");
        File.WriteAllText(incomingFile, "file vs folder");

        var conflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [incomingDir, incomingFile], "", []);
        Assert.Equal(["Item", "Dir"], conflicts);

        // Vault-to-vault conflict scan follows the same recursive Explorer rule.
        await fs.CreateFolderAsync("Src");
        await fs.CreateFolderAsync("Src/Box");
        await fs.CreateFolderAsync("Dst");
        await fs.CreateFolderAsync("Dst/Box");
        await fs.WriteAsync("Src/Box/a.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        await fs.WriteAsync("Dst/Box/b.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        var dstMap = VaultExplorerWindow.ByName(await fs.ListAsync("Dst"));
        Assert.Empty(await VaultExplorerWindow.FindVaultItemConflictsAsync(fs, [("Src/Box", true)], dstMap));
        await fs.WriteAsync("Dst/Box/a.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        Assert.Equal(["Box/a.txt"], await VaultExplorerWindow.FindVaultItemConflictsAsync(fs, [("Src/Box", true)], dstMap));

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(incomingDir, false), new LocalTransferSource(incomingFile, false)], "",
                ExistingFilePolicy.Overwrite, conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            var rootItems = (await fs.ListAsync("")).ToDictionary(i => i.Name, i => i.IsDirectory, StringComparer.Ordinal);
            Assert.False(rootItems["Item"]);      // existing file kept intact
            Assert.True(rootItems["Item (2)"]);   // incoming folder uniquified
            Assert.True(rootItems["Dir"]);        // existing folder kept intact
            Assert.False(rootItems["Dir (2)"]);   // incoming file uniquified
        }
        finally { stop(); }
    }

    // ---------------------------------------------------------------- 3. Explorer Locked Unlock & Command Dropdowns

    [Fact]
    public void Explorer_locked_notice_unlock_button_is_hit_test_visible_and_command_menus_align_bottom()
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "exp-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "exp-" + Guid.NewGuid().ToString("N");
        var vault = new VaultProfile { Name = "LockedVault", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/LockedVault" };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "exp-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = "owner@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id);
                try
                {
                    // Transition through loading -> locked problem notice (exact repro of WPF CoerceIsHitTestVisible deadlock).
                    window.PaneForTesting.Loading = true;
                    window.PaneForTesting.Problem = null;
                    window.RenderAllForTesting();
                    Assert.False(window.NoticeScrollerForTesting.IsHitTestVisible);
                    Assert.False(window.NoticeBorderForTesting.IsHitTestVisible);

                    window.PaneForTesting.Loading = false;
                    window.PaneForTesting.Problem = "ロックされています";
                    window.RenderAllForTesting();

                    Assert.Equal(Visibility.Visible, window.NoticeScrollerForTesting.Visibility);
                    Assert.True(window.NoticeScrollerForTesting.IsHitTestVisible);
                    Assert.True(window.NoticeBorderForTesting.IsHitTestVisible);
                    var unlockButton = FindByAutomationId<Button>(window.NoticeBorderForTesting, "ExplorerUnlockButton");
                    Assert.NotNull(unlockButton);
                    Assert.True(unlockButton!.IsHitTestVisible);

                    // Command bar dropdown menu uses bottom placement without mutating anchor.ContextMenu.
                    var anchor = new Button { Content = "表示" };
                    var menu = new ContextMenu();
                    foreach (var item in window.ViewMenuItems()) menu.Items.Add(item);
                    var showSubmenu = menu.Items.OfType<MenuItem>().Single(i => i.Header is string h && h == Loc.T("表示項目"));
                    Assert.NotNull(showSubmenu.Icon);

                    window.OpenMenu(anchor, menu);
                    Assert.Null(anchor.ContextMenu);
                    Assert.Equal(PlacementMode.Bottom, menu.Placement);
                    Assert.Same(anchor, menu.PlacementTarget);
                    Assert.Equal(-VaultExplorerWindow.MenuShadowRoom.Left, menu.HorizontalOffset);
                    menu.IsOpen = false;
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
        }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    // ---------------------------------------------------------------- 4. 1-Step Vault Import

    [Fact]
    public async Task One_step_import_verifies_key_registers_and_unlocks_atomically_and_cancel_adds_nothing()
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "imp-vault"), "secret123").Folder;
        var clientFile = Path.Combine(_root, "client_secret.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"client-1","client_secret":"secret-1","project_id":"test"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "imp-settings.json");
        new AppSettings().Save();
        var accountFolder = Directory.CreateDirectory(Path.Combine(_root, "accounts")).FullName;
        try
        {
            var registry = new GoogleAccountRegistry(accountFolder, null, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
            var session = (await registry.CommitSignInAsync(new GoogleSignInRequest(),
                new GoogleSignInCandidate("imp@example.com", "sub-imp", "client-1", "access-1", "refresh-1", 3600),
                CancellationToken.None)).Session;

            var provisional = new VaultProfile
            {
                Name = "MyDriveVault",
                EncryptedFolder = vaultFolder,
                DrivePath = "/My Drive/MyDriveVault",
                AccountEmail = session.Email,
                AccountSub = session.Identity.Sub ?? ""
            };
            // Wrong password throws CryptographicException and leaves AppSettings empty!
            Assert.Throws<CryptographicException>(() =>
                NativeUnlock.ImportAndUnlock(provisional, session, "wrong", isRecoveryKey: false, remember: false, CryptDriveWindow.AddNewProfile));
            Assert.Empty(AppSettings.Load().Vaults);
            Assert.False(NativeUnlock.IsUnlocked(provisional));

            // Valid password registers + unlocks atomically in one step.
            var imported = NativeUnlock.ImportAndUnlock(provisional, session, "secret123", isRecoveryKey: false, remember: false, CryptDriveWindow.AddNewProfile);
            Assert.Null(imported.CredentialError);
            Assert.Equal("MyDriveVault", imported.Profile.Name);
            Assert.Single(AppSettings.Load().Vaults);
            Assert.True(NativeUnlock.IsUnlocked(imported.Profile));
            NativeUnlock.Lock(imported.Profile, forgetRemembered: true);
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- 5. Backend, Tray & Security Fixes

    [Fact]
    public void StopAllForSessionEnding_cancels_running_job_without_deadlocking_UI_dispatcher()
    {
        WindowPagesTests.OnSta(() =>
        {
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var started = new TaskCompletionSource();
                var job = queue.Enqueue(new TransferJob("test", "", async (_, token) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }, "v"));
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
                sw.Stop();

                Assert.True(job.WorkStopped.IsCompleted);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"StopAllForSessionEnding took {sw.Elapsed}, indicating UI dispatcher stall");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
    }

    [Fact]
    public void SyncState_TryGetKnownBaseline_distinguishes_unread_from_genuinely_absent()
    {
        Directory.CreateDirectory(_root);
        var absentFile = Path.Combine(_root, "absent.sync");
        using var absent = new SyncState(absentFile, "v1");
        Assert.True(absent.TryGetKnownBaseline("a.txt", out var missingValue));
        Assert.Null(missingValue);

        // Corrupt/unreadable file -> RecordRead.Unread -> TryGetKnownBaseline MUST return false (M-11).
        var corruptFile = Path.Combine(_root, "corrupt.sync");
        File.WriteAllBytes(corruptFile, [1, 2, 3, 4, 5]);
        using var unread = new SyncState(corruptFile, "v1");
        Assert.Equal(RecordRead.Unread, unread.State);
        Assert.False(unread.TryGetKnownBaseline("a.txt", out var unknownValue));
        Assert.Null(unknownValue);
    }

    [Fact]
    public void VerifyVaultConfig_returns_false_on_malformed_base64_and_json_instead_of_throwing()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("not.a.jwt", key));
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("!!!.@@@.###", key));
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("", key));
    }

    [Fact]
    public void SourceModifiedUtc_unwraps_HashingReadStream_to_underlying_FileStream()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "mtime.txt");
        File.WriteAllText(file, "content");
        var expected = new DateTime(2025, 6, 15, 10, 20, 30, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, expected);

        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hashed = new HashingReadStream(fs);
        Assert.Equal(expected, NativeVaultBackend.SourceModifiedUtc(hashed));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
