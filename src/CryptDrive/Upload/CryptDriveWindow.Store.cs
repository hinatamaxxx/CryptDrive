using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using CryptDrive.Windows;

namespace CryptDrive.Upload;

/// <summary>
/// The Microsoft Store's side of the window: the slim pre-purchase onboarding InfoBar
/// (<see cref="LicenseOnboardingCard"/>), contextual upgrade prompt (<see cref="PromptLicenseUpgradeDialog"/>),
/// purchase / refresh handlers, and "更新" (<see cref="StoreUpdateCard"/>).
/// </summary>
public sealed partial class CryptDriveWindow
{
    /// <summary>Disabled tooltip shown on vault creation/import/unlock controls while unlicensed.</summary>
    internal static string LicenseRequiredReason => Loc.T("製品版ライセンスを購入すると利用できます");

    /// <summary>The Store's page of CryptDrive (the Store app; the web page when the Store app cannot be opened).</summary>
    internal void OpenStorePage()
    {
        try { Process.Start(new ProcessStartInfo(MsixPackage.StoreProtocolLink) { UseShellExecute = true }); }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or InvalidOperationException) { OpenInBrowser(MsixPackage.StoreUrl); }
    }

    // ---------------------------------------------------------------- slim pre-purchase InfoBar & contextual upgrade dialog

    /// <summary>
    /// Compact 1-row Fluent InfoBar displayed at the top of "保管庫" and "アカウント" whenever
    /// <see cref="StoreLicense.IsLicensed"/> is false: guides first-time users to verify free Google Drive API
    /// connectivity first (to prevent accidental purchases), then offers "製品版を購入…" and "購入を復元".
    /// </summary>
    private Border LicenseOnboardingCard()
    {
        var apiVerified = Google.GoogleAuth.HasClient;

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var icon = new TextBlock
        {
            Text = apiVerified ? "\uE719" : "\uE8E5",
            FontFamily = IconFont,
            FontSize = 20,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(icon);

        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        text.Children.Add(Strong(
            apiVerified
                ? Loc.T("体験版（OAuth 接続キー確認済み）")
                : Loc.T("Google ドライブの接続設定が必要です（無料）"),
            14));
        var notice = Caption(
            apiVerified
                ? Loc.T("製品版（買い切り）を購入すると、Google ログインや Google ドライブへの保管庫作成・エクスプローラー統合がすべて解放されます。")
                : Loc.T("誤購入防止のため、OAuth 接続キーの簡易確認が完了すると製品版を購入できます（Google ログイン・Drive 読み書きは購入後）。"));
        System.Windows.Automation.AutomationProperties.SetAutomationId(notice, "LicenseOnboardingNotice");
        text.Children.Add(notice);
        grid.Children.Add(text);

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(16, 0, 0, 0)
        };
        Grid.SetColumn(actions, 2);
        if (apiVerified)
        {
            var restoreLink = Dialogs.Link(Loc.T("購入を復元"), maxWidth: 150, margin: new Thickness(0, 0, 14, 0));
            restoreLink.VerticalAlignment = VerticalAlignment.Center;
            restoreLink.ToolTip = Loc.T("すでに購入済みのライセンス状態を再確認します");
            System.Windows.Automation.AutomationProperties.SetAutomationId(restoreLink, "RefreshLicenseButton");
            restoreLink.Click += (_, _) => _ = RefreshLicenseStatusAsync();
            actions.Children.Add(restoreLink);

            var purchase = ActionButton(Loc.T("製品版を購入…"), PurchaseLicenseAsync, accent: true, glyph: "\uE7BF");
            purchase.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(purchase, "PurchaseLicenseButton");
            actions.Children.Add(purchase);
        }
        else
        {
            var openWizard = ActionButton(Loc.T("接続設定ウィザードを開く…"), ShowGoogleSetupWizardDialog, accent: true, glyph: "\uE8E5");
            openWizard.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(openWizard, "OnboardingOpenSetupWizardButton");
            actions.Children.Add(openWizard);
        }
        grid.Children.Add(actions);

        var card = Card(grid, 12);
        card.Padding = new Thickness(16, 12, 16, 12);
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "LicenseOnboardingCard");
        return card;
    }

    /// <summary>
    /// Contextual upgrade prompt opened when an unlicensed user clicks a full-version action (e.g. Create / Import Vault)
    /// or attempts a write / Windows Explorer action on the read-only Demo Vault.
    /// Ensures Google Drive API setup is completed first before offering purchase.
    /// </summary>
    internal void PromptLicenseUpgradeDialog(Window? owner = null, bool demoReadOnly = false)
    {
        var targetOwner = owner is { IsLoaded: true, IsVisible: true } ? owner : DialogOwner;

        var dlg = Dialogs.Create(targetOwner, Loc.T("製品版のご案内"), 460);
        System.Windows.Automation.AutomationProperties.SetAutomationId(dlg, "ContextualUpgradeDialog");

        var wantsBuy = false;
        var restoreLink = Dialogs.Link(Loc.T("購入を復元"), maxWidth: 150, margin: new Thickness(0));
        restoreLink.VerticalAlignment = VerticalAlignment.Center;
        restoreLink.Click += (_, _) =>
        {
            dlg.Close();
            _ = RefreshLicenseStatusAsync(targetOwner);
        };

        var laterBtn = Dialogs.Action(Loc.T("あとで"));
        laterBtn.IsCancel = true;
        laterBtn.Click += (_, _) => dlg.Close();

        var buyBtn = Dialogs.Action(Loc.T("製品版を購入…"), accent: true);
        buyBtn.IsDefault = true;
        System.Windows.Automation.AutomationProperties.SetAutomationId(buyBtn, "ContextualUpgradeBuyButton");
        buyBtn.Click += (_, _) =>
        {
            wantsBuy = true;
            dlg.Close();
        };

        var body = Dialogs.Content(dlg, Dialogs.Footer(aside: restoreLink, laterBtn, buyBtn));
        static TextBlock UpgradeBodyText(string text) => new()
        {
            Text = text,
            FontSize = 13.5,
            Opacity = 0.88,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21
        };

        var demoHeading = Loc.T("デモ保管庫は閲覧専用です");
        var demoMessage = Loc.T("デモ保管庫はインターネット経由で試せる体験版の閲覧専用サンプルです。製品版ライセンス（買い切り・追加課金なし）を購入すると、Google アカウントへログインしてご自身の Google ドライブ上に暗号化保管庫を作成し、読み書き・エクスプローラー統合をすべて利用できます。");
        var fullHeading = Loc.T("Google ドライブの保管庫は製品版で利用できます");
        var fullMessage = Loc.T("製品版ライセンス（買い切り・追加課金なし）を購入すると、Google アカウントへログインして暗号化保管庫の作成・取り込み・エクスプローラー統合をすべて利用できます。");

        static double MeasureUpgradeTextHeight(string heading, string message, FontFamily fontFamily)
        {
            var probe = new StackPanel();
            System.Windows.Documents.TextElement.SetFontFamily(probe, fontFamily);
            probe.Children.Add(Dialogs.Heading(heading));
            probe.Children.Add(UpgradeBodyText(message));
            probe.Measure(new Size(460 - 48, double.PositiveInfinity));
            return probe.DesiredSize.Height;
        }

        body.MinHeight = Math.Ceiling(Math.Max(
            MeasureUpgradeTextHeight(demoHeading, demoMessage, dlg.FontFamily),
            MeasureUpgradeTextHeight(fullHeading, fullMessage, dlg.FontFamily)));
        body.Children.Add(Dialogs.Heading(demoReadOnly ? demoHeading : fullHeading));
        body.Children.Add(UpgradeBodyText(demoReadOnly ? demoMessage : fullMessage));

        dlg.Loaded += (_, _) => buyBtn.Focus();
        Dialogs.Show(dlg);
        if (!wantsBuy) return;
        if (!Google.GoogleAuth.HasClient)
        {
            var triggerPurchase = false;
            ShowGoogleSetupWizardDialog(standaloneFirstWindow: false, owner: targetOwner, onPurchaseRequested: () => triggerPurchase = true);
            Refresh();
            if (!Google.GoogleAuth.HasClient || StoreLicense.IsLicensed || !triggerPurchase) return;
        }
        _ = PurchaseLicenseAsync(targetOwner);
    }

    private bool _purchasingLicense;

    private Task PurchaseLicenseAsync() => PurchaseLicenseAsync(null);

    private async Task PurchaseLicenseAsync(Window? ownerWindow)
    {
        if (_purchasingLicense || !Google.GoogleAuth.HasClient) return;
        _purchasingLicense = true;
        try
        {
            var targetOwner = ownerWindow is { IsLoaded: true, IsVisible: true } ? ownerWindow : DialogOwner;
            if (!StoreLicense.FromStore && !AppUpdater.IsStoreBuild
                && StoreLicense.Current.Source == LicenseSource.Override && !StoreLicense.IsLicensed)
            {
                if (!Dialogs.Confirm(
                        targetOwner,
                        Loc.T("製品版ライセンスの購入（テストモード）"),
                        Loc.T("ローカル検証モードのため課金は発生しません。購入完了後の状態に切り替えますか？"),
                        Loc.T("購入完了にする"),
                        cancelFirst: true,
                        cancelText: Loc.T("キャンセル")))
                    return;
            }
            var owner = new WindowInteropHelper(targetOwner ?? this).Handle;
            if (owner == 0) owner = new WindowInteropHelper(this).Handle;
            PurchaseOutcome outcome;
            try { outcome = await StoreLicense.RequestPurchaseAsync(owner); }
            catch (OperationCanceledException error) when (!Cancellation.IsRequested(error, CancellationToken.None))
            {
                outcome = PurchaseOutcome.NotPurchased;
            }
            catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException or TimeoutException)
            {
                Console.Error.WriteLine($"Store purchase failed: {AppLog.Describe(error)}");
                outcome = PurchaseOutcome.ServerError;
            }
            Refresh();
            if (StoreLicense.IsLicensed)
            {
                CloseDemoExplorers();
                targetOwner = targetOwner is { IsLoaded: true, IsVisible: true } ? targetOwner : DialogOwner;
            }
            switch (outcome)
            {
                case PurchaseOutcome.Purchased:
                    if (StoreLicense.IsLicensed)
                    {
                        Dialogs.Message(targetOwner, Loc.T("製品版ライセンスが有効になりました"),
                            Loc.T("ご購入ありがとうございます。暗号化保管庫の作成・取り込み・エクスプローラー連携をすべてご利用いただけます。"));
                    }
                    else
                    {
                        Dialogs.Message(targetOwner, Loc.T("ライセンスが確認できませんでした"),
                            Loc.T("すでにライセンスを購入済みの場合は、購入時と同じ Microsoft アカウントで Microsoft Store にサインインしているか確認してください。"));
                    }
                    break;
                case PurchaseOutcome.AlreadyPurchased:
                    if (StoreLicense.IsLicensed)
                    {
                        Dialogs.Message(targetOwner, Loc.T("製品版ライセンスを確認しました"),
                            Loc.T("この Microsoft アカウントではすでに製品版ライセンスを購入済みです。すべての機能をご利用いただけます。"));
                    }
                    else
                    {
                        Dialogs.Message(targetOwner, Loc.T("ライセンスが確認できませんでした"),
                            Loc.T("すでにライセンスを購入済みの場合は、購入時と同じ Microsoft アカウントで Microsoft Store にサインインしているか確認してください。"));
                    }
                    break;
                case PurchaseOutcome.NotPurchased:
                    break;
                case PurchaseOutcome.NetworkError:
                    Dialogs.Message(targetOwner, Loc.T("購入を完了できませんでした"),
                        Loc.T("ネットワーク接続を確認してから、もう一度お試しください。"));
                    break;
                case PurchaseOutcome.NotAvailable:
                    Dialogs.Message(targetOwner, Loc.T("購入画面を開けませんでした"),
                        Loc.T("このビルドでは Microsoft Store のアプリ内購入を利用できません。Microsoft Store 版の CryptDrive からお試しください。"));
                    break;
                default:
                    Dialogs.Message(targetOwner, Loc.T("購入を完了できませんでした"),
                        Loc.T("Microsoft Store で一時的なエラーが発生しました。しばらくしてからもう一度お試しください。"));
                    break;
            }
        }
        finally { _purchasingLicense = false; }
    }

    private bool _refreshingLicense;

    private Task RefreshLicenseStatusAsync() => RefreshLicenseStatusAsync(null);

    internal async Task RefreshLicenseStatusAsync(Window? ownerWindow)
    {
        if (_refreshingLicense) return;
        _refreshingLicense = true;
        try
        {
            var targetOwner = ownerWindow is { IsLoaded: true, IsVisible: true } ? ownerWindow : DialogOwner;
            await StoreLicense.RefreshAsync();
            Refresh();
            if (StoreLicense.IsLicensed)
            {
                CloseDemoExplorers();
                targetOwner = targetOwner is { IsLoaded: true, IsVisible: true } ? targetOwner : DialogOwner;
                Dialogs.Message(targetOwner, Loc.T("製品版ライセンスを確認しました"),
                    Loc.T("製品版ライセンスが有効です。暗号化保管庫の作成・取り込み・解錠をご利用いただけます。"));
            }
            else
            {
                Dialogs.Message(targetOwner, Loc.T("ライセンスが確認できませんでした"),
                    Loc.T("すでにライセンスを購入済みの場合は、購入時と同じ Microsoft アカウントで Microsoft Store にサインインしているか確認してください。"));
            }
        }
        finally { _refreshingLicense = false; }
    }

    // ---------------------------------------------------------------- updates of the Store's package

    /// <summary>
    /// "更新" for the Store's package: updated by the Microsoft Store (no switch, no check here:
    /// Store Policy 10.2.4), the version, the durable add-on license status, and "Microsoft Store で確認".
    /// </summary>
    private Border StoreUpdateCard()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(new Image { Source = AppIconImage, Width = 48, Height = 48, Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center });
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(text, 1);
        text.Children.Add(Strong(Loc.T("Microsoft Store 版"), 17));
        var version = Caption(Loc.F("CryptDrive {0}（Cryptomator Vault Format 8 互換）", AppUpdater.CurrentVersion));
        version.Margin = new Thickness(0, 4, 0, 0);
        text.Children.Add(version);
        text.Children.Add(Caption(Loc.T("更新は Microsoft Store から自動で配信されます。")));
        var licenseLine = Caption(StoreLicense.IsLicensed
            ? Loc.T("製品版ライセンス：有効")
            : Loc.T("製品版ライセンス：未購入（OAuth 接続キー確認後に購入できます）"));
        licenseLine.Margin = new Thickness(0, 4, 0, 0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(licenseLine, "StoreUpdateLicenseStatus");
        text.Children.Add(licenseLine);
        grid.Children.Add(text);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
        Grid.SetColumn(buttons, 2);
        if (!StoreLicense.IsLicensed)
        {
            var refresh = ActionButton(Loc.T("購入状態を再確認"), RefreshLicenseStatusAsync, glyph: "\uE72C");
            refresh.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(refresh);
        }
        var store = ActionButton(Loc.T("Microsoft Store で確認"), OpenStorePage, glyph: "\uE719");
        store.Margin = new Thickness(0);
        buttons.Children.Add(store);
        grid.Children.Add(buttons);
        return Card(grid, 8);
    }
}
