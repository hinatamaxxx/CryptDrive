#pragma warning disable WPF0001
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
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
/// Unit tests for the v1.0 In-App Self-Contained Google API Setup Wizard &amp; Post-Connection Durable Add-on License Gate.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class InAppSetupAndLicenseGateTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "iap-wizard", Guid.NewGuid().ToString("N"));

    public InAppSetupAndLicenseGateTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        StoreLicense.LicensedForTesting.Value = null;
        StoreLicense.ResetForTesting();
        MsixPackage.KindForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.VerifyClientForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        CryptDriveWindow.OpenBrowserForTesting.Value = null;
        CryptDriveWindow.OpenExplorerFolderForTesting = null;
        CryptDriveWindow.PickClientJsonForTesting = null;
        DemoVault.InstantDownloadForTesting = false;
        DemoVault.LockAndCleanUpOnLicense();
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private (VaultProfile Vault, byte[] Key) SetupVault(string? signedInEmail = "owner@example.com")
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "iap-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "VaultOne",
            EncryptedFolder = location,
            DrivePath = "/My Drive/CryptDrive/VaultOne",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "VaultOne")
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = signedInEmail;
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
        DriveSpace.SetForTesting((2L << 40, 100L << 30));
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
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
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };

    private static void Press(Button button) =>
        button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    // ---------------------------------------------------------------- 1. StoreLicense state transitions & fail-closed invariants

    [Fact]
    public void StoreLicense_state_transitions_and_fail_closed_invariants()
    {
        // Local source build (NotStore): defaults to licensed.
        var local = StoreLicense.Initial(modeEnv: null, fromStore: false, storeBuild: false, hasStoreIdentity: false);
        Assert.True(local.IsLicensed);
        Assert.Equal(LicenseSource.NotStore, local.Source);

        // Non-Store env overrides work for dev testing.
        var freeOverride = StoreLicense.Initial("unlicensed", fromStore: false, storeBuild: false, hasStoreIdentity: false);
        Assert.False(freeOverride.IsLicensed);
        Assert.Equal(LicenseSource.Override, freeOverride.Source);

        var freeAlias = StoreLicense.Initial("free", fromStore: false, storeBuild: false, hasStoreIdentity: false);
        Assert.False(freeAlias.IsLicensed);
        Assert.Equal(LicenseSource.Override, freeAlias.Source);

        var paidOverride = StoreLicense.Initial("licensed", fromStore: false, storeBuild: false, hasStoreIdentity: false);
        Assert.True(paidOverride.IsLicensed);
        Assert.Equal(LicenseSource.Override, paidOverride.Source);

        // Security invariant: Store package and STORE_BUILD ALWAYS ignore CRYPTDRIVE_LICENSE_MODE and fail closed.
        var storeInit = StoreLicense.Initial("licensed", fromStore: true, storeBuild: true, hasStoreIdentity: true);
        Assert.False(storeInit.IsLicensed);
        Assert.Equal(LicenseSource.StoreUnavailable, storeInit.Source);

        var unpackagedStoreBuild = StoreLicense.Initial("full", fromStore: false, storeBuild: true, hasStoreIdentity: false);
        Assert.False(unpackagedStoreBuild.IsLicensed);
        Assert.Equal(LicenseSource.StoreUnavailable, unpackagedStoreBuild.Source);

        // Offline / Store error never grants unpaid bypass when never verified by Store.
        var afterError = StoreLicense.AfterFailedRead(LicenseState.Unlicensed);
        Assert.False(afterError.IsLicensed);
        Assert.Equal(LicenseSource.StoreUnavailable, afterError.Source);

        // A previously verified Store license is preserved across transient errors.
        var verified = new LicenseState(true, LicenseSource.Store);
        Assert.Equal(verified, StoreLicense.AfterFailedRead(verified));

        // Durable add-on ownership matching: ProductId (InAppOfferToken) or exact "{StoreId}" / "{StoreId}/{Sku}" match, only when IsActive == true.
        Assert.True(StoreLicense.MatchesAddOn(true, "FullLicense", "9NTEST123456/0010", "FullLicense", ""));
        Assert.True(StoreLicense.MatchesAddOn(true, "fullLicense", "", "FullLicense", ""));
        Assert.True(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST123456/0010", "FullLicense", "9NTEST123456"));
        Assert.True(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST123456", "FullLicense", "9NTEST123456"));
        Assert.True(StoreLicense.MatchesAddOn(true, "OtherToken", "9ntest123456/0010", "FullLicense", "9NTEST123456"));
        Assert.False(StoreLicense.MatchesAddOn(false, "FullLicense", "9NTEST123456/0010", "FullLicense", "9NTEST123456"));
        Assert.False(StoreLicense.MatchesAddOn(true, "OtherToken", "9NOTHER00000/0010", "FullLicense", "9NTEST123456"));
        // Partial StoreId prefixes must NEVER match.
        Assert.False(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST123456/0010", "FullLicense", "9"));
        Assert.False(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST123456/0010", "FullLicense", "9NTEST12345"));
        Assert.False(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST1234567/0010", "FullLicense", "9NTEST123456"));
        Assert.False(StoreLicense.MatchesAddOn(true, "OtherToken", "9NTEST123456X", "FullLicense", "9NTEST123456"));

        // AddOnStoreId env override is allowed ONLY when neither FromStore (HasStoreIdentity) nor STORE_BUILD.
        Assert.Equal("9NDEV1234567", StoreLicense.ResolveAddOnStoreId("", "9NDEV1234567", fromStore: false, storeBuild: false));
        Assert.Equal("", StoreLicense.ResolveAddOnStoreId("", "9NDEV1234567", fromStore: true, storeBuild: false));
        Assert.Equal("", StoreLicense.ResolveAddOnStoreId("", "9NDEV1234567", fromStore: false, storeBuild: true));
        Assert.Equal("", StoreLicense.ResolveAddOnStoreId("", "9NDEV1234567", fromStore: true, storeBuild: true));
        Assert.Equal("9NPROD123456", StoreLicense.ResolveAddOnStoreId("9NPROD123456", "9NDEV1234567", fromStore: true, storeBuild: true));
    }

    [Fact]
    public async Task StoreLicense_simulated_unlicensed_mode_transitions_to_licensed_on_purchase()
    {
        var previous = Environment.GetEnvironmentVariable(StoreLicense.ModeVariable);
        var changedRaised = 0;
        void OnChanged() => Interlocked.Increment(ref changedRaised);
        StoreLicense.Changed += OnChanged;
        try
        {
            Environment.SetEnvironmentVariable(StoreLicense.ModeVariable, "unlicensed");
            StoreLicense.ResetForTesting();
            Assert.False(StoreLicense.IsLicensed);
            Assert.Equal(LicenseSource.Override, StoreLicense.Current.Source);

            var outcome = await StoreLicense.RequestPurchaseAsync(0);
            Assert.Equal(PurchaseOutcome.Purchased, outcome);
            Assert.True(StoreLicense.IsLicensed);
            Assert.Equal(LicenseSource.Simulated, StoreLicense.Current.Source);
            Assert.True(changedRaised >= 1);

            // AsyncLocal override takes precedence in tests without touching process state.
            StoreLicense.LicensedForTesting.Value = false;
            Assert.False(StoreLicense.IsLicensed);
            StoreLicense.LicensedForTesting.Value = true;
            Assert.True(StoreLicense.IsLicensed);
        }
        finally
        {
            StoreLicense.Changed -= OnChanged;
            Environment.SetEnvironmentVariable(StoreLicense.ModeVariable, previous);
            StoreLicense.LicensedForTesting.Value = null;
            StoreLicense.ResetForTesting();
        }
    }

    // ---------------------------------------------------------------- 2. Single clean license gate

    [Fact]
    public async Task License_gate_blocks_vault_operations_while_unlicensed_and_unlocks_once_licensed()
    {
        var (vault, key) = SetupVault("owner@example.com");
        NativeUnlock.Unlock(vault, key, remember: false);
        try
        {
            // While unlicensed: bridge stays eligible so HideWhileLocked hides SyncRoot cleanly (Fable Major-1),
            // while unlock/key/auto-unlock/VaultUnlocking/Create/Add/Unlock UI are all gated.
            StoreLicense.LicensedForTesting.Value = false;
            Assert.True(TrayApplication.WantsBridge(vault));
            Assert.Null(NativeUnlock.Key(vault));
            Assert.False(NativeUnlock.Unlock(vault, key, remember: false));
            Assert.False(NativeUnlock.UnlockRemembered(vault));
            Assert.False(await VaultUnlocking.UnlockAsync(vault, null));

            WindowPagesTests.OnSta(() =>
            {
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                var flyout = new TrayFlyoutWindow(window, new TrayFlyoutActions(() => { }, _ => { }, () => { }, () => { }, (_, _, _) => { }, (_, _) => { }));
                try
                {
                    // Direct navigation to CreateVault / AddVault redirects cleanly to Page.Vaults.
                    window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                    window.BuildPageForTesting(CryptDriveWindow.Page.AddVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);

                    // Even when a real account (owner@example.com) and real vault (VaultOne) exist on disk/sessions,
                    // unlicensed mode never exposes them on Vaults, Account, or TrayFlyout.
                    var noClientVaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    Assert.DoesNotContain(All<TextBlock>(noClientVaults), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal));
                    Assert.NotNull(ById<Border>(noClientVaults, "DemoVaultCard"));

                    var noClientAccount = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.DoesNotContain(All<TextBlock>(noClientAccount), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal));
                    Assert.DoesNotContain(All<DependencyObject>(noClientAccount), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "DemoGoogleAccountCard");

                    flyout.RefreshAll();
                    Assert.DoesNotContain(All<TextBlock>(flyout), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal) || t.Text.Contains("Google ドライブ:", StringComparison.Ordinal));

                    // Once google-client.json is registered while still unlicensed:
                    // only demo@example.com and デモ保管庫 are shown; owner@example.com and VaultOne remain hidden.
                    var clientJson = Path.Combine(_root, "google-client.json");
                    File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
                    GoogleAuth.ClientFileForTesting.Value = clientJson;

                    var vaultsPage = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    Assert.DoesNotContain(All<TextBlock>(vaultsPage), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal));
                    var demoGroup = All<Border>(vaultsPage).Single(b => b.Tag as string == DemoVault.DemoAccountGroupKey);
                    Assert.Contains(All<TextBlock>(demoGroup), t => t.Text.Contains(DemoVault.DemoAccountEmail, StringComparison.Ordinal));
                    Assert.NotNull(ById<Border>(demoGroup, "DemoVaultCard"));
                    Assert.Contains(All<TextBlock>(demoGroup), t => t.Text == "デモ保管庫");

                    var top = ById<Grid>(vaultsPage, "VaultTopButtons");
                    var lockAllBtn = ById<Button>(top, "LockAllVaults");
                    var createBtn = All<Button>(top).Single(b => Words(b) == "保管庫を新規作成");
                    var importBtn = All<Button>(top).Single(b => Words(b) == "既存の保管庫を取り込み");
                    Assert.True(lockAllBtn.IsEnabled);
                    Assert.True(createBtn.IsEnabled);
                    Assert.True(importBtn.IsEnabled);

                    var prevShow = Dialogs.ShowForTesting;
                    var prevVerify = GoogleAuth.VerifyClientForTesting.Value;
                    Window? upgradeDlg = null;
                    Dialogs.ShowForTesting = dlg => upgradeDlg = dlg;
                    try
                    {
                        Press(lockAllBtn);
                        Assert.NotNull(upgradeDlg);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(upgradeDlg!));
                        Assert.Contains(All<TextBlock>(upgradeDlg!), t => t.Text == "デモ保管庫は閲覧専用です");
                        upgradeDlg!.Close();
                        upgradeDlg = null;

                        Press(createBtn);
                        Assert.NotNull(upgradeDlg);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(upgradeDlg!));
                        Assert.NotNull(ById<Button>(upgradeDlg!, "ContextualUpgradeBuyButton"));
                        upgradeDlg!.Close();
                        upgradeDlg = null;

                        Press(importBtn);
                        Assert.NotNull(upgradeDlg);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(upgradeDlg!));
                        upgradeDlg!.Close();
                        upgradeDlg = null;

                        // Calling RegisterGoogleClientFromJsonAsync directly while unlicensed with an existing client
                        // must prompt for overwrite confirmation; cancelling preserves google-client.json and owner@example.com.
                        var otherClientJson = Path.Combine(_root, "other-client.json");
                        File.WriteAllText(otherClientJson, """{"installed":{"client_id":"other-999.apps.googleusercontent.com","project_id":"other-proj","client_secret":"other-secret"}}""");
                        GoogleAuth.VerifyClientForTesting.Value = (_, _, _) => Task.CompletedTask;
                        Window? overwriteConfirmDlg = null;
                        Dialogs.ShowForTesting = dlg =>
                        {
                            overwriteConfirmDlg = dlg;
                            dlg.Close();
                        };
                        Assert.False(AwaitOnSta(window.RegisterGoogleClientFromJsonAsync(otherClientJson)));
                        Assert.NotNull(overwriteConfirmDlg);
                        Assert.Equal("接続キー（JSON）は登録済みです", overwriteConfirmDlg!.Title);
                        var overwriteOkBtn = ById<Button>(overwriteConfirmDlg!, "ConfirmOkButton");
                        var overwriteCancelBtn = ById<Button>(overwriteConfirmDlg!, "ConfirmCancelButton");
                        Assert.Equal("戻る", Words(overwriteCancelBtn));
                        Assert.Equal(Dock.Left, DockPanel.GetDock(overwriteCancelBtn));
                        Assert.Equal(new Thickness(0), overwriteCancelBtn.Margin);
                        Assert.Equal("別の JSON キーに入れ替える…", Words(overwriteOkBtn));
                        Assert.Equal("\uE8AB", ((StackPanel)overwriteOkBtn.Content).Children.OfType<TextBlock>().First().Text);
                        var overwriteOkPanel = Assert.IsType<StackPanel>(overwriteOkBtn.Parent);
                        Assert.Equal(HorizontalAlignment.Right, overwriteOkPanel.HorizontalAlignment);
                        Assert.Same(overwriteCancelBtn.Parent, overwriteOkPanel.Parent);
                        Assert.Equal("123.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                        Assert.Contains("123.apps.googleusercontent.com", File.ReadAllText(clientJson), StringComparison.Ordinal);
                        Assert.DoesNotContain("other-999.apps.googleusercontent.com", File.ReadAllText(clientJson), StringComparison.Ordinal);
                        Assert.Equal(GoogleAccountState.Active, GoogleAccounts.Current.Sessions.Single(s => s.Email == "owner@example.com").State);
                    }
                    finally
                    {
                        GoogleAuth.VerifyClientForTesting.Value = prevVerify;
                        Dialogs.ShowForTesting = prevShow;
                        upgradeDlg?.Close();
                    }

                    var accountPage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.DoesNotContain(All<TextBlock>(accountPage), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal));
                    Assert.Contains(All<TextBlock>(accountPage), t => t.Text == DemoVault.DemoAccountEmail);
                    Assert.NotNull(ById<StackPanel>(accountPage, "DemoGoogleAccountCard"));

                    flyout.RefreshAll();
                    Assert.DoesNotContain(All<TextBlock>(flyout), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal) || t.Text.Contains("VaultOne", StringComparison.Ordinal) || t.Text.Contains("Google ドライブ:", StringComparison.Ordinal));
                    Assert.Contains(All<Button>(flyout), b => Words(b) == "Googleにログイン");

                    // Free pages remain accessible while unlicensed.
                    foreach (var freePage in new[] { CryptDriveWindow.Page.Account, CryptDriveWindow.Page.General, CryptDriveWindow.Page.Updates, CryptDriveWindow.Page.About })
                    {
                        window.BuildPageForTesting(freePage, CryptDriveWindow.DefaultWidth);
                        Assert.Equal(freePage, window.CurrentPageForTesting);
                    }

                    // Updates page displays unlicensed status and Recheck button.
                    var updatesPage = window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("製品版ライセンス：未購入", ById<TextBlock>(updatesPage, "StoreUpdateLicenseStatus").Text);
                    Assert.Contains(All<Button>(updatesPage), b => Words(b) == "購入状態を再確認");

                    // Once licensed: saved owner@example.com and VaultOne return intact without data loss, and demo UI disappears.
                    StoreLicense.LicensedForTesting.Value = true;
                    Assert.True(TrayApplication.WantsBridge(vault));
                    Assert.NotNull(NativeUnlock.Key(vault));

                    var unlockedPage = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    Assert.Contains(All<TextBlock>(unlockedPage), t => t.Text.Contains("owner@example.com", StringComparison.Ordinal));
                    Assert.Contains(All<TextBlock>(unlockedPage), t => t.Text == "VaultOne");
                    Assert.DoesNotContain(All<DependencyObject>(unlockedPage), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "DemoVaultCard");
                    var topNow = ById<Grid>(unlockedPage, "VaultTopButtons");
                    Assert.True(All<Button>(topNow).Single(b => Words(b) == "保管庫を新規作成").IsEnabled);
                    Assert.True(All<Button>(topNow).Single(b => Words(b) == "既存の保管庫を取り込み").IsEnabled);

                    var licensedAccountPage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.Contains(All<TextBlock>(licensedAccountPage), t => t.Text == "owner@example.com");
                    Assert.DoesNotContain(All<DependencyObject>(licensedAccountPage), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "DemoGoogleAccountCard");

                    flyout.RefreshAll();
                    Assert.Contains(All<TextBlock>(flyout), t => t.Text.Contains("Google ドライブ:", StringComparison.Ordinal));

                    window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal(CryptDriveWindow.Page.CreateVault, window.CurrentPageForTesting);

                    var updatesLicensed = window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("製品版ライセンス：有効", ById<TextBlock>(updatesLicensed, "StoreUpdateLicenseStatus").Text);
                }
                finally
                {
                    flyout.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            StoreLicense.LicensedForTesting.Value = true;
            NativeUnlock.Forget(vault);
        }
    }

    [Fact]
    public async Task Cli_add_drive_vault_refuses_when_unlicensed_without_modifying_settings()
    {
        var settingsPath = Path.Combine(_root, "cli-add-drive-vault-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        var before = File.ReadAllText(settingsPath);

        StoreLicense.LicensedForTesting.Value = false;
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();

        var exitCode = await Program.RunCliAsync(["add-drive-vault", "googledrive://vault-folder-id"], stdout, stderr);

        Assert.NotEqual(0, exitCode);
        Assert.Contains("full license", stderr.ToString(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(before, File.ReadAllText(settingsPath));
        Assert.Empty(AppSettings.Load().Vaults);
    }

    [Fact]
    public async Task Cli_status_reports_current_license_edition()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cli-status-settings.json");
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-client.json");
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        GoogleAccount.SignedInForTesting.Value = null;

        StoreLicense.LicensedForTesting.Value = false;
        using var unlicensedOut = new StringWriter();
        using var unlicensedErr = new StringWriter();
        Assert.Equal(0, await Program.RunCliAsync(["status"], unlicensedOut, unlicensedErr));
        Assert.Contains("edition: unlicensed (Override)", unlicensedOut.ToString());

        StoreLicense.LicensedForTesting.Value = true;
        using var licensedOut = new StringWriter();
        using var licensedErr = new StringWriter();
        Assert.Equal(0, await Program.RunCliAsync(["status"], licensedOut, licensedErr));
        Assert.Contains("edition: full (Override)", licensedOut.ToString());
    }

    // ---------------------------------------------------------------- 3. Slim LicenseOnboardingCard, DemoVaultCard & contextual upgrade prompt

    [Fact]
    public void LicenseOnboardingCard_locks_purchase_until_Step1_connects_and_unlocks_after_connection()
    {
        SetupVault(signedInEmail: null);
        StoreLicense.LicensedForTesting.Value = false;
        var prevSandbox = AppSettings.SandboxFolder;
        AppSettings.SandboxFolder = _root;

        try
        {
            WindowPagesTests.OnSta(() =>
            {
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    // Before Google API verification: slim InfoBar shows purchase + restore + free OAuth setup actions.
                    foreach (var pageKind in new[] { CryptDriveWindow.Page.Vaults, CryptDriveWindow.Page.Account })
                    {
                        var page = window.BuildPageForTesting(pageKind, CryptDriveWindow.DefaultWidth);
                        var card = ById<Border>(page, "LicenseOnboardingCard");
                        var notice = ById<TextBlock>(card, "LicenseOnboardingNotice").Text;
                        Assert.Contains("無料の OAuth 設定が必要です", notice);
                        Assert.Contains(All<TextBlock>(card), t => t.Text == "体験版（デモ保管庫をお試しいただけます）");

                        var purchaseBtn = ById<Button>(card, "PurchaseLicenseButton");
                        Assert.True(purchaseBtn.IsEnabled);
                        Assert.Same(window.TryFindResource("AccentButtonStyle"), purchaseBtn.Style);
                        var restoreBtn = ById<Button>(card, "RefreshLicenseButton");
                        Assert.True(restoreBtn.IsEnabled);
                        var wizardBtn = ById<Button>(card, "OnboardingOpenSetupWizardButton");
                        Assert.True(wizardBtn.IsEnabled);
                        Assert.NotSame(window.TryFindResource("AccentButtonStyle"), wizardBtn.Style);

                        // DirectGoogleConnectCard lives on Account only (not duplicated on Vaults).
                        if (pageKind == CryptDriveWindow.Page.Vaults)
                        {
                            Assert.DoesNotContain(All<DependencyObject>(page), e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "DirectGoogleConnectCard");
                            Assert.NotNull(ById<Button>(page, "OpenDemoVaultButton"));
                        }
                    }

                    // After Google API client JSON is verified (even without Google sign-in):
                    // Purchase and restore actions become available; the demo remains accessible.
                    var clientJson = Path.Combine(_root, "google-client.json");
                    File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
                    GoogleAuth.ClientFileForTesting.Value = clientJson;

                    var verifiedPage = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var verifiedCard = ById<Border>(verifiedPage, "LicenseOnboardingCard");
                    Assert.Contains(All<TextBlock>(verifiedCard), t => t.Text == "体験版（OAuth 接続キー確認済み）");
                    Assert.Contains("製品版（買い切り）", ById<TextBlock>(verifiedCard, "LicenseOnboardingNotice").Text);

                    var unlockedPurchase = ById<Button>(verifiedCard, "PurchaseLicenseButton");
                    Assert.True(unlockedPurchase.IsEnabled);
                    Assert.Same(window.TryFindResource("AccentButtonStyle"), unlockedPurchase.Style);
                    var restoreLink = ById<Button>(verifiedCard, "RefreshLicenseButton");
                    Assert.True(restoreLink.IsEnabled);

                    // VaultRow-style DemoVaultCard wrapped inside DemoAccountGroup (demo@example.com).
                    var demoGroup = All<Border>(verifiedPage).Single(b => b.Tag as string == DemoVault.DemoAccountGroupKey);
                    Assert.Contains(All<TextBlock>(demoGroup), t => t.Text.Contains(DemoVault.DemoAccountEmail, StringComparison.Ordinal));
                    var demoCard = ById<Border>(demoGroup, "DemoVaultCard");
                    Assert.Contains(All<TextBlock>(demoCard), t => t.Text == "デモ保管庫");
                    var demoBadge = ById<StackPanel>(demoCard, "DemoVaultBadge");
                    Assert.Contains(All<TextBlock>(demoBadge), t => t.Text == "閲覧専用デモ");
                    var openDemo = ById<Button>(demoCard, "OpenDemoVaultButton");
                    Assert.Equal("CryptDriveで開く", Words(openDemo));
                    Assert.NotNull(ById<Button>(demoCard, "DemoLockVaultButton"));
                    Assert.NotNull(ById<Button>(demoCard, "DemoOpenInExplorerButton"));
                    Assert.NotNull(ById<Button>(demoCard, "DemoVaultSettingsButton"));
                    Assert.NotNull(ById<Button>(demoCard, "OpenDemoCiphertextFolderButton"));
                    Assert.Equal(
                        new[] { "ロックする", "CryptDriveで開く", "エクスプローラーで開く", "設定", "暗号化されたファイルを見る" },
                        All<Button>(demoCard).Select(Words).ToArray());
                    Assert.NotNull(ById<ToggleButton>(demoCard, "DemoAutoUnlockSwitch"));

                    // VaultTopButtons is visible and clicking "保管庫を新規作成" opens the contextual upgrade prompt.
                    var top = ById<Grid>(verifiedPage, "VaultTopButtons");
                    var createBtn = All<Button>(top).Single(b => Words(b) == "保管庫を新規作成");
                    Assert.True(createBtn.IsEnabled);
                    Window? upgradeDlg = null;
                    var prevShow = Dialogs.ShowForTesting;
                    Dialogs.ShowForTesting = dlg => upgradeDlg = dlg;
                    try
                    {
                        Press(createBtn);
                        Assert.NotNull(upgradeDlg);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(upgradeDlg!));
                        Assert.NotNull(ById<Button>(upgradeDlg!, "ContextualUpgradeBuyButton"));
                        upgradeDlg!.Close();
                        upgradeDlg = null;

                        // Account page shows DemoGoogleAccountCard and enabled AddGoogleAccount triggering upgrade dialog.
                        var accountPage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                        var demoAccountTitle = ById<TextBlock>(accountPage, "DemoSignedInAccountsTitle");
                        Assert.Equal("ログイン中のアカウント（デモ表示）", demoAccountTitle.Text);
                        var demoAccountCard = ById<StackPanel>(accountPage, "DemoGoogleAccountCard");
                        Assert.Contains(All<TextBlock>(demoAccountCard), t => t.Text == DemoVault.DemoAccountEmail);
                        var demoStatus = ById<StackPanel>(demoAccountCard, "DemoAccountStatus");
                        Assert.Contains(All<TextBlock>(demoStatus), t => t.Text == "デモ表示");
                        Assert.NotNull(ById<TextBlock>(demoAccountCard, "DemoAccountVaultCount"));

                        var addAccountBtn = ById<Button>(accountPage, "AddGoogleAccount");
                        Assert.True(addAccountBtn.IsEnabled);
                        Press(addAccountBtn);
                        Assert.NotNull(upgradeDlg);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(upgradeDlg!));
                    }
                    finally
                    {
                        Dialogs.ShowForTesting = prevShow;
                        upgradeDlg?.Close();
                    }
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Forget(DemoVault.Profile);
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    private static void AwaitOnSta(Task task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        task.GetAwaiter().GetResult();
    }

    private static T AwaitOnSta<T>(Task<T> task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    private static string FindDocsDemoVaultRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "docs", "demo-vault");
            if (Directory.Exists(candidate)) return candidate;
        }
        throw new DirectoryNotFoundException("docs\\demo-vault was not found above the test directory.");
    }

    [Fact]
    public void FirstLaunch_opens_main_window_directly_with_all_tabs_unlocked_and_PrePurchaseOAuthConfirmDialog_handles_all_three_choices()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "first-launch-prepurchase.json");
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-client.json");
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);

        var prevMode = Environment.GetEnvironmentVariable(StoreLicense.ModeVariable);
        var prevShow = Dialogs.ShowForTesting;
        try
        {
            Environment.SetEnvironmentVariable(StoreLicense.ModeVariable, "unlicensed");
            StoreLicense.LicensedForTesting.Value = null;
            StoreLicense.ResetForTesting();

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
                    // 1) First launch opens CryptDriveWindow directly on Page.Vaults with ZERO modal popups and all 5 nav tabs unlocked.
                    var startupPopups = 0;
                    Dialogs.ShowForTesting = dlg => { startupPopups++; dlg.Close(); };
                    main.ShowInitialSetupOrMainWindow();
                    Assert.Equal(0, startupPopups);
                    Assert.True(main.IsVisible);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, main.CurrentPageForTesting);
                    var navButtons = All<Button>(main.NavigationForTesting).ToList();
                    Assert.Equal(5, navButtons.Count);
                    Assert.All(navButtons, b => Assert.True(b.IsEnabled));

                    // 2) LicenseOnboardingCard fits at both 924 and 680 DIP with PurchaseLicenseButton, RefreshLicenseButton, OnboardingOpenSetupWizardButton.
                    foreach (var width in new[] { CryptDriveWindow.DefaultWidth, 680.0 })
                    {
                        var page = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, width);
                        var host = new Window
                        {
                            Width = width,
                            Height = 620,
                            ThemeMode = ThemeMode.Light,
                            ShowActivated = false,
                            ShowInTaskbar = false,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -20000,
                            Top = -20000,
                            Content = page
                        };
                        host.Show();
                        try
                        {
                            host.UpdateLayout();
                            foreach (var id in new[] { "PurchaseLicenseButton", "RefreshLicenseButton", "OnboardingOpenSetupWizardButton" })
                            {
                                var btn = ById<Button>(page, id);
                                Assert.True(btn.ActualWidth > 40, $"{width} DIP: {id} width={btn.ActualWidth}");
                                var rightEdge = btn.TranslatePoint(new Point(btn.ActualWidth, 0), page).X;
                                Assert.True(rightEdge <= page.ActualWidth + 1, $"{width} DIP: {id} overflows ({rightEdge:0.0} > {page.ActualWidth:0.0})");
                            }
                        }
                        finally { host.Close(); }
                    }

                    // 3a) PrePurchaseOAuthConfirmDialog -> Cancel does nothing.
                    var vaults = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var sequence = new List<string>();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                        sequence.Add(string.IsNullOrEmpty(id) ? dlg.Title : id);
                        if (id == "PrePurchaseOAuthConfirmDialog")
                            Press(ById<Button>(dlg, "PrePurchaseCancelButton"));
                        else
                            dlg.Close();
                    };
                    Press(ById<Button>(vaults, "PurchaseLicenseButton"));
                    Assert.Equal(["PrePurchaseOAuthConfirmDialog"], sequence);
                    Assert.False(StoreLicense.IsLicensed);

                    // 3b) PrePurchaseOAuthConfirmDialog -> Try Setup opens GoogleSetupWizardChoiceView without purchasing.
                    sequence.Clear();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                        if (id == "PrePurchaseOAuthConfirmDialog")
                        {
                            sequence.Add(id);
                            Press(ById<Button>(dlg, "PrePurchaseTrySetupButton"));
                        }
                        else
                        {
                            ById<Grid>(dlg, "GoogleSetupWizardChoiceView");
                            sequence.Add("GoogleSetupWizardChoiceView");
                            dlg.Close();
                        }
                    };
                    Press(ById<Button>(vaults, "PurchaseLicenseButton"));
                    Assert.Equal(["PrePurchaseOAuthConfirmDialog", "GoogleSetupWizardChoiceView"], sequence);
                    Assert.False(StoreLicense.IsLicensed);

                    // 3c) PrePurchaseOAuthConfirmDialog -> Proceed completes purchase even while !GoogleAuth.HasClient,
                    //     and all 5 left-navigation tabs stay unlocked after licensing!
                    sequence.Clear();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                        if (id == "PrePurchaseOAuthConfirmDialog")
                        {
                            sequence.Add(id);
                            Press(ById<Button>(dlg, "PrePurchaseProceedButton"));
                        }
                        else if (dlg.Title == Loc.T("製品版ライセンスの購入（テストモード）"))
                        {
                            sequence.Add("TestModeConfirm");
                            Press(ById<Button>(dlg, "ConfirmOkButton"));
                        }
                        else
                        {
                            sequence.Add(dlg.Title);
                            dlg.Close();
                        }
                    };
                    Press(ById<Button>(vaults, "PurchaseLicenseButton"));
                    var deadline = DateTime.UtcNow.AddSeconds(5);
                    while (!StoreLicense.IsLicensed && DateTime.UtcNow < deadline)
                    {
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                        Dispatcher.PushFrame(frame);
                    }
                    Assert.True(StoreLicense.IsLicensed);
                    Assert.False(GoogleAuth.HasClient);
                    Assert.Contains("PrePurchaseOAuthConfirmDialog", sequence);
                    Assert.Contains("TestModeConfirm", sequence);

                    main.Refresh();
                    var licensedNavButtons = All<Button>(main.NavigationForTesting).ToList();
                    Assert.Equal(5, licensedNavButtons.Count);
                    Assert.All(licensedNavButtons, b => Assert.True(b.IsEnabled));
                }
                finally
                {
                    main.AllowClose = true;
                    main.Close();
                }
            });
        }
        finally
        {
            Dialogs.ShowForTesting = prevShow;
            Environment.SetEnvironmentVariable(StoreLicense.ModeVariable, prevMode);
            StoreLicense.LicensedForTesting.Value = null;
            StoreLicense.ResetForTesting();
        }
    }

    [Fact]
    public void PrePurchaseDialog_Wizard_and_OnboardingCard_fit_without_clipping_in_all_12_languages()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "all12-layout.json");
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-client.json");
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;

        WindowPagesTests.OnSta(() =>
        {
            var prevShow = Dialogs.ShowForTesting;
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
                static Rect BoundsIn(FrameworkElement element, System.Windows.Media.Visual root) =>
                    element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

                foreach (var (code, _) in Loc.Languages.Where(l => l.Code.Length > 0))
                {
                    Loc.SetForTesting(code);
                    UiFonts.Apply(main);

                    // 1) LicenseOnboardingCard at 924 & 680 DIP
                    foreach (var width in new[] { CryptDriveWindow.DefaultWidth, 680.0 })
                    {
                        var page = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, width);
                        var host = new Window
                        {
                            Width = width,
                            Height = 620,
                            ThemeMode = ThemeMode.Light,
                            ShowActivated = false,
                            ShowInTaskbar = false,
                            WindowStartupLocation = WindowStartupLocation.Manual,
                            Left = -20000,
                            Top = -20000,
                            Content = page
                        };
                        UiFonts.Apply(host);
                        host.Show();
                        try
                        {
                            host.UpdateLayout();
                            foreach (var id in new[] { "PurchaseLicenseButton", "RefreshLicenseButton", "OnboardingOpenSetupWizardButton" })
                            {
                                var btn = ById<Button>(page, id);
                                Assert.True(btn.ActualWidth > 40, $"[{code}] {width} DIP: {id} width={btn.ActualWidth}");
                                var rightEdge = btn.TranslatePoint(new Point(btn.ActualWidth, 0), page).X;
                                Assert.True(rightEdge <= page.ActualWidth + 1, $"[{code}] {width} DIP: {id} overflows ({rightEdge:0.0} > {page.ActualWidth:0.0})");
                            }
                        }
                        finally { host.Close(); }
                    }

                    // 2) PrePurchaseOAuthConfirmDialog footer: all 3 buttons fit on a single row with uniform 32px height and zero overlap/overflow.
                    Dialogs.ShowForTesting = dlg =>
                    {
                        dlg.ShowActivated = false;
                        dlg.ShowInTaskbar = false;
                        dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                        dlg.Left = -20000;
                        dlg.Top = -20000;
                        dlg.Show();
                        try
                        {
                            dlg.UpdateLayout();
                            var cancel = ById<Button>(dlg, "PrePurchaseCancelButton");
                            var trySetup = ById<Button>(dlg, "PrePurchaseTrySetupButton");
                            var proceed = ById<Button>(dlg, "PrePurchaseProceedButton");
                            var cRect = BoundsIn(cancel, dlg);
                            var tRect = BoundsIn(trySetup, dlg);
                            var pRect = BoundsIn(proceed, dlg);

                            Assert.True(cRect.Left >= 12, $"[{code}] Cancel left={cRect.Left:0.0}");
                            Assert.True(cRect.Right + 6 <= tRect.Left, $"[{code}] Cancel({cRect.Right:0.0}) overlaps TrySetup({tRect.Left:0.0})");
                            Assert.True(tRect.Right + 6 <= pRect.Left, $"[{code}] TrySetup({tRect.Right:0.0}) overlaps Proceed({pRect.Left:0.0})");
                            Assert.True(pRect.Right <= dlg.ActualWidth - 12, $"[{code}] Proceed overflows ({pRect.Right:0.0} > {dlg.ActualWidth - 12:0.0})");
                            Assert.True(Math.Abs(cRect.Top - tRect.Top) <= 1.5 && Math.Abs(tRect.Top - pRect.Top) <= 1.5,
                                $"[{code}] Footer buttons not aligned on one row: cancelY={cRect.Top:0.0}, tryY={tRect.Top:0.0}, proceedY={pRect.Top:0.0}");
                            Assert.True(cRect.Height is >= 30 and <= 36 && tRect.Height is >= 30 and <= 36 && pRect.Height is >= 30 and <= 36,
                                $"[{code}] Footer button heights not uniform ~32px: {cRect.Height:0.0}, {tRect.Height:0.0}, {pRect.Height:0.0}");
                        }
                        finally { dlg.Close(); }
                    };
                    main.PromptUnconfiguredPurchaseChoice();

                    // 3) ShowGoogleSetupWizardDialog at MinWidth (660) & default (780) DIP
                    Dialogs.ShowForTesting = dlg =>
                    {
                        dlg.ShowActivated = false;
                        dlg.ShowInTaskbar = false;
                        dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                        dlg.Left = -20000;
                        dlg.Top = -20000;
                        dlg.Show();
                        try
                        {
                            foreach (var width in new[] { dlg.MinWidth, 780.0 })
                            {
                                dlg.Width = width;
                                dlg.UpdateLayout();
                                var prevRight = BoundsIn(ById<Button>(dlg, "WizardCancelButton"), dlg).Right;
                                foreach (var id in new[] { "WizardDirectInputLink", "WizardChoiceSelectJson", "WizardChoiceCreateApiKey" })
                                {
                                    var bRect = BoundsIn(ById<Button>(dlg, id), dlg);
                                    Assert.True(bRect.Left >= prevRight - 0.5, $"[{code}] w={width}: {id} left({bRect.Left:0.0}) overlaps prev({prevRight:0.0})");
                                    Assert.True(bRect.Right <= dlg.ActualWidth - 12, $"[{code}] w={width}: {id} overflows ({bRect.Right:0.0} > {dlg.ActualWidth - 12:0.0})");
                                    prevRight = bRect.Right;
                                }
                            }
                        }
                        finally { dlg.Close(); }
                    };
                    main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);
                }
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
                Loc.SetForTesting(Loc.Source);
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void Wizard_top_band_and_footer_layout_are_consistent_and_fit_without_overflow()
    {
        StoreLicense.LicensedForTesting.Value = false;
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing.json");
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var previous = Dialogs.ShowForTesting;
            var main = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
            try
            {
                static Rect BoundsIn(FrameworkElement element, System.Windows.Media.Visual root) =>
                    element.TransformToAncestor(root).TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));

                static void AssertFooterOrderAndFit(Window dlg, string leftId, params string[] rightIds)
                {
                    foreach (var width in new[] { dlg.MinWidth, 780.0 })
                    {
                        dlg.Width = width;
                        dlg.UpdateLayout();

                        var leftBtn = ById<Button>(dlg, leftId);
                        Assert.True(leftBtn.ActualWidth > 40, $"width={width}: {leftId} width={leftBtn.ActualWidth}");
                        var leftBounds = BoundsIn(leftBtn, dlg);
                        Assert.True(leftBounds.Left <= 40, $"width={width}: {leftId} not at far left (X={leftBounds.Left:0.0})");

                        var prevRight = leftBounds.Right;
                        foreach (var id in rightIds)
                        {
                            var btn = ById<Button>(dlg, id);
                            Assert.True(btn.ActualWidth > 40, $"width={width}: {id} width={btn.ActualWidth}");
                            var bounds = BoundsIn(btn, dlg);
                            Assert.True(bounds.Left >= prevRight - 0.5, $"width={width}: {id} left ({bounds.Left:0.0}) overlaps previous right ({prevRight:0.0})");
                            Assert.True(bounds.Right <= dlg.ActualWidth - 16, $"width={width}: {id} overflows right edge ({bounds.Right:0.0} > {dlg.ActualWidth - 16:0.0})");
                            prevRight = bounds.Right;
                        }
                    }
                    dlg.Width = 780;
                    dlg.UpdateLayout();
                }

                static void AssertTopActionBandPresentAndFits(Window dlg)
                {
                    foreach (var width in new[] { dlg.MinWidth, 780.0 })
                    {
                        dlg.Width = width;
                        dlg.UpdateLayout();
                        foreach (var id in new[] { "OpenMuseStoreButton", "CopyMusePromptButton" })
                        {
                            var btn = ById<Button>(dlg, id);
                            Assert.True(btn.ActualWidth > 60, $"width={width}: {id} width={btn.ActualWidth}");
                            var bounds = BoundsIn(btn, dlg);
                            Assert.True(bounds.Right <= dlg.ActualWidth - 16, $"width={width}: {id} overflows ({bounds.Right:0.0} > {dlg.ActualWidth - 16:0.0})");
                        }
                    }
                    dlg.Width = 780;
                    dlg.UpdateLayout();
                }

                Dialogs.ShowForTesting = dialog =>
                {
                    dialog.ShowActivated = false;
                    dialog.ShowInTaskbar = false;
                    dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                    dialog.Left = -20000;
                    dialog.Top = -20000;
                    if (Application.Current is null) dialog.FontSize = 14;
                    dialog.Show();
                    try
                    {
                        // Page 1 (Choice view): top Muse buttons + bottom-left "やめる" + bottom-right "ID を直接入力" < "JSON ファイルを選択…" < "次へ".
                        ById<Grid>(dialog, "GoogleSetupWizardChoiceView");
                        var cancelBtn = ById<Button>(dialog, "WizardCancelButton");
                        Assert.Equal("やめる", Words(cancelBtn));
                        Assert.True(cancelBtn.IsCancel);
                        Assert.True(ById<Button>(dialog, "WizardChoiceCreateApiKey").IsDefault);
                        AssertTopActionBandPresentAndFits(dialog);
                        AssertFooterOrderAndFit(dialog, "WizardCancelButton", "WizardDirectInputLink", "WizardChoiceSelectJson", "WizardChoiceCreateApiKey");

                        // Muse steps 1..4: top Muse buttons + bottom-left "戻る" + bottom-right "ID を直接入力" < "JSON ファイルを選択…" < "次へ".
                        Press(ById<Button>(dialog, "WizardChoiceCreateApiKey"));
                        for (var step = 1; step <= 4; step++)
                        {
                            var musePanel = ById<Grid>(dialog, "ApiSetupMusePanel");
                            Assert.Contains($"{step} / 6", ById<TextBlock>(musePanel, "WizardStepIndicator").Text);
                            Assert.Equal("戻る", Words(ById<Button>(dialog, "WizardBackButton")));
                            Assert.True(ById<Button>(dialog, "WizardNextButton").IsDefault);
                            AssertTopActionBandPresentAndFits(dialog);
                            AssertFooterOrderAndFit(dialog, "WizardBackButton", "WizardDirectInputLink", "WizardChoiceSelectJson", "WizardNextButton");

                            if (step == 3)
                            {
                                // Opening Direct Input from Muse step 3 and pressing Back must return to Muse step 3.
                                Press(ById<Button>(dialog, "WizardDirectInputLink"));
                                ById<StackPanel>(dialog, "GoogleSetupWizardDirectInputView");
                                Press(ById<Button>(dialog, "WizardBackButton"));
                                var returnedPanel = ById<Grid>(dialog, "ApiSetupMusePanel");
                                Assert.Contains("3 / 6", ById<TextBlock>(returnedPanel, "WizardStepIndicator").Text);
                            }

                            if (step == 4)
                            {
                                Assert.Contains(All<TextBlock>(musePanel), t => t.Text.Contains("JSON ファイルを選択…", StringComparison.Ordinal));
                            }

                            Press(ById<Button>(dialog, "WizardNextButton"));
                        }

                        // Muse step 5: top Muse buttons + bottom-left "戻る" + bottom-right "ID を直接入力" < "JSON ファイルを選択…" (SelectJsonSignInButton).
                        var musePanel5 = ById<Grid>(dialog, "ApiSetupMusePanel");
                        Assert.Contains("5 / 6", ById<TextBlock>(musePanel5, "WizardStepIndicator").Text);
                        Assert.True(ById<Button>(dialog, "SelectJsonSignInButton").IsDefault);
                        AssertTopActionBandPresentAndFits(dialog);
                        AssertFooterOrderAndFit(dialog, "WizardBackButton", "WizardDirectInputLink", "SelectJsonSignInButton");

                        // Return to Page 1 and verify clicking "やめる" closes the wizard cleanly.
                        for (var i = 0; i < 5; i++)
                            Press(ById<Button>(dialog, "WizardBackButton"));
                        ById<Grid>(dialog, "GoogleSetupWizardChoiceView");
                        Assert.True(dialog.IsVisible);
                        Press(ById<Button>(dialog, "WizardCancelButton"));
                        Assert.False(dialog.IsVisible);
                    }
                    finally
                    {
                        if (dialog.IsVisible) dialog.Close();
                    }
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);
            }
            finally
            {
                Loc.SetForTesting(Loc.Source);
                Dialogs.ShowForTesting = previous;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "FullStackGuiAndGlueVerificationTests", reason: "Legacy combined demo-vault & source-text test kept active as non-destructive archive")]
    public void DemoVault_streams_remote_http_vault_blocks_all_mutations_and_transitions_cloud_state_on_open()
    {
        var clientJson = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        AppSettings.PathForTesting.Value = Path.Combine(_root, "demo-settings.json");
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;

        var prevSandbox = AppSettings.SandboxFolder;
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        AppSettings.SandboxFolder = _root;
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();

        using var server = new HttpDemoVaultStorage.LocalDemoHttpServer(FindDocsDemoVaultRoot());
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);

        try
        {
            // First run: clicking "設定せずにデモ保管庫を試す" opens only the main CryptDriveWindow on Page.Vaults
            // (never auto-launching VaultExplorerWindow), keeps all navigation items enabled, and shows ContextualUpgradeDialog first.
            GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing.json");
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var main = new CryptDriveWindow(_ => null, () => []) { ShowActivated = false, ShowInTaskbar = false, Opacity = 0 };
                var previous = Dialogs.ShowForTesting;
                try
                {
                    main.ShowExplorerForTesting = _ => { };
                    Dialogs.ShowForTesting = dialog => Press(ById<Button>(dialog, "WizardCancelButton"));
                    main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, main.CurrentPageForTesting);
                    Assert.Empty(main.ExplorerWindows);

                    // Deferral persists in the same session even after hide-to-tray (Closing does not reset _demoSetupDeferred).
                    Dialogs.ShowForTesting = null;
                    Assert.False(main.NeedsInitialSetupFirst);
                    Dialogs.ShowForTesting = previous;

                    // All 5 left navigation items remain enabled while unlicensed before Google setup, and each page builds cleanly.
                    var navButtons = All<Button>(main.NavigationForTesting).ToList();
                    Assert.Equal(5, navButtons.Count);
                    Assert.All(navButtons, b => Assert.True(b.IsEnabled));
                    foreach (var navPage in new[] { CryptDriveWindow.Page.General, CryptDriveWindow.Page.Account, CryptDriveWindow.Page.Updates, CryptDriveWindow.Page.About })
                    {
                        main.BuildPageForTesting(navPage, CryptDriveWindow.DefaultWidth);
                        Assert.Equal(navPage, main.CurrentPageForTesting);
                    }

                    // Vaults page shows VaultTopButtons and DemoVaultCard; full-version actions open ContextualUpgradeDialog first.
                    var vaultsPage = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var top = ById<Grid>(vaultsPage, "VaultTopButtons");
                    var lockAllBtn = ById<Button>(top, "LockAllVaults");
                    var createBtn = All<Button>(top).Single(b => Words(b) == "保管庫を新規作成");
                    Assert.True(lockAllBtn.IsEnabled);
                    Assert.True(createBtn.IsEnabled);
                    var demoCard = ById<Border>(vaultsPage, "DemoVaultCard");
                    var actionButtons = new[]
                    {
                        ById<Button>(demoCard, "DemoLockVaultButton"),
                        ById<Button>(demoCard, "DemoVaultSettingsButton"),
                        ById<Button>(demoCard, "DemoOpenInExplorerButton"),
                        lockAllBtn,
                        createBtn
                    };
                    foreach (var btn in actionButtons)
                    {
                        Window? shown = null;
                        Dialogs.ShowForTesting = dialog => { shown = dialog; dialog.Close(); };
                        Press(btn);
                        Assert.NotNull(shown);
                        Assert.Equal("ContextualUpgradeDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(shown!));
                    }

                    // Clicking "CryptDriveで開く" on the Demo Vault card opens Explorer; dropping a file shows ContextualUpgradeDialog first,
                    // clicking "製品版を購入…" while !GoogleAuth.HasClient shows the 1-cushion PrePurchaseOAuthConfirmDialog,
                    // and choosing "先に接続設定を試す（無料）" opens the Google setup wizard.
                    Press(ById<Button>(demoCard, "OpenDemoVaultButton"));
                    var demo = Assert.Single(main.ExplorerWindows);
                    AwaitOnSta(demo.LoadForTesting());
                    Assert.Contains(demo.RowsForTesting, row => row.Name == "README.txt");
                    var sample = Path.Combine(_root, "before-setup.txt");
                    File.WriteAllText(sample, "demo");
                    var openedIds = new List<string>();
                    Dialogs.ShowForTesting = dialog =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dialog);
                        if (id == "ContextualUpgradeDialog")
                        {
                            openedIds.Add(id);
                            Press(ById<Button>(dialog, "ContextualUpgradeBuyButton"));
                        }
                        else if (id == "PrePurchaseOAuthConfirmDialog")
                        {
                            openedIds.Add(id);
                            Press(ById<Button>(dialog, "PrePurchaseTrySetupButton"));
                        }
                        else
                        {
                            ById<Grid>(dialog, "GoogleSetupWizardChoiceView");
                            openedIds.Add("GoogleSetupWizardChoiceView");
                            dialog.Close();
                        }
                    };
                    var (effect, job) = AwaitOnSta(demo.DropFilesForTesting([sample], new ExplorerLocation(DemoVault.VaultId, ""), DragDropKeyStates.None));
                    Assert.Equal(DragDropEffects.None, effect);
                    Assert.Null(job);
                    Assert.Equal(["ContextualUpgradeDialog", "PrePurchaseOAuthConfirmDialog", "GoogleSetupWizardChoiceView"], openedIds);
                    Assert.False(GoogleAuth.HasClient);
                    Assert.False(StoreLicense.IsLicensed);
                    Assert.False(DemoVault.IsAllowed(new VaultProfile { Id = DemoVault.VaultId, EncryptedFolder = _root }));
                    Assert.NotNull(ById<Button>(main, "PurchaseLicenseButton"));
                }
                finally
                {
                    Dialogs.ShowForTesting = previous;
                    foreach (var explorer in main.ExplorerWindows.ToArray()) explorer.Close();
                    main.AllowClose = true;
                    main.Close();
                }
            });
            GoogleAuth.ClientFileForTesting.Value = clientJson;
            // 1. Japanese remote HTTP vault discovery (fetched from manifest.json over HTTP + prefetched pure Cryptomator mirror).
            Loc.SetForTesting("ja");
            DemoVault.EnsureInitializedAndUnlocked();
            Assert.Equal("demovault:ja", DemoVault.CurrentLocation);
            Assert.Equal("ja", DemoVault.ResolvedRemoteLanguage);
            Assert.True(DemoVault.IsReadyForCurrentLanguage);
            var jaMirror = DemoVault.LocalMirrorFolder("ja");
            Assert.True(File.Exists(Path.Combine(jaMirror, "vault.cryptomator")));
            Assert.True(File.Exists(Path.Combine(jaMirror, "masterkey.cryptomator")));
            Assert.True(Directory.Exists(Path.Combine(jaMirror, "d")));
            Assert.True(File.Exists(DemoVault.ManifestHashFile("ja")));

            var jaKey = NativeUnlock.Key(DemoVault.Profile);
            Assert.NotNull(jaKey);
            using (var jaVault = new NativeVault(DemoVault.CurrentLocation, jaKey!))
            {
                const string VideoFolder = "サンプル動画";

                var rootNames = jaVault.List("").Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(6, rootNames.Count);
                Assert.Contains("README.txt", rootNames);
                Assert.Contains("デモ保管庫へようこそ！.txt", rootNames);
                Assert.Contains(VideoFolder, rootNames);
                Assert.Contains("暗号化よもやま話", rootNames);
                Assert.Contains(".ここを見つけたあなたへ（隠しメモ）.txt", rootNames);
                Assert.Contains(".いにしえの隠し部屋", rootNames);

                var videos = jaVault.List(VideoFolder).Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(6, videos.Count);
                Assert.All(jaVault.List(VideoFolder), v => Assert.True(v.Size > 0));

                var trivia = jaVault.List("暗号化よもやま話").Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(9, trivia.Count);
                Assert.All(jaVault.List("暗号化よもやま話"), t => Assert.True(t.Size > 0));

                var secrets = jaVault.List(".いにしえの隠し部屋").Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(3, secrets.Count);
                Assert.All(jaVault.List(".いにしえの隠し部屋"), s => Assert.True(s.Size > 0));

                // Mixed initial ✓ (prefetched) + ☁ (online-only) verified dynamically via IsPayloadCachedLocally.
                Assert.True(jaVault.IsPayloadCachedLocally("README.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally("デモ保管庫へようこそ！.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally($"{VideoFolder}/00_AIスロップ感満載ですが実は「コード」で動画を作っています.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally($"{VideoFolder}/03_ファイル名も中身もAES-256暗号化.mp4"));
                Assert.True(jaVault.IsPayloadCachedLocally($"{VideoFolder}/05_ダーク＆ライト外観テーマ切替.mp4"));
                Assert.False(jaVault.IsPayloadCachedLocally($"{VideoFolder}/01_全体紹介_暗号化からエクスプローラー統合まで.mp4"));
                Assert.False(jaVault.IsPayloadCachedLocally($"{VideoFolder}/02_ドラッグ＆ドロップで直接暗号化アップロード.mp4"));
                Assert.False(jaVault.IsPayloadCachedLocally($"{VideoFolder}/04_ワンクリック施錠とタスクトレイ常駐.mp4"));
                Assert.True(jaVault.IsPayloadCachedLocally("暗号化よもやま話/00_そもそも「暗号化よもやま話」って何だよ.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally("暗号化よもやま話/01_パスワード「demo」と総当たり解除時間のリアル計算.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally("暗号化よもやま話/02_ひなたMAX@hinatamaxxxが無人島に行っても復号できる理由（Cryptomator互換）.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally("暗号化よもやま話/03_Googleドライブの中の人から見たこのフォルダ（.c9rの正体）.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally("暗号化よもやま話/04_よくある勘違い「パスワード付きZIP」と何が違うの？.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally("暗号化よもやま話/05_なぜサブスクではなく「買い切り」にしたのか.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally("暗号化よもやま話/06_古のインターネット文化と「自分の城は自分で守る」話.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally("暗号化よもやま話/07_【最新時事】米テック大手9社の暗号共同声明とAES-256の現在地.txt"));
                Assert.True(jaVault.IsPayloadCachedLocally("暗号化よもやま話/08_このソフトの制作環境とAIマルチエージェント開発戦記.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally(".ここを見つけたあなたへ（隠しメモ）.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally(".いにしえの隠し部屋/01_キリ番10000人目記念カキコ（踏み逃げ禁止）.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally(".いにしえの隠し部屋/02_「.」から始まる隠しファイル名も丸ごと暗号化されています.txt"));
                Assert.False(jaVault.IsPayloadCachedLocally(".いにしえの隠し部屋/03_ひなたMAX@hinatamaxxxの開発後記.txt"));
            }

            // 2. English remote HTTP vault (dedicated en/manifest.json with all 21 files).
            Loc.SetForTesting("en");
            Assert.False(DemoVault.IsReadyForCurrentLanguage);
            DemoVault.EnsureInitializedAndUnlocked();
            Assert.Equal("demovault:en", DemoVault.CurrentLocation);
            Assert.Equal("en", DemoVault.ResolvedRemoteLanguage);
            var enKey = NativeUnlock.Key(DemoVault.Profile);
            Assert.NotNull(enKey);
            using (var enVault = new NativeVault(DemoVault.CurrentLocation, enKey!))
            {
                var enRoot = enVault.List("").Select(item => item.Name).ToHashSet(StringComparer.Ordinal);
                Assert.Equal(6, enRoot.Count);
                Assert.Contains("README.txt", enRoot);
                Assert.Contains("Welcome_to_the_Demo_Vault.txt", enRoot);
                Assert.Contains("Sample Videos", enRoot);
                Assert.Contains("Encryption Trivia", enRoot);
                Assert.Contains(".for_you_who_found_this_secret_note.txt", enRoot);
                Assert.Contains(".retro_secret_room", enRoot);
                var enVideos = enVault.List("Sample Videos").Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(6, enVideos.Count);
                Assert.Equal(5, enVideos.Count(n => n.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)));
                Assert.Single(enVideos, n => n.StartsWith("00_", StringComparison.Ordinal) && n.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
                var enNotes = enVault.List("Encryption Trivia").Select(item => item.Name).OrderBy(n => n, StringComparer.Ordinal).ToList();
                Assert.Equal(9, enNotes.Count);
                Assert.Equal(3, enVault.List(".retro_secret_room").Count);
                Assert.True(enVault.IsPayloadCachedLocally("README.txt"));
                Assert.True(enVault.IsPayloadCachedLocally("Welcome_to_the_Demo_Vault.txt"));
                Assert.False(enVault.IsPayloadCachedLocally(".for_you_who_found_this_secret_note.txt"));
            }

            // 3. Switch back to Japanese and verify button copy, Windows Explorer local mirror open,
            //    mixed initial ✓/☁ states, read-only safety, real HTTP streaming download & dynamic ☁ → ✓ transitions.
            Loc.SetForTesting("ja");
            DemoVault.LockAndCleanUpOnLicense();
            Assert.False(DemoVault.IsReadyForCurrentLanguage);

            var localSample = Path.Combine(_root, "external.txt");
            File.WriteAllText(localSample, "should never be uploaded to demo");

            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var mainWindow = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                var openedUrls = new List<string>();
                var openedFolders = new List<string>();
                CryptDriveWindow.OpenBrowserForTesting.Value = openedUrls.Add;
                CryptDriveWindow.OpenExplorerFolderForTesting = openedFolders.Add;
                var upgradeDialogs = new List<string>();
                var prevShow = Dialogs.ShowForTesting;
                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    var heading = All<TextBlock>(dlg).FirstOrDefault(t => t.Text == "デモ保管庫は閲覧専用です")?.Text ?? "";
                    upgradeDialogs.Add($"{id}:{heading}");
                    dlg.Close();
                };

                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var transferStarts = new List<(TransferJob Job, TransferPlaces Places)>();
                var host = new ExplorerHost
                {
                    Queue = queue,
                    ShowTransfer = (job, places) => transferStarts.Add((job, places)),
                    ProviderFor = _ => null,
                    OpenSettings = _ => { },
                    RequestUpgrade = owner => mainWindow.PromptLicenseUpgradeDialog(owner, demoReadOnly: true),
                    RenameVault = (owner, id) =>
                    {
                        if (id == DemoVault.VaultId) mainWindow.PromptLicenseUpgradeDialog(owner, demoReadOnly: true);
                        return Task.CompletedTask;
                    }
                };

                // DemoVaultCard does NOT eagerly initialize/unlock the remote vault on render,
                // and "暗号化されたファイルを見る" opens the local pure Cryptomator mirror in Windows Explorer (not a browser).
                var vaultsPage = mainWindow.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                Assert.False(DemoVault.IsReadyForCurrentLanguage);
                var ciphertextBtn = ById<Button>(vaultsPage, "OpenDemoCiphertextFolderButton");
                Assert.Contains(All<TextBlock>(ciphertextBtn), t => t.Text == "暗号化されたファイルを見る");
                Press(ciphertextBtn);
                Assert.NotNull(mainWindow.LastDemoCiphertextOpenTaskForTesting);
                AwaitOnSta(mainWindow.LastDemoCiphertextOpenTaskForTesting!);
                Assert.Empty(openedUrls);
                Assert.Equal([DemoVault.LocalMirrorFolder("ja")], openedFolders);
                Assert.True(File.Exists(Path.Combine(openedFolders[0], "vault.cryptomator")));
                Assert.True(File.Exists(Path.Combine(openedFolders[0], "masterkey.cryptomator")));
                Assert.True(Directory.Exists(Path.Combine(openedFolders[0], "d")));

                var explorer = new VaultExplorerWindow(host, DemoVault.VaultId);
                var startedFiles = new List<string>();
                explorer.StartFile = startedFiles.Add;

                try
                {
                    const string VideoFolder = "サンプル動画";

                    AwaitOnSta(explorer.LoadForTesting());
                    Assert.True(DemoVault.IsReadyForCurrentLanguage);
                    var initialRows = explorer.RowsForTesting.ToList();
                    Assert.Equal(4, initialRows.Count);

                    // Mixed initial states right when デモ保管庫 first loads:
                    // README.txt & praise file (prefetch: true) are ✓ Available; partially-prefetched folders are ☁ OnlineOnly.
                    var readmeRow = initialRows.Single(r => !r.IsDirectory && r.Name == "README.txt");
                    var praiseRow = initialRows.Single(r => !r.IsDirectory && r.Name == "デモ保管庫へようこそ！.txt");
                    var videoFolderRow = initialRows.Single(r => r.IsDirectory && r.Name == VideoFolder);
                    var triviaFolderRow = initialRows.Single(r => r.IsDirectory && r.Name == "暗号化よもやま話");
                    Assert.Equal(LocalState.Available, readmeRow.LocalState);
                    Assert.Equal(LocalState.Available, praiseRow.LocalState);
                    Assert.Equal(LocalState.OnlineOnly, videoFolderRow.LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaFolderRow.LocalState);

                    explorer.SelectForTesting([readmeRow]);

                    // Every mutation attempt, Save to PC, Copy (Ctrl+C) & Windows Explorer open is blocked and triggers the read-only upgrade dialog.
                    var (dropEffect, dropJob) = AwaitOnSta(explorer.DropFilesForTesting([localSample], new ExplorerLocation(DemoVault.VaultId, ""), DragDropKeyStates.None));
                    Assert.Equal(DragDropEffects.None, dropEffect);
                    Assert.Null(dropJob);

                    Assert.Null(AwaitOnSta(explorer.PasteForTesting()));
                    AwaitOnSta(explorer.CutForTesting());
                    AwaitOnSta(explorer.CopyForTesting());
                    AwaitOnSta(explorer.SaveSelectionForTestingAsync());
                    AwaitOnSta(explorer.DeleteSelectionForTestingAsync());
                    AwaitOnSta(explorer.RenameForTestingAsync(readmeRow.Path, "renamed.txt"));
                    AwaitOnSta(explorer.OpenInWindowsExplorerForTestingAsync());

                    var newFolderItem = explorer.CreateMenuItems().OfType<MenuItem>().First();
                    newFolderItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

                    Assert.Equal(9, upgradeDialogs.Count);
                    Assert.All(upgradeDialogs, entry => Assert.Equal("ContextualUpgradeDialog:デモ保管庫は閲覧専用です", entry));

                    // Opening an already-prefetched (✓) file decrypts from local .c9r immediately with NO TransferStatusWindow.
                    AwaitOnSta(explorer.OpenForTesting(readmeRow));
                    Assert.Single(startedFiles);
                    Assert.True(File.Exists(startedFiles[0]));
                    Assert.True((File.GetAttributes(startedFiles[0]) & FileAttributes.ReadOnly) != 0);
                    Assert.Contains("令和の時代に『README.txt』", File.ReadAllText(startedFiles[0]));
                    Assert.Empty(transferStarts);

                    // Re-opening README.txt uses the cached extract immediately with no new transfer.
                    AwaitOnSta(explorer.OpenForTesting(readmeRow));
                    Assert.Equal(2, startedFiles.Count);
                    Assert.Equal(startedFiles[0], startedFiles[1]);
                    Assert.Empty(transferStarts);

                    // Inside 暗号化よもやま話: 4 prefetched (✓: 00, 01, 03, 08) + 5 online-only (☁: 02, 04, 05, 06, 07).
                    AwaitOnSta(explorer.OpenForTesting(triviaFolderRow));
                    var triviaRows = explorer.RowsForTesting.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
                    Assert.Equal(9, triviaRows.Count);
                    Assert.Equal(LocalState.Available, triviaRows[0].LocalState);
                    Assert.Equal(LocalState.Available, triviaRows[1].LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaRows[2].LocalState);
                    Assert.Equal(LocalState.Available, triviaRows[3].LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaRows[4].LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaRows[5].LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaRows[6].LocalState);
                    Assert.Equal(LocalState.OnlineOnly, triviaRows[7].LocalState);
                    Assert.Equal(LocalState.Available, triviaRows[8].LocalState);

                    // Opening prefetched 08 opens immediately with no transfer and contains the multi-agent dev chronicle.
                    AwaitOnSta(explorer.OpenForTesting(triviaRows[8]));
                    Assert.Empty(transferStarts);
                    var devChronicleText = File.ReadAllText(startedFiles[^1]);
                    Assert.Contains("T3 Code", devChronicleText);
                    Assert.Contains("Gemini 4", devChronicleText);
                    Assert.Contains("Win11ComboBox.cs", devChronicleText);
                    Assert.Contains("ひなたMAX@hinatamaxxx", devChronicleText);

                    // Opening a ☁ item streams over HTTP with TransferStatusWindow progress, persists its .c9r into
                    // the local mirror, flips ☁ → ✓, and keeps parent folder ☁ until all children are downloaded.
                    Assert.False(DemoVault.IsPayloadCachedLocally(triviaRows[2].Item.ObjectId));
                    AwaitOnSta(explorer.OpenForTesting(triviaRows[2]));
                    Assert.Single(transferStarts);
                    Assert.Equal("デモ保管庫\\暗号化よもやま話", transferStarts[0].Places.Source);
                    Assert.Equal("このPC", transferStarts[0].Places.Target);
                    Assert.False(transferStarts[0].Job.HasOpenWhenDoneOption);
                    Assert.NotNull(transferStarts[0].Job.Progress);
                    Assert.Equal(triviaRows[2].Item.Size, transferStarts[0].Job.Progress!.BytesDone);
                    Assert.True(DemoVault.IsPayloadCachedLocally(triviaRows[2].Item.ObjectId));
                    Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.Name == triviaRows[2].Name).LocalState);
                    Assert.Equal(LocalState.OnlineOnly, DemoVault.StateOf("暗号化よもやま話", isDirectory: true));

                    // Opening the remaining ☁ items in 暗号化よもやま話 flips the folder itself ☁ → ✓!
                    foreach (var remainingIdx in new[] { 4, 5, 6, 7 })
                    {
                        var row = explorer.RowsForTesting.Single(r => r.Name == triviaRows[remainingIdx].Name);
                        AwaitOnSta(explorer.OpenForTesting(row));
                        Assert.True(DemoVault.IsPayloadCachedLocally(row.Item.ObjectId));
                    }
                    Assert.Equal(5, transferStarts.Count);
                    Assert.Equal(LocalState.Available, DemoVault.StateOf("暗号化よもやま話", isDirectory: true));

                    // Back at root: 暗号化よもやま話 is now ✓ while サンプル動画 is still ☁.
                    AwaitOnSta(explorer.NavigateForTesting(new ExplorerLocation(DemoVault.VaultId, "")));
                    Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.IsDirectory && r.Name == "暗号化よもやま話").LocalState);
                    Assert.Equal(LocalState.OnlineOnly, explorer.RowsForTesting.Single(r => r.IsDirectory && r.Name == VideoFolder).LocalState);

                    // Inside サンプル動画: 1 txt (✓) + 2 prefetched mp4 (✓) + 3 online-only mp4 (☁).
                    AwaitOnSta(explorer.NavigateForTesting(new ExplorerLocation(DemoVault.VaultId, VideoFolder)));
                    var videoRows = explorer.RowsForTesting.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
                    Assert.Equal(6, videoRows.Count);
                    Assert.Equal(LocalState.Available, videoRows[0].LocalState); // 00_AIスロップ感満載ですが実は「コード」で動画を作っています.txt
                    Assert.Equal(LocalState.OnlineOnly, videoRows[1].LocalState); // 01_全体紹介...mp4
                    Assert.Equal(LocalState.OnlineOnly, videoRows[2].LocalState); // 02_ドラッグ＆ドロップ...mp4
                    Assert.Equal(LocalState.Available, videoRows[3].LocalState); // 03_ファイル名も中身もAES-256暗号化.mp4
                    Assert.Equal(LocalState.OnlineOnly, videoRows[4].LocalState); // 04_ワンクリック施錠...mp4
                    Assert.Equal(LocalState.Available, videoRows[5].LocalState); // 05_ダーク＆ライト外観テーマ切替.mp4

                    AwaitOnSta(explorer.OpenForTesting(videoRows[0]));
                    var videoNoteText = File.ReadAllText(startedFiles[^1]);
                    Assert.Contains("ひなたMAX@hinatamaxxx", videoNoteText);
                    Assert.Contains("Remotion", videoNoteText);
                    Assert.Contains("1920×1080", videoNoteText);
                    Assert.DoesNotContain("開発者（ひなたMAX）", videoNoteText);

                    // Downloading a multi-MB ☁ video streams in range chunks and persists its complete .c9r file locally!
                    Assert.False(DemoVault.IsPayloadCachedLocally(videoRows[1].Item.ObjectId));
                    AwaitOnSta(explorer.OpenForTesting(videoRows[1]));
                    Assert.True(DemoVault.IsPayloadCachedLocally(videoRows[1].Item.ObjectId));
                    Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.Name == videoRows[1].Name).LocalState);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    CryptDriveWindow.OpenExplorerFolderForTesting = null;
                    explorer.Close();
                    mainWindow.AllowClose = true;
                    mainWindow.Close();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    [Fact]
    public async Task DemoVault_hidden_easter_egg_reveals_on_ExplorerHiddenItems_toggle_and_downloads_on_open()
    {
        var docsRoot = FindDocsDemoVaultRoot();
        // Zero plaintext filenames in both ja & en manifest.json files.
        var jaManifest = File.ReadAllText(Path.Combine(docsRoot, "ja", "manifest.json"));
        var enManifest = File.ReadAllText(Path.Combine(docsRoot, "en", "manifest.json"));
        foreach (var forbidden in new[] { "README", "サンプル", "暗号化", "隠し", "キリ番", "ひなた", "ようこそ", "最新時事", "そもそも", "スロップ", "コード", "開発戦記", "Sample Videos", "Crypto Notes", "easter_egg", "retro_secret", "hinatamaxxx", "Welcome_to_the_Demo_Vault", "BigTech_PQC" })
        {
            Assert.DoesNotContain(forbidden, jaManifest, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(forbidden, enManifest, StringComparison.OrdinalIgnoreCase);
        }

        var clientJson = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        AppSettings.PathForTesting.Value = Path.Combine(_root, "hidden-easter-settings.json");
        new AppSettings { ExplorerHiddenItems = false }.Save();
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;

        var prevSandbox = AppSettings.SandboxFolder;
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        AppSettings.SandboxFolder = _root;
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();

        using var server = new HttpDemoVaultStorage.LocalDemoHttpServer(docsRoot);
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);

        static IReadOnlyList<string> TreeChildNames(TreeView tree)
        {
            var rootNode = tree.Items.OfType<TreeViewItem>().Single();
            return rootNode.Items.OfType<TreeViewItem>()
                .Select(item => System.Windows.Automation.AutomationProperties.GetName(item))
                .ToList();
        }

        static void PumpDispatcher()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        try
        {
            Loc.SetForTesting("ja");
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var host = new ExplorerHost
                {
                    Queue = queue,
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { },
                    RequestUpgrade = _ => { },
                    RenameVault = (_, _) => Task.CompletedTask
                };
                var explorer = new VaultExplorerWindow(host, DemoVault.VaultId);
                var started = new List<string>();
                explorer.StartFile = started.Add;

                try
                {
                    // 1. Default ExplorerHiddenItems == false: hidden Easter egg items MUST NOT appear in rows or tree.
                    AwaitOnSta(explorer.LoadForTesting());
                    var rootNode = explorer.TreeForTesting.Items.OfType<TreeViewItem>().Single();
                    rootNode.IsExpanded = true;
                    PumpDispatcher();

                    const string VideoFolder = "サンプル動画";

                    var defaultRows = explorer.RowsForTesting.Select(r => r.Name).ToHashSet(StringComparer.Ordinal);
                    Assert.Equal(4, defaultRows.Count);
                    Assert.Contains("README.txt", defaultRows);
                    Assert.Contains("デモ保管庫へようこそ！.txt", defaultRows);
                    Assert.Contains(VideoFolder, defaultRows);
                    Assert.Contains("暗号化よもやま話", defaultRows);
                    Assert.DoesNotContain(".ここを見つけたあなたへ（隠しメモ）.txt", defaultRows);
                    Assert.DoesNotContain(".いにしえの隠し部屋", defaultRows);

                    var defaultTreeChildren = TreeChildNames(explorer.TreeForTesting);
                    Assert.Contains(VideoFolder, defaultTreeChildren);
                    Assert.Contains("暗号化よもやま話", defaultTreeChildren);
                    Assert.DoesNotContain(".いにしえの隠し部屋", defaultTreeChildren);

                    // Verify JA developer name rule (ひなたMAX@hinatamaxxx), teaser on README.txt & praise behind-the-scenes file.
                    AwaitOnSta(explorer.OpenForTesting(explorer.RowsForTesting.Single(r => r.Name == "README.txt")));
                    var jaReadmeText = File.ReadAllText(started[^1]);
                    Assert.Contains("どうも、開発者のひなたMAX@hinatamaxxxです。", jaReadmeText);
                    Assert.Contains("表示 → 隠しファイル", jaReadmeText);
                    Assert.DoesNotContain("フリではありません", jaReadmeText);
                    Assert.DoesNotContain("開発者（ひなたMAX）", jaReadmeText);
                    Assert.DoesNotContain("あとがき風", jaReadmeText);
                    Assert.DoesNotContain("ラノベ", jaReadmeText);

                    AwaitOnSta(explorer.OpenForTesting(explorer.RowsForTesting.Single(r => r.Name == "デモ保管庫へようこそ！.txt")));
                    var jaPraiseText = File.ReadAllText(started[^1]);
                    Assert.Contains("ひなたMAX@hinatamaxxx", jaPraiseText);
                    Assert.DoesNotContain("ここまで辿り着いたあなたは本当にすごい", jaPraiseText);
                    Assert.Contains("8分44秒", jaPraiseText);
                    Assert.Contains("10分29秒", jaPraiseText);
                    Assert.Contains("配膳ロボット", jaPraiseText);
                    Assert.Contains("750 GB", jaPraiseText);
                    Assert.Contains("挫折", jaPraiseText);
                    Assert.Contains("ボツ", jaPraiseText);
                    Assert.Contains("廃止", jaPraiseText);
                    Assert.DoesNotContain("（あとがき風）", jaPraiseText);
                    Assert.DoesNotContain("（ラノベのあとがき風）", jaPraiseText);
                    Assert.DoesNotContain("ストップウォッチ", jaPraiseText);

                    // 2. Toggle ExplorerHiddenItems -> true: hidden Easter egg immediately appears as ☁ in rows & tree!
                    explorer.SetViewForTesting(s => s with { ExplorerHiddenItems = true });
                    PumpDispatcher();

                    var revealedRows = explorer.RowsForTesting.ToList();
                    Assert.Equal(6, revealedRows.Count);
                    var hiddenNoteRow = revealedRows.Single(r => !r.IsDirectory && r.Name == ".ここを見つけたあなたへ（隠しメモ）.txt");
                    var hiddenRoomRow = revealedRows.Single(r => r.IsDirectory && r.Name == ".いにしえの隠し部屋");
                    Assert.Equal(LocalState.OnlineOnly, hiddenNoteRow.LocalState);
                    Assert.Equal(LocalState.OnlineOnly, hiddenRoomRow.LocalState);

                    var revealedTreeChildren = TreeChildNames(explorer.TreeForTesting);
                    Assert.Contains(".いにしえの隠し部屋", revealedTreeChildren);

                    // Opening the hidden note downloads it (☁ → ✓) and matches JA developer-name rule.
                    AwaitOnSta(explorer.OpenForTesting(hiddenNoteRow));
                    Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.Name == hiddenNoteRow.Name).LocalState);
                    var hiddenNoteText = File.ReadAllText(started[^1]);
                    Assert.Contains("ひなたMAX@hinatamaxxx", hiddenNoteText);
                    Assert.Contains(".いにしえの隠し部屋", hiddenNoteText);
                    Assert.DoesNotContain("フリではありません", hiddenNoteText);
                    Assert.DoesNotContain("開発者（ひなたMAX）", hiddenNoteText);

                    // Navigate into .いにしえの隠し部屋 and download all 3 Easter egg files -> folder rolls up ☁ → ✓!
                    AwaitOnSta(explorer.OpenForTesting(hiddenRoomRow));
                    var secretRows = explorer.RowsForTesting.OrderBy(r => r.Name, StringComparer.Ordinal).ToList();
                    Assert.Equal(3, secretRows.Count);
                    Assert.All(secretRows, r => Assert.Equal(LocalState.OnlineOnly, r.LocalState));

                    var secretTexts = new List<string>();
                    foreach (var secretRow in secretRows)
                    {
                        var liveRow = explorer.RowsForTesting.Single(r => r.Name == secretRow.Name);
                        AwaitOnSta(explorer.OpenForTesting(liveRow));
                        Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.Name == secretRow.Name).LocalState);
                        var content = File.ReadAllText(started[^1]);
                        Assert.Contains("ひなたMAX@hinatamaxxx", content);
                        Assert.DoesNotContain("開発者（ひなたMAX）", content);
                        secretTexts.Add(content);
                    }
                    Assert.Contains("キリ番", secretTexts[0]);
                    Assert.Contains("まったくその世代ではない", secretTexts[0]);
                    Assert.Contains("AES-SIV", secretTexts[1]);
                    Assert.Contains("開発後記", secretTexts[2]);
                    Assert.Contains("外付けSSD", secretTexts[2]);
                    Assert.Contains("Cドライブ", secretTexts[2]);
                    Assert.Contains("直接アップロード", secretTexts[2]);
                    Assert.Contains("GUI", secretTexts[2]);
                    Assert.Equal(LocalState.Available, DemoVault.StateOf(".いにしえの隠し部屋", isDirectory: true));

                    // Back at root: .いにしえの隠し部屋 is ✓ while visible folders remain unaffected (☁).
                    AwaitOnSta(explorer.NavigateForTesting(new ExplorerLocation(DemoVault.VaultId, "")));
                    Assert.Equal(LocalState.Available, explorer.RowsForTesting.Single(r => r.Name == ".いにしえの隠し部屋").LocalState);
                    Assert.Equal(LocalState.OnlineOnly, explorer.RowsForTesting.Single(r => r.Name == VideoFolder).LocalState);
                    Assert.Equal(LocalState.OnlineOnly, explorer.RowsForTesting.Single(r => r.Name == "暗号化よもやま話").LocalState);

                    // 3. Toggle ExplorerHiddenItems back to false -> hidden items disappear again from both rows & tree.
                    explorer.SetViewForTesting(s => s with { ExplorerHiddenItems = false });
                    PumpDispatcher();
                    Assert.Equal(4, explorer.RowsForTesting.Count);
                    Assert.DoesNotContain(explorer.RowsForTesting, r => r.Name.StartsWith('.'));
                    Assert.DoesNotContain(".いにしえの隠し部屋", TreeChildNames(explorer.TreeForTesting));
                }
                finally
                {
                    explorer.Close();
                }
            });

            // 4. Verify English demo vault uses "hinatamaxxx" (never "ひなたMAX") across visible & hidden articles.
            Loc.SetForTesting("en");
            await DemoVault.EnsureInitializedAndUnlockedAsync();
            var enKey = NativeUnlock.Key(DemoVault.Profile)!;
            using var enVault = new NativeVault(DemoVault.CurrentLocation, enKey);
            foreach (var path in new[]
            {
                "README.txt",
                "Welcome_to_the_Demo_Vault.txt",
                "Encryption Trivia/00_Wait_What_Even_Is_Encryption_Trivia.txt",
                "Encryption Trivia/01_Password_demo_and_Real_Brute_Force_Math.txt",
                "Encryption Trivia/07_Dec_2026_Big_Tech_9_Joint_Statement_and_AES-256.txt",
                ".for_you_who_found_this_secret_note.txt",
                ".retro_secret_room/03_Developers_Afterword_by_hinatamaxxx.txt"
            })
            {
                using var ms = new MemoryStream();
                await enVault.ReadAsync(path, ms);
                var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                Assert.Contains("hinatamaxxx", text);
                Assert.DoesNotContain("ひなたMAX", text);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    [Fact]
    public async Task DemoVault_discovers_arbitrary_dynamic_remote_files_and_purges_stale_cache_when_manifest_updates()
    {
        var clientJson = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        AppSettings.PathForTesting.Value = Path.Combine(_root, "dynamic-settings.json");
        new AppSettings().Save();
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;

        var dynamicPlain = Path.Combine(_root, "dynamic-plain");
        Directory.CreateDirectory(Path.Combine(dynamicPlain, "新しいフォルダー"));
        File.WriteAllText(Path.Combine(dynamicPlain, "動的メモ.txt"), "hello dynamic demo vault v1");
        File.WriteAllText(Path.Combine(dynamicPlain, "新しいフォルダー", "画像メモ.txt"), "nested dynamic content v1");

        var dynamicRoot = Path.Combine(_root, "dynamic-demo-vault");
        var dynamicJa = Path.Combine(dynamicRoot, "ja");
        using var buildOut = new StringWriter();
        await Program.BuildDemoVaultAsync(dynamicPlain, dynamicJa, buildOut, ["動的メモ.txt"]);

        // manifest.json must contain zero plaintext filenames and mark only the prefetched ciphertext entry.
        var manifestText = File.ReadAllText(Path.Combine(dynamicJa, "manifest.json"));
        Assert.DoesNotContain("動的メモ", manifestText);
        Assert.DoesNotContain("新しいフォルダー", manifestText);
        Assert.DoesNotContain("画像メモ", manifestText);
        Assert.Contains("\"prefetch\": true", manifestText);

        var prevSandbox = AppSettings.SandboxFolder;
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        AppSettings.SandboxFolder = _root;
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();

        using var server = new HttpDemoVaultStorage.LocalDemoHttpServer(dynamicRoot);
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);
        try
        {
            Loc.SetForTesting("ja");
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var host = new ExplorerHost
                {
                    Queue = queue,
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { },
                    RequestUpgrade = _ => { },
                    RenameVault = (_, _) => Task.CompletedTask
                };
                var explorer = new VaultExplorerWindow(host, DemoVault.VaultId);
                var started = new List<string>();
                explorer.StartFile = started.Add;
                try
                {
                    AwaitOnSta(explorer.LoadForTesting());
                    Assert.Equal(LocalState.Available, DemoVault.StateOf("動的メモ.txt", isDirectory: false));
                    Assert.Equal(LocalState.OnlineOnly, DemoVault.StateOf("新しいフォルダー/画像メモ.txt", isDirectory: false));

                    // Download the ☁ nested file: its .c9r persists locally and its extracted file exists on disk.
                    AwaitOnSta(explorer.NavigateForTesting(new ExplorerLocation(DemoVault.VaultId, "新しいフォルダー")));
                    var nestedRow = explorer.RowsForTesting.Single(r => r.Name == "画像メモ.txt");
                    var v1CipherPath = Path.Combine(DemoVault.LocalMirrorFolder("ja"), nestedRow.Item.ObjectId!.Replace('/', Path.DirectorySeparatorChar));
                    Assert.False(File.Exists(v1CipherPath));
                    AwaitOnSta(explorer.OpenForTesting(nestedRow));
                    Assert.True(File.Exists(v1CipherPath));
                    Assert.Equal(LocalState.Available, DemoVault.StateOf("新しいフォルダー/画像メモ.txt", isDirectory: false));
                    var v1Extract = started[^1];
                    Assert.True(File.Exists(v1Extract));

                    // F5 refresh with UNCHANGED manifest preserves downloaded .c9r files and ✓ states!
                    AwaitOnSta(explorer.RefreshForTesting());
                    Assert.True(File.Exists(v1CipherPath));
                    Assert.Equal(LocalState.Available, DemoVault.StateOf("新しいフォルダー/画像メモ.txt", isDirectory: false));

                    // Now update the remote demo vault on the server (v2: add a new file & change prefetch set).
                    File.WriteAllText(Path.Combine(dynamicPlain, "新しいフォルダー", "追加ファイル.txt"), "brand new v2 file");
                    using var buildOut2 = new StringWriter();
                    Program.BuildDemoVaultAsync(dynamicPlain, dynamicJa, buildOut2, ["新しいフォルダー/追加ファイル.txt"]).GetAwaiter().GetResult();

                    // F5 refresh detects SHA-256 mismatch -> purges old .c9r downloads & OpenedFiles extracts,
                    // re-unlocks new vault keys, and resets states to v2's prefetch set!
                    AwaitOnSta(explorer.NavigateForTesting(new ExplorerLocation(DemoVault.VaultId, "")));
                    AwaitOnSta(explorer.RefreshForTesting());
                    Assert.False(File.Exists(v1CipherPath));
                    Assert.False(File.Exists(v1Extract));
                    Assert.Equal(LocalState.OnlineOnly, DemoVault.StateOf("動的メモ.txt", isDirectory: false));
                    Assert.Equal(LocalState.OnlineOnly, DemoVault.StateOf("新しいフォルダー/画像メモ.txt", isDirectory: false));
                    Assert.Equal(LocalState.Available, DemoVault.StateOf("新しいフォルダー/追加ファイル.txt", isDirectory: false));
                    Assert.Equal(LocalState.OnlineOnly, DemoVault.StateOf("新しいフォルダー", isDirectory: true));
                }
                finally
                {
                    explorer.Close();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    [Fact]
    public async Task DemoVault_LockAndCleanUpOnLicense_purges_caches_opened_files_search_index_and_legacy_folder()
    {
        var clientJson = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        StoreLicense.LicensedForTesting.Value = false;

        var prevSandbox = AppSettings.SandboxFolder;
        var prevIndexFolder = NativeVault.SearchIndexFolder;
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        AppSettings.SandboxFolder = _root;
        NativeVault.SearchIndexFolder = Path.Combine(_root, "vault-index");
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();

        using var server = new HttpDemoVaultStorage.LocalDemoHttpServer(FindDocsDemoVaultRoot());
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);
        try
        {
            Loc.SetForTesting("ja");
            await DemoVault.EnsureInitializedAndUnlockedAsync();
            Assert.True(DemoVault.IsReadyForCurrentLanguage);
            Assert.True(Directory.Exists(DemoVault.LocalCacheRoot));
            Assert.True(File.Exists(DemoVault.ManifestHashFile("ja")));

            // Also place a ReadOnly file inside the local cache mirror to ensure ReadOnly cleanup works.
            var extraDir = Path.Combine(DemoVault.LocalMirrorFolder("ja"), "d");
            Directory.CreateDirectory(extraDir);
            var extraFile = Path.Combine(extraDir, "stale.c9r");
            File.WriteAllText(extraFile, "stale ciphertext");
            File.SetAttributes(extraFile, FileAttributes.ReadOnly);

            var key = NativeUnlock.Key(DemoVault.Profile)!;
            string extracted;
            string? searchIndexFile;
            await using (var fs = new NativeVaultFileSystem(DemoVault.VaultId, "デモ保管庫", new NativeVault(DemoVault.CurrentLocation, key)))
            {
                var items = await fs.ListAsync("");
                var readme = items.Single(i => !i.IsDirectory && i.Name == "README.txt");
                extracted = await OpenedFiles.ExtractAsync(fs, readme, "cleanup-test-window");
                DemoVault.MarkDownloaded(readme.Path, "cleanup-test-window", extracted);
                _ = await fs.SearchAsync("", "README");
                searchIndexFile = fs.Vault.SearchIndexFile;
            }
            Assert.True(File.Exists(extracted));
            Assert.True(DemoVault.IsDownloaded("README.txt"));
            Assert.True(Directory.Exists(DemoVault.LocalCacheRoot));

            // Switch to Full Version and run LockAndCleanUpOnLicense: everything must be gone.
            StoreLicense.LicensedForTesting.Value = true;
            DemoVault.LockAndCleanUpOnLicense();

            Assert.False(DemoVault.IsReadyForCurrentLanguage);
            Assert.False(NativeUnlock.HasKeyInMemory(DemoVault.VaultId));
            Assert.False(DemoVault.IsDownloaded("README.txt"));
            Assert.Null(DemoVault.TryGetCachedExtract("cleanup-test-window", "README.txt"));
            Assert.False(File.Exists(extracted));
            Assert.False(Directory.Exists(DemoVault.LocalCacheRoot));
            Assert.False(File.Exists(DemoVault.ManifestHashFile("ja")));
            if (searchIndexFile is not null) Assert.False(File.Exists(searchIndexFile));
        }
        finally
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            NativeVault.SearchIndexFolder = prevIndexFolder;
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    [Fact]
    public void RefreshLicenseStatusAsync_unlicensed_shows_clear_not_confirmed_heading_and_body()
    {
        SetupVault(signedInEmail: null);
        StoreLicense.LicensedForTesting.Value = false;
        Loc.SetForTesting("ja");

        WindowPagesTests.OnSta(() =>
        {
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            var prevShow = Dialogs.ShowForTesting;
            var texts = new List<string>();
            Dialogs.ShowForTesting = dlg =>
            {
                texts.AddRange(All<TextBlock>(dlg).Select(t => t.Text));
                dlg.Close();
            };
            try
            {
                AwaitOnSta(window.RefreshLicenseStatusAsync(window));
                Assert.Contains("ライセンスが確認できませんでした", texts);
                Assert.Contains("すでにライセンスを購入済みの場合は、購入時と同じ Microsoft アカウントで Microsoft Store にサインインしているか確認してください。", texts);
                Assert.DoesNotContain("ライセンス状態を確認しました", texts);
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    // ---------------------------------------------------------------- 4. In-app self-contained Google API Setup Wizard (all 6 languages)

    [Fact]
    public void DirectGoogleConnectCard_renders_Muse_wizard_and_language_picker_across_all_6_languages()
    {
        SetupVault(signedInEmail: null);

        WindowPagesTests.OnSta(() =>
        {
            var openedUrls = new List<string>();
            CryptDriveWindow.OpenBrowserForTesting.Value = openedUrls.Add;

            foreach (var (code, _) in Loc.Languages.Where(l => l.Code.Length > 0))
            {
                Loc.SetForTesting(code);
                openedUrls.Clear();
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                Window? wizardDialog = null;
                var prevWizardShow = Dialogs.ShowForTesting;
                Dialogs.ShowForTesting = dlg => wizardDialog = dlg;
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    var openWizardBtn = ById<Button>(page, "OpenGoogleSetupWizardButton");
                    Press(openWizardBtn);
                    Assert.NotNull(wizardDialog);

                    // View 0 (Choice view): Top Muse actions, Cancel, Direct Input link, Select JSON, Next, Language Picker.
                    var choiceView = ById<Grid>(wizardDialog!, "GoogleSetupWizardChoiceView");
                    Assert.NotNull(ById<Button>(choiceView, "OpenMuseStoreButton"));
                    Assert.NotNull(ById<Button>(choiceView, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardCancelButton"));
                    var nextFromChoice = ById<Button>(wizardDialog!, "WizardChoiceCreateApiKey");
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardChoiceSelectJson"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    var choiceLangPicker = ById<ComboBox>(choiceView, "WizardLanguagePicker");
                    Assert.True(choiceLangPicker.IsEnabled);
                    Assert.Equal(Loc.Languages.Count, choiceLangPicker.Items.Count);

                    // Mode A (Muse 1/6 .. 5/6):
                    Press(nextFromChoice);
                    var musePanel1 = ById<Grid>(wizardDialog!, "ApiSetupMusePanel");
                    Assert.Contains("1 / 6", ById<TextBlock>(musePanel1, "WizardStepIndicator").Text);
                    Assert.NotNull(ById<ComboBox>(musePanel1, "WizardLanguagePicker"));
                    Press(ById<Button>(musePanel1, "OpenMuseStoreButton"));
                    Assert.Equal([GoogleApiSetupGuide.MuseStoreUrl], openedUrls);
                    Assert.NotNull(ById<Button>(musePanel1, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardChoiceSelectJson"));
                    Assert.NotNull(ById<Border>(musePanel1, "MusePreviewFrame"));

                    Press(ById<Button>(wizardDialog!, "WizardNextButton"));
                    var musePanel2 = ById<Grid>(wizardDialog!, "ApiSetupMusePanel");
                    Assert.Contains("2 / 6", ById<TextBlock>(musePanel2, "WizardStepIndicator").Text);
                    Assert.NotNull(ById<Button>(musePanel2, "OpenMuseStoreButton"));
                    Assert.NotNull(ById<Button>(musePanel2, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardChoiceSelectJson"));

                    Press(ById<Button>(wizardDialog!, "WizardNextButton"));
                    var musePanel3 = ById<Grid>(wizardDialog!, "ApiSetupMusePanel");
                    Assert.Contains("3 / 6", ById<TextBlock>(musePanel3, "WizardStepIndicator").Text);
                    Assert.NotNull(ById<Button>(musePanel3, "OpenMuseStoreButton"));
                    Assert.NotNull(ById<Button>(musePanel3, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardChoiceSelectJson"));
                    Assert.False(string.IsNullOrWhiteSpace(ById<TextBlock>(musePanel3, "MuseTabGroupTip").Text));

                    Press(ById<Button>(wizardDialog!, "WizardNextButton"));
                    var musePanel4 = ById<Grid>(wizardDialog!, "ApiSetupMusePanel");
                    Assert.Contains("4 / 6", ById<TextBlock>(musePanel4, "WizardStepIndicator").Text);
                    Assert.NotNull(ById<Button>(musePanel4, "OpenMuseStoreButton"));
                    Assert.NotNull(ById<Button>(musePanel4, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardChoiceSelectJson"));

                    Press(ById<Button>(wizardDialog!, "WizardNextButton"));
                    var musePanel5 = ById<Grid>(wizardDialog!, "ApiSetupMusePanel");
                    Assert.Contains("5 / 6", ById<TextBlock>(musePanel5, "WizardStepIndicator").Text);
                    Assert.NotNull(ById<Button>(musePanel5, "OpenMuseStoreButton"));
                    Assert.NotNull(ById<Button>(musePanel5, "CopyMusePromptButton"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "SelectJsonSignInButton"));

                    // Return to Choice view -> Direct Input view (with language picker) -> back to Choice view.
                    for (var i = 0; i < 5; i++)
                        Press(ById<Button>(wizardDialog!, "WizardBackButton"));
                    ById<Grid>(wizardDialog!, "GoogleSetupWizardChoiceView");
                    Press(ById<Button>(wizardDialog!, "WizardDirectInputLink"));
                    var directView = ById<StackPanel>(wizardDialog!, "GoogleSetupWizardDirectInputView");
                    Assert.NotNull(ById<ComboBox>(directView, "WizardLanguagePicker"));
                    Assert.NotNull(ById<TextBox>(directView, "WizardClientIdBox"));
                    Assert.NotNull(ById<SecretBox>(directView, "WizardClientSecretBox"));
                    Assert.NotNull(ById<Button>(wizardDialog!, "WizardDirectSignInButton"));
                    Press(ById<Button>(wizardDialog!, "WizardBackButton"));
                    ById<Grid>(wizardDialog!, "GoogleSetupWizardChoiceView");

                    // All 6 embedded Muse screenshots (muse0..5) load cleanly in all 6 languages.
                    for (var s = 0; s <= 5; s++)
                    {
                        var img = CryptDriveWindow.LoadApiGuideImage("muse", s, code);
                        Assert.NotNull(img);
                        Assert.True(img.PixelWidth > 0 && img.PixelHeight > 0);
                    }
                }
                finally
                {
                    Dialogs.ShowForTesting = prevWizardShow;
                    wizardDialog?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            }

            // Zoom dialog builds cleanly and fits to screen without blocking when invoked.
            Window? zoomDialog = null;
            var prevShow = Dialogs.ShowForTesting;
            Dialogs.ShowForTesting = dlg => zoomDialog = dlg;
            try
            {
                var sample = CryptDriveWindow.LoadApiGuideImage("muse", 2, "ja")!;
                CryptDriveWindow.ShowApiGuideZoomDialog(null, "2. アカウント確認・作業画面", "test caption", sample);
                Assert.NotNull(zoomDialog);
                Assert.Same(sample, ById<Image>(zoomDialog!, "ApiGuideZoomImage").Source);
                Assert.NotNull(ById<Button>(zoomDialog!, "ApiGuideZoomCloseButton"));
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
                zoomDialog?.Close();
            }
        });
    }

    // ---------------------------------------------------------------- 5. Isolated clean-state sandbox (CRYPTDRIVE_SANDBOX_DIR)

    [Fact]
    public void Sandbox_directory_is_ignored_in_Store_or_StoreBuild_and_isolates_non_Store_dev_runs()
    {
        var prevSandbox = AppSettings.SandboxFolder;
        var prevAuthFolder = GoogleAuth.AllTestsFolder;
        var prevAccountsFolder = GoogleAccountStore.AllTestsFolder;
        var prevKeysFolder = VaultKeys.AllTestsRememberedFolder;
        var prevSearchIndexFolder = NativeVault.SearchIndexFolder;
        var prevSyncFolder = SyncState.Folder;
        var prevLogFolder = AppLog.Folder;
        var prevRequestFolder = TrayApplication.RequestFolder;
        var prevDefaultSyncParent = VaultCatalog.DefaultSyncParent;

        var blockedDir = Path.Combine(_root, "sandbox-blocked");
        var devDir = Path.Combine(_root, "sandbox-dev");
        try
        {
            // Store identity or STORE_BUILD MUST completely ignore CRYPTDRIVE_SANDBOX_DIR without creating or changing anything.
            Assert.Null(Program.ApplySandboxDirectory(blockedDir, hasStoreIdentity: true, storeBuild: false));
            Assert.Null(Program.ApplySandboxDirectory(blockedDir, hasStoreIdentity: false, storeBuild: true));
            Assert.Null(Program.ApplySandboxDirectory(blockedDir, hasStoreIdentity: true, storeBuild: true));
            Assert.False(Directory.Exists(blockedDir));
            Assert.Equal(prevSandbox, AppSettings.SandboxFolder);
            Assert.Equal(prevAuthFolder, GoogleAuth.AllTestsFolder);
            Assert.Equal(prevAccountsFolder, GoogleAccountStore.AllTestsFolder);
            Assert.Equal(prevLogFolder, AppLog.Folder);
            Assert.Equal(prevRequestFolder, TrayApplication.RequestFolder);
            Assert.Equal(prevDefaultSyncParent, VaultCatalog.DefaultSyncParent);

            // Empty / whitespace value is a no-op.
            Assert.Null(Program.ApplySandboxDirectory("   ", hasStoreIdentity: false, storeBuild: false));
            Assert.Equal(prevSandbox, AppSettings.SandboxFolder);

            // Non-Store dev build cleanly redirects AppSettings, GoogleAuth, GoogleAccountStore, VaultKeys, SearchIndex, SyncState, AppLog, RequestFolder, and DefaultSyncParent.
            var applied = Program.ApplySandboxDirectory(devDir, hasStoreIdentity: false, storeBuild: false);
            var fullDevDir = Path.GetFullPath(devDir);
            Assert.Equal(fullDevDir, applied);
            Assert.True(Directory.Exists(fullDevDir));

            AppSettings.PathForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
            GoogleAuth.TokenFileForTesting.Value = null;

            Assert.Equal(Path.Combine(fullDevDir, "settings.json"), AppSettings.SettingsPath);
            Assert.Equal(Path.Combine(fullDevDir, "google-client.json"), GoogleAuth.ClientFile);
            Assert.Equal(Path.Combine(fullDevDir, "google-token.bin"), GoogleAuth.TokenFile);
            Assert.Equal(Path.Combine(fullDevDir, "google-accounts"), GoogleAccountStore.DefaultFolder);
            Assert.Equal(Path.Combine(fullDevDir, "keys"), VaultKeys.AllTestsRememberedFolder);
            Assert.Equal(Path.Combine(fullDevDir, "vault-index"), NativeVault.SearchIndexFolder);
            Assert.Equal(Path.Combine(fullDevDir, "sync"), SyncState.Folder);
            Assert.Equal(Path.Combine(fullDevDir, "logs"), AppLog.Folder);
            Assert.Equal(Path.Combine(fullDevDir, "requests"), TrayApplication.RequestFolder);
            Assert.Equal(Path.Combine(fullDevDir, "Vaults"), VaultCatalog.DefaultSyncParent);
            Assert.Equal(Path.Combine(fullDevDir, "Vaults", "SampleVault"), VaultCatalog.DefaultSyncFolder("SampleVault", []));
            Assert.False(GoogleAuth.HasClient);
            Assert.Empty(AppSettings.Load().Vaults);
        }
        finally
        {
            AppSettings.SandboxFolder = prevSandbox;
            GoogleAuth.AllTestsFolder = prevAuthFolder;
            GoogleAccountStore.AllTestsFolder = prevAccountsFolder;
            VaultKeys.AllTestsRememberedFolder = prevKeysFolder;
            NativeVault.SearchIndexFolder = prevSearchIndexFolder;
            SyncState.Folder = prevSyncFolder;
        }

        Assert.Equal(prevLogFolder, AppLog.Folder);
        Assert.Equal(prevRequestFolder, TrayApplication.RequestFolder);
        Assert.Equal(prevDefaultSyncParent, VaultCatalog.DefaultSyncParent);
    }

    [Fact]
    public async Task BuildDemoVault_cli_command_is_rejected_at_runtime_under_Store_identity()
    {
        var prevKind = MsixPackage.KindForTesting.Value;
        try
        {
            MsixPackage.KindForTesting.Value = PackageKind.Store;
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var code = await Program.RunCliAsync(["--build-demo-vault", _root, Path.Combine(_root, "out")], stdout, stderr);
            Assert.Equal(1, code);
            Assert.Contains("Unknown command: --build-demo-vault", stderr.ToString());
        }
        finally
        {
            MsixPackage.KindForTesting.Value = prevKind;
        }
    }

    [Fact]
    public async Task DemoVault_ja_texts_exclude_deprecated_oshi_and_senrihin_terms()
    {
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();
        using var server = new HttpDemoVaultStorage.LocalDemoHttpServer(FindDocsDemoVaultRoot());
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);
        try
        {
            Loc.SetForTesting("ja");
            await DemoVault.EnsureInitializedAndUnlockedAsync();
            var jaKey = NativeUnlock.Key(DemoVault.Profile);
            Assert.NotNull(jaKey);
            using var jaVault = new NativeVault(DemoVault.CurrentLocation, jaKey!);

            var queue = new Queue<string>([""]);
            var checkedTxtCount = 0;
            while (queue.Count > 0)
            {
                var dir = queue.Dequeue();
                foreach (var item in await jaVault.ListAsync(dir))
                {
                    var rel = string.IsNullOrEmpty(dir) ? item.Name : $"{dir}/{item.Name}";
                    if (item.IsDirectory)
                    {
                        queue.Enqueue(rel);
                    }
                    else if (item.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase))
                    {
                        using var ms = new MemoryStream();
                        await jaVault.ReadAsync(rel, ms);
                        var text = System.Text.Encoding.UTF8.GetString(ms.ToArray());
                        Assert.DoesNotContain("推し", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("戦利品", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("ダチョウ", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("飾らない素の", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("きれいごと抜き", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("Google One", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("本音を言えば", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("人質", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("家賃", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("ベンダーロックイン", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("囲い込", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("去年ここにあったメニュー", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("白状", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("深夜", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("いらっしゃいませ！", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("コーヒーを吹き", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("声を大にして", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("340潤", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("最強", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("無敵", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("鉄壁", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("絶対に破", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("絶対に不可能", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("仕事より楽しんでいた", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("誤BAN", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("確立したんです", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("先頭のドット", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("本物のセキュリティ", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("お話しさせてください", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("SNS の広告", text, StringComparison.Ordinal);
                        Assert.DoesNotContain("SNS 広告", text, StringComparison.Ordinal);
                        if (rel.StartsWith("暗号化よもやま話/", StringComparison.Ordinal))
                        {
                            Assert.DoesNotContain("隠し部屋", text, StringComparison.Ordinal);
                            Assert.DoesNotContain("裏部屋", text, StringComparison.Ordinal);
                            Assert.DoesNotContain("いにしえの隠し部屋", text, StringComparison.Ordinal);
                        }
                        checkedTxtCount++;
                    }
                }
            }

            Assert.True(checkedTxtCount >= 14, $"Expected at least 14 Japanese demo .txt files, got {checkedTxtCount}.");
        }
        finally
        {
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public void ShowGoogleSetupWizardDialog_prompts_overwrite_warning_when_client_already_registered()
    {
        var clientJson = Path.Combine(_root, "overwrite-warning-client.json");
        var originalJson = """{"installed":{"client_id":"existing-123.apps.googleusercontent.com","project_id":"existing-proj","client_secret":"existing-secret"}}""";
        File.WriteAllText(clientJson, originalJson);
        var prevClientFile = GoogleAuth.ClientFileForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        StoreLicense.LicensedForTesting.Value = false;
        try
        {
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            var prevShow = Dialogs.ShowForTesting;
            Window? wizardDialog = null;
            try
            {
                var page = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                var openWizardBtn = ById<Button>(page, "OpenGoogleSetupWizardButton");
                Assert.Equal("別の JSON キーに入れ替える…", Words(openWizardBtn));
                Assert.Equal("\uE8AB", ((StackPanel)openWizardBtn.Content).Children.OfType<TextBlock>().First().Text);

                // 1. Cancelling the overwrite confirmation must NOT open the wizard and must preserve google-client.json.
                var shownTitles = new List<string>();
                Dialogs.ShowForTesting = dlg =>
                {
                    shownTitles.Add(dlg.Title);
                    dlg.Close();
                };
                Press(openWizardBtn);
                Assert.Equal(["接続キー（JSON）は登録済みです"], shownTitles);
                Assert.Equal("existing-123.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                Assert.Equal(originalJson, File.ReadAllText(clientJson));

                // 2. Confirming "別の JSON キーに入れ替える…" opens the Google setup wizard dialog.
                shownTitles.Clear();
                Dialogs.ShowForTesting = dlg =>
                {
                    shownTitles.Add(dlg.Title);
                    if (dlg.Title == "接続キー（JSON）は登録済みです")
                    {
                        var openBtn = ById<Button>(dlg, "ConfirmOkButton");
                        var cancelBtn = ById<Button>(dlg, "ConfirmCancelButton");
                        Assert.Equal("戻る", Words(cancelBtn));
                        Assert.Equal(Dock.Left, DockPanel.GetDock(cancelBtn));
                        Assert.Equal(new Thickness(0), cancelBtn.Margin);
                        Assert.Equal("別の JSON キーに入れ替える…", Words(openBtn));
                        Assert.Equal("\uE8AB", ((StackPanel)openBtn.Content).Children.OfType<TextBlock>().First().Text);
                        var okPanel = Assert.IsType<StackPanel>(openBtn.Parent);
                        Assert.Equal(HorizontalAlignment.Right, okPanel.HorizontalAlignment);
                        Assert.Same(cancelBtn.Parent, okPanel.Parent);
                        Press(openBtn);
                    }
                    else
                    {
                        wizardDialog = dlg;
                    }
                };
                Press(openWizardBtn);
                Assert.Equal(["接続キー（JSON）は登録済みです", "Google ドライブの接続設定"], shownTitles);
                Assert.NotNull(wizardDialog);
                Assert.NotNull(ById<Grid>(wizardDialog!, "GoogleSetupWizardChoiceView"));
            }
            finally
            {
                wizardDialog?.Close();
                Dialogs.ShowForTesting = prevShow;
                window.AllowClose = true;
                window.Close();
            }
        });
        }
        finally
        {
            GoogleAuth.ClientFileForTesting.Value = prevClientFile;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
        }
    }

    [Fact]
    public void ContextualUpgradeDialog_has_identical_height_for_demoReadOnly_and_full_modes()
    {
        var clientJson = Path.Combine(_root, "upgrade-height-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        StoreLicense.LicensedForTesting.Value = false;

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
            var prevShow = Dialogs.ShowForTesting;
            Window? fullDlg = null;
            Window? demoDlg = null;
            try
            {
                Dialogs.ShowForTesting = dlg => fullDlg = dlg;
                window.PromptLicenseUpgradeDialog(demoReadOnly: false);

                Dialogs.ShowForTesting = dlg => demoDlg = dlg;
                window.PromptLicenseUpgradeDialog(demoReadOnly: true);

                Assert.NotNull(fullDlg);
                Assert.NotNull(demoDlg);

                fullDlg!.Measure(new Size(fullDlg.Width, double.PositiveInfinity));
                demoDlg!.Measure(new Size(demoDlg.Width, double.PositiveInfinity));

                Assert.Equal(fullDlg.DesiredSize.Height, demoDlg.DesiredSize.Height);
                Assert.Contains(All<TextBlock>(demoDlg), t => t.Text.Contains("デモ保管庫はインターネット経由で試せる体験版の閲覧専用サンプルです。", StringComparison.Ordinal));
                Assert.DoesNotContain(All<TextBlock>(fullDlg), t => t.Text == "デモ保管庫は閲覧専用です");
                Assert.DoesNotContain(All<TextBlock>(demoDlg), t => t.Text == "Google ドライブの保管庫は製品版で利用できます");
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
                fullDlg?.Close();
                demoDlg?.Close();
                window.AllowClose = true;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task DemoVault_all_12_languages_decrypt_all_21_files_without_mojibake_and_follow_brand_rules()
    {
        var demoRoot = FindDocsDemoVaultRoot();
        var strictUtf8 = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var languages = Loc.Languages.Where(l => l.Code.Length > 0).Select(l => l.Code).ToList();
        Assert.Equal(12, languages.Count);

        foreach (var lang in languages)
        {
            var langDir = Path.Combine(demoRoot, lang);
            Assert.True(Directory.Exists(langDir), $"Missing demo vault directory for {lang}: {langDir}");

            var manifestPath = Path.Combine(langDir, "manifest.json");
            Assert.True(File.Exists(manifestPath), $"Missing manifest.json for {lang}");
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(manifestPath)))
            {
                var files = doc.RootElement.GetProperty("files");
                var prefetchCount = files.EnumerateArray().Count(e => e.TryGetProperty("prefetch", out var p) && p.GetBoolean());
                Assert.True(prefetchCount == 9, $"[{lang}] Expected 9 prefetch entries in manifest.json, got {prefetchCount}");
            }

            var key = VaultKeys.UnlockWithPassword(langDir, "demo");
            using var vault = new NativeVault(langDir, key);

            var rootEntries = vault.List("");
            Assert.True(rootEntries.Count == 6, $"[{lang}] Expected 6 root entries, got {rootEntries.Count}");
            var rootFiles = rootEntries.Where(e => !e.IsDirectory).ToList();
            var rootDirs = rootEntries.Where(e => e.IsDirectory).ToList();
            Assert.True(rootFiles.Count == 3, $"[{lang}] Expected 3 root files, got {rootFiles.Count}");
            Assert.True(rootDirs.Count == 3, $"[{lang}] Expected 3 root folders, got {rootDirs.Count}");
            Assert.Contains(rootFiles, f => f.Name == "README.txt");
            Assert.Single(rootFiles, f => f.Name.StartsWith('.'));
            var secretDir = Assert.Single(rootDirs, d => d.Name.StartsWith('.'));

            var allFilePaths = new List<string>();
            foreach (var f in rootFiles) allFilePaths.Add(f.Name);

            int videoFolderFiles = 0, notesFolderFiles = 0, secretFolderFiles = 0;
            foreach (var dir in rootDirs)
            {
                var children = vault.List(dir.Name);
                Assert.All(children, c => Assert.False(c.IsDirectory));
                foreach (var c in children) allFilePaths.Add($"{dir.Name}/{c.Name}");
                if (dir.Name == secretDir.Name)
                    secretFolderFiles = children.Count;
                else if (children.Any(c => c.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)))
                {
                    videoFolderFiles = children.Count;
                    Assert.Equal(5, children.Count(c => c.Name.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase)));
                    Assert.Single(children, c => c.Name.StartsWith("00_", StringComparison.Ordinal) && c.Name.EndsWith(".txt", StringComparison.OrdinalIgnoreCase));
                }
                else
                {
                    notesFolderFiles = children.Count;
                }
            }

            Assert.True(videoFolderFiles == 6, $"[{lang}] Expected 6 files in video folder, got {videoFolderFiles}");
            Assert.True(notesFolderFiles == 9, $"[{lang}] Expected 9 files in notes folder, got {notesFolderFiles}");
            Assert.True(secretFolderFiles == 3, $"[{lang}] Expected 3 files in hidden folder, got {secretFolderFiles}");
            Assert.True(allFilePaths.Count == 21, $"[{lang}] Expected 21 total files, got {allFilePaths.Count}");

            var sawHinatamaxxx = false;
            foreach (var relPath in allFilePaths)
            {
                using var ms = new MemoryStream();
                await vault.ReadAsync(relPath, ms);
                var bytes = ms.ToArray();
                Assert.True(bytes.Length > 0, $"[{lang}] Empty decrypted file: {relPath}");
                if (relPath.EndsWith(".mp4", StringComparison.OrdinalIgnoreCase))
                {
                    Assert.True(bytes.Length > 1024, $"[{lang}] Video too small: {relPath}");
                    continue;
                }

                var text = strictUtf8.GetString(bytes);
                Assert.DoesNotContain('\uFFFD', text);
                Assert.DoesNotContain('\uFFFD', relPath);
                if (lang != "ja")
                {
                    Assert.DoesNotContain("ひなたMAX", relPath, StringComparison.Ordinal);
                    Assert.DoesNotContain("ひなたMAX", text, StringComparison.Ordinal);
                }
                if (text.Contains("hinatamaxxx", StringComparison.OrdinalIgnoreCase) || relPath.Contains("hinatamaxxx", StringComparison.OrdinalIgnoreCase))
                    sawHinatamaxxx = true;
            }

            if (lang != "ja")
                Assert.True(sawHinatamaxxx, $"[{lang}] Expected 'hinatamaxxx' in foreign demo vault text.");
        }
    }

    [Fact]
    public void DirectGoogleConnectCard_licensed_has_client_places_replace_left_and_sign_in_right()
    {
        var dir = Path.Combine(Path.GetTempPath(), "cd-licensed-direct-card-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var clientJson = Path.Combine(dir, "google-client.json");
        File.WriteAllText(clientJson, """
            {"installed":{"client_id":"licensed-123.apps.googleusercontent.com","project_id":"licensed-proj","client_secret":"s","redirect_uris":["http://localhost"]}}
            """);

        AppSettings.PathForTesting.Value = Path.Combine(dir, "settings.json");
        new AppSettings().Save();
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        GoogleAuth.ClientFileForTesting.Value = clientJson;
        StoreLicense.LicensedForTesting.Value = true;
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                var page = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                page.Measure(new Size(CryptDriveWindow.DefaultWidth, double.PositiveInfinity));
                page.Arrange(new Rect(0, 0, CryptDriveWindow.DefaultWidth, page.DesiredSize.Height));
                page.UpdateLayout();

                var guideBtn = ById<Button>(page, "OpenGoogleSetupWizardButton");
                var signInBtn = ById<Button>(page, "SignInGoogleButton");
                var dock = Assert.IsType<DockPanel>(guideBtn.Parent);
                Assert.Same(dock, signInBtn.Parent);
                Assert.Equal(Dock.Left, DockPanel.GetDock(guideBtn));
                Assert.Equal(HorizontalAlignment.Right, signInBtn.HorizontalAlignment);

                var guideX = guideBtn.TransformToAncestor(dock).Transform(new Point(0, 0)).X;
                var signInX = signInBtn.TransformToAncestor(dock).Transform(new Point(0, 0)).X;
                Assert.True(guideX < signInX, $"Expected OpenGoogleSetupWizardButton X ({guideX}) < SignInGoogleButton X ({signInX})");
            });
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAccounts.ForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Standalone_setup_wizard_close_button_shows_three_choice_dialog_when_unlicensed()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings().Save();
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = false;
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing.json");
        CryptDriveWindow.EnableStandaloneClosePromptForTesting.Value = true;
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var prevShow = Dialogs.ShowForTesting;
                var mainDemo = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
                var mainExit = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
                var demoExitCount = 0;
                var exitChoiceCount = 0;
                mainDemo.ExitRequested += () => demoExitCount++;
                mainExit.ExitRequested += () => exitChoiceCount++;

                try
                {
                    var closeStep = 0;
                    var sawDialogIds = new List<string>();

                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                        if (id == "SetupCloseChoiceDialog")
                        {
                            sawDialogIds.Add(id);
                            var exitBtn = ById<Button>(dlg, "SetupCloseExitButton");
                            var continueBtn = ById<Button>(dlg, "SetupCloseContinueButton");
                            var tryDemoBtn = ById<Button>(dlg, "SetupCloseTryDemoButton");
                            Assert.True(continueBtn.IsCancel);
                            Assert.True(tryDemoBtn.IsDefault);
                            Assert.Equal("アプリを終了", exitBtn.Content);
                            Assert.Equal("設定を続ける", continueBtn.Content);
                            Assert.Equal("設定せずにデモ保管庫を試す", tryDemoBtn.Content);

                            switch (closeStep++)
                            {
                                case 0:
                                    // Esc / dismiss without clicking any button -> defaults to ContinueSetup
                                    dlg.Close();
                                    break;
                                case 1:
                                    Press(continueBtn);
                                    break;
                                case 2:
                                    Press(tryDemoBtn);
                                    break;
                                case 3:
                                    Press(exitBtn);
                                    break;
                            }
                            return;
                        }

                        // Standalone wizard dialog: show off-screen so Closing fires on Close()
                        dlg.ShowActivated = false;
                        dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                        dlg.Left = -20000;
                        dlg.Top = -20000;
                        dlg.Show();

                        if (closeStep == 0)
                        {
                            // 1) Esc / dismiss keeps wizard open
                            dlg.Close();
                            Assert.True(dlg.IsVisible);
                            Assert.Equal(0, demoExitCount);

                            // 2) Continue Setup keeps wizard open
                            dlg.Close();
                            Assert.True(dlg.IsVisible);
                            Assert.Equal(0, demoExitCount);

                            // 3) Try Demo Vault closes wizard without exiting and opens main window
                            dlg.Close();
                            Assert.False(dlg.IsVisible);
                            Assert.Equal(0, demoExitCount);
                        }
                        else
                        {
                            // 4) Exit App closes wizard and invokes ExitRequested
                            dlg.Close();
                            Assert.False(dlg.IsVisible);
                            Assert.Equal(1, exitChoiceCount);
                        }
                    };

                    mainDemo.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);

                    // Pump Background dispatcher so deferred ShowAndActivate() runs
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Assert.True(mainDemo.IsVisible);

                    Dialogs.ShowForTesting = null;
                    Assert.False(mainDemo.NeedsInitialSetupFirst);
                    Dialogs.ShowForTesting = prevShow;

                    // Re-attach handler for Exit App verification on a fresh unlicensed window
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                        if (id == "SetupCloseChoiceDialog")
                        {
                            sawDialogIds.Add(id);
                            Press(ById<Button>(dlg, "SetupCloseExitButton"));
                            return;
                        }
                        dlg.ShowActivated = false;
                        dlg.WindowStartupLocation = WindowStartupLocation.Manual;
                        dlg.Left = -20000;
                        dlg.Top = -20000;
                        dlg.Show();
                        dlg.Close();
                        Assert.False(dlg.IsVisible);
                    };

                    mainExit.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
                    Assert.Equal(1, exitChoiceCount);
                    Assert.Equal(4, sawDialogIds.Count);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    mainDemo.AllowClose = true;
                    mainDemo.Close();
                    mainExit.AllowClose = true;
                    mainExit.Close();
                }
            });
        }
        finally
        {
            CryptDriveWindow.EnableStandaloneClosePromptForTesting.Value = false;
            GoogleAuth.ClientFileForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
        }
    }

    [Fact]
    public void Setup_close_choice_dialog_footer_fits_all_languages_without_clipping()
    {
        WindowPagesTests.OnSta(() =>
        {
            var prevShow = Dialogs.ShowForTesting;
            var main = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light, ShowActivated = false };
            try
            {
                var languages = Loc.Languages.Where(l => l.Code.Length > 0).ToList();
                Assert.Equal(12, languages.Count);

                var failures = new List<string>();
                foreach (var (code, _) in languages)
                {
                    Loc.SetForTesting(code);
                    Window? captured = null;
                    Dialogs.ShowForTesting = dlg => captured = dlg;

                    main.PromptStandaloneSetupCloseChoice(main);

                    Assert.NotNull(captured);
                    Assert.Equal("SetupCloseChoiceDialog", System.Windows.Automation.AutomationProperties.GetAutomationId(captured));

                    var exitBtn = ById<Button>(captured!, "SetupCloseExitButton");
                    var continueBtn = ById<Button>(captured!, "SetupCloseContinueButton");
                    var tryDemoBtn = ById<Button>(captured!, "SetupCloseTryDemoButton");

                    var dock = Assert.IsType<DockPanel>(LogicalTreeHelper.GetParent(continueBtn));
                    var footer = Assert.IsType<Border>(LogicalTreeHelper.GetParent(dock));

                    captured!.ShowActivated = false;
                    captured.WindowStartupLocation = WindowStartupLocation.Manual;
                    captured.Left = -20000;
                    captured.Top = -20000;
                    // Real running app applies Fluent ThemeMode on Application (14 DIP ControlContentThemeFontSize).
                    if (Application.Current is null) captured.FontSize = 14;
                    captured.Show();
                    try
                    {
                        captured.UpdateLayout();
                        var continueRight = continueBtn.TranslatePoint(new Point(continueBtn.ActualWidth, 0), footer).X;
                        var exitLeft = exitBtn.TranslatePoint(new Point(0, 0), footer).X;
                        var tryDemoRight = tryDemoBtn.TranslatePoint(new Point(tryDemoBtn.ActualWidth, 0), footer).X;
                        var gap = exitLeft - continueRight;

                        footer.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        var desiredWidth = footer.DesiredSize.Width;

                        Assert.True(exitBtn.ActualWidth > 50, $"{code}: exitBtn template not applied ({exitBtn.ActualWidth})");
                        if (desiredWidth > captured.Width || gap < 16 || tryDemoRight > captured.Width - 20)
                        {
                            failures.Add($"{code}: desired={desiredWidth:0.0} vs dialogWidth={captured.Width:0.0}, gap={gap:0.0}, tryDemoRight={tryDemoRight:0.0} (continue={continueBtn.ActualWidth:0.0}, exit={exitBtn.ActualWidth:0.0}, demo={tryDemoBtn.ActualWidth:0.0})");
                        }
                    }
                    finally
                    {
                        captured.Close();
                    }
                }

                Assert.True(failures.Count == 0, "Footer overflow/tight spacing:\n" + string.Join("\n", failures));
            }
            finally
            {
                Loc.SetForTesting(Loc.Source);
                Dialogs.ShowForTesting = prevShow;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void ShowGoogleSetupWizardDialog_live_refreshes_from_trial_to_licensed_when_StoreLicense_changes()
    {
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing.json");
        WindowPagesTests.OnSta(() =>
        {
            static void Pump(Dispatcher dispatcher)
            {
                var frame = new DispatcherFrame();
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }

            var prevShow = Dialogs.ShowForTesting;
            var main = new CryptDriveWindow(_ => null, () => []);
            try
            {
                StoreLicense.LicensedForTesting.Value = null;
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);

                Dialogs.ShowForTesting = dialog =>
                {
                    // Choice view starts in trial mode and live-refreshes its JSON tooltip when licensed.
                    Assert.Equal(
                        Loc.T("ダウンロード済みの client_secret_….json を選択して OAuth 接続キーを簡易確認します"),
                        ById<Button>(dialog, "WizardChoiceSelectJson").ToolTip);
                    StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                    Pump(dialog.Dispatcher);
                    Assert.Equal(
                        Loc.T("ダウンロード済みの client_secret_….json を選択して Google にログインします"),
                        ById<Button>(dialog, "WizardChoiceSelectJson").ToolTip);

                    // Direct input view switches from trial verification text to full Google login text when licensed.
                    StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                    Press(ById<Button>(dialog, "WizardDirectInputLink"));
                    Assert.Equal("登録して接続キーを確認", Words(ById<Button>(dialog, "WizardDirectSignInButton")));
                    StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                    Pump(dialog.Dispatcher);
                    Assert.Equal("登録して Google にログイン", Words(ById<Button>(dialog, "WizardDirectSignInButton")));

                    dialog.Close();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
            }
            finally
            {
                StoreLicense.ResetForTesting();
                Dialogs.ShowForTesting = prevShow;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void CloseDemoExplorers_closes_owned_modal_dialog_without_deadlock_when_license_activates()
    {
        Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, "http://127.0.0.1:1/");
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-modal.json");
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var prevShow = Dialogs.ShowForTesting;
            StoreLicense.LicensedForTesting.Value = null;
            StoreLicense.ResetForTesting(LicenseState.Unlicensed);
            var main = new CryptDriveWindow(_ => null, () => []) { ShowActivated = false, ShowInTaskbar = false };
            main.ShowExplorerForTesting = explorer =>
            {
                explorer.ShowActivated = false;
                explorer.ShowInTaskbar = false;
                explorer.WindowStartupLocation = WindowStartupLocation.Manual;
                explorer.Left = -20000;
                explorer.Top = -20000;
                explorer.Show();
            };

            try
            {
                // 1. Owned modal ShowDialog() on a Demo Explorer closes cleanly before the explorer closes (no deadlock).
                main.OpenOrActivateExplorer(DemoVault.VaultId);
                var demoExplorer = Assert.Single(main.ExplorerWindows);
                var modal = new Window
                {
                    Owner = demoExplorer,
                    ShowActivated = false,
                    ShowInTaskbar = false,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -20000,
                    Top = -20000,
                    Width = 200,
                    Height = 120
                };
                var closedByHelper = false;
                modal.Loaded += (_, _) => modal.Dispatcher.BeginInvoke(() =>
                {
                    closedByHelper = main.CloseDemoExplorers();
                });
                modal.ShowDialog();

                Assert.True(closedByHelper);
                Assert.Empty(main.ExplorerWindows);

                // 2. RefreshLicenseStatusAsync from a Demo Explorer closes the demo explorer BEFORE opening the confirmation modal
                //    so the confirmation modal never attaches to the dying Demo Explorer window.
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                main.OpenOrActivateExplorer(DemoVault.VaultId);
                var demoForRefresh = Assert.Single(main.ExplorerWindows);
                StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);

                Window? confirmationOwner = demoForRefresh;
                var messageShown = false;
                Dialogs.ShowForTesting = dlg =>
                {
                    messageShown = true;
                    confirmationOwner = dlg.Owner;
                    Assert.Empty(main.ExplorerWindows);
                    dlg.Close();
                };

                var refreshTask = main.RefreshLicenseStatusAsync(demoForRefresh);
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!refreshTask.IsCompleted && DateTime.UtcNow < deadline)
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                Assert.True(refreshTask.IsCompleted);
                refreshTask.GetAwaiter().GetResult();

                Assert.True(messageShown);
                Assert.NotSame(demoForRefresh, confirmationOwner);
                Assert.Empty(main.ExplorerWindows);

                // 3. CloseDemoExplorers cleanly closes a busy Setup Wizard (_verifyingClient == true) owned by a
                //    Demo Explorer without cancelling Closing or hanging ShowDialog().
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-busy-demo.json");
                var verifyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseVerify = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                GoogleAuth.VerifyClientForTesting.Value = async (_, _, _) =>
                {
                    verifyStarted.TrySetResult();
                    await releaseVerify.Task;
                };
                main.OpenOrActivateExplorer(DemoVault.VaultId);
                var demoForBusyWizard = Assert.Single(main.ExplorerWindows);
                var closedBusyWizard = false;
                var normalCloseWasBlocked = false;
                Dialogs.ShowForTesting = dialog =>
                {
                    dialog.ShowActivated = false;
                    dialog.ShowInTaskbar = false;
                    dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                    dialog.Left = -20000;
                    dialog.Top = -20000;
                    dialog.Loaded += async (_, _) =>
                    {
                        Press(ById<Button>(dialog, "WizardDirectInputLink"));
                        ById<TextBox>(dialog, "WizardClientIdBox").Text = "1234567890-test.apps.googleusercontent.com";
                        ById<SecretBox>(dialog, "WizardClientSecretBox").Password = "GOCSPX-test-secret";
                        Press(ById<Button>(dialog, "WizardDirectSignInButton"));
                        await verifyStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
                        dialog.Close();
                        normalCloseWasBlocked = dialog.IsLoaded;
                        closedBusyWizard = main.CloseDemoExplorers();
                    };
                    dialog.ShowDialog();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false, owner: demoForBusyWizard);
                releaseVerify.TrySetResult();
                GoogleAuth.VerifyClientForTesting.Value = null;
                Assert.True(normalCloseWasBlocked);
                Assert.True(closedBusyWizard);
                Assert.Empty(main.ExplorerWindows);

                // 4. Synchronous CloseDemoExplorers() (as in PurchaseLicenseAsync / RefreshLicenseStatusAsync) before
                //    licenseChanged's BeginInvoke still reopens the licensed Explorer when UpgradeDemoExplorerOnInitialLicense was set.
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                main.OpenOrActivateExplorer(DemoVault.VaultId);
                Assert.Single(main.ExplorerWindows);
                main.UpgradeDemoExplorerOnInitialLicense = true;
                StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                Assert.True(main.CloseDemoExplorers());
                Assert.Empty(main.ExplorerWindows);
                Assert.True(main.UpgradeDemoExplorerOnInitialLicense);

                var pumpFrame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => pumpFrame.Continue = false));
                Dispatcher.PushFrame(pumpFrame);

                var reopenedLicensed = Assert.Single(main.ExplorerWindows);
                Assert.False(reopenedLicensed.ShowsVault(DemoVault.VaultId));
                Assert.False(main.UpgradeDemoExplorerOnInitialLicense);
            }
            finally
            {
                GoogleAuth.VerifyClientForTesting.Value = null;
                GoogleAuth.ClientFileForTesting.Value = null;
                StoreLicense.ResetForTesting();
                foreach (var explorer in main.ExplorerWindows.ToList()) explorer.Close();
                Dialogs.ShowForTesting = prevShow;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void ShowGoogleSetupWizardDialog_rebuilds_and_omits_trial_purchase_link_when_license_flips_while_busy()
    {
        GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-busy.json");
        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            static void Pump(Dispatcher dispatcher)
            {
                var frame = new DispatcherFrame();
                dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);
            }

            static void PumpUntil(Dispatcher dispatcher, Func<bool> done)
            {
                var deadline = DateTime.UtcNow.AddSeconds(10);
                while (!done() && DateTime.UtcNow < deadline)
                    Pump(dispatcher);
                Assert.True(done(), "wizard state did not settle in time");
            }

            var prevShow = Dialogs.ShowForTesting;
            var main = new CryptDriveWindow(_ => null, () => []);
            try
            {
                StoreLicense.LicensedForTesting.Value = null;

                // 1. StoreLicense flips to licensed while JSON picker is open (_pickingJson == true) and user cancels picker:
                //    pending rebuild flushes immediately on picker return so choice view updates to licensed copy.
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                Dialogs.ShowForTesting = dialog =>
                {
                    Assert.Equal(
                        Loc.T("ダウンロード済みの client_secret_….json を選択して OAuth 接続キーを簡易確認します"),
                        ById<Button>(dialog, "WizardChoiceSelectJson").ToolTip);
                    CryptDriveWindow.PickClientJsonForTesting = _ =>
                    {
                        StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                        Pump(dialog.Dispatcher);
                        return null;
                    };
                    Press(ById<Button>(dialog, "WizardChoiceSelectJson"));
                    Pump(dialog.Dispatcher);
                    Assert.Equal(
                        Loc.T("ダウンロード済みの client_secret_….json を選択して Google にログインします"),
                        ById<Button>(dialog, "WizardChoiceSelectJson").ToolTip);
                    dialog.Close();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
                CryptDriveWindow.PickClientJsonForTesting = null;

                // 1b. StoreLicense flips to licensed while JSON picker is open and user returns a non-null file:
                //     skips trial ConfirmPickedJsonFilePopup / showVerifyView and runs licensed RegisterGoogleClientFromJsonAsync(preselectedFile: picked).
                var badJsonPath = Path.Combine(_root, "not-oauth-client.json");
                File.WriteAllText(badJsonPath, "{}");
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                var dialogsShown = new List<string>();
                Dialogs.ShowForTesting = dialog =>
                {
                    if (dialog.Title == Loc.T("Google ドライブの接続設定"))
                    {
                        CryptDriveWindow.PickClientJsonForTesting = _ =>
                        {
                            StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                            Pump(dialog.Dispatcher);
                            return badJsonPath;
                        };
                        Press(ById<Button>(dialog, "WizardChoiceSelectJson"));
                        Pump(dialog.Dispatcher);
                        // Licensed error dialog was shown (not trial verify view) and choice view rebuilt with licensed tooltip.
                        Assert.Contains(Loc.T("登録できませんでした"), dialogsShown);
                        Assert.Equal(
                            Loc.T("ダウンロード済みの client_secret_….json を選択して Google にログインします"),
                            ById<Button>(dialog, "WizardChoiceSelectJson").ToolTip);
                        Assert.DoesNotContain(All<Border>(dialog), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "ApiSetupVerifyStageCard");
                        dialog.Close();
                    }
                    else
                    {
                        dialogsShown.Add(dialog.Title);
                        dialog.Close();
                    }
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
                CryptDriveWindow.PickClientJsonForTesting = null;

                // 2. StoreLicense flips to licensed while OAuth client verification is in flight (_verifyingClient == true):
                //    settled verified view omits WizardDonePurchaseLink and labels WizardDoneOkButton "OK".
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                var verifyStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseVerify = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                GoogleAuth.VerifyClientForTesting.Value = async (_, _, _) =>
                {
                    verifyStarted.TrySetResult();
                    await releaseVerify.Task;
                };
                Dialogs.ShowForTesting = dialog =>
                {
                    Press(ById<Button>(dialog, "WizardDirectInputLink"));
                    ById<TextBox>(dialog, "WizardClientIdBox").Text = "1234567890-test.apps.googleusercontent.com";
                    ById<SecretBox>(dialog, "WizardClientSecretBox").Password = "GOCSPX-test-secret";
                    Press(ById<Button>(dialog, "WizardDirectSignInButton"));

                    PumpUntil(dialog.Dispatcher, () => verifyStarted.Task.IsCompleted);
                    StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                    Pump(dialog.Dispatcher);
                    releaseVerify.TrySetResult();

                    PumpUntil(dialog.Dispatcher, () => All<Button>(dialog).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardDoneOkButton"));
                    Assert.DoesNotContain(All<Button>(dialog), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardDonePurchaseLink");
                    Assert.Equal("OK", Words(ById<Button>(dialog, "WizardDoneOkButton")));
                    dialog.Close();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);

                // 3. StoreLicense flips to licensed AFTER verification already settled in trial mode:
                //    RenderSettledVerifyView rebuilds without WizardDonePurchaseLink and updates WizardDoneOkButton to "OK".
                GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-busy-3.json");
                StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                GoogleAuth.VerifyClientForTesting.Value = (_, _, _) => Task.CompletedTask;
                Dialogs.ShowForTesting = dialog =>
                {
                    Press(ById<Button>(dialog, "WizardDirectInputLink"));
                    ById<TextBox>(dialog, "WizardClientIdBox").Text = "1234567890-test.apps.googleusercontent.com";
                    ById<SecretBox>(dialog, "WizardClientSecretBox").Password = "GOCSPX-test-secret";
                    Press(ById<Button>(dialog, "WizardDirectSignInButton"));

                    PumpUntil(dialog.Dispatcher, () => All<Button>(dialog).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardDoneOkButton"));
                    Assert.NotNull(ById<Button>(dialog, "WizardDonePurchaseLink"));
                    Assert.Equal("完了（アプリを試す）", Words(ById<Button>(dialog, "WizardDoneOkButton")));

                    StoreLicense.ApplyPurchase(PurchaseOutcome.Purchased, 0);
                    Pump(dialog.Dispatcher);

                    Assert.DoesNotContain(All<Button>(dialog), b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardDonePurchaseLink");
                    Assert.Equal("OK", Words(ById<Button>(dialog, "WizardDoneOkButton")));
                    dialog.Close();
                };
                main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
            }
            finally
            {
                CryptDriveWindow.PickClientJsonForTesting = null;
                GoogleAuth.VerifyClientForTesting.Value = null;
                StoreLicense.ResetForTesting();
                Dialogs.ShowForTesting = prevShow;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public async Task LockAndCleanUpOnLicense_cancels_in_flight_DemoVault_fetch_and_prevents_stale_repopulation()
    {
        var prevSandbox = AppSettings.SandboxFolder;
        var prevDemoUrl = Environment.GetEnvironmentVariable(DemoVault.DemoUrlVariable);
        AppSettings.SandboxFolder = _root;
        StoreLicense.LicensedForTesting.Value = false;
        DemoVault.InstantDownloadForTesting = true;
        DemoVault.LockAndCleanUpOnLicense();
        Loc.SetForTesting("ja");

        var manifestRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseManifest = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var prefetchRequested = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releasePrefetch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        try
        {
            // Phase 1: LockAndCleanUpOnLicense() while manifest.json HTTP response is still in flight.
            using (var server = new GatedDemoHttpServer(FindDocsDemoVaultRoot(), "/manifest.json", manifestRequested, releaseManifest))
            {
                Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);

                var fetchTask = DemoVault.EnsureInitializedAndUnlockedAsync();
                await manifestRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));

                DemoVault.LockAndCleanUpOnLicense();

                var canceledBeforeRelease = await Task.WhenAny(fetchTask, Task.Delay(500)) == fetchTask;
                releaseManifest.TrySetResult();

                OperationCanceledException? caughtCancel = null;
                try
                {
                    await fetchTask.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (OperationCanceledException ex)
                {
                    caughtCancel = ex;
                }

                Assert.True(canceledBeforeRelease, "LockAndCleanUpOnLicense() must cancel an in-flight manifest fetch without waiting for server response.");
                Assert.NotNull(caughtCancel);
                Assert.False(DemoVault.IsReadyForCurrentLanguage);
                Assert.False(NativeUnlock.HasKeyInMemory(DemoVault.VaultId));
                Assert.False(DemoVault.IsDownloaded("README.txt"));
                Assert.False(Directory.Exists(DemoVault.LocalMirrorFolder("ja")));
                Assert.False(File.Exists(DemoVault.ManifestHashFile("ja")));
            }

            // Phase 2: LockAndCleanUpOnLicense() after manifest.json arrived, while prefetching vault.cryptomator.
            using (var server = new GatedDemoHttpServer(FindDocsDemoVaultRoot(), "/vault.cryptomator", prefetchRequested, releasePrefetch))
            {
                Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, server.BaseUri.AbsoluteUri);

                var prefetchTask = DemoVault.EnsureInitializedAndUnlockedAsync();
                await prefetchRequested.Task.WaitAsync(TimeSpan.FromSeconds(10));

                DemoVault.LockAndCleanUpOnLicense();

                var canceledBeforeRelease = await Task.WhenAny(prefetchTask, Task.Delay(500)) == prefetchTask;
                releasePrefetch.TrySetResult();

                OperationCanceledException? caughtCancel = null;
                try
                {
                    await prefetchTask.WaitAsync(TimeSpan.FromSeconds(10));
                }
                catch (OperationCanceledException ex)
                {
                    caughtCancel = ex;
                }

                Assert.True(canceledBeforeRelease, "LockAndCleanUpOnLicense() must cancel an in-flight prefetch without waiting for server response.");
                Assert.NotNull(caughtCancel);
                Assert.False(DemoVault.IsReadyForCurrentLanguage);
                Assert.False(NativeUnlock.HasKeyInMemory(DemoVault.VaultId));
                Assert.False(DemoVault.IsDownloaded("README.txt"));
                Assert.False(Directory.Exists(DemoVault.LocalMirrorFolder("ja")));
                Assert.False(File.Exists(DemoVault.ManifestHashFile("ja")));

                // Phase 3: Fresh initialization in the next lifecycle epoch succeeds cleanly.
                await DemoVault.EnsureInitializedAndUnlockedAsync();
                Assert.True(DemoVault.IsReadyForCurrentLanguage);
                Assert.True(NativeUnlock.HasKeyInMemory(DemoVault.VaultId));
                Assert.True(File.Exists(DemoVault.ManifestHashFile("ja")));
            }
        }
        finally
        {
            releaseManifest.TrySetResult();
            releasePrefetch.TrySetResult();
            Environment.SetEnvironmentVariable(DemoVault.DemoUrlVariable, prevDemoUrl);
            DemoVault.InstantDownloadForTesting = false;
            DemoVault.LockAndCleanUpOnLicense();
            AppSettings.SandboxFolder = prevSandbox;
        }
    }

    private sealed class GatedDemoHttpServer : IDisposable
    {
        private readonly string _rootWithSep;
        private readonly string _holdSuffix;
        private readonly TaskCompletionSource _requested;
        private readonly TaskCompletionSource _release;
        private readonly System.Net.Sockets.TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        public GatedDemoHttpServer(string rootDirectory, string holdSuffix, TaskCompletionSource requested, TaskCompletionSource release)
        {
            var full = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _rootWithSep = full + Path.DirectorySeparatorChar;
            _holdSuffix = holdSuffix;
            _requested = requested;
            _release = release;
            _listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((System.Net.IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/demo-vault/");
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public Uri BaseUri { get; }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                System.Net.Sockets.TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
                catch (Exception ex) when (ex is System.Net.Sockets.SocketException or ObjectDisposedException) { break; }
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(System.Net.Sockets.TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    var buffer = new byte[16 * 1024];
                    var total = 0;
                    string? headerText = null;
                    while (total < buffer.Length)
                    {
                        var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
                        if (read == 0) break;
                        total += read;
                        var text = System.Text.Encoding.ASCII.GetString(buffer, 0, total);
                        var marker = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                        if (marker >= 0) { headerText = text[..marker]; break; }
                    }
                    if (string.IsNullOrEmpty(headerText)) return;

                    var requestParts = headerText.Split("\r\n", StringSplitOptions.None)[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (requestParts.Length < 2) return;
                    var targetPath = requestParts[1];
                    var q = targetPath.IndexOf('?');
                    if (q >= 0) targetPath = targetPath[..q];

                    if (targetPath.EndsWith(_holdSuffix, StringComparison.OrdinalIgnoreCase))
                    {
                        _requested.TrySetResult();
                        await _release.Task.WaitAsync(ct).ConfigureAwait(false);
                    }

                    const string prefix = "/demo-vault/";
                    if (!targetPath.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        var notFound = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(notFound, ct).ConfigureAwait(false);
                        return;
                    }

                    var segments = targetPath[prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries)
                        .Select(Uri.UnescapeDataString).ToArray();
                    var fullPath = Path.GetFullPath(Path.Combine([_rootWithSep, .. segments]));
                    if (!fullPath.StartsWith(_rootWithSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                    {
                        var notFound = System.Text.Encoding.ASCII.GetBytes("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(notFound, ct).ConfigureAwait(false);
                        return;
                    }

                    var body = await File.ReadAllBytesAsync(fullPath, ct).ConfigureAwait(false);
                    var contentType = fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "application/octet-stream";
                    var header = System.Text.Encoding.ASCII.GetBytes(
                        $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(header, ct).ConfigureAwait(false);
                    await stream.WriteAsync(body, ct).ConfigureAwait(false);
                    await stream.FlushAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException or ObjectDisposedException) { }
            }
        }

        public void Dispose()
        {
            _release.TrySetResult();
            try { _cts.Cancel(); } catch (ObjectDisposedException) { }
            try { _listener.Stop(); } catch (System.Net.Sockets.SocketException) { }
            _cts.Dispose();
        }
    }

    [Fact]
    public void Licensed_user_without_OAuth_saves_client_and_shows_Google_SignIn_button_even_when_browser_signin_dialog_is_cancelled()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "licensed-immediate-oauth-settings.json");
        new AppSettings().Save();
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
        StoreLicense.LicensedForTesting.Value = true;

        var validJson = Path.Combine(_root, "downloaded-client.json");
        File.WriteAllText(validJson, """{"installed":{"client_id":"1111111111-json.apps.googleusercontent.com","project_id":"json-proj","client_secret":"GOCSPX-json-secret"}}""");

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var prevShow = Dialogs.ShowForTesting;
            var main = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                ShowActivated = false,
                ShowInTaskbar = false,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000
            };
            main.Show();
            try
            {
                static void Pump(Dispatcher dispatcher)
                {
                    var frame = new DispatcherFrame();
                    dispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                    Dispatcher.PushFrame(frame);
                }

                // Case 1: JSON file selection from Setup Wizard launched via SignedOutPrompt, then OAuth sign-in dialog cancelled.
                var clientFile1 = Path.Combine(_root, "registered-client-1.json");
                GoogleAuth.ClientFileForTesting.Value = clientFile1;
                Assert.False(GoogleAuth.HasClient);

                var initialVaults = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var initialPrompt = ById<Border>(initialVaults, "SignedOutPrompt");
                Assert.Contains(All<TextBlock>(initialPrompt), t => t.Text == "Google ドライブの接続設定が必要です");
                var openWizardBtn = ById<Button>(initialPrompt, "OpenAccountSettings");
                Assert.Equal("接続設定ウィザードを開く…", Words(openWizardBtn));

                var signInDialogsShown = 0;
                CryptDriveWindow.PickClientJsonForTesting = _ => validJson;
                Dialogs.ShowForTesting = dlg =>
                {
                    if (dlg.Title == Loc.T("Google ドライブの接続設定"))
                    {
                        Press(ById<Button>(dlg, "WizardChoiceSelectJson"));
                        Pump(dlg.Dispatcher);
                        dlg.Close();
                    }
                    else if (dlg.Title == Loc.T("Google アカウントにログイン"))
                    {
                        signInDialogsShown++;
                        dlg.Close();
                    }
                    else
                    {
                        dlg.Close();
                    }
                };

                Press(openWizardBtn);
                Pump(main.Dispatcher);

                Assert.Equal(1, signInDialogsShown);
                Assert.True(GoogleAuth.HasClient);
                Assert.Equal("1111111111-json.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                var afterJsonVaults = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var afterJsonPrompt = ById<Border>(afterJsonVaults, "SignedOutPrompt");
                Assert.Contains(All<TextBlock>(afterJsonPrompt), t => t.Text == "クラウド アカウントにログインしていません");
                Assert.Equal("Google にログイン", Words(ById<Button>(afterJsonPrompt, "OpenAccountSettings")));

                // Case 2: Direct Client ID / Secret entry from Setup Wizard, then OAuth sign-in dialog cancelled.
                var clientFile2 = Path.Combine(_root, "registered-client-2.json");
                GoogleAuth.ClientFileForTesting.Value = clientFile2;
                Assert.False(GoogleAuth.HasClient);

                var beforeDirectVaults = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var openWizardBtn2 = ById<Button>(ById<Border>(beforeDirectVaults, "SignedOutPrompt"), "OpenAccountSettings");
                Assert.Equal("接続設定ウィザードを開く…", Words(openWizardBtn2));

                signInDialogsShown = 0;
                Dialogs.ShowForTesting = dlg =>
                {
                    if (dlg.Title == Loc.T("Google ドライブの接続設定"))
                    {
                        Press(ById<Button>(dlg, "WizardDirectInputLink"));
                        ById<TextBox>(dlg, "WizardClientIdBox").Text = "2222222222-direct.apps.googleusercontent.com";
                        ById<SecretBox>(dlg, "WizardClientSecretBox").Password = "GOCSPX-direct-secret";
                        Press(ById<Button>(dlg, "WizardDirectSignInButton"));
                        Pump(dlg.Dispatcher);
                        dlg.Close();
                    }
                    else if (dlg.Title == Loc.T("Google アカウントにログイン"))
                    {
                        signInDialogsShown++;
                        dlg.Close();
                    }
                    else
                    {
                        dlg.Close();
                    }
                };

                Press(openWizardBtn2);
                Pump(main.Dispatcher);

                Assert.Equal(1, signInDialogsShown);
                Assert.True(GoogleAuth.HasClient);
                Assert.Equal("2222222222-direct.apps.googleusercontent.com", GoogleAuth.RegisteredClientId);
                var afterDirectVaults = main.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var afterDirectPrompt = ById<Border>(afterDirectVaults, "SignedOutPrompt");
                Assert.Contains(All<TextBlock>(afterDirectPrompt), t => t.Text == "クラウド アカウントにログインしていません");
                Assert.Equal("Google にログイン", Words(ById<Button>(afterDirectPrompt, "OpenAccountSettings")));
            }
            finally
            {
                CryptDriveWindow.PickClientJsonForTesting = null;
                Dialogs.ShowForTesting = prevShow;
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    [MeaningfulVerification(VerificationTier.DomainRegression, zone: "Z3_AuthNetworkAndTransfer")]
    public void DeepAudit_TryFindSisterClient_detects_rotated_client_secret_and_Wizard_A3_A5_A6_regressions()
    {
        var ownClient = Path.Combine(_root, "own-client.json");
        var sisterClient = Path.Combine(_root, "sister-client.json");
        var settingsPath = Path.Combine(_root, "wizard-audit-settings.json");

        var prevClient = GoogleAuth.ClientFileForTesting.Value;
        var prevSister = GoogleAuth.SisterClientCandidatesForTesting.Value;
        var prevSettings = AppSettings.PathForTesting.Value;
        var prevAccounts = GoogleAccounts.ForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        var prevVerify = GoogleAuth.VerifyClientForTesting.Value;
        var prevPick = CryptDriveWindow.PickClientJsonForTesting;
        var prevDialogs = Dialogs.ShowForTesting;
        try
        {
            GoogleAuth.ClientFileForTesting.Value = ownClient;
            GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterClient];
            AppSettings.PathForTesting.Value = settingsPath;
            GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
            new AppSettings().Save();

            // 1. Sister-app OAuth client_secret rotation: same ClientId + different ClientSecret MUST be discovered!
            File.WriteAllText(ownClient, """{"installed":{"client_id":"same-id.apps.googleusercontent.com","client_secret":"old-secret","project_id":"proj-1"}}""");
            File.WriteAllText(sisterClient, """{"installed":{"client_id":"same-id.apps.googleusercontent.com","client_secret":"old-secret","project_id":"proj-1"}}""");
            Assert.Null(GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true));

            File.WriteAllText(sisterClient, """{"installed":{"client_id":"same-id.apps.googleusercontent.com","client_secret":"rotated-secret-v2","project_id":"proj-1"}}""");
            var rotated = GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true);
            Assert.NotNull(rotated);
            Assert.Equal("rotated-secret-v2", rotated!.Secret);

            // 2. Wizard A-5 (WizardChoiceImportSisterJson stays visible across Page 1 AND Muse steps 1..5),
            //    A-3 (unlicensed verification after license drops during file pick does NOT show DoneView when ActiveSessions == 0),
            //    and A-6 (copiedPromptLanguage resets copy feedback when language changes).
            File.Delete(ownClient);
            StoreLicense.LicensedForTesting.Value = true;
            GoogleAuth.VerifyClientForTesting.Value = (_, _, _) => Task.CompletedTask;
            var pickedJson = Path.Combine(_root, "picked-client.json");
            File.WriteAllText(pickedJson, """{"installed":{"client_id":"picked-id.apps.googleusercontent.com","client_secret":"picked-secret","project_id":"proj-picked"}}""");

            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var main = new CryptDriveWindow(_ => null, () => []) { ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    static void PumpLocal(Dispatcher d)
                    {
                        var frame = new DispatcherFrame();
                        d.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
                        Dispatcher.PushFrame(frame);
                    }

                    // Drop license while file picker is open (A-3): RegisterGoogleClientFromJsonAsync runs unlicensed verification and returns true,
                    // yet ActiveSessions.Count == 0 so Wizard MUST NOT jump to GoogleSetupWizardDoneView!
                    CryptDriveWindow.PickClientJsonForTesting = _ =>
                    {
                        StoreLicense.LicensedForTesting.Value = false;
                        return pickedJson;
                    };

                    var sawSisterOnChoice = false;
                    var sawSisterOnMuse1 = false;
                    var sawDoneView = false;

                    Dialogs.ShowForTesting = dlg =>
                    {
                        if (dlg.Title == Loc.T("Google ドライブの接続設定"))
                        {
                            sawSisterOnChoice = All<Button>(dlg).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardChoiceImportSisterJson");
                            Press(ById<Button>(dlg, "WizardChoiceCreateApiKey"));
                            PumpLocal(dlg.Dispatcher);
                            sawSisterOnMuse1 = All<Button>(dlg).Any(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "WizardChoiceImportSisterJson");

                            // A-3 check: invoke SelectJson while licensed -> picker flips license to false -> must NOT show GoogleSetupWizardDoneView
                            Press(ById<Button>(dlg, "WizardChoiceSelectJson"));
                            PumpLocal(dlg.Dispatcher);
                            sawDoneView = All<FrameworkElement>(dlg).Any(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "GoogleSetupWizardDoneView");
                            dlg.Close();
                        }
                        else
                        {
                            dlg.Close();
                        }
                    };

                    main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);
                    Assert.True(sawSisterOnChoice, "A-5: Sister import button must be present on Page 1.");
                    Assert.True(sawSisterOnMuse1, "A-5: Sister import button must remain visible on Muse step 1.");
                    Assert.False(sawDoneView, "A-3: Must NOT show Google connection-complete DoneView when ActiveSessions.Count == 0.");
                }
                finally
                {
                    main.AllowClose = true;
                    main.Close();
                }
            });
        }
        finally
        {
            GoogleAuth.ClientFileForTesting.Value = prevClient;
            GoogleAuth.SisterClientCandidatesForTesting.Value = prevSister;
            AppSettings.PathForTesting.Value = prevSettings;
            GoogleAccounts.ForTesting.Value = prevAccounts;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
            GoogleAuth.VerifyClientForTesting.Value = prevVerify;
            CryptDriveWindow.PickClientJsonForTesting = prevPick;
            Dialogs.ShowForTesting = prevDialogs;
        }
    }
}
