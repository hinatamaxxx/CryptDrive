#pragma warning disable WPF0001

// ============================================================================
// Consolidated from: AccountMoreAndRemovalTests.cs (5 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// Verifies the Account page's top-right overflow ("⋯") menu (<c>AccountMoreButton</c>) and full account removal
/// (<c>RemoveGoogleAccountAsync</c>), including the shared <c>BuildRemoveSummaryCard</c> / <c>AccountRemoveSummary</c>
/// confirmation summary, session removal, vault list cleanup, auto-unlock key forgetting, and local sync folder deletion.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class AccountMoreAndRemovalTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "acc-rem-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly List<VaultProfile> _rememberedVaults = [];

    public AccountMoreAndRemovalTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        foreach (var vault in _rememberedVaults)
        {
            try { NativeUnlock.Forget(vault); }
            catch (Exception) { }
        }
        Dialogs.ShowForTesting = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task Account_cards_put_sign_out_and_remove_into_top_right_more_menu_without_bottom_sign_out_button()
    {
        var (registry, active, _, clientFile) = await CreateRegistryWithThreeStatesAsync();
        Assert.Equal(GoogleAccountState.Active, active.State);
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 15L << 30));
        DriveSpace.SetForTesting((100L << 30, 15L << 30));
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-cards.json");
        new AppSettings
        {
            Vaults =
            [
                new VaultProfile { Id = "v-act", Name = "ActiveVault", EncryptedFolder = "googledrive:v-act", AccountEmail = "active@example.com", AccountSub = "sub-active" },
                new VaultProfile { Id = "v-out", Name = "SignedOutVault", EncryptedFolder = "googledrive:v-out", AccountEmail = "signedout@example.com" }
            ]
        }.Save();

        WindowPagesTests.OnSta(() =>
        {
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                var page = win.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);

                StackPanel CardPanel(string email) => AllLogical<StackPanel>(page)
                    .Single(p => System.Windows.Automation.AutomationProperties.GetAutomationId(p) is "GoogleAccountCard" or "SignedOutAccountCard"
                        && System.Windows.Automation.AutomationProperties.GetName(p) == email);

                // Active card: no bottom SignOutGoogle button; top-right AccountMoreButton + OpenAccountVaults button.
                var activeCard = CardPanel("active@example.com");
                var activeButtons = AllLogical<Button>(activeCard)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults"], activeButtons);
                var activeMore = AllLogical<Button>(activeCard)
                    .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AccountMoreButton");
                Assert.NotNull(activeMore.ContextMenu);
                var activeRawItems = activeMore.ContextMenu!.Items.Cast<object>().ToList();
                Assert.Equal(3, activeRawItems.Count);
                var signOutItem = Assert.IsType<MenuItem>(activeRawItems[0]);
                Assert.IsType<Separator>(activeRawItems[1]);
                var removeActiveItem = Assert.IsType<MenuItem>(activeRawItems[2]);
                Assert.Equal("SignOutGoogle", System.Windows.Automation.AutomationProperties.GetAutomationId(signOutItem));
                Assert.Equal("RemoveGoogleAccount", System.Windows.Automation.AutomationProperties.GetAutomationId(removeActiveItem));
                Assert.True(signOutItem.IsEnabled);
                Assert.True(removeActiveItem.IsEnabled);
                var dangerIcon = Assert.IsType<TextBlock>(removeActiveItem.Icon);
                Assert.Equal("\uE74D", dangerIcon.Text);
                Assert.IsType<SolidColorBrush>(dangerIcon.Foreground);

                // NeedsReauth card: top-right AccountMoreButton (only RemoveGoogleAccount) + OpenAccountVaults + bottom primary SignInGoogleAccount.
                var reauthCard = CardPanel("reauth@example.com");
                var reauthButtons = AllLogical<Button>(reauthCard)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults", "SignInGoogleAccount"], reauthButtons);
                var reauthMore = AllLogical<Button>(reauthCard)
                    .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AccountMoreButton");
                var reauthMenuItems = reauthMore.ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.Single(reauthMenuItems);
                Assert.Equal("RemoveGoogleAccount", System.Windows.Automation.AutomationProperties.GetAutomationId(reauthMenuItems[0]));
                Assert.True(reauthMenuItems[0].IsEnabled);

                // Signed-out card: top-right AccountMoreButton (only RemoveGoogleAccount) + bottom primary SignInGoogleAccount.
                var signedOutCard = CardPanel("signedout@example.com");
                var signedOutButtons = AllLogical<Button>(signedOutCard)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "SignInGoogleAccount"], signedOutButtons);
                var signedOutMore = AllLogical<Button>(signedOutCard)
                    .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AccountMoreButton");
                var signedOutMenuItems = signedOutMore.ContextMenu!.Items.OfType<MenuItem>().ToList();
                Assert.Single(signedOutMenuItems);
                Assert.Equal("RemoveGoogleAccount", System.Windows.Automation.AutomationProperties.GetAutomationId(signedOutMenuItems[0]));
                Assert.True(signedOutMenuItems[0].IsEnabled);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void AccountRemoveSummary_reuses_shared_summary_structure_and_lists_sync_folders()
    {
        WindowPagesTests.OnSta(() =>
        {
            var folder1 = Path.Combine(_root, "CryptDrive", "Alpha");
            var folder2 = Path.Combine(_root, "CryptDrive", "Beta");
            var withFolders = new[]
            {
                new VaultProfile { Id = "v1", Name = "Alpha", EncryptedFolder = "googledrive:1", SyncFolder = folder1 },
                new VaultProfile { Id = "v2", Name = "Beta", EncryptedFolder = "googledrive:2", SyncFolder = folder2 }
            };

            var summary = CryptDriveWindow.AccountRemoveSummary(withFolders);
            Assert.Equal("RemoveSummary", System.Windows.Automation.AutomationProperties.GetAutomationId(summary));
            var cloud = FindByAutomationId<TextBlock>(summary, "RemoveSummaryCloud");
            var pc = FindByAutomationId<TextBlock>(summary, "RemoveSummaryPc");
            Assert.NotNull(cloud);
            Assert.NotNull(pc);
            var cloudText = ElementText(cloud!);
            var pcText = ElementText(pc!);
            Assert.Contains("Google ドライブ上の保管庫", cloudText);
            Assert.Contains("そのまま残ります", cloudText);
            Assert.Contains("Google アカウント自体や、Google ドライブ上の暗号化された保管庫ファイルは消えません。", cloudText);
            Assert.Contains("このPCのデータ", pcText);
            Assert.Contains("すべて削除します", pcText);
            Assert.Contains(folder1, pcText);
            Assert.Contains(folder2, pcText);

            // Vaults without local sync folders: no folder path listed.
            var withoutFolders = new[]
            {
                new VaultProfile { Id = "v3", Name = "CloudOnly", EncryptedFolder = "googledrive:3", SyncFolder = "" }
            };
            var noFolderSummary = CryptDriveWindow.AccountRemoveSummary(withoutFolders);
            var noFolderPcText = ElementText(FindByAutomationId<TextBlock>(noFolderSummary, "RemoveSummaryPc")!);
            Assert.Contains("このPCのログイン情報、登録中の保管庫一覧、および自動解錠キーをすべて削除します。", noFolderPcText);

            // Zero vaults: login-only local cleanup copy.
            var emptySummary = CryptDriveWindow.AccountRemoveSummary([]);
            var emptyPcText = ElementText(FindByAutomationId<TextBlock>(emptySummary, "RemoveSummaryPc")!);
            Assert.Contains("このPCに保存された Google アカウントのログイン情報を削除します。", emptyPcText);

            // Single-vault RemoveSummary still renders identically through BuildRemoveSummaryCard.
            var singleSummary = CryptDriveWindow.RemoveSummary(withFolders[0]);
            Assert.Equal("RemoveSummary", System.Windows.Automation.AutomationProperties.GetAutomationId(singleSummary));
            Assert.Contains("「既存の保管庫を取り込み」からいつでも戻せます。", ElementText(FindByAutomationId<TextBlock>(singleSummary, "RemoveSummaryCloud")!));
            Assert.Contains(folder1, ElementText(FindByAutomationId<TextBlock>(singleSummary, "RemoveSummaryPc")!));
        });
    }

    [Fact]
    public async Task RemoveGoogleAccountAsync_shows_summary_removes_session_vaults_keys_and_local_folders_keeping_other_accounts_intact()
    {
        var accountsFolder = Path.Combine(_root, "acc-e2e");
        var clientFile = Path.Combine(_root, "client-e2e.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-e2e","client_secret":"s-e2e","project_id":"proj-e2e"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, System.Text.Json.Nodes.JsonNode?)>((TokenReply.Indeterminate, null))
        };
        var targetSession = (await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("target@example.com", "sub-target", "c-e2e", "a1", "r1", 3600),
            CancellationToken.None)).Session;
        var keeperSession = (await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("keeper@example.com", "sub-keeper", "c-e2e", "a2", "r2", 3600),
            CancellationToken.None)).Session;
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 15L << 30));

        var syncTarget1 = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "TargetOne")).FullName;
        var syncTarget2 = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "TargetTwo")).FullName;
        var syncKeeper = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "KeeperVault")).FullName;

        var suffix = Guid.NewGuid().ToString("N")[..8];
        var keyVaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "key-source"), "test-pw").Folder;
        var vTarget1 = new VaultProfile
        {
            Id = "vt1-" + suffix,
            Name = "TargetOne",
            EncryptedFolder = "googledrive:t1",
            SyncFolder = syncTarget1,
            AccountEmail = "target@example.com",
            AccountSub = "sub-target"
        };
        var vTarget2 = new VaultProfile
        {
            Id = "vt2-" + suffix,
            Name = "TargetTwo",
            EncryptedFolder = "googledrive:t2",
            SyncFolder = syncTarget2,
            AccountEmail = "target@example.com",
            AccountSub = "sub-target"
        };
        var vKeeper = new VaultProfile
        {
            Id = "vk1-" + suffix,
            Name = "KeeperVault",
            EncryptedFolder = "googledrive:k1",
            SyncFolder = syncKeeper,
            AccountEmail = "keeper@example.com",
            AccountSub = "sub-keeper"
        };
        _rememberedVaults.Add(vTarget1);

        var masterKey = VaultKeys.UnlockWithPassword(keyVaultDir, "test-pw");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(vTarget1.EncryptedFolder, keyVaultDir));
        NativeUnlock.Unlock(vTarget1, masterKey, remember: true);
        Assert.True(NativeUnlock.IsUnlocked(vTarget1));
        Assert.True(NativeUnlock.IsAutoUnlockEnabled(vTarget1));

        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-e2e.json");
        new AppSettings { Vaults = [vTarget1, vTarget2, vKeeper] }.Save();

        var sawConfirm = false;
        var sawComplete = false;
        string? confirmCloudText = null;
        string? confirmPcText = null;
        Task? localDeletion = null;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Border>(dialog, "RemoveSummary") is { } summary)
                {
                    sawConfirm = true;
                    confirmCloudText = ElementText(FindByAutomationId<TextBlock>(summary, "RemoveSummaryCloud")!);
                    confirmPcText = ElementText(FindByAutomationId<TextBlock>(summary, "RemoveSummaryPc")!);
                    var confirmBtn = AllLogical<Button>(dialog)
                        .Single(b => ElementText(b) == Loc.T("アカウントを削除する"));
                    confirmBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    return;
                }
                if (ElementText(dialog).Contains(Loc.T("アカウントを削除しました"), StringComparison.Ordinal))
                {
                    sawComplete = true;
                    var okBtn = AllLogical<Button>(dialog)
                        .Single(b => ElementText(b) == Loc.T("OK"));
                    okBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var task = win.RemoveGoogleAccountAsync(targetSession, targetSession.Identity);
                PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(10));
                task.GetAwaiter().GetResult();
                localDeletion = win.LastLocalFolderDeletion;
            }
            finally { win.Close(); }
        });

        Assert.True(sawConfirm, "Expected confirmation dialog with AccountRemoveSummary.");
        Assert.True(sawComplete, "Expected completion dialog after account removal.");
        Assert.Contains("Google アカウント自体や、Google ドライブ上の暗号化された保管庫ファイルは消えません。", confirmCloudText);
        Assert.Contains(syncTarget1, confirmPcText);
        Assert.Contains(syncTarget2, confirmPcText);

        Assert.NotNull(localDeletion);
        await localDeletion!.WaitAsync(TimeSpan.FromSeconds(10));

        // Target session is removed; keeper session stays active.
        Assert.Equal(GoogleAccountState.Removed, targetSession.State);
        Assert.DoesNotContain(registry.Sessions, s => s.Email == "target@example.com");
        Assert.Equal(GoogleAccountState.Active, keeperSession.State);
        Assert.Contains(registry.Sessions, s => s.Email == "keeper@example.com");

        // Target vaults removed from AppSettings; keeper vault remains intact.
        var remainingVaults = AppSettings.Load().Vaults;
        Assert.Single(remainingVaults);
        Assert.Equal(vKeeper.Id, remainingVaults[0].Id);

        // Auto-unlock key forgotten and vault locked.
        Assert.False(NativeUnlock.IsUnlocked(vTarget1));
        Assert.False(NativeUnlock.IsAutoUnlockEnabled(vTarget1));

        // Local synced folders for target account deleted; keeper's local folder remains untouched.
        Assert.False(Directory.Exists(syncTarget1));
        Assert.False(Directory.Exists(syncTarget2));
        Assert.True(Directory.Exists(syncKeeper));
    }

    [Fact]
    public async Task RemoveGoogleAccountAsync_for_signed_out_account_removes_its_vaults_and_local_folder_while_keeping_active_account()
    {
        var accountsFolder = Path.Combine(_root, "acc-signedout");
        var clientFile = Path.Combine(_root, "client-signedout.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-so","client_secret":"s-so","project_id":"proj-so"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, System.Text.Json.Nodes.JsonNode?)>((TokenReply.Indeterminate, null))
        };
        await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("keeper@example.com", "sub-keeper", "c-so", "a1", "r1", 3600),
            CancellationToken.None);
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 15L << 30));

        var syncGone = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "GoneVault")).FullName;
        var syncKeeper = Directory.CreateDirectory(Path.Combine(_root, "CryptDrive", "KeeperVault")).FullName;
        var vGone = new VaultProfile
        {
            Id = "vg-" + Guid.NewGuid().ToString("N")[..6],
            Name = "GoneVault",
            EncryptedFolder = "googledrive:gone",
            SyncFolder = syncGone,
            AccountEmail = "gone@example.com"
        };
        var vKeeper = new VaultProfile
        {
            Id = "vk-" + Guid.NewGuid().ToString("N")[..6],
            Name = "KeeperVault",
            EncryptedFolder = "googledrive:keep",
            SyncFolder = syncKeeper,
            AccountEmail = "keeper@example.com",
            AccountSub = "sub-keeper"
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-signedout.json");
        new AppSettings { Vaults = [vGone, vKeeper] }.Save();

        var signedOutIdentity = CryptDriveWindow.SignedOutAccounts(AppSettings.Load().Vaults, registry.Sessions).Single().Identity;
        Task? localDeletion = null;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<Border>(dialog, "RemoveSummary") is not null)
                {
                    AllLogical<Button>(dialog)
                        .Single(b => ElementText(b) == Loc.T("アカウントを削除する"))
                        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    return;
                }
                if (ElementText(dialog).Contains(Loc.T("アカウントを削除しました"), StringComparison.Ordinal))
                {
                    AllLogical<Button>(dialog)
                        .Single(b => ElementText(b) == Loc.T("OK"))
                        .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
            };
            try
            {
                var task = win.RemoveGoogleAccountAsync(null, signedOutIdentity);
                PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(10));
                task.GetAwaiter().GetResult();
                localDeletion = win.LastLocalFolderDeletion;
            }
            finally { win.Close(); }
        });

        Assert.NotNull(localDeletion);
        await localDeletion!.WaitAsync(TimeSpan.FromSeconds(10));

        var remaining = AppSettings.Load().Vaults;
        Assert.Single(remaining);
        Assert.Equal(vKeeper.Id, remaining[0].Id);
        Assert.False(Directory.Exists(syncGone));
        Assert.True(Directory.Exists(syncKeeper));
        Assert.Single(registry.Sessions);
    }

    [Fact]
    public async Task SigningOut_session_is_excluded_from_SignedOutAccounts_and_still_resolves_its_vaults_via_VaultsOfAccount()
    {
        var (registry, active, _, _) = await CreateRegistryWithThreeStatesAsync();
        Assert.True(registry.BeginSignOut(active));
        Assert.Equal(GoogleAccountState.SigningOut, active.State);

        var vaults = new[]
        {
            new VaultProfile { Id = "v-so-1", Name = "One", EncryptedFolder = "googledrive:so1", AccountEmail = "active@example.com", AccountSub = "sub-active" },
            new VaultProfile { Id = "v-so-2", Name = "Two", EncryptedFolder = "googledrive:so2", AccountEmail = "active@example.com" },
            new VaultProfile { Id = "v-other", Name = "Other", EncryptedFolder = "googledrive:other", AccountEmail = "gone@example.com" }
        };

        var signedOut = CryptDriveWindow.SignedOutAccounts(vaults, registry.Sessions);
        Assert.Single(signedOut);
        Assert.Equal("gone@example.com", signedOut[0].Identity.Email);

        var own = CryptDriveWindow.VaultsOfAccount(active, active.Identity, vaults, registry.Sessions);
        Assert.Equal(["v-so-1", "v-so-2"], own.Select(v => v.Id).Order(StringComparer.Ordinal).ToList());
    }

    // ---------------------------------------------------------------- Helpers

    private async Task<(GoogleAccountRegistry Registry, GoogleAccountSession Active, GoogleAccountSession Reauth, string ClientFile)>
        CreateRegistryWithThreeStatesAsync()
    {
        var accountsFolder = Path.Combine(_root, "acc-three");
        var clientFile = Path.Combine(_root, "client-three.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-three","client_secret":"s-three","project_id":"proj-three"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, System.Text.Json.Nodes.JsonNode?)>((TokenReply.Indeterminate, null))
        };
        var active = (await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("active@example.com", "sub-active", "c-three", "a1", "r1", 3600),
            CancellationToken.None)).Session;
        var reauth = (await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("reauth@example.com", "sub-reauth", "c-three", "a2", "r2", 3600),
            CancellationToken.None)).Session;
        reauth.Demote(NeedsReauthReason.GrantRevoked);
        return (registry, active, reauth, clientFile);
    }

    private static void PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background,
                new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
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

    private static string InlineText(Inline inline) => inline switch
    {
        Run run => run.Text,
        Span span => string.Concat(span.Inlines.Select(InlineText)),
        _ => ""
    };

    private static string ElementText(DependencyObject root)
    {
        var sb = new StringBuilder();
        void Walk(DependencyObject node)
        {
            switch (node)
            {
                case TextBlock tb when tb.Inlines.Count > 0:
                    foreach (var inline in tb.Inlines) sb.Append(InlineText(inline));
                    return;
                case TextBlock tb:
                    sb.Append(tb.Text);
                    return;
                case ContentControl { Content: string s }:
                    sb.Append(s);
                    return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                Walk(child);
        }
        Walk(root);
        return sb.ToString();
    }
}
}

// ============================================================================
// Consolidated from: EditionAndAccountTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Localization;
using CryptDrive.Google;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Microsoft.Win32;
using Xunit;

