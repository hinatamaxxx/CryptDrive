using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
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
/// Regression &amp; parity tests covering all 7 owner-requested UX and Windows Explorer-aligned improvements:
/// 1. Non-optimistic delete with per-file folder progress.
/// 2. Smooth 60fps progress bar glide in TransferStatusWindow (and instant snap when headless).
/// 3. Immediate 1-click lock without auto-unlock key deletion popup.
/// 4. Windows Explorer-parity file-in-use blocking (read + write handles, e.g. video playback) across Lock, Lock All,
///    Sign-Out, Remove/Delete, Delete, and Rename.
/// 5. Account tab "保管庫の一覧を開く" unfolding &amp; scrolling to the account's vault group.
/// 6. Copyright notice without year 2026 in LICENSE.txt and About page.
/// 7. Google Sign-In pre-launch modal with anonymized 2-step guide + detail popup + non-greyed-out Account tab.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ExplorerParityAndUxTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "ux7-" + Guid.NewGuid().ToString("N")[..8]);

    public ExplorerParityAndUxTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        Dialogs.ShowForTesting = null;
        CryptDriveWindow.OpenBrowserForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ---------------------------------------------------------------- Item 1: Folder delete reports per-child progress

    [Fact]
    public void Item1_Folder_delete_advances_progress_per_child_item_and_removes_folder_after_completion()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "folder-del-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-fdel-" + Guid.NewGuid().ToString("N")[..6], Name = "FolderDel", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "fdel-settings.json");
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
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                var deletedOrder = new List<string>();
                var observedTotals = new List<int>();
                var fs = new TreeFakeFileSystem(vault.Id, vault.Name, new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
                {
                    [""] = [new("album", "album", true, 0, DateTime.UtcNow)],
                    ["album"] =
                    [
                        new("album/p1.jpg", "p1.jpg", false, 100, DateTime.UtcNow, Version: "v1"),
                        new("album/p2.jpg", "p2.jpg", false, 100, DateTime.UtcNow, Version: "v2"),
                        new("album/p3.jpg", "p3.jpg", false, 100, DateTime.UtcNow, Version: "v3")
                    ]
                }, onDeleted: path =>
                {
                    lock (deletedOrder) deletedOrder.Add(path);
                });
                window.SetFileSystemForTesting(vault.Id, fs);

                var load = window.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(["album"], window.RowsForTesting.Select(r => r.Name).ToArray());

                window.SelectForTesting([window.RowsForTesting[0]]);
                var delTask = window.DeleteSelectionForTestingAsync();
                PumpUntil(() =>
                {
                    if (capturedJob?.Progress is { ItemsTotal: > 0 } p) observedTotals.Add(p.ItemsTotal);
                    return delTask.IsCompleted;
                }, TimeSpan.FromSeconds(5));
                delTask.GetAwaiter().GetResult();

                // 3 child files + 1 parent folder = 4 progress items; children deleted before parent folder.
                Assert.NotNull(capturedJob);
                Assert.Contains(4, observedTotals);
                Assert.Equal(4, deletedOrder.Count);
                Assert.Equal("album", deletedOrder[^1]);
                PumpUntil(() => window.RowsForTesting.Count == 0, TimeSpan.FromSeconds(5));
                Assert.Empty(window.RowsForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- Item 2: Smooth 60fps progress bar glide

    [Fact]
    public void Item2_TransferStatusWindow_glides_smoothly_when_visible_and_snaps_when_hidden()
    {
        WindowPagesTests.OnSta(() =>
        {
            // Headless (not visible): snaps immediately for 100% test compatibility.
            var hidden = new TransferStatusWindow { ShowActivated = false };
            var job1 = new TransferJob("Snap test", "", (_, _) => Task.CompletedTask);
            job1.Progress = new TransferProgress("a.bin", 500, 1000, 100, TimeSpan.FromSeconds(5), 0, 1);
            hidden.Add(job1, new TransferPlaces(@"C:\src", @"C:\dst"));
            var sec1 = hidden.SectionOf(job1)!;
            Assert.Equal(0.5, sec1.DisplayProgress, 3);
            Assert.Equal(0.5, sec1.Bar.Value, 3);
            hidden.Close();

            // Visible: glides smoothly when client-area animation is enabled.
            var visible = new TransferStatusWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                var job2 = new TransferJob("Glide test", "", (_, _) => Task.CompletedTask);
                visible.Add(job2, new TransferPlaces(@"C:\src", @"C:\dst"));
                visible.Show();
                var sec2 = visible.SectionOf(job2)!;
                Assert.Equal(0.0, sec2.DisplayProgress, 3);

                job2.Progress = new TransferProgress("b.bin", 1000, 1000, 1000, TimeSpan.Zero, 1, 1);
                visible.Refresh();
                if (SystemParameters.ClientAreaAnimation)
                {
                    // On the very first refresh, display progress has not teleported straight to 1.0 yet.
                    Assert.True(sec2.DisplayProgress < 0.99, $"Expected smooth glide start, got {sec2.DisplayProgress}");
                    PumpUntil(() => sec2.DisplayProgress >= 0.999, TimeSpan.FromSeconds(3));
                    Assert.True(sec2.DisplayProgress >= 0.999);
                }
                else
                {
                    Assert.Equal(1.0, sec2.DisplayProgress, 3);
                }
            }
            finally
            {
                if (visible.IsVisible) visible.Close();
            }
        });
    }

    // ---------------------------------------------------------------- Item 3 & 4: Immediate 1-click lock + file-in-use blocking

    [Fact]
    public void Item3_and_Item4_Immediate_1click_lock_and_video_playback_blocks_lock_remove_delete_and_rename()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "lock-vault"), "pw").Folder;
        var syncFolder = Directory.CreateDirectory(Path.Combine(_root, "sync-folder")).FullName;
        var movie = Path.Combine(syncFolder, "movie.mp4");
        File.WriteAllText(movie, "video-bytes");
        var vault = new VaultProfile
        {
            Id = "vlt-lock-" + Guid.NewGuid().ToString("N")[..6],
            Name = "MediaVault",
            EncryptedFolder = vaultDir,
            SyncFolder = syncFolder,
            ExplorerSync = true
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "lock-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        try
        {
            // Unlock with auto-unlock enabled (remember: true).
            NativeUnlock.UnlockWithPassword(vault, "pw", remember: true);
            Assert.True(NativeUnlock.IsUnlocked(vault));
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(vault));
            Assert.True(CryptDriveWindow.AnyToLock([vault]));

            // Simulating VLC / Media Player playing movie.mp4 (Read-only handle with FileShare.ReadWrite | FileShare.Delete).
            using (new FileStream(movie, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                Assert.True(VaultFilesInUse.IsFileInUse(movie));
                var found = VaultFilesInUse.FindInVault(vault);
                Assert.NotNull(found);
                Assert.Equal("movie.mp4", found!.Value.FileName);

                var shownDialogs = new List<string>();
                WindowPagesTests.OnSta(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    Dialogs.ShowForTesting = dialog =>
                    {
                        shownDialogs.Add(string.Join(" ", Texts(dialog)));
                        if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } ok)
                            ok.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    };
                    var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                    try
                    {
                        // LockVaultAsync MUST block with Windows Explorer-style message.
                        var lockTask = win.LockVaultAsync(vault);
                        PumpUntil(() => lockTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(lockTask.GetAwaiter().GetResult());
                        Assert.True(NativeUnlock.IsUnlocked(vault));
                        Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中のためロックできません") && text.Contains("movie.mp4"));

                        // ConfirmAndLockAllAsync MUST also block.
                        shownDialogs.Clear();
                        var lockAllTask = win.ConfirmAndLockAllAsync(null);
                        PumpUntil(() => lockAllTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(lockAllTask.GetAwaiter().GetResult());
                        Assert.True(NativeUnlock.IsUnlocked(vault));
                        Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中のためロックできません"));

                        // TransferBlockAsync MUST block even for read-only media playback.
                        var tbTask = win.TransferBlockAsync(vault);
                        PumpUntil(() => tbTask.IsCompleted, TimeSpan.FromSeconds(5));
                        var tb = tbTask.GetAwaiter().GetResult();
                        Assert.NotNull(tb);
                        Assert.Equal("ファイルが使用中です", tb!.Value.Title);

                        // VaultExplorerWindow Delete & Rename MUST block before touching cloud FS.
                        var cloudTouched = false;
                        var host = new ExplorerHost
                        {
                            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                            ShowTransfer = (_, _) => { },
                            ProviderFor = _ => null,
                            OpenSettings = _ => { }
                        };
                        var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
                        try
                        {
                            var fakeFs = new TreeFakeFileSystem(vault.Id, vault.Name, new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
                            {
                                [""] = [new("movie.mp4", "movie.mp4", false, 11, DateTime.UtcNow, Version: "v1")]
                            }, onDeleted: _ => cloudTouched = true, onMoved: (_, _) => cloudTouched = true);
                            explorer.SetFileSystemForTesting(vault.Id, fakeFs);
                            var load = explorer.LoadForTesting();
                            PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                            explorer.SelectForTesting([explorer.RowsForTesting[0]]);

                            shownDialogs.Clear();
                            var del = explorer.DeleteSelectionForTestingAsync();
                            PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                            del.GetAwaiter().GetResult();
                            Assert.False(cloudTouched);
                            Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中です") && text.Contains("movie.mp4"));

                            shownDialogs.Clear();
                            var ren = explorer.RenameForTestingAsync("movie.mp4", "renamed.mp4");
                            PumpUntil(() => ren.IsCompleted, TimeSpan.FromSeconds(5));
                            ren.GetAwaiter().GetResult();
                            Assert.False(cloudTouched);
                            Assert.Equal(["movie.mp4"], explorer.RowsForTesting.Select(r => r.Name).ToArray());
                            Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中です") && text.Contains("movie.mp4"));
                        }
                        finally { explorer.Close(); }
                    }
                    finally { win.Close(); }
                });
            }

            // Once the video player closes the file, LockVaultAsync locks IMMEDIATELY in 1 click with ZERO popup (even with AutoUnlock ON)!
            Assert.False(VaultFilesInUse.IsFileInUse(movie));
            var popupCount = 0;
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Dialogs.ShowForTesting = _ => popupCount++;
                var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                try
                {
                    var lockTask = win.LockVaultAsync(vault);
                    PumpUntil(() => lockTask.IsCompleted, TimeSpan.FromSeconds(5));
                    Assert.True(lockTask.GetAwaiter().GetResult());
                }
                finally { win.Close(); }
            });
            Assert.Equal(0, popupCount);
            Assert.False(NativeUnlock.IsUnlocked(vault));
            // Auto-unlock key stays intact, AND AnyToLock is now false because no vault is unlocked!
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(vault));
            Assert.False(CryptDriveWindow.AnyToLock([vault]));
        }
        finally
        {
            NativeUnlock.Forget(vault);
        }
    }

    // ---------------------------------------------------------------- Item 5: Account tab "保管庫の一覧を開く" unfolds & scrolls

    [Fact]
    public async Task Item5_OpenAccountVaults_unfolds_collapsed_account_group_and_scrolls_to_it()
    {
        var accountsFolder = Path.Combine(_root, "accounts");
        var clientFile = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c1","client_secret":"s1","project_id":"p1"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var s1 = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("first@example.com", "sub-1", "c1", "a1", "r1", 3600), CancellationToken.None)).Session;
        var s2 = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("second@example.com", "sub-2", "c1", "a2", "r2", 3600), CancellationToken.None)).Session;
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var settingsPath = Path.Combine(_root, "scroll-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        var v1 = Enumerable.Range(1, 5).Select(i => new VaultProfile { Id = $"v1-{i}", Name = $"First {i}", EncryptedFolder = $"googledrive:f{i}", AccountEmail = s1.Email, AccountSub = "sub-1" });
        var v2 = new VaultProfile { Id = "v2-1", Name = "Second Target", EncryptedFolder = "googledrive:s1", AccountEmail = s2.Email, AccountSub = "sub-2" };
        var targetKey = CryptDriveWindow.AccountKey(s2.Email);
        new AppSettings { Vaults = [.. v1, v2], CollapsedAccounts = [targetKey] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            var win = new CryptDriveWindow(_ => null, () => [])
            {
                AllowClose = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Width = 820,
                Height = 420,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                win.Show(CryptDriveWindow.Page.Account);
                PumpFor(TimeSpan.FromMilliseconds(50));

                // Verify OpenAccountVaults standard Button exists on the Account tab.
                var buttons = AllLogical<Button>(win).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "OpenAccountVaults").ToList();
                Assert.Equal(2, buttons.Count);

                win.OpenAccountVaults(targetKey);
                PumpUntil(() => win.ContentScrollViewer.VerticalOffset > 0, TimeSpan.FromSeconds(3));

                // Target account was unfolded in settings and scrolled down into view!
                Assert.DoesNotContain(targetKey, AppSettings.Load().CollapsedAccounts ?? []);
                Assert.True(win.ContentScrollViewer.VerticalOffset > 0, $"Expected VerticalOffset > 0 after scrolling to second account group, got {win.ContentScrollViewer.VerticalOffset}");
            }
            finally { win.Close(); }
        });
    }

    // ---------------------------------------------------------------- Item 6: Copyright without 2026

    [Fact]
    public void Item6_Copyright_contains_hinatamaxxx_without_year_2026()
    {
        var license = CryptDriveWindow.EmbeddedText("LICENSE.txt");
        Assert.Contains("Copyright (c) hinatamaxxx. All rights reserved.", license);
        Assert.DoesNotContain("2026 hinatamaxxx", license);

        var assemblyCopyright = typeof(CryptDriveWindow).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyCopyrightAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyCopyrightAttribute>()
            .FirstOrDefault()?.Copyright;
        Assert.Equal("© hinatamaxxx", assemblyCopyright);
    }

    // ---------------------------------------------------------------- Item 7: Google Sign-In dialog & non-greyed-out Account tab

    [Fact]
    public async Task Item7_Google_signin_dialog_shows_3step_slides_hl_sync_and_0dip_busy_transition_in_all_6_languages()
    {
        var accountsFolder = Path.Combine(_root, "acc7");
        var clientFile = Path.Combine(_root, "client7.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c7","client_secret":"s7","project_id":"proj7"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            FlowForTesting = () => new GoogleAuth
            {
                OfficialPageCheckForTesting = _ => Task.FromResult(false),
                AcceptForTesting = async ct =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return Stream.Null;
                }
            }
        };
        await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("user7@example.com", "sub-7", "c7", "a7", "r7", 3600), CancellationToken.None);
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings7.json");
        new AppSettings().Save();

        // All 24 localized OAuth guide PNGs (6 languages x 4 slides: step1, step2, step2b, step3) exist directly as embedded resources and load cleanly with uniform 920x540 dimensions.
        WindowPagesTests.OnSta(() =>
        {
            string[] stepKeys = ["step1", "step2", "step2b", "step3"];
            foreach (var lang in CryptDriveWindow.SupportedGuideLanguages)
            {
                foreach (var stepKey in stepKeys)
                {
                    var uri = new Uri($"pack://application:,,,/CryptDrive;component/Assets/oauth-guide/{stepKey}.{lang}.png");
                    var streamInfo = Application.GetResourceStream(uri);
                    Assert.NotNull(streamInfo);
                    streamInfo!.Stream.Dispose();

                    var img = CryptDriveWindow.LoadGuideImage(stepKey, lang);
                    Assert.NotNull(img);
                    Assert.Equal(920, img!.PixelWidth);
                    Assert.Equal(540, img.PixelHeight);
                }
            }
        });

        var expectedHl = new Dictionary<string, string>
        {
            ["ja"] = "ja",
            ["en"] = "en",
            ["zh-Hans"] = "zh-CN",
            ["zh-Hant"] = "zh-TW",
            ["ko"] = "ko",
            ["de"] = "de",
        };

        foreach (var lang in CryptDriveWindow.SupportedGuideLanguages)
        {
            Assert.Equal(expectedHl[lang], GoogleAuth.GoogleLanguageCode(lang));
            Loc.SetForTesting(lang);
            var openedUrls = new List<string>();
            CryptDriveWindow.OpenBrowserForTesting.Value = url =>
            {
                lock (openedUrls) openedUrls.Add(url);
            };

            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                var sawSignInDialog = false;
                var sawDetailDialog = false;
                Dialogs.ShowForTesting = dialog =>
                {
                    if (FindByAutomationId<Button>(dialog, "StartBrowserSignInButton") is { } startBtn)
                    {
                        sawSignInDialog = true;
                        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                        dialog.Left = -20000;
                        dialog.Top = -20000;
                        dialog.ShowActivated = false;
                        dialog.Show();
                        try
                        {
                            dialog.UpdateLayout();
                            var nextBtn = FindByAutomationId<Button>(dialog, "NextOAuthSlideButton");
                            var prevBtn = FindByAutomationId<Button>(dialog, "PrevOAuthSlideButton");
                            var slideImg = FindByAutomationId<Image>(dialog, "OAuthGuideSlideImage");
                            var caption = FindByAutomationId<TextBlock>(dialog, "OAuthSlideCaption");
                            var dot1 = FindByAutomationId<Button>(dialog, "OAuthSlideDot1");
                            var dot2 = FindByAutomationId<Button>(dialog, "OAuthSlideDot2");
                            var dotAlt = FindByAutomationId<Button>(dialog, "OAuthSlideDotAlt");
                            var dot3 = FindByAutomationId<Button>(dialog, "OAuthSlideDot3");
                            var prevArrow = FindByAutomationId<Button>(dialog, "PrevOAuthSlideArrow");
                            var nextArrow = FindByAutomationId<Button>(dialog, "NextOAuthSlideArrow");
                            var reopenBtn = FindByAutomationId<Button>(dialog, "ReopenBrowserSignInButton");
                            var copyUrlBtn = FindByAutomationId<Button>(dialog, "CopyBrowserSignInUrlButton");

                            Assert.NotNull(nextBtn);
                            Assert.NotNull(prevBtn);
                            Assert.Null(FindByAutomationId<Button>(dialog, "CancelBrowserSignInButton"));
                            Assert.NotNull(slideImg);
                            Assert.NotNull(caption);
                            Assert.NotNull(dot1);
                            Assert.NotNull(dot2);
                            Assert.NotNull(dotAlt);
                            Assert.NotNull(dot3);
                            Assert.NotNull(prevArrow);
                            Assert.NotNull(nextArrow);
                            Assert.NotNull(reopenBtn);
                            Assert.NotNull(copyUrlBtn);

                            // Side nav zones stretch vertically like the Muse setup wizard and hide at bounds.
                            Assert.Equal(VerticalAlignment.Stretch, prevArrow!.VerticalAlignment);
                            Assert.Equal(VerticalAlignment.Stretch, nextArrow!.VerticalAlignment);

                            // Slide 0 (Step 1/3): Next (accent, IsDefault) at far right, gray Start shortcut immediately to its left, Back at far left, waiting links collapsed.
                            Assert.Equal(Loc.T("次へ"), nextBtn!.Content?.ToString());
                            Assert.Equal(Loc.T("既定のブラウザーでログインする"), startBtn.Content?.ToString());
                            Assert.Equal(Loc.T("戻る"), prevBtn!.Content?.ToString());
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.Equal(DependencyProperty.UnsetValue, dot2!.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(dot2.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Hidden, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.False(reopenBtn!.IsVisible);
                            Assert.False(copyUrlBtn!.IsVisible);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X,
                                $"[{lang}] Slide 0 prevBtn overlaps startBtn");
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X,
                                $"[{lang}] Slide 0 startBtn does not sit left of nextBtn");
                            Assert.NotNull(slideImg!.Source);
                            Assert.Equal(Loc.T("手順 1/3：「確認されていません」と表示されたら、左下の「詳細」をクリックします（「詳細」がなく赤い枠が出た場合は「別パターン」へ）。"), caption!.Text);

                            var heightSlide0 = dialog.ActualHeight;
                            Assert.True(heightSlide0 > 0);

                            // Clicking "なぜこの画面が出るのですか？" opens detail popup (verify in Japanese).
                            if (lang == "ja")
                            {
                                var guideBtn = FindByAutomationId<Button>(dialog, "GoogleUnverifiedGuideButton");
                                Assert.NotNull(guideBtn);
                                guideBtn!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            }

                            // Slide 0 -> Slide 1 (Step 2/3): both side arrows visible, gray Start shortcut left of accent Next, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("手順 2/3：下に表示される「CryptDrive（安全ではないページ）に移動」をクリックします。"), caption.Text);
                            Assert.NotNull(slideImg.Source);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Slide 1 -> Slide 2 (Alt pattern / 別パターン): both side arrows visible, gray Start shortcut left of accent Next, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("別パターン（別アカウント追加時など）：「詳細」がなく最初から赤い枠が出た場合は、赤枠内の「CryptDrive に移動（安全でないサイト）」をクリックします。"), caption.Text);
                            Assert.NotNull(slideImg.Source);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Slide 2 -> Slide 3 (Step 3/3): Next collapses, Start promotes to AccentButtonStyle & IsDefault, Next arrow hidden, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.False(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                            Assert.True(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Hidden, nextArrow.Visibility);
                            Assert.Equal(Loc.T("既定のブラウザーでログインする"), startBtn.Content?.ToString());
                            Assert.Equal(Loc.T("手順 3/3：「Google ドライブのすべてのファイルの参照、編集、作成、削除」に必ずチェックを入れて「次へ」を押します。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Back link on Slide 3 -> Slide 2 (Alt), then Dot 3 -> Slide 3 (both 0.0 DIP height delta).
                            prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("別パターン（別アカウント追加時など）：「詳細」がなく最初から赤い枠が出た場合は、赤枠内の「CryptDrive に移動（安全でないサイト）」をクリックします。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            dot3!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                            Assert.True(startBtn.IsDefault);
                            Assert.Equal(Visibility.Hidden, nextArrow.Visibility);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Clicking primary sign-in button transitions in-place to busy state with 0.0 DIP height shift.
                            startBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.False(startBtn.IsHitTestVisible);
                            Assert.False(startBtn.Focusable);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(0.85, startBtn.Opacity, 2);
                            var busyContent = Assert.IsType<StackPanel>(startBtn.Content);
                            Assert.Contains(Loc.T("ブラウザーでログイン中…"), Texts(busyContent));

                            PumpUntil(() =>
                            {
                                lock (openedUrls) return openedUrls.Count >= 1 && reopenBtn.IsVisible && copyUrlBtn.IsVisible;
                            }, TimeSpan.FromSeconds(5));
                            dialog.UpdateLayout();

                            Assert.True(reopenBtn.IsVisible);
                            Assert.True(copyUrlBtn.IsVisible);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Flipping back to Slide 0 while busy keeps Start button in busy mode with 0.0 DIP height delta.
                            dot1!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.Equal(Visibility.Hidden, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.False(startBtn.IsHitTestVisible);
                            Assert.Equal(Loc.T("手順 1/3：「確認されていません」と表示されたら、左下の「詳細」をクリックします（「詳細」がなく赤い枠が出た場合は「別パターン」へ）。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Footer left Back button + links must not overlap right-side primary button or clip outside the 640 DIP dialog.
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            var prevRight = prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X;
                            var reopenLeft = reopenBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X;
                            var copyRight = copyUrlBtn.TransformToAncestor(dialog).Transform(new Point(copyUrlBtn.ActualWidth, 0)).X;
                            var startLeft = startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X;
                            var startRight = startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X;
                            Assert.True(prevRight < reopenLeft, $"[{lang}] Footer backButton overlaps reopenLink ({prevRight:F1} >= {reopenLeft:F1})");
                            Assert.True(copyRight < startLeft, $"[{lang}] Footer links overlap startButton ({copyRight:F1} >= {startLeft:F1})");
                            Assert.True(startRight <= dialog.ActualWidth, $"[{lang}] Footer startButton clips dialog ({startRight:F1} > {dialog.ActualWidth:F1})");

                            // Emitted OAuth URL includes the matching hl=<GoogleLanguageCode> parameter.
                            string emittedUrl;
                            lock (openedUrls) emittedUrl = openedUrls[0];
                            Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", emittedUrl);
                            Assert.Contains($"hl={expectedHl[lang]}", emittedUrl);
                            reopenBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            lock (openedUrls)
                            {
                                Assert.Equal(2, openedUrls.Count);
                                Assert.Equal(emittedUrl, openedUrls[1]);
                            }

                            // Copy URL link copies the OAuth URL to the clipboard (via Dialogs.CopySecret) and flashes "コピーしました".
                            if (lang == "ja")
                            {
                                var copiedText = Loc.T("コピーしました");
                                for (var attempt = 0; attempt < 5; attempt++)
                                {
                                    copyUrlBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                    if (Assert.IsType<TextBlock>(copyUrlBtn.Content).Text == copiedText) break;
                                    Thread.Sleep(25);
                                }
                                Assert.Equal(copiedText, Assert.IsType<TextBlock>(copyUrlBtn.Content).Text);
                                Assert.Equal(emittedUrl, GetClipboardTextWithRetry());
                            }

                            // Clicking "戻る" after browser sign-in starts cancels cleanly and closes the dialog.
                            prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        }
                        finally
                        {
                            if (dialog.IsVisible) dialog.Close();
                        }
                    }
                    else if (FindByAutomationId<Button>(dialog, "GoogleUnverifiedGuideCloseButton") is { } closeGuide)
                    {
                        sawDetailDialog = true;
                        Assert.Equal(Loc.T("前の画面へ戻る"), closeGuide.Content?.ToString());
                        Assert.All(AllLogical<Image>(dialog), img => Assert.Equal(16, img.Width));
                        Assert.Equal(520, dialog.Width);
                        var allText = string.Join(" ", Texts(dialog));
                        Assert.Contains("このアプリは Google で確認されていません", allText);
                        Assert.Contains("自分専用の Google 接続キー", allText);
                        closeGuide.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    }
                };
                try
                {
                    var task = win.SignInToGoogleAsync(new GoogleSignInRequest());
                    PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(5));
                    Assert.False(task.GetAwaiter().GetResult());
                    Assert.True(sawSignInDialog);
                    if (lang == "ja")
                    {
                        Assert.True(sawDetailDialog);

                        // Clicking the gray Start shortcut directly on Slide 0 immediately starts browser sign-in.
                        var sawSlide0Shortcut = false;
                        Dialogs.ShowForTesting = dialog =>
                        {
                            if (FindByAutomationId<Button>(dialog, "StartBrowserSignInButton") is not { } startBtn) return;
                            sawSlide0Shortcut = true;
                            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                            dialog.Left = -20000;
                            dialog.Top = -20000;
                            dialog.ShowActivated = false;
                            dialog.Show();
                            try
                            {
                                dialog.UpdateLayout();
                                var nextBtn = FindByAutomationId<Button>(dialog, "NextOAuthSlideButton")!;
                                var prevBtn = FindByAutomationId<Button>(dialog, "PrevOAuthSlideButton")!;
                                Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                                Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                                Assert.NotNull(startBtn.Template);
                                startBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                dialog.UpdateLayout();
                                Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                                Assert.Equal(Visibility.Visible, startBtn.Visibility);
                                Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                                Assert.False(startBtn.IsHitTestVisible);
                                Assert.IsType<StackPanel>(startBtn.Content);
                                prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            }
                            finally
                            {
                                if (dialog.IsVisible) dialog.Close();
                            }
                        };
                        var shortcutTask = win.SignInToGoogleAsync(new GoogleSignInRequest());
                        PumpUntil(() => shortcutTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(shortcutTask.GetAwaiter().GetResult());
                        Assert.True(sawSlide0Shortcut);
                    }

                    // Account tab buttons remain enabled (never greyed out) and no SignInBanner exists.
                    if (lang == "ja")
                    {
                        var page = win.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                        Assert.Null(FindByAutomationId<StackPanel>(page, "SignInBanner"));
                        Assert.True(FindByAutomationId<Button>(page, "AddGoogleAccount")!.IsEnabled);
                        var moreBtn = FindByAutomationId<Button>(page, "AccountMoreButton");
                        Assert.NotNull(moreBtn);
                        Assert.True(moreBtn!.IsEnabled);
                        var moreMenuItems = moreBtn.ContextMenu!.Items.OfType<MenuItem>().ToList();
                        Assert.True(moreMenuItems.Single(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) == "SignOutGoogle").IsEnabled);
                        Assert.True(moreMenuItems.Single(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) == "RemoveGoogleAccount").IsEnabled);
                        Assert.True(FindByAutomationId<Button>(page, "ReplaceGoogleClient")!.IsEnabled);
                    }
                }
                finally { win.Close(); }
            });
        }
    }

    [Fact]
    public async Task Account_page_has_no_sign_in_banner_groups_needs_reauth_under_signed_out_and_never_coexists_sign_in_and_sign_out()
    {
        var accountsFolder = Path.Combine(_root, "acc-cleanup");
        var clientFile = Path.Combine(_root, "client-cleanup.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-clean","client_secret":"s-clean","project_id":"proj-clean"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask
        };
        await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("active@example.com", "sub-active", "c-clean", "a1", "r1", 3600), CancellationToken.None);
        var reauthWithVault = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("reauth-vault@example.com", "sub-rv", "c-clean", "a2", "r2", 3600), CancellationToken.None)).Session;
        var reauthEmpty = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("reauth-empty@example.com", "sub-re", "c-clean", "a3", "r3", 3600), CancellationToken.None)).Session;
        reauthWithVault.Demote(NeedsReauthReason.ClientChanged);
        reauthEmpty.Demote(NeedsReauthReason.GrantRevoked);
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-cleanup.json");
        new AppSettings
        {
            Vaults =
            [
                new VaultProfile { Id = "v1", Name = "V1", EncryptedFolder = "googledrive:v1", AccountEmail = "reauth-vault@example.com", AccountSub = "sub-rv" },
                new VaultProfile { Id = "v2", Name = "V2", EncryptedFolder = "googledrive:v2", AccountEmail = "signedout@example.com" }
            ]
        }.Save();

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                var page = win.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                Assert.Null(FindByAutomationId<StackPanel>(page, "SignInBanner"));
                Assert.Null(FindByAutomationId<TextBlock>(page, "GoogleStatus"));

                var items = page.Children.OfType<FrameworkElement>().ToList();
                var signedInIdx = items.FindIndex(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SignedInAccountsTitle");
                var signedOutIdx = items.FindIndex(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SignedOutAccountsTitle");
                Assert.True(signedInIdx >= 0 && signedOutIdx > signedInIdx);

                int CardIndex(string email) => items.FindIndex(e =>
                    e is Border { Child: StackPanel p } && System.Windows.Automation.AutomationProperties.GetName(p) == email);
                StackPanel CardPanel(string email) => (StackPanel)((Border)items[CardIndex(email)]).Child;

                static List<string> MoreMenuIds(StackPanel panel)
                {
                    var more = AllLogical<Button>(panel)
                        .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AccountMoreButton");
                    return more.ContextMenu!.Items.OfType<MenuItem>()
                        .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                }

                // Active card is under "ログイン中のアカウント" and has top-right AccountMoreButton + OpenAccountVaults (no bottom SignOutGoogle button).
                var activeIdx = CardIndex("active@example.com");
                Assert.InRange(activeIdx, signedInIdx + 1, signedOutIdx - 1);
                var activePanel = CardPanel("active@example.com");
                var activeButtons = AllLogical<Button>(activePanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults"], activeButtons);
                Assert.Equal(["SignOutGoogle", "RemoveGoogleAccount"], MoreMenuIds(activePanel));

                // Both NeedsReauth cards are under "未ログインのアカウント" and NEVER have SignOutGoogle.
                var reauthVaultIdx = CardIndex("reauth-vault@example.com");
                var reauthEmptyIdx = CardIndex("reauth-empty@example.com");
                var signedOutCardIdx = CardIndex("signedout@example.com");
                Assert.True(reauthVaultIdx > signedOutIdx);
                Assert.True(reauthEmptyIdx > signedOutIdx);
                Assert.True(signedOutCardIdx > signedOutIdx);

                var rvPanel = CardPanel("reauth-vault@example.com");
                Assert.NotNull(FindByAutomationId<TextBlock>(rvPanel, "AccountNeedsReauthReason"));
                Assert.Contains(Loc.T("再ログインが必要"), Texts(rvPanel));
                var rvButtons = AllLogical<Button>(rvPanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults", "SignInGoogleAccount"], rvButtons);
                Assert.Equal(["RemoveGoogleAccount"], MoreMenuIds(rvPanel));

                var rePanel = CardPanel("reauth-empty@example.com");
                Assert.Contains(Loc.T("再ログインが必要"), Texts(rePanel));
                var reButtons = AllLogical<Button>(rePanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults", "SignInGoogleAccount"], reButtons);
                Assert.Equal(["RemoveGoogleAccount"], MoreMenuIds(rePanel));

                // Invariant across ALL cards on the Account page: SignInGoogleAccount and SignOutGoogle NEVER coexist.
                foreach (var card in AllLogical<StackPanel>(page)
                    .Where(p => System.Windows.Automation.AutomationProperties.GetAutomationId(p) is "GoogleAccountCard" or "SignedOutAccountCard"))
                {
                    var ids = AllLogical<Button>(card)
                        .Select(System.Windows.Automation.AutomationProperties.GetAutomationId)
                        .Concat(MoreMenuIds(card))
                        .ToHashSet();
                    Assert.False(ids.Contains("SignInGoogleAccount") && ids.Contains("SignOutGoogle"),
                        $"Card {System.Windows.Automation.AutomationProperties.GetName(card)} must never show both sign-in and sign-out.");
                }
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void SignedOutPrompt_offers_direct_google_sign_in_when_client_exists()
    {
        var accountsFolder = Path.Combine(_root, "signed-out-prompt-acc");
        var clientFile = Path.Combine(_root, "signed-out-prompt-client.json");
        var missingClientFile = Path.Combine(_root, "signed-out-prompt-missing.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-prompt","client_secret":"s-prompt","project_id":"proj-prompt"}}""");
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(accountsFolder, null);
        GoogleAccount.SignedInForTesting.Value = null;
        Loc.SetForTesting("ja");

        WindowPagesTests.OnSta(() =>
        {
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                GoogleAuth.ClientFileForTesting.Value = clientFile;
                Assert.True(GoogleAuth.HasClient);
                var vaultsWithKey = win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var btnWithKey = FindByAutomationId<Button>(vaultsWithKey, "OpenAccountSettings");
                Assert.NotNull(btnWithKey);
                Assert.Contains(Loc.T("Google にログイン"), Texts(btnWithKey!));

                GoogleAuth.ClientFileForTesting.Value = missingClientFile;
                Assert.False(GoogleAuth.HasClient);
                var vaultsWithoutKey = win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var btnWithoutKey = FindByAutomationId<Button>(vaultsWithoutKey, "OpenAccountSettings");
                Assert.NotNull(btnWithoutKey);
                Assert.Contains(Loc.T("アカウント設定を開く"), Texts(btnWithoutKey!));
            }
            finally { win.Close(); }
        });
    }

    // ---------------------------------------------------------------- Helpers

    internal sealed class TreeFakeFileSystem(
        string fsId,
        string displayName,
        Dictionary<string, List<VaultFsItem>> folders,
        Action<string>? onDeleted = null,
        Action<string, string>? onMoved = null) : IVaultFileSystem
    {
        public string FsId { get; } = fsId;
        public string DisplayName { get; } = displayName;
        public event Action<string>? Changed { add { } remove { } }

        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(folders.TryGetValue(folder, out var list) ? list.ToList() : []);

        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(folders.Values.SelectMany(l => l).FirstOrDefault(i => i.Path == path));

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            RemovePath(path);
            onDeleted?.Invoke(path);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
        {
            lock (folders)
                Assert.Equal(folders.Values.SelectMany(items => items).Single(item => item.Path == path).Version, expectedVersion);
            return DeleteAsync(path, cancellationToken);
        }

        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken cancellationToken = default)
        {
            if (folders.TryGetValue(path, out var children) && children.Count != 0) return false;
            await DeleteAsync(path, cancellationToken);
            return true;
        }

        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default)
        {
            onMoved?.Invoke(from, to);
            return Task.CompletedTask;
        }

        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private void RemovePath(string path)
        {
            lock (folders)
            {
                foreach (var list in folders.Values) list.RemoveAll(i => i.Path == path);
                folders.Remove(path);
            }
        }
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

    private static IEnumerable<T> AllLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in AllLogical<T>(child)) yield return inner;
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
