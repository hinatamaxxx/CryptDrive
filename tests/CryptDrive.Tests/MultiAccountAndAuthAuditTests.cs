#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// 案A (several Google accounts signed in at once) and the Google account audits (Fable 5.2 §3–§5.10, GPT-6.2 sol §2–§4):
/// one sealed record per account (migrated once from the single-slot google-token.bin, never written over while it cannot
/// be read, written durably before memory), one session and one DriveApi per account (its own bearer only), refreshes
/// shared and classified by Google's JSON error, the JSON key staged until a sign-in with it worked, targeted sign-in,
/// local sign-out of one account (its vaults only), lock epochs against a late unlock, the change feed's cursor kept per
/// account, the vaults of earlier versions bound by a three-valued look, and the pages of every account. Nothing here
/// talks to Google or reads this PC's sign-in: the files, the token endpoint and Drive are the tests' own.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class MultiAccountAndAuthAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "multi-account-" + Guid.NewGuid().ToString("N"));

    public MultiAccountAndAuthAuditTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "google-client.json");
        GoogleAuth.TokenFileForTesting.Value = Path.Combine(_root, "google-token.bin");
        WriteClient(GoogleAuth.ClientFileForTesting.Value, "client-1");
    }

    public void Dispose()
    {
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.TokenFileForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        VaultAccounts.ProbeForTesting = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static void WriteClient(string path, string id) =>
        File.WriteAllText(path, $$$"""{"installed":{"client_id":"{{{id}}}","client_secret":"secret-of-{{{id}}}","project_id":"test"}}""");

    private string Folder => Path.Combine(_root, "google-accounts");

    /// <summary>A registry of the test's own folder (the Drive check and the token endpoint never reach Google).</summary>
    private GoogleAccountRegistry Registry(HttpMessageHandler? handler = null, string? legacy = null) =>
        new(Folder, legacy, handler) { DriveCheckForTesting = (_, _) => Task.CompletedTask };

    private static GoogleSignInCandidate Candidate(string email, string? sub, string refresh = "refresh", string client = "client-1", string access = "access") =>
        new(email, sub, client, access, refresh, 3600);

    private static Task<(TokenReply, JsonNode?)> Granted(string access, string? refresh = null, string? idToken = null)
    {
        var reply = new JsonObject { ["access_token"] = access, ["expires_in"] = 3600 };
        if (refresh is not null) reply["refresh_token"] = refresh;
        if (idToken is not null) reply["id_token"] = idToken;
        return Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.Granted, reply));
    }

    private static string IdToken(string email, string sub)
    {
        var payload = Convert.ToBase64String(Encoding.UTF8.GetBytes($$"""{"email":"{{email}}","sub":"{{sub}}"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return $"header.{payload}.signature";
    }

    // ================================================================= the records

    /// <summary>
    /// The single-slot sign-in of earlier versions becomes a record of its own at the first start: the same grant (no
    /// sign-in again), the old file retired; read again, nothing more happens (once only, no duplicate account).
    /// </summary>
    [Fact]
    public async Task Legacy_sign_in_is_migrated_once_into_its_own_record_without_signing_in_again()
    {
        var legacy = Path.Combine(_root, "legacy-token.bin");
        var old = new GoogleAuth();
        old.SignInForTesting("me@example.com", "refresh-legacy", "client-1");
        GoogleAuth.TokenFileForTesting.Value = legacy;
        old.SaveForTesting();
        Assert.True(File.Exists(legacy));

        var registry = Registry(legacy: legacy);
        var session = Assert.Single(registry.Sessions);
        Assert.Equal("me@example.com", session.Email);
        Assert.True(session.IsActive);
        Assert.False(File.Exists(legacy));
        Assert.Single(Directory.GetFiles(Folder, "*.bin"));
        // (the grant goes on: the refresh uses the migrated token, with no browser)
        string? sent = null;
        registry.PostTokenForTesting = (form, _) => { sent = form["refresh_token"]; return Granted("access-1", idToken: IdToken("me@example.com", "sub-me")); };
        Assert.Equal("access-1", await session.AccessTokenAsync(CancellationToken.None));
        Assert.Equal("refresh-legacy", sent);
        // (its subject is filled in from the first ID token, durably)
        Assert.Equal("sub-me", session.Identity.Sub);
        Assert.Equal("sub-me", Assert.Single(Registry().Sessions).Identity.Sub);

        Assert.False(registry.Reload());
        Assert.Single(Directory.GetFiles(Folder, "*.bin"));
    }

    /// <summary>An unreadable single-slot sign-in is kept (never taken for "none") and said; it is read again later.</summary>
    [Fact]
    public void An_unreadable_legacy_sign_in_is_kept_and_read_again_later()
    {
        var legacy = Path.Combine(_root, "legacy-token.bin");
        File.WriteAllBytes(legacy, [1, 2, 3, 4]);
        var registry = Registry(legacy: legacy);
        Assert.Empty(registry.Sessions);
        Assert.True(registry.AnyUnread);
        Assert.True(File.Exists(legacy));
        Assert.Equal([1, 2, 3, 4], File.ReadAllBytes(legacy));
    }

    /// <summary>
    /// M-2 / E-1: a record that is there but cannot be read is an account waiting to be read, never "signed out"; adding
    /// another account never writes over it; once it can be read, it comes back by itself.
    /// </summary>
    [Fact]
    public async Task An_unreadable_record_is_never_written_over_and_comes_back_once_readable()
    {
        var first = Registry();
        var a = await first.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a", "refresh-a"), CancellationToken.None);
        var file = GoogleAccountStore.PathOf(Folder, a.Session.Key);
        var good = File.ReadAllBytes(file);
        File.WriteAllBytes(file, [9, 9, 9]);

        var registry = Registry();
        var unread = Assert.Single(registry.Sessions);
        Assert.Equal(GoogleAccountState.Unread, unread.State);
        Assert.True(registry.AnyUnread);
        await Assert.ThrowsAsync<GoogleRecordUnreadException>(() => unread.AccessTokenAsync(CancellationToken.None));
        Assert.Equal("ログイン情報を読み込めません（再試行中…）", new GoogleRecordUnreadException().Message);

        // Another account added meanwhile: the unreadable record stays byte for byte.
        await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("b@example.com", "sub-b", "refresh-b"), CancellationToken.None);
        Assert.Equal([9, 9, 9], File.ReadAllBytes(file));

        // Readable again: read again, it is the account it was.
        File.WriteAllBytes(file, good);
        Assert.True(registry.Reload());
        Assert.Equal(["a@example.com", "b@example.com"], registry.ActiveSessions.Select(session => session.Email));
        Assert.False(registry.AnyUnread);
    }

    /// <summary>E-2: a sign-in whose record cannot be written keeps nothing (memory unchanged) and says why.</summary>
    [Fact]
    public async Task A_record_that_cannot_be_written_changes_nothing_in_memory()
    {
        // (the records' folder is a file: nothing can be written there)
        File.WriteAllText(Folder, "not a folder");
        var registry = new GoogleAccountRegistry(Folder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        await Assert.ThrowsAnyAsync<IOException>(() => registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a"), CancellationToken.None));
        Assert.Empty(registry.Sessions);
        Assert.False(registry.ActiveSessions.Any());
    }

    // ================================================================= the sessions

    /// <summary>Sol P0-1: each account's requests carry its own bearer only, whichever account is used at the same time.</summary>
    [Fact]
    public async Task Two_accounts_each_send_only_their_own_bearer()
    {
        var seen = new List<(string Path, string? Bearer)>();
        var drive = new Recording(request =>
        {
            lock (seen) seen.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Parameter));
            return Json("""{"id":"x","name":"x","mimeType":"application/vnd.google-apps.folder"}""");
        });
        var registry = new GoogleAccountRegistry(null, null, drive);
        var a = registry.AddForTesting("a@example.com", "sub-a", accessToken: "bearer-a");
        var b = registry.AddForTesting("b@example.com", "sub-b", accessToken: "bearer-b");
        Assert.NotSame(a.Api, b.Api);
        await Task.WhenAll(a.Api.GetAsync("folder-a", CancellationToken.None), b.Api.GetAsync("folder-b", CancellationToken.None),
            a.Api.GetAsync("folder-a2", CancellationToken.None));
        Assert.All(seen.Where(request => request.Path.Contains("folder-a")), request => Assert.Equal("bearer-a", request.Bearer));
        Assert.All(seen.Where(request => request.Path.Contains("folder-b")), request => Assert.Equal("bearer-b", request.Bearer));
        Assert.Equal(3, seen.Count);
    }

    /// <summary>
    /// M-3: Google refusing one account's grant (invalid_grant) needs a sign-in again for that account only: its record is
    /// marked revoked (the token gone), and the other account goes on, its own record untouched.
    /// </summary>
    [Fact]
    public async Task Invalid_grant_of_one_account_leaves_the_other_signed_in()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a", "refresh-a"), CancellationToken.None)).Session;
        var b = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("b@example.com", "sub-b", "refresh-b"), CancellationToken.None)).Session;
        a.InvalidateAccessToken("access");
        b.InvalidateAccessToken("access");
        var bBefore = File.ReadAllBytes(GoogleAccountStore.PathOf(Folder, b.Key));
        registry.PostTokenForTesting = (form, _) => form["refresh_token"] == "refresh-a"
            ? Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.GrantRevoked, null))
            : Granted("access-b2");
        var changes = new List<GoogleAccountChange>();
        Action<GoogleAccountChange> listen = change => { lock (changes) changes.Add(change); };
        GoogleAccounts.Changed += listen;
        try
        {
            var refused = await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => a.AccessTokenAsync(CancellationToken.None));
            Assert.Equal(a.Key, refused.Account);
            Assert.Equal("access-b2", await b.AccessTokenAsync(CancellationToken.None));
        }
        finally { GoogleAccounts.Changed -= listen; }
        Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.GrantRevoked), (a.State, a.Reason));
        Assert.True(b.IsActive);
        Assert.Contains(changes, change => change.Key == a.Key && change.Kind == GoogleAccountChangeKind.NeedsReauth);
        Assert.DoesNotContain(changes, change => change.Key == b.Key && change.Kind == GoogleAccountChangeKind.NeedsReauth);
        Assert.Equal(bBefore, File.ReadAllBytes(GoogleAccountStore.PathOf(Folder, b.Key)));
        // (read again from the files: A needs a sign-in, B is signed in)
        var again = Registry();
        Assert.Equal(GoogleAccountState.NeedsReauth, again.Find(a.Key)!.State);
        Assert.True(again.Find(b.Key)!.IsActive);
    }

    /// <summary>
    /// Fable §5.4 / Sol P1-4: callers needing a token at once share one refresh (one request); a caller that gives up only
    /// stops waiting; a refresh that could not be decided (③) changes nothing and fails the next callers at once for a
    /// few seconds instead of asking again one after another.
    /// </summary>
    [Fact]
    public async Task A_refresh_is_shared_by_every_caller_and_an_undecided_one_changes_nothing()
    {
        var registry = new GoogleAccountRegistry(null, null) { ClientForTesting = () => ("client-1", "secret") };
        var session = registry.AddForTesting("a@example.com", "sub-a", clientId: "client-1", accessToken: null);
        var posts = 0;
        var answer = new TaskCompletionSource<(TokenReply, JsonNode?)>();
        registry.PostTokenForTesting = (_, _) => { Interlocked.Increment(ref posts); return answer.Task; };
        using var giveUp = new CancellationTokenSource();
        var waiting = Enumerable.Range(0, 8).Select(_ => session.AccessTokenAsync(CancellationToken.None)).ToList();
        var impatient = session.AccessTokenAsync(giveUp.Token);
        await giveUp.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => impatient);
        answer.SetResult((TokenReply.Granted, JsonNode.Parse("""{"access_token":"shared","expires_in":3600}""")));
        Assert.All(await Task.WhenAll(waiting), token => Assert.Equal("shared", token));
        Assert.Equal(1, posts);

        // ③: no answer (offline, 5xx, a timeout): the account stays signed in, and callers fail at once meanwhile.
        session.InvalidateAccessToken("shared");
        registry.PostTokenForTesting = (_, _) => { Interlocked.Increment(ref posts); return Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.Indeterminate, null)); };
        await Assert.ThrowsAsync<GoogleUnreachableException>(() => session.AccessTokenAsync(CancellationToken.None));
        await Assert.ThrowsAsync<GoogleUnreachableException>(() => session.AccessTokenAsync(CancellationToken.None));
        Assert.Equal(2, posts);
        Assert.True(session.IsActive);
    }

    /// <summary>E-3: a token given to another client than the one registered now is never sent: the account needs a sign-in again, known without asking.</summary>
    [Fact]
    public async Task A_token_of_another_client_is_never_sent()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a", client: "client-1"), CancellationToken.None)).Session;
        a.InvalidateAccessToken("access");
        var posts = 0;
        registry.PostTokenForTesting = (_, _) => { posts++; return Granted("never"); };
        WriteClient(GoogleAuth.ClientFile, "client-2");
        await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => a.AccessTokenAsync(CancellationToken.None));
        Assert.Equal(0, posts);
        Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.ClientChanged), (a.State, a.Reason));
        // (its record is kept as it is: the old key registered again, it works again)
        GoogleAuth.RegisterClient("client-1", "secret-of-client-1", "test");
        GoogleAccounts.ForTesting.Value = registry;
        registry.ClientRegistered();
        Assert.True(a.IsActive);
    }

    /// <summary>Sol P1-4: a replacement refresh token given with a refresh is kept durably (the old one may no longer work).</summary>
    [Fact]
    public async Task A_rotated_refresh_token_is_kept_durably()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a", "refresh-1"), CancellationToken.None)).Session;
        a.InvalidateAccessToken("access");
        registry.PostTokenForTesting = (_, _) => Granted("access-2", refresh: "refresh-2");
        Assert.Equal("access-2", await a.AccessTokenAsync(CancellationToken.None));
        var reread = Registry();
        string? sent = null;
        reread.PostTokenForTesting = (form, _) => { sent = form["refresh_token"]; return Granted("access-3"); };
        Assert.Equal("access-3", await reread.Find(a.Key)!.AccessTokenAsync(CancellationToken.None));
        Assert.Equal("refresh-2", sent);
        // (a blank one is none: the token kept goes on, Sol P1-1)
        a.InvalidateAccessToken("access-2");
        registry.PostTokenForTesting = (_, _) => Granted("access-4", refresh: "  ");
        Assert.Equal("access-4", await a.AccessTokenAsync(CancellationToken.None));
    }

    /// <summary>Fable §5.3: the token endpoint's answer is read from its JSON error, into four outcomes (never a substring).</summary>
    [Fact]
    public void Token_endpoint_answers_are_classified_by_their_json_error()
    {
        Assert.Equal(TokenReply.Granted, GoogleAuth.Classify(HttpStatusCode.OK, """{"access_token":"a","expires_in":3600}""").Kind);
        Assert.Equal(TokenReply.Indeterminate, GoogleAuth.Classify(HttpStatusCode.OK, """{"access_token":""}""").Kind);
        Assert.Equal(TokenReply.GrantRevoked, GoogleAuth.Classify(HttpStatusCode.BadRequest, """{"error":"invalid_grant","error_description":"Token has been expired or revoked."}""").Kind);
        Assert.Equal(TokenReply.ClientRejected, GoogleAuth.Classify(HttpStatusCode.Unauthorized, """{"error":"invalid_client"}""").Kind);
        Assert.Equal(TokenReply.ClientRejected, GoogleAuth.Classify(HttpStatusCode.Unauthorized, """{"error":"deleted_client"}""").Kind);
        Assert.Equal(TokenReply.ClientRejected, GoogleAuth.Classify(HttpStatusCode.BadRequest, """{"error":"unauthorized_client"}""").Kind);
        // (a description that merely mentions invalid_grant, a 5xx, a 429, an unreadable body: nothing known)
        Assert.Equal(TokenReply.Indeterminate, GoogleAuth.Classify(HttpStatusCode.BadRequest, """{"error":"invalid_request","error_description":"not invalid_grant"}""").Kind);
        Assert.Equal(TokenReply.Indeterminate, GoogleAuth.Classify(HttpStatusCode.InternalServerError, """{"error":"invalid_grant"}""").Kind);
        Assert.Equal(TokenReply.Indeterminate, GoogleAuth.Classify(HttpStatusCode.TooManyRequests, "").Kind);
        Assert.Equal(TokenReply.Indeterminate, GoogleAuth.Classify(HttpStatusCode.BadRequest, "<html>").Kind);
    }

    // ================================================================= signing in

    /// <summary>
    /// 判断 3: "ログインする…" of one account suggests it (login_hint) and keeps nothing when another is chosen in the
    /// browser, saying so in the spec's words; "Google アカウントを追加…" adds a new account, refreshes one signed in
    /// already in place (nothing revoked) and signs in again one that needed it.
    /// </summary>
    [Fact]
    public async Task A_targeted_sign_in_refuses_another_account_and_add_account_keeps_each_in_place()
    {
        var registry = Registry();
        var browser = new FakeBrowser();
        var reply = Reply("b@example.com", "sub-b");
        registry.FlowForTesting = () => browser.Host(() => reply);
        GoogleAccounts.ForTesting.Value = registry;
        string? hint = null;
        Task<(int Status, string Html)>? page = null;
        var wrong = await Assert.ThrowsAsync<GoogleWrongAccountException>(() => registry.SignInAsync(new GoogleSignInRequest(new GoogleAccountIdentity("sub-a", "a@example.com")), url =>
        {
            hint = Parameter(url, "login_hint");
            page = Task.Run(() => browser.GetAsync(Back(url, "code=c")));
        }, null, CancellationToken.None));
        Assert.Equal("a@example.com", hint);
        Assert.Equal("a@example.com ではなく b@example.com が選択されたため、ログインを完了しませんでした。b@example.com を追加する場合は「Google アカウントを追加…」を使ってください。", wrong.Message);
        Assert.Contains("ログインが完了しませんでした", (await page!).Html);
        Assert.Empty(registry.Sessions);
        Assert.False(Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.bin").Length > 0);

        // "Google アカウントを追加…": B is added (no login_hint).
        var added = await registry.SignInAsync(new GoogleSignInRequest(), url =>
        {
            hint = Parameter(url, "login_hint");
            page = Task.Run(() => browser.GetAsync(Back(url, "code=c")));
        }, null, CancellationToken.None);
        await page!;
        Assert.Null(hint);
        Assert.Equal(GoogleSignInOutcome.Added, added.Outcome);
        Assert.Equal("b@example.com を追加しました。", added.Message);

        // B again: refreshed in place (one account, the same key), nothing revoked anywhere (no revoke is ever posted).
        reply = Reply("b@example.com", "sub-b", refresh: "refresh-b2");
        var again = await registry.SignInAsync(new GoogleSignInRequest(), url => page = Task.Run(() => browser.GetAsync(Back(url, "code=c"))), null, CancellationToken.None);
        await page!;
        Assert.Equal(GoogleSignInOutcome.AlreadySignedIn, again.Outcome);
        Assert.Equal("b@example.com はすでにログイン済みです。", again.Message);
        Assert.Equal(added.Session.Key, Assert.Single(registry.Sessions).Key);
        Assert.Empty(browser.Revoked);

        // B needing a sign-in again (its grant refused), then signed in again through "追加…".
        added.Session.Demote(NeedsReauthReason.GrantRevoked);
        reply = Reply("b@example.com", "sub-b", refresh: "refresh-b3");
        var restored = await registry.SignInAsync(new GoogleSignInRequest(), url => page = Task.Run(() => browser.GetAsync(Back(url, "code=c"))), null, CancellationToken.None);
        await page!;
        Assert.Equal(GoogleSignInOutcome.Reauthenticated, restored.Outcome);
        Assert.Equal("b@example.com の再ログインが完了しました。", restored.Message);
        Assert.True(restored.Session.IsActive);
    }

    /// <summary>E-4: Google Drive's API not enabled in the user's project: the sign-in keeps nothing and says what to do.</summary>
    [Fact]
    public async Task A_project_without_the_drive_api_keeps_nothing()
    {
        var disabled = new Recording(_ => new HttpResponseMessage(HttpStatusCode.Forbidden)
        {
            Content = new StringContent("""{"error":{"code":403,"message":"Google Drive API has not been used in project 1 before or it is disabled.","errors":[{"reason":"accessNotConfigured"}]}}""")
        });
        var registry = new GoogleAccountRegistry(Folder, null, disabled);
        var error = await Assert.ThrowsAsync<GoogleDriveApiDisabledException>(() => registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a"), CancellationToken.None));
        Assert.Equal("Google Cloud プロジェクトで Google Drive API が有効になっていません。Google API 設定ガイドの手順に沿って有効化してください。", error.Message);
        Assert.Empty(registry.Sessions);
        Assert.False(Directory.Exists(Folder) && Directory.GetFiles(Folder, "*.bin").Length > 0);
    }

    /// <summary>
    /// E-5: another JSON key is staged beside the one registered: called off or failed, it goes and nothing changed; once a
    /// sign-in with it worked, it is registered in one step and the accounts of the old key need signing in again.
    /// </summary>
    [Fact]
    public async Task A_staged_json_key_is_dropped_on_failure_and_promoted_on_success()
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a", client: "client-1"), CancellationToken.None)).Session;
        var downloaded = Path.Combine(_root, "client_secret_new.json");
        WriteClient(downloaded, "client-2");

        Assert.Equal("client-2", GoogleAuth.StageClient(downloaded).Id);
        Assert.True(File.Exists(GoogleAuth.PendingClientFile));
        GoogleAuth.DiscardPendingClient();
        Assert.False(File.Exists(GoogleAuth.PendingClientFile));
        Assert.Equal("client-1", GoogleAuth.RegisteredClientId);
        Assert.True(a.IsActive);

        // Worked with the new key: registered; A (the old key's) needs a sign-in again, its record kept.
        GoogleAuth.StageClient(downloaded);
        Assert.Equal(("client-2", "secret-of-client-2"), GoogleAuth.ClientCredentials(pending: true));
        // (the staged key is promoted together with the grant of the sign-in made with it, inside its commit: post-audit §7)
        await registry.CommitSignInAsync(new GoogleSignInRequest(UsePendingClient: true), Candidate("b@example.com", "sub-b", client: "client-2") with
        {
            ClientFileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(GoogleAuth.PendingClientFile)))
        }, CancellationToken.None);
        Assert.Equal("client-2", GoogleAuth.RegisteredClientId);
        Assert.False(File.Exists(GoogleAuth.PendingClientFile));
        Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.ClientChanged), (a.State, a.Reason));
        Assert.True(registry.FindByEmail("b@example.com")!.IsActive);
        Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
    }

    // ================================================================= signing out, locking

    /// <summary>
    /// M-4 / 判断 1: signing out of A locks A's vaults only (another account's unlocked key stays in memory, unlike
    /// LockAll), deletes A's record only (B's stays), and A's vaults with automatic unlocking open again by themselves
    /// once A is signed in again, while a vault the user locked by hand stays locked (P1-6).
    /// </summary>
    [Fact]
    public async Task Signing_out_of_one_account_keeps_the_other_accounts_vault_keys_and_comes_back_on_sign_in()
    {
        var (aFolder, aKey) = LocalVault();
        var (handFolder, handKey) = LocalVault();
        var (bFolder, bKey) = LocalVault();
        var aVault = new VaultProfile { Name = "A", EncryptedFolder = aFolder, AccountEmail = "a@example.com" };
        var handLocked = new VaultProfile { Name = "A2", EncryptedFolder = handFolder, AccountEmail = "a@example.com" };
        var bVault = new VaultProfile { Name = "B", EncryptedFolder = bFolder, AccountEmail = "b@example.com" };
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var b = (await registry.CommitSignInAsync(new GoogleSignInRequest(), Candidate("b@example.com", "sub-b"), CancellationToken.None)).Session;
        try
        {
            NativeUnlock.Unlock(aVault, aKey, remember: true);
            NativeUnlock.Unlock(handLocked, handKey, remember: true);
            NativeUnlock.Unlock(bVault, bKey, remember: false);
            NativeUnlock.Lock(handLocked);

            Assert.True(registry.BeginSignOut(a));
            NativeUnlock.SuspendForAccount([aVault, handLocked]);
            registry.CompleteSignOut(a);
            Assert.False(NativeUnlock.HasKeyInMemory(aVault));
            Assert.False(NativeUnlock.IsUnlocked(aVault));
            Assert.True(NativeUnlock.IsAccountHeld(aVault));
            Assert.True(NativeUnlock.HasKeyInMemory(bVault), "signing out of A took B's key out of memory");
            Assert.False(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
            Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, b.Key)));
            Assert.Equal(GoogleAccountState.Removed, a.State);
            Assert.True(b.IsActive);

            // A signed in again: its vault with automatic unlocking opens by itself; the one locked by hand stays locked.
            NativeUnlock.ReleaseAccountHold([aVault, handLocked]);
            Assert.True(NativeUnlock.IsUnlocked(aVault));
            Assert.False(NativeUnlock.IsUnlocked(handLocked));
            Assert.True(NativeUnlock.IsLockedThisSession(handLocked));

            // LockMany is per vault, unlike LockAll which locks every key in memory.
            NativeUnlock.LockMany([aVault]);
            Assert.True(NativeUnlock.HasKeyInMemory(bVault));
        }
        finally
        {
            NativeUnlock.Forget(aVault);
            NativeUnlock.Forget(handLocked);
            NativeUnlock.Forget(bVault);
        }
    }

    /// <summary>E-18: an unlock whose password was checked while the vault was locked meanwhile never keeps its key afterwards.</summary>
    [Fact]
    public void A_lock_during_an_unlock_wins()
    {
        var (folder, key) = LocalVault();
        var vault = new VaultProfile { Name = "Racing", EncryptedFolder = folder };
        try
        {
            var started = NativeUnlock.Epoch(vault.Id);
            // (the password is being checked: the vault is locked, or its account signed out, meanwhile)
            NativeUnlock.LockMany([vault]);
            Assert.False(NativeUnlock.Unlock(vault, key, remember: true, started));
            Assert.False(NativeUnlock.HasKeyInMemory(vault));
            Assert.False(VaultKeys.IsRemembered(vault.Id));
            started = NativeUnlock.Epoch(vault.Id);
            NativeUnlock.SuspendForAccount([vault]);
            Assert.False(NativeUnlock.Unlock(vault, key, remember: false, started));
            Assert.False(NativeUnlock.HasKeyInMemory(vault));
            // (nothing in between: it unlocks)
            Assert.True(NativeUnlock.Unlock(vault, key, remember: false, NativeUnlock.Epoch(vault.Id)));
            Assert.True(NativeUnlock.HasKeyInMemory(vault));
        }
        finally { NativeUnlock.Forget(vault); }
    }

    // ================================================================= storages and the change feed

    /// <summary>
    /// Fable §5.4 / M-7: a vault's storage is opened with its own account's sign-in only (its own DriveApi, its feed's cursor
    /// for that account); a signed-out account's vault and an earlier version's vault whose account is not known yet are
    /// never opened with another account's sign-in.
    /// </summary>
    [Fact]
    public void Storages_open_with_their_own_accounts_sign_in_only()
    {
        var registry = new GoogleAccountRegistry(null, null);
        var a = registry.AddForTesting("a@example.com", "sub-a");
        registry.AddForTesting("c@example.com", "sub-c");
        GoogleAccounts.ForTesting.Value = registry;
        var id = Guid.NewGuid().ToString("N");
        var mine = new VaultProfile { Name = "A", EncryptedFolder = "googledrive:a-" + id, AccountEmail = "A@Example.com " };
        var signedOut = new VaultProfile { Name = "B", EncryptedFolder = "googledrive:b-" + id, AccountEmail = "b@example.com" };
        var legacy = new VaultProfile { Name = "Old", EncryptedFolder = "googledrive:old-" + id };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [mine, signedOut, legacy] }.Save();
        try
        {
            var storage = Assert.IsType<DriveVaultStorage>(VaultStorage.Open(mine.EncryptedFolder));
            Assert.Equal(a.Identity.CursorId, storage.CursorAccount);
            var refused = Assert.Throws<GoogleSignInRequiredException>(() => VaultStorage.Open(signedOut.EncryptedFolder));
            Assert.Equal("b@example.com", refused.Email);
            Assert.Throws<VaultAccountUnresolvedException>(() => VaultStorage.Open(legacy.EncryptedFolder));
            Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(mine));
            Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(signedOut));
            Assert.IsType<VaultAccount.Unresolved>(VaultAccounts.Resolve(legacy));
            Assert.True(GoogleAccount.IsVaultAccountSignedIn(mine));
            Assert.False(GoogleAccount.IsVaultAccountSignedIn(signedOut));
            // (one account only on this PC: an earlier version's vault is that account's, as before)
            var single = new GoogleAccountRegistry(null, null);
            single.AddForTesting("a@example.com", "sub-a");
            GoogleAccounts.ForTesting.Value = single;
            Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(legacy));
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    /// <summary>
    /// Fable §5.5: a vault that recorded no account is recorded as the account whose Drive a look found its folder in,
    /// three-valued: seen by one account with every other one answering 404, it is that one's; any account not answering
    /// (③) records nothing; seen by several, the one that owns it.
    /// </summary>
    [Fact]
    public async Task A_vault_of_an_earlier_version_is_bound_by_a_three_valued_look()
    {
        var registry = new GoogleAccountRegistry(null, null);
        var a = registry.AddForTesting("a@example.com", "sub-a");
        var b = registry.AddForTesting("b@example.com", "sub-b");
        GoogleAccounts.ForTesting.Value = registry;
        var id = Guid.NewGuid().ToString("N");
        var legacy = new VaultProfile { Name = "Old", EncryptedFolder = "googledrive:old-" + id };
        var shared = new VaultProfile { Name = "Shared", EncryptedFolder = "googledrive:shared-" + id };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-probe.json");
        new AppSettings { Vaults = [legacy, shared] }.Save();
        try
        {
            // B does not answer: nothing is recorded.
            VaultAccounts.ProbeForTesting = (session, folder, _) => session == b ? throw new IOException("offline")
                : Task.FromResult((folder.StartsWith("old-", StringComparison.Ordinal), (bool?)true));
            Assert.Empty(await VaultAccounts.ProbeLegacyAsync(AppSettings.Load().Vaults, CancellationToken.None, force: true));
            Assert.Equal("", AppSettings.Load().Vaults[0].AccountEmail);
            Assert.IsType<VaultAccount.Unresolved>(VaultAccounts.Resolve(legacy));

            // B answers 404 for "old", both see "shared" (A owns it).
            VaultAccounts.ProbeForTesting = (session, folder, _) => Task.FromResult(folder.StartsWith("old-", StringComparison.Ordinal)
                ? (session == a, (bool?)true)
                : (true, (bool?)(session == a)));
            var recorded = await VaultAccounts.ProbeLegacyAsync(AppSettings.Load().Vaults, CancellationToken.None, force: true);
            Assert.Equal(2, recorded.Count);
            var vaults = AppSettings.Load().Vaults;
            Assert.All(vaults, vault => Assert.Equal(("a@example.com", "sub-a"), (vault.AccountEmail, vault.AccountSub)));
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    /// <summary>
    /// E-8 / M-8: where the change feed was read up to is kept for an account and a folder together; a cursor kept for
    /// another account is never sent with this one's sign-in (the feed starts over, every folder looked at once); the
    /// cursor earlier versions kept for the folder alone is taken over only for the account the vault recorded.
    /// </summary>
    [Fact]
    public async Task A_change_feed_cursor_is_kept_per_account_and_never_read_with_another()
    {
        var drive = new MemoryDrive();
        var a = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, null, "sub:a");
        var b = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, null, "sub:b");
        Assert.NotEqual(a.PageTokenFile, b.PageTokenFile);
        Assert.NotEqual(DriveVaultStorage.DefaultPageTokenFile(MemoryDrive.RootId), a.PageTokenFile);

        var file = Path.Combine(_root, "cursor-" + Guid.NewGuid().ToString("N") + ".txt");
        var first = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, null, "sub:a") { PageTokenFile = file };
        Assert.Null(await first.ChangedFoldersAsync(CancellationToken.None));
        Assert.StartsWith("sub:a\n", File.ReadAllText(file));
        // (the same account, again: its cursor is read, nothing starts over)
        Assert.NotNull(await new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, null, "sub:a") { PageTokenFile = file }.ChangedFoldersAsync(CancellationToken.None));
        // Another account given the same file: the cursor is not its own; it starts over and keeps its own.
        var other = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, null, "sub:b") { PageTokenFile = file };
        Assert.Null(await other.ChangedFoldersAsync(CancellationToken.None));
        Assert.StartsWith("sub:b\n", File.ReadAllText(file));

        // The folder-alone cursor of earlier versions: taken over only when trusted.
        var rootId = "legacy-" + Guid.NewGuid().ToString("N");
        var rootOnly = DriveVaultStorage.DefaultPageTokenFile(rootId);
        Directory.CreateDirectory(Path.GetDirectoryName(rootOnly)!);
        File.WriteAllText(rootOnly, "0");
        try
        {
            var untrusted = new DriveVaultStorage(drive.Api(), rootId, null, "sub:x-" + rootId, trustRootOnlyCursor: false);
            var trusted = new DriveVaultStorage(drive.Api(), rootId, null, "sub:y-" + rootId, trustRootOnlyCursor: true);
            try
            {
                Assert.Null(await untrusted.ChangedFoldersAsync(CancellationToken.None));
                Assert.NotNull(await trusted.ChangedFoldersAsync(CancellationToken.None));
            }
            finally
            {
                File.Delete(untrusted.PageTokenFile);
                File.Delete(trusted.PageTokenFile);
            }
        }
        finally { File.Delete(rootOnly); }
    }

    // ================================================================= the pages

    /// <summary>
    /// 案A's pages: "アカウント" has a card per signed-in account (one with no vault too, "0 個"), the signed-out account
    /// with a vault on the list under "未ログインのアカウント" ("1 個（ログインすると利用できます）", "ログインする…"), and
    /// one "Google API 接続（全アカウント共通）"; "保管庫" has a group per signed-in account (the empty one with "このアカウント
    /// にはまだ保管庫がありません"), then the signed-out account's group "（未ログイン）" with "ログインする…" beside its fold,
    /// its vault saying whom to sign in to; the account boxes list every account, with a line saying whose Drive is used.
    /// </summary>
    [Fact]
    public void Every_signed_in_account_has_a_group_and_a_card_and_a_signed_out_accounts_vaults_wait_for_it()
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "multi-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var mine = new VaultProfile { Name = "Mine", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/Mine", AccountEmail = "a@example.com", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Mine") };
        var waiting = new VaultProfile { Name = "Theirs", EncryptedFolder = "googledrive:theirs-" + Guid.NewGuid().ToString("N"), DrivePath = "/My Drive/CryptDrive/Theirs", AccountEmail = "c@example.com", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Theirs") };
        var settings = Path.Combine(_root, "settings-pages.json");
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            AppSettings.PathForTesting.Value = settings;
            new AppSettings { Vaults = [mine, waiting] }.Save();
            var registry = new GoogleAccountRegistry(null, null);
            registry.AddForTesting("a@example.com", "sub-a");
            var empty = registry.AddForTesting("b@example.com", "sub-b");
            GoogleAccounts.ForTesting.Value = registry;
            DriveSpace.SetForTesting((2L << 40, 200L << 30));
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            try
            {
                var account = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                var cards = All<StackPanel>(account).Where(panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "GoogleAccountCard").ToList();
                Assert.Equal(["a@example.com", "b@example.com"], cards.Select(card => System.Windows.Automation.AutomationProperties.GetName(card)));
                Assert.All(cards, card => Assert.Single(All<ProgressBar>(card)));
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults"], All<Button>(cards[1]).Select(System.Windows.Automation.AutomationProperties.GetAutomationId));
                var cardMore = ById<Button>(cards[1], "AccountMoreButton");
                Assert.Equal(["ログアウト…", "アカウントを削除…"], cardMore.ContextMenu!.Items.OfType<MenuItem>().Select(item => (string)item.Header));
                Assert.StartsWith("0 個", Text(ById<TextBlock>(cards[1], "AccountVaultCount")));
                var signedOut = ById<StackPanel>(account, "SignedOutAccountCard");
                Assert.Equal("c@example.com", System.Windows.Automation.AutomationProperties.GetName(signedOut));
                Assert.Equal("1 個（ログインすると利用できます）", ById<TextBlock>(signedOut, "AccountVaultCount").Text);
                Assert.Contains(All<TextBlock>(signedOut), block => block.Text == "未ログイン");
                Assert.Equal(["AccountMoreButton", "SignInGoogleAccount"], All<Button>(signedOut).Select(System.Windows.Automation.AutomationProperties.GetAutomationId));
                Assert.Equal("ログインする…", Words(ById<Button>(signedOut, "SignInGoogleAccount")));
                var texts = All<TextBlock>(account).Select(block => block.Text).ToList();
                Assert.Contains("ログイン中のアカウント", texts);
                Assert.Contains("未ログインのアカウント", texts);
                Assert.Single(texts, text => text == "Google API 接続（全アカウント共通）");
                Assert.Equal("Google アカウントを追加…", Words(ById<Button>(account, "AddGoogleAccount")));

                var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var groups = All<Border>(vaults).Where(border => border.Tag is string key && key.StartsWith("gdrive:", StringComparison.Ordinal)).ToList();
                Assert.Equal(["gdrive:a@example.com", "gdrive:b@example.com", "gdrive:c@example.com"], groups.Select(group => (string)group.Tag));
                Assert.Contains(All<Border>(groups[0]), card => card.Tag is string id && id == mine.Id);
                var emptyCard = ById<StackPanel>(groups[1], "EmptyAccountCard");
                Assert.Contains(All<TextBlock>(emptyCard), block => block.Text == "このアカウントにはまだ保管庫がありません");
                Assert.Equal(["既存の保管庫を取り込み", "保管庫を新規作成"], All<Button>(emptyCard).Select(Words));
                var emptyActions = Assert.IsType<StackPanel>(ById<Button>(emptyCard, "EmptyAccountImportVault").Parent);
                Assert.Equal(HorizontalAlignment.Right, emptyActions.HorizontalAlignment);
                Assert.DoesNotContain(All<TextBlock>(vaults), block => block.Text == "クラウド アカウントにログインしていません");
                Assert.Contains(All<TextBlock>(groups[2]), block => block.Text == "Google ドライブ · c@example.com（未ログイン）");
                Assert.Contains(All<TextBlock>(groups[2]), block => block.Text == "c@example.com にログインしていません（ログインすると利用できます）");
                // ("ログインする…" beside the fold, never inside the toggle: pressing it never folds the group)
                var signIn = ById<Button>(groups[2], "GroupSignIn");
                var toggle = All<ToggleButton>(groups[2]).Single(item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "AccountGroupToggle");
                Assert.DoesNotContain(signIn, All<Button>(toggle));
                Assert.Equal("ログインする…", Words(signIn));
                var unlock = All<Button>(groups[2]).Single(button => Words(button) == "解錠する");
                Assert.False(unlock.IsEnabled);
                Assert.Equal("c@example.com にログインすると使えます", unlock.ToolTip);

                // The account boxes: every account signed in, then "別の Google アカウントを追加・管理…"; whose Drive is said.
                var create = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                var box = All<ComboBox>(create).Single(item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "CloudAccount");
                Assert.Equal(["Google ドライブ · a@example.com", "Google ドライブ · b@example.com", "別の Google アカウントを追加・管理…"], box.Items.Cast<object>().Select(item => item.ToString()));
                Assert.Contains(All<TextBlock>(create), block => block.Text == "選択した Google アカウントの Google ドライブに保管庫を作成します。");
                // (from the empty account's group, its account is chosen on the page it opens)
                ById<Button>(ById<StackPanel>(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth), "EmptyAccountCard"), "EmptyAccountCreateVault").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                var chosen = All<ComboBox>(window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth)).Single(item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "CloudAccount");
                Assert.Equal("Google ドライブ · b@example.com", chosen.SelectedItem?.ToString());
                var import = window.BuildPageForTesting(CryptDriveWindow.Page.AddVault, CryptDriveWindow.DefaultWidth);
                Assert.Single(All<ComboBox>(import), item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == "CloudAccount");
                Assert.Contains(All<TextBlock>(import), block => block.Text == "対象のアカウント");
                Assert.Contains(All<TextBlock>(import), block => block.Text == "選択した Google アカウントの Google ドライブを対象に、保管庫の取り込み・移行を行います。");
                Assert.DoesNotContain(All<TextBlock>(import), block => block.Text == "移行先のアカウント");
            }
            finally
            {
                DriveSpace.SetForTesting(null);
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    // ================================================================= post-audit hardening (sol62 §1–§8)

    private static readonly TimeSpan BarrierTimeout = TimeSpan.FromSeconds(10);

    private static TaskCompletionSource Barrier() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>A Drive whose answers are the test's own asynchronous code (barriers in between).</summary>
    private sealed class AsyncDrive(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) => answer(request, token);
    }

    private static VaultProfile GoogleVault(string name, string email, string sub) => new()
    {
        Name = name,
        EncryptedFolder = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N")),
        AccountEmail = email,
        AccountSub = sub,
        ExplorerSync = true,
        SyncFolder = Path.Combine(TestIsolation.Root, "sync-" + Guid.NewGuid().ToString("N"))
    };

    private string LegacyFile(string email, string refresh, string client = "client-1")
    {
        var legacy = Path.Combine(_root, "legacy-token.bin");
        DurableFile.Write(legacy, Encoding.UTF8.GetBytes($$"""{"email":"{{email}}","refresh_token":"{{refresh}}","client_id":"{{client}}"}"""), GoogleAuth.LegacyEntropy);
        return legacy;
    }

    // ---- §1 P0-1a: one principal per key and per Drive API

    /// <summary>
    /// A migrated sign-in whose subject was not known proves it with its own grant: a browser sign-in of another subject
    /// at the same address never takes its key or its API, a relogin of its own key with another subject is refused, and
    /// its own subject signs in again in place even under a new address.
    /// </summary>
    [Fact]
    public async Task Verified_sign_in_preserves_each_migrated_principal()
    {
        const string email = "former@example.com";
        var legacy = LegacyFile(email, "original");
        var registry = Registry(legacy: legacy);
        var original = Assert.Single(registry.Sessions);
        var profile = GoogleVault("Original", email, "sub-original");
        Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(profile, registry.Sessions));
        Assert.False(original.Identity.Is(new("sub-new", email)));

        registry.PostTokenForTesting = (form, _) =>
        {
            Assert.Equal("original", form["refresh_token"]);
            return Granted("original-access", idToken: IdToken(email, "sub-original"));
        };
        await Assert.ThrowsAsync<GoogleWrongAccountException>(() => registry.CommitSignInAsync(
            new GoogleSignInRequest(original.Identity, ExpectedKey: original.Key), Candidate(email, "sub-new"), CancellationToken.None));

        var added = await registry.CommitSignInAsync(new(), Candidate(email, "sub-new"), CancellationToken.None);
        Assert.NotEqual(original.Key, added.Session.Key);
        Assert.NotSame(original.Api, added.Session.Api);
        Assert.Equal("sub-original", original.Identity.Sub);
        Assert.Same(original, Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(profile, registry.Sessions)).Session);
        Assert.Equal("original-access", original.AccessTokenForTesting);
        Assert.Equal("original", GoogleAccountStore.Read(Folder, original.Key).Record!.RefreshToken);

        var again = await registry.CommitSignInAsync(new(original.Identity, ExpectedKey: original.Key),
            Candidate("renamed@example.com", "sub-original", "replacement"), CancellationToken.None);
        Assert.Same(original, again.Session);
        Assert.Equal(2, Registry(legacy: legacy).Sessions.Count);
    }

    /// <summary>A migrated grant whose refresh gives no ID token stays unproven: its key is refused to another subject, which gets its own.</summary>
    [Fact]
    public async Task An_unproven_migrated_key_is_never_given_to_a_verified_subject()
    {
        const string email = "former@example.com";
        var registry = Registry(legacy: LegacyFile(email, "original"));
        var original = Assert.Single(registry.Sessions);
        registry.PostTokenForTesting = (_, _) => Granted("original-access");
        await Assert.ThrowsAsync<GoogleWrongAccountException>(() => registry.CommitSignInAsync(
            new GoogleSignInRequest(original.Identity, ExpectedKey: original.Key), Candidate(email, "sub-new"), CancellationToken.None));
        var added = await registry.CommitSignInAsync(new(), Candidate(email, "sub-new"), CancellationToken.None);
        Assert.NotEqual(original.Key, added.Session.Key);
        Assert.Null(original.Identity.Sub);
        Assert.Null(GoogleAccountStore.Read(Folder, original.Key).Record!.Sub);
        Assert.Equal("original", GoogleAccountStore.Read(Folder, original.Key).Record!.RefreshToken);
    }

    /// <summary>
    /// The owner's pre-v1.0 vaults (owner's compatibility adjustment): a profile that recorded an address only binds to
    /// the account of that address signed in anew (its subject proven by Google), only while exactly one account has it;
    /// a profile bound to a subject is that subject's only.
    /// </summary>
    [Fact]
    public async Task An_email_only_vault_of_an_earlier_version_binds_to_its_address_signed_in_again()
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var legacyProfile = GoogleVault("Pre-v1", "owner@example.com", "");
        Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(legacyProfile, registry.Sessions));
        // "ログインする…" of the signed-out group: the address only is asked for; the sign-in is kept under its proven subject.
        var signedIn = await registry.CommitSignInAsync(new GoogleSignInRequest(VaultAccounts.Recorded(legacyProfile)), Candidate("Owner@Example.com", "sub-owner"), CancellationToken.None);
        Assert.Equal(GoogleSignInOutcome.SignedIn, signedIn.Outcome);
        Assert.Same(signedIn.Session, Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(legacyProfile, registry.Sessions)).Session);
        // (another address chosen for it: refused, nothing kept)
        await Assert.ThrowsAsync<GoogleWrongAccountException>(() => registry.CommitSignInAsync(
            new GoogleSignInRequest(VaultAccounts.Recorded(legacyProfile)), Candidate("other@example.com", "sub-other"), CancellationToken.None));
        // Once its subject is recorded, the vault is pinned to it: a recycled address of another subject is not its account.
        var pinned = legacyProfile with { AccountSub = "sub-owner" };
        Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(pinned, registry.Sessions));
        Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(pinned with { AccountSub = "sub-recycled" }, registry.Sessions));
        // Two accounts of one address: an address-only vault is not guessed between.
        await registry.CommitSignInAsync(new(), Candidate("owner@example.com", "sub-recycled", "refresh-2"), CancellationToken.None);
        Assert.IsType<VaultAccount.SignedOut>(VaultAccounts.Resolve(legacyProfile, registry.Sessions));
        Assert.Null(registry.FindByEmail("owner@example.com"));
    }

    /// <summary>A Drive operation keeps the admission it began with: a sign-in again meanwhile ends it, with no second request and no page or retry under the new sign-in.</summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task A_Drive_operation_keeps_its_admission_across_pages_and_token_retry(bool unauthorized, bool changes)
    {
        var requested = Barrier();
        var respond = Barrier();
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string?>();
        var handler = new AsyncDrive(async (request, _) =>
        {
            seen.Enqueue(request.Headers.Authorization?.Parameter);
            if (!requested.TrySetResult()) throw new InvalidOperationException("A stale operation made a second request.");
            await respond.Task; // Deliberately allow a late mock reply after cancellation.
            return unauthorized
                ? new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent("{}") }
                : Json(changes ? """{"changes":[],"nextPageToken":"next"}""" : """{"files":[],"nextPageToken":"next"}""");
        });
        var registry = Registry(handler);
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", access: "first"), CancellationToken.None)).Session;
        Task operation = changes ? a.Api.ChangesAsync("start", CancellationToken.None) : a.Api.ListAsync("folder", CancellationToken.None);
        try
        {
            await requested.Task.WaitAsync(BarrierTimeout);
            Assert.True(a.Demote(NeedsReauthReason.GrantRevoked));
            await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "new", access: "second"), CancellationToken.None);
        }
        finally { respond.TrySetResult(); }
        await Assert.ThrowsAsync<GoogleSessionChangedException>(() => operation.WaitAsync(BarrierTimeout));
        Assert.Equal("first", Assert.Single(seen));
        Assert.Equal("second", a.AccessTokenForTesting);
    }

    /// <summary>A resumable upload whose sign-in changed sends nothing more: not its chunk, not a status query, not even the cleanup.</summary>
    [Fact]
    public async Task A_resumable_upload_stops_sending_once_its_sign_in_changed()
    {
        var methods = new System.Collections.Concurrent.ConcurrentQueue<string>();
        var handler = new AsyncDrive((request, _) =>
        {
            methods.Enqueue(request.Method.Method);
            var started = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{}") };
            started.Headers.Location = new Uri("https://upload.example.com/session-1");
            return Task.FromResult(started);
        });
        var registry = Registry(handler);
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var writing = Barrier();
        var resume = Barrier();
        var upload = a.Api.UploadAsync("parent", "big.c9r", DriveApi.SmallUpload + 1L, null, async stream =>
        {
            writing.SetResult();
            await resume.Task;
            await stream.WriteAsync(new byte[1]);
        }, CancellationToken.None);
        try
        {
            await writing.Task.WaitAsync(BarrierTimeout);
            Assert.True(registry.BeginSignOut(a));
        }
        finally { resume.TrySetResult(); }
        await Assert.ThrowsAsync<GoogleSessionChangedException>(() => upload.WaitAsync(BarrierTimeout));
        Assert.Equal("POST", Assert.Single(methods));
    }

    // ---- §2 P0-1b: the saved profile owns the physical root

    [Fact]
    public void Saved_account_owns_a_shared_root_discovered_by_another_account()
    {
        var registry = new GoogleAccountRegistry(null, null);
        var a = registry.AddForTesting("a@example.com", "sub-a");
        var b = registry.AddForTesting("b@example.com", "sub-b");
        GoogleAccounts.ForTesting.Value = registry;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "shared-settings.json");
        var saved = GoogleVault("Saved", a.Email, "sub-a");
        var discovered = saved with { Id = Guid.NewGuid().ToString("N"), Name = "Discovered", AccountEmail = b.Email, AccountSub = "sub-b" };
        try
        {
            Assert.Equal(b.Identity.CursorId, Assert.IsType<DriveVaultStorage>(VaultStorage.Open(discovered.EncryptedFolder, b)).CursorAccount);
            AppSettings.Update(s => CryptDriveWindow.AddNewProfile(s, saved), required: true);
            Assert.Throws<IOException>(() => AppSettings.Update(s => CryptDriveWindow.AddNewProfile(s, discovered), required: true));
            // (the same Drive folder written another way is the same physical root)
            Assert.Throws<IOException>(() => AppSettings.Update(s => CryptDriveWindow.AddNewProfile(s, discovered with
            {
                EncryptedFolder = VaultStorage.GoogleDrivePrefix + "acct:" + VaultStorage.GoogleDriveFolderId(saved.EncryptedFolder)
            }), required: true));
            Assert.Equal(saved.Id, Assert.Single(AppSettings.Load().Vaults).Id);
            Assert.Throws<VaultAccountUnresolvedException>(() => VaultStorage.Open(discovered.EncryptedFolder, b));
            var storage = Assert.IsType<DriveVaultStorage>(VaultStorage.Open(saved.EncryptedFolder));
            Assert.Equal(a.Identity.CursorId, storage.CursorAccount);
            Assert.Same(storage, VaultStorage.Open(saved.EncryptedFolder, a));
        }
        finally
        {
            VaultStorage.Evict(a.Key);
            VaultStorage.Evict(b.Key);
            AppSettings.PathForTesting.Value = null;
        }
    }

    // ---- §3 P0-2a: a sign-out settles the affected bridge before the grant goes

    [Fact]
    public async Task Signing_out_joins_start_disconnect_and_workers_before_deleting_the_grant()
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var b = (await registry.CommitSignInAsync(new(), Candidate("b@example.com", "sub-b"), CancellationToken.None)).Session;
        var av = GoogleVault("A", a.Email, "sub-a");
        var bv = GoogleVault("B", b.Email, "sub-b");
        var admitted = a.CaptureAdmission();
        var starting = Barrier();
        var resumeStart = Barrier();
        var firstDisconnectFailed = Barrier();
        var permitRetry = Barrier();
        var draining = Barrier();
        var workersDone = Barrier();
        using var stopping = new CancellationTokenSource();
        var publishedA = false;
        var disconnectedA = false;
        var attempts = 0;
        var bridgeA = Task.Run(async () =>
        {
            TrayApplication.StartBridgeIfCurrent(a, admitted, stopping.Token,
                () => TrayApplication.WantsBridge(av), () =>
                {
                    starting.SetResult();
                    resumeStart.Task.GetAwaiter().GetResult();
                }, () => publishedA = true);
            await CloudFilesProvider.DisconnectAndDrainAsync(
                () => disconnectedA = ++attempts == 2,
                () => { firstDisconnectFailed.SetResult(); return permitRetry.Task; },
                () => { draining.SetResult(); return workersDone.Task; });
        });
        Task? signOut = null;
        try
        {
            await starting.Task.WaitAsync(BarrierTimeout);
            Assert.True(TrayApplication.WantsBridge(bv));
            signOut = CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [av], () =>
            {
                Assert.Equal(GoogleAccountState.SigningOut, a.State);
                Assert.False(TrayApplication.WantsBridge(av));
                Assert.True(TrayApplication.WantsBridge(bv));
                stopping.Cancel();
                return bridgeA;
            });
            Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
            resumeStart.SetResult();
            await firstDisconnectFailed.Task.WaitAsync(BarrierTimeout);
            Assert.False(disconnectedA);
            Assert.False(publishedA);
            Assert.False(signOut.IsCompleted);
            permitRetry.SetResult();
            await draining.Task.WaitAsync(BarrierTimeout);
            Assert.True(disconnectedA);
            Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
            Assert.True(b.IsActive);
            workersDone.SetResult();
            await signOut.WaitAsync(BarrierTimeout);
            Assert.False(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
            Assert.Equal(b.Key, Assert.Single(Registry().Sessions).Key);
            Assert.True(TrayApplication.WantsBridge(bv));
        }
        finally
        {
            resumeStart.TrySetResult();
            permitRetry.TrySetResult();
            workersDone.TrySetResult();
            await bridgeA.WaitAsync(BarrierTimeout);
            if (signOut is not null) await signOut.WaitAsync(BarrierTimeout);
        }
    }

    /// <summary>A settlement that fails keeps the account signing out with its grant; tried again, it completes without beginning twice.</summary>
    [Fact]
    public async Task A_failed_settlement_keeps_the_grant_and_can_be_tried_again()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        await Assert.ThrowsAsync<BridgeTeardownException>(() => CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [],
            () => Task.FromException(new BridgeTeardownException("not disconnected"))));
        Assert.Equal(GoogleAccountState.SigningOut, a.State);
        Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
        await CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [], () => Task.CompletedTask);
        Assert.Equal(GoogleAccountState.Removed, a.State);
        Assert.False(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
    }

    // ---- §4 P0-2b: the key and the remembered credential share the unlock's fence

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task An_unlock_that_loses_the_epoch_cannot_change_remembered_credentials(bool remember)
    {
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        var (location, key) = LocalVault();
        var vault = new VaultProfile { Name = "Epoch", EncryptedFolder = location };
        var reached = Barrier();
        var resume = Barrier();
        Task<bool>? unlock = null;
        try
        {
            if (!remember) VaultKeys.Remember(vault.Id, key, vault.Name);
            NativeUnlock.BeforeUnlockCommitForTesting = () =>
            {
                reached.SetResult();
                resume.Task.GetAwaiter().GetResult();
            };
            var epoch = NativeUnlock.Epoch(vault.Id);
            unlock = Task.Run(() => NativeUnlock.Unlock(vault, key, remember, epoch));
            await reached.Task.WaitAsync(BarrierTimeout);
            NativeUnlock.Lock(vault, forgetRemembered: remember);
            resume.SetResult();
            Assert.False(await unlock.WaitAsync(BarrierTimeout));
            Assert.False(NativeUnlock.HasKeyInMemory(vault));
            Assert.Equal(!remember, VaultKeys.IsRemembered(vault.Id));
        }
        finally
        {
            resume.TrySetResult();
            if (unlock is not null) await unlock.WaitAsync(BarrierTimeout);
            NativeUnlock.BeforeUnlockCommitForTesting = null;
            NativeUnlock.Forget(vault);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
            VaultKeys.RememberedFolderForTesting.Value = null;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Account_loss_from_refresh_or_reload_purges_only_its_vault_keys(bool remove)
    {
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var b = (await registry.CommitSignInAsync(new(), Candidate("b@example.com", "sub-b"), CancellationToken.None)).Session;
        var av = GoogleVault("A", a.Email, "sub-a");
        var bv = GoogleVault("B", b.Email, "sub-b");
        var (localA, ak) = LocalVault();
        var (localB, bk) = LocalVault();
        VaultStorage.Register(new WindowPagesTests.DriveFolder(av.EncryptedFolder, localA));
        VaultStorage.Register(new WindowPagesTests.DriveFolder(bv.EncryptedFolder, localB));
        void OnAccount(GoogleAccountChange change)
        {
            if (change.Key == a.Key) TrayApplication.SuspendLostAccount(change, [av, bv], registry.Sessions);
        }
        GoogleAccounts.Changed += OnAccount;
        try
        {
            Assert.True(NativeUnlock.Unlock(av, ak, remember: true));
            Assert.True(NativeUnlock.Unlock(bv, bk, remember: true));
            if (remove)
            {
                File.Delete(GoogleAccountStore.PathOf(Folder, a.Key));
                Assert.True(registry.Reload());
            }
            else
            {
                a.InvalidateAccessToken("access");
                registry.PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.GrantRevoked, null));
                await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => a.AccessTokenAsync(CancellationToken.None));
            }
            Assert.True(NativeUnlock.IsAccountHeld(av));
            Assert.False(NativeUnlock.HasKeyInMemory(av));
            Assert.False(NativeUnlock.UnlockRemembered(av));
            Assert.False(NativeUnlock.Unlock(av, ak, remember: false));
            Assert.True(VaultKeys.IsRemembered(av.Id));
            Assert.True(NativeUnlock.HasKeyInMemory(bv));
            Assert.True(VaultKeys.IsRemembered(bv.Id));
        }
        finally
        {
            GoogleAccounts.Changed -= OnAccount;
            NativeUnlock.Forget(av);
            NativeUnlock.Forget(bv);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(ak);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bk);
            VaultKeys.RememberedFolderForTesting.Value = null;
        }
    }

    // ---- §5 the legacy record: unread when not understood, consumed durably

    [Theory]
    [InlineData("{}")]
    [InlineData("""{"email":"a@example.com","refresh_token":0,"client_id":"client-1"}""")]
    [InlineData("""{"email":" ","refresh_token":"old","client_id":"client-1"}""")]
    [InlineData("""{"email":"a@example.com","refresh_token":" ","client_id":"client-1"}""")]
    [InlineData("""{"email":"a@example.com","refresh_token":"old","client_id":" "}""")]
    public void Unknown_legacy_records_are_retained(string payload)
    {
        var path = Path.Combine(_root, "legacy-token.bin");
        DurableFile.Write(path, Encoding.UTF8.GetBytes(payload), GoogleAuth.LegacyEntropy);
        var original = File.ReadAllBytes(path);
        Assert.Equal(MigrationOutcome.Unread, GoogleAccountStore.MigrateLegacy(Folder, path));
        Assert.Equal(original, File.ReadAllBytes(path));
        Assert.Empty(GoogleAccountStore.List(Folder));
    }

    [Fact]
    public void Legacy_source_held_against_deletion_cannot_restore_a_signed_out_grant()
    {
        var path = LegacyFile("a@example.com", "old");
        using (var held = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var registry = Registry(legacy: path);
            var a = Assert.Single(registry.Sessions);
            Assert.True(File.Exists(path));
            Assert.True(registry.BeginSignOut(a));
            registry.CompleteSignOut(a);
            Assert.Empty(Registry(legacy: path).Sessions);
            Assert.True(File.Exists(path));
        }
        Assert.Empty(Registry(legacy: path).Sessions);
        Assert.False(File.Exists(path));
        Assert.Empty(GoogleAccountStore.List(Folder));
    }

    /// <summary>A legacy file that cannot be opened now (held without sharing) is unread and untouched, and migrated once it can be.</summary>
    [Fact]
    public void A_legacy_file_held_without_sharing_is_unread_then_migrated()
    {
        var path = LegacyFile("a@example.com", "old");
        var bytes = File.ReadAllBytes(path);
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Equal(MigrationOutcome.Unread, GoogleAccountStore.MigrateLegacy(Folder, path));
            Assert.Empty(GoogleAccountStore.List(Folder));
        }
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Equal(MigrationOutcome.Migrated, GoogleAccountStore.MigrateLegacy(Folder, path));
        var record = GoogleAccountStore.Read(Folder, Assert.Single(GoogleAccountStore.List(Folder))).Record!;
        Assert.Equal(("old", "a@example.com"), (record.RefreshToken, record.LegacyEmail));
    }

    /// <summary>Another grant of the same address kept already is another account: both pairs survive the migration and a reopening.</summary>
    [Fact]
    public async Task A_same_address_grant_kept_already_is_kept_apart_from_the_legacy_one()
    {
        var registry = Registry();
        var kept = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "newer"), CancellationToken.None)).Session;
        var path = LegacyFile("a@example.com", "old");
        Assert.Equal(MigrationOutcome.Migrated, GoogleAccountStore.MigrateLegacy(Folder, path));
        var reopened = Registry(legacy: path);
        Assert.Equal(2, reopened.Sessions.Count);
        Assert.Equal("newer", GoogleAccountStore.Read(Folder, kept.Key).Record!.RefreshToken);
        var legacyKey = Assert.Single(reopened.Sessions, session => session.Key != kept.Key).Key;
        Assert.Equal("old", GoogleAccountStore.Read(Folder, legacyKey).Record!.RefreshToken);
    }

    /// <summary>
    /// A crash before the migration's mark is confirmed: the planned key is not shown; once the mark can be written it is
    /// shown once, under the same key, and after a sign-out no restart imports it again.
    /// </summary>
    [Fact]
    public void A_pending_migration_mark_protects_its_planned_key()
    {
        var path = LegacyFile("a@example.com", "old");
        GoogleAccountStore.MigrationMarkFaultForTesting.Value = consumed => { if (consumed) throw new IOException("Injected mark failure."); };
        try
        {
            Assert.Equal(MigrationOutcome.Unread, GoogleAccountStore.MigrateLegacy(Folder, path));
            var planned = Assert.Single(GoogleAccountStore.List(Folder));
            Assert.Empty(Registry().Sessions);
            Assert.Equal(planned, GoogleAccountStore.PendingLegacyKey(Folder));
            GoogleAccountStore.MigrationMarkFaultForTesting.Value = null;
            var registry = Registry(legacy: path);
            var a = Assert.Single(registry.Sessions);
            Assert.Equal(planned, a.Key);
            Assert.True(registry.BeginSignOut(a));
            registry.CompleteSignOut(a);
            Assert.Empty(Registry(legacy: path).Sessions);
            Assert.Empty(GoogleAccountStore.List(Folder));
        }
        finally { GoogleAccountStore.MigrationMarkFaultForTesting.Value = null; }
    }

    // ---- §6 a stale refresh never writes over a newer grant

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_rotated_refresh_is_discarded_after_a_newer_grant_commit(bool otherRegistry)
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old"), CancellationToken.None)).Session;
        a.InvalidateAccessToken("access");
        var requested = Barrier();
        var reply = new TaskCompletionSource<(TokenReply, JsonNode?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.PostTokenForTesting = (form, _) =>
        {
            if (form["refresh_token"] == "new-grant") return Granted("current");
            Assert.Equal("old", form["refresh_token"]);
            requested.SetResult();
            return reply.Task;
        };
        var waiting = a.AccessTokenAsync(CancellationToken.None);
        try
        {
            await requested.Task.WaitAsync(BarrierTimeout);
            var writer = otherRegistry ? Registry() : registry;
            var newer = (await writer.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "new-grant", access: "current"), CancellationToken.None)).Session;
            Assert.Equal(a.Key, newer.Key);
            var committedRev = newer.Rev;
            reply.SetResult(await Granted("stale-access", "stale-rotated", IdToken("a@example.com", "sub-a")));
            Assert.Equal("current", await waiting.WaitAsync(BarrierTimeout));
            var disk = GoogleAccountStore.Read(Folder, a.Key).Record!;
            Assert.Equal(("new-grant", committedRev), (disk.RefreshToken, disk.Rev));
            Assert.Equal(committedRev, Registry().Find(a.Key)!.Rev);
            Assert.Equal("current", a.AccessTokenForTesting);
        }
        finally { reply.TrySetResult((TokenReply.Indeterminate, null)); }
    }

    /// <summary>A rotated token whose durable write fails is never used in memory: the prior grant and revision stay, on disk and in memory.</summary>
    [Fact]
    public async Task A_rotation_that_cannot_be_written_changes_nothing()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old"), CancellationToken.None)).Session;
        var revision = a.Rev;
        a.InvalidateAccessToken("access");
        var requested = Barrier();
        var reply = new TaskCompletionSource<(TokenReply, JsonNode?)>(TaskCreationOptions.RunContinuationsAsynchronously);
        registry.PostTokenForTesting = (_, _) =>
        {
            requested.SetResult();
            return reply.Task;
        };
        var waiting = a.AccessTokenAsync(CancellationToken.None);
        await requested.Task.WaitAsync(BarrierTimeout);
        using (File.Open(GoogleAccountStore.PathOf(Folder, a.Key), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            reply.SetResult(await Granted("rotated-access", "rotated"));
            await Assert.ThrowsAsync<GoogleUnreachableException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(60)));
        }
        Assert.Null(a.AccessTokenForTesting);
        Assert.Equal(revision, a.Rev);
        var disk = GoogleAccountStore.Read(Folder, a.Key).Record!;
        Assert.Equal(("old", revision), (disk.RefreshToken, disk.Rev));
    }

    // ---- §7 the staged client and its grant, as one

    private GoogleSignInCandidate StageForA()
    {
        var path = Path.Combine(_root, "downloaded-client.json");
        WriteClient(path, "client-2");
        GoogleAuth.StageClient(path);
        return Candidate("a@example.com", "sub-a", "new-grant", "client-2", "new-access") with
        {
            ClientFileHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(GoogleAuth.PendingClientFile)))
        };
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ClientCommitStep.BeforePromote)]
    [InlineData(ClientCommitStep.BeforeGrantWrite)]
    public async Task Failed_staged_sign_in_preserves_the_old_client_and_grant(ClientCommitStep? failAt)
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old-grant"), CancellationToken.None)).Session;
        var revision = a.Rev;
        var candidate = StageForA();
        if (failAt is null) File.Delete(GoogleAuth.PendingClientFile);
        else registry.PendingCommitFaultForTesting = step =>
        {
            if (step == failAt) throw new IOException("Injected commit I/O failure.");
        };
        var changes = new List<GoogleAccountChange>();
        void Changed(GoogleAccountChange change) { if (change.Key == a.Key) lock (changes) changes.Add(change); }
        GoogleAccounts.Changed += Changed;
        try
        {
            await Assert.ThrowsAnyAsync<IOException>(() => registry.CommitSignInAsync(new(UsePendingClient: true), candidate, CancellationToken.None));
            Assert.Equal("client-1", GoogleAuth.RegisteredClientId);
            Assert.Equal("access", a.AccessTokenForTesting);
            Assert.Empty(changes);
            Assert.Equal(("client-1", "old-grant", revision),
                (GoogleAccountStore.Read(Folder, a.Key).Record!.ClientId, GoogleAccountStore.Read(Folder, a.Key).Record!.RefreshToken, Registry().Find(a.Key)!.Rev));
            Assert.False(File.Exists(Path.Combine(Folder, GoogleAccountStore.ClientCommitFileName)));
        }
        finally { GoogleAccounts.Changed -= Changed; }
    }

    private sealed class SimulatedProcessExit : Exception;

    [Theory]
    [InlineData(ClientCommitStep.BeforeGrantWrite, "client-1", "old-grant")]
    [InlineData(ClientCommitStep.AfterGrantWrite, "client-2", "new-grant")]
    public async Task Reload_recovers_either_complete_client_and_grant_pair(ClientCommitStep stopAt, string expectedClient, string expectedGrant)
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old-grant"), CancellationToken.None)).Session;
        var candidate = StageForA();
        registry.PendingCommitFaultForTesting = step =>
        {
            if (step == stopAt) throw new SimulatedProcessExit();
        };
        await Assert.ThrowsAsync<SimulatedProcessExit>(() => registry.CommitSignInAsync(new(UsePendingClient: true), candidate, CancellationToken.None));
        Assert.Equal("access", a.AccessTokenForTesting);
        var reopened = Registry();
        Assert.True(reopened.Find(a.Key)!.IsActive);
        Assert.Equal(expectedClient, GoogleAuth.RegisteredClientId);
        Assert.Equal(expectedGrant, GoogleAccountStore.Read(Folder, a.Key).Record!.RefreshToken);
        Assert.False(File.Exists(Path.Combine(Folder, GoogleAccountStore.ClientCommitFileName)));
    }

    /// <summary>A staged file replaced meanwhile by one of the same id and another secret is never promoted with the grant.</summary>
    [Fact]
    public async Task A_staged_client_changed_meanwhile_is_not_promoted()
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old-grant"), CancellationToken.None)).Session;
        var candidate = StageForA();
        File.WriteAllText(GoogleAuth.PendingClientFile, """{"installed":{"client_id":"client-2","client_secret":"another-secret","project_id":"test"}}""");
        await Assert.ThrowsAnyAsync<IOException>(() => registry.CommitSignInAsync(new(UsePendingClient: true), candidate, CancellationToken.None));
        Assert.Equal("client-1", GoogleAuth.RegisteredClientId);
        Assert.Equal(("client-1", "old-grant"), (GoogleAccountStore.Read(Folder, a.Key).Record!.ClientId, GoogleAccountStore.Read(Folder, a.Key).Record!.RefreshToken));
    }

    /// <summary>The browser is told of success only once the staged client and the grant are both committed (a failure shows the failure page).</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_browser_hears_of_a_staged_sign_in_only_after_its_commit(bool fail)
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a", "old-grant"), CancellationToken.None)).Session;
        var path = Path.Combine(_root, "downloaded-client.json");
        WriteClient(path, "client-2");
        GoogleAuth.StageClient(path);
        var browser = new FakeBrowser();
        registry.FlowForTesting = () => browser.Host(() => Reply(a.Email, "sub-a", "new-grant"));
        if (fail) registry.PendingCommitFaultForTesting = step => { if (step == ClientCommitStep.BeforePromote) throw new IOException("Injected commit I/O failure."); };
        (string? Client, string? Grant)? seenInHandler = null;
        void Changed(GoogleAccountChange change)
        {
            if (change.Key == a.Key && change.Kind == GoogleAccountChangeKind.Refreshed)
                seenInHandler = (GoogleAuth.RegisteredClientId, GoogleAccountStore.Read(Folder, a.Key).Record?.RefreshToken);
        }
        GoogleAccounts.Changed += Changed;
        Task<(int Status, string Html)>? page = null;
        try
        {
            var signIn = registry.SignInAsync(new GoogleSignInRequest(UsePendingClient: true), url => page = Task.Run(() => browser.GetAsync(Back(url, "code=c"))), null, CancellationToken.None);
            if (fail)
            {
                await Assert.ThrowsAnyAsync<IOException>(() => signIn);
                Assert.Contains("ログインが完了しませんでした", (await page!).Html);
                Assert.Equal("client-1", GoogleAuth.RegisteredClientId);
                Assert.Null(seenInHandler);
            }
            else
            {
                await signIn;
                await page!;
                Assert.Equal(("client-2", "new-grant"), seenInHandler);
            }
        }
        finally { GoogleAccounts.Changed -= Changed; }
    }

    // ---- §8 an open create form never changes its destination by itself

    [Fact]
    public void A_create_destination_requires_the_selected_active_key_and_its_parent()
    {
        var registry = new GoogleAccountRegistry(null, null);
        var a = registry.AddForTesting("a@example.com", "sub-a");
        var b = registry.AddForTesting("b@example.com", "sub-b");
        var parent = new DriveFolder("a-parent", "/My Drive/A", a.Key);
        Assert.Same(a, CryptDriveWindow.ResolveCreateAccount(registry, a.Key, parent));
        Assert.True(registry.BeginSignOut(a));
        Assert.Null(CryptDriveWindow.ResolveCreateAccount(registry, a.Key, null));
        Assert.Null(CryptDriveWindow.ResolveCreateAccount(registry, a.Key, parent));
        Assert.Null(CryptDriveWindow.ResolveCreateAccount(registry, b.Key, parent));
        Assert.Null(CryptDriveWindow.ResolveCreateAccount(registry, b.Key, parent with { Account = null }));
        Assert.Same(b, CryptDriveWindow.ResolveCreateAccount(registry, b.Key, null));
    }

    [Fact]
    public void An_open_create_form_requires_an_explicit_choice_after_its_account_is_lost()
    {
        var settings = Path.Combine(_root, "create-settings.json");
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            AppSettings.PathForTesting.Value = settings;
            var calls = 0;
            var registry = new GoogleAccountRegistry(null, null, new Recording(_ =>
            {
                Interlocked.Increment(ref calls);
                return new HttpResponseMessage(HttpStatusCode.Forbidden) { Content = new StringContent("{}") };
            }));
            GoogleAccounts.ForTesting.Value = registry;
            new AppSettings().Save();
            var a = registry.AddForTesting("a@example.com", "sub-a");
            var b = registry.AddForTesting("b@example.com", "sub-b");
            DriveSpace.SetForTesting((2L << 40, 200L << 30));
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            try
            {
                var form = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                var next1 = ById<Button>(form, "CreateVaultNext1");
                var next2 = ById<Button>(form, "CreateVaultNext2");
                var create = ById<Button>(form, "CreateVaultCreate");
                var choice = ById<ComboBox>(form, "CloudAccount");
                var summary = ById<StackPanel>(form, "CreateVaultSummary");
                var passwords = All<SecretBox>(form).ToArray();

                static void Click(Button button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Click(next1);
                Click(next2);
                foreach (var box in passwords) box.Password = "test-passphrase";
                Assert.Contains(All<TextBlock>(summary), text => text.Text.Contains(a.Email, StringComparison.Ordinal));

                Assert.True(a.Demote(NeedsReauthReason.GrantRevoked));
                Click(create);
                Assert.Equal(0, Volatile.Read(ref calls));
                var steps = ById<StackPanel>(form, "CreateVaultSteps");
                Assert.Equal(FontWeights.SemiBold, steps.Children.OfType<TextBlock>().Where(block => block.Text.Length > 1).ElementAt(1).FontWeight);
                Assert.False(next2.IsEnabled);
                Assert.All(passwords, box => Assert.Equal("test-passphrase", box.Password));

                choice.SelectedItem = choice.Items.OfType<CryptDriveWindow.CloudAccountItem>().Single(item => item.Account == b.Key);
                Assert.True(next2.IsEnabled);
                Click(next2);
                Assert.Contains(All<TextBlock>(summary), text => text.Text.Contains(b.Email, StringComparison.Ordinal));
                Assert.Equal(0, Volatile.Read(ref calls));
            }
            finally
            {
                DriveSpace.SetForTesting(null);
                window.AllowClose = true;
                window.Close();
                GoogleAccounts.ForTesting.Value = null;
                AppSettings.PathForTesting.Value = null;
            }
        });
    }

    // ================================================================= the post-audit verification (Fable 5.2, V-1..V-5)

    /// <summary>
    /// V-1: a sign-out lets Explorer go of its vaults' folders (each bridge disconnects and hides its folder as a locked
    /// vault's) after their keys left memory and before the bridges are settled and the grant goes; a bridge stopped by
    /// the sign-out (which stops it the moment it begins) hides its folder on its way out, also while the key is still
    /// in memory, and never a folder of another account's vault, nor one of a vault still unlocked with its account.
    /// </summary>
    [Fact]
    public async Task V1_a_sign_out_hides_its_vaults_Explorer_folders_before_the_grant_goes()
    {
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var b = (await registry.CommitSignInAsync(new(), Candidate("b@example.com", "sub-b"), CancellationToken.None)).Session;
        var av = GoogleVault("A", a.Email, "sub-a");
        var bv = GoogleVault("B", b.Email, "sub-b");
        var (localA, ak) = LocalVault();
        var (localB, bk) = LocalVault();
        VaultStorage.Register(new WindowPagesTests.DriveFolder(av.EncryptedFolder, localA));
        VaultStorage.Register(new WindowPagesTests.DriveFolder(bv.EncryptedFolder, localB));
        try
        {
            Assert.True(NativeUnlock.Unlock(av, ak, remember: false));
            Assert.True(NativeUnlock.Unlock(bv, bk, remember: false));
            // (unlocked with its account: a bridge stopped for a change of the settings, or as CryptDrive quits, leaves it)
            Assert.False(TrayApplication.LeavesExplorerWhenStopped(av, shownSinceHidden: true));
            // (the sign-out begun, the key still in memory: the bridge it stops hides the folder all the same)
            Assert.True(registry.BeginSignOut(a));
            Assert.True(NativeUnlock.HasKeyInMemory(av));
            Assert.True(TrayApplication.LeavesExplorerWhenStopped(av, shownSinceHidden: true));
            Assert.False(TrayApplication.LeavesExplorerWhenStopped(bv, shownSinceHidden: true));
            registry.CancelSignOut(a);
            Assert.False(TrayApplication.LeavesExplorerWhenStopped(av, shownSinceHidden: true));

            var steps = new List<string>();
            await CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [av], () =>
            {
                steps.Add("settle");
                Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
                return Task.CompletedTask;
            }, vaults =>
            {
                steps.Add("release");
                Assert.Equal(av.Id, Assert.Single(vaults).Id);
                Assert.Equal(GoogleAccountState.SigningOut, a.State);
                Assert.False(NativeUnlock.HasKeyInMemory(av));
                Assert.True(NativeUnlock.IsAccountHeld(av));
                Assert.True(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
                // (shown and not hidden since: hidden on the way out; hidden already: nothing more)
                Assert.True(TrayApplication.LeavesExplorerWhenStopped(av, shownSinceHidden: true));
                Assert.False(TrayApplication.LeavesExplorerWhenStopped(av, shownSinceHidden: false));
                Assert.False(TrayApplication.LeavesExplorerWhenStopped(bv, shownSinceHidden: true));
                return Task.CompletedTask;
            });
            Assert.Equal(["release", "settle"], steps);
            Assert.Equal(GoogleAccountState.Removed, a.State);
            Assert.False(File.Exists(GoogleAccountStore.PathOf(Folder, a.Key)));
            Assert.True(NativeUnlock.HasKeyInMemory(bv));
            Assert.True(b.IsActive);
            // (a vault not shown in Explorer has no folder to hide)
            Assert.False(TrayApplication.LeavesExplorerWhenStopped(av with { ExplorerSync = false }, shownSinceHidden: true));
        }
        finally
        {
            NativeUnlock.Forget(av);
            NativeUnlock.Forget(bv);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(ak);
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(bk);
            VaultKeys.RememberedFolderForTesting.Value = null;
        }
    }

    /// <summary>
    /// V-2: a vault of an earlier version (no account recorded) whose bridge started with this PC's only account, then
    /// recorded (BackfillAccountEmails), keeps its account in the running bridge when a second account is added: the
    /// bridge resolves with the settings saved last, not with the profile it started with (which no longer knows it),
    /// and is not started again for an account filled in.
    /// </summary>
    [Fact]
    public async Task V2_a_running_bridge_keeps_the_account_recorded_for_its_earlier_versions_vault_when_another_is_added()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        try
        {
            var registry = Registry();
            GoogleAccounts.ForTesting.Value = registry;
            var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
            var started = GoogleVault("Pre-v1", "", "");
            AppSettings.Update(settings => settings with { Vaults = [started] });
            Assert.Same(a, VaultAccounts.BridgeSession(started));
            var recorded = Assert.Single(AppSettings.Update(settings => settings with
            {
                Vaults = settings.Vaults.Select(vault => vault with { AccountEmail = a.Email, AccountSub = "sub-a" }).ToList()
            }).Vaults);
            Assert.False(TrayApplication.AccountChanged(started, recorded));

            var b = (await registry.CommitSignInAsync(new(), Candidate("b@example.com", "sub-b"), CancellationToken.None)).Session;
            // (the profile the bridge started with no longer knows its account among two)
            Assert.IsType<VaultAccount.Unresolved>(VaultAccounts.Resolve(started, registry.Sessions));
            Assert.Same(a, VaultAccounts.BridgeSession(started));
            Assert.NotSame(b, VaultAccounts.BridgeSession(started));
            Assert.True(TrayApplication.WantsBridge(recorded));

            // Taken off the list: only what the bridge started with (never another account's sign-in).
            AppSettings.Update(settings => settings with { Vaults = [] });
            Assert.Null(VaultAccounts.BridgeSession(started));
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    /// <summary>
    /// V-3: a sign-out whose record can be neither deleted nor marked revoked is never left signing out: the account needs
    /// a sign-in again (its grant not reused), said as a reload (not as Google refusing it), and that very record read
    /// again keeps it so; signing in again takes it back, and "ログアウト…" tried again completes.
    /// </summary>
    [Fact]
    public async Task V3_a_sign_out_that_cannot_delete_its_record_needs_a_sign_in_and_never_stays_signing_out()
    {
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        var file = GoogleAccountStore.PathOf(Folder, a.Key);
        var raised = new List<GoogleAccountChange>();
        void OnAccount(GoogleAccountChange change)
        {
            if (change.Key == a.Key) lock (raised) raised.Add(change);
        }
        GoogleAccounts.Changed += OnAccount;
        try
        {
            // (held by another program without sharing deletion: neither deleted nor replaced; File.Move throws UnauthorizedAccessException or IOException on Windows)
            using (File.Open(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var failure = await Record.ExceptionAsync(() => CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [], () => Task.CompletedTask));
                Assert.True(failure is IOException or UnauthorizedAccessException, $"Expected IOException or UnauthorizedAccessException, got {failure?.GetType().Name ?? "null"}");
                Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.GrantRevoked), (a.State, a.Reason));
                Assert.Null(a.ReusableRefreshToken("client-1"));
                await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => a.AccessTokenAsync(CancellationToken.None));
            }
            lock (raised)
            {
                Assert.Contains(raised, change => change is { Kind: GoogleAccountChangeKind.Reloaded, State: GoogleAccountState.NeedsReauth });
                Assert.DoesNotContain(raised, change => change.Kind == GoogleAccountChangeKind.NeedsReauth);
            }
            Assert.True(File.Exists(file));
            // (its very record read again: still needing a sign-in, never active again)
            Assert.False(registry.Reload());
            Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.GrantRevoked), (a.State, a.Reason));

            var again = await registry.CommitSignInAsync(new GoogleSignInRequest(a.Identity, ExpectedKey: a.Key), Candidate("a@example.com", "sub-a", "fresh"), CancellationToken.None);
            Assert.Same(a, again.Session);
            Assert.Equal(GoogleSignInOutcome.Reauthenticated, again.Outcome);
            Assert.False(registry.Reload());
            Assert.True(a.IsActive);

            await CryptDriveWindow.SettleAndCompleteSignOutAsync(registry, a, [], () => Task.CompletedTask);
            Assert.Equal(GoogleAccountState.Removed, a.State);
            Assert.False(File.Exists(file));
        }
        finally { GoogleAccounts.Changed -= OnAccount; }
    }

    /// <summary>
    /// V-3 (the migrated slot): a slot migrated from an earlier version whose subject was never learned and that needs a
    /// sign-in again cannot prove its subject with its own grant. Its address signed in again takes it over in place
    /// (the subject Google proved, the new grant, its lineage kept): no dead slot of the same address is left beside a
    /// new one, so the vaults of that address resolve to it. Another address is another account.
    /// </summary>
    [Fact]
    public async Task V3_a_migrated_slot_needing_a_sign_in_is_taken_over_in_place_by_its_address()
    {
        const string email = "former@example.com";
        var registry = Registry(legacy: LegacyFile(email, "original"));
        GoogleAccounts.ForTesting.Value = registry;
        var migrated = Assert.Single(registry.Sessions);
        Assert.False(migrated.Identity.HasSubject);
        registry.PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.GrantRevoked, null));
        await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => migrated.AccessTokenAsync(CancellationToken.None));
        Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.GrantRevoked), (migrated.State, migrated.Reason));
        var vault = GoogleVault("Pre-v1", email, "");
        Assert.Same(migrated, Assert.IsType<VaultAccount.Waiting>(VaultAccounts.Resolve(vault, registry.Sessions)).Session);

        // (another address added meanwhile: an account of its own, the migrated slot left as it is)
        var other = await registry.CommitSignInAsync(new(), Candidate("other@example.com", "sub-other", "refresh-other"), CancellationToken.None);
        Assert.NotSame(migrated, other.Session);
        Assert.Equal(GoogleAccountState.NeedsReauth, migrated.State);

        // "ログインする…" of its card (asked by address: its subject is not known)
        var signedIn = await registry.CommitSignInAsync(new GoogleSignInRequest(migrated.Identity), Candidate("Former@Example.com", "sub-former", "fresh"), CancellationToken.None);
        Assert.Same(migrated, signedIn.Session);
        Assert.Equal(GoogleSignInOutcome.Reauthenticated, signedIn.Outcome);
        Assert.True(migrated.IsActive);
        Assert.Equal("sub-former", migrated.Identity.Sub);
        Assert.Equal(email, migrated.LegacyEmail);
        var record = GoogleAccountStore.Read(Folder, migrated.Key).Record!;
        Assert.Equal(("sub-former", "fresh", email, false), (record.Sub, record.RefreshToken, record.LegacyEmail, record.Revoked));
        Assert.Equal(2, GoogleAccountStore.List(Folder).Count);
        Assert.Same(migrated, Assert.IsType<VaultAccount.Bound>(VaultAccounts.Resolve(vault, registry.Sessions)).Session);
        var reopened = Registry().Sessions;
        Assert.Equal(2, reopened.Count);
        Assert.Contains(reopened, session => session.Key == migrated.Key && session.Identity.Sub == "sub-former" && session.IsActive);
    }

    /// <summary>
    /// V-4: a refresh whose token endpoint never answers ends at its own deadline as "Google unreachable" (③), never as a
    /// cancellation of the callers', and the next caller fails at once for a few seconds without asking again. Through the
    /// product's own classification of the token endpoint (the tests' entrance to it is not used).
    /// </summary>
    [Fact]
    public async Task V4_a_refresh_past_its_own_deadline_is_unreachable_and_cools_down()
    {
        var calls = 0;
        var registry = Registry();
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        a.InvalidateAccessToken("access");
        using var silent = new HttpClient(new AsyncDrive(async (_, token) =>
        {
            Interlocked.Increment(ref calls);
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException("The token endpoint answered.");
        }));
        GoogleAuth.TokenHttpForTesting.Value = silent;
        GoogleAccountSession.RefreshTimeoutForTesting.Value = TimeSpan.FromMilliseconds(300);
        try
        {
            Assert.Null(registry.PostTokenForTesting);
            await Assert.ThrowsAsync<GoogleUnreachableException>(() => a.AccessTokenAsync(CancellationToken.None).WaitAsync(BarrierTimeout));
            await Assert.ThrowsAsync<GoogleUnreachableException>(() => a.AccessTokenAsync(CancellationToken.None).WaitAsync(BarrierTimeout));
            Assert.Equal(1, Volatile.Read(ref calls));
            Assert.True(a.IsActive);
        }
        finally
        {
            GoogleAuth.TokenHttpForTesting.Value = null;
            GoogleAccountSession.RefreshTimeoutForTesting.Value = null;
        }
    }

    /// <summary>
    /// V-5: an account whose client Google refused (<c>invalid_client</c>) stays so when its record is read again with that
    /// very client (no flapping back to active), and is active again, its grant kept and no sign-in needed, once the same
    /// client's new secret is registered: here (the JSON key registered again) or by another CryptDrive.exe (read again).
    /// </summary>
    [Fact]
    public async Task V5_a_refused_client_stays_refused_on_reload_and_comes_back_with_its_new_secret()
    {
        var registry = Registry();
        GoogleAccounts.ForTesting.Value = registry;
        var a = (await registry.CommitSignInAsync(new(), Candidate("a@example.com", "sub-a"), CancellationToken.None)).Session;
        async Task RefusedAsync()
        {
            a.InvalidateAccessToken(a.AccessTokenForTesting ?? "");
            registry.PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, JsonNode?)>((TokenReply.ClientRejected, null));
            await Assert.ThrowsAsync<GoogleSignInRequiredException>(() => a.AccessTokenAsync(CancellationToken.None));
            Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.ClientRejected), (a.State, a.Reason));
        }
        await RefusedAsync();
        Assert.False(registry.Reload());
        Assert.Equal((GoogleAccountState.NeedsReauth, NeedsReauthReason.ClientRejected), (a.State, a.Reason));

        // The same client's new secret, written by another CryptDrive.exe: read again, active.
        File.WriteAllText(GoogleAuth.ClientFile, """{"installed":{"client_id":"client-1","client_secret":"rotated-1","project_id":"test"}}""");
        Assert.True(registry.Reload());
        Assert.True(a.IsActive);
        string? secret = null;
        registry.PostTokenForTesting = (form, _) => { secret = form["client_secret"]; return Granted("after-rotation"); };
        Assert.Equal("after-rotation", await a.AccessTokenAsync(CancellationToken.None));
        Assert.Equal("rotated-1", secret);

        // Refused again, then the same client registered here with another new secret: active, no sign-in.
        await RefusedAsync();
        GoogleAuth.RegisterClient("client-1", "rotated-2", "test");
        Assert.True(a.IsActive);
        Assert.Equal("refresh", GoogleAccountStore.Read(Folder, a.Key).Record!.RefreshToken);
        registry.PostTokenForTesting = (form, _) => { secret = form["client_secret"]; return Granted("after-second-rotation"); };
        Assert.Equal("after-second-rotation", await a.AccessTokenAsync(CancellationToken.None));
        Assert.Equal("rotated-2", secret);
    }

    // ================================================================= helpers

    private (string Folder, byte[] Key) LocalVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password");
        return (created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password"));
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    /// <summary>A Drive that answers every request with <paramref name="answer"/>.</summary>
    private sealed class Recording(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(answer(request));
    }

    private static JsonNode Reply(string email, string sub, string? refresh = "refresh-new")
    {
        var reply = new JsonObject
        {
            ["access_token"] = "access-new", ["expires_in"] = 3600,
            ["scope"] = "openid https://www.googleapis.com/auth/userinfo.email " + GoogleAuth.DriveScope,
            ["id_token"] = IdToken(email, sub)
        };
        if (refresh is not null) reply["refresh_token"] = refresh;
        return reply;
    }

    private static string? Parameter(string url, string name) =>
        new Uri(url).Query.TrimStart('?').Split('&').Select(part => part.Split('=', 2)).Where(part => part[0] == name).Select(part => Uri.UnescapeDataString(part[1])).FirstOrDefault();

    private static string Back(string signInUrl, string query) =>
        $"{Parameter(signInUrl, "redirect_uri")}/?state={Uri.EscapeDataString(Parameter(signInUrl, "state")!)}&{query}";

    /// <summary>The browser, as the sign-in sees it: each request a connection of its own, in memory (no socket).</summary>
    private sealed class FakeBrowser
    {
        private readonly System.Threading.Channels.Channel<Connection> _pending = System.Threading.Channels.Channel.CreateUnbounded<Connection>();
        public List<string> Revoked { get; } = [];

        /// <summary>A sign-in host whose token endpoint answers <paramref name="reply"/> and whose browser is this one.</summary>
        public GoogleAuth Host(Func<JsonNode> reply) => new()
        {
            AcceptForTesting = async token => await _pending.Reader.ReadAsync(token),
            OfficialPageCheckForTesting = _ => Task.FromResult(false),
            PostTokenForTesting = (_, _) => Task.FromResult(reply()),
            RevokeForTesting = token => { lock (Revoked) Revoked.Add(token); return Task.CompletedTask; }
        };

        public async Task<(int Status, string Html)> GetAsync(string url)
        {
            var uri = new Uri(url);
            var connection = new Connection(Encoding.ASCII.GetBytes($"GET {uri.PathAndQuery} HTTP/1.1\r\nHost: {uri.Authority}\r\nConnection: close\r\n\r\n"));
            await _pending.Writer.WriteAsync(connection);
            var all = Encoding.UTF8.GetString(await connection.Answered.Task.WaitAsync(TimeSpan.FromSeconds(30)));
            var end = all.IndexOf("\r\n\r\n", StringComparison.Ordinal);
            return (int.Parse(all[..end].Split("\r\n")[0].Split(' ')[1]), all[(end + 4)..]);
        }

        private sealed class Connection(byte[] request) : Stream
        {
            private readonly MemoryStream _in = new(request), _out = new();
            public TaskCompletionSource<byte[]> Answered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => true;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override int Read(byte[] buffer, int offset, int count) => _in.Read(buffer, offset, count);
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => ValueTask.FromResult(_in.Read(buffer.Span));
            public override void Write(byte[] buffer, int offset, int count) => _out.Write(buffer, offset, count);
            public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
            {
                _out.Write(buffer.Span);
                return ValueTask.CompletedTask;
            }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                Answered.TrySetResult(_out.ToArray());
                base.Dispose(disposing);
            }
            public override ValueTask DisposeAsync()
            {
                Answered.TrySetResult(_out.ToArray());
                return base.DisposeAsync();
            }
        }
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        All<T>(root).First(item => System.Windows.Automation.AutomationProperties.GetAutomationId(item) == id);

    private static string Text(TextBlock block) => block.Inlines.Count > 0
        ? string.Concat(block.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)) : block.Text;

    private static string Words(Button button) => button.Content switch
    {
        string text => text,
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };
}
