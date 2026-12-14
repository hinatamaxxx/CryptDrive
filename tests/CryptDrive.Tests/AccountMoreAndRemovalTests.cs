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

namespace CryptDrive.Tests;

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