/// <summary>
/// The user's own Google client, the vaults' locations, and the cleanup of what earlier versions put in Explorer's
/// right-click menu.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class EditionAndAccountTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "edition-" + Guid.NewGuid().ToString("N"));

    public EditionAndAccountTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    // ---------------------------------------------------------------- the user's own Google client

    [Fact]
    public void A_desktop_clients_json_is_taken_and_a_web_clients_is_refused_with_what_to_do()
    {
        var (id, secret, project) = GoogleAuth.ReadClientJson("""{"installed":{"client_id":" id-1 ","client_secret":"s","project_id":"p"}}""");
        Assert.Equal(("id-1", "s", "p"), (id, secret, project));
        var web = Assert.Throws<InvalidOperationException>(() => GoogleAuth.ReadClientJson("""{"web":{"client_id":"a","client_secret":"b"}}"""));
        Assert.Contains("デスクトップ アプリ", web.Message);
        Assert.Contains("ウェブ アプリケーション", web.Message);
        Assert.Throws<InvalidOperationException>(() => GoogleAuth.ReadClientJson("""{"type":"service_account"}"""));
        Assert.Throws<InvalidOperationException>(() => GoogleAuth.ReadClientJson("not json"));
    }

    [Fact]
    public void Registering_a_client_keeps_it_for_the_sign_in()
    {
        var file = Path.Combine(_root, "google-client.json");
        GoogleAuth.ClientFileForTesting.Value = file;
        try
        {
            Assert.False(GoogleAuth.HasClient);
            GoogleAuth.RegisterClient("client-id", "client-secret", "my-project");
            Assert.True(GoogleAuth.HasClient);
            Assert.Equal("my-project", GoogleAuth.ClientProject);
            Assert.Equal(("client-id", "client-secret", "my-project"), GoogleAuth.ReadClientJson(File.ReadAllText(file)));
            Assert.Throws<ArgumentException>(() => GoogleAuth.RegisterClient(" ", "x", null));
        }
        finally { GoogleAuth.ClientFileForTesting.Value = null; }
    }

    // ---------------------------------------------------------------- where vaults are

    [Theory]
    [InlineData("googledrive:1AbC_x-9", "googledrive", null, "1AbC_x-9")]
    [InlineData("googledrive:work@example.com:1AbC", "googledrive", "work@example.com", "1AbC")]
    [InlineData(@"C:\vaults\one", "", null, @"C:\vaults\one")]
    [InlineData("memory:3", "memory", null, "3")] // (a cloud this build has no provider for: kept whole, final audit T1-13)
    [InlineData("onedrive:abc", "onedrive", null, "abc")] // (no OneDrive provider in this build: an unsupported location, never a folder of this PC)
    public void A_location_names_its_cloud_its_account_and_its_folder(string location, string scheme, string? account, string folder)
    {
        var parsed = VaultLocation.Parse(location);
        Assert.Equal((scheme, account, folder), (parsed.Scheme, parsed.Account, parsed.Folder));
        Assert.Equal(location, parsed.ToString());
        Assert.Equal(scheme == GoogleDriveProvider.SchemeName, VaultStorage.IsGoogleDrive(location));
    }

    [Fact]
    public void A_provider_added_later_opens_its_own_locations()
    {
        var provider = new TestProvider();
        CloudProviders.Register(provider);
        var location = "testcloud:account-1:folder-9";
        Assert.True(VaultStorage.IsCloud(location));
        Assert.Equal("Test Cloud", VaultStorage.ProviderName(location));
        var storage = VaultStorage.Open(location);
        Assert.Same(storage, VaultStorage.Open(location));
        Assert.Equal(new VaultLocation("testcloud", "account-1", "folder-9"), provider.Opened);
    }

    private sealed class TestProvider : ICloudStorageProvider
    {
        public VaultLocation? Opened;
        public string Scheme => "testcloud";
        public string DisplayName => "Test Cloud";
        public bool IsSignedIn(string? account) => true;

        public IVaultStorage Open(VaultLocation location)
        {
            Opened = location;
            return new LocalVaultStorage(Path.Combine(Path.GetTempPath(), "CryptDriveTestCloud"));
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: GoogleApiSetupGuideTests.cs (6 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Text;
using System.Text.Json;
using CryptDrive.Google;
using CryptDrive.Localization;
using Xunit;

/// <summary>The prompt the window copies for an AI assistant is the one in docs\google-api-setup-guide.md.</summary>
[Collection(LanguageCollection.Name)]
public sealed class GoogleApiSetupGuideTests
{
    private static string Normalize(string text) => text.Replace("\r\n", "\n").Trim();

    [Fact]
    public void The_copied_prompt_is_the_guides()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", GoogleApiSetupGuide.FileName))) folder = folder.Parent;
        Assert.NotNull(folder);
        var guide = Normalize(File.ReadAllText(Path.Combine(folder!.FullName, "docs", GoogleApiSetupGuide.FileName)));
        var prompt = Normalize(GoogleApiSetupGuide.AiPrompt);
        Assert.StartsWith("Google Cloud で、CryptDrive", prompt);
        Assert.Contains("```text\n" + prompt + "\n```", guide);
        Assert.Equal("https://hinatamaxxx.github.io/CryptDrive/" + GoogleApiSetupGuide.HtmlFileName, GoogleApiSetupGuide.OnlineUrl);

        var htmlPath = Path.Combine(folder.FullName, "docs", GoogleApiSetupGuide.HtmlFileName);
        Assert.True(File.Exists(htmlPath), "Browser HTML setup guide is missing");
        var html = Normalize(File.ReadAllText(htmlPath));
        Assert.Contains("https://console.cloud.google.com/projectcreate", html);
        Assert.Contains("https://console.cloud.google.com/apis/library/drive.googleapis.com", html);
        Assert.Contains("https://console.cloud.google.com/auth/clients", html);
        Assert.False(string.IsNullOrWhiteSpace(GoogleApiSetupGuide.PromptPreview));
    }

    /// <summary>
    /// Offline, the guide opens only from docs\ next to CryptDrive.exe or from the repository a source build runs in (the
    /// folder that holds CryptDrive.slnx): a docs\ higher up (C:\docs, which any user of the PC can make) falls back to the web.
    /// </summary>
    [Fact]
    public void The_offline_guide_is_never_taken_from_an_untrusted_ancestor()
    {
        var root = Path.Combine(Path.GetTempPath(), "CryptDriveGuideTests", Guid.NewGuid().ToString("N"));
        try
        {
            // A planted docs\ above an install without its own docs\, and no repository marker: the web URL (null).
            var planted = Path.Combine(root, "docs", GoogleApiSetupGuide.HtmlFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(planted)!);
            File.WriteAllText(planted, "<html>planted</html>");
            var install = Directory.CreateDirectory(Path.Combine(root, "Users", "owner", "Tools", "CryptDrive")).FullName;
            Assert.Null(GoogleApiSetupGuide.ResolveLocalHtml(install));

            // The copy shipped next to CryptDrive.exe is used as it is.
            var shipped = Path.Combine(install, "docs", GoogleApiSetupGuide.HtmlFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(shipped)!);
            File.WriteAllText(shipped, "<html>shipped</html>");
            Assert.Equal(shipped, GoogleApiSetupGuide.ResolveLocalHtml(install));

            // A source build inside a repository (CryptDrive.slnx next to docs\) uses the repository's guide.
            var repository = Directory.CreateDirectory(Path.Combine(root, "repo")).FullName;
            File.WriteAllText(Path.Combine(repository, "CryptDrive.slnx"), "<Solution />");
            var repositoryGuide = Path.Combine(repository, "docs", GoogleApiSetupGuide.HtmlFileName);
            Directory.CreateDirectory(Path.GetDirectoryName(repositoryGuide)!);
            File.WriteAllText(repositoryGuide, "<html>repository</html>");
            var build = Directory.CreateDirectory(Path.Combine(repository, "src", "CryptDrive", "bin", "Release")).FullName;
            Assert.Equal(repositoryGuide, GoogleApiSetupGuide.ResolveLocalHtml(build));

            // A repository marker without its guide stops the search there: nothing above it is trusted.
            File.Delete(repositoryGuide);
            Assert.Null(GoogleApiSetupGuide.ResolveLocalHtml(build));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); }
            catch (IOException) { }
        }
    }

    /// <summary>The web guide's six copyable prompts are the ones the window copies, word for word.</summary>
    [Theory]
    [InlineData("prompt-ja", "ask-ja", "ja", "AI質問用の説明文をコピー")]
    [InlineData("prompt-en", "ask-en", "en", "Copy text for asking an AI")]
    [InlineData("prompt-de", "ask-de", "de", "Text für KI-Nachfrage kopieren")]
    [InlineData("prompt-ko", "ask-ko", "ko", "AI 질문용 설명 복사")]
    [InlineData("prompt-zh-Hans", "ask-zh-Hans", "zh-Hans", "复制 AI 提问说明")]
    [InlineData("prompt-zh-Hant", "ask-zh-Hant", "zh-Hant", "複製 AI 提問說明")]
    public void The_web_guides_prompts_are_the_apps(string promptId, string askId, string lang, string askButtonLabel)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", GoogleApiSetupGuide.HtmlFileName))) folder = folder.Parent;
        Assert.NotNull(folder);
        var html = File.ReadAllText(Path.Combine(folder!.FullName, "docs", GoogleApiSetupGuide.HtmlFileName));
        var match = System.Text.RegularExpressions.Regex.Match(html, "<pre id=\"" + promptId + "\">(.*?)</pre>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(match.Success, $"<pre id=\"{promptId}\"> is missing");
        var expected = GoogleApiSetupGuide.PromptFor(lang);
        Assert.Equal(Normalize(expected), Normalize(System.Net.WebUtility.HtmlDecode(match.Groups[1].Value)));
        // The public guide never points at the private development repository (or the old public name).
        Assert.DoesNotContain("CryptDrive-dev", html);
        Assert.DoesNotContain("CryptDrive-Public", html);

        // Muse runs inside Chrome's sandbox and cannot see local disk paths, so prompts never ask for a full file path.
        Assert.DoesNotContain("フルパス", expected);
        Assert.DoesNotContain("full path", expected, StringComparison.OrdinalIgnoreCase);

        // CryptDrive is not in an AI's training data: the prompt and the text for asking an AI about a screenshot both
        // carry where to read about it and the spec of the client to make.
        var ask = System.Text.RegularExpressions.Regex.Match(html, "<pre class=\"ask\" id=\"" + askId + "\">(.*?)</pre>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(ask.Success, $"<pre class=\"ask\" id=\"{askId}\"> is missing");
        foreach (var text in new[] { expected, System.Net.WebUtility.HtmlDecode(ask.Groups[1].Value) })
        {
            Assert.Contains("https://github.com/hinatamaxxx/CryptDrive", text);
            Assert.Contains("https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md", text);
            Assert.Contains(GoogleApiSetupGuide.OnlineUrl, text);
            Assert.Contains("https://www.googleapis.com/auth/drive", text);
        }
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/", expected);
        Assert.Contains("https://hinatamaxxx.github.io/CryptDrive/privacy.html", expected);
        Assert.Contains("hinatamaxxx.github.io", expected);
        Assert.Contains("https://developers.google.com/workspace/guides/create-credentials", expected);
        Assert.Contains(askButtonLabel, html);

        // GoogleApiSetupGuide.Prompt switches cleanly across all 6 Loc languages.
        try
        {
            Loc.SetForTesting(lang);
            Assert.Equal(expected, GoogleApiSetupGuide.Prompt);
        }
        finally
        {
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public void The_published_ai_prompts_json_matches_every_built_in_language()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "docs", GoogleApiSetupGuide.PromptsFileName))) folder = folder.Parent;
        Assert.NotNull(folder);

        var path = Path.Combine(folder!.FullName, "docs", GoogleApiSetupGuide.PromptsFileName);
        var bytes = File.ReadAllBytes(path);
        // UTF-8 without BOM and well below the app's 256 KB response cap.
        Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF, "docs/ai-prompts.json must be UTF-8 without BOM");
        Assert.True(bytes.Length <= GoogleApiSetupGuide.MaxPromptsBytes);

        using var doc = JsonDocument.Parse(bytes);
        Assert.Equal(GoogleApiSetupGuide.PromptsSchemaMarker, doc.RootElement.GetProperty("schema").GetString());
        var prompts = doc.RootElement.GetProperty("prompts");

        foreach (var (code, _) in Loc.Languages)
        {
            if (string.IsNullOrEmpty(code)) continue;
            Assert.True(prompts.TryGetProperty(code, out var value), $"docs/ai-prompts.json is missing language '{code}'");
            Assert.Equal(Normalize(GoogleApiSetupGuide.PromptFor(code)), Normalize(value.GetString()!));
        }
    }

    [Fact]
    public async Task FetchLatestPromptAsync_returns_remote_update_when_schema_and_language_are_valid()
    {
        const string updatedJa = "更新された最新 Muse プロンプト（Store 再提出なし）";
        Uri? seenUri = null;
        HttpMethod? seenMethod = null;
        var payload = JsonSerializer.Serialize(new
        {
            schema = GoogleApiSetupGuide.PromptsSchemaMarker,
            prompts = new Dictionary<string, string> { ["ja"] = updatedJa, ["en"] = "Updated EN" }
        });
        using var client = new HttpClient(new StubHandler((req, _) =>
        {
            seenUri = req.RequestUri;
            seenMethod = req.Method;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(payload, Encoding.UTF8, "application/json")
            });
        }));

        var actual = await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client);
        Assert.Equal(HttpMethod.Get, seenMethod);
        Assert.Equal(new Uri(GoogleApiSetupGuide.PromptsOnlineUrl), seenUri);
        Assert.Equal(updatedJa, actual);
    }

    [Fact]
    public async Task FetchLatestPromptAsync_falls_back_cleanly_on_errors_timeouts_and_invalid_payloads()
    {
        var expectedJa = GoogleApiSetupGuide.PromptFor("ja");

        // 404 Not Found and 500 Internal Server Error
        foreach (var status in new[] { HttpStatusCode.NotFound, HttpStatusCode.InternalServerError })
        {
            using var client = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(status))));
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }

        // Offline / DNS failure (HttpRequestException)
        using (var client = new HttpClient(new StubHandler((_, _) => throw new HttpRequestException("offline"))))
        {
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }

        // Slow / hanging server exceeding timeout
        using (var client = new HttpClient(new StubHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        })) { Timeout = TimeSpan.FromMilliseconds(80) })
        {
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }

        // Captive portal HTML, JSON missing schema, wrong schema, missing "ja" (with "en" present), blank string, NUL char, oversized prompt
        var invalidBodies = new[]
        {
            "<html><body>Wi-Fi Login</body></html>",
            """{"prompts":{"ja":"no schema"}}""",
            """{"schema":"wrong-schema","prompts":{"ja":"wrong schema"}}""",
            JsonSerializer.Serialize(new { schema = GoogleApiSetupGuide.PromptsSchemaMarker, prompts = new Dictionary<string, string> { ["en"] = "Remote EN only" } }),
            JsonSerializer.Serialize(new { schema = GoogleApiSetupGuide.PromptsSchemaMarker, prompts = new Dictionary<string, string> { ["ja"] = "   " } }),
            JsonSerializer.Serialize(new { schema = GoogleApiSetupGuide.PromptsSchemaMarker, prompts = new Dictionary<string, string> { ["ja"] = "has\0nul" } }),
            JsonSerializer.Serialize(new { schema = GoogleApiSetupGuide.PromptsSchemaMarker, prompts = new Dictionary<string, string> { ["ja"] = new('a', GoogleApiSetupGuide.MaxSinglePromptChars + 1) } })
        };
        foreach (var body in invalidBodies)
        {
            using var client = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            })));
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }

        // Oversized response (> 256 KB) both with Content-Length and chunked stream without Content-Length
        var huge = new string('x', GoogleApiSetupGuide.MaxPromptsBytes + 1024);
        using (var client = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(huge, Encoding.UTF8, "application/json")
        }))))
        {
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }
        using (var client = new HttpClient(new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StreamContent(new MemoryStream(Encoding.UTF8.GetBytes(huge)))
        }))))
        {
            Assert.Equal(expectedJa, await GoogleApiSetupGuide.FetchLatestPromptAsync("ja", client));
        }
    }

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            send(request, cancellationToken);
    }
}
}

