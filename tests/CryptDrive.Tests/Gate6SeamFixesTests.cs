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
