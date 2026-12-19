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
/// Unit tests covering Explorer delete confirmation + settings toggle, Explorer-style delete/download progress
/// headings and open-when-done CheckBox, OS-standard write-handle safety checks, and 6-language web deep-links.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ExplorerDeleteOpenSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "del-open-safety-" + Guid.NewGuid().ToString("N")[..8]);

    public ExplorerDeleteOpenSafetyTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        Dialogs.ShowForTesting = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindByAutomationId<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var check = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
        {
            if (condition()) frame.Continue = false;
        }, Dispatcher.CurrentDispatcher);
        var limit = new DispatcherTimer(timeout, DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        check.Stop();
        limit.Stop();
    }

    private static void Click(ButtonBase button) =>
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    // ---------------------------------------------------------------- P2-1: 6-language web deep-links

    [Theory]
    [InlineData("ja", "?lang=ja")]
    [InlineData("en", "?lang=en")]
    [InlineData("zh-Hans", "?lang=zh-Hans")]
    [InlineData("zh-Hant", "?lang=zh-Hant")]
    [InlineData("ko", "?lang=ko")]
    [InlineData("de", "?lang=de")]
    public void Localized_web_deep_links_pass_all_six_language_codes(string lang, string expectedQuery)
    {
        Loc.SetForTesting(lang);
        Assert.EndsWith(expectedQuery, GoogleApiSetupGuide.LocalizedOnlineUrl, StringComparison.Ordinal);
        Assert.EndsWith(expectedQuery, CryptDriveWindow.LocalizedSupportUrl, StringComparison.Ordinal);
        Assert.EndsWith(expectedQuery, CryptDriveWindow.LocalizedContactUrl, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Delete confirmation + skip + General toggle

    [Fact]
    public void Explorer_delete_confirmation_skips_when_checked_and_general_toggle_controls_setting()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "del-confirm-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-del-cfg", Name = "DelCfg", EncryptedFolder = vaultDir };
        var settingsPath = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        Assert.True(AppSettings.Load().ConfirmExplorerDelete);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var shownJobs = new List<TransferJob>();
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => shownJobs.Add(job),
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var settingsWindow = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            var confirmCount = 0;
            var checkSkip = true;
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<CheckBox>(dialog, "DontShowAgainCheckBox") is { } skip)
                {
                    confirmCount++;
                    Assert.False(skip.IsChecked);
                    if (checkSkip) skip.IsChecked = true;
                }
                if (FindByAutomationId<Button>(dialog, "ConfirmOkButton") is { } ok) Click(ok);
            };
            try
            {
                var items = new List<VaultFsItem>
                {
                    new("one.txt", "one.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("two.txt", "two.txt", false, 5, DateTime.UtcNow, Version: "v1")
                };
                var fakeFs = new SimpleDeleteFileSystem(vault.Id, vault.Name, items);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));

                // First delete: ConfirmExplorerDelete is true -> dialog shows, user checks "次回から表示しない" -> persists false.
                explorer.SelectForTesting([explorer.RowsForTesting.Single(r => r.Name == "one.txt")]);
                var firstDelete = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => firstDelete.IsCompleted, TimeSpan.FromSeconds(5));
                firstDelete.GetAwaiter().GetResult();

                Assert.Equal(1, confirmCount);
                Assert.False(AppSettings.Load().ConfirmExplorerDelete);
                Assert.Contains(shownJobs, j => j.Kind == TransferKind.Delete);

                // Second delete: ConfirmExplorerDelete is false -> dialog is skipped completely.
                explorer.SelectForTesting([explorer.RowsForTesting.Single(r => r.Name == "two.txt")]);
                var secondDelete = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => secondDelete.IsCompleted, TimeSpan.FromSeconds(5));
                secondDelete.GetAwaiter().GetResult();

                Assert.Equal(1, confirmCount);

                // General settings toggle reads false and clicking turns ConfirmExplorerDelete back to true.
                var generalPage = settingsWindow.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                var toggle = FindByAutomationId<ToggleButton>(generalPage, "ConfirmExplorerDeleteToggle");
                Assert.NotNull(toggle);
                Assert.False(toggle!.IsChecked);
                toggle.IsChecked = true;
                Click(toggle);
                Assert.True(AppSettings.Load().ConfirmExplorerDelete);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                settingsWindow.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- TransferStatusWindow Delete & Download headings + OpenWhenDone CheckBox

    [Fact]
    public void Transfer_window_shows_delete_and_download_headings_and_open_when_done_checkbox()
    {
        var places = new TransferPlaces(@"C:\Users\me\写真", @"C:\Users\me\Downloads");

        var deleteJob = new TransferJob("a.txt を削除", "", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Delete };
        deleteJob.State = TransferState.Running;
        Assert.Equal("削除の準備中…", TransferStatusWindow.PreparingText(deleteJob));
        Assert.Equal("削除中: 写真", TransferSection.HeadingFor(deleteJob, places));
        deleteJob.Progress = new TransferProgress("a.txt", 0, 0, 0, null, 1, 5);
        Assert.Equal("5 個の項目を削除中: 写真", TransferSection.HeadingFor(deleteJob, places));
        Assert.Equal([("5 個の項目を削除中: ", false), ("写真", true)], TransferSection.HeadingParts(deleteJob, places));

        var downloadJob = new TransferJob("clip.mp4 をダウンロード", "", (_, _) => Task.CompletedTask, "vault")
        {
            Kind = TransferKind.Download,
            HasOpenWhenDoneOption = true
        };
        downloadJob.State = TransferState.Running;
        Assert.True(downloadJob.OpenWhenDone);
        Assert.Equal("ダウンロードの準備中…", TransferStatusWindow.PreparingText(downloadJob));
        Assert.Equal("ダウンロード中: 写真 から Downloads", TransferSection.HeadingFor(downloadJob, places));
        downloadJob.Progress = new TransferProgress("clip.mp4", 512, 1024, 1024, TimeSpan.FromSeconds(1), 0, 1);
        Assert.Equal("1 個の項目をダウンロード中: 写真 から Downloads", TransferSection.HeadingFor(downloadJob, places));

        WindowPagesTests.OnSta(() =>
        {
            var window = new TransferStatusWindow();
            try
            {
                window.Add(downloadJob, places);
                window.Refresh();
                var section = window.SectionOf(downloadJob)!;
                Assert.NotNull(section.OpenWhenDoneCheckBox);
                Assert.Equal("TransferOpenWhenDone", AutomationProperties.GetAutomationId(section.OpenWhenDoneCheckBox!));
                Assert.True(section.OpenWhenDoneCheckBox.IsChecked);

                section.OpenWhenDoneCheckBox.IsChecked = false;
                Assert.False(downloadJob.OpenWhenDone);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Unchecking_open_when_done_skips_launching_file_after_download_completes()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "open-dl-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("report.txt", new MemoryStream("hello world"u8.ToArray()));
        }
        var vault = new VaultProfile { Id = "vlt-open-dl", Name = "OpenDl", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "open-dl-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            TransferJob? capturedJob = null;
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) =>
                {
                    capturedJob = job;
                    // User unchecks "ダウンロード完了後に既定のアプリで開く" before completion.
                    job.OpenWhenDone = false;
                },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == "report.txt");

                var openTask = explorer.OpenForTesting(row);
                PumpUntil(() => openTask.IsCompleted, TimeSpan.FromSeconds(5));
                openTask.GetAwaiter().GetResult();

                Assert.NotNull(capturedJob);
                Assert.Equal(TransferKind.Download, capturedJob!.Kind);
                Assert.True(capturedJob.HasOpenWhenDoneOption);
                Assert.False(capturedJob.OpenWhenDone);
                Assert.Empty(started);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- OS-standard write-handle safety boundary

    [Fact]
    public async Task HasFilesOpenForWriting_detects_write_handles_and_ignores_read_only_viewers()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "sync-root")).FullName;
        var doc = Path.Combine(folder, "draft.docx");
        var video = Path.Combine(folder, "movie.mp4");
        File.WriteAllText(doc, "draft");
        File.WriteAllText(video, "movie");

        // Idle: false.
        Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));

        // Read-only viewer handle (FileAccess.Read, FileShare.Read): must NOT false-positive.
        using (new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Write handle with FileShare.Read (Word/Excel/editor writing): MUST return true.
        using (new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            Assert.True(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Exclusive write handle (FileShare.None): MUST return true.
        using (new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            Assert.True(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Closed again: back to false.
        Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));

        // TransferBlockAsync blocks removal when a file inside SyncFolder is open for writing.
        var vault = new VaultProfile { Id = "vlt-write-block", Name = "WriteBlock", EncryptedFolder = _root, SyncFolder = folder };
        (string Title, string Message)? block = null;
        bool syncAccountBusy = true;
        bool asyncAccountBusy = false;
        var session = new GoogleAccountSession(new GoogleAccountRegistry(null, null), GoogleAccountKey.New());
        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var window = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                using var writer = new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.Read);
                // P1-2: AccountBusy is O(1) in-memory (zero UI-thread disk walk), while IsAccountBusyAsync runs HasFilesOpenForWriting off-thread.
                syncAccountBusy = window.AccountBusy(session, [vault]);
                var busyTask = window.IsAccountBusyAsync(session, [vault]);
                PumpUntil(() => busyTask.IsCompleted, TimeSpan.FromSeconds(5));
                asyncAccountBusy = busyTask.GetAwaiter().GetResult();

                var task = window.TransferBlockAsync(vault);
                PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(5));
                block = task.GetAwaiter().GetResult();
            }
            finally { window.Close(); }
        });
        await Task.CompletedTask;
        Assert.False(syncAccountBusy);
        Assert.True(asyncAccountBusy);
        Assert.NotNull(block);
        Assert.Equal("編集中のファイルがあります", block!.Value.Title);
    }

    // ---------------------------------------------------------------- P1-1: Never cancel an individual delete mid-flight

    [Fact]
    public void Cancelling_delete_job_mid_flight_does_not_cancel_already_started_item()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "del-cancel-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-del-cancel", Name = "DelCancel", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "del-cancel-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            TransferJob? capturedJob = null;
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => capturedJob = job,
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                var items = new List<VaultFsItem>
                {
                    new("folder", "folder", true, 0, DateTime.UtcNow),
                    new("a.txt", "a.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("b.txt", "b.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("c.txt", "c.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("d.txt", "d.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("e.txt", "e.txt", false, 5, DateTime.UtcNow, Version: "v1")
                };
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var fakeFs = new GatedDeleteFileSystem(vault.Id, vault.Name, items, entered, release);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                explorer.SelectForTesting(explorer.RowsForTesting.ToList());

                var deleteTask = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => entered.Task.IsCompleted && capturedJob is not null, TimeSpan.FromSeconds(5));
                Assert.True(entered.Task.IsCompleted);

                // Cancel while both the directory and at least one single file are mid-flight inside DeleteAsync.
                capturedJob!.Cancel();
                release.TrySetResult();
                PumpUntil(() => deleteTask.IsCompleted, TimeSpan.FromSeconds(5));
                deleteTask.GetAwaiter().GetResult();

                // Directory deletes forward the job's cancellable token so recursive NativeVault deletes can stop between children.
                var folderCall = Assert.Single(fakeFs.ObservedCalls, c => c.Path == "folder");
                Assert.True(folderCall.Token.CanBeCanceled);
                Assert.True(folderCall.Token.IsCancellationRequested);

                // Every already-started single-file delete must have received CancellationToken.None and completed cleanly.
                var fileCalls = fakeFs.ObservedCalls.Where(c => c.Path != "folder").ToList();
                Assert.NotEmpty(fileCalls);
                Assert.All(fileCalls, c =>
                {
                    Assert.False(c.Token.CanBeCanceled);
                    Assert.False(c.Token.IsCancellationRequested);
                    Assert.Contains(c.Path, fakeFs.CompletedDeletes);
                });
                Assert.Equal(TransferState.Canceled, capturedJob.State);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    [Fact]
    public async Task NativeVault_recursive_folder_delete_cancels_between_children_and_finishes_final_folder_removal_atomically()
    {
        // (a) Cancelling mid-way through a multi-file folder delete stops promptly after the in-flight child
        //     without deleting remaining children, and the partially-emptied folder remains a valid browsable folder.
        var midDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "native-cancel-mid"), "pw").Folder;
        var midKey = VaultKeys.UnlockWithPassword(midDir, "pw");
        using (var setup = new NativeVault(midDir, midKey))
        {
            await setup.CreateDirectoryAsync("big");
            for (var i = 1; i <= 5; i++)
                await setup.WriteAsync($"big/file-{i}.txt", new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"payload-{i}")));
        }

        using (var cts = new CancellationTokenSource())
        {
            var midStorage = new InterceptingDeleteStorage(
                new LocalVaultStorage(midDir),
                onDelete: (_, _) => cts.Cancel());
            using var vault = new NativeVault(midStorage, midKey);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.DeleteAsync("big", cts.Token));

            // Stopped promptly after the single in-flight child; that leaf delete ran with CancellationToken.None.
            var onlyDelete = Assert.Single(midStorage.DeleteCalls);
            Assert.False(onlyDelete.Token.CanBeCanceled);
        }

        using (var fresh = new NativeVault(midDir, midKey))
        {
            var rootEntries = await fresh.ListAsync("");
            var big = Assert.Single(rootEntries, e => e.Name == "big");
            Assert.True(big.IsDirectory);

            var remaining = await fresh.ListAsync("big");
            Assert.Equal(4, remaining.Count);
            Assert.All(remaining, e => Assert.False(e.IsDirectory));
            // Verify the remaining files inside the partially-emptied folder are still readable (not an orphan .c9r).
            var sample = remaining[0];
            using var ms = new MemoryStream();
            await fresh.ReadAsync(sample.Path, ms);
            Assert.StartsWith("payload-", System.Text.Encoding.UTF8.GetString(ms.ToArray()), StringComparison.Ordinal);
        }

        // (b) Cancelling right as the final empty-folder removal (_storage.DeleteAsync(folder) -> _storage.DeleteAsync(node))
        //     runs completes both _storage.DeleteAsync calls atomically with CancellationToken.None (never leaving an orphan .c9r).
        var atomicDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "native-cancel-atomic"), "pw").Folder;
        var atomicKey = VaultKeys.UnlockWithPassword(atomicDir, "pw");
        using (var setup = new NativeVault(atomicDir, atomicKey))
        {
            await setup.CreateDirectoryAsync("pair");
            await setup.WriteAsync("pair/only.txt", new MemoryStream("one"u8.ToArray()));
        }

        using (var cts = new CancellationTokenSource())
        {
            var atomicStorage = new InterceptingDeleteStorage(
                new LocalVaultStorage(atomicDir),
                onDelete: (path, _) =>
                {
                    // Cancel right as the cipher directory d/XX/YYYY... is being removed (before .c9r node removal).
                    if (path.StartsWith("d/", StringComparison.Ordinal) && !path.EndsWith(".c9r", StringComparison.Ordinal) && !path.EndsWith(".c9s", StringComparison.Ordinal))
                        cts.Cancel();
                });
            using var vault = new NativeVault(atomicStorage, atomicKey);

            await vault.DeleteAsync("pair", cts.Token);

            Assert.True(cts.IsCancellationRequested);
            var existsCall = Assert.Single(atomicStorage.DirectoryExistsCalls);
            Assert.False(existsCall.Token.CanBeCanceled);

            // Expect 1 DeleteAsync call (child file .c9r), MutateAsync deleting dir.c9r, plus 2 safe DeleteEmptyDirectoryAsync calls (cipher folder d/... with "dirid.c9r" and empty folder node .c9r with null allowedFile), all with CancellationToken.None.
            var childDelete = Assert.Single(atomicStorage.DeleteCalls);
            Assert.False(childDelete.Token.CanBeCanceled);
            Assert.Equal(2, atomicStorage.DeleteEmptyDirectoryCalls.Count);
            Assert.All(atomicStorage.DeleteEmptyDirectoryCalls, c => Assert.False(c.Token.CanBeCanceled));
            Assert.Equal(existsCall.Path, atomicStorage.DeleteEmptyDirectoryCalls[0].Path);
            Assert.Equal("dirid.c9r", atomicStorage.DeleteEmptyDirectoryCalls[0].AllowedFile);
            Assert.EndsWith(".c9r", atomicStorage.DeleteEmptyDirectoryCalls[1].Path, StringComparison.Ordinal);
            Assert.Null(atomicStorage.DeleteEmptyDirectoryCalls[1].AllowedFile);
        }

        using (var fresh = new NativeVault(atomicDir, atomicKey))
        {
            Assert.Empty(await fresh.ListAsync(""));
            var leftoverDirMarkers = Directory.EnumerateFiles(Path.Combine(atomicDir, "d"), "dir.c9r", SearchOption.AllDirectories).ToList();
            Assert.Empty(leftoverDirMarkers);
        }
    }

    // ---------------------------------------------------------------- P2-1: Clean up decrypted temp copy on window close mid-download

    [Fact]
    public void Closing_explorer_mid_download_cleans_up_temp_copy_and_skips_launch()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "close-dl-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var localVault = new VaultProfile { Id = "vlt-close-dl", Name = "CloseDl", EncryptedFolder = vaultDir };
        // Save a Google Drive URI while GoogleAccount.SignedInForTesting is "" (signed out) so TransferFileSystemAsync returns null
        // and OpenWithDefaultAppAsync deterministically uses the injected GatedReadFileSystem via FileSystemAsync.
        var vault = localVault with { EncryptedFolder = "googledrive://test-close-dl" };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "close-dl-settings.json");
        GoogleAccount.SignedInForTesting.Value = "";
        new AppSettings { Vaults = [vault] }.Save();

        var uniqueName = $"mid-close-{Guid.NewGuid():N}.txt";
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(localVault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var items = new List<VaultFsItem>
                {
                    new(uniqueName, uniqueName, false, 11, DateTime.UtcNow, Version: "v1")
                };
                var fakeFs = new GatedReadFileSystem(vault.Id, vault.Name, items, readEntered, releaseRead);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == uniqueName);

                var openTask = explorer.OpenForTesting(row);
                PumpUntil(() => readEntered.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.True(readEntered.Task.IsCompleted);

                // Close the explorer window while ExtractAsync is still in flight (its Closed cleanup runs before extraction finishes).
                explorer.Close();
                releaseRead.TrySetResult();

                PumpUntil(() => openTask.IsCompleted, TimeSpan.FromSeconds(5));
                openTask.GetAwaiter().GetResult();

                Assert.Empty(started);
                var leftovers = Directory.Exists(OpenedFiles.Folder)
                    ? Directory.EnumerateFiles(OpenedFiles.Folder, uniqueName, SearchOption.AllDirectories).ToList()
                    : [];
                Assert.Empty(leftovers);
            }
            finally
            {
                releaseRead.TrySetResult();
                try { explorer.Close(); } catch { }
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- P2-2: Double-click race guard before first await

    [Fact]
    public async Task Rapid_double_open_before_job_enqueues_starts_only_one_download()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "dbl-open-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("notes.txt", new MemoryStream("hello notes"u8.ToArray()));
        }
        var vault = new VaultProfile { Id = "vlt-dbl-open", Name = "DblOpen", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "dbl-open-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var shownJobs = new List<TransferJob>();
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => shownJobs.Add(job),
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == "notes.txt");

                // Hold TransferFileSystemAsync open BEFORE any TransferJob is enqueued.
                var openingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseOpening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                explorer.WhileOpeningForTesting = () =>
                {
                    openingEntered.TrySetResult();
                    return releaseOpening.Task;
                };

                var firstOpen = explorer.OpenForTesting(row);
                PumpUntil(() => openingEntered.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.True(openingEntered.Task.IsCompleted);
                Assert.Empty(shownJobs);

                // Second rapid open while the first is still awaiting pre-job setup must be ignored synchronously.
                var secondOpen = explorer.OpenForTesting(row);
                Assert.True(secondOpen.IsCompleted);

                releaseOpening.TrySetResult();
                PumpUntil(() => firstOpen.IsCompleted, TimeSpan.FromSeconds(5));
                firstOpen.GetAwaiter().GetResult();

                Assert.Single(shownJobs);
                Assert.Single(started);

                // Once completed, opening the same file again is allowed.
                explorer.WhileOpeningForTesting = null;
                var thirdOpen = explorer.OpenForTesting(row);
                PumpUntil(() => thirdOpen.IsCompleted, TimeSpan.FromSeconds(5));
                thirdOpen.GetAwaiter().GetResult();
                Assert.Equal(2, shownJobs.Count);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    private sealed class GatedDeleteFileSystem(string fsId, string name, List<VaultFsItem> items, TaskCompletionSource entered, TaskCompletionSource release) : IVaultFileSystem
    {
        private readonly object _gate = new();
        public List<(string Path, CancellationToken Token)> ObservedCalls { get; } = [];
        public List<string> CompletedDeletes { get; } = [];
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken token = default) => Task.FromResult<Stream>(new MemoryStream());
        public async Task DeleteAsync(string path, CancellationToken token = default)
        {
            bool bothEntered;
            lock (_gate)
            {
                ObservedCalls.Add((path, token));
                bothEntered = ObservedCalls.Any(c => c.Path == "folder") && ObservedCalls.Any(c => c.Path != "folder");
            }
            if (bothEntered) entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                items.RemoveAll(i => i.Path == path);
                CompletedDeletes.Add(path);
            }
        }
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken token = default)
        {
            await DeleteAsync(path, token);
            return true;
        }
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => DeleteAsync(path, token);
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InterceptingDeleteStorage(IVaultStorage inner, Action<string, CancellationToken> onDelete) : IVaultStorage
    {
        public List<(string Path, CancellationToken Token)> DeleteCalls { get; } = [];
        public List<(string Path, string? AllowedFile, CancellationToken Token)> DeleteEmptyDirectoryCalls { get; } = [];
        public List<(string Path, CancellationToken Token)> DirectoryExistsCalls { get; } = [];
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default)
        {
            DirectoryExistsCalls.Add((path, ct));
            ct.ThrowIfCancellationRequested();
            return inner.DirectoryExistsAsync(path, ct);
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
        public Task DeleteAsync(string path, CancellationToken ct = default)
        {
            DeleteCalls.Add((path, ct));
            onDelete(path, ct);
            ct.ThrowIfCancellationRequested();
            return inner.DeleteAsync(path, ct);
        }
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default)
        {
            DeleteEmptyDirectoryCalls.Add((path, allowedFile, ct));
            onDelete(path, ct);
            ct.ThrowIfCancellationRequested();
            return inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        }
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void Dispose() => inner.Dispose();
    }

    private sealed class GatedReadFileSystem(string fsId, string name, List<VaultFsItem> items, TaskCompletionSource entered, TaskCompletionSource release) : IVaultFileSystem
    {
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public async Task<Stream> OpenReadAsync(string path, CancellationToken token = default)
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return new MemoryStream("hello world"u8.ToArray());
        }
        public Task<Stream> OpenReadAsync(string path, string? expectedVersion, CancellationToken token = default) => OpenReadAsync(path, token);
        public Task DeleteAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SimpleDeleteFileSystem(string fsId, string name, List<VaultFsItem> items) : IVaultFileSystem
    {
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken token = default) => Task.FromResult<Stream>(new MemoryStream());
        public Task DeleteAsync(string path, CancellationToken token = default)
        {
            items.RemoveAll(i => i.Path == path);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => DeleteAsync(path, token);
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