// ============================================================================
// Consolidated from: SisterClientSharingTests.cs (7 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Unit and real-WPF layout tests for sister-app (<c>PlainDrive</c>) Google OAuth client sharing:
/// read-only detection, first-run prompt ("有効にする" / "あとで" / "別のキーを設定…"), restart bypass,
/// and 1-click activation from Account, Onboarding bar, and Setup Wizard (both unlicensed and licensed).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class SisterClientSharingTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "sister-client", Guid.NewGuid().ToString("N"));
    private readonly List<string> _junctions = [];

    public SisterClientSharingTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        StoreLicense.LicensedForTesting.Value = null;
        StoreLicense.ResetForTesting();
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.VerifyClientForTesting.Value = null;
        GoogleAuth.SisterClientCandidatesForTesting.Value = null;
        CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = false;
        CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = false;
        CryptDriveWindow.PickClientJsonForTesting = null;
        Dialogs.ShowForTesting = null;
        NativeUnlock.ForgetSessionForTesting(DemoVault.Profile);
        Loc.SetForTesting(Loc.Source);
        foreach (var junction in _junctions)
        {
            try { if (Directory.Exists(junction)) Directory.Delete(junction, recursive: false); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static string DesktopClientJson(string clientId, string secret, string? project = "plain-proj")
    {
        var projectPart = project is null ? "" : $",\"project_id\":\"{project}\"";
        return $"{{\"installed\":{{\"client_id\":\"{clientId}\",\"client_secret\":\"{secret}\"{projectPart}}}}}";
    }

    private string WriteFile(string relativePath, string content, DateTime? lastWriteUtc = null)
    {
        var full = Path.Combine(_root, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
        if (lastWriteUtc is { } ts) File.SetLastWriteTimeUtc(full, ts);
        return full;
    }

    private string CreateDirectoryJunction(string junctionRelativePath, string targetDir)
    {
        var junctionPath = Path.Combine(_root, junctionRelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(junctionPath)!);
        var psi = new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junctionPath}\" \"{targetDir}\"")
        {
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        using var proc = Process.Start(psi)!;
        proc.WaitForExit(5000);
        Assert.Equal(0, proc.ExitCode);
        Assert.True((File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0);
        _junctions.Add(junctionPath);
        return junctionPath;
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
        All<T>(root).Single(element => System.Windows.Automation.AutomationProperties.GetAutomationId(element) == id);

    private static string Words(Button button) => button.Content switch
    {
        string text => text,
        TextBlock tb => tb.Text,
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };

    private static void Press(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static void Pump(Dispatcher dispatcher)
    {
        var frame = new DispatcherFrame();
        dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
        Dispatcher.PushFrame(frame);
    }

    private static void PumpUntil(Dispatcher dispatcher, Func<bool> done, string reason = "condition did not settle in time")
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (!done() && DateTime.UtcNow < deadline)
            Pump(dispatcher);
        Assert.True(done(), reason);
    }

    private static void ShowOffscreen(Window window)
    {
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20000;
        window.Top = -20000;
        if (Application.Current is null) window.FontSize = 14;
        window.Show();
        window.UpdateLayout();
    }

    // ---------------------------------------------------------------- 1. Detection, priority, filtering, security boundaries

    [Fact]
    public void TryFindSisterClient_detects_msix_and_roaming_prefers_newest_skips_web_oversized_reparse_and_same_client()
    {
        var ownClientFile = Path.Combine(_root, "cryptdrive", "google-client.json");
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cryptdrive", "settings.json");

        // Test isolation guard: without SisterClientCandidatesForTesting, never probes real user folders.
        Assert.Empty(GoogleAuth.SisterClientCandidatePaths());
        Assert.Null(GoogleAuth.TryFindSisterClient());

        // 1. MSIX LocalCache\Roaming candidate alone
        var msixPath = WriteFile(
            @"Local\Packages\hinatamaxxx.PlainDrive_5ge8cg72y6bre\LocalCache\Roaming\PlainDrive\google-client.json",
            DesktopClientJson("msix-id.apps.googleusercontent.com", "msix-secret", "msix-proj"),
            new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc));
        var roamingPath = Path.Combine(_root, @"Roaming\PlainDrive\google-client.json");

        GoogleAuth.SisterClientCandidatesForTesting.Value = [msixPath, roamingPath];
        var foundMsix = GoogleAuth.TryFindSisterClient();
        Assert.NotNull(foundMsix);
        Assert.Equal("PlainDrive", foundMsix!.AppName);
        Assert.Equal(Path.GetFullPath(msixPath), foundMsix.SourcePath);
        Assert.Equal("msix-id.apps.googleusercontent.com", foundMsix.Id);
        Assert.Equal("msix-secret", foundMsix.Secret);
        Assert.Equal("msix-proj", foundMsix.Project);

        // 2. Unpackaged %APPDATA% candidate newer than MSIX -> prefers unpackaged
        WriteFile(
            @"Roaming\PlainDrive\google-client.json",
            DesktopClientJson("roaming-id.apps.googleusercontent.com", "roaming-secret", "roaming-proj"),
            new DateTime(2026, 6, 2, 12, 0, 0, DateTimeKind.Utc));
        var foundNewerRoaming = GoogleAuth.TryFindSisterClient();
        Assert.NotNull(foundNewerRoaming);
        Assert.Equal("roaming-id.apps.googleusercontent.com", foundNewerRoaming!.Id);
        Assert.Equal("roaming-proj", foundNewerRoaming.Project);

        // 3. Make MSIX newer -> prefers MSIX
        File.SetLastWriteTimeUtc(msixPath, new DateTime(2026, 6, 3, 12, 0, 0, DateTimeKind.Utc));
        var foundNewerMsix = GoogleAuth.TryFindSisterClient();
        Assert.NotNull(foundNewerMsix);
        Assert.Equal("msix-id.apps.googleusercontent.com", foundNewerMsix!.Id);

        // 4. Web client JSON, empty file, and >64 KiB file are all skipped while valid fallback is picked
        var webPath = WriteFile(
            @"web\google-client.json",
            """{"web":{"client_id":"web-id.apps.googleusercontent.com","client_secret":"web-secret","project_id":"web-proj"}}""",
            new DateTime(2026, 7, 1, 0, 0, 0, DateTimeKind.Utc));
        var emptyPath = WriteFile(
            @"empty\google-client.json",
            "",
            new DateTime(2026, 7, 2, 0, 0, 0, DateTimeKind.Utc));
        var oversizedPath = WriteFile(
            @"oversized\google-client.json",
            DesktopClientJson("huge-id.apps.googleusercontent.com", "huge-secret", new string('a', 70 * 1024)),
            new DateTime(2026, 7, 3, 0, 0, 0, DateTimeKind.Utc));

        GoogleAuth.SisterClientCandidatesForTesting.Value = [webPath, emptyPath, oversizedPath];
        Assert.Null(GoogleAuth.TryFindSisterClient());

        GoogleAuth.SisterClientCandidatesForTesting.Value = [webPath, emptyPath, oversizedPath, roamingPath];
        var fallback = GoogleAuth.TryFindSisterClient();
        Assert.NotNull(fallback);
        Assert.Equal("roaming-id.apps.googleusercontent.com", fallback!.Id);

        // 5. ReparsePoint (directory junction) is rejected even if newer
        var realTargetDir = Path.Combine(_root, "junction-target");
        Directory.CreateDirectory(realTargetDir);
        var realTargetFile = Path.Combine(realTargetDir, "google-client.json");
        File.WriteAllText(realTargetFile, DesktopClientJson("junction-id.apps.googleusercontent.com", "junction-secret", "junction-proj"));
        File.SetLastWriteTimeUtc(realTargetFile, new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc));

        var junctionDir = CreateDirectoryJunction(@"junction-link\PlainDrive", realTargetDir);
        var junctionFile = Path.Combine(junctionDir, "google-client.json");

        GoogleAuth.SisterClientCandidatesForTesting.Value = [junctionFile];
        Assert.Null(GoogleAuth.TryFindSisterClient());

        GoogleAuth.SisterClientCandidatesForTesting.Value = [junctionFile, roamingPath];
        var safeAfterJunction = GoogleAuth.TryFindSisterClient();
        Assert.NotNull(safeAfterJunction);
        Assert.Equal("roaming-id.apps.googleusercontent.com", safeAfterJunction!.Id);

        // 6. Own ClientFile path is skipped, and same Client ID already registered suppresses proposal when excludeRegisteredClient=true
        GoogleAuth.RegisterClient("roaming-id.apps.googleusercontent.com", "roaming-secret", "roaming-proj");
        GoogleAuth.SisterClientCandidatesForTesting.Value = [ownClientFile, roamingPath];
        Assert.Null(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));
        var included = GoogleAuth.TryFindSisterClient(excludeRegisteredClient: false);
        Assert.NotNull(included);
        Assert.Equal("roaming-id.apps.googleusercontent.com", included!.Id);
    }

    // ---------------------------------------------------------------- 2. First-run popup -> error retry -> "有効にする" & "別のキーを設定…"

    [Fact]
    public void First_run_sister_prompt_renders_cleanly_retries_after_error_and_enables_client()
    {
        var ownClientFile = Path.Combine(_root, "first-run", "google-client.json");
        var settingsPath = Path.Combine(_root, "first-run", "settings.json");
        var sisterPath = WriteFile(
            @"first-run\PlainDrive\google-client.json",
            DesktopClientJson("sister-enable-id.apps.googleusercontent.com", "sister-enable-secret", "plain-live"));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;
        CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = true;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var main = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            try
            {
                var verifyCalls = 0;
                var shouldFail = true;
                var verifyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseVerify = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

                GoogleAuth.VerifyClientForTesting.Value = async (id, secret, _) =>
                {
                    verifyCalls++;
                    Assert.Equal("sister-enable-id.apps.googleusercontent.com", id);
                    Assert.Equal("sister-enable-secret", secret);
                    if (shouldFail)
                    {
                        verifyStarted.TrySetResult();
                        await releaseVerify.Task;
                        throw new IOException("Simulated offline network failure");
                    }
                    await Task.Yield();
                };

                var sawPrompt = false;
                var sawErrorDialog = false;
                var blockedCloseWhileVerifying = false;

                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    if (id == "SisterClientPromptDialog")
                    {
                        sawPrompt = true;
                        ShowOffscreen(dlg);

                        var otherLink = ById<Button>(dlg, "SisterPromptOtherKeyLink");
                        var laterBtn = ById<Button>(dlg, "SisterPromptLaterButton");
                        var enableBtn = ById<Button>(dlg, "SisterPromptEnableButton");

                        // Real WPF layout assertions: non-zero widths, no clipping, no overlap inside 540 DIP dialog.
                        Assert.True(otherLink.ActualWidth > 40, $"otherLink ActualWidth={otherLink.ActualWidth}");
                        Assert.True(laterBtn.ActualWidth > 50, $"laterBtn ActualWidth={laterBtn.ActualWidth}");
                        Assert.True(enableBtn.ActualWidth > 50, $"enableBtn ActualWidth={enableBtn.ActualWidth}");

                        DependencyObject? parent = LogicalTreeHelper.GetParent(otherLink);
                        while (parent is not null and not Border) parent = LogicalTreeHelper.GetParent(parent);
                        var footer = Assert.IsType<Border>(parent);
                        var laterRight = laterBtn.TranslatePoint(new Point(laterBtn.ActualWidth, 0), footer).X;
                        var linkLeft = otherLink.TranslatePoint(new Point(0, 0), footer).X;
                        var linkRight = otherLink.TranslatePoint(new Point(otherLink.ActualWidth, 0), footer).X;
                        var enableLeft = enableBtn.TranslatePoint(new Point(0, 0), footer).X;
                        var enableRight = enableBtn.TranslatePoint(new Point(enableBtn.ActualWidth, 0), footer).X;
                        footer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

                        Assert.True(footer.DesiredSize.Width <= dlg.Width, $"Footer desired {footer.DesiredSize.Width} > dialog width {dlg.Width}");
                        Assert.True(linkLeft - laterRight >= 8, $"Overlap/tight gap between back button and aside link: {linkLeft - laterRight}");
                        Assert.True(enableLeft - linkRight >= 8, $"Overlap/tight gap between aside link and enable button: {enableLeft - linkRight}");
                        Assert.True(enableRight <= dlg.Width - 16, $"Enable button clips right edge: {enableRight} vs {dlg.Width}");

                        // 1st click: verification in-flight disables controls and blocks Closing, then fails -> stays open & re-enables.
                        Press(enableBtn);
                        PumpUntil(dlg.Dispatcher, () => verifyStarted.Task.IsCompleted, "verify did not start");
                        Assert.Equal("確認中…", Words(enableBtn));
                        Assert.False(enableBtn.IsEnabled);
                        Assert.False(laterBtn.IsEnabled);
                        Assert.False(otherLink.IsEnabled);

                        dlg.Close();
                        blockedCloseWhileVerifying = dlg.IsVisible;

                        releaseVerify.TrySetResult();
                        PumpUntil(dlg.Dispatcher, () => sawErrorDialog && enableBtn.IsEnabled, "error recovery did not finish");

                        Assert.True(dlg.IsVisible, "Prompt must stay open after verification error");
                        Assert.False(GoogleAuth.HasClient);
                        Assert.Equal("有効にする", Words(enableBtn));
                        Assert.True(laterBtn.IsEnabled);
                        Assert.True(otherLink.IsEnabled);

                        // 2nd click: verification succeeds -> registers client and closes prompt.
                        shouldFail = false;
                        Press(enableBtn);
                        PumpUntil(dlg.Dispatcher, () => !dlg.IsVisible, "prompt did not close after successful verification");
                    }
                    else
                    {
                        Assert.Equal("接続キーを確認できませんでした", dlg.Title);
                        sawErrorDialog = true;
                        dlg.Close();
                    }
                };

                // First launch opens the main window directly without auto-popping the sister prompt.
                main.ShowInitialSetupOrMainWindow();
                Assert.False(sawPrompt);
                Assert.True(main.IsVisible);

                // Explicit PromptSisterClientStartupDialog still renders cleanly, retries after error, and enables the client.
                var sister = Assert.IsType<GoogleAuth.SisterClientInfo>(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));
                var outcome = main.PromptSisterClientStartupDialog(sister);

                Assert.Equal(CryptDriveWindow.SisterClientPromptOutcome.Enabled, outcome);
                Assert.True(sawPrompt);
                Assert.True(blockedCloseWhileVerifying);
                Assert.True(sawErrorDialog);
                Assert.Equal(2, verifyCalls);
                Assert.True(GoogleAuth.HasClient);
                Assert.Equal("sister-enable-id.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                Assert.Equal("plain-live", GoogleAuth.ClientProject);
                Assert.Equal("", AppSettings.Load().DismissedSisterClientId);
                Assert.True(main.IsVisible);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void First_run_sister_prompt_other_key_link_remembers_dismissal_and_opens_setup_wizard()
    {
        var ownClientFile = Path.Combine(_root, "other-key", "google-client.json");
        var settingsPath = Path.Combine(_root, "other-key", "settings.json");
        var sisterPath = WriteFile(
            @"other-key\PlainDrive\google-client.json",
            DesktopClientJson("sister-other-id.apps.googleusercontent.com", "sister-other-secret", "plain-other"));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;
        CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = true;

        WindowPagesTests.OnSta(() =>
        {
            var main = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            try
            {
                var sequence = new List<string>();
                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    if (id == "SisterClientPromptDialog")
                    {
                        sequence.Add("SisterPrompt");
                        Press(ById<Button>(dlg, "SisterPromptOtherKeyLink"));
                    }
                    else if (dlg.Title == Loc.T("Google ドライブの接続設定"))
                    {
                        sequence.Add("SetupWizard");
                        Assert.NotNull(ById<Button>(dlg, "WizardChoiceImportSisterJson"));
                        dlg.Close();
                    }
                    else
                    {
                        dlg.Close();
                    }
                };

                var sister = Assert.IsType<GoogleAuth.SisterClientInfo>(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));
                var outcome = main.PromptSisterClientStartupDialog(sister);
                Assert.Equal(CryptDriveWindow.SisterClientPromptOutcome.ConfigureOther, outcome);
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);

                Assert.Equal(["SisterPrompt", "SetupWizard"], sequence);
                Assert.Equal("sister-other-id.apps.googleusercontent.com", AppSettings.Load().DismissedSisterClientId);
                Assert.False(GoogleAuth.HasClient);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    // ---------------------------------------------------------------- 3. "あとで" -> browse demo/settings -> restart normal launch -> 1-click activation

    [Theory]
    [InlineData(false, false)] // Unlicensed + "あとで" button
    [InlineData(false, true)]  // Unlicensed + window × close
    [InlineData(true, false)]  // Licensed + "あとで" button
    public void Defer_sister_prompt_allows_browsing_bypasses_restart_popup_and_activates_from_account_and_onboarding(
        bool isLicensed, bool closeViaX)
    {
        var caseName = $"defer-{(isLicensed ? "paid" : "trial")}-{(closeViaX ? "x" : "btn")}";
        var ownClientFile = Path.Combine(_root, caseName, "google-client.json");
        var settingsPath = Path.Combine(_root, caseName, "settings.json");
        var sisterPath = WriteFile(
            $@"{caseName}\PlainDrive\google-client.json",
            DesktopClientJson("sister-defer-id.apps.googleusercontent.com", "sister-defer-secret", "plain-defer"));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = isLicensed;
        GoogleAuth.VerifyClientForTesting.Value = (_, _, _) => Task.CompletedTask;
        CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = true;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            CryptDriveWindow? first = null;
            CryptDriveWindow? restarted = null;
            try
            {
                // 1) First launch: shows SisterClientPromptDialog, user clicks "あとで" or closes with × (no confirm dialog).
                first = new CryptDriveWindow(_ => null, () => [])
                {
                    ThemeMode = ThemeMode.Light,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000
                };

                var firstDialogs = new List<string>();
                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    firstDialogs.Add(id);
                    if (id == "SisterClientPromptDialog")
                    {
                        if (closeViaX) dlg.Close();
                        else Press(ById<Button>(dlg, "SisterPromptLaterButton"));
                    }
                    else
                    {
                        dlg.Close();
                    }
                };

                first.ShowInitialSetupOrMainWindow();

                static void AssertAllNavButtonsEnabled(CryptDriveWindow window)
                {
                    var navButtons = All<Button>(window).Where(b => b.Tag is CryptDriveWindow.Page).ToList();
                    Assert.Equal(5, navButtons.Count);
                    Assert.Contains(navButtons, b => (CryptDriveWindow.Page)b.Tag == CryptDriveWindow.Page.Account);
                    Assert.Contains(navButtons, b => (CryptDriveWindow.Page)b.Tag == CryptDriveWindow.Page.General);
                    Assert.All(navButtons, b => Assert.True(b.IsEnabled, $"Nav button for {b.Tag} should be enabled"));
                }

                // First launch opens the main window directly with zero upfront popups and all 5 nav tabs unlocked.
                Assert.Empty(firstDialogs);
                Assert.True(first.IsVisible);
                Assert.False(GoogleAuth.HasClient);
                AssertAllNavButtonsEnabled(first);

                // Explicitly dismissing SisterClientPromptDialog still remembers DismissedSisterClientId.
                var sisterInfo = Assert.IsType<GoogleAuth.SisterClientInfo>(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));
                var deferOutcome = first.PromptSisterClientStartupDialog(sisterInfo);
                Assert.Equal(CryptDriveWindow.SisterClientPromptOutcome.Deferred, deferOutcome);
                Assert.Equal(["SisterClientPromptDialog"], firstDialogs);
                Assert.Equal("sister-defer-id.apps.googleusercontent.com", AppSettings.Load().DismissedSisterClientId);
                AssertAllNavButtonsEnabled(first);

                // Browse demo vault & settings pages cleanly without popup interruption.
                var vaultsFirst = first.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                if (!isLicensed)
                {
                    Assert.NotNull(ById<Border>(vaultsFirst, "DemoVaultCard"));
                    Assert.NotNull(ById<Button>(vaultsFirst, "OnboardingImportSisterClientButton"));
                }
                var generalFirst = first.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                Assert.NotNull(generalFirst);

                first.AllowClose = true;
                first.Close();
                first = null;

                // 2) App restart (brand-new window instance): no popup at all — opens normal main window directly.
                restarted = new CryptDriveWindow(_ => null, () => [])
                {
                    ThemeMode = ThemeMode.Light,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000
                };

                // Production NeedsInitialSetupFirst check (no dialog stub, no test bypass).
                Dialogs.ShowForTesting = null;
                CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = false;
                Assert.True(restarted.IsSisterSetupDeferred);
                Assert.False(restarted.NeedsInitialSetupFirst);

                var restartDialogCount = 0;
                CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = true;
                Dialogs.ShowForTesting = dlg =>
                {
                    restartDialogCount++;
                    dlg.Close();
                };

                restarted.ShowInitialSetupOrMainWindow();
                Pump(restarted.Dispatcher);

                Assert.Equal(0, restartDialogCount);
                Assert.True(restarted.IsVisible);
                AssertAllNavButtonsEnabled(restarted);

                // 3) Real WPF layout verification on Account page (DirectGoogleConnectCard) and Vaults onboarding bar.
                void AssertPageFitsWidth(CryptDriveWindow.Page page, double windowWidth, params string[] buttonIds)
                {
                    var host = new Window
                    {
                        Width = windowWidth,
                        Height = 620,
                        ThemeMode = ThemeMode.Light,
                        Content = restarted.BuildPageForTesting(page, windowWidth)
                    };
                    ShowOffscreen(host);
                    try
                    {
                        var contentRoot = Assert.IsAssignableFrom<FrameworkElement>(host.Content);
                        foreach (var btnId in buttonIds)
                        {
                            var btn = ById<Button>(contentRoot, btnId);
                            Assert.True(btn.ActualWidth > 50, $"{page}@{windowWidth}: {btnId} ActualWidth={btn.ActualWidth}");
                            var rightEdge = btn.TranslatePoint(new Point(btn.ActualWidth, 0), contentRoot).X;
                            Assert.True(rightEdge <= contentRoot.ActualWidth + 1,
                                $"{page}@{windowWidth}: {btnId} overflows right edge ({rightEdge:0.0} > {contentRoot.ActualWidth:0.0})");
                        }
                    }
                    finally
                    {
                        host.Close();
                    }
                }

                AssertPageFitsWidth(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth, "ImportSisterGoogleClientButton", "OpenGoogleSetupWizardButton");
                AssertPageFitsWidth(CryptDriveWindow.Page.Account, 680, "ImportSisterGoogleClientButton", "OpenGoogleSetupWizardButton");
                if (!isLicensed)
                {
                    AssertPageFitsWidth(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth, "PurchaseLicenseButton", "OnboardingImportSisterClientButton", "OnboardingOpenSetupWizardButton", "RefreshLicenseButton");
                    AssertPageFitsWidth(CryptDriveWindow.Page.Vaults, 680, "PurchaseLicenseButton", "OnboardingImportSisterClientButton", "OnboardingOpenSetupWizardButton", "RefreshLicenseButton");
                }

                // 4) 1-click activation from Account page ("ImportSisterGoogleClientButton") or Onboarding bar.
                var triggerPage = isLicensed
                    ? restarted.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth)
                    : restarted.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var activateBtn = isLicensed
                    ? ById<Button>(triggerPage, "ImportSisterGoogleClientButton")
                    : ById<Button>(triggerPage, "OnboardingImportSisterClientButton");

                Press(activateBtn);
                PumpUntil(restarted.Dispatcher, () => GoogleAuth.HasClient, "1-click sister client activation did not complete");

                Assert.Equal("sister-defer-id.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                Assert.Equal("plain-defer", GoogleAuth.ClientProject);
                Assert.Equal("", AppSettings.Load().DismissedSisterClientId);

                // After activation, Account page switches to registered state and no longer offers sister import.
                var accountAfter = restarted.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                Assert.DoesNotContain(All<Button>(accountAfter), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ImportSisterGoogleClientButton");
                if (isLicensed)
                    Assert.NotNull(ById<Button>(accountAfter, "SignInGoogleButton"));
                else
                    Assert.NotNull(ById<Button>(accountAfter, "ExportGoogleClient"));
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                if (first is not null) { first.AllowClose = true; first.Close(); }
                if (restarted is not null) { restarted.AllowClose = true; restarted.Close(); }
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Setup_wizard_choice_view_activates_sister_client_with_retry_on_error_and_clean_layout(bool isLicensed)
    {
        var caseName = isLicensed ? "wizard-paid" : "wizard-trial";
        var ownClientFile = Path.Combine(_root, caseName, "google-client.json");
        var settingsPath = Path.Combine(_root, caseName, "settings.json");
        var sisterPath = WriteFile(
            $@"{caseName}\PlainDrive\google-client.json",
            DesktopClientJson("sister-wiz-id.apps.googleusercontent.com", "sister-wiz-secret", "plain-wiz"));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings { DismissedSisterClientId = "sister-wiz-id.apps.googleusercontent.com" }.Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = isLicensed;

        var pickDialogOpened = false;
        CryptDriveWindow.PickClientJsonForTesting = _ =>
        {
            pickDialogOpened = true;
            return null;
        };

        var verifyAttempt = 0;
        GoogleAuth.VerifyClientForTesting.Value = (_, _, _) =>
        {
            verifyAttempt++;
            if (verifyAttempt == 1)
                return Task.FromException(new IOException("Temporary connectivity error"));
            return Task.CompletedTask;
        };

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var main = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
            try
            {
                Dialogs.ShowForTesting = dlg =>
                {
                    ShowOffscreen(dlg);
                    try
                    {
                        // Real WPF layout check for WizardChoiceImportSisterJson inside actionBandContent.
                        var sisterBtn = ById<Button>(dlg, "WizardChoiceImportSisterJson");
                        Assert.True(sisterBtn.ActualWidth > 100, $"WizardChoiceImportSisterJson ActualWidth={sisterBtn.ActualWidth}");
                        var rightEdge = sisterBtn.TranslatePoint(new Point(sisterBtn.ActualWidth, 0), dlg).X;
                        Assert.True(rightEdge <= dlg.Width - 16, $"WizardChoiceImportSisterJson overflows: {rightEdge} > {dlg.Width}");

                        // 1st click fails -> shows VerifyRetrySisterButton ("もう一度試す"), NOT file picker.
                        Press(sisterBtn);
                        PumpUntil(dlg.Dispatcher,
                            () => All<Button>(dlg).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "VerifyRetrySisterButton"),
                            "VerifyRetrySisterButton did not appear on sister verify failure");

                        var retryBtn = ById<Button>(dlg, "VerifyRetrySisterButton");
                        Assert.Equal("もう一度試す", Words(retryBtn));
                        Assert.False(pickDialogOpened);
                        Assert.False(GoogleAuth.HasClient);

                        // Retry succeeds -> registers client, clears DismissedSisterClientId, shows WizardDoneOkButton.
                        Press(retryBtn);
                        PumpUntil(dlg.Dispatcher,
                            () => All<Button>(dlg).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardDoneOkButton"),
                            "WizardDoneOkButton did not appear on retry success");

                        var doneBtn = ById<Button>(dlg, "WizardDoneOkButton");
                        Assert.Equal(isLicensed ? "OK" : "完了（アプリを試す）", Words(doneBtn));
                        Assert.False(pickDialogOpened);
                    }
                    finally
                    {
                        dlg.Close();
                    }
                };

                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);

                Assert.Equal(2, verifyAttempt);
                Assert.True(GoogleAuth.HasClient);
                Assert.Equal("sister-wiz-id.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                Assert.Equal("plain-wiz", GoogleAuth.ClientProject);
                Assert.Equal("", AppSettings.Load().DismissedSisterClientId);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void Account_page_one_click_activation_works_while_unlicensed_and_clears_dismissal()
    {
        var ownClientFile = Path.Combine(_root, "acct-unlicensed", "google-client.json");
        var settingsPath = Path.Combine(_root, "acct-unlicensed", "settings.json");
        var sisterPath = WriteFile(
            @"acct-unlicensed\PlainDrive\google-client.json",
            DesktopClientJson("sister-acct-id.apps.googleusercontent.com", "sister-acct-secret", "plain-acct"));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings { DismissedSisterClientId = "sister-acct-id.apps.googleusercontent.com" }.Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;
        GoogleAuth.VerifyClientForTesting.Value = (_, _, _) => Task.CompletedTask;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var main = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
            try
            {
                Dialogs.ShowForTesting = dlg => dlg.Close();
                var accountPage = main.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                var importBtn = ById<Button>(accountPage, "ImportSisterGoogleClientButton");
                Assert.Equal("PlainDrive の接続キー（JSON）を有効にする", Words(importBtn));

                Press(importBtn);
                PumpUntil(main.Dispatcher, () => GoogleAuth.HasClient, "Account page sister activation did not complete");

                Assert.Equal("sister-acct-id.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                Assert.Equal("", AppSettings.Load().DismissedSisterClientId);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Theory]
    [InlineData(false)] // Licensed + "あとで" button
    [InlineData(true)]  // Licensed + window × close
    public void Licensed_defer_sister_prompt_reprompts_when_sister_client_updates_after_window_reopen(bool closeViaX)
    {
        var caseName = $"licensed-defer-update-{(closeViaX ? "x" : "btn")}";
        var ownClientFile = Path.Combine(_root, caseName, "google-client.json");
        var settingsPath = Path.Combine(_root, caseName, "settings.json");
        var sisterPath = WriteFile(
            $@"{caseName}\PlainDrive\google-client.json",
            DesktopClientJson("client-A.apps.googleusercontent.com", "secret-A", "plain-A"),
            new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc));

        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = ownClientFile;
        GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterPath];
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = true;
        CryptDriveWindow.AllowInitialSetupWithDialogStubForTesting.Value = true;

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var main = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };

            try
            {
                static void AssertAllNavButtonsEnabled(CryptDriveWindow window)
                {
                    var navButtons = All<Button>(window).Where(b => b.Tag is CryptDriveWindow.Page).ToList();
                    Assert.Equal(5, navButtons.Count);
                    Assert.All(navButtons, b => Assert.True(b.IsEnabled, $"Nav button for {b.Tag} should be enabled"));
                }

                static bool CheckShouldAutoShow(CryptDriveWindow window)
                {
                    var prevAct = window.ShowActivated;
                    var prevTaskbar = window.ShowInTaskbar;
                    window.ShowActivated = true;
                    window.ShowInTaskbar = true;
                    try { return window.ShouldAutoShowGoogleSetupWizard(); }
                    finally
                    {
                        window.ShowActivated = prevAct;
                        window.ShowInTaskbar = prevTaskbar;
                    }
                }

                var shownDialogs = new List<string>();
                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    shownDialogs.Add(id);
                    if (id == "SisterClientPromptDialog")
                    {
                        if (closeViaX) dlg.Close();
                        else Press(ById<Button>(dlg, "SisterPromptLaterButton"));
                    }
                    else
                    {
                        dlg.Close();
                    }
                };

                // 1) Initial licensed launch opens the main window directly with ZERO upfront popups and all 5 tabs enabled.
                main.ShowInitialSetupOrMainWindow();
                Assert.Empty(shownDialogs);
                Assert.True(main.IsVisible);
                Assert.False(main.NeedsInitialSetupFirst);
                Assert.False(CheckShouldAutoShow(main));
                AssertAllNavButtonsEnabled(main);

                // Explicit sister prompt dismissal records client-A.
                var sisterA = Assert.IsType<GoogleAuth.SisterClientInfo>(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));
                var outcomeA = main.PromptSisterClientStartupDialog(sisterA);
                Assert.Equal(CryptDriveWindow.SisterClientPromptOutcome.Deferred, outcomeA);
                Assert.Equal(["SisterClientPromptDialog"], shownDialogs);
                Assert.True(main.IsSisterSetupDeferred);
                Assert.False(main.NeedsInitialSetupFirst);
                Assert.False(CheckShouldAutoShow(main));
                AssertAllNavButtonsEnabled(main);

                // 2) Close (hide) and reopen while sister key is still client-A -> no popup, stays deferred, all tabs enabled.
                shownDialogs.Clear();
                main.Close(); // AllowClose == false -> hides window
                Assert.False(main.IsVisible);
                Assert.False(main.NeedsInitialSetupFirst);

                main.ShowInitialSetupOrMainWindow();
                Pump(main.Dispatcher);
                Assert.Empty(shownDialogs);
                Assert.True(main.IsVisible);
                Assert.False(main.NeedsInitialSetupFirst);
                Assert.False(CheckShouldAutoShow(main));
                AssertAllNavButtonsEnabled(main);

                // 3) Sister app switches to a new client-B -> IsSisterSetupDeferred clears, while startup still opens the main window directly without auto-popping.
                WriteFile(
                    $@"{caseName}\PlainDrive\google-client.json",
                    DesktopClientJson("client-B.apps.googleusercontent.com", "secret-B", "plain-B"),
                    new DateTime(2026, 12, 21, 10, 0, 0, DateTimeKind.Utc));

                main.Close();
                Assert.False(main.IsVisible);
                Assert.False(main.IsSisterSetupDeferred);
                Assert.False(main.NeedsInitialSetupFirst);

                main.ShowInitialSetupOrMainWindow();
                Assert.Empty(shownDialogs);
                Assert.True(main.IsVisible);
                Assert.False(CheckShouldAutoShow(main));
                AssertAllNavButtonsEnabled(main);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                main.AllowClose = true;
                main.Close();
            }
        });
    }
}
}

