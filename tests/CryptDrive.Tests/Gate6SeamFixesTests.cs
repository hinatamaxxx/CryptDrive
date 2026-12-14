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

namespace CryptDrive.Tests;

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
        Assert.Contains("https://docs.google.com/forms/d/e/1FAIpQLSeTT4BV_3bkES-IW4QnDNuAr5V3JV8HmN9d4H6sA5xlv9XE7w/viewform?embedded=true", contactHtml);
        Assert.Contains("embedded-google-form", contactHtml);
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

    private sealed class GatedVaultFileSystem(
        string fsId,
        string displayName,
        List<VaultFsItem> items,
        Func<string, string?, Task>? onDelete = null,
        Func<string, string, Task>? onMove = null) : IVaultFileSystem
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
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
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
