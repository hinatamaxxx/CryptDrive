#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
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

namespace CryptDrive.Tests;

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
                Assert.Equal(["va"], window.TabVaultsForTesting);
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