// ============================================================================
// Consolidated from: TransferQueueTests.cs (16 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Crypto;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// The direct upload's preparation that runs without a window (the destination folder in the vault), and pausing a
/// transfer: <see cref="TransferJob.Pause"/>, <see cref="TransferJob.Resume"/> and <see cref="TransferJob.Cancel"/> on the
/// streams the queue reads through.
/// </summary>
public sealed class TransferQueueTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveTransferQueueTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void SizesReadLikeExplorers()
    {
        Assert.Equal("0 KB", FileSizes.Format(0));
        Assert.Equal("1 KB", FileSizes.Format(1));
        Assert.Equal("2 KB", FileSizes.Format(1025));
        Assert.Equal("10.0 GB", FileSizes.Format(10L * 1024 * 1024 * 1024));
    }

    /// <summary>What moves (the flyout's lines, the transfer window's items left) reads as Windows' copy dialog: three figures.</summary>
    [Fact]
    public void AmountsMovingReadInThreeFigures()
    {
        Assert.Equal("0 B", FileSizes.Short(0));
        Assert.Equal("500 B", FileSizes.Short(500));
        Assert.Equal("1.00 KB", FileSizes.Short(1024));
        Assert.Equal("12.5 KB", FileSizes.Short(12_800));
        Assert.Equal("734 MB", FileSizes.Short(734L << 20));
        Assert.Equal("1.18 GB", FileSizes.Short(1210L << 20));
        Assert.Equal("0.98 MB", FileSizes.Short(1000 * 1024));
        Assert.Equal("2.00 TB", FileSizes.Short(2L << 40));
        // The flyout's line under "CryptDrive" leaves the speed to the lines below (the tooltip has it).
        var busy = new TransferActivity(1, 58, "18.4 MB/秒", 0, 0, null);
        Assert.Equal("↑ アップロード 1 件 58% 18.4 MB/秒", busy.Summary);
        Assert.Equal("↑ アップロード 1 件 58%", busy.BriefSummary);
        Assert.Equal(busy.BriefSummary, ActivityFeed.Status(busy, signedIn: true, problems: 0));
    }

    // ---------------------------------------------------------------- pausing (the transfer window's ⏸ / ▶ / ✕)

    private static TransferJob RunningJob()
    {
        var job = new TransferJob("a.txt をアップロード", "文書", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Upload };
        job.State = TransferState.Running;
        return job;
    }

    [Fact]
    public async Task APausedJobWaitsUntilItIsResumed()
    {
        var job = RunningJob();
        Assert.False(job.IsPaused);
        Assert.True(job.WaitIfPausedAsync(job.Token).IsCompletedSuccessfully);

        var changed = new List<string?>();
        job.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(job.Pause());
        Assert.False(job.Pause());
        Assert.True(job.IsPaused);
        Assert.Contains(nameof(TransferJob.IsPaused), changed);
        Assert.Equal("一時停止中", job.StateText);

        var waiting = job.WaitIfPausedAsync(job.Token);
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);
        Assert.True(job.PausedTime >= TimeSpan.FromMilliseconds(100));

        Assert.True(job.Resume());
        Assert.False(job.Resume());
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(job.IsPaused);
        Assert.Equal("実行中", job.StateText);
        // (the time paused stays counted, and stops growing)
        var paused = job.PausedTime;
        await Task.Delay(50);
        Assert.Equal(paused, job.PausedTime);
    }

    [Fact]
    public async Task CancelEndsAPausedJobAtOnce()
    {
        var job = RunningJob();
        job.Pause();
        var waiting = job.WaitIfPausedAsync(job.Token);
        Assert.False(waiting.IsCompleted);
        job.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(job.IsPaused);
        // Called off: it cannot be paused again, and whatever waits throws.
        Assert.False(job.Pause());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.WaitIfPausedAsync(job.Token));
    }

    [Fact]
    public async Task ALockedVaultEndsAPausedTransferThroughItsToken()
    {
        // (a vault locked cancels its jobs' tokens: a paused stream stops at once, it is not left waiting)
        var job = RunningJob();
        using var locked = new CancellationTokenSource();
        job.Pause();
        var waiting = job.WaitIfPausedAsync(locked.Token);
        locked.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(job.IsPaused);
    }

    [Fact]
    public void AJobThatEndedIsNeverLeftPausedNorPausedAgain()
    {
        var waitingJob = new TransferJob("b", "", (_, _) => Task.CompletedTask);
        Assert.True(waitingJob.Pause());
        Assert.Equal("一時停止中", waitingJob.StateText);
        waitingJob.State = TransferState.Running;
        waitingJob.State = TransferState.Completed;
        Assert.False(waitingJob.IsPaused);
        Assert.False(waitingJob.Pause());
    }

    [Fact]
    public async Task TheUploadStreamStopsBetweenChunksWhilePausedAndGoesOnWhereItStopped()
    {
        var job = RunningJob();
        var data = Enumerable.Range(0, 64).Select(index => (byte)index).ToArray();
        await using var stream = new TransferQueue.PausingStream(new MemoryStream(data), job, job.Token);
        var buffer = new byte[16];
        Assert.Equal(16, await stream.ReadAsync(buffer));
        Assert.Equal(data[..16], buffer);

        job.Pause();
        var next = stream.ReadAsync(buffer).AsTask();
        await Task.Delay(150);
        Assert.False(next.IsCompleted);
        job.Resume();
        Assert.Equal(16, await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(data[16..32], buffer);

        // A synchronous read waits as well (on its own thread), and a cancel ends it.
        job.Pause();
        var blocked = Task.Run(() => stream.Read(buffer, 0, 16));
        await Task.Delay(150);
        Assert.False(blocked.IsCompleted);
        job.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ThePausableSourceIsTheFileItselfReadThroughThePausingStream()
    {
        var file = Path.Combine(_root, "a.txt");
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(file, "hello");
        var job = RunningJob();
        var inner = new CryptDrive.Explorer.LocalTransferSource(file);
        var source = new TransferQueue.PausableSource(inner, job, job.Token);
        Assert.Equal(("a.txt", false, 5L, file), (source.Name, source.IsDirectory, source.Length, source.LocalPath));
        await using var stream = await source.OpenReadAsync(CancellationToken.None);
        Assert.IsType<TransferQueue.PausingStream>(stream);
        using var reader = new StreamReader(stream);
        Assert.Equal("hello", await reader.ReadToEndAsync());
    }

    /// <summary>
    /// A move or copy inside a vault (CryptDrive's explorer's paste) is a job of its own: one item after the other, the
    /// item being moved and the items done shown as it goes, paused between two items, never waiting behind an upload,
    /// and the items that failed told once it is over (the others still done).
    /// </summary>
    [Fact]
    public async Task AMoveRunsItemByItemPausesBetweenItemsAndTellsWhatFailed()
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
            // (an upload that never ends holds the queue: the move does not wait behind it)
            var blocker = queue.Enqueue(new TransferJob("big をアップロード", "", (_, token) => Task.Delay(Timeout.Infinite, token), "vault"));
            var done = new List<string>();
            var second = new TaskCompletionSource();
            IReadOnlyList<string>? failed = null;
            var told = new TaskCompletionSource();
            var job = dispatcher!.Invoke(() => queue.VaultItems(TransferKind.Move, "vault", "to",
            [
                new VaultItemStep("a.txt", _ => { lock (done) done.Add("a.txt"); return Task.CompletedTask; }),
                new VaultItemStep("b.txt", async _ => { await second.Task; lock (done) done.Add("b.txt"); }),
                new VaultItemStep("c.txt", _ => throw new IOException("gone")),
            ], failures => { failed = failures; told.TrySetResult(); }));
            Assert.Equal(TransferKind.Move, job.Kind);
            Assert.False(job.Queued);
            Assert.Equal("3 個の項目 を移動", job.Title);
            for (var wait = 0; job.Progress?.CurrentFile != "b.txt" && wait < 200; wait++) await Task.Delay(20);
            Assert.Equal(("b.txt", 1, 3), (job.Progress!.CurrentFile, job.Progress.ItemsDone, job.Progress.ItemsTotal));
            // Paused while "b.txt" moves: it ends, and nothing more starts until resumed.
            Assert.True(dispatcher.Invoke(job.Pause));
            second.SetResult();
            await Task.Delay(200);
            Assert.Equal(["a.txt", "b.txt"], done);
            Assert.True(job.IsActive);
            dispatcher.Invoke(() => job.Resume());
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["c.txt: gone"], failed);
            Assert.Equal((3, 3), (job.Progress!.ItemsDone, job.Progress.ItemsTotal));
            Assert.True(blocker.IsActive);
            blocker.Cancel();
            await blocker.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public async Task Upload_reports_immediate_local_progress_and_starts_first_file_without_precreating_sibling_folders()
    {
        var sourceRoot = Path.Combine(_root, "nested-tree");
        for (var i = 1; i <= 6; i++)
        {
            var sub = Path.Combine(sourceRoot, $"dir{i}", "leaf");
            Directory.CreateDirectory(sub);
            await File.WriteAllBytesAsync(Path.Combine(sub, $"file{i}.bin"), new byte[1024]);
        }
        Directory.CreateDirectory(Path.Combine(sourceRoot, "empty-sib", "deep-empty"));

        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var listGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var listStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var fs = new TrackingNestedFolderFs(listStarted: listStarted, listGate: listGate.Task);
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.Upload(
                fs,
                [new CryptDrive.Explorer.LocalTransferSource(sourceRoot, requireReceipt: false)],
                "",
                ExistingFilePolicy.Overwrite,
                conflictingNames: null,
                deleteSources: false));

            // Initial progress must already be reported from local pre-count even while the very first remote ListAsync is blocked.
            await listStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var wait = 0; job.Progress is null && wait < 100; wait++) await Task.Delay(10);
            Assert.NotNull(job.Progress);
            var figures = CryptDrive.Windows.TransferProgressFigures.Of(job);
            Assert.False(figures.Counting);
            Assert.Equal(6UL, figures.ItemsTotal);
            Assert.Equal(6UL * 1024UL, figures.SizeTotal);
            Assert.Equal("nested-tree", job.Progress!.CurrentFile);
            Assert.Equal(0, fs.FilesWritten);

            listGate.SetResult();
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(6, fs.FilesWritten);
            // File #1 must begin uploading after creating ONLY its 3 ancestor folders (not sibling folders dir2..dir6 or empty-sib).
            Assert.NotNull(fs.FoldersCreatedBeforeFirstFile);
            Assert.Equal(3, fs.FoldersCreatedBeforeFirstFile!.Count);
            Assert.Equal("nested-tree", fs.FoldersCreatedBeforeFirstFile[0]);
            Assert.DoesNotContain(fs.FoldersCreatedBeforeFirstFile, f => f.Contains("empty-sib", StringComparison.Ordinal));
            // Empty subfolders are still created with valid parent DirectoryKeys before completion.
            Assert.Contains("nested-tree/empty-sib", fs.CreatedFolders);
            Assert.Contains("nested-tree/empty-sib/deep-empty", fs.CreatedFolders);
            Assert.Equal(0, fs.WarmTreeCalls);
            Assert.Empty(fs.ParentKeyMismatches);
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public async Task Upload_merging_into_existing_folder_calls_WarmTreeAsync_once_while_showing_live_progress()
    {
        var sourceRoot = Path.Combine(_root, "ExistingTree");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "Sub1"));
        Directory.CreateDirectory(Path.Combine(sourceRoot, "Sub2"));
        await File.WriteAllBytesAsync(Path.Combine(sourceRoot, "Sub1", "a.bin"), new byte[2048]);
        await File.WriteAllBytesAsync(Path.Combine(sourceRoot, "Sub2", "b.bin"), new byte[3072]);

        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var warmStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var warmGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var existingListings = new Dictionary<string, IReadOnlyList<CryptDrive.Explorer.VaultFsItem>>(StringComparer.Ordinal)
            {
                [""] = [new CryptDrive.Explorer.VaultFsItem("ExistingTree", "ExistingTree", true, 0, DateTime.UtcNow)],
                ["ExistingTree"] =
                [
                    new CryptDrive.Explorer.VaultFsItem("ExistingTree/Sub1", "Sub1", true, 0, DateTime.UtcNow),
                    new CryptDrive.Explorer.VaultFsItem("ExistingTree/Sub2", "Sub2", true, 0, DateTime.UtcNow),
                ],
                ["ExistingTree/Sub1"] = [],
                ["ExistingTree/Sub2"] = [],
            };
            var fs = new TrackingNestedFolderFs(warmStarted: warmStarted, warmGate: warmGate.Task, existingListings: existingListings);
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.Upload(
                fs,
                [new CryptDrive.Explorer.LocalTransferSource(sourceRoot, requireReceipt: false)],
                "",
                ExistingFilePolicy.Overwrite,
                conflictingNames: null,
                deleteSources: false));

            // While WarmTreeAsync is running (before conflict scan or any file write), job.Progress is already live.
            await warmStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));
            for (var wait = 0; job.Progress is null && wait < 100; wait++) await Task.Delay(10);
            Assert.NotNull(job.Progress);
            var figures = CryptDrive.Windows.TransferProgressFigures.Of(job);
            Assert.False(figures.Counting);
            Assert.Equal(2UL, figures.ItemsTotal);
            Assert.Equal(5120UL, figures.SizeTotal);
            Assert.Equal(0, fs.FilesWritten);

            warmGate.SetResult();
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(1, fs.WarmTreeCalls);
            Assert.Equal(2, fs.FilesWritten);
            Assert.Empty(fs.ParentKeyMismatches);
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public async Task ScanUploadConflictsAsync_in_nested_destination_stops_at_MaxDepth()
    {
        const string destination = "A/B";
        const int baseDepth = 2; // "A/B" -> top-level item has 2 slashes ("A/B/d0")
        var maxLocalLevels = NativeVault.MaxDepth - baseDepth; // d0..d{maxLocalLevels-1} are < MaxDepth; d{maxLocalLevels} is == MaxDepth

        // Build remote listings and matching local fake sources down to depth MaxDepth + 1.
        var listings = new Dictionary<string, IReadOnlyList<CryptDrive.Explorer.VaultFsItem>>(StringComparer.Ordinal);
        var listedPaths = new List<string>();
        string PathAt(int level) => destination + "/" + string.Join('/', Enumerable.Range(0, level + 1).Select(i => $"d{i}"));

        listings[destination] = [new CryptDrive.Explorer.VaultFsItem(PathAt(0), "d0", true, 0, DateTime.UtcNow)];
        for (var level = 0; level <= maxLocalLevels; level++)
        {
            var cur = PathAt(level);
            var items = new List<CryptDrive.Explorer.VaultFsItem>
            {
                new(PathAt(level + 1), $"d{level + 1}", true, 0, DateTime.UtcNow)
            };
            if (level == maxLocalLevels - 1)
                items.Add(new(cur + "/ok.txt", "ok.txt", false, 1, DateTime.UtcNow));
            if (level == maxLocalLevels)
                items.Add(new(cur + "/too-deep.txt", "too-deep.txt", false, 1, DateTime.UtcNow));
            listings[cur] = items;
        }

        FakeTransferSource BuildSource(int level)
        {
            if (level > maxLocalLevels) return new FakeTransferSource($"d{level}", true, []);
            var children = new List<CryptDrive.Explorer.ITransferSource> { BuildSource(level + 1) };
            if (level == maxLocalLevels - 1) children.Add(new FakeTransferSource("ok.txt", false, []));
            if (level == maxLocalLevels) children.Add(new FakeTransferSource("too-deep.txt", false, []));
            return new FakeTransferSource($"d{level}", true, children);
        }

        var fs = new TrackingNestedFolderFs(existingListings: listings);
        var conflicts = await TransferQueue.ScanUploadConflictsAsync(
            fs,
            [BuildSource(0)],
            destination,
            localOnly: [],
            entriesAsync: async (folder, ct) =>
            {
                lock (listedPaths) listedPaths.Add(folder);
                var items = await fs.ListAsync(folder, ct);
                return items.ToDictionary(i => i.Name, StringComparer.OrdinalIgnoreCase);
            });

        Assert.Single(conflicts);
        Assert.EndsWith("/ok.txt", conflicts[0], StringComparison.Ordinal);
        Assert.DoesNotContain(conflicts, c => c.EndsWith("/too-deep.txt", StringComparison.Ordinal));
        Assert.DoesNotContain(listedPaths, p => p.Count(c => c == '/') >= NativeVault.MaxDepth);
    }

    private sealed class FakeTransferSource(string name, bool isDirectory, IReadOnlyList<CryptDrive.Explorer.ITransferSource> children) : CryptDrive.Explorer.ITransferSource
    {
        public string Name => name;
        public bool IsDirectory => isDirectory;
        public long Length => 0;
        public DateTime? ModifiedUtc => null;
        public string? LocalPath => null;
        public CryptDrive.Explorer.OpenedSource? Opened => null;
        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(Stream.Null);
        public Task<IReadOnlyList<CryptDrive.Explorer.ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) => Task.FromResult(children);
    }

    [Fact]
    public async Task Cut_upload_creates_empty_subfolders_before_local_cleanup_removes_source()
    {
        var vaultFolder = Path.Combine(_root, "cut-empty-vault");
        var created = CryptomatorVaultCreator.Create(vaultFolder, "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        await using var fs = new CryptDrive.Explorer.NativeVaultFileSystem("cut-empty", "Vault", new NativeVault(created.Folder, key));

        var sourceRoot = Path.Combine(_root, "cut-tree");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "sub-with-file"));
        Directory.CreateDirectory(Path.Combine(sourceRoot, "empty-a", "empty-b"));
        await File.WriteAllTextAsync(Path.Combine(sourceRoot, "sub-with-file", "hello.txt"), "hello");

        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.Upload(
                fs,
                [new CryptDrive.Explorer.LocalTransferSource(sourceRoot, requireReceipt: true)],
                "",
                ExistingFilePolicy.Overwrite,
                conflictingNames: null,
                deleteSources: true,
                provenOutside: true));

            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(0, job.KeptSources);
            Assert.NotNull(await fs.FindAsync("cut-tree/sub-with-file/hello.txt"));
            Assert.NotNull(await fs.FindAsync("cut-tree/empty-a"));
            Assert.NotNull(await fs.FindAsync("cut-tree/empty-a/empty-b"));
            Assert.False(Directory.Exists(sourceRoot));
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public async Task Empty_folder_only_upload_advances_item_progress_to_completion()
    {
        var sourceRoot = Path.Combine(_root, "empty-tree");
        Directory.CreateDirectory(Path.Combine(sourceRoot, "a"));
        Directory.CreateDirectory(Path.Combine(sourceRoot, "b", "c"));
        Directory.CreateDirectory(Path.Combine(sourceRoot, "d"));

        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var fs = new TrackingNestedFolderFs();
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.Upload(
                fs,
                [new CryptDrive.Explorer.LocalTransferSource(sourceRoot, requireReceipt: false)],
                "",
                ExistingFilePolicy.Overwrite,
                conflictingNames: null,
                deleteSources: false));

            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.NotNull(job.Progress);
            Assert.Equal(0L, job.Progress!.BytesTotal);
            Assert.Equal(5, job.Progress.ItemsTotal);
            Assert.Equal(5, job.Progress.ItemsDone);
            Assert.Equal(100.0, CryptDrive.Windows.TransferProgressFigures.Of(job).Percent);
            Assert.True(fs.MaxConcurrentFolderCreates >= 2, $"expected depth-level concurrency >= 2 for empty folders, observed {fs.MaxConcurrentFolderCreates}");
            Assert.Empty(fs.ParentKeyMismatches);
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public async Task EnsureDirectoryInAsync_checks_new_folder_node_once_without_duplicate_find()
    {
        var vaultFolder = Path.Combine(_root, "vault-single-find");
        var created = CryptomatorVaultCreator.Create(vaultFolder, "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var counting = new CountingStorage(new LocalVaultStorage(created.Folder));
        using var vault = new NativeVault(counting, key);

        var parentId = await vault.EnsureDirectoryInAsync("parent", new ChangeBinding(ParentId: ""));
        counting.FindCounts.Clear();

        var childId = await vault.EnsureDirectoryInAsync("parent/child", new ChangeBinding(ParentId: parentId));
        Assert.False(string.IsNullOrEmpty(childId));
        Assert.Equal(childId, await vault.DirectoryIdAsync("parent/child"));
        // The child's .c9r node path must be queried via FindAsync at most once (no duplicate FindAsync in CreateDirectoryCoreAsync).
        var nodeFinds = counting.FindCounts.Where(pair => pair.Key.EndsWith(".c9r", StringComparison.Ordinal) && !pair.Key.EndsWith("/dir.c9r", StringComparison.Ordinal) && !pair.Key.EndsWith("/dirid.c9r", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(nodeFinds);
        Assert.All(nodeFinds, pair => Assert.Equal(1, pair.Value));
    }

    /// <summary>S2-7: Windows ends the session while "Replace or skip files" is open: the upload stops at once, though the window's thread is the one that waits for it (never the whole timeout).</summary>
    [Fact]
    public async Task The_session_ending_stops_an_upload_that_waits_for_the_conflict_dialog_at_once()
    {
        var ready = new TaskCompletionSource<System.Windows.Threading.Dispatcher>();
        var thread = new Thread(() => { ready.SetResult(System.Windows.Threading.Dispatcher.CurrentDispatcher); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var dispatcher = await ready.Task;
        try
        {
            var file = Path.Combine(_root, "same.txt");
            Directory.CreateDirectory(_root);
            await File.WriteAllTextAsync(file, "incoming");
            var fs = new TrackingNestedFolderFs(existingListings: new Dictionary<string, IReadOnlyList<CryptDrive.Explorer.VaultFsItem>> { [""] = [new("same.txt", "same.txt", false, 1, DateTime.UtcNow)] });
            var queue = new TransferQueue(dispatcher);
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialog = dispatcher.Invoke(() => new System.Windows.Threading.DispatcherFrame());
            var job = dispatcher.Invoke(() => queue.Upload(fs, [new CryptDrive.Explorer.LocalTransferSource(file, requireReceipt: false)], "", ExistingFilePolicy.Skip, conflictingNames: null, deleteSources: false,
                resolveConflicts: (_, ct) => dispatcher.InvokeAsync(() =>
                {
                    opened.TrySetResult();
                    System.Windows.Threading.Dispatcher.PushFrame(dialog);
                    return (ExistingFilePolicy?)null;
                }, System.Windows.Threading.DispatcherPriority.Normal, ct).Task));
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(10));
            var stopped = await dispatcher.InvokeAsync(() =>
            {
                queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
                return job.WorkStopped.IsCompleted;
            });
            Assert.True(stopped, "the upload still waited for the dialog when the session's time was up");
            dialog.Continue = false;
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Canceled, job.State);
            Assert.Equal(0, fs.FilesWritten);
        }
        finally { dispatcher.InvokeShutdown(); }
    }

    private sealed class TrackingNestedFolderFs(
        TaskCompletionSource? folderStarted = null,
        Task? folderGate = null,
        TaskCompletionSource? listStarted = null,
        Task? listGate = null,
        TaskCompletionSource? warmStarted = null,
        Task? warmGate = null,
        IReadOnlyDictionary<string, IReadOnlyList<CryptDrive.Explorer.VaultFsItem>>? existingListings = null) : CryptDrive.Explorer.IVaultFileSystem
    {
        private readonly System.Collections.Concurrent.ConcurrentDictionary<string, CryptDrive.Explorer.DirectoryKey> _keys =
            new(StringComparer.Ordinal) { [""] = new("fs", CryptDrive.Explorer.DirectoryKey.Top) };
        private readonly object _logLock = new();
        public readonly System.Collections.Concurrent.ConcurrentBag<string> ParentKeyMismatches = [];
        public List<string> CreatedFolders { get; } = [];
        public List<string>? FoldersCreatedBeforeFirstFile { get; private set; }
        private int _active;
        public int MaxConcurrentFolderCreates;
        public int FilesWritten;
        public int WarmTreeCalls;

        public string FsId => "fs";
        public string DisplayName => "Vault";
        public event Action<string>? Changed { add { } remove { } }

        public async Task WarmTreeAsync(CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref WarmTreeCalls);
            warmStarted?.TrySetResult();
            if (warmGate is not null) await warmGate.WaitAsync(cancellationToken);
        }

        public async Task<IReadOnlyList<CryptDrive.Explorer.VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default)
        {
            listStarted?.TrySetResult();
            if (listGate is not null) await listGate.WaitAsync(cancellationToken);
            if (existingListings is not null && existingListings.TryGetValue(folder, out var items)) return items;
            return [];
        }

        public Task<CryptDrive.Explorer.VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<CryptDrive.Explorer.VaultFsItem?>(null);
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<CryptDrive.Explorer.DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<CryptDrive.Explorer.DirectoryKey?>(_keys.TryGetValue(folder, out var key) ? key : null);

        public async Task<CryptDrive.Explorer.DirectoryKey?> CreateFolderInAsync(string path, CryptDrive.Explorer.DirectoryKey? parent, CancellationToken cancellationToken)
        {
            folderStarted?.TrySetResult();
            if (folderGate is not null) await folderGate.WaitAsync(cancellationToken);
            var parentPath = VaultStorage.Parent(path);
            if (!_keys.TryGetValue(parentPath, out var expected) || parent != expected)
                ParentKeyMismatches.Add($"{path}: expected parent {expected}, got {parent}");
            var current = Interlocked.Increment(ref _active);
            int max;
            while (current > (max = Volatile.Read(ref MaxConcurrentFolderCreates)))
                Interlocked.CompareExchange(ref MaxConcurrentFolderCreates, current, max);
            try
            {
                await Task.Delay(30, cancellationToken);
                var created = new CryptDrive.Explorer.DirectoryKey(FsId, "id:" + path);
                _keys[path] = created;
                lock (_logLock) CreatedFolders.Add(path);
                return created;
            }
            finally { Interlocked.Decrement(ref _active); }
        }

        public async Task<CryptDrive.Explorer.VaultFsItem?> WriteConfirmedAsync(string path, CryptDrive.Explorer.ITransferSource source, CryptDrive.Explorer.DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            lock (_logLock) FoldersCreatedBeforeFirstFile ??= [.. CreatedFolders];
            var parentPath = VaultStorage.Parent(path);
            if (!_keys.TryGetValue(parentPath, out var expected) || into != expected)
                ParentKeyMismatches.Add($"file {path}: expected parent {expected}, got {into}");
            await using var stream = await source.OpenReadAsync(cancellationToken);
            await stream.CopyToAsync(Stream.Null, cancellationToken);
            Interlocked.Increment(ref FilesWritten);
            return new CryptDrive.Explorer.VaultFsItem(path, VaultStorage.Name(path), false, source.Length, DateTime.UtcNow, "v1", "o1");
        }

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => Task.FromResult<Stream>(Stream.Null);
        public Task WriteAsync(string path, CryptDrive.Explorer.ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => Task.CompletedTask;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class CountingStorage(IVaultStorage inner) : IVaultStorage
    {
        public readonly System.Collections.Concurrent.ConcurrentDictionary<string, int> FindCounts = new(StringComparer.Ordinal);
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) { FindCounts.AddOrUpdate(path, 1, (_, n) => n + 1); return inner.Find(path); }
        public Task<StorageEntry?> FindAsync(string path, CancellationToken cancellationToken = default) { FindCounts.AddOrUpdate(path, 1, (_, n) => n + 1); return inner.FindAsync(path, cancellationToken); }
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken cancellationToken = default) => inner.ListAsync(directory, cancellationToken);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default) => inner.ReadAllBytesAsync(path, cancellationToken);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellationToken = default) => inner.ReadSmallAsync(path, cancellationToken);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken) => inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default) => inner.WriteAllBytesAsync(path, content, cancellationToken);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) => inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken) => inner.MutateAsync(expected, change, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => inner.CreateDirectoryAsync(path, cancellationToken);
        public void Forget(string path) => inner.Forget(path);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, cancellationToken);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public void Dispose() => inner.Dispose();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: TransferSafetyGuardsTests.cs (8 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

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
}

// ============================================================================
// Consolidated from: TransferWindowLayoutTests.cs (9 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The transfer window laid out and drawn as Windows 11's own copy window (explorer.exe's OperationStatusWindow), which
/// was measured on the real window at 300 % (UI Automation's rectangles, DWM's frame, the pixels; Windows 11 26H2, build
/// 26300): its client area 447 DIP wide (259.67 high with one transfer's details, 134.67 without), the tile's parts at
/// their places, the footer, more transfers scrolling in one tile's height, and the light and dark colours. Laid out at
/// the screen's scale, where WPF rounds each place to a whole pixel (at 96 DPI, a third of a DIP: the tolerance); the
/// pictures are drawn at that scale too, so every hairline is one pixel. In the language collection (T-2): the window's
/// details choice is a static shared with <see cref="TransferWindowTests"/>, and its words are the Japanese source's.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class TransferWindowLayoutTests
{
    private const double Tolerance = 0.5;

    public TransferWindowLayoutTests() => CryptDrive.Localization.Loc.SetForTesting(CryptDrive.Localization.Loc.Source);

    private static readonly TransferPlaces Places = new(@"C:\Users\me\写真", @"C:\Users\me\AppData\Local\Temp\保管庫\文書");

    /// <summary>A transfer under way: half done, 2 MB a second, with a minute of speeds along its first half.</summary>
    private static TransferJob Running(string title = "a.txt をアップロード")
    {
        var job = new TransferJob(title, "文書", (_, _) => Task.CompletedTask, "vault");
        job.State = TransferState.Running;
        job.Progress = new TransferProgress(@"C:\Users\me\写真\a.txt", 500, 1000, 2 * 1024 * 1024, TimeSpan.FromSeconds(12), 1, 3);
        return job;
    }

    /// <summary>Runs <paramref name="test"/> on a new STA thread (WPF's windows need one), rethrowing what it threw.</summary>
    private static void Sta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            CryptDrive.Upload.VaultCatalog.IsDevModeForTesting.Value = false;
            try { test(); }
            catch (Exception failure) { error = failure; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        // (a thread left behind by a test that timed out never keeps the test host alive, T-5)
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA test did not finish");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>A window with <paramref name="jobs"/> transfers, details shown or not, in a look, laid out at its width.</summary>
    private static TransferStatusWindow Window(int jobs, bool detailed, TransferPalette palette)
    {
        var window = new TransferStatusWindow();
        for (var index = 0; index < jobs; index++)
        {
            var job = Running($"{index}.txt をアップロード");
            // (waiting while it is added, so the window's first reading keeps no speed: the speeds below are the whole line)
            job.State = TransferState.Waiting;
            window.Add(job, Places);
            var section = window.SectionOf(job)!;
            for (var second = 0; second <= 40; second++)
                section.History.Sample(TimeSpan.FromSeconds(10 + second), (1.8 + 0.2 * Math.Sin(second / 3.0)) * 1024 * 1024, 0.5 * second / 40);
            job.State = TransferState.Running;
        }
        window.SetDetailed(detailed);
        window.ApplyTheme(palette);
        Layout(window);
        // (read once more at the laid out size: the speed's line is where the graph draws it)
        window.Refresh();
        Layout(window);
        return window;
    }

    /// <summary>
    /// Lays out what the window shows (its frame, never shown on the screen) at the window's width and the height of what
    /// it shows, at the screen's scale: taken out of the window, which lays out nothing without a screen, in the language's font.
    /// </summary>
    private static void Layout(TransferStatusWindow window)
    {
        var root = window.FrameBorder;
        if (root.Parent is not null)
        {
            window.Content = null;
            CryptDrive.Localization.UiFonts.Apply(root);
        }
        root.Measure(new Size(TransferStatusWindow.WindowWidth, double.PositiveInfinity));
        root.Arrange(new Rect(new Size(TransferStatusWindow.WindowWidth, root.DesiredSize.Height)));
        root.UpdateLayout();
    }

    /// <summary>Where <paramref name="part"/> is in <paramref name="ancestor"/> (DIP), and its size.</summary>
    private static Rect Box(FrameworkElement part, Visual ancestor)
    {
        var origin = part.TransformToAncestor(ancestor).Transform(new Point(0, 0));
        return new Rect(origin, new Size(part.ActualWidth, part.ActualHeight));
    }

    /// <summary><paramref name="actual"/> is <paramref name="expected"/> as laid out: each of <paramref name="parts"/> rounded to a whole pixel.</summary>
    private static void Near(double expected, double actual, string what, int parts = 1) =>
        Assert.True(Math.Abs(expected - actual) <= Tolerance * parts + 1e-9, $"{what}: expected {expected:0.###}, was {actual:0.###}");

    private static void At(Rect box, double left, double top, string what)
    {
        Near(left, box.Left, what + " left");
        Near(top, box.Top, what + " top");
    }

    // ---------------------------------------------------------------- the window and its client area

    [Fact]
    public void TheWindowIsWindowsWidthWithItsClientArea447Wide()
    {
        Assert.Equal(449, TransferStatusWindow.WindowWidth);
        Assert.Equal(447, TransferLayout.ClientWidth);
        Assert.Equal(44, TransferLayout.FooterHeight);
        Assert.Equal(259.667, TransferLayout.ClientHeight(detailed: true), 3);
        Assert.Equal(134.667, TransferLayout.ClientHeight(detailed: false), 3);
        Sta(() =>
        {
            var window = Window(1, detailed: true, TransferPalette.Dark);
            try
            {
                Assert.Equal(TransferStatusWindow.WindowWidth, window.Width);
                Assert.Equal(new Thickness(1), window.FrameBorder.BorderThickness);
                var client = Box(window.ClientArea, window.FrameBorder);
                // (the headless title strip above it is CryptDrive's own: the client area starts under it)
                At(client, TransferLayout.Frame, TransferLayout.Frame + ModernChrome.CaptionHeight, "client area");
                Near(TransferLayout.ClientWidth, client.Width, "client width");
                Near(TransferLayout.ClientHeight(detailed: true), client.Height, "client height with the details", parts: 2);
                window.SetDetailed(false);
                Layout(window);
                Near(TransferLayout.ClientHeight(detailed: false), Box(window.ClientArea, window.FrameBorder).Height, "client height without the details", parts: 2);
            }
            finally { window.Close(); }
        });
    }

    // ---------------------------------------------------------------- a tile

    [Fact]
    public void ATileWithItsDetailsIsLaidOutAsWindows()
    {
        Sta(() =>
        {
            var window = Window(1, detailed: true, TransferPalette.Dark);
            try
            {
                var section = window.SectionOf(window.Jobs[0])!;
                var tile = section.Tile;
                Near(647.0 / 3, tile.ActualHeight, "tile height");
                Assert.Equal(12, section.HeadingBlock.FontSize);
                Assert.Equal(16, section.PercentBlock.FontSize);
                At(Box(section.HeadingBlock, tile), 26, 12, "heading");
                Near(395, section.HeadingBlock.ActualWidth, "heading width");
                At(Box(section.PercentBlock, tile), 26, 30, "percent");
                // ⏸ and ✕: 18.67 × 18, 28 DIP apart, ✕ ending at 422.
                var pause = Box(section.PauseButton, tile);
                var cancel = Box(section.CancelButton, tile);
                At(pause, 1070.0 / 3, 104.0 / 3, "pause");
                At(cancel, 1210.0 / 3, 104.0 / 3, "cancel");
                Near(56.0 / 3, pause.Width, "pause width");
                Near(18, pause.Height, "pause height");
                Near(422, cancel.Right, "cancel right", parts: 2);
                Assert.Equal(28, TransferLayout.CancelLeft - (TransferLayout.PauseLeft + TransferLayout.ButtonWidth), 6);
                Near(28, cancel.Left - pause.Right, "the gap between pause and cancel", parts: 3);
                // The graph's frame: 394.67 × 83.33 at (26, 57.33).
                var graph = Box(section.GraphHost, tile);
                At(graph, 26, 172.0 / 3, "graph");
                Near(1184.0 / 3, graph.Width, "graph width");
                Near(250.0 / 3, graph.Height, "graph height");
                Assert.True(section.ShowsGraph);
                Assert.Equal(Visibility.Collapsed, section.Bar.Visibility);
                // "名前:", "残り時間:", "残りの項目:" at 150.67, 17 DIP apart; the value 5 DIP after the label.
                for (var row = 0; row < 3; row++)
                {
                    var line = section.Lines[row];
                    At(Box(line.Root, tile), 26, 452.0 / 3 + 17 * row, $"line {row}");
                    Assert.Equal(12, line.Label.FontSize);
                    Near(5, Box(line.Value, line.Root).Left - line.Label.ActualWidth, $"line {row}'s gap");
                }
                Assert.Equal("名前:", section.Lines[0].Label.Text);
                Assert.Equal("a.txt", section.Lines[0].Value.Text);
                Assert.Equal("名前: a.txt", section.NameLine);
                Assert.Equal("残りの項目: 2 (500 B)", section.ItemsLine);
                // The speed's words: their box 18 DIP above the line, 5 DIP inside the frame's right.
                var speedLine = Assert.IsType<double>(section.Graph.SpeedLineY);
                var speed = Box(section.SpeedBlock, section.GraphHost);
                Near(speedLine - 18, speed.Top, "speed words' top");
                Near(1184.0 / 3 - 5, speed.Right, "speed words' right");
                Assert.Equal("速度: 2.0 MB/秒", section.SpeedText);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void ATileWithoutItsDetailsHasWindowsBar()
    {
        Sta(() =>
        {
            var window = Window(1, detailed: false, TransferPalette.Light);
            try
            {
                var section = window.SectionOf(window.Jobs[0])!;
                Near(272.0 / 3, section.Tile.ActualHeight, "tile height");
                var bar = Box(section.Bar, section.Tile);
                At(bar, 26, 182.0 / 3, "bar");
                Near(395, bar.Width, "bar width");
                Near(15, bar.Height, "bar height");
                Assert.False(section.ShowsGraph);
                Assert.All(section.Lines, line => Assert.Equal(Visibility.Collapsed, line.Root.Visibility));
                // (the percent and the buttons stay where they are with the details)
                At(Box(section.PercentBlock, section.Tile), 26, 30, "percent");
                At(Box(section.PauseButton, section.Tile), 1070.0 / 3, 104.0 / 3, "pause");
                Assert.Equal(0.5, section.Bar.Value);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TheFooterIsADividerAndTheToggleAsWindows()
    {
        Sta(() =>
        {
            var window = Window(1, detailed: true, TransferPalette.Dark);
            try
            {
                var footer = Box(window.Footer, window.ClientArea);
                Near(647.0 / 3, footer.Top, "footer top (under the tile)");
                Near(44, footer.Height, "footer height");
                Assert.Equal(new Thickness(0, 1, 0, 0), window.Footer.BorderThickness);
                var toggle = Box(window.DetailsToggle, window.ClientArea);
                At(toggle, 26, 647.0 / 3 + 1 + 11, "toggle");
                Near(21, toggle.Height, "toggle height");
                // The arrow in a 19-DIP box, the words 23.67 DIP after the button's left.
                Near(19, window.DetailsCircle.ActualWidth, "circle");
                Near(71.0 / 3, Box(window.DetailsText, window.DetailsToggle).Left, "toggle words");
                Assert.Equal(12, window.DetailsText.FontSize);

                // Dark, details shown: "⌃" (9) in a hairline circle, both in the secondary grey.
                Assert.Equal(Visibility.Visible, window.DetailsCircle.Visibility);
                Assert.Equal(((char)0xE70E).ToString(), window.DetailsGlyph.Text);
                Assert.Equal(9, window.DetailsGlyph.FontSize);
                Assert.Same(TransferPalette.Dark.Secondary, window.DetailsCircle.Stroke);
                Assert.Same(TransferPalette.Dark.Secondary, window.DetailsGlyph.Foreground);
                Assert.Equal("詳細情報の非表示", window.DetailsText.Text);
                // Light, details shown: the bare "⌃" (Windows' light window draws no circle).
                window.ApplyTheme(TransferPalette.Light);
                Assert.Equal(Visibility.Collapsed, window.DetailsCircle.Visibility);
                Assert.Equal(9.5, window.DetailsGlyph.FontSize);
                // Details hidden: a bare "⌄" in the text's colour, in both looks.
                window.SetDetailed(false);
                Assert.Equal(((char)0xE70D).ToString(), window.DetailsGlyph.Text);
                Assert.Same(TransferPalette.Light.Text, window.DetailsGlyph.Foreground);
                // (Windows 11's own word for it while the details are hidden)
                Assert.Equal("詳細情報", window.DetailsText.Text);
                window.ApplyTheme(TransferPalette.Dark);
                Assert.Equal(Visibility.Collapsed, window.DetailsCircle.Visibility);
                Layout(window);
                Near(90.0 + 2.0 / 3 + 12, Box(window.DetailsToggle, window.ClientArea).Top, "toggle without the details");
            }
            finally
            {
                window.SetDetailed(true);
                window.Close();
            }
        });
    }

    // ---------------------------------------------------------------- several transfers

    [Fact]
    public void SeveralTransfersStackAndScrollInOneTilesHeightAsWindows()
    {
        Sta(() =>
        {
            // Two with their details: one tile's height shows (Windows' window does not grow), the other scrolls.
            var two = Window(2, detailed: true, TransferPalette.Dark);
            try
            {
                Near(647.0 / 3, two.TileList.ActualHeight, "list with two detailed tiles");
                Near(2 * 647.0 / 3 + 1, two.TileList.ExtentHeight, "two tiles and the divider between them", parts: 2);
                Near(TransferLayout.ClientHeight(detailed: true), Box(two.ClientArea, two.FrameBorder).Height, "client height", parts: 2);
                var sections = two.Jobs.Select(job => two.SectionOf(job)!).ToArray();
                Assert.Equal(new Thickness(0), sections[0].Root.BorderThickness);
                Assert.Equal(new Thickness(0, 1, 0, 0), sections[1].Root.BorderThickness);
                Assert.Same(TransferPalette.Dark.Divider, sections[1].Root.BorderBrush);
                // (every tile keeps its parts where the first has them)
                At(Box(sections[1].PauseButton, sections[1].Tile), 1070.0 / 3, 104.0 / 3, "second tile's pause");
                // Without the details, two fit; a third scrolls.
                two.SetDetailed(false);
                Layout(two);
                Near(2 * 272.0 / 3 + 1, two.TileList.ActualHeight, "list with two compact tiles", parts: 2);
            }
            finally
            {
                two.SetDetailed(true);
                two.Close();
            }
            var three = Window(3, detailed: false, TransferPalette.Light);
            try
            {
                Near(647.0 / 3, three.TileList.ActualHeight, "list with three compact tiles");
                Near(3 * 272.0 / 3 + 2, three.TileList.ExtentHeight, "three tiles", parts: 3);
            }
            finally
            {
                three.SetDetailed(true);
                three.Close();
            }
        });
    }

    // ---------------------------------------------------------------- the colours

    [Fact]
    public void TheColoursAreWindowsOwnInBothLooks()
    {
        var dark = TransferPalette.Dark;
        var light = TransferPalette.Light;
        Assert.True(dark.IsDark);
        Assert.False(light.IsDark);
        // Dark: the surface #2C2C2C, the accent blue's graph and bar, caution yellow while paused, a circle round "⌃".
        Assert.Equal(Color.FromRgb(0x2C, 0x2C, 0x2C), Of(dark.Surface));
        Assert.Equal(Color.FromRgb(0x4D, 0x4D, 0x4D), Of(dark.Divider));
        Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), Of(dark.Text));
        Assert.Equal(Color.FromRgb(0x99, 0xEB, 0xFF), Of(dark.Link));
        Assert.Equal(Color.FromRgb(0x60, 0xCD, 0xFF), Of(dark.Area));
        Assert.Equal(Color.FromRgb(0x60, 0xCD, 0xFF), Of(dark.BarFill));
        Assert.Equal(Color.FromRgb(0xFC, 0xE1, 0x00), Of(dark.PausedArea));
        Assert.Equal(Color.FromRgb(0xFC, 0xE1, 0x00), Of(dark.BarPaused));
        Assert.Equal(Color.FromRgb(0x57, 0x57, 0x57), Of(dark.ChartBorder));
        Assert.Equal(Color.FromRgb(0x38, 0x38, 0x38), Of(dark.ChartTrack));
        Assert.True(dark.ToggleCircle);
        Assert.False(dark.ClassicIcons);
        // Light: white, Windows' classic green graph (#06B025) and bar (#0F7B0F), brown while paused, no circle, classic icons.
        Assert.Equal(Color.FromRgb(0xFF, 0xFF, 0xFF), Of(light.Surface));
        Assert.Equal(Color.FromRgb(0xE3, 0xE3, 0xE3), Of(light.Divider));
        Assert.Equal(Color.FromRgb(0x00, 0x00, 0x00), Of(light.Text));
        Assert.Equal(Color.FromRgb(0x00, 0x66, 0xCC), Of(light.Link));
        Assert.Equal(Color.FromRgb(0x06, 0xB0, 0x25), Of(light.Area));
        Assert.Equal(Color.FromRgb(0x0F, 0x7B, 0x0F), Of(light.BarFill));
        Assert.Equal(Color.FromRgb(0xB0, 0x98, 0x00), Of(light.PausedArea));
        Assert.Equal(Color.FromRgb(0x9D, 0x5D, 0x00), Of(light.BarPaused));
        Assert.Equal(Color.FromRgb(0xBC, 0xBC, 0xBC), Of(light.ChartBorder));
        Assert.Equal(Color.FromRgb(0xE6, 0xE6, 0xE6), Of(light.ChartTrack));
        Assert.False(light.ToggleCircle);
        Assert.True(light.ClassicIcons);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TheWindowIsDrawnInWindowsColours(bool dark)
    {
        Sta(() =>
        {
            var palette = dark ? TransferPalette.Dark : TransferPalette.Light;
            var window = Window(1, detailed: true, palette);
            try
            {
                var picture = Picture.Of(window.FrameBorder);
                // (every probe is taken from the laid out boxes, rounded as WPF rounds them, never from sums of DIP that
                // land between two pixels at 150 %, T-3: the client area under the title strip, the footer's divider)
                var client = Box(window.ClientArea, window.FrameBorder).Top;
                Assert.Equal(Of(palette.Frame), picture.At(0.2, 120));
                Assert.Equal(Of(palette.Caption), picture.At(220, 6));
                Assert.Equal(Of(palette.Surface), picture.At(10, client + 10));
                var divider = picture.Pixel(200, Box(window.Footer, window.FrameBorder).Top);
                Assert.Equal(Of(palette.Divider), picture.Px(divider.X, divider.Y));
                Assert.Equal(Of(palette.Surface), picture.Px(divider.X, divider.Y + (int)Math.Ceiling(2 * picture.Scale)));
                // The graph's frame: one pixel of the border's colour, one of the track's inside it.
                var section = window.SectionOf(window.Jobs[0])!;
                var graph = Box(section.GraphHost, window.FrameBorder);
                var (left, top) = picture.Pixel(graph.Left, graph.Top);
                Assert.Equal(Of(palette.ChartBorder), picture.Px(left, top + 10));
                Assert.Equal(Of(palette.ChartTrack), picture.Px(left + 1, top + 10));
                Assert.Equal(Of(palette.ChartBorder), picture.Px(left + 200, top));
                Assert.Equal(Of(palette.ChartTrack), picture.Px(left + 200, top + 1));
                // The part done (half) is the band above the speeds and the area under them; the rest is the surface.
                var graphTop = graph.Top;
                Assert.Equal(Of(palette.Band), picture.At(40, graphTop + 4));
                Assert.Equal(Of(palette.Area), picture.At(40, graphTop + 80));
                Assert.Equal(Of(palette.Surface), picture.At(300, graphTop + 4));
                // The current speed's line: one pixel across, the whole way.
                var line = top + (int)Math.Round(section.Graph.SpeedLineY!.Value * picture.Scale);
                Assert.Equal(Of(palette.SpeedLine), picture.Px(left + (int)(300 * picture.Scale), line));
                Assert.Equal(Of(palette.SpeedLine), picture.Px(left + (int)(390 * picture.Scale), line));
                // The grid: 10 columns across the inside (the first line about 39.5 DIP in).
                var row = top + (int)(4 * picture.Scale);
                var column = Enumerable.Range(left + 2, (int)(60 * picture.Scale))
                    .First(x => picture.Px(x, row) == Of(palette.GridInBand) || picture.Px(x, row) == Of(palette.Grid));
                Assert.InRange((column - left) / picture.Scale, 38, 41);
            }
            finally { window.Close(); }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ThePausedGraphAndBarTurnWindowsPausedColours(bool dark)
    {
        Sta(() =>
        {
            var palette = dark ? TransferPalette.Dark : TransferPalette.Light;
            var window = Window(1, detailed: true, palette);
            try
            {
                var job = window.Jobs[0];
                job.Pause();
                window.Refresh();
                Layout(window);
                var section = window.SectionOf(job)!;
                // (no speed line and no words while paused, as Windows')
                Assert.Null(section.Graph.SpeedLineY);
                Assert.Equal("", section.SpeedText);
                Assert.Equal(TransferIconKind.Resume, ((TransferIcon)section.PauseButton.Content).Kind);
                // (probes from the laid out boxes, T-3)
                var picture = Picture.Of(window.FrameBorder);
                var graphTop = Box(section.GraphHost, window.FrameBorder).Top;
                Assert.Equal(Of(palette.PausedBand), picture.At(40, graphTop + 4));
                Assert.Equal(Of(palette.PausedArea), picture.At(40, graphTop + 80));
                window.SetDetailed(false);
                Layout(window);
                picture = Picture.Of(window.FrameBorder);
                var bar = Box(section.Bar, window.FrameBorder);
                var barMiddle = bar.Top + bar.Height / 2;
                Assert.Equal(Of(palette.BarPaused), picture.At(40, barMiddle));
                Assert.Equal(Of(palette.ChartTrack), picture.At(300, barMiddle));
                var (left, _) = picture.Pixel(bar.Left, 0);
                Assert.Equal(Of(palette.ChartBorder), picture.Px(left, picture.Pixel(0, barMiddle).Y));
            }
            finally
            {
                window.SetDetailed(true);
                window.Close();
            }
        });
    }

    // ---------------------------------------------------------------- the icons

    [Fact]
    public void TheIconsAreWindowsOwnInEachLook()
    {
        // Light: Windows' classic ⏸ (two bars 2 × 8, 3.33 apart), ▶ (7.67 × 8) and a heavy ✕ (8 × 8).
        var pause = TransferIcon.Shape(TransferIconKind.Pause, classic: true, 1).Bounds;
        Assert.Equal(22.0 / 3, pause.Width, 3);
        Assert.Equal(8, pause.Height, 3);
        var resume = TransferIcon.Shape(TransferIconKind.Resume, classic: true, 1).Bounds;
        Assert.Equal(23.0 / 3, resume.Width, 3);
        Assert.Equal(8, resume.Height, 3);
        var cancel = TransferIcon.Shape(TransferIconKind.Cancel, classic: true, 1).Bounds;
        Assert.Equal(8, cancel.Width, 1);
        Assert.Equal(8, cancel.Height, 1);
        // Dark: Segoe Fluent Icons' PauseSolid, PlaySolid and Cancel, about 8 DIP and 6.67 DIP wide.
        Assert.Equal("\uE62E", TransferIcon.FluentGlyph(TransferIconKind.Pause));
        Assert.Equal("\uF5B0", TransferIcon.FluentGlyph(TransferIconKind.Resume));
        Assert.Equal("\uE711", TransferIcon.FluentGlyph(TransferIconKind.Cancel));
        Assert.InRange(TransferIcon.Shape(TransferIconKind.Pause, classic: false, 1).Bounds.Width, 7, 9);
        Assert.InRange(TransferIcon.Shape(TransferIconKind.Cancel, classic: false, 1).Bounds.Width, 5.67, 7.67);
    }

    private static Color Of(Brush brush) => Assert.IsType<SolidColorBrush>(brush).Color;

    /// <summary>
    /// An element drawn at its own scale (the screen's, as WPF lays it out: whole pixels of it), as its pixels row after
    /// row: <see cref="At"/> reads the pixel under a point in DIP, <see cref="Px"/> a pixel.
    /// </summary>
    private sealed record Picture(Color[] Pixels, int Width, double Scale)
    {
        public static Picture Of(FrameworkElement element)
        {
            var scale = VisualTreeHelper.GetDpi(element).DpiScaleX;
            var width = (int)Math.Ceiling(element.ActualWidth * scale);
            var height = (int)Math.Ceiling(element.ActualHeight * scale);
            var bitmap = new RenderTargetBitmap(width, height, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
            bitmap.Render(element);
            var raw = new byte[width * height * 4];
            bitmap.CopyPixels(raw, width * 4, 0);
            var pixels = new Color[width * height];
            for (var index = 0; index < pixels.Length; index++)
                pixels[index] = Color.FromArgb(raw[index * 4 + 3], raw[index * 4 + 2], raw[index * 4 + 1], raw[index * 4]);
            return new Picture(pixels, width, scale);
        }

        /// <summary>The pixel a laid out edge at (<paramref name="x"/>, <paramref name="y"/>) DIP starts (WPF rounds it to the screen's pixels).</summary>
        public (int X, int Y) Pixel(double x, double y) => ((int)Math.Round(x * Scale), (int)Math.Round(y * Scale));

        public Color Px(int x, int y) => Pixels[y * Width + x];

        public Color At(double x, double y) => Px((int)Math.Floor(x * Scale), (int)Math.Floor(y * Scale));
    }
}
}

// ============================================================================
// Consolidated from: TransferWindowTests.cs (25 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows.Interop;
using System.Windows.Shell;
using System.Windows.Threading;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The transfers' figures (the speed and time left as the queue estimates them, src/CryptDrive/Upload/TransferProgress.cs,
/// and their wording), and the transfer window made as Windows 11 Explorer's (src/CryptDrive/Windows/NativeTransferProgress.cs,
/// TransferStatusWindow.cs): its icon and taskbar button (the explorer's), its title, its sections, the details shown
/// or hidden, the speed graph, and a failure said once the job ends. The window is made on an STA thread of its own,
/// with its handle, never put on the screen (<see cref="NativeTransferProgress.Visible"/>). In the language collection
/// (T-2): the window's details choice is a static that <see cref="TransferWindowLayoutTests"/> changes too, and the
/// words checked are the Japanese source's.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class TransferWindowTests
{
    public TransferWindowTests() => CryptDrive.Localization.Loc.SetForTesting(CryptDrive.Localization.Loc.Source);

    private static TransferJob Job(string title = "a.txt をアップロード") => new(title, "文書", (_, _) => Task.CompletedTask, "vault");

    private static TimeSpan Seconds(double seconds) => TimeSpan.FromSeconds(seconds);

    // ---------------------------------------------------------------- the estimate

    [Fact]
    public void TheSpeedIsUnknownUntilHalfASecondWasMeasured()
    {
        var estimate = new TransferEstimate();
        Assert.Equal(0, estimate.BytesPerSecond);
        Assert.Null(estimate.Remaining(1000));
        estimate.Sample(Seconds(0.2), 200);
        Assert.Equal(0, estimate.BytesPerSecond);
        Assert.Null(estimate.Remaining(800));
        estimate.Sample(Seconds(0.5), 500);
        Assert.Equal(1000, estimate.BytesPerSecond, 1);
        Assert.Equal(Seconds(0.5), estimate.Remaining(500)!.Value);
    }

    [Fact]
    public void TheSpeedIsOverTheLastSecondsNotSinceTheStart()
    {
        // 1 MB/s for 10 s, then a stall: the speed measured over the last 5 s falls towards 0 instead of staying near the average.
        var estimate = new TransferEstimate(Seconds(5));
        for (var second = 1; second <= 10; second++) estimate.Sample(Seconds(second), second * 1_000_000L);
        Assert.Equal(1_000_000, estimate.BytesPerSecond, 1);
        for (var second = 11; second <= 30; second++) estimate.Sample(Seconds(second), 10_000_000L);
        Assert.True(estimate.BytesPerSecond < 10_000, $"speed after a 20 s stall: {estimate.BytesPerSecond}");
        // A speedup is followed too (smoothed, so not at once).
        for (var second = 31; second <= 50; second++) estimate.Sample(Seconds(second), 10_000_000L + (second - 30) * 2_000_000L);
        Assert.InRange(estimate.BytesPerSecond, 1_900_000, 2_000_001);
    }

    [Fact]
    public void TheSpeedIsSmoothedSoItDoesNotJumpAtEverySample()
    {
        var estimate = new TransferEstimate(Seconds(5));
        for (var second = 1; second <= 5; second++) estimate.Sample(Seconds(second), second * 1000L);
        var steady = estimate.BytesPerSecond;
        // One sample at ten times the pace moves the estimate, but by much less than the raw window speed would.
        estimate.Sample(Seconds(6), 5000 + 10_000);
        Assert.True(estimate.BytesPerSecond > steady);
        Assert.True(estimate.BytesPerSecond < 2 * steady, $"{estimate.BytesPerSecond} after one fast sample from {steady}");
    }

    [Fact]
    public void TheTimeLeftFollowsTheSpeedAndIsCapped()
    {
        var estimate = new TransferEstimate();
        estimate.Sample(Seconds(1), 2000);
        Assert.Equal(Seconds(5), estimate.Remaining(10_000)!.Value);
        Assert.Equal(TimeSpan.Zero, estimate.Remaining(0)!.Value);
        Assert.Equal(TimeSpan.Zero, estimate.Remaining(-5)!.Value);
        Assert.Equal(TimeSpan.FromDays(100), estimate.Remaining(long.MaxValue)!.Value);
    }

    [Theory]
    [InlineData(null, "計算しています…")]
    [InlineData(0.0, "約 5 秒")]
    [InlineData(1.0, "約 5 秒")]
    [InlineData(12.0, "約 15 秒")]
    [InlineData(59.0, "約 1 分")]
    [InlineData(61.0, "約 1 分 5 秒")]
    [InlineData(150.0, "約 2 分 30 秒")]
    [InlineData(3600.0, "約 1 時間")]
    [InlineData(3900.0, "約 1 時間 5 分")]
    [InlineData(3601.0, "約 1 時間")]
    [InlineData(86400.0, "1 日以上")]
    [InlineData(1e9, "1 日以上")]
    public void TheTimeLeftIsWordedAsExplorersInStepsOfFiveSeconds(double? seconds, string expected) =>
        Assert.Equal(expected, TransferEstimate.FormatRemaining(seconds is { } value ? TimeSpan.FromSeconds(value) : null));

    // ---------------------------------------------------------------- the progress record

    [Fact]
    public void TheProgressFiguresFollowFromTheBytes()
    {
        var progress = new TransferProgress("a.txt", 250, 1000, 100, Seconds(7.5), 1, 4);
        Assert.Equal(25, progress.Percent);
        Assert.Equal(750, progress.BytesLeft);
        Assert.Equal(3, progress.ItemsLeft);
        Assert.Equal(0, new TransferProgress(null, 0, 0, 0, null, 0, 0).Percent);
        Assert.Equal(100, new TransferProgress(null, 2000, 1000, 0, null, 5, 4).Percent);
        Assert.Equal(0, new TransferProgress(null, 2000, 1000, 0, null, 5, 4).ItemsLeft);
    }

    // ---------------------------------------------------------------- what the transfer window is given

    [Fact]
    public void BeforeAnythingIsCountedTheWindowCountsAndFollowsThePercent()
    {
        var job = Job();
        var figures = TransferProgressFigures.Of(job);
        Assert.True(figures.Counting);
        Assert.False(figures.Over);
        Assert.Equal(100UL, figures.PointsTotal);
        Assert.Equal(0UL, figures.PointsCurrent);
        job.State = TransferState.Running;
        job.Percent = 38.7;
        Assert.Equal(39UL, TransferProgressFigures.Of(job).PointsCurrent);
    }

    [Fact]
    public void ThePointsAreTheBytesTheSizeAndTheItemsTheQueuesFigures()
    {
        var job = Job();
        job.State = TransferState.Running;
        job.Progress = new TransferProgress("b.txt", 250, 1000, 100, Seconds(7.5), 1, 4);
        var figures = TransferProgressFigures.Of(job);
        Assert.False(figures.Counting);
        Assert.Equal((250UL, 1000UL), (figures.PointsCurrent, figures.PointsTotal));
        Assert.Equal((250UL, 1000UL), (figures.SizeCurrent, figures.SizeTotal));
        Assert.Equal((1UL, 4UL), (figures.ItemsCurrent, figures.ItemsTotal));
        Assert.Equal("b.txt", figures.CurrentFile);
        // No bytes known (empty files only): the items carry the bar.
        job.Progress = new TransferProgress(null, 0, 0, 0, null, 2, 5);
        Assert.Equal((2UL, 5UL), (TransferProgressFigures.Of(job).PointsCurrent, TransferProgressFigures.Of(job).PointsTotal));
        // Never more done than in all (a file grew while it was sent), never below zero.
        job.Progress = new TransferProgress(null, 2000, 1000, 0, null, 9, 4);
        var capped = TransferProgressFigures.Of(job);
        Assert.Equal(1000UL, capped.SizeCurrent);
        Assert.Equal(4UL, capped.ItemsCurrent);
    }

    [Fact]
    public void AJobThatIsOverFillsTheBarOrSaysItFailed()
    {
        var job = Job();
        job.Progress = new TransferProgress(null, 300, 1000, 0, null, 1, 3);
        job.State = TransferState.Completed;
        var done = TransferProgressFigures.Of(job);
        Assert.True(done.Over);
        Assert.False(done.Failed);
        Assert.Equal(done.PointsTotal, done.PointsCurrent);
        job.State = TransferState.Failed;
        var failed = TransferProgressFigures.Of(job);
        Assert.True(failed.Over);
        Assert.True(failed.Failed);
        Assert.Equal(300UL, failed.PointsCurrent);
    }

    [Fact]
    public void AFailedJobFollowedWithoutTheWindowIsSaidOnceItEnds()
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            NativeTransferProgress.Enabled = false;
            try
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var job = Job();
                TransferJob? said = null;
                var frame = new System.Windows.Threading.DispatcherFrame();
                NativeTransferProgress.Show(job, Places, dispatcher, failed => { said = failed; frame.Continue = false; });
                Assert.Null(NativeTransferProgress.Window);
                Assert.True(NativeTransferProgress.Shows(job));
                job.State = TransferState.Running;
                job.Detail = "disk full";
                job.State = TransferState.Failed;
                job.SetFinished();
                var timer = new System.Windows.Threading.DispatcherTimer(TimeSpan.FromSeconds(5), System.Windows.Threading.DispatcherPriority.Normal, (_, _) => frame.Continue = false, dispatcher);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                timer.Stop();
                Assert.Same(job, said);
                Assert.False(NativeTransferProgress.Shows(job));
            }
            catch (Exception failure) { error = failure; }
            finally { NativeTransferProgress.Enabled = true; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    // ---------------------------------------------------------------- the transfer window

    /// <summary>Runs <paramref name="test"/> on a new STA thread (WPF's windows need one), rethrowing what it threw.</summary>
    private static void Sta(Action test)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            CryptDrive.Upload.VaultCatalog.IsDevModeForTesting.Value = false;
            try { test(); }
            catch (Exception failure) { error = failure; }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA test did not finish");
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    /// <summary>Runs the dispatcher until <paramref name="done"/> holds (or 5 seconds went by).</summary>
    private static void PumpUntil(Func<bool> done)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(20), DispatcherPriority.Background, (_, _) => { if (done()) frame.Continue = false; }, Dispatcher.CurrentDispatcher);
        var limit = new DispatcherTimer(TimeSpan.FromSeconds(5), DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        timer.Stop();
        limit.Stop();
    }

    private static void Click(System.Windows.Controls.Button button) =>
        button.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    /// <summary>The pixels of an icon image (its largest frame).</summary>
    private static byte[] Pixels(System.Windows.Media.ImageSource? image)
    {
        var bitmap = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(image);
        var converted = new System.Windows.Media.Imaging.FormatConvertedBitmap(bitmap, System.Windows.Media.PixelFormats.Bgra32, null, 0);
        var pixels = new byte[converted.PixelWidth * converted.PixelHeight * 4];
        converted.CopyPixels(pixels, converted.PixelWidth * 4, 0);
        return pixels;
    }

    /// <summary>
    /// The image is CryptDrive's explorer's icon (CryptDrive-explorer.ico), not CryptDrive's own (CryptDrive.ico): the
    /// shared <see cref="CryptDriveWindow.ExplorerIconImage"/> itself, or its copy when another test thread loaded it.
    /// </summary>
    private static void AssertExplorerIcon(System.Windows.Media.ImageSource? icon)
    {
        Assert.NotNull(icon);
        if (ReferenceEquals(icon, CryptDriveWindow.ExplorerIconImage)) return;
        Assert.Equal(Pixels(CryptDriveWindow.LoadAppIcon("CryptDrive-explorer.ico")), Pixels(icon));
        Assert.NotEqual(Pixels(CryptDriveWindow.LoadAppIcon("CryptDrive.ico")), Pixels(icon));
    }

    private static readonly TransferPlaces Places = new(@"C:\Users\me\写真", @"C:\Users\me\AppData\Local\Temp\保管庫\文書");

    [Fact]
    public void TheWindowHasTheExplorersIconAndTaskbarButton()
    {
        Sta(() =>
        {
            var window = new TransferStatusWindow();
            try
            {
                new WindowInteropHelper(window).EnsureHandle();
                Assert.NotNull(CryptDriveWindow.ExplorerIconImage);
                AssertExplorerIcon(window.Icon);
                // (one taskbar button with CryptDrive's explorer: the taskbar shows the settings and the explorer only)
                Assert.Equal(WindowIdentity.Explorer, TransferStatusWindow.AppUserModelIdOf(window));
                Assert.True(window.ShowInTaskbar);
                Assert.Null(window.Owner);
                Assert.NotNull(window.TaskbarItemInfo);
                Assert.Equal(TransferStatusWindow.WindowWidth, window.Width);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TheWindowsBackgroundIsNeutral()
    {
        Sta(() =>
        {
            var window = new TransferStatusWindow();
            try
            {
                var background = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Background).Color;
                Assert.Contains(background, new[] { System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20), System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3) });
                Assert.Equal(background.R, background.G);
                Assert.Equal(background.G, background.B);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void TheTitleSaysThePercentAsExplorersDoes()
    {
        var job = Job();
        job.State = TransferState.Running;
        Assert.Equal("コピーの準備中…", TransferStatusWindow.TitleFor([job]));
        job.Progress = new TransferProgress("b.txt", 429, 1000, 100, Seconds(5), 1, 4);
        Assert.Equal("42% 完了", TransferStatusWindow.TitleFor([job]));
        job.Pause();
        Assert.Equal("一時停止中 - 42% 完了", TransferStatusWindow.TitleFor([job]));
        job.Resume();
        var other = Job("c.txt をアップロード");
        other.State = TransferState.Running;
        other.Progress = new TransferProgress("c.txt", 0, 1000, 0, null, 0, 2);
        // Together, by their bytes: 429 of 2000.
        Assert.Equal("2 件の操作を実行中 - 21% 完了", TransferStatusWindow.TitleFor([job, other]));
        // A move counts as "移動の準備中…"; a copy (an upload, a save) as "コピーの準備中…".
        var move = new TransferJob("a を移動", "文書", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Move };
        move.State = TransferState.Running;
        Assert.Equal("移動の準備中…", TransferStatusWindow.TitleFor([move]));
        var copy = new TransferJob("a をコピー", "文書", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Copy };
        copy.State = TransferState.Running;
        Assert.Equal("コピーの準備中…", TransferStatusWindow.TitleFor([copy]));
    }

    /// <summary>
    /// Owner's check 2026-12-05: the transfers' progress shows on CryptDrive's explorer's taskbar button (the folder with
    /// the shield), in every explorer window open, also while the transfer window is closed: counting, then the percent
    /// (read again by the window as the job goes), yellow while paused, gone once it is over. The settings' window (the
    /// cloud with the shield) shows no progress at all.
    /// </summary>
    [Fact]
    public void TheExplorersTaskbarButtonShowsTheTransfersAndTheSettingsWindowShowsNone()
    {
        var settings = Path.Combine(TestIsolation.Root, "taskbar-" + Guid.NewGuid().ToString("N"), "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(settings)!);
        Sta(() =>
        {
            AppSettings.PathForTesting.Value = settings;
            new AppSettings().Save();
            CryptDrive.Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var host = new CryptDrive.Explorer.ExplorerHost
            {
                Queue = queue, ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
            };
            var explorer = new CryptDrive.Explorer.VaultExplorerWindow(host) { ShowActivated = false };
            var another = new CryptDrive.Explorer.VaultExplorerWindow(host) { ShowActivated = false };
            var settingsWindow = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            var finish = new TaskCompletionSource();
            try
            {
                Assert.Null(settingsWindow.TaskbarItemInfo);
                Assert.NotNull(explorer.TaskbarItemInfo);
                Assert.Equal((TaskbarItemProgressState.None, 0d), explorer.TaskbarProgressForTesting);

                var job = queue.Enqueue(new TransferJob("b.txt をアップロード", "文書", (_, _) => finish.Task, "vault"));
                PumpUntil(() => job.State == TransferState.Running);
                Assert.Equal(TaskbarItemProgressState.Indeterminate, explorer.TaskbarItemInfo!.ProgressState);
                job.Progress = new TransferProgress("b.txt", 250, 1000, 100, null, 0, 1);
                // (read by the windows themselves as the job goes)
                PumpUntil(() => explorer.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.Normal && another.TaskbarItemInfo!.ProgressState == TaskbarItemProgressState.Normal);
                Assert.Equal((TaskbarItemProgressState.Normal, 0.25), (explorer.TaskbarItemInfo.ProgressState, explorer.TaskbarItemInfo.ProgressValue));
                Assert.Equal((TaskbarItemProgressState.Normal, 0.25), (another.TaskbarItemInfo!.ProgressState, another.TaskbarItemInfo.ProgressValue));
                Assert.True(job.Pause());
                PumpUntil(() => explorer.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.Paused);
                Assert.Equal((TaskbarItemProgressState.Paused, 0.25), (explorer.TaskbarItemInfo.ProgressState, explorer.TaskbarItemInfo.ProgressValue));
                Assert.True(job.Resume());
                Assert.Null(settingsWindow.TaskbarItemInfo);

                // A window closed follows the transfers no more; the one left open does.
                another.Close();
                finish.SetResult();
                PumpUntil(() => !job.IsActive && explorer.TaskbarItemInfo.ProgressState == TaskbarItemProgressState.None);
                Assert.Equal((TaskbarItemProgressState.None, 0d), (explorer.TaskbarItemInfo.ProgressState, explorer.TaskbarItemInfo.ProgressValue));
                Assert.Null(settingsWindow.TaskbarItemInfo);
            }
            finally
            {
                finish.TrySetResult();
                foreach (var window in new System.Windows.Window[] { explorer, another, settingsWindow })
                {
                    try { window.Close(); }
                    catch (InvalidOperationException) { }
                }
            }
        });
    }

    [Fact]
    public void TheTaskbarButtonShowsTheProgressPausedOrCounting()
    {
        var job = Job();
        job.State = TransferState.Running;
        Assert.Equal(TaskbarItemProgressState.Indeterminate, TransferStatusWindow.TaskbarProgress([job]).State);
        job.Progress = new TransferProgress("b.txt", 250, 1000, 100, null, 0, 1);
        Assert.Equal((TaskbarItemProgressState.Normal, 0.25), TransferStatusWindow.TaskbarProgress([job]));
        job.Pause();
        Assert.Equal((TaskbarItemProgressState.Paused, 0.25), TransferStatusWindow.TaskbarProgress([job]));
        job.Resume();
        job.State = TransferState.Completed;
        Assert.Equal(TaskbarItemProgressState.None, TransferStatusWindow.TaskbarProgress([job]).State);
    }

    /// <summary>
    /// Sol P3-1: the explorer's taskbar button is shared by the transfer window and CryptDrive's explorer windows (Windows
    /// groups them and shows one window's progress). Each counts the same transfers: those still going, of the queue and of
    /// the transfer window's own, each once. A transfer finished a moment ago (still shown in the transfer window for half
    /// a second) is in none, so the percent no longer changes with the window it is taken from.
    /// </summary>
    [Fact]
    public void EveryWindowOfTheExplorersButtonCountsTheSameTransfers()
    {
        var going = Job("b.txt をアップロード");
        going.State = TransferState.Running;
        going.Progress = new TransferProgress("b.txt", 250, 1000, 100, null, 0, 1);
        var finished = Job("a.txt をアップロード");
        finished.Progress = new TransferProgress("a.txt", 1000, 1000, 100, null, 1, 1);
        finished.State = TransferState.Completed;
        var other = Job("c.txt をアップロード");
        other.State = TransferState.Running;
        other.Progress = new TransferProgress("c.txt", 500, 1000, 100, null, 0, 1);
        IReadOnlyList<TransferJob> queue = [finished, going, other];
        var transferWindow = TransferStatusWindow.TaskbarProgress(TransferStatusWindow.TaskbarJobs(queue, [finished, going]));
        var explorer = TransferStatusWindow.TaskbarProgress(TransferStatusWindow.TaskbarJobs(queue, []));
        Assert.Equal(explorer, transferWindow);
        Assert.Equal([going, other], TransferStatusWindow.TaskbarJobs(queue, [finished, going]));
        Assert.Equal(TransferStatusWindow.TaskbarProgress([going, other]), transferWindow);
        Assert.Equal(TaskbarItemProgressState.Normal, transferWindow.State);
    }

    [Fact]
    public void TheHeadingNamesTheFoldersAsExplorersDoes()
    {
        var job = Job();
        Assert.Equal("コピー中: 写真 から 文書", TransferSection.HeadingFor(job, Places));
        job.Progress = new TransferProgress("a.txt", 0, 10, 0, null, 0, 120);
        Assert.Equal("120 個の項目をコピー中: 写真 から 文書", TransferSection.HeadingFor(job, Places));
        // The folders' names are parts of their own (drawn in the accent colour), the words around them not.
        Assert.Equal([("120 個の項目をコピー中: ", false), ("写真", true), (" から ", false), ("文書", true)], TransferSection.HeadingParts(job, Places));
        var move = new TransferJob("a を移動", "文書", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Move };
        Assert.Equal("移動中: 写真 から 文書", TransferSection.HeadingFor(move, Places));
        move.Progress = new TransferProgress("a", 0, 0, 0, null, 1, 3);
        Assert.Equal("3 個の項目を移動中: 写真 から 文書", TransferSection.HeadingFor(move, Places));
        Assert.Equal("C:", TransferSection.PlaceName(@"C:\"));
        Assert.Equal("文書", TransferSection.PlaceName("保管庫/文書/"));
    }

    [Fact]
    public void TheSpeedHistoryKeepsTheWholeTransferAlongItsProgress()
    {
        var history = new SpeedHistory();
        Assert.True(history.Sample(Seconds(0), 100, 0.1));
        Assert.False(history.Sample(Seconds(0.1), 999, 0.2));
        Assert.True(history.Sample(Seconds(1), double.NaN, 0.3));
        Assert.True(history.Sample(Seconds(2), -5, 0.25));
        Assert.Equal([100.0, 0, 0], history.Values);
        // (the progress never goes back)
        Assert.Equal([0.1, 0.3, 0.3], history.Progresses);
        for (var second = 3; second < 3 + 2 * SpeedHistory.Capacity; second++) history.Sample(Seconds(second), second, 0.3 + second / 10_000.0);
        Assert.InRange(history.Values.Count, SpeedHistory.Capacity / 2, SpeedHistory.Capacity);
        // (a long transfer keeps its whole line: the first speed and the last stay)
        Assert.Equal(100, history.Values[0]);
        Assert.Equal(2 + 2 * SpeedHistory.Capacity, history.Values[^1]);
        Assert.Equal(2 + 2 * SpeedHistory.Capacity, history.Peak);
    }

    [Fact]
    public void TheGraphRunsAlongThePartDoneWithTheSpeedsInItsLowerHalf()
    {
        var inner = new System.Windows.Rect(2, 2, 300, 80);
        Assert.Empty(SpeedGraph.Points([], [], inner, 0.5));
        // (as Windows' graph: across is how far the transfer was, up is the speed on a scale of twice the highest)
        var points = SpeedGraph.Points([10, 20, 5], [0, 0.25, 0.5], inner, 0.5);
        Assert.Equal([2.0, 77.0, 152.0], points.Select(point => point.X));
        Assert.Equal(40, SpeedGraph.Top([10, 20, 5]));
        Assert.Equal(82 - 20.0 / 40 * 80, points[1].Y, 3);
        Assert.Equal(82 - 10.0 / 40 * 80, points[0].Y, 3);
        Assert.All(points, point => Assert.InRange(point.Y, 42, 82));
        // (speeds kept without their progress spread evenly along the part done)
        var spread = SpeedGraph.Points([1, 1, 1], [double.NaN, double.NaN, double.NaN], inner, 0.5);
        Assert.Equal([2.0, 77.0, 152.0], spread.Select(point => point.X));
    }

    [Fact]
    public void JobsShowInOneWindowWithTheirGraphsAndItClosesWhenTheyAreOver()
    {
        Sta(() =>
        {
            NativeTransferProgress.Visible = false;
            try
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                var first = Job();
                var second = Job("b.txt をアップロード");
                var failures = new List<TransferJob>();
                first.State = TransferState.Running;
                NativeTransferProgress.Show(first, Places, dispatcher, failures.Add);
                NativeTransferProgress.Show(second, Places, dispatcher, failures.Add);
                var window = NativeTransferProgress.Window;
                Assert.NotNull(window);
                Assert.Equal([first, second], window!.Jobs);
                AssertExplorerIcon(window.Icon);
                Assert.Equal(WindowIdentity.Explorer, TransferStatusWindow.AppUserModelIdOf(window));

                // Details shown by default: the graph, the percent, the speed and the three lines.
                first.Progress = new TransferProgress(@"C:\Users\me\写真\a.txt", 500, 1000, 2 * 1024 * 1024, Seconds(12), 1, 3);
                window.SetDetailed(true);
                var section = window.SectionOf(first)!;
                Assert.True(section.ShowsGraph);
                Assert.Equal("3 個の項目をコピー中: 写真 から 文書", section.Heading);
                Assert.Equal("50% 完了", section.PercentText);
                Assert.Equal("速度: 2.0 MB/秒", section.SpeedText);
                Assert.Equal("名前: a.txt", section.NameLine);
                Assert.Equal("残り時間: 約 15 秒", section.RemainingLine);
                Assert.Equal("残りの項目: 2 (500 B)", section.ItemsLine);
                Assert.Equal([2.0 * 1024 * 1024], section.History.Values);
                Assert.Equal(section.History.Values, section.Graph.Samples);
                Assert.Equal(0.5, section.Graph.Progress);
                Assert.Equal("待機中", window.SectionOf(second)!.PercentText);
                Assert.StartsWith("2 件の操作を実行中 - ", window.Title);

                // ⏸ pauses the job (the graph turns yellow and stops), ▶ resumes it.
                Click(section.PauseButton);
                Assert.True(first.IsPaused);
                Assert.True(section.Graph.Paused);
                Assert.Equal("一時停止中 - 50% 完了", section.PercentText);
                Assert.Equal("操作を再開", section.PauseButton.ToolTip);
                // (the resume button is Windows 11's filled triangle: Segoe Fluent Icons' PlaySolid in dark mode)
                var resume = Assert.IsType<TransferIcon>(section.PauseButton.Content);
                Assert.Equal(TransferIconKind.Resume, resume.Kind);
                Assert.Equal(((char)0xF5B0).ToString(), TransferIcon.FluentGlyph(resume.Kind));
                Click(section.PauseButton);
                Assert.False(first.IsPaused);
                Assert.Equal("操作を一時停止", section.PauseButton.ToolTip);

                // Details hidden: the slim bar alone, for every section.
                window.SetDetailed(false);
                Assert.False(window.Detailed);
                Assert.False(section.ShowsGraph);
                Assert.Equal(0.5, section.Bar.Value);
                window.SetDetailed(true);
                Assert.True(section.ShowsGraph);

                // ✕ calls the job off; a failed one leaves the window and is said; the window closes with the last.
                second.State = TransferState.Running;
                Click(window.SectionOf(second)!.CancelButton);
                Assert.True(second.Token.IsCancellationRequested);
                second.State = TransferState.Canceled;
                second.SetFinished();
                PumpUntil(() => window.SectionOf(second) is null);
                Assert.Equal([first], window.Jobs);
                var closed = false;
                window.Closed += (_, _) => closed = true;
                first.Detail = "disk full";
                first.State = TransferState.Failed;
                first.SetFinished();
                PumpUntil(() => closed && failures.Count > 0);
                Assert.True(closed);
                Assert.Equal([first], failures);
                Assert.False(NativeTransferProgress.Shows(first));
                Assert.Null(NativeTransferProgress.Window);
            }
            finally
            {
                NativeTransferProgress.Visible = true;
                NativeTransferProgress.Window?.Close();
            }
        });
    }

    [Fact]
    public void ClosingTheWindowCallsItsTransfersOff()
    {
        Sta(() =>
        {
            NativeTransferProgress.Visible = false;
            try
            {
                var job = Job();
                job.State = TransferState.Running;
                NativeTransferProgress.Show(job, Places, Dispatcher.CurrentDispatcher, _ => { });
                NativeTransferProgress.Window!.Close();
                Assert.True(job.Token.IsCancellationRequested);
                Assert.Null(NativeTransferProgress.Window);
            }
            finally { NativeTransferProgress.Visible = true; }
        });
    }

    [Fact]
    public void AJobThatIsOverGetsNoWindow()
    {
        Sta(() =>
        {
            NativeTransferProgress.Visible = false;
            try
            {
                var job = Job();
                job.State = TransferState.Completed;
                NativeTransferProgress.Show(job, Places, Dispatcher.CurrentDispatcher, _ => { });
                Assert.Null(NativeTransferProgress.Window);
            }
            finally { NativeTransferProgress.Visible = true; }
        });
    }

    // ---------------------------------------------------------------- speed spike & Y-axis scaling regressions

    [Fact]
    public async Task SkipResumeUploadMeasuresOnlyUploadedBytesNotSkippedFiles()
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

        try
        {
            const long skippedSize = 500_000_000L; // 500 MB each (1 GB skipped in < 1 ms)
            const long uploadedSize = 1_000_000L;  // 1 MB paced over ~1.0 s (~1 MB/s)
            var fs = new PacedSkipUploadFs(
            [
                new CryptDrive.Explorer.VaultFsItem("ep01.mp4", "ep01.mp4", false, skippedSize, DateTime.UtcNow),
                new CryptDrive.Explorer.VaultFsItem("ep02.mp4", "ep02.mp4", false, skippedSize, DateTime.UtcNow),
            ]);
            CryptDrive.Explorer.ITransferSource[] sources =
            [
                new VirtualUploadSource("ep01.mp4", skippedSize),
                new VirtualUploadSource("ep02.mp4", skippedSize),
                new VirtualUploadSource("ep03.mp4", uploadedSize),
            ];
            var snapshots = new List<TransferProgress>();
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() =>
            {
                var created = queue.Upload(fs, sources, "", ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: false);
                created.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(TransferJob.Progress) && created.Progress is { } p)
                        lock (snapshots) snapshots.Add(p);
                };
                return created;
            });

            await job.Finished.WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["ep03.mp4"], fs.Uploaded);

            List<TransferProgress> recorded;
            lock (snapshots) recorded = [.. snapshots];
            Assert.NotEmpty(recorded);
            // Skipped files advance completion % and BytesDone immediately (like Explorer).
            Assert.True(recorded[0].BytesDone >= 2 * skippedSize, $"expected first progress past skipped bytes, got {recorded[0].BytesDone}");
            Assert.True(recorded[0].Percent >= 99.0, $"expected first percent >= 99%, got {recorded[0].Percent}");
            Assert.Equal(2, recorded[0].ItemsDone);
            // Speed reflects ONLY the non-skipped paced upload (~1 MB/s), never spiking from the 1 GB skipped files.
            var maxSpeed = recorded.Max(p => p.BytesPerSecond);
            Assert.InRange(maxSpeed, 100_000, 20_000_000);
        }
        finally
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public void ResetWindowAfterPauseResumeHoldsSpeedSteadyWithoutSpikingAndGuardsNegativeElapsed()
    {
        var estimate = new TransferEstimate(Seconds(5));
        // Negative elapsed (e.g. pause before transfer clock starts) never produces bogus speed or corrupts the window.
        estimate.Sample(Seconds(-3), 0);
        Assert.Equal(0, estimate.BytesPerSecond);
        Assert.Null(estimate.Remaining(10_000_000));

        // Establish steady 8 MB/s over 5 s.
        for (var second = 1; second <= 5; second++)
            estimate.Sample(Seconds(second), second * 8_000_000L);
        Assert.Equal(8_000_000, estimate.BytesPerSecond, 1);
        Assert.Equal(Seconds(10), estimate.Remaining(80_000_000)!.Value);

        // Out-of-order timestamp is clamped monotonically (no negative span or spike).
        estimate.Sample(Seconds(4.5), 40_000_000L);
        Assert.Equal(8_000_000, estimate.BytesPerSecond, 1);

        // Pause -> Resume with an immediate 8 MiB RAM buffer burst in 3 ms: ResetWindow keeps smoothed speed & ETA steady.
        estimate.ResetWindow(Seconds(5.003), 40_000_000L + (8L << 20));
        Assert.Equal(8_000_000, estimate.BytesPerSecond, 1);
        Assert.Equal(Seconds(10), estimate.Remaining(80_000_000)!.Value);

        // Sub-MinimumSpan sample after reset keeps steady speed; paced post-resume samples measure true ~8 MB/s without spiking.
        estimate.Sample(Seconds(5.203), 40_000_000L + (8L << 20) + 1_600_000L);
        Assert.Equal(8_000_000, estimate.BytesPerSecond, 1);
        estimate.Sample(Seconds(6.003), 40_000_000L + (8L << 20) + 8_000_000L);
        Assert.InRange(estimate.BytesPerSecond, 7_900_000, 8_100_000);

        // TransferJob.ResumeCount increments only on genuine active resumes, never on cancel or completion.
        var job = Job();
        job.State = TransferState.Running;
        Assert.Equal(0, job.ResumeCount);
        Assert.True(job.Pause());
        Assert.True(job.Resume());
        Assert.Equal(1, job.ResumeCount);
        Assert.True(job.Pause());
        job.Cancel();
        Assert.Equal(1, job.ResumeCount);

        var completed = Job();
        completed.State = TransferState.Running;
        Assert.True(completed.Pause());
        completed.State = TransferState.Completed;
        Assert.Equal(0, completed.ResumeCount);
    }

    [Fact]
    public void OutlierSpikeDoesNotCrushGraphScaleOnceEnoughSamplesExist()
    {
        // Under 20 samples: exact 2 * max behavior is preserved, and NaN never leaks out.
        Assert.Equal(40, SpeedGraph.Top([10, 20, 5]));
        Assert.Equal(1, SpeedGraph.Top([]));
        Assert.Equal(1, SpeedGraph.Top([double.NaN]));
        Assert.Equal(1, SpeedGraph.Top([10, 20], double.NaN));

        // 1 brief 1 GB/s spike followed by 30 steady 8 MB/s samples: 95th percentile scales Y-axis to 2 * 8 MB/s = 16 MB/s.
        var samples = new List<double> { 1_000_000_000 };
        var progresses = new List<double> { 0.0 };
        for (var i = 1; i <= 30; i++)
        {
            samples.Add(8_000_000);
            progresses.Add(i / 30.0);
        }
        Assert.Equal(16_000_000, SpeedGraph.Top(samples, 8_000_000));
        // Live current speed is never clipped.
        Assert.Equal(50_000_000, SpeedGraph.Top(samples, 25_000_000));

        // 8 MB/s renders at 50% graph height instead of crushed to < 1 px, while the 1 GB/s spike clips cleanly at inner.Top.
        var inner = new System.Windows.Rect(2, 2, 300, 80);
        var points = SpeedGraph.Points(samples, progresses, inner, 1.0, 8_000_000);
        Assert.Equal(inner.Top, points[0].Y, 3);
        Assert.Equal(inner.Bottom - 0.5 * inner.Height, points[^1].Y, 3);

        // TransferSection.Refresh waits for a measured speed before sampling into History, then still records 0 on mid-transfer stalls.
        Sta(() =>
        {
            var window = new TransferStatusWindow();
            try
            {
                var job = Job();
                job.State = TransferState.Running;
                job.Progress = new TransferProgress("ep03.mp4", 1_000_000_000, 1_001_000_000, 0, null, 2, 3);
                window.Add(job, Places);
                var section = window.SectionOf(job)!;
                Assert.Empty(section.History.Values);

                job.Progress = new TransferProgress("ep03.mp4", 1_000_400_000, 1_001_000_000, 8_000_000, Seconds(1), 2, 3);
                section.Refresh(Seconds(1), detailed: true);
                Assert.Equal([8_000_000.0], section.History.Values);

                // Once history has started, a real stall (0 B/s) is still recorded.
                job.Progress = new TransferProgress("ep03.mp4", 1_000_400_000, 1_001_000_000, 0, null, 2, 3);
                section.Refresh(Seconds(2), detailed: true);
                Assert.Equal([8_000_000.0, 0.0], section.History.Values);
            }
            finally { window.Close(); }
        });
    }

    private sealed class VirtualUploadSource(string name, long length) : CryptDrive.Explorer.ITransferSource
    {
        public string Name => name;
        public bool IsDirectory => false;
        public long Length => length;
        public DateTime? ModifiedUtc => DateTime.UtcNow;
        public string? LocalPath => null;
        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<Stream>(new MemoryStream(new byte[(int)Math.Min(length, 1 << 20)], writable: false));
        public Task<IReadOnlyList<CryptDrive.Explorer.ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<CryptDrive.Explorer.ITransferSource>>([]);
    }

    private sealed class PacedSkipUploadFs(IReadOnlyList<CryptDrive.Explorer.VaultFsItem> existing) : CryptDrive.Explorer.IVaultFileSystem
    {
        private readonly List<CryptDrive.Explorer.VaultFsItem> _items = [.. existing];
        public List<string> Uploaded { get; } = [];
        public string FsId => "skip-speed-test";
        public string DisplayName => "SkipSpeedTest";
        public event Action<string>? Changed { add { } remove { } }
        public Task<IReadOnlyList<CryptDrive.Explorer.VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<CryptDrive.Explorer.VaultFsItem>>(folder.Length == 0 ? [.. _items] : []);
        public Task<CryptDrive.Explorer.VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(_items.FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase)));
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public async Task WriteAsync(string path, CryptDrive.Explorer.ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            Uploaded.Add(path);
            await using var stream = await source.OpenReadAsync(cancellationToken);
            var buffer = new byte[200_000];
            long totalRead = 0;
            while (totalRead < source.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, source.Length - totalRead)), cancellationToken);
                if (read == 0) break;
                await Task.Delay(220, cancellationToken);
                totalRead += read;
                progress?.Invoke(totalRead);
            }
            _items.Add(new CryptDrive.Explorer.VaultFsItem(path, Path.GetFileName(path), false, source.Length, DateTime.UtcNow));
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
}

// ============================================================================
// Consolidated from: UploadChecksTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Upload;
using Xunit;

/// <summary>What is checked before a direct upload, shared by the dialog and the paste into a vault folder.</summary>
public sealed class UploadChecksTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveTests-" + Guid.NewGuid().ToString("N"));
    private readonly VaultProfile _vault;

    public UploadChecksTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "Vault", "docs"));
        Directory.CreateDirectory(Path.Combine(_root, "Elsewhere"));
        File.WriteAllText(Path.Combine(_root, "Elsewhere", "a.txt"), "a");
        _vault = new VaultProfile { Name = "Work", ExplorerSync = true, SyncFolder = Path.Combine(_root, "Vault") + "\\" };
    }

    [Fact]
    public void TheExplorerFolderTellsTheVaultAndTheFolderInIt()
    {
        var vaults = new[] { new VaultProfile { Name = "Hidden", ExplorerSync = false, SyncFolder = Path.Combine(_root, "Vault") }, _vault };
        Assert.Equal((_vault, ""), VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "Vault")));
        Assert.Equal((_vault, ""), VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "Vault") + "\\"));
        Assert.Equal((_vault, "docs/2026"), VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "Vault", "docs", "2026")));
        Assert.Equal((_vault, "DOCS"), VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "VAULT", "DOCS")));
        Assert.Null(VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "Vault2")));
        Assert.Null(VaultCatalog.ExplorerFolderOf(vaults, Path.Combine(_root, "Elsewhere")));
    }

    [Fact]
    public void TheSourcesAreRefusedWhenMissingAWholeDriveOrAlreadyInAVault()
    {
        var profiles = new[] { _vault };
        Assert.Null(UploadChecks.SourceProblem([Path.Combine(_root, "Elsewhere", "a.txt"), Path.Combine(_root, "Elsewhere")], profiles));
        Assert.Equal("送るものがありません", UploadChecks.SourceProblem([], profiles)?.Title);
        Assert.Equal("見つかりません", UploadChecks.SourceProblem([Path.Combine(_root, "missing.txt")], profiles)?.Title);
        Assert.Equal("ドライブ全体は送れません", UploadChecks.SourceProblem([Path.GetPathRoot(_root)!.TrimEnd('\\')], profiles)?.Title);
        var inside = UploadChecks.SourceProblem([Path.Combine(_root, "Vault", "docs")], profiles);
        Assert.Equal("すでに保管庫の中にあります", inside?.Title);
        Assert.Contains("Work", inside?.Message);
    }

    /// <summary>
    /// B6 (Sol #4): an item of a vault's Windows Explorer folder spelled so that its path does not start with the folder
    /// ("\\?\C:\…", a subst drive standing for the folder) is inside it all the same, by what its folders are: refused with
    /// the same message, never uploaded and then deleted. A source outside is proven outside; one whose folders cannot be
    /// read is sent but not proven outside (a cut keeps it).
    /// </summary>
    [Fact]
    public void AnAliasOfTheVaultsFolderIsInsideByWhatItIs()
    {
        var profiles = new[] { _vault };
        var placeholder = Path.Combine(_root, "Vault", "docs", "p.txt");
        File.WriteAllText(placeholder, "p");
        // "\\?\": the same file under a path that does not start with the vault's folder.
        var extended = @"\\?\" + placeholder;
        Assert.Null(VaultCatalog.ExplorerFolderOf(profiles, extended));
        var refused = UploadChecks.SourceProblem([extended], profiles, out var proven);
        Assert.Equal("すでに保管庫の中にあります", refused?.Title);
        Assert.Contains("Work", refused?.Message);
        Assert.False(proven);
        // (the folder itself under that spelling, too)
        Assert.Equal("すでに保管庫の中にあります", UploadChecks.SourceProblem([@"\\?\" + Path.Combine(_root, "Vault")], profiles)?.Title);
        // A file of elsewhere: outside, proven.
        Assert.Null(UploadChecks.SourceProblem([Path.Combine(_root, "Elsewhere", "a.txt")], profiles, out proven));
        Assert.True(proven);

        // A subst drive's spelling: "Alias" stands for the vault's folder (it is that folder, as S:\ is under subst).
        var alias = Path.Combine(_root, "Alias");
        Directory.CreateDirectory(Path.Combine(alias, "docs"));
        File.WriteAllText(Path.Combine(alias, "docs", "q.txt"), "q");
        var vaultFolder = Path.Combine(_root, "Vault");
        UploadChecks.IdentityForTesting.Value = (path, directory) =>
            CryptDrive.Windows.FileHandles.IdentityOf(string.Equals(path.TrimEnd('\\'), alias, StringComparison.OrdinalIgnoreCase) ? vaultFolder : path, directory);
        try
        {
            Assert.Equal("すでに保管庫の中にあります", UploadChecks.SourceProblem([Path.Combine(alias, "docs", "q.txt")], profiles, out proven)?.Title);
            Assert.False(proven);
            // A folder above the vault's, under another spelling: it holds the vault.
            UploadChecks.IdentityForTesting.Value = (path, directory) =>
                CryptDrive.Windows.FileHandles.IdentityOf(string.Equals(path.TrimEnd('\\'), alias, StringComparison.OrdinalIgnoreCase) ? _root : path, directory);
            Assert.Equal("保管庫のフォルダーを含むフォルダーは送れません", UploadChecks.SourceProblem([alias], profiles)?.Title);
            // A folder above the source that cannot be read: sent, but not proven outside.
            var elsewhere = Path.Combine(_root, "Elsewhere");
            UploadChecks.IdentityForTesting.Value = (path, directory) =>
                string.Equals(path.TrimEnd('\\'), elsewhere, StringComparison.OrdinalIgnoreCase) ? null : CryptDrive.Windows.FileHandles.IdentityOf(path, directory);
            Assert.Null(UploadChecks.SourceProblem([Path.Combine(elsewhere, "a.txt")], profiles, out proven));
            Assert.False(proven);
        }
        finally { UploadChecks.IdentityForTesting.Value = null; }
    }

    [Fact]
    public void TheDestinationIsNormalizedAndChecked()
    {
        Assert.Equal("", UploadChecks.NormalizeDestination(" / "));
        Assert.Equal("docs/2026", UploadChecks.NormalizeDestination("\\docs\\2026/"));
        Assert.Equal("docs/photos", UploadChecks.NormalizeDestination("docs//photos"));
        Assert.Throws<ArgumentException>(() => UploadChecks.NormalizeDestination("docs/a:b"));
        Assert.Equal("Work", UploadChecks.DestinationName(_vault, ""));
        Assert.Equal("2026", UploadChecks.DestinationName(_vault, "docs/2026"));
        Assert.Equal("a/b", UploadChecks.Combine("a", "b"));
        Assert.Equal("b", UploadChecks.Combine("", "b"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: HardeningTests.cs (2 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// UI safety checks: choice dialogs laid out so no choice is cut off, and password advice without refusing a short one.
/// </summary>
public sealed class HardeningTests
{
    [Theory]
    [InlineData(new[] { "はい", "いいえ" }, false)]
    [InlineData(new[] { "パスワードで解錠", "回復キーで解錠" }, false)]
    [InlineData(new[] { "Unlock with password", "Unlock with recovery key" }, true)]
    [InlineData(new[] { "Fotos", "Arbeit", "Privat" }, true)]
    public void Many_or_long_choices_are_stacked(string[] options, bool stacked) =>
        Assert.Equal(stacked, Dialogs.StacksChoices(options));

    [Fact]
    public void A_short_password_gets_a_hint_but_is_not_refused()
    {
        Assert.NotNull(CryptDriveWindow.PasswordAdvice("short"));
        Assert.Null(CryptDriveWindow.PasswordAdvice("long enough"));
        Assert.Null(CryptDriveWindow.PasswordAdvice(""));
    }
}
}

// ============================================================================
// Consolidated from: ReleaseHardeningTests.cs (16 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// The security audit's hardening before v1.0: decrypted names held to Windows' own rules, long-name (.c9s) entries
/// checked against their hash, the masterkey's wrapped keys checked for their length, the recovery key kept out of
/// clipboard history, vault names that always make one folder, and the typed-words guard before deleting a vault.
/// </summary>
public sealed class ReleaseHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveReleaseHardeningTests", Guid.NewGuid().ToString("N"));

    private static void OnSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA test did not finish");
        failure?.Throw();
    }

    [Theory]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("...")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("Com1")]
    [InlineData("LPT9.log")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("photo‮gpj.exe")]
    [InlineData("a‪b")]
    [InlineData("a⁦b")]
    [InlineData("a⁩b")]
    [InlineData("a‎b")]
    [InlineData("a‏b")]
    [InlineData("a؜b")]
    public void UnsafeDecryptedNamesAreLeftOut(string name) => Assert.False(NativeVault.IsSafeName(name));

    [Theory]
    [InlineData("写真 (1).jpg")]
    [InlineData("..hidden")]
    [InlineData("CONSOLE.txt")]
    [InlineData("COM10")]
    [InlineData("com0")]
    [InlineData("a.b.c")]
    [InlineData("مرحبا.txt")]
    public void OrdinaryNamesStay(string name) => Assert.True(NativeVault.IsSafeName(name));

    [Fact]
    public async Task ALongNameEntryWhoseHashDoesNotMatchOrIsDamagedIsLeftOutAlone()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        using var vault = new NativeVault(created.Folder, key);
        var first = new string('長', 120) + ".txt";
        var second = new string('短', 120) + ".txt";
        await vault.WriteAsync(first, new MemoryStream([1]));
        await vault.WriteAsync(second, new MemoryStream([2]));
        await vault.WriteAsync("ok.txt", new MemoryStream([3]));
        var nodes = Directory.EnumerateDirectories(created.Folder, "*.c9s", SearchOption.AllDirectories).ToList();
        Assert.Equal(2, nodes.Count);
        var root = Path.GetDirectoryName(nodes[0])!;

        // Swapped: a node holding the full name of the other one (its folder name is not that name's hash).
        var swapped = Path.Combine(root, "AAAAAAAAAAAAAAAAAAAAAAAAAAA=.c9s");
        Directory.CreateDirectory(swapped);
        File.Copy(Path.Combine(nodes[0], "name.c9s"), Path.Combine(swapped, "name.c9s"));
        File.Copy(Path.Combine(nodes[0], "contents.c9r"), Path.Combine(swapped, "contents.c9r"));
        // Damaged: a name.c9s too short to hold any name.
        var damaged = Path.Combine(root, "BBBBBBBBBBBBBBBBBBBBBBBBBBB=.c9s");
        Directory.CreateDirectory(damaged);
        File.WriteAllText(Path.Combine(damaged, "name.c9s"), "x");
        File.Copy(Path.Combine(nodes[0], "contents.c9r"), Path.Combine(damaged, "contents.c9r"));
        var empty = Path.Combine(root, "CCCCCCCCCCCCCCCCCCCCCCCCCCC=.c9s");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "name.c9s"), "");

        using var again = new NativeVault(created.Folder, key);
        Assert.Equal(new[] { first, second, "ok.txt" }.Order(StringComparer.Ordinal), (await again.ListAsync("")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AWrappedKeyOfAnyOtherLengthThanFortyBytesIsRefused()
    {
        var kek = RandomNumberGenerator.GetBytes(32);
        var wrapped = CryptomatorVaultCreator.AesKeyWrap(kek, RandomNumberGenerator.GetBytes(32));
        Assert.Equal(40, wrapped.Length);
        Assert.Equal(32, CryptomatorVaultCreator.AesKeyUnwrap(kek, wrapped).Length);
        foreach (var length in new[] { 0, 8, 16, 24, 32, 48, 72 })
            Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.AesKeyUnwrap(kek, new byte[length]));
    }

    /// <summary>What is uploaded or renamed obeys the same rules as the listing (run-2's improvement 3): never hidden after it.</summary>
    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("LPT1")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("photo‮gpj.exe")]
    [InlineData("a⁦b")]
    [InlineData("a	b")]
    public void UploadedAndRenamedNamesFollowTheListingsRules(string name)
    {
        Assert.False(NativeVault.IsSafeName(name));
        Assert.Throws<ArgumentException>(() => VaultFileNames.Validate(name));
    }

    [Theory]
    [InlineData("report.txt")]
    [InlineData("写真 2026")]
    [InlineData(".gitignore")]
    [InlineData("console.log")]
    public void OrdinaryNamesStillPass(string name)
    {
        Assert.True(NativeVault.IsSafeName(name));
        VaultFileNames.Validate(name);
    }

    /// <summary>A suffixed credential name that is taken too is never reused (run-2's improvement 5): another entry is never overwritten.</summary>
    [Fact]
    public void ACredentialNameIsNeverOneAlreadyTaken()
    {
        const string id = "a1b2c3d4e5";
        Assert.Equal("CryptDrive: 仕事", VaultKeys.CredentialTarget(id, "仕事", []));
        Assert.Equal("CryptDrive: 仕事 (a1b2c3)", VaultKeys.CredentialTarget(id, "仕事", ["CryptDrive: 仕事"]));
        Assert.Equal("CryptDrive: 仕事 (a1b2c3) 2", VaultKeys.CredentialTarget(id, "仕事", ["CryptDrive: 仕事", "cryptdrive: 仕事 (A1B2C3)"]));
        var taken = new List<string> { "CryptDrive: 仕事", "CryptDrive: 仕事 (a1b2c3)", "CryptDrive: 仕事 (a1b2c3) 2", "CryptDrive: 仕事 (a1b2c3) 3" };
        var target = VaultKeys.CredentialTarget(id, "仕事", taken);
        Assert.DoesNotContain(target, taken, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("CryptDrive: 仕事 (a1b2c3) 4", target);
    }

    [Fact]
    public void TheRecoveryKeyIsCopiedOutOfClipboardHistoryAndTheCloudClipboard() => OnSta(() =>
    {
        var data = Dialogs.SecretDataObject("ABCD-EFGH");
        Assert.Equal("ABCD-EFGH", data.GetData(DataFormats.UnicodeText));
        Assert.True(data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"));
        foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            var value = Assert.IsType<MemoryStream>(data.GetData(format));
            Assert.Equal(0, BitConverter.ToInt32(value.ToArray()));
        }
    });

    /// <summary>
    /// Ctrl+C, Ctrl+Insert and the context menu's Copy in the recovery key's box (all ApplicationCommands.Copy) carry the
    /// same marks as the "コピー" button, not just the plain text WPF puts on the clipboard by itself.
    /// </summary>
    [Fact]
    public void TheRecoveryKeyBoxCopiesOutOfClipboardHistoryToo() => OnSta(() =>
    {
        var box = Dialogs.RecoveryKeyBox("TEST-ONLY-RECOVERY-KEY");
        // What WPF is about to put on the clipboard, after the box's own handler; the copy is then called off, so the
        // test never touches the user's clipboard.
        IDataObject? copied = null;
        DataObject.AddCopyingHandler(box, (_, e) => { copied = e.DataObject; e.CancelCommand(); });
        var window = new Window { Content = box, Width = 300, Height = 100, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000 };
        window.Show();
        try
        {
            Assert.True(box.IsReadOnly);
            box.Focus();
            box.SelectAll();
            Assert.True(ApplicationCommands.Copy.CanExecute(null, box));
            ApplicationCommands.Copy.Execute(null, box);
            Assert.NotNull(copied);
            Assert.Equal("TEST-ONLY-RECOVERY-KEY", copied!.GetData(DataFormats.UnicodeText));
            Assert.True(copied.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"));
            foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                var value = Assert.IsType<MemoryStream>(copied.GetData(format));
                Assert.Equal(0, BitConverter.ToInt32(value.ToArray()));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(". .", "Vault")]
    [InlineData(" .. ", "Vault")]
    [InlineData("..写真..", "写真")]
    [InlineData("CON", "_CON")]
    [InlineData("a:b", "a_b")]
    public void AVaultsExplorerFolderIsAlwaysOneFolderInsideItsParent(string name, string folder)
    {
        var parent = Path.Combine(_root, "CryptDrive");
        var existing = new[] { new VaultProfile { SyncFolder = Path.Combine(parent, "Other") } };
        Assert.Equal(Path.Combine(parent, folder), VaultCatalog.DefaultSyncFolder(name, existing));
    }

    [Fact]
    public void ARenamedVaultGetsAnExplorerFolderOfItsNewNameBesideTheOldOne()
    {
        var parent = Path.Combine(_root, "CryptDrive");
        var old = Path.Combine(parent, "古い名前");
        var others = new[] { new VaultProfile { SyncFolder = Path.Combine(parent, "取られた") } };
        Assert.Equal(Path.Combine(parent, "新しい名前"), VaultCatalog.RenamedSyncFolder(old, "新しい名前", others));
        Assert.Equal(Path.Combine(parent, "取られた (2)"), VaultCatalog.RenamedSyncFolder(old, "取られた", others));
        Assert.Equal(old, VaultCatalog.RenamedSyncFolder(old, "古い名前", others));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("name.")]
    [InlineData("NUL")]
    [InlineData("..")]
    public void AVaultNameThatCannotBeAFolderIsRefused(string name) => Assert.NotNull(VaultCatalog.NameProblem(name));

    [Theory]
    [InlineData("仕事")]
    [InlineData("My Vault (2)")]
    [InlineData("家族の写真 2026")]
    public void AnOrdinaryVaultNameIsTaken(string name) => Assert.Null(VaultCatalog.NameProblem(name));

    [Fact]
    public void TheDriveVaultPathFollowsTheNewName()
    {
        Assert.Equal("/My Drive/CryptDrive/新しい", Google.GoogleDriveVaults.RenamedPath("/My Drive/CryptDrive/古い", "新しい"));
        Assert.Equal("新しい", Google.GoogleDriveVaults.RenamedPath("古い", "新しい"));
    }

    [Fact]
    public void AnOldExplorerFolderGoesOnlyWhenNothingInItIsKeptOnThisPc()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_root, "old-empty", "a", "b")).Parent!.Parent!.FullName;
        Assert.True(VaultCatalog.RemoveCloudOnlyLeftover(empty));
        Assert.False(Directory.Exists(empty));

        var kept = Directory.CreateDirectory(Path.Combine(_root, "old-kept", "a")).Parent!.FullName;
        File.WriteAllText(Path.Combine(kept, "a", "local.txt"), "data on this PC");
        Assert.False(VaultCatalog.RemoveCloudOnlyLeftover(kept));
        Assert.True(File.Exists(Path.Combine(kept, "a", "local.txt")));
        Assert.False(VaultCatalog.RemoveCloudOnlyLeftover(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void TheDeletionWordsAreTypedNeverPasted() => OnSta(() =>
    {
        var box = Dialogs.TypedOnlyBox();
        var window = new Window { Content = box, Width = 300, Height = 100, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000 };
        window.Show();
        try
        {
            // The Paste command (Ctrl+V, Shift+Insert, the menu's "Paste") cannot run in it, it has no menu, takes no drop.
            Assert.False(ApplicationCommands.Paste.CanExecute(null, box));
            Assert.Null(box.ContextMenu);
            Assert.False(box.AllowDrop);
            // What is typed is taken as it is.
            box.Text = CryptDriveWindow.DeletePhrase;
            Assert.Equal("delete my data", box.Text);
        }
        finally { window.Close(); }
    });

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
}
