using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using CryptDrive.Crypto;
using CryptDrive.Windows;

namespace CryptDrive.Upload;

/// <summary>
/// "保管庫" (the vaults, grouped by the cloud account they are in: a group per account whose header folds it away and
/// still says how many vaults it has and how many are unlocked; one card per vault, whose settings open in a small
/// window of their own; with none yet, the ways to get one; signed out, a short card that leads to "アカウント"),
/// bringing in a vault that exists and the form for a new one. The accounts themselves are on "アカウント"
/// (CryptDriveWindow.Account.cs).
/// </summary>
public sealed partial class CryptDriveWindow
{
    // ---------------------------------------------------------------- the list

    /// <summary>
    /// "保管庫": a bar at the top ("すべての保管庫をロックする" on the left, "既存の保管庫を取り込み" and "保管庫を新規作成" on
    /// the right: always there, however many vaults and accounts the list has), then the vaults grouped by the cloud
    /// account they are in (<see cref="AccountGroup"/>), each group folding away on a click on its header. The account
    /// itself (its space, its Google API client, signing out) is on "アカウント". Signed out, a short card says so and
    /// opens "アカウント" (<see cref="SignedOutPrompt"/>), the vaults on the list still shown under it.
    /// </summary>
    private void BuildVaults(AppSettings settings)
    {
        PageTitle(Loc.T("保管庫"));
        var licensed = StoreLicense.IsLicensed;
        if (!licensed)
        {
            _content.Children.Add(LicenseOnboardingCard());
            _content.Children.Add(VaultTopButtons([DemoVault.Profile]));
            _content.Children.Add(DemoAccountGroup());
            return;
        }
        // (one snapshot of the accounts for the whole page, Fable §5.5)
        var registry = Google.GoogleAccounts.Current;
        var sessions = registry.Sessions;
        _content.Children.Add(VaultTopButtons(settings.Vaults));

        if (registry.ActiveSessions.Count == 0)
            _content.Children.Add(SignedOutPrompt());
        var all = settings.Vaults;
        var resolved = all.Select(vault => (Vault: vault, Account: VaultAccounts.Resolve(vault, sessions))).ToList();
        void Rows(StackPanel body, IEnumerable<VaultProfile> vaults) { foreach (var vault in vaults) body.Children.Add(VaultRow(vault, all)); }
        // 1. Every account signed in (or waiting for a sign-in again / unread with vaults), each in a group of its own:
        // a new account never disappears from the page.
        foreach (var session in sessions.Where(session => session.State != Google.GoogleAccountState.Removed))
        {
            var own = resolved.Where(item => item.Account is VaultAccount.Bound bound && bound.Session == session
                                             || item.Account is VaultAccount.Waiting waiting && waiting.Session == session).Select(item => item.Vault).ToList();
            if (session.State == Google.GoogleAccountState.Unread && own.Count == 0) continue;
            var key = AccountKey(session.Email);
            if (own.Count == 0 && (_settings.CollapsedAccounts ?? []).Contains(key))
                SetAccountCollapsed(key, collapsed: false);
            var signIn = session.State == Google.GoogleAccountState.NeedsReauth ? GroupSignInButton(session.Identity) : null;
            var title = session.Email.Length > 0 ? GoogleDriveWithEmail(session.Email) : Loc.T("Google ドライブ");
            _content.Children.Add(AccountGroup(key, title, own, body =>
            {
                if (own.Count > 0) Rows(body, own);
                else body.Children.Add(EmptyAccountCard(session));
            }, signIn, dimIcon: session.State == Google.GoogleAccountState.Unread,
                accessibleName: session.Email.Length > 0 ? Loc.F("Google ドライブ · {0} の保管庫", session.Email) : Loc.T("Google ドライブ")));
        }
        // 2. Accounts signed out whose vaults are still on the list: "ログインする…" in the header, outside its fold.
        foreach (var group in resolved.Where(item => item.Account is VaultAccount.SignedOut)
                     .GroupBy(item => ((VaultAccount.SignedOut)item.Account).Identity.CursorId, StringComparer.Ordinal)
                     .OrderBy(group => ((VaultAccount.SignedOut)group.First().Account).Identity.NormalizedEmail, StringComparer.Ordinal))
        {
            var identity = ((VaultAccount.SignedOut)group.First().Account).Identity;
            var vaults = group.Select(item => item.Vault).ToList();
            _content.Children.Add(AccountGroup(AccountKey(identity.Email), Loc.F("Google ドライブ · {0}（未ログイン）", identity.Email), vaults, body => Rows(body, vaults),
                GroupSignInButton(identity), dimIcon: true));
        }
        // 3. Vaults of an earlier version whose account is not known yet (several accounts signed in, none proven its own),
        // and vaults of no account while none is signed in.
        var unresolved = resolved.Where(item => item.Account is VaultAccount.Unresolved).Select(item => item.Vault).ToList();
        if (unresolved.Count > 0)
            _content.Children.Add(AccountGroup(UnresolvedAccountKey, sessions.Count == 0 ? Loc.T("Google ドライブ（未ログイン）") : Loc.T("Google ドライブ"), unresolved, body => Rows(body, unresolved), dimIcon: true));
        // 4. Other clouds (a later version's).
        foreach (var group in resolved.Where(item => item.Account is VaultAccount.NotGoogle).GroupBy(item => AccountKey(item.Vault)))
        {
            var vaults = group.Select(item => item.Vault).ToList();
            _content.Children.Add(AccountGroup(group.Key, Vault.VaultStorage.ProviderName(vaults[0].EncryptedFolder), vaults, body => Rows(body, vaults)));
        }
        // (the vaults of earlier versions get their account by a look in each signed-in account's Drive)
        if (registry.ActiveSessions.Count > 0 && all.Any(vault => VaultAccounts.Recorded(vault) is null && Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder))) _ = ProbeLegacyVaultsAsync();
    }

    /// <summary>"ログインする…" in a group's header (beside its fold, never part of it): signs in that very account.</summary>
    private Button GroupSignInButton(Google.GoogleAccountIdentity identity)
    {
        var licensed = StoreLicense.IsLicensed;
        var button = ActionButton(Loc.T("ログインする…"), () => _ = SignInToGoogleAsync(new Google.GoogleSignInRequest(identity)), accent: licensed, glyph: "\uE77B");
        ConfigureEnabled(button, licensed, LicenseRequiredReason);
        button.Padding = new Thickness(10, 3, 10, 3);
        button.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, "GroupSignIn");
        return button;
    }

    /// <summary>
    /// A signed-in account with no vaults: explains that none exist yet and shows "既存の保管庫を取り込み" and
    /// "保管庫を新規作成" at the bottom-right (matching <see cref="VaultTopButtons"/>), bound to this account.
    /// </summary>
    private Border EmptyAccountCard(Google.GoogleAccountSession session)
    {
        var text = new StackPanel();
        System.Windows.Automation.AutomationProperties.SetAutomationId(text, "EmptyAccountCard");
        text.Children.Add(Strong(Loc.T("このアカウントにはまだ保管庫がありません")));
        text.Children.Add(Caption(Loc.T("この Google アカウントに新しい保管庫を作成するか、既存の保管庫を取り込んでください。")));
        var reauthReason = Loc.T("Google アカウントにログインすると使えます");
        var canUseVaults = session.IsActive && StoreLicense.IsLicensed;
        var disabledReason = !StoreLicense.IsLicensed ? LicenseRequiredReason : reauthReason;
        var import = ActionButton(Loc.T("既存の保管庫を取り込み"), () => { _chosenAccount = session.Key; OpenAddVaultDialog(); }, glyph: "\uE8B5");
        import.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(import, "EmptyAccountImportVault");
        var create = ActionButton(Loc.T("保管庫を新規作成"), () => { _chosenAccount = session.Key; NewCreateForm(); OpenCreateVaultDialog(); }, accent: canUseVaults, glyph: "\uE710");
        create.Margin = new Thickness(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(create, "EmptyAccountCreateVault");
        ConfigureEnabled(import, canUseVaults, disabledReason);
        ConfigureEnabled(create, canUseVaults, disabledReason);
        var actions = Row(import, create);
        actions.HorizontalAlignment = HorizontalAlignment.Right;
        text.Children.Add(actions);
        return Card(text, 6);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _probingCloudStatus = new(StringComparer.Ordinal);

    private async Task ProbeVaultCloudPresenceAsync(VaultProfile vault, Google.GoogleAccountSession session)
    {
        if (!_probingCloudStatus.TryAdd(vault.Id, 0)) return;
        try
        {
            await VaultCloudStatus.ProbeAndRecordAsync(vault, session, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) { }
        finally
        {
            _probingCloudStatus.TryRemove(vault.Id, out _);
        }
    }

    /// <summary>The vaults that recorded no account are looked for in every signed-in account's Drive (in the background).</summary>
    private async Task ProbeLegacyVaultsAsync()
    {
        if (!StoreLicense.IsLicensed) return;
        try
        {
            var recorded = await VaultAccounts.ProbeLegacyAsync(_settings.Vaults, CancellationToken.None);
            if (recorded.Count > 0) ApplySettings();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"The vaults' accounts could not be looked for: {Windows.AppLog.Describe(error)}"); }
    }

    /// <summary>
    /// The bar at the top of "保管庫": "すべての保管庫をロックする" at the left, for the vaults of every account (greyed out,
    /// saying so, when nothing is unlocked and no key is kept on this PC), and "既存の保管庫を取り込み" and "＋ 保管庫を新規作成"
    /// (at the far right) at the right (the page each opens starts by choosing the account, or leads to "アカウント" to sign in).
    /// </summary>
    private Grid VaultTopButtons(IReadOnlyList<VaultProfile> vaults)
    {
        var bar = new Grid { Margin = new Thickness(0, 0, 0, 10) };
        bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        bar.ColumnDefinitions.Add(new ColumnDefinition());
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        bar.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        System.Windows.Automation.AutomationProperties.SetAutomationId(bar, "VaultTopButtons");
        var lockAll = ActionButton(Loc.T("すべての保管庫をロックする"), () => ConfirmAndLockAll(this), glyph: "\uE72E");
        lockAll.VerticalAlignment = VerticalAlignment.Top;
        System.Windows.Automation.AutomationProperties.SetAutomationId(lockAll, "LockAllVaults");
        // (nothing unlocked and no key kept on this PC: there is nothing to lock, and the greyed-out button says so)
        var canLockAll = !StoreLicense.IsLicensed || vaults.Any(UnlockedForList);
        ConfigureEnabled(lockAll, canLockAll, !StoreLicense.IsLicensed ? LicenseRequiredReason : NothingToLock);
        bar.Children.Add(lockAll);
        var adding = new WrapPanel { VerticalAlignment = VerticalAlignment.Top, HorizontalAlignment = HorizontalAlignment.Right };
        System.Windows.Automation.AutomationProperties.SetAutomationId(adding, "VaultAddButtons");
        void Add(Button button) { button.Margin = new Thickness(8, 0, 0, 2); adding.Children.Add(button); }
        // ("既存の保管庫を取り込み" first, "＋ 保管庫を新規作成" at the far right)
        var importBtn = ActionButton(Loc.T("既存の保管庫を取り込み"), OpenAddVaultDialog, glyph: "\uE8B5");
        var createBtn = ActionButton(Loc.T("保管庫を新規作成"), () => { NewCreateForm(); OpenCreateVaultDialog(); }, glyph: "\uE710");
        Add(importBtn);
        Add(createBtn);
        bar.Children.Add(adding);
        PlaceTopButtons(bar, lockAll, adding, double.PositiveInfinity);
        // A narrow window (its smallest width, a long language): the buttons are never cut off (see PlaceTopButtons).
        bar.SizeChanged += (_, e) => { if (e.WidthChanged) PlaceTopButtons(bar, lockAll, adding, e.NewSize.Width); };
        return bar;
    }

    /// <summary>
    /// The buttons of the bar at the top of "保管庫" (<see cref="VaultTopButtons"/>) in a bar <paramref name="width"/>
    /// wide: all on one row ("すべての保管庫をロックする" at the left, the two that add a vault at the right) while they
    /// fit side by side; otherwise the two that add a vault stay at the top right and "すべての保管庫をロックする" goes to a
    /// row of its own below them, at the left. Too narrow even for the two side by side, they wrap one under the other
    /// (at the right); no button's words are ever cut off.
    /// </summary>
    internal static void PlaceTopButtons(Grid bar, Button lockAll, WrapPanel adding, double width)
    {
        lockAll.Margin = new Thickness(0, 0, 0, 2);
        lockAll.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var addingWidth = 0.0;
        foreach (var child in adding.Children.OfType<FrameworkElement>())
        {
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            addingWidth += child.DesiredSize.Width;
        }
        // (8 px of room between the two sides, besides the margins the buttons have)
        var oneRow = width >= lockAll.DesiredSize.Width + addingWidth + 8;
        Grid.SetRow(adding, 0);
        Grid.SetColumn(adding, oneRow ? 1 : 0);
        Grid.SetColumnSpan(adding, oneRow ? 1 : 2);
        adding.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetRow(lockAll, oneRow ? 0 : 1);
        Grid.SetColumn(lockAll, 0);
        Grid.SetColumnSpan(lockAll, oneRow ? 1 : 2);
        lockAll.HorizontalAlignment = HorizontalAlignment.Left;
        lockAll.Margin = oneRow ? new Thickness(0, 0, 0, 2) : new Thickness(0, 6, 0, 2);
    }

    /// <summary>
    /// "保管庫" while signed out: offers direct "Google にログイン" when a JSON key is already registered,
    /// otherwise opens the OAuth setup wizard directly ("接続設定ウィザードを開く…").
    /// </summary>
    private Border SignedOutPrompt()
    {
        var hasClient = Google.GoogleAuth.HasClient;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new TextBlock { Text = "\uE753", FontFamily = IconFont, FontSize = 22, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(icon);
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(Strong(hasClient
            ? Loc.T("クラウド アカウントにログインしていません")
            : Loc.T("Google ドライブの接続設定が必要です")));
        text.Children.Add(Caption(hasClient
            ? Loc.T("保管庫を作成・解錠するには、Google ドライブにログインしてください。")
            : Loc.T("保管庫を作成・解錠するには、Google ドライブ接続用のキー（JSON・無料）を設定してログインしてください。")));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var open = hasClient
            ? ActionButton(Loc.T("Google にログイン"), () => _ = SignInToGoogleAsync(new Google.GoogleSignInRequest()), accent: true, glyph: "\uE77B")
            : ActionButton(Loc.T("接続設定ウィザードを開く…"), ShowGoogleSetupWizardDialog, accent: true, glyph: "\uE8E5");
        open.Margin = new Thickness(16, 0, 0, 0);
        open.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetAutomationId(open, "OpenAccountSettings");
        Grid.SetColumn(open, 2);
        grid.Children.Add(open);
        var card = Card(grid, 10);
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "SignedOutPrompt");
        return card;
    }

    /// <summary>
    /// "保管庫を新規作成" and "既存の保管庫を取り込み" while signed out: offers direct "Google にログイン" when a JSON key
    /// is already registered; otherwise "アカウント設定でログインする…" goes to "アカウント" and returns to <paramref name="from"/>.
    /// </summary>
    private Border SignInRedirectCard(Page from)
    {
        var hasClient = Google.GoogleAuth.HasClient;
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var icon = new TextBlock { Text = "\uE753", FontFamily = IconFont, FontSize = 20, Margin = new Thickness(0, 2, 14, 0), VerticalAlignment = VerticalAlignment.Top };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        grid.Children.Add(icon);
        var text = new StackPanel();
        text.Children.Add(Strong(Loc.T("Google ドライブへのログインが必要です")));
        text.Children.Add(Caption(hasClient
            ? Loc.T("Google ドライブにログインすると、このまま保管庫の作成・取り込みを続けられます。")
            : Loc.T("保管庫の保存先や取り込み元のクラウド アカウントは「アカウント」ページで接続します。ログインが完了するとこのページに戻ります。")));
        var go = hasClient
            ? ActionButton(Loc.T("Google にログイン"), () => _ = SignInToGoogleAsync(new Google.GoogleSignInRequest()), accent: true, glyph: "\uE77B")
            : ActionButton(Loc.T("アカウント設定でログインする…"), () => GoToAccount(from), accent: true, glyph: "\uE77B");
        System.Windows.Automation.AutomationProperties.SetAutomationId(go, "GoToAccountSignIn");
        text.Children.Add(Row(go));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        var card = Card(grid, 10);
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "SignInRedirect");
        return card;
    }

    /// <summary>
    /// "アカウント", opened from <paramref name="from"/> ("保管庫を新規作成" or "既存の保管庫を取り込み"): signing in there
    /// comes back to it (← and the menu on the left work as ever).
    /// </summary>
    private void GoToAccount(Page from)
    {
        // (set first: the page built says where signing in comes back to)
        _returnAfterSignIn = from;
        if (_driveVaultsWindow is { } driveWin) driveWin.Close();
        if (_addVaultWindow is { } addWin) addWin.Close();
        if (_createVaultWindow is { } createWin)
        {
            if (!_creatingVault)
            {
                _createVaultWindow = null;
                _refillCreateVault = null;
            }
            createWin.Close();
        }
        ShowPage(Page.Account);
    }

    /// <summary>The page signing in on "アカウント" comes back to (the page that sent there); null when none.</summary>
    private Page? _returnAfterSignIn;

    /// <summary>The prefix of a Google account's group's key on "保管庫" ("gdrive:" and its address, in lower case), as kept in <see cref="AppSettings.CollapsedAccounts"/>.</summary>
    internal const string GoogleDriveAccountKey = "gdrive";

    /// <summary>The key of the group of the vaults whose Google account is not known yet.</summary>
    internal const string UnresolvedAccountKey = "gdrive-unresolved";

    /// <summary>
    /// A Google account's group's key: "gdrive:" and its address in lower case, the same whether it is signed in or not
    /// (案A: every account by its own key; the "gdrive" of earlier versions, "the account signed in now", means nothing
    /// any more and is not read as any group's).
    /// </summary>
    internal static string AccountKey(string email) => GoogleDriveAccountKey + ":" + VaultCatalog.NormalizedEmail(email);

    /// <summary>The group a vault is shown in: its Google account's (as it resolves), the unresolved one, or another cloud's by its name.</summary>
    internal static string AccountKey(VaultProfile vault) => VaultAccounts.Resolve(vault) switch
    {
        VaultAccount.Bound bound => AccountKey(bound.Session.Email),
        VaultAccount.Waiting waiting => AccountKey(waiting.Session.Email),
        VaultAccount.SignedOut signedOut => AccountKey(signedOut.Identity.Email),
        VaultAccount.Unresolved => UnresolvedAccountKey,
        _ => "provider:" + Vault.VaultStorage.ProviderName(vault.EncryptedFolder)
    };

    /// <summary>Google Drive and an account's address, as one line: "Googleドライブ · someone@example.com" (no brackets).</summary>
    internal static string GoogleDriveWithEmail(string? email) => Loc.F("Google ドライブ · {0}", email ?? "");

    /// <summary>Whether the vault's own Google account is not signed in (another may be): its vault cannot be used now.</summary>
    internal static bool IsOtherAccounts(VaultProfile vault) => VaultAccounts.Resolve(vault) is VaultAccount.SignedOut or VaultAccount.Waiting or VaultAccount.Unresolved;

    /// <summary>What a group's header says of its vaults, folded or not: how many, and how many are unlocked.</summary>
    internal static string AccountGroupSummary(IReadOnlyCollection<VaultProfile> vaults)
    {
        var unlocked = vaults.Count(UnlockedForList);
        return unlocked > 0 ? Loc.F("{0} 個の保管庫（{1} 個解錠中）", vaults.Count, unlocked) : Loc.F("{0} 個の保管庫", vaults.Count);
    }

    /// <summary>
    /// A cloud account's group on "保管庫": a tinted, rounded frame (as Windows 11 Settings groups related cards) whose
    /// header is one button: the chevron, the cloud's icon, the account and, on the right, how many vaults it has and how
    /// many are unlocked (seen folded too). A click folds or unfolds the vaults' cards; which accounts are folded is kept
    /// in <see cref="AppSettings.CollapsedAccounts"/> (every group unfolded at first).
    /// </summary>
    private Border AccountGroup(string key, string title, IReadOnlyCollection<VaultProfile> vaults, Action<StackPanel> fill, Button? headerAction = null, bool dimIcon = false, string? accessibleName = null, string? summaryOverride = null)
    {
        var open = vaults.Count == 0 || !(_settings.CollapsedAccounts ?? []).Contains(key);
        var chevron = new TextBlock { Text = open ? "\uE70D" : "\uE76C", FontFamily = IconFont, FontSize = 12, Opacity = 0.75, Width = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = new TextBlock { Text = "\uE753", FontFamily = IconFont, FontSize = 20, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center, Opacity = dimIcon ? 0.55 : 1 };
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        // (no tooltip: a large one over the header hid the vaults' cards; how CryptDrive talks to Google Drive is said on "アカウント")
        var name = new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        var summary = new TextBlock { Text = summaryOverride ?? AccountGroupSummary(vaults), FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(summary, "AccountGroupSummary");
        var header = new Grid { Background = Brushes.Transparent };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(chevron);
        Grid.SetColumn(icon, 1);
        header.Children.Add(icon);
        Grid.SetColumn(name, 2);
        header.Children.Add(name);
        Grid.SetColumn(summary, 3);
        header.Children.Add(summary);

        // A ToggleButton with a plain template: Tab focus, Space/Enter, the Toggle pattern for screen readers.
        var template = new ControlTemplate(typeof(System.Windows.Controls.Primitives.ToggleButton));
        var templateBorder = new FrameworkElementFactory(typeof(Border));
        templateBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        templateBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        templateBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        templateBorder.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree = templateBorder;
        var toggle = new System.Windows.Controls.Primitives.ToggleButton
        {
            Template = template, Content = header, IsChecked = open, Padding = new Thickness(8, 8, 8, 8),
            Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(toggle, title);
        System.Windows.Automation.AutomationProperties.SetAutomationId(toggle, "AccountGroupToggle");
        var hover = (Brush?)TryFindResource("SubtleFillColorSecondaryBrush") ?? new SolidColorBrush(Color.FromArgb(0x0F, 0, 0, 0));
        toggle.MouseEnter += (_, _) => toggle.Background = hover;
        toggle.MouseLeave += (_, _) => toggle.Background = Brushes.Transparent;

        var body = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = open ? Visibility.Visible : Visibility.Collapsed };
        System.Windows.Automation.AutomationProperties.SetAutomationId(body, "AccountGroupBody");
        fill(body);
        var content = new StackPanel();
        if (headerAction is null) content.Children.Add(toggle);
        else
        {
            // (the button beside the header, outside the fold: pressing it never folds the group)
            var top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition());
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            top.Children.Add(toggle);
            headerAction.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(headerAction, 1);
            top.Children.Add(headerAction);
            content.Children.Add(top);
        }
        content.Children.Add(body);
        var frame = new Border
        {
            Child = content, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 0, 0, 8), BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)(TryFindResource("OverlayCornerRadius") ?? new CornerRadius(8)), Tag = key
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        System.Windows.Automation.AutomationProperties.SetName(frame, accessibleName ?? title);
        // (Checked and Unchecked, not Click: the keyboard, the mouse and a screen reader's Toggle all fold it)
        void Toggled(object sender, RoutedEventArgs e)
        {
            if (!ReferenceEquals(e.OriginalSource, toggle)) return;
            e.Handled = true;
            var nowOpen = toggle.IsChecked == true;
            body.Visibility = nowOpen ? Visibility.Visible : Visibility.Collapsed;
            chevron.Text = nowOpen ? "\uE70D" : "\uE76C";
            // (kept without building the page again: the cards stay as they are, only folded or unfolded;
            // 0-vault accounts always default to expanded on reload)
            if (vaults.Count > 0) SetAccountCollapsed(key, !nowOpen);
            else if ((_settings.CollapsedAccounts ?? []).Contains(key)) SetAccountCollapsed(key, collapsed: false);
            if (nowOpen)
            {
                if (SystemParameters.ClientAreaAnimation)
                    body.BeginAnimation(OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(150))));
                // What just unfolded below the window's edge glides into sight (once its height is known).
                Dispatcher.BeginInvoke(() => GlideIntoView(frame), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }
        toggle.Checked += Toggled;
        toggle.Unchecked += Toggled;
        return frame;
    }

    /// <summary>Keeps whether an account's group on "保管庫" is folded (in the settings file, for the next time too).</summary>
    private void SetAccountCollapsed(string key, bool collapsed)
    {
        try
        {
            _settings = AppSettings.Update(current =>
            {
                var keys = (current.CollapsedAccounts ?? []).Where(item => item != key).ToList();
                if (collapsed) keys.Add(key);
                return current with { CollapsedAccounts = keys };
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // (only how the page is folded: shown as asked, kept next time when the file can be written)
            Console.Error.WriteLine($"Could not save settings.json: {AppLog.Describe(error)}");
            var current = AppSettings.Load();
            var keys = (current.CollapsedAccounts ?? []).Where(item => item != key).ToList();
            if (collapsed) keys.Add(key);
            _settings = current with { CollapsedAccounts = keys };
        }
    }

    /// <summary>
    /// The Google account a vault goes to or is brought in from (案A), as a line of its own: <paramref name="label"/> on the
    /// left and the account in its box on the right: every account signed in ("Google ドライブ · …"), then
    /// "別の Google アカウントを追加・管理…", which opens "アカウント" (the box goes back to the account). The account chosen is
    /// <see cref="_chosenAccount"/> (shared by "保管庫を新規作成" and "既存の保管庫を取り込み"; an empty account's group sets it
    /// before opening them); <paramref name="changed"/> follows another choice.
    /// </summary>
    private Grid CloudAccountChoice(string label, Page from, Action<Google.GoogleAccountSession>? changed = null, bool forCreate = false)
    {
        // The account is an item of data (its words) drawn by a template, not a ready-made element: a box shows an element
        // item as a picture of it (a VisualBrush), and that picture is empty until the list has been opened once (the
        // element is laid out in the list only), so the box would stand blank. The template draws the box and each line
        // of the list on its own, from the first time the page is shown.
        var choice = GuardDropDown(new ComboBox { MinWidth = 280, MaxWidth = 420, ItemTemplate = CloudAccountTemplate() });
        var accounts = Google.GoogleAccounts.Current.ActiveSessions;
        // (a create form keeps the account it was opened with for its lifetime, post-audit §8: that account lost, the box
        // shows none chosen and asks for an explicit choice, never falling back to another one by itself)
        Google.GoogleAccountKey? Current() => forCreate ? _createAccountKey : ChosenAccount()?.Key;
        foreach (var account in accounts) choice.Items.Add(new CloudAccountItem("\uE753", GoogleDriveWithEmail(account.Email), false) { Account = account.Key });
        choice.Items.Add(new CloudAccountItem("\uE710", Loc.T("別の Google アカウントを追加・管理…"), true));
        var index = accounts.ToList().FindIndex(account => account.Key == Current());
        var selected = forCreate ? index : Math.Max(0, index);
        choice.SelectedIndex = selected;
        var pendingAction = false;
        var actionFromKeyboardBrowse = false;
        choice.PreviewKeyDown += (_, e) =>
        {
            actionFromKeyboardBrowse = !choice.IsDropDownOpen &&
                e.Key is System.Windows.Input.Key.Down or System.Windows.Input.Key.Up or System.Windows.Input.Key.PageDown or System.Windows.Input.Key.End;
        };
        void CommitAction()
        {
            pendingAction = false;
            actionFromKeyboardBrowse = false;
            choice.SelectedIndex = selected;
            choice.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
            Dispatcher.BeginInvoke(() => GoToAccount(from));
        }
        choice.DropDownClosed += (_, _) =>
        {
            if (pendingAction && choice.SelectedItem is CloudAccountItem { IsAction: true }) CommitAction();
            else pendingAction = false;
        };
        choice.SelectionChanged += (_, _) =>
        {
            // (the box put back on the account chosen, after "追加・管理…", is no change)
            if (choice.SelectedItem is CloudAccountItem { IsAction: false, Account: { } key } && key != Current() && Google.GoogleAccounts.Current.Find(key) is { IsActive: true } account)
            {
                pendingAction = false;
                actionFromKeyboardBrowse = false;
                if (forCreate)
                {
                    _createAccountKey = key;
                    _createAccountLabel = account.Email;
                    _createParent = null;
                }
                _chosenAccount = key;
                selected = choice.SelectedIndex;
                if (forCreate)
                {
                    changed?.Invoke(account);
                }
                else
                {
                    choice.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
                    if (changed is not null) Dispatcher.BeginInvoke(() => changed(account));
                }
                return;
            }
            if (choice.SelectedItem is not CloudAccountItem { IsAction: true })
            {
                pendingAction = false;
                actionFromKeyboardBrowse = false;
                return;
            }
            if (choice.IsDropDownOpen)
            {
                // Keyboard arrow browsing while open must not jump pages immediately; commit on DropDownClosed (click/Enter).
                pendingAction = true;
                return;
            }
            if (actionFromKeyboardBrowse)
            {
                // Arrow key while closed must not jump to Account page; keep the current account selected.
                actionFromKeyboardBrowse = false;
                choice.SelectedIndex = selected;
                return;
            }
            CommitAction();
        };
        System.Windows.Automation.AutomationProperties.SetName(choice, label);
        System.Windows.Automation.AutomationProperties.SetAutomationId(choice, "CloudAccount");
        var row = new Grid { Margin = new Thickness(0, 4, 0, 4) };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        choice.Margin = new Thickness(12, 0, 0, 0);
        Grid.SetColumn(choice, 1);
        row.Children.Add(choice);
        return row;
    }

    /// <summary>
    /// The account chosen in the boxes (<see cref="CloudAccountChoice"/>), last chosen or set by an account's group; the
    /// first account signed in otherwise; null when none is signed in.
    /// </summary>
    private Google.GoogleAccountSession? ChosenAccount()
    {
        var registry = Google.GoogleAccounts.Current;
        return _chosenAccount is { } key && registry.Find(key) is { IsActive: true } chosen ? chosen : registry.ActiveSessions.FirstOrDefault();
    }

    /// <summary>The Google account chosen for a new vault, a search or a move (null: the first signed in).</summary>
    private Google.GoogleAccountKey? _chosenAccount;

    /// <summary>The line under the account's box while several accounts are signed in: whose Drive is used (null with one).</summary>
    private static TextBlock? AccountChoiceCaption(string text)
    {
        if (Google.GoogleAccounts.Current.ActiveSessions.Count < 2) return null;
        var caption = Caption(text);
        caption.Margin = new Thickness(0, 0, 0, 6);
        System.Windows.Automation.AutomationProperties.SetAutomationId(caption, "CloudAccountCaption");
        return caption;
    }

    /// <summary>
    /// A line of <see cref="CloudAccountChoice"/>'s box: a cloud account (its icon and words), or what opens "アカウント"
    /// (<paramref name="IsAction"/>). Its words are what it reads as (screen readers, the tests).
    /// </summary>
    public sealed record CloudAccountItem(string Glyph, string Text, bool IsAction)
    {
        /// <summary>The account of the line (null for the line that opens "アカウント").</summary>
        public Google.GoogleAccountKey? Account { get; init; }

        public override string ToString() => Text;
    }

    /// <summary>
    /// How a line of <see cref="CloudAccountChoice"/>'s box and list is drawn: its icon (the cloud's in the accent color;
    /// the account settings' for the line that opens "アカウント"), then its words.
    /// </summary>
    private static DataTemplate CloudAccountTemplate()
    {
        var line = new FrameworkElementFactory(typeof(StackPanel));
        line.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        var icon = new FrameworkElementFactory(typeof(TextBlock));
        icon.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(CloudAccountItem.Glyph)));
        icon.SetValue(TextBlock.FontFamilyProperty, IconFont);
        icon.SetValue(TextBlock.FontSizeProperty, 16.0);
        icon.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        icon.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        line.AppendChild(icon);
        var words = new FrameworkElementFactory(typeof(TextBlock));
        words.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding(nameof(CloudAccountItem.Text)));
        words.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        line.AppendChild(words);
        var template = new DataTemplate(typeof(CloudAccountItem)) { VisualTree = line };
        template.Seal();
        return template;
    }

    /// <summary>
    /// One vault in the list, a card that never changes its size (most users have one vault, and use it from here): its
    /// icon, name and place in Google Drive; its state (and, in use, its folder on this PC on a line of its own); what is
    /// done with it (locking or unlocking it, opening it in CryptDrive's explorer or in Windows Explorer, and "設定",
    /// which opens its settings in a small window of their own: <see cref="OpenVaultSettings"/>); then its one everyday
    /// switch, "このPCで自動解錠する" (an unlocked vault is always in Windows Explorer too: there is no switch for that).
    /// </summary>
    private Border VaultRow(VaultProfile vault, IReadOnlyList<VaultProfile> vaults)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new Image { Source = AppIconImage, Width = 32, Height = 32, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top });

        var body = new StackPanel();
        Grid.SetColumn(body, 1);
        body.Children.Add(Strong(vault.Name, 15));
        // (the Google account is the group's title above: the path alone)
        body.Children.Add(VaultPlace(vault, showProvider: !Google.GoogleAccount.IsSignedIn));
        var resolvedAccount = VaultAccounts.Resolve(vault);
        var bound = resolvedAccount is VaultAccount.Bound;
        var accountScope = resolvedAccount is VaultAccount.Bound boundAccount ? VaultCloudStatus.AccountScope(boundAccount.Session) : null;
        if (resolvedAccount is VaultAccount.Bound activeBound
            && Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder)
            && !Vault.VaultStorage.IsRegistered(vault.EncryptedFolder)
            && VaultCloudStatus.NeedsProbe(vault, accountScope, TimeSpan.FromSeconds(10)))
        {
            _ = ProbeVaultCloudPresenceAsync(vault, activeBound.Session);
        }
        var native = bound ? NativeUnlock.CachedNative(vault) : false;
        if (native is null) _ = WarmVaultAsync(vault);
        var usable = native == true;
        var unlocked = NativeUnlock.HasKeyInMemory(vault) || usable && NativeUnlock.IsUnlocked(vault);
        body.Children.Add(VaultState(vault, native, unlocked));
        body.Children.Add(VaultActions(vault, unlocked, usable, () => OpenVaultSettings(vault.Id)));
        grid.Children.Add(body);

        if (usable)
        {
            var below = new StackPanel();
            Grid.SetColumn(below, 1);
            Grid.SetRow(below, 1);
            below.Children.Add(Divider());
            // Changed only while the vault is unlocked; locked, the switch is greyed out and still shows the setting.
            var autoUnlock = ToggleSwitch(NativeUnlock.IsAutoUnlockEnabled(vault), on => { if (NativeUnlock.HasKeyInMemory(vault)) SetAutoUnlock(vault, on); else Refresh(); });
            ConfigureEnabled(autoUnlock, unlocked, AutoUnlockLockedReason);
            System.Windows.Automation.AutomationProperties.SetAutomationId(autoUnlock, "AutoUnlockSwitch");
            below.Children.Add(QuickSetting(Loc.T("このPCで自動解錠する"), null, autoUnlock));
            grid.Children.Add(below);
        }
        var card = Card(grid, 8);
        card.Tag = vault.Id;
        return card;
    }

    // ---------------------------------------------------------------- a vault's settings (a small window of their own)

    /// <summary>The vault's settings window while it is open (null otherwise), and what fills it again.</summary>
    private Window? _vaultSettingsWindow;
    private Action? _refillVaultSettings;
    /// <summary>Turns the open settings window to another vault (null while none is open).</summary>
    private Action<string>? _showVaultSettingsOf;


    /// <summary>
    /// "設定" of a vault's card: the vault's settings in a small window over this one,
    /// so the list of vaults never changes its shape. Only one is open at a time: asked for another vault's (from
    /// CryptDrive's explorer's ⚙, say) while one is open, the open window turns to that vault and comes to the front.
    /// </summary>
    private void OpenVaultSettings(string vaultId)
    {
        if (_vaultSettingsWindow is { } open)
        {
            if (_vaultSettingsId != vaultId && AppSettings.Load().Vaults.Any(vault => vault.Id == vaultId)) _showVaultSettingsOf?.Invoke(vaultId);
            open.Activate();
            return;
        }
        if (BuildVaultSettingsWindow(vaultId) is not { } window) return;
        window.ShowDialog();
    }

    /// <summary>
    /// The width of a vault's settings window: wide enough for its paths and each row's words to sit on one line, so the
    /// window stays short (lower than CryptDrive's window: no scrolling on a usual screen).
    /// </summary>
    internal const double VaultSettingsWidth = 660;

    /// <summary>The room between the sheet and the scroll bar of a vault's settings, while the scroll bar shows.</summary>
    internal const double VaultSettingsScrollGap = 14;

    /// <summary>
    /// The vault's settings window, filled and not shown yet (null when the vault is not in the list): the heading
    /// "保管庫の設定", then one sheet for the one vault (<see cref="VaultSettingsSheet"/>), scrolling inside the window when
    /// the screen is short (the sheet then keeps <see cref="VaultSettingsScrollGap"/> from the scroll bar). Whatever is
    /// changed from it shows at once (a new name at the top of the sheet and in the window's title, and its delete
    /// buttons greyed out while the vault's files are being transferred); taking the vault off the list closes it.
    /// </summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, Task> _usbModeCleanups = new(StringComparer.Ordinal);
    /// <summary>For the tests: the last local sync folder cleanup triggered when switching a vault to virtual USB mode.</summary>
    internal Task LastUsbModeCleanup { get; private set; } = Task.CompletedTask;
    /// <summary>Set by the tray: serializes local SyncFolder leftover cleanup against bridge reconciliation so no CloudFilesProvider reconnects mid-deletion.</summary>
    internal Func<string?, string, Action<CancellationToken>, Task>? RunExclusiveSyncFolderCleanup { get; set; }
    /// <summary>Set by the tray: cooperative cancellation token signaled on app exit.</summary>
    internal CancellationToken ExitToken { get; set; }

    private Task RunSyncFolderCleanupExclusivelyAsync(string? vaultId, string folder, Action<CancellationToken> cleanup) =>
        RunExclusiveSyncFolderCleanup is { } gate
            ? gate(vaultId, folder, cleanup)
            : Task.Run(() => cleanup(CancellationToken.None));

    private static bool UsesVirtualUsb(VaultProfile vault) =>
        TrayApplication.UsesVirtualUsb(vault);

    /// <summary>
    /// Whether <paramref name="vault"/> is currently operating in Virtual USB mode rather than a deferred Explorer Sync
    /// fallback (<see cref="CloudFilesProvider"/> still connected while unsent local files finish uploading).
    /// </summary>
    internal bool EffectivelyUsesVirtualUsb(VaultProfile vault, char? usbLetter = null) =>
        TrayApplication.EffectivelyUsesVirtualUsb(vault, _providerFor(vault.Id) is not null, usbLetter);

    internal Window? BuildVaultSettingsWindow(string vaultId)
    {
        var initialVault = AppSettings.Load().Vaults.FirstOrDefault(vault => vault.Id == vaultId);
        if (initialVault is null) return null;
        var shownId = vaultId;
        var pendingUsbMount = initialVault.UsbDriveMount;
        var pendingCliMode = initialVault.CliMode;
        var pendingUsbLetter = DokanUsbDriveProvider.TryNormalizeLetter(initialVault.UsbDriveLetter)?.ToString() ?? "";
        var pendingUsbAllowOtherSessions = initialVault.UsbAllowOtherSessions;
        Window? settingsWindow = null;

        async Task<bool> ApplyPendingSettingsAsync()
        {
            var settings = AppSettings.Load();
            if (settings.Vaults.FirstOrDefault(v => v.Id == shownId) is not { } vault)
                return true;

            var currentMount = vault.UsbDriveMount;
            var currentCliMode = vault.CliMode;
            var currentLetter = DokanUsbDriveProvider.TryNormalizeLetter(vault.UsbDriveLetter)?.ToString() ?? "";
            var currentAllowOtherSessions = vault.UsbAllowOtherSessions;
            if (pendingCliMode && pendingUsbMount)
                pendingUsbMount = false;
            var mountChanged = pendingUsbMount != currentMount;
            var cliChanged = pendingCliMode != currentCliMode;
            var letterChanged = pendingUsbLetter != currentLetter;
            var sharedChanged = pendingUsbAllowOtherSessions != currentAllowOtherSessions;
            if (!mountChanged && !cliChanged && !letterChanged && !sharedChanged)
            {
                SettingsChanged?.Invoke();
                return true;
            }

            var owner = settingsWindow ?? DialogOwner;
            var wasExplorerSync = !currentMount && !currentCliMode;
            var leavingExplorerSync = wasExplorerSync && (pendingUsbMount || pendingCliMode);

            if (leavingExplorerSync)
            {
                if (!await IdleOrToldAsync(vault, owner))
                    return false;

                var folder = vault.SyncFolder;
                var localOnly = VaultCatalog.LocalOnlyFolders(vault);
                VaultCatalog.RenamedFolderSnapshot? snapshot = null;
                if (folder.Length > 0 && Directory.Exists(folder))
                    snapshot = await Task.Run(() => VaultCatalog.SnapshotRenamedFolder(folder, localOnly, vaultId: vault.Id, stop: ExitToken));
                if (ExitToken.IsCancellationRequested)
                    return false;

                var targetUsb = pendingUsbMount;
                var targetCli = pendingCliMode;
                if (!Save(current => current with
                {
                    Vaults = current.Vaults.Select(item => item.Id == vault.Id
                        ? item with { UsbDriveMount = targetUsb, CliMode = targetCli, UsbDriveLetter = pendingUsbLetter, UsbAllowOtherSessions = pendingUsbAllowOtherSessions }
                        : item).ToList()
                }))
                    return false;

                if (folder.Length > 0 && snapshot is not null)
                {
                    var settled = BridgesSettled?.Invoke() ?? Task.CompletedTask;
                    var cleanupTask = Task.Run(async () =>
                    {
                        try { await settled.WaitAsync(TimeSpan.FromMinutes(1)); }
                        catch (Exception error)
                        {
                            Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: bridges did not settle before sync folder cleanup: {AppLog.Describe(error)}");
                            return;
                        }
                        if (!await ReleasedByExplorerAsync(vault, includeVirtualUsb: false))
                        {
                            Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: Explorer still holds sync folder; skipping sync folder cleanup.");
                            return;
                        }
                        await RunSyncFolderCleanupExclusivelyAsync(vault.Id, folder, ct =>
                        {
                            var latest = AppSettings.Load();
                            if (latest.Unread) return;
                            var latestVault = latest.Vaults.FirstOrDefault(item => item.Id == vault.Id);
                            if (latestVault is null || (!latestVault.UsbDriveMount && !latestVault.CliMode)) return;
                            var fullFolder = Normalize(folder);
                            var claimedByOther = latest.Vaults.Any(other =>
                                other.Id != vault.Id && other.SyncFolder.Length > 0
                                && Normalize(other.SyncFolder).Equals(fullFolder, StringComparison.OrdinalIgnoreCase));
                            if (!claimedByOther
                                && !Windows.ShellSyncRootRegistration.IsRegistered(folder)
                                && _providerFor(vault.Id) is null
                                && !_providers().Any(active => Normalize(active.Root).Equals(fullFolder, StringComparison.OrdinalIgnoreCase))
                                && Windows.VaultFilesInUse.FindInDirectory(folder, localOnly, ct) is null
                                && !ct.IsCancellationRequested)
                            {
                                try
                                {
                                    VaultCatalog.RemoveRenamedLeftover(folder, snapshot, ct);
                                    if (!ct.IsCancellationRequested && !Directory.Exists(folder))
                                    {
                                        Windows.LockedExplorerFolder.TakeHiddenMark(folder);
                                        Windows.SyncState.ForgetRecordsOf(folder, vault.Id);
                                    }
                                }
                                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                                {
                                    Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: could not clean up local sync folder: {AppLog.Describe(error)}");
                                }
                            }
                        });
                    });
                    _usbModeCleanups[vault.Id] = cleanupTask;
                    LastUsbModeCleanup = cleanupTask;
                }
                return true;
            }

            if (mountChanged || cliChanged)
            {
                if (!await IdleOrToldAsync(vault, owner, checkUnsentSyncFolder: false))
                    return false;
                if (_usbModeCleanups.TryGetValue(vault.Id, out var pendingCleanup))
                {
                    try { await pendingCleanup.WaitAsync(TimeSpan.FromMinutes(1)); }
                    catch (Exception) { }
                }
                var targetUsb = pendingUsbMount;
                var targetCli = pendingCliMode;
                return Save(current => current with
                {
                    Vaults = current.Vaults.Select(item => item.Id == vault.Id
                        ? item with { UsbDriveMount = targetUsb, CliMode = targetCli, UsbDriveLetter = pendingUsbLetter, UsbAllowOtherSessions = pendingUsbAllowOtherSessions }
                        : item).ToList()
                });
            }

            if (currentMount && !await IdleOrToldAsync(vault, owner))
                return false;
            return Save(current => current with
            {
                Vaults = current.Vaults.Select(item => item.Id == vault.Id
                    ? item with { UsbDriveLetter = pendingUsbLetter, UsbAllowOtherSessions = pendingUsbAllowOtherSessions }
                    : item).ToList()
            });
        }

        var window = Dialogs.Panel(DialogOwner, Loc.T("保管庫の設定"), VaultSettingsWidth, out var body, out var heading,
            buttonText: Loc.T("OK（設定を適用）"), onConfirmAsync: ApplyPendingSettingsAsync, buttonAutomationId: "VaultSettingsApplyButton");
        settingsWindow = window;
        window.MaxHeight = Math.Max(320, ModernChrome.WorkAreaOf(window).Height - 2 * ScreenMargin);
        // (never taller than the screen: the heading and confirm button stay, the sheet scrolls between them)
        var inner = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = inner, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0)
        };
        // The scroll bar, when it shows, never touches the sheet: it makes room for it, and takes the whole width again without it.
        // (a descriptor's handler is held by WPF for good: taken off when the window closes, or every window opened stays in memory, neon H-06)
        var scrollBarShown = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, typeof(ScrollViewer));
        EventHandler followScrollBar = (_, _) => inner.Margin = VaultSettingsInnerMargin(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible);
        scrollBarShown.AddValueChanged(scroll, followScrollBar);
        window.Closed += (_, _) => scrollBarShown.RemoveValueChanged(scroll, followScrollBar);
        inner.Margin = VaultSettingsInnerMargin(false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "VaultSettingsScroll");
        body.Children.Add(scroll);
        heading.Margin = new Thickness(0, 0, 0, 4);
        var wasBusy = false;
        void Fill()
        {
            var settings = AppSettings.Load();
            if (settings.Vaults.FirstOrDefault(vault => vault.Id == shownId) is not { } vault)
            {
                if (window.IsVisible) window.Close();
                return;
            }
            // (the heading says what the window is; which vault, the sheet's own top says, large)
            heading.Text = Loc.T("保管庫の設定");
            window.Title = Loc.F("保管庫の設定 - {0}", vault.Name);
            wasBusy = IsVaultBusyWithTransfers(vault.Id);
            inner.Children.Clear();
            inner.Children.Add(VaultSettingsSheet(vault, settings.Vaults, IsUsable(vault),
                pendingUsbMount, pendingCliMode, pendingUsbLetter, pendingUsbAllowOtherSessions,
                isChecked => pendingUsbMount = isChecked,
                isChecked => pendingCliMode = isChecked,
                letter => pendingUsbLetter = letter,
                isChecked => pendingUsbAllowOtherSessions = isChecked));
        }
        Fill();
        var checkingDokanOnActivate = false;
        window.Activated += (_, _) =>
        {
            if (checkingDokanOnActivate) return;
            checkingDokanOnActivate = true;
            window.Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.ApplicationIdle, async () =>
            {
                try
                {
                    while (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed
                           || System.Windows.Input.Mouse.RightButton == System.Windows.Input.MouseButtonState.Pressed)
                        await Task.Delay(50);
                    if (window.IsVisible)
                        await Task.Run(() => _ = Windows.DokanUsbDriveProvider.IsDriverInstalled);
                }
                finally { checkingDokanOnActivate = false; }
            });
        };
        _vaultSettingsWindow = window;
        _vaultSettingsId = vaultId;
        _refillVaultSettings = Fill;
        _checkVaultSettingsTransfers = () => { if (IsVaultBusyWithTransfers(shownId) != wasBusy) Fill(); };
        _showVaultSettingsOf = id =>
        {
            shownId = id;
            _vaultSettingsId = id;
            var switched = AppSettings.Load().Vaults.FirstOrDefault(vault => vault.Id == id);
            pendingUsbMount = switched?.UsbDriveMount ?? false;
            pendingCliMode = switched?.CliMode ?? false;
            pendingUsbLetter = DokanUsbDriveProvider.TryNormalizeLetter(switched?.UsbDriveLetter)?.ToString() ?? "";
            pendingUsbAllowOtherSessions = switched?.UsbAllowOtherSessions ?? false;
            Fill();
            scroll.ScrollToTop();
        };
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_vaultSettingsWindow, window)) return;
            _vaultSettingsWindow = null;
            _vaultSettingsId = null;
            _refillVaultSettings = null;
            _checkVaultSettingsTransfers = null;
            _showVaultSettingsOf = null;
        };
        return window;
    }

    /// <summary>The room the sheet of a vault's settings leaves on its right: <see cref="VaultSettingsScrollGap"/> while the scroll bar shows.</summary>
    internal static Thickness VaultSettingsInnerMargin(bool scrollBarShown) => new(0, 0, scrollBarShown ? VaultSettingsScrollGap : 0, 0);

    /// <summary>The vault whose settings window is open, and a closure checking whether its transfer busy state changed.</summary>
    private string? _vaultSettingsId;
    private Action? _checkVaultSettingsTransfers;

    /// <summary>Once a second: the open settings window is filled again when its vault's transfers start or end (its delete buttons follow).</summary>
    private void RefreshVaultSettingsWhenTransfersChange() => _checkVaultSettingsTransfers?.Invoke();

    /// <summary>For the tests: the vault's settings window that was built, closed again (as "閉じる" does).</summary>
    internal void CloseVaultSettingsForTesting()
    {
        _vaultSettingsWindow?.Close();
        _vaultSettingsWindow = null;
        _vaultSettingsId = null;
        _refillVaultSettings = null;
        _checkVaultSettingsTransfers = null;
        _showVaultSettingsOf = null;
    }

    /// <summary>For the tests: the vault whose settings window is open (null when none is).</summary>
    internal string? OpenVaultSettingsIdForTesting => _vaultSettingsId;

    /// <summary>For the tests: asks for a vault's settings as "設定" and CryptDrive's explorer's ⚙ do (with one open, it turns to that vault).</summary>
    internal void OpenVaultSettingsForTesting(string vaultId) => OpenVaultSettings(vaultId);

    /// <summary>What the vault's folder name is: the name of its own folder in Google Drive (and of its Explorer folder).</summary>
    internal static string VaultFolderNameLabel => Loc.T("保管庫フォルダー名");

    /// <summary>Under <see cref="VaultFolderNameLabel"/>: the name of the vault folder created in Google Drive.</summary>
    internal static string VaultFolderNameNote => Loc.T("Google ドライブに作成される保管庫フォルダーの名前です。");

    /// <summary>Why the delete buttons of a vault's settings are greyed out while its files are being transferred.</summary>
    internal static string TransferBlockedReason => Loc.T("ファイルの転送・アップロードが終わるまで実行できません");

    /// <summary>
    /// A vault's settings as one sheet, framed as a cloud account's group on "保管庫" is (everything in the frame belongs
    /// to this one vault):
    /// <list type="bullet">
    /// <item>at the top, which vault it is: its icon, its name large, its state ("解錠中" / "ロック中"), and
    /// "名前を変更する…" on the right (the name is its folder's in Google Drive, said on the pointer); "いちばん上に移す"
    /// and moving it into the CryptDrive folder under it, when they apply;</item>
    /// <item>where it is, one short line each (plain words, not selectable: no caret, no underline when clicked): the
    /// cloud account, the place in Google Drive, the folder on this PC (what is kept there, on the pointer); a right
    /// click on them opens no menu;</item>
    /// <item>two slim cards inside the frame: the password and the recovery key (a vault that can be opened here), then
    /// taking it off this PC and deleting it for good (the same plain rows, only the deleting button's words red; both greyed
    /// out while its files are being transferred, <see cref="TransferBlockedReason"/>, with one small line saying so);</item>
    /// <item>virtual USB drive settings (optional Dokan Library v2 integration; sub-options stay visible and grayed out when turned off so the window never changes size).</item>
    /// </list>
    /// </summary>
    private Border VaultSettingsSheet(VaultProfile vault, IReadOnlyList<VaultProfile> vaults, bool usable,
        bool pendingUsbMount, bool pendingCliMode, string pendingUsbLetter, bool pendingUsbAllowOtherSessions,
        Action<bool> onUsbMountChanged, Action<bool> onCliModeChanged, Action<string> onUsbLetterChanged, Action<bool> onUsbAllowOtherSessionsChanged)
    {
        var sheet = new StackPanel();

        // ---- which vault: icon, name, state, and renaming it
        var identity = new Grid();
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.ColumnDefinitions.Add(new ColumnDefinition());
        identity.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        identity.Children.Add(new Image { Source = AppIconImage, Width = 32, Height = 32, Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
        var who = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        var name = new TextBlock { Text = vault.Name, FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        // (the whole name on the pointer only when it is cut short with "…": otherwise nothing shows over it)
        name.ToolTipOpening += (_, e) => { if (!IsTrimmed(name)) e.Handled = true; };
        name.ToolTip = vault.Name;
        System.Windows.Automation.AutomationProperties.SetAutomationId(name, "VaultSettingsName");
        who.Children.Add(name);
        var stateBadge = VaultStateBadge(vault);
        stateBadge.Margin = new Thickness(0, 1, 0, 0);
        who.Children.Add(stateBadge);
        Grid.SetColumn(who, 1);
        identity.Children.Add(who);
        var rename = InlineButton(Loc.T("名前を変更する…"), () => Rename(vault));
        // (its right edge in line with the buttons of the cards below: their padding (12) and border (1) inside the sheet)
        rename.Margin = new Thickness(12, 0, 13, 0);
        rename.VerticalAlignment = VerticalAlignment.Center;
        rename.ToolTip = VaultFolderNameNote;
        rename.IsEnabled = !IsMutatingVault;
        System.Windows.Automation.AutomationProperties.SetAutomationId(rename, "RenameVaultButton");
        Grid.SetColumn(rename, 2);
        identity.Children.Add(rename);
        sheet.Children.Add(identity);

        // ---- where it is
        var meta = new Grid { Margin = new Thickness(44, 2, 0, 0) };
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        meta.ColumnDefinitions.Add(new ColumnDefinition());
        System.Windows.Automation.AutomationProperties.SetAutomationId(meta, "VaultSettingsInfo");
        // Plain words that do not react to the pointer at all (owner, 2026-12-05): no tooltip, no hover, nothing to click.
        meta.IsHitTestVisible = false;
        // (the vault's own account: another account's vault is not shown with the one signed in now, neon L-01)
        var account = VaultAccounts.Resolve(vault) switch
        {
            VaultAccount.NotGoogle => Vault.VaultStorage.ProviderName(vault.EncryptedFolder),
            VaultAccount.Bound bound => GoogleDriveWithEmail(bound.Session.Email),
            VaultAccount.Waiting waiting => GoogleDriveWithEmail(waiting.Session.Email),
            VaultAccount.SignedOut signedOut => GoogleDriveWithEmail(signedOut.Identity.Email),
            _ => Loc.T("Google ドライブ（ログインしていません）")
        };
        InfoLine("\uE753", null, account, "VaultInfoAccount", Loc.T("クラウド アカウント"), null);
        InfoLine("\uE8B7", Loc.T("Google ドライブ"), vault.DrivePath.Length > 0 ? vault.DrivePath : "—", "VaultInfoDrivePath", Loc.T("Google ドライブ上の場所"), null);
        var mountedLetter = DokanUsbDriveProvider.MountedLetterFor(vault.Id);
        if (vault.CliMode)
        {
            InfoLine("\uE756", Loc.T("このPC"), Loc.T("CLI 専用モード（エクスプローラー非表示・ローカル容量 0）"), "VaultInfoSyncFolder", Loc.T("このPCのフォルダー"), null);
        }
        else if (EffectivelyUsesVirtualUsb(vault, mountedLetter))
        {
            var usbLocation = mountedLetter is { } letter ? $"{letter}:\\" : Loc.T("仮想 USB ドライブ（解錠時にマウント）");
            InfoLine("\uE7F4", Loc.T("このPC"), usbLocation, "VaultInfoSyncFolder", Loc.T("このPCのフォルダー"),
                Loc.T("PC のローカル ストレージを一切使わず、メモリ経由で外付け USB メモリのように直接読み書きします。"));
        }
        else if (vault.SyncFolder.Length > 0)
            InfoLine("\uE7F4", Loc.T("このPC"), ShownFolder(vault.SyncFolder), "VaultInfoSyncFolder", Loc.T("このPCのフォルダー"),
                Loc.T("開いたファイルと「常に保持する」にしたファイルだけがこのPCに保存されます。"));
        sheet.Children.Add(meta);

        // ---- moving it, when that applies (small, under where it is)
        var moves = new WrapPanel { Margin = new Thickness(44, 2, 0, 0) };
        void Move(string text, Action click)
        {
            var button = ActionButton(text, click);
            button.Padding = new Thickness(10, 2, 10, 2);
            button.FontSize = 11.5;
            button.Margin = new Thickness(0, 0, 6, 0);
            button.IsEnabled = !IsMutatingVault;
            moves.Children.Add(button);
        }
        var index = vaults.ToList().FindIndex(item => item.Id == vault.Id);
        if (index > 0)
            Move(Loc.T("いちばん上に移す"), () =>
            {
                if (IsMutatingVault) return;
                Save(current => current with
                {
                    Vaults = current.Vaults.Where(item => item.Id == vault.Id).Concat(current.Vaults.Where(item => item.Id != vault.Id)).ToList()
                });
            });
        // A vault at My Drive's top level can be moved into its CryptDrive folder.
        if (Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder) && vault.DrivePath.Count(c => c == '/') == 2 && vault.DrivePath.StartsWith("/My Drive/", StringComparison.Ordinal))
            Move(Loc.F("「{0}」フォルダーへ移す", VaultCatalog.CloudFolderName), () => MoveIntoDriveCloudFolder(vault));
        if (moves.Children.Count > 0) sheet.Children.Add(moves);

        // ---- the two slim cards inside the frame
        Border SheetDivider()
        {
            var divider = Divider();
            divider.Margin = new Thickness(0);
            return divider;
        }
        static Grid SheetQuickSetting(string title, string? description, UIElement control)
        {
            var row = QuickSetting(title, description, control);
            row.Margin = new Thickness(0);
            row.MinHeight = 24;
            if (row.Children[0] is StackPanel textPanel && textPanel.Children.Count > 1 && textPanel.Children[1] is TextBlock caption)
            {
                caption.FontSize = 11;
                caption.Margin = new Thickness(0, 0, 0, 0);
            }
            return row;
        }
        StackPanel InnerCard(string automationId)
        {
            var rows = new StackPanel { Background = Brushes.Transparent };
            var card = Card(rows, 0);
            card.Padding = new Thickness(12, 0, 12, 0);
            card.Margin = new Thickness(0, 3, 0, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(card, automationId);
            sheet.Children.Add(card);
            return rows;
        }
        // The sheet's buttons on the right, one width for all of them (as Windows 11's Settings; see EqualizeWidths).
        var sheetButtons = new List<FrameworkElement> { rename };
        Button Add(StackPanel rows, string title, string? description, string action, Action click)
        {
            if (rows.Children.Count > 0) rows.Children.Add(SheetDivider());
            var button = InlineButton(action, click);
            sheetButtons.Add(button);
            rows.Children.Add(SheetQuickSetting(title, description, button));
            return button;
        }
        if (usable)
        {
            var security = InnerCard("VaultSettingsSecurity");
            Add(security, Loc.T("パスワード"), null, Loc.T("パスワードを変更する…"), () => ChangePassword(vault));
            // (the password is asked every time, also while the vault is unlocked: see ShowRecoveryKey)
            Add(security, Loc.T("回復キー"), null, Loc.T("回復キーを表示する…"), () => ShowRecoveryKey(vault));
        }
        {
            var experimental = InnerCard("VaultSettingsExperimental");
            var driverInstalled = DokanUsbDriveProvider.IsDriverInstalled;
            var activeLetter = DokanUsbDriveProvider.MountedLetterFor(vault.Id);
            var usbDescription = driverInstalled
                ? Loc.T("仮想ドライブ ライブラリ（Dokan）を使い、PC のローカル ストレージを一切消費せず Google ドライブを外付け USB メモリのように D ドライブや Z ドライブなどとして直接使えます（通常の同期フォルダーから切り替わります）。")
                : Loc.T("PC のローカル ストレージを一切使わず、Google ドライブを外付け USB メモリのように D ドライブや Z ドライブなどとして直接使えます。※この機能にはオープンソースの仮想ドライブ ライブラリ「Dokan」の別途インストールが必要です（標準のエクスプローラー連携はこのアプリ単体で使えます）。");
            var subOptionDisabledReason = Loc.T("「仮想 USB ドライブとしてマウント」をオンにすると設定できます");
            Action<bool>? updateUsbSubOptionsEnabled = null;
            System.Windows.Controls.Primitives.ToggleButton? usbToggle = null;
            System.Windows.Controls.Primitives.ToggleButton? cliToggle = null;
            usbToggle = ToggleSwitch(pendingUsbMount, isChecked =>
            {
                if (isChecked && !DokanUsbDriveProvider.IsDriverInstalled)
                {
                    usbToggle!.IsChecked = false;
                    return;
                }
                usbToggle!.IsChecked = isChecked;
                onUsbMountChanged(isChecked);
                if (isChecked)
                {
                    onCliModeChanged(false);
                    if (cliToggle is not null && cliToggle.IsChecked == true)
                        cliToggle.IsChecked = false;
                }
                if (!DokanUsbDriveProvider.IsDriverInstalled)
                    ConfigureEnabled(usbToggle, isChecked, Loc.T("Dokan Library（v2）を別途インストールすると有効化できます"));
                updateUsbSubOptionsEnabled?.Invoke(isChecked);
            });
            System.Windows.Automation.AutomationProperties.SetAutomationId(usbToggle, "UsbDriveMountToggle");
            ConfigureEnabled(usbToggle, driverInstalled || pendingUsbMount, Loc.T("Dokan Library（v2）を別途インストールすると有効化できます"));
            experimental.Children.Add(SheetQuickSetting(
                Loc.T("仮想 USB ドライブとしてマウント"),
                usbDescription,
                usbToggle));

            if (!driverInstalled)
            {
                experimental.Children.Add(SheetDivider());
                var openDokan = ExternalLinkInlineButton(Loc.T("Dokan 公式ページを開く"), DokanUsbDriveProvider.OfficialReleasesUrl);
                System.Windows.Automation.AutomationProperties.SetAutomationId(openDokan, "OpenDokanDownloadButton");
                experimental.Children.Add(SheetQuickSetting(
                    Loc.T("Dokan Library（オープンソース仮想ドライブ）"),
                    Loc.T("開いたページ一番上の「Assets」欄から「DokanSetup.exe」をダウンロードして実行してください。インストール後は PC の再起動なしですぐに使えます。"),
                    openDokan));
            }
            else
            {
                var usbSubOptions = new StackPanel();
                System.Windows.Automation.AutomationProperties.SetAutomationId(usbSubOptions, "UsbDriveSubOptions");

                usbSubOptions.Children.Add(SheetDivider());
                var letterCombo = GuardDropDown(new FittedComboBox());
                System.Windows.Automation.AutomationProperties.SetAutomationId(letterCombo, "UsbDriveLetterCombo");
                System.Windows.Automation.AutomationProperties.SetName(letterCombo, Loc.T("割り当てるドライブ文字"));
                letterCombo.Items.Add(new ComboBoxItem { Content = Loc.T("自動（Z: から空き文字）"), Tag = "" });
                for (var c = 'Z'; c >= 'D'; c--)
                    letterCombo.Items.Add(new ComboBoxItem { Content = $"{c}:", Tag = c.ToString() });
                letterCombo.SelectedItem = letterCombo.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == pendingUsbLetter) ?? letterCombo.Items[0];
                letterCombo.SelectionChanged += (_, _) =>
                {
                    if (letterCombo.SelectedItem is not ComboBoxItem { Tag: string tag }) return;
                    onUsbLetterChanged(tag);
                };

                var letterControls = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                letterControls.Children.Add(letterCombo);
                Button? openUsb = null;
                if (activeLetter is { } mounted)
                {
                    openUsb = InlineButton(Loc.F("{0}: を開く", mounted), () => AppIcon.OpenInExplorer($"{mounted}:\\"));
                    openUsb.Padding = new Thickness(10, 4, 10, 4);
                    openUsb.MinWidth = 0;
                    openUsb.Margin = new Thickness(8, 0, 0, 0);
                    System.Windows.Automation.AutomationProperties.SetAutomationId(openUsb, "OpenUsbDriveButton");
                    letterControls.Children.Add(openUsb);
                }
                var letterRow = SheetQuickSetting(Loc.T("割り当てるドライブ文字"), null, letterControls);
                usbSubOptions.Children.Add(letterRow);

                usbSubOptions.Children.Add(SheetDivider());
                System.Windows.Controls.Primitives.ToggleButton? sharedToggle = null;
                sharedToggle = ToggleSwitch(pendingUsbAllowOtherSessions, isChecked =>
                {
                    sharedToggle!.IsChecked = isChecked;
                    onUsbAllowOtherSessionsChanged(isChecked);
                });
                System.Windows.Automation.AutomationProperties.SetAutomationId(sharedToggle, "UsbAllowOtherSessionsToggle");
                var sharedRow = SheetQuickSetting(
                    Loc.T("サンドボックス・バックグラウンド サービスからのアクセスを許可"),
                    Loc.T("隔離された開発ツールや Windows サービスからもこのドライブ文字にアクセスできるようにします（共用 PC ではオフ推奨）。"),
                    sharedToggle);
                usbSubOptions.Children.Add(sharedRow);

                void UpdateUsbSubOptionsEnabled(bool enabled)
                {
                    ConfigureEnabled(letterCombo, enabled, subOptionDisabledReason);
                    if (openUsb is not null)
                        ConfigureEnabled(openUsb, enabled, subOptionDisabledReason);
                    ConfigureEnabled(sharedToggle, enabled, subOptionDisabledReason);
                    letterRow.Children[0].Opacity = enabled ? 1.0 : DisabledOpacity;
                    sharedRow.Children[0].Opacity = enabled ? 1.0 : DisabledOpacity;
                }
                updateUsbSubOptionsEnabled = UpdateUsbSubOptionsEnabled;
                UpdateUsbSubOptionsEnabled(pendingUsbMount);

                experimental.Children.Add(usbSubOptions);
            }

            experimental.Children.Add(SheetDivider());
            cliToggle = ToggleSwitch(pendingCliMode, isChecked =>
            {
                cliToggle!.IsChecked = isChecked;
                onCliModeChanged(isChecked);
                if (isChecked)
                {
                    onUsbMountChanged(false);
                    if (usbToggle is not null && usbToggle.IsChecked == true)
                        usbToggle.IsChecked = false;
                    updateUsbSubOptionsEnabled?.Invoke(false);
                }
            });
            System.Windows.Automation.AutomationProperties.SetAutomationId(cliToggle, "CliModeToggle");
            experimental.Children.Add(SheetQuickSetting(
                Loc.T("CLI・自動バックアップ専用モード（エクスプローラー非表示）"),
                Loc.T("Windows エクスプローラーの左サイドバーから非表示にし（ローカル容量 0・追加ドライバー不要）、この保管庫のみ CryptDrive.exe コマンドラインからの暗号化読み書きを許可します（「CryptDriveで開く」からはいつでも閲覧できます）。"),
                cliToggle));
        }
        var busy = IsVaultBusyWithTransfers(vault.Id);
        var canMutate = !busy && !IsMutatingVault;
        var danger = InnerCard("VaultSettingsDanger");
        var remove = Add(danger, Loc.T("一覧から削除（Google ドライブには残す）"),
            Loc.T("Google ドライブ上は残し、このPCの一覧とフォルダーを削除"), Loc.T("一覧から削除する…"), () => Remove(vault));
        System.Windows.Automation.AutomationProperties.SetAutomationId(remove, "RemoveVaultButton");
        ConfigureEnabled(remove, canMutate, busy ? TransferBlockedReason : null);
        // (a vault in Google Drive, opened here: deleting it is guarded by its password and typed words; only its button is red)
        if (usable)
        {
            var delete = Add(danger, Loc.T("保管庫の削除（Google ドライブのごみ箱へ移動）"),
                Loc.T("Google ドライブのごみ箱へ移し、このPCのデータもすべて削除"), Loc.T("保管庫を削除する…"), () => DeleteVault(vault));
            System.Windows.Automation.AutomationProperties.SetAutomationId(delete, "DeleteVaultButton");
            // (greyed out while the vault's files move, as any other button; red once it can be pressed)
            ConfigureEnabled(delete, canMutate, busy ? TransferBlockedReason : null);
            if (canMutate) PaintDanger(delete);
        }
        // (reserve one line under the danger actions with Visibility.Hidden when idle so standard SizeToContent.Height stays height-invariant)
        var waits = Caption(Loc.T("※ファイルの転送やアップロードが完了するまで、どちらも実行できません。"));
        waits.FontSize = 11;
        waits.Margin = new Thickness(0);
        waits.Visibility = busy ? Visibility.Visible : Visibility.Hidden;
        System.Windows.Automation.AutomationProperties.SetAutomationId(waits, "DangerTransferNote");
        danger.Children.Add(waits);
        EqualizeWidths([.. sheetButtons]);

        var frame = new Border
        {
            Child = sheet, Padding = new Thickness(12, 3, 12, 3), BorderThickness = new Thickness(1),
            CornerRadius = (CornerRadius)(TryFindResource("OverlayCornerRadius") ?? new CornerRadius(8))
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        frame.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(frame, "VaultSettingsSheet");
        System.Windows.Automation.AutomationProperties.SetName(frame, Loc.F("「{0}」の設定", vault.Name));
        return frame;

        // One line: an icon, what it is (quiet, when it says more than the value), and its value (plain words, not
        // selectable: a click shows no caret or underline; cut with "…" when long; the whole value and what it is on the
        // pointer). A right click opens no menu.
        void InfoLine(string glyph, string? label, string value, string automationId, string name, string? note)
        {
            meta.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var row = meta.RowDefinitions.Count - 1;
            var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 12.5, Opacity = 0.75, Margin = new Thickness(0, 2, 8, 0), VerticalAlignment = VerticalAlignment.Top };
            Grid.SetRow(icon, row);
            meta.Children.Add(icon);
            var box = new TextBlock
            {
                Text = value, Margin = new Thickness(0), TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 12, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
            };
            // (what it is, and what is kept there, said to screen readers: nothing shows on the pointer)
            System.Windows.Automation.AutomationProperties.SetName(box, name);
            System.Windows.Automation.AutomationProperties.SetHelpText(box, note is null ? value : value + " — " + note);
            System.Windows.Automation.AutomationProperties.SetAutomationId(box, automationId);
            Grid.SetRow(box, row);
            if (label is null)
            {
                Grid.SetColumn(box, 1);
                Grid.SetColumnSpan(box, 2);
            }
            else
            {
                var what = new TextBlock { Text = label, FontSize = 12, Opacity = 0.65, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Top };
                Grid.SetRow(what, row);
                Grid.SetColumn(what, 1);
                meta.Children.Add(what);
                Grid.SetColumn(box, 2);
            }
            meta.Children.Add(box);
        }
    }

    /// <summary>
    /// The vault's state as a small badge under its name in its settings: a green dot and "解錠中", or a grey padlock and
    /// "ロック中".
    /// </summary>
    private static Border VaultStateBadge(VaultProfile vault)
    {
        var unlocked = UnlockedForList(vault);
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        FrameworkElement mark = unlocked
            ? new System.Windows.Shapes.Ellipse { Width = 7, Height = 7, Fill = (Brush)new BrushConverter().ConvertFromString("#16A34A")! }
            : new TextBlock { Text = "\uE72E", FontFamily = IconFont, FontSize = 10, Foreground = (Brush)new BrushConverter().ConvertFromString("#9CA3AF")! };
        mark.Margin = new Thickness(0, 0, 5, 0);
        mark.VerticalAlignment = VerticalAlignment.Center;
        line.Children.Add(mark);
        line.Children.Add(new TextBlock { Text = unlocked ? Loc.T("解錠中") : Loc.T("ロック中"), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
        var badge = new Border
        {
            Child = line, Padding = new Thickness(8, 1, 9, 2), Margin = new Thickness(0, 3, 0, 0), CornerRadius = new CornerRadius(9),
            HorizontalAlignment = HorizontalAlignment.Left, BorderThickness = new Thickness(1)
        };
        badge.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(badge, "VaultStateBadge");
        // (a plain mark: nothing happens under the pointer)
        badge.IsHitTestVisible = false;
        return badge;
    }

    /// <summary>Whether a one-line text is cut short with "…" now (its words wider than the room it has).</summary>
    internal static bool IsTrimmed(TextBlock text)
    {
        if (text.ActualWidth <= 0) return false;
        var typeface = new Typeface(text.FontFamily, text.FontStyle, text.FontWeight, text.FontStretch);
        var formatted = new FormattedText(text.Text, System.Globalization.CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, typeface, text.FontSize,
            Brushes.Black, VisualTreeHelper.GetDpi(text).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace > text.ActualWidth + 0.5;
    }

    /// <summary>The red of what cannot be undone (Windows 11's critical colour), as the words of the light look.</summary>
    internal static readonly Color DangerColor = Color.FromRgb(0xC4, 0x2B, 0x1C);

    /// <summary>The red of a deleting button's words: Windows 11's critical red when light, a softer one that reads on dark.</summary>
    internal static Color DangerTextColor(bool dark) => dark ? Color.FromRgb(0xF8, 0x71, 0x71) : DangerColor;

    /// <summary>
    /// A button that deletes for good, as Windows 11 Settings draws one: the theme's usual button (its background and
    /// outline, nothing that makes it look like the main button), with only its words in a quiet red
    /// (<see cref="DangerTextColor"/>); under the pointer and while pressed, a faint red wash and a reddish outline.
    /// Greyed out, it takes the disabled look of any other button.
    /// </summary>
    internal static void PaintDanger(Button button)
    {
        var red = DangerTextColor(ModernChrome.IsDark());
        SolidColorBrush Brush(byte alpha)
        {
            var brush = new SolidColorBrush(Color.FromArgb(alpha, red.R, red.G, red.B));
            brush.Freeze();
            return brush;
        }
        button.ClearValue(Control.BackgroundProperty);
        button.ClearValue(Control.BorderBrushProperty);
        button.Foreground = Brush(0xFF);
        // (the Fluent theme's button takes these for the pointer over it and for pressing it)
        button.Resources["ButtonForegroundPointerOver"] = Brush(0xFF);
        button.Resources["ButtonBackgroundPointerOver"] = Brush(0x22);
        button.Resources["ButtonBorderBrushPointerOver"] = Brush(0x66);
        button.Resources["ButtonForegroundPressed"] = Brush(0xD0);
        button.Resources["ButtonBackgroundPressed"] = Brush(0x33);
        button.Resources["ButtonBorderBrushPressed"] = Brush(0x80);
    }

    /// <summary>
    /// Local offline sync folder shown in remove/delete summaries: returned when <see cref="VaultProfile.SyncFolder"/>
    /// is configured and either the vault is not effectively in Virtual USB mode (including deferred Explorer Sync
    /// fallback) or that local directory actually exists on disk.
    /// </summary>
    internal static string? LocalOfflineFolderForRemoval(VaultProfile vault, bool hasActiveExplorerProvider = false)
    {
        if (vault.SyncFolder.Length == 0) return null;
        var effectiveUsb = TrayApplication.EffectivelyUsesVirtualUsb(vault, hasActiveExplorerProvider);
        return (!effectiveUsb && !vault.CliMode) || Directory.Exists(vault.SyncFolder) ? ShownFolder(vault.SyncFolder) : null;
    }

    /// <summary>
    /// What deleting a vault does, said in the dialog that asks: in Google Drive the vault's folder goes to Drive's
    /// trash (30 days, then Google Drive deletes it), and on this PC everything of it goes, its folder too.
    /// </summary>
    internal static string DeleteVaultExplanation(VaultProfile vault, bool hasActiveExplorerProvider = false)
    {
        var mountedLetter = DokanUsbDriveProvider.MountedLetterFor(vault.Id);
        var effectiveUsb = TrayApplication.EffectivelyUsesVirtualUsb(vault, hasActiveExplorerProvider, mountedLetter);
        var hasLocalFolder = vault.SyncFolder.Length > 0 && ((!effectiveUsb && !vault.CliMode) || Directory.Exists(vault.SyncFolder));
        string pcLine;
        if (hasLocalFolder)
        {
            var shown = effectiveUsb && mountedLetter is { } bothLetter
                ? $"{bothLetter}:\\ / {ShownFolder(vault.SyncFolder)}"
                : ShownFolder(vault.SyncFolder);
            pcLine = Loc.F("・このPC上：一覧・自動解錠キー・エクスプローラー表示、およびこのPCの保管庫フォルダー（オフラインデータを含む）をすべて削除します。\n　保管庫フォルダー：{0}", shown);
        }
        else
        {
            pcLine = Loc.T("・このPC上：一覧と自動解錠キーを削除します。")
                + (effectiveUsb
                    ? "\n　" + Loc.T("このPC") + Loc.T("：") + (mountedLetter is { } l ? $"{l}:\\" : Loc.T("仮想 USB ドライブ（解錠時にマウント）"))
                    : "");
        }
        return string.Join('\n',
            Loc.T("・Google ドライブ上：保管庫フォルダーを Google ドライブの「ごみ箱」に移動します。30日以内であれば復元でき、30日後に Google ドライブの仕様により自動削除されます。"),
            pcLine,
            Loc.T("※ファイルの転送や Google ドライブへのアップロードが完了するまで、削除できません。"));
    }

    /// <summary>The button of a vault's setting: a normal, easy-to-press size (the rows keep a little room between them).</summary>
    private Button InlineButton(string text, Action click)
    {
        var button = ActionButton(text, click);
        button.Padding = new Thickness(14, 6, 14, 6);
        button.MinWidth = 120;
        return button;
    }

    private Button ExternalLinkInlineButton(string text, string url)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(GitHubMarkIcon());
        panel.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        panel.Children.Add(new TextBlock
        {
            Text = "\uE8A7",
            FontFamily = IconFont,
            FontSize = 11.5,
            Opacity = 0.85,
            Margin = new Thickness(7, 1, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var button = new Button
        {
            Content = panel,
            Padding = new Thickness(14, 6, 14, 6),
            MinWidth = 120,
            Margin = new Thickness(0, 0, 8, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(button, text);
        button.Click += (_, _) => OpenInBrowser(url);
        ConfigureEnabled(button, enabled: true, disabledReason: null, enabledTooltip: url);
        return button;
    }

    /// <summary>Whether CryptDrive can open the vault now: in Google Drive, signed in, and in a format it reads.</summary>
    internal static bool IsUsable(VaultProfile vault) =>
        VaultAccounts.Resolve(vault) is VaultAccount.Bound && NativeUnlock.CachedNative(vault) == true;

    private static bool UnlockedForList(VaultProfile vault) =>
        NativeUnlock.HasKeyInMemory(vault) || IsUsable(vault) && NativeUnlock.IsUnlocked(vault);

    private readonly HashSet<string> _warmingVaults = [];

    private async Task WarmVaultAsync(VaultProfile vault)
    {
        if (!_warmingVaults.Add(vault.Id)) return;
        try
        {
            await NativeUnlock.WarmUpAsync([vault]);
            if (IsLoaded && VaultAccounts.Resolve(vault) is VaultAccount.Bound && NativeUnlock.CachedNative(vault) is not null)
                Refresh();
        }
        finally { _warmingVaults.Remove(vault.Id); }
    }

    /// <summary>
    /// What is done with a vault, each in a place of its own that never moves, the one to do next in the accent colour:
    /// first "解錠する" (the open padlock, in the accent colour) while it is locked, "ロックする" (the closed padlock) once
    /// it is unlocked, both as wide, so the buttons after them stay put; then "CryptDriveで開く" (CryptDrive's explorer)
    /// and "エクスプローラーで開く", which follow one rule (<see cref="OpenProblem"/>, owner 2026-12-05): both greyed out
    /// while the vault is locked, while no one or another Google account is signed in, and for the few seconds its
    /// Explorer folder is being connected after unlocking (its state line says "Google ドライブに接続しています…"), each
    /// saying the same why under the pointer; both pressable together once it is connected ("CryptDriveで開く" in the
    /// accent colour then). The tray builds the page again as the vault's bridge connects (its provider reported), so
    /// they light up by themselves. Last "設定", which opens the vault's settings in a small window of their own.
    /// </summary>
    private WrapPanel VaultActions(VaultProfile vault, bool unlocked, bool usable, Action toggleSettings)
    {
        var usbLetter = DokanUsbDriveProvider.MountedLetterFor(vault.Id);
        var effectiveUsb = EffectivelyUsesVirtualUsb(vault, usbLetter);
        var ready = effectiveUsb
            ? usbLetter is not null
            : ShownInExplorer(vault) && _providerFor(vault.Id) is not null && Directory.Exists(vault.SyncFolder);
        var accountScope = ResolvedAccountScope(vault);
        var cloudPresence = VaultCloudStatus.For(vault, accountScope);
        var cloudUnavailable = cloudPresence is VaultCloudPresence.InTrash or VaultCloudPresence.Missing;
        var problem = OpenProblem(vault, unlocked, usable, ready, accountScope);
        var exploreProblem = OpenProblem(vault, unlocked, usable, effectiveUsb || vault.CliMode || ready, accountScope);
        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void Add(Button button) { button.Margin = new Thickness(0, 0, 8, 4); actions.Children.Add(button); }
        Button first;
        if (!unlocked)
        {
            var canUnlock = usable && StoreLicense.IsLicensed && !cloudUnavailable;
            first = ActionButton(Loc.T("解錠する"), async () =>
            {
                if (!StoreLicense.IsLicensed) { Show(Page.Vaults); return; }
                // (from the settings: the dialog offers the recovery key for a forgotten password)
                if (await VaultUnlocking.UnlockAsync(vault, this, allowRecoveryKey: true)) AnimateUnlocked(vault.Id);
                else Refresh();
            }, accent: canUnlock, glyph: "\uE785");
            var unlockReason = !StoreLicense.IsLicensed ? LicenseRequiredReason
                : cloudPresence == VaultCloudPresence.InTrash ? Loc.T("Google ドライブのごみ箱にあるため解錠できません（ドライブ側で復元すると利用できます）")
                : cloudPresence == VaultCloudPresence.Missing ? Loc.T("Google ドライブに保管庫が見つからないため解錠できません")
                : UnusableReason(vault);
            ConfigureEnabled(first, canUnlock, unlockReason);
        }
        else first = ActionButton(Loc.T("ロックする"), () => LockVault(vault), glyph: "\uE72E");
        // (as wide as each other: "解錠する" and "ロックする" take turns in the same place)
        first.MinWidth = LockButtonWidth;
        Add(first);
        // (Standard Mode keeps both buttons coupled to SyncRoot readiness; Virtual USB Mode allows CryptDrive's own explorer immediately upon unlock)
        var explore = ActionButton(Loc.T("CryptDriveで開く"), () =>
        {
            OpenExplorer(vault.Id);
            Refresh();
        }, accent: exploreProblem is null, glyph: "\uE838");
        ConfigureEnabled(explore, exploreProblem is null, exploreProblem);
        Add(explore);
        var open = ActionButton(Loc.T("エクスプローラーで開く"), () => OpenInExplorer(vault), glyph: "\uEC50");
        // (a vault without an Explorer folder of its own never gets here: AppSettings.Normalized gives every vault in
        // Google Drive one, and only those can be opened)
        if (vault.CliMode)
            ConfigureEnabled(open, enabled: false, Loc.T("CLI 専用モード中は Windows エクスプローラーに表示されません"));
        else
            ConfigureEnabled(open, problem is null && ready, problem ?? PreparingConnection);
        Add(open);
        Add(ActionButton(Loc.T("設定"), toggleSettings, glyph: "\uE713"));
        return actions;
    }

    /// <summary>The width "解錠する" and "ロックする" share (each language's words fit; the button grows when they are longer).</summary>
    internal const double LockButtonWidth = 116;

    /// <summary>Why the buttons that open a locked vault are greyed out.</summary>
    private static string OpenFirst => Loc.T("先に「解錠する」を押すと開けます");

    private readonly SemaphoreSlim _lockingGate = new(1, 1);

    /// <summary>
    /// "ロックする": blocks if the vault has active transfers or any file open in another app (video playing, reading,
    /// or writing); otherwise locks immediately in 1 click without a confirmation popup (keeping auto-unlock keys intact).
    /// </summary>
    private async void LockVault(VaultProfile vault)
    {
        try { await LockVaultAsync(vault); }
        catch (Exception error) { TellUnexpected(error); }
    }

    internal static async Task<bool> ConfirmPendingVirtualUsbSavesAsync(
        Window? owner,
        IReadOnlyList<string> vaultIds,
        string consequenceVerb,
        string discardActionLabel)
    {
        int CountPending() => vaultIds.Sum(DokanUsbDriveProvider.PendingSaveCountFor);
        if (CountPending() <= 0) return true;
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            foreach (var id in vaultIds)
            {
                if (DokanUsbDriveProvider.PendingSaveCountFor(id) > 0)
                    await DokanUsbDriveProvider.FlushPendingSavesForAsync(id, cts.Token);
            }
        }
        catch (Exception) { }
        var pendingCount = CountPending();
        if (pendingCount <= 0) return true;
        return Dialogs.Confirm(
            owner,
            Loc.T("未送信の保存データがあります"),
            Loc.F("仮想 USB ドライブに Google ドライブへ未送信の保存データが {0} 件残っています（回線切断または容量制限など）。\n\n今{1}と、未送信の編集内容は破棄されます（Google ドライブ上の編集前の版は残ります）。", pendingCount, consequenceVerb),
            discardActionLabel,
            cancelFirst: true,
            cancelText: Loc.T("戻って待機する"));
    }

    internal async Task<bool> LockVaultAsync(VaultProfile vault)
    {
        if (!_lockingGate.Wait(0)) return false;
        try
        {
            if (IsVaultBusyWithTransfers(vault.Id, includePendingVirtualUsbSaves: false))
            {
                Dialogs.Message(DialogOwner, Loc.T("転送中のためロックできません"),
                    Loc.F("「{0}」でファイルの転送を実行中です。すべての転送が完了または中止されてからロックしてください。", vault.Name));
                return false;
            }
            if (await Task.Run(() => VaultFilesInUse.FindInVault(vault)) is { } open)
            {
                Dialogs.Message(DialogOwner, Loc.T("ファイルが使用中のためロックできません"), VaultFilesInUse.LockBlockedMessage(open, vault.Name));
                return false;
            }
            if (!await ConfirmPendingVirtualUsbSavesAsync(DialogOwner, [vault.Id], Loc.T("ロックする"), Loc.T("未送信の変更を破棄してロックする")))
                return false;
            if (IsVaultBusyWithTransfers(vault.Id, includePendingVirtualUsbSaves: false))
            {
                Dialogs.Message(DialogOwner, Loc.T("転送中のためロックできません"),
                    Loc.F("「{0}」でファイルの転送を実行中です。すべての転送が完了または中止されてからロックしてください。", vault.Name));
                return false;
            }
            AnimateLockChange(vault.Id, () => NativeUnlock.Lock(vault, forgetRemembered: false));
            return true;
        }
        finally
        {
            _lockingGate.Release();
        }
    }

    /// <summary>Why "このPCで自動解錠する" is greyed out while the vault is locked (it still shows the setting).</summary>
    internal static string AutoUnlockLockedReason => Loc.T("保管庫を解錠すると変更できます");

    /// <summary>Whether the vault has a folder (or virtual USB drive) of its own in Windows Explorer (its bridge connects it there once unlocked).</summary>
    internal static bool ShownInExplorer(VaultProfile vault) =>
        !vault.CliMode && (vault.ExplorerSync && vault.SyncFolder.Length > 0 || UsesVirtualUsb(vault));

    /// <summary>
    /// Why a vault's card cannot open it now, the same words for "CryptDriveで開く" and "エクスプローラーで開く" (null: both
    /// can be pressed): no one signed in to Google, the vault another account's (or otherwise not usable here, as for
    /// "解錠する": <see cref="UnusableReason"/>), locked, or unlocked but its Explorer folder still being connected
    /// (<paramref name="explorerReady"/>: its bridge's provider running and its folder there). A vault without an Explorer
    /// folder of its own is never waited for.
    /// </summary>
    private static string? ResolvedAccountScope(VaultProfile vault) =>
        VaultAccounts.Resolve(vault) is VaultAccount.Bound bound ? VaultCloudStatus.AccountScope(bound.Session) : null;

    internal static string? OpenProblem(VaultProfile vault, bool unlocked, bool usable, bool explorerReady, string? accountScope = null)
    {
        if (!StoreLicense.IsLicensed) return LicenseRequiredReason;
        var cloudPresence = VaultCloudStatus.For(vault, accountScope ?? ResolvedAccountScope(vault));
        return cloudPresence == VaultCloudPresence.InTrash
            ? (unlocked ? Loc.T("Google ドライブのごみ箱にあります（復元すると自動で再接続します）") : Loc.T("Google ドライブのごみ箱にあります（ドライブ側で復元すると解錠できます）"))
            : cloudPresence == VaultCloudPresence.Missing ? Loc.T("Google ドライブに保管庫が見つかりません（削除された可能性があります）")
            : !usable ? (Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder) && Google.GoogleAccounts.Current.Sessions.Count == 0 ? Loc.T("Google アカウントにログインすると開けます") : UnusableReason(vault))
            : !unlocked ? OpenFirst
            : ShownInExplorer(vault) && !explorerReady ? PreparingConnection
            : null;
    }

    /// <summary>Why the buttons that open an unlocked vault are greyed out while its Explorer folder is being connected (written by Gemini 4 Neon).</summary>
    internal static string PreparingConnection => Loc.T("Google ドライブへの接続を準備しています。数秒で開けるようになります。");

    /// <summary>
    /// A vault in a cloud a later version of CryptDrive added (its settings were brought here, or a newer version ran on this
    /// PC): kept on the list as it is, never opened here (final audit T1-13).
    /// </summary>
    internal static string NewerVersionNeeded => Loc.T("この保管庫を開くには新しいバージョンの CryptDrive が必要です");

    /// <summary>Why the vault cannot be unlocked here (the greyed-out "解錠する" button's tooltip).</summary>
    private static string UnusableReason(VaultProfile vault) =>
        // (a cloud of a later version: never "remove it from the list", it is a newer CryptDrive's, final audit T1-13)
        Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder) ? NewerVersionNeeded
        : VaultAccounts.Resolve(vault) switch
        {
            VaultAccount.NotGoogle => Loc.T("Google ドライブ以外の場所にある保管庫は解錠できません"),
            VaultAccount.SignedOut signedOut => Loc.F("{0} にログインすると使えます", signedOut.Identity.Email),
            VaultAccount.Waiting { Session.State: Google.GoogleAccountState.Unread } => Loc.T("ログイン情報を読み込めません（再試行中…）"),
            VaultAccount.Waiting waiting => Loc.F("{0} にログインすると使えます", waiting.Session.Email),
            VaultAccount.Unresolved when Google.GoogleAccounts.Current.Sessions.Count == 0 => Loc.T("Google アカウントにログインすると解錠できます"),
            VaultAccount.Unresolved => Loc.T("この保管庫を作成した Google アカウントにログインすると使えます"),
            _ => Loc.T("この形式の保管庫には対応していません（Cryptomator 1.7以降で作った保管庫に対応）")
        };

    /// <summary>A faint line between the parts of a vault's card.</summary>
    private Border Divider() => new()
    {
        Height = 1, Margin = new Thickness(0, 4, 0, 6), Opacity = 0.5,
        Background = (Brush?)TryFindResource("CardStrokeColorDefaultBrush") ?? Brushes.Gray
    };

    /// <summary>A switch inside a vault's card: what it is (and a line about it) on the left, the switch on the right.</summary>
    internal static Grid QuickSetting(string title, string? description, UIElement control)
    {
        // (as tall as a row with a button, so the switches' rows and the settings' rows of a vault's card line up)
        var row = new Grid { Margin = new Thickness(0, 3, 0, 3), MinHeight = 32 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        row.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        // A narrow window (its smallest width, a long language): the control goes under its words rather than squeeze
        // them to nothing (the words of "通知領域アイコンの動作" beside its wide lists were drawn one letter a line).
        row.SizeChanged += (_, e) => { if (e.WidthChanged) PlaceQuickSettingControl(row, e.NewSize.Width); };
        var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (description is { Length: > 0 }) text.Children.Add(Caption(description));
        row.Children.Add(text);
        if (control is FrameworkElement element)
        {
            element.VerticalAlignment = VerticalAlignment.Center;
            element.Margin = new Thickness(16, 0, 0, 0);
        }
        Grid.SetColumn(control, 1);
        row.Children.Add(control);
        return row;
    }

    /// <summary>
    /// A <see cref="QuickSetting"/> row's control beside its words, or under them (at the left) when the words would be
    /// left less than their width on one line (at most 120 px) beside it.
    /// </summary>
    internal static void PlaceQuickSettingControl(Grid row, double width)
    {
        if (row.Children.Count < 2 || row.Children[0] is not StackPanel text || row.Children[1] is not FrameworkElement control) return;
        var title = text.Children.OfType<TextBlock>().FirstOrDefault();
        var wanted = 120.0;
        if (title is not null)
        {
            var single = new TextBlock { Text = title.Text, FontSize = title.FontSize, FontFamily = title.FontFamily };
            single.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            wanted = Math.Min(wanted, single.DesiredSize.Width);
        }
        control.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        // (its width beside the words: its own, without the margin of where it is now, and 16 px of room before it)
        var controlWidth = control.DesiredSize.Width - control.Margin.Left - control.Margin.Right + 16;
        var below = width - controlWidth < wanted;
        Grid.SetRow(control, below ? 1 : 0);
        Grid.SetColumn(control, below ? 0 : 1);
        Grid.SetColumnSpan(control, below ? 2 : 1);
        Grid.SetColumnSpan(text, below ? 2 : 1);
        control.HorizontalAlignment = below ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        control.Margin = below ? new Thickness(0, 4, 0, 0) : new Thickness(16, 0, 0, 0);
    }

    /// <summary>
    /// "このPCで自動解錠する", with a firm answer both ways. On: the vault's password is always asked first, even when it is
    /// unlocked already (someone at the PC while its user is away cannot turn it on), then the key is kept on this PC
    /// (DPAPI, in Windows' Credential Manager). Off: asked first, then the key kept on this PC is deleted for good (the
    /// vault stays unlocked until it is locked or CryptDrive ends). Canceled, the switch stays as it was.
    /// </summary>
    private void SetAutoUnlock(VaultProfile vault, bool on)
    {
        try
        {
            if (on)
            {
                Dialogs.AskSecret(DialogOwner, Loc.F("「{0}」の自動解錠をオンにする", vault.Name),
                    Loc.T("本人確認のため、この保管庫のパスワードを入力してください。次回からはこのPCで自動的に解錠されます（パスワードそのものは保存しません）。"),
                    Loc.T("パスワード"), Loc.T("自動解錠をオンにする"),
                    verify: typed => VaultUnlocking.Attempt(() => NativeUnlock.EnableAutoUnlock(vault, typed), Loc.T("パスワードが違います。")),
                    verifying: Loc.T("確認中…"), windowTitle: $"CryptDrive - {vault.Name}");
            }
            else if (Dialogs.Confirm(DialogOwner, Loc.T("自動解錠をオフにしますか？"),
                         Loc.T("このPC（Windows 資格情報マネージャー）に保存している自動解錠用の鍵を削除します。\n\n・現在開いている保管庫はロックするか終了するまでそのまま使えます。\n・次回からは解錠するときにパスワードの入力が必要になります。"),
                         Loc.T("自動解錠をオフにする"), cancelFirst: true, cancelText: Loc.T("しない")))
                NativeUnlock.SetAutoUnlock(vault, false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            Dialogs.Message(DialogOwner, Loc.T("設定できませんでした"), error.Message);
        }
        Refresh();
    }

    private void OpenInExplorer(VaultProfile vault)
    {
        if (!StoreLicense.IsLicensed) { Show(Page.Vaults); return; }
        try
        {
            if (DokanUsbDriveProvider.MountedLetterFor(vault.Id) is { } mountedLetter)
            {
                AppIcon.OpenInExplorer($"{mountedLetter}:\\");
                return;
            }
            AppIcon.OpenInExplorer(vault.SyncFolder);
        }
        catch (Exception error) { Dialogs.Message(DialogOwner, Loc.T("開けませんでした"), error.Message); }
    }

    /// <summary>Where in the cloud the vault is: provider label and path, cut with "…" when it is long (the whole path in the tooltip).</summary>
    /// <param name="showProvider">Whether the cloud's name is said too (not in the list, where the account is the group's title).</param>
    private static UIElement VaultPlace(VaultProfile vault, bool showProvider = true)
    {
        var providerLabel = Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder) ? Loc.T("Google ドライブ") : Vault.VaultStorage.ProviderName(vault.EncryptedFolder);
        var place = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        place.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        place.ColumnDefinitions.Add(new ColumnDefinition());
        if (showProvider) place.Children.Add(new TextBlock { Text = providerLabel, FontWeight = FontWeights.SemiBold, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        var path = new TextBlock { Text = vault.DrivePath, FontSize = 12, Opacity = 0.7, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = vault.DrivePath };
        Grid.SetColumn(path, 1);
        place.Children.Add(path);
        return place;
    }

    /// <summary>
    /// Whether the vault can be used now, as a coloured dot and words: what keeps it from being used, or how it is in
    /// use. The words wrap within the row (the dot stays by the first line).
    /// </summary>
    /// <summary>For the Store's screenshots: how a vault's folder is shown (the folders of the test are under its user's profile).</summary>
    internal static Func<string, string>? ShownFolderForTesting { get; set; }

    private static string ShownFolder(string folder) => ShownFolderForTesting?.Invoke(folder) ?? folder;

    private UIElement VaultState(VaultProfile vault, bool? native, bool unlocked)
    {
        var usbLetter = DokanUsbDriveProvider.MountedLetterFor(vault.Id);
        var effectiveUsb = EffectivelyUsesVirtualUsb(vault, usbLetter);
        var inUse = !effectiveUsb && vault.SyncFolder.Length > 0 && _providerFor(vault.Id) is not null;
        var resolved = VaultAccounts.Resolve(vault);
        var accountScope = resolved is VaultAccount.Bound bound ? VaultCloudStatus.AccountScope(bound.Session) : null;
        var cloudPresence = VaultCloudStatus.For(vault, accountScope);
        var (dot, state) = Vault.VaultStorage.IsUnsupportedCloud(vault.EncryptedFolder) ? ("#9CA3AF", NewerVersionNeeded)
            : !Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder) ? ("#DC2626", Loc.T("Google ドライブ以外の保管庫です。CryptDrive は Google ドライブ上の保管庫のみ対応しています（一覧から削除してください）"))
            : resolved is VaultAccount.Unresolved && Google.GoogleAccounts.Current.Sessions.Count == 0 ? ("#DC2626", Loc.T("Google にログインしていません（「アカウント」ページからログインしてください）"))
            : resolved is VaultAccount.Unresolved ? ("#9CA3AF", Loc.T("所属アカウント未確認（この保管庫がある Google アカウントを追加してください）"))
            : resolved is VaultAccount.Waiting { Session.State: Google.GoogleAccountState.Unread } ? ("#9CA3AF", Loc.T("ログイン情報を読み込めません（再試行中…）"))
            : resolved is VaultAccount.Waiting waiting ? ("#9CA3AF", Loc.F("{0} にログインしていません（ログインすると利用できます）", waiting.Session.Email))
            : resolved is VaultAccount.SignedOut signedOut ? ("#9CA3AF", Loc.F("{0} にログインしていません（ログインすると利用できます）", signedOut.Identity.Email))
            : cloudPresence == VaultCloudPresence.InTrash ? ("#DC2626", unlocked ? Loc.T("Google ドライブのごみ箱にあります（復元すると自動で再接続します）") : Loc.T("Google ドライブのごみ箱にあります（ドライブ側で復元すると解錠できます）"))
            : cloudPresence == VaultCloudPresence.Missing ? ("#DC2626", Loc.T("Google ドライブに保管庫が見つかりません（削除された可能性があります。不要な場合は「設定」から一覧より削除できます）"))
            : native is null ? ("#9CA3AF", Loc.T("読み込んでいます…"))
            : native == false ? ("#DC2626", Loc.T("この形式の保管庫には対応していません（Cryptomator 1.7以降で作った保管庫に対応）"))
            : !unlocked ? ("#9CA3AF", Loc.T("ロック中（保管庫のパスワードで解錠します）"))
            // (each vault is an entry of its own in the navigation pane, under its name; its folder or USB drive on a line below)
            : vault.CliMode ? ("#16A34A", Loc.T("CLI 専用モード（エクスプローラー非表示・ローカル容量 0）"))
            : usbLetter is { } usbOnly ? ("#16A34A", Loc.F("使用中（仮想 USB ドライブ {0}: としてマウント中）", usbOnly))
            : inUse ? ("#16A34A", Loc.F("使用中（エクスプローラーの左側に「{0}」として表示しています）", vault.Name))
            : ((string?)null, Loc.T("解錠済み　Google ドライブに接続しています…"));
        var locked = native == true && !unlocked && cloudPresence is not (VaultCloudPresence.InTrash or VaultCloudPresence.Missing);
        // (the padlock and the words settle in together when the vault is locked or unlocked here)
        var status = new Grid { Margin = new Thickness(0, 4, 0, 0), Tag = new LockMark() };
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.ColumnDefinitions.Add(new ColumnDefinition());
        // Connecting (the Explorer folder is being set up): a turning ring instead of the dot, so it does not look stuck.
        // Locked: a small closed padlock (grey), so the state reads at a glance.
        // Locked or unlocked: the padlock, closed or open (it turns over when the vault is locked or unlocked here).
        var unlockedHere = dot == "#16A34A";
        FrameworkElement mark = dot is null ? Spinner(10)
            : locked || unlockedHere ? new TextBlock { Text = locked ? "\uE72E" : "\uE785", FontFamily = IconFont, FontSize = 11, Foreground = (Brush)new BrushConverter().ConvertFromString(dot)! }
            : new System.Windows.Shapes.Ellipse { Width = 8, Height = 8, Fill = (Brush)new BrushConverter().ConvertFromString(dot)! };
        mark.Margin = dot is null ? new Thickness(0, 3, 6, 0) : locked || unlockedHere ? new Thickness(0, 2, 6, 0) : new Thickness(0, 5, 6, 0);
        mark.VerticalAlignment = VerticalAlignment.Top;
        status.Children.Add(mark);
        var words = new TextBlock { Text = state, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(words, 1);
        status.Children.Add(words);
        if (vault.CliMode)
        {
            var cliPath = Loc.T("CLI 専用モード（エクスプローラー非表示・ローカル容量 0）");
            status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var path = new TextBlock
            {
                Text = cliPath, FontSize = 12, Opacity = unlockedHere ? 0.72 : 0.55, Margin = new Thickness(0, 2, 0, 0), Background = Brushes.Transparent,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = cliPath
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(path, "VaultSyncFolder");
            Grid.SetColumn(path, 1);
            Grid.SetRow(path, 1);
            status.Children.Add(path);
            return status;
        }
        if (effectiveUsb)
        {
            var usbPath = usbLetter is { } mounted ? $"{mounted}:\\" : Loc.T("仮想 USB ドライブ（解錠時にマウント）");
            status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var path = new TextBlock
            {
                Text = usbPath, FontSize = 12, Opacity = unlockedHere ? 0.72 : 0.55, Margin = new Thickness(0, 2, 0, 0), Background = Brushes.Transparent,
                TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
                ToolTip = usbPath
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(path, "VaultSyncFolder");
            Grid.SetColumn(path, 1);
            Grid.SetRow(path, 1);
            status.Children.Add(path);
            return status;
        }
        if (vault.SyncFolder.Length == 0) return status;
        var folder = ShownFolder(vault.SyncFolder);
        // The vault's folder on this PC on a line of its own, locked too (the card keeps its height when the vault is
        // locked or unlocked), never broken in the middle (shortened with … when the window is narrow; the whole path on
        // the pointer; a right click opens no menu). Locked, it is quieter: Explorer does not show it then.
        status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var syncPath = new TextBlock
        {
            Text = folder, FontSize = 12, Opacity = unlockedHere ? 0.72 : 0.55, Margin = new Thickness(0, 2, 0, 0), Background = Brushes.Transparent,
            TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            ToolTip = unlockedHere ? folder : Loc.F("{0}\nロック中はこのフォルダーがエクスプローラーから隠されます（解錠すると表示されます）。", folder)
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(syncPath, "VaultSyncFolder");
        Grid.SetColumn(syncPath, 1);
        Grid.SetRow(syncPath, 1);
        status.Children.Add(syncPath);
        return status;
    }

    /// <summary>
    /// "パスワードを変更する…": the current password (checked against masterkey.cryptomator), then the new one twice. The
    /// vault then opens with the new password only, but as in Cryptomator a copy of the key file as it was before the change
    /// ("masterkey.cryptomator.XXXXXXXX.bkup") is left in the vault's folder, so that copy still opens with the old password
    /// (<see cref="VaultKeys.ChangePassword"/>).
    /// </summary>
    private readonly SemaphoreSlim _changingPasswordGate = new(1, 1);

    private async void ChangePassword(VaultProfile vault)
    {
        // (checking the password takes a moment, during which the button could be pressed again)
        if (!_changingPasswordGate.Wait(0)) return;
        try { await ChangePasswordAsync(vault); }
        catch (Exception error) { TellUnexpected(error); }
        finally { _changingPasswordGate.Release(); }
    }

    private async Task ChangePasswordAsync(VaultProfile vault)
    {
        await Task.Yield();
        // Each step is checked while its dialog is open (a turning ring on its button): a wrong password is said there.
        var windowTitle = $"CryptDrive - {vault.Name}";
        // The current password forgotten: the link under it sets a new one with the recovery key instead.
        var forgot = false;
        if (Dialogs.AskSecretWithOption(DialogOwner, Loc.T("パスワードを変更"), Loc.F("「{0}」の現在のパスワードを入力してください。\n\nパスワード変更は鍵ファイル（masterkey.cryptomator）のみを書き換えるため、すぐに完了します。Cryptomator と同じく、破損対策として変更前の鍵ファイルの控え（.bkup）を保管庫フォルダーに残し、既存の控えも削除しません。\n\nこの控えと古いパスワードがそろうと保管庫を解錠できます（Cryptomator 共通の仕様です）。パスワードが漏えいしたおそれがある場合は、変更ではなく新しい保管庫を作成してファイルを移してください。", vault.Name), Loc.T("今のパスワード"), Loc.T("次へ"), null,
                verify: (typed, _) => VaultUnlocking.Attempt(() =>
                {
                    var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, typed, preferOnline: true);
                    System.Security.Cryptography.CryptographicOperations.ZeroMemory(key);
                }, Loc.T("今のパスワードが違います。")),
                verifying: Loc.T("確認中…"), windowTitle: windowTitle, cancelText: Dialogs.Stop,
                alternative: (VaultUnlocking.ForgotPassword, () => forgot = true)) is not { Secret: var current })
        {
            if (forgot) ResetPasswordWithRecoveryKey(vault);
            return;
        }
        if (Dialogs.AskSecret(DialogOwner, Loc.T("新しいパスワード"), Loc.T("新しいパスワードを2回入力してください。パスワードを忘れると、回復キーがない限り中身を取り出せません。"),
                Loc.T("新しいパスワード"), Loc.T("パスワードを変更する"), confirm: true, advice: PasswordAdvice,
                verify: chosen => VaultUnlocking.Attempt(() => NativeUnlock.ChangePassword(vault, current, chosen), Loc.T("今のパスワードが違います。")),
                verifying: Loc.T("変更中…"), windowTitle: windowTitle, automationId: "VaultNewPassword", cancelText: Loc.T("しない")) is null) return;
        Dialogs.Message(DialogOwner, Loc.T("パスワードを変更しました"), VaultUnlocking.NewPasswordDone(vault));
        Refresh();
    }

    /// <summary>
    /// "回復キーを表示する…": its recovery key, to copy, save or write down. The vault's current password is asked every
    /// time (checked in its dialog), also while the vault is unlocked here: the recovery key opens the vault and sets a
    /// new password without the old one, so someone at an unlocked PC (or one that unlocks by itself) must not get it
    /// without knowing the password. Nothing is written to the vault, and the key is the same every time.
    /// </summary>
    /// <param name="askPassword">For the tests: answers the password question instead of its dialog (null: canceled).</param>
    /// <param name="show">For the tests: takes the recovery key instead of the dialog that shows it.</param>
    /// <returns>Whether the recovery key was shown.</returns>
    internal bool ShowRecoveryKey(VaultProfile vault, Func<string?>? askPassword = null, Action<string>? show = null)
    {
        string? recoveryKey = null;
        if (askPassword is not null)
        {
            if (askPassword() is not { } typed) return false;
            recoveryKey = NativeUnlock.RecoveryKey(vault, typed);
        }
        else if (Dialogs.AskSecret(DialogOwner, Loc.T("回復キーを表示する"),
                Loc.F("「{0}」の CryptDrive の回復キーを表示します。本人確認のため、保管庫のパスワードを入力してください。", vault.Name),
                Loc.T("パスワード"), Loc.T("表示する"),
                verify: typed => VaultUnlocking.Attempt(() => recoveryKey = NativeUnlock.RecoveryKey(vault, typed), Loc.T("パスワードが違います。")),
                verifying: Loc.T("確認中…"), windowTitle: $"CryptDrive - {vault.Name}") is null) return false;
        if (recoveryKey is null) return false;
        if (show is not null) show(recoveryKey);
        else Dialogs.ShowRecoveryKey(DialogOwner, vault.Name, vault.DrivePath, recoveryKey);
        return true;
    }

    /// <summary>
    /// "回復キーでパスワードを再設定する…", as Cryptomator's "Recover Password": the recovery key, checked at once, then the
    /// new password twice.
    /// </summary>
    private void ResetPasswordWithRecoveryKey(VaultProfile vault)
    {
        var windowTitle = $"CryptDrive - {vault.Name}";
        if (Dialogs.AskSecretWithOption(DialogOwner, Loc.T("回復キーでパスワードを再設定"),
                VaultUnlocking.RecoveryKeyHelp,
                VaultUnlocking.RecoveryKeyLabel, Loc.T("次へ"), null, hidden: false, cancelText: Dialogs.Stop,
                verify: (typed, _) => VaultUnlocking.Attempt(() => NativeUnlock.CheckRecoveryKey(vault, typed), Loc.T("この保管庫の回復キーではありません。")),
                verifying: Loc.T("確認中…"), windowTitle: windowTitle) is not { } typedKey) return;
        if (Dialogs.AskSecret(DialogOwner, Loc.T("新しいパスワード"), Loc.T("新しいパスワードを2回入力してください。以前のパスワードでは開けなくなります。"),
                Loc.T("新しいパスワード"), Loc.T("再設定する"), confirm: true, advice: PasswordAdvice,
                verify: chosen => VaultUnlocking.Attempt(() => NativeUnlock.ResetPasswordWithRecoveryKey(vault, typedKey.Secret, chosen), Loc.T("回復キーが違います。")),
                verifying: Loc.T("設定中…"), windowTitle: windowTitle, automationId: "VaultNewPassword") is null) return;
        Dialogs.Message(DialogOwner, Loc.T("新しいパスワードを設定しました"), VaultUnlocking.NewPasswordDone(vault));
        Refresh();
    }

    /// <summary>The validation notice under a new password shorter than <see cref="VaultKeys.RecommendedPasswordLength"/> (8 characters).</summary>
    internal static string? PasswordAdvice(string password) =>
        password.Length is > 0 and < VaultKeys.RecommendedPasswordLength
            ? Loc.F("最低 {0} 文字にしてください", VaultKeys.RecommendedPasswordLength)
            : null;

    /// <summary>
    /// "名前を変更する…": the vault's own folder in Google Drive is renamed (one request while the dialog's button turns:
    /// only the folder's name changes, not a byte of the encrypted files in it, and the vault keeps working), then
    /// everything on this PC follows the new name at once: CryptDrive's list, the path shown, the Explorer folder (a new
    /// one of that name; the old one goes with the vault's files it held, see VaultCatalog.RemoveRenamedLeftover) and the key of automatic
    /// unlocking in Windows' Credential Manager ("CryptDrive: &lt;new name&gt;").
    /// </summary>
    private readonly SemaphoreSlim _mutatingVaultGate = new(1, 1);
    private bool IsMutatingVault => _mutatingVaultGate.CurrentCount == 0;

    private async Task RunVaultMutationAsync(Func<Task> action)
    {
        if (!_mutatingVaultGate.Wait(0)) return;
        _refillVaultSettings?.Invoke();
        try { await action(); }
        catch (Exception error) { TellUnexpected(error); }
        finally
        {
            _mutatingVaultGate.Release();
            _refillVaultSettings?.Invoke();
        }
    }

    private async void Rename(VaultProfile vault) => await RunVaultMutationAsync(() => RenameAsync(vault));

    private Task RenameVaultFromExplorerAsync(Window owner, string vaultId)
    {
        if (IsMutatingVault) return Task.CompletedTask;
        var vault = AppSettings.Load().Vaults.FirstOrDefault(item => item.Id == vaultId);
        return vault is null ? Task.CompletedTask : RunVaultMutationAsync(() => RenameAsync(vault, owner));
    }

    private async Task RenameAsync(VaultProfile vault, Window? owner = null)
    {
        var dialogOwner = owner ?? DialogOwner;
        // (its Explorer folder moves to the new name: not while its files are moving, nor with files not sent yet)
        if (!await IdleOrToldAsync(vault, dialogOwner)) return;
        var inDrive = Vault.VaultStorage.IsGoogleDrive(vault.EncryptedFolder);
        string? drivePath = null;
        var name = Dialogs.AskName(dialogOwner, Loc.T("保管庫の名前を変更する"),
            Loc.T("保管庫フォルダー名を変更すると、Google ドライブ上のフォルダー名も同じ名前に変更されます（中の暗号化ファイルはそのままです）。"),
            vault.Name, selectStem: false, action: Loc.T("名前を変更する"), cancelText: Loc.T("しない"),
            validate: typed => typed == vault.Name ? null : VaultCatalog.NameProblem(typed),
            apply: async typed =>
            {
                if (typed == vault.Name) return null;
                if (await TransferBlockAsync(vault) is { } busy) return busy.Message;
                if (!inDrive) return null;
                if (!Google.GoogleAccount.IsVaultAccountSignedIn(vault)) return Loc.T("Google アカウントにログインすると変更できます。");
                drivePath = await Google.GoogleDriveVaults.RenameVaultFolderAsync(vault, typed, CancellationToken.None);
                return null;
            },
            applying: Loc.T("変更中…"));
        if (name is null || name == vault.Name) return;
        await ApplyRenameAsync(vault, name, drivePath);
    }

    /// <summary>
    /// The vault renamed (its Drive folder already is): this PC's list, Explorer folder and kept key follow. Right before
    /// the list changes, the old Explorer folder is looked at again (the dialog was open meanwhile: a file saved into it
    /// then, not sent yet, keeps the vault's Explorer folder where it is, sent from there; astra 02), and what of it is
    /// the vault's is noted (<see cref="VaultCatalog.SnapshotRenamedFolder"/>: its files in sync with the vault only), so
    /// the tidy-up after removes those and nothing else.
    /// </summary>
    private async Task ApplyRenameAsync(VaultProfile vault, string name, string? drivePath)
    {
        var settings = AppSettings.Load();
        var others = settings.Vaults.Where(item => item.Id != vault.Id).ToList();
        var oldFolder = vault.SyncFolder;
        var localOnly = VaultCatalog.LocalOnlyFolders(vault);
        var newFolder = oldFolder.Length > 0 ? VaultCatalog.RenamedSyncFolder(oldFolder, name, others) : "";
        var moves = oldFolder.Length > 0 && !newFolder.Equals(oldFolder, StringComparison.OrdinalIgnoreCase);
        if (moves && (IsVaultBusyWithTransfers(vault.Id) || await Task.Run(() => CloudFilesProvider.HasUnsentFiles(oldFolder, localOnly, vault.Id))))
        {
            Console.WriteLine($"{AppLog.Redacted(vault.Id)}: renamed; its Explorer folder stays where it is (files in it are not sent yet).");
            (newFolder, moves) = (oldFolder, false);
        }
        // (what of the old Explorer folder is the vault's now: see VaultCatalog.RemoveRenamedLeftover)
        var snapshot = moves ? await Task.Run(() => VaultCatalog.SnapshotRenamedFolder(oldFolder, localOnly, vaultId: vault.Id, stop: ExitToken)) : null;
        if (moves && ExitToken.IsCancellationRequested)
            (newFolder, moves, snapshot) = (oldFolder, false, null);
        if (!Save(current => current with
        {
            Vaults = current.Vaults.Select(item => item.Id == vault.Id
                ? item with { Name = name, DrivePath = drivePath ?? item.DrivePath, SyncFolder = newFolder.Length > 0 ? newFolder : item.SyncFolder }
                : item).ToList()
        })) return;
        // The key of automatic unlocking (if kept) takes the new name in Windows' Credential Manager too.
        try { VaultKeys.Rename(vault.Id, name); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the key kept on this PC could not be renamed: {AppLog.Describe(error)}"); }
        // The old Explorer folder, once Explorer no longer shows it (its vault's view moved to the new one), goes with the
        // copies of the vault's files it held (the decrypted ones kept or opened on this PC too: they are in the vault,
        // and the new folder shows them); only what was put there since stays. What was kept on this PC is marked so
        // again in the new folder, which downloads it there.
        // (only once the old folder's bridge has stopped and Windows has let go of the folder: AGENTS.md, Cloud Files' order)
        var settled = BridgesSettled?.Invoke() ?? Task.CompletedTask;
        if (moves && snapshot is not null)
            _ = Task.Run(async () =>
            {
                try { await settled.WaitAsync(TimeSpan.FromMinutes(1)); }
                catch (Exception error) { Console.Error.WriteLine($"The bridges did not settle after a rename: {AppLog.Describe(error)}"); return; }
                var fullOldFolder = Normalize(oldFolder);
                for (var wait = 0; wait < 60 && (_providerFor(vault.Id) is { } running && Normalize(running.Root).Equals(fullOldFolder, StringComparison.OrdinalIgnoreCase)
                                                 || Windows.ShellSyncRootRegistration.IsRegistered(oldFolder)); wait++)
                    await Task.Delay(TimeSpan.FromSeconds(1));
                await RunSyncFolderCleanupExclusivelyAsync(null, oldFolder, ct =>
                {
                    var currentSettings = AppSettings.Load();
                    var oldClaimed = currentSettings.Unread || currentSettings.Vaults.Any(other =>
                        other.SyncFolder.Length > 0 && Normalize(other.SyncFolder).Equals(fullOldFolder, StringComparison.OrdinalIgnoreCase));
                    if (!oldClaimed
                        && !Windows.ShellSyncRootRegistration.IsRegistered(oldFolder)
                        && !(_providerFor(vault.Id) is { } still && Normalize(still.Root).Equals(fullOldFolder, StringComparison.OrdinalIgnoreCase))
                        && !_providers().Any(active => Normalize(active.Root).Equals(fullOldFolder, StringComparison.OrdinalIgnoreCase))
                        && Windows.VaultFilesInUse.FindInDirectory(oldFolder, localOnly, ct) is null
                        && !ct.IsCancellationRequested)
                    {
                        try
                        {
                            VaultCatalog.RemoveRenamedLeftover(oldFolder, snapshot, ct);
                            if (ct.IsCancellationRequested) return;
                            // (the old folder's marks of a lock, if any: not this vault's folder any more)
                            Windows.LockedExplorerFolder.TakeHiddenMark(oldFolder);
                            Windows.SyncState.ForgetRecordsOf(oldFolder, vault.Id);
                        }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                        {
                            Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: could not remove renamed leftover folder: {AppLog.Describe(error)}");
                        }
                    }
                });
                if (snapshot.Pinned.Count > 0) await PinAgainAsync(vault.Id, newFolder, snapshot.Pinned);
            });
    }

    /// <summary>
    /// Marks <paramref name="pinned"/> "常にこのデバイス上に保持する" again in a renamed vault's new Explorer folder, once
    /// its bridge is connected (at most a minute): their folders are listed first so that Windows has their placeholders.
    /// </summary>
    private async Task PinAgainAsync(string vaultId, string newFolder, IReadOnlyList<string> pinned)
    {
        CloudFilesProvider? provider = null;
        for (var wait = 0; wait < 60 && (provider = _providerFor(vaultId)) is null; wait++) await Task.Delay(TimeSpan.FromSeconds(1));
        if (provider is null) { Console.Error.WriteLine($"Could not keep {pinned.Count} item(s) on this PC again after the rename: the vault is not connected."); return; }
        foreach (var path in pinned)
        {
            try
            {
                var parts = path.Split('/');
                var folder = newFolder;
                foreach (var part in parts.Take(parts.Length - 1))
                {
                    _ = Directory.EnumerateFileSystemEntries(folder).Any();
                    folder = Path.Combine(folder, part);
                }
                _ = Directory.EnumerateFileSystemEntries(folder).Any();
                provider.Pin(path);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Runtime.InteropServices.COMException)
            {
                Console.Error.WriteLine($"Could not keep {AppLog.Redacted(path)} on this PC again after the rename: {AppLog.Describe(error)}");
            }
        }
    }

    // ---------------------------------------------------------------- taking a vault off this PC, deleting it

    /// <summary>Whether the vault's files are moving now: a transfer of its own (waiting or running), its Explorer folder sending or receiving, or its virtual USB drive writing.</summary>
    internal bool IsVaultBusyWithTransfers(string vaultId, bool includeExplorerProvider = true, bool includePendingVirtualUsbSaves = true) =>
        _queue.HasActiveJobs(vaultId)
        || (includeExplorerProvider && _providerFor(vaultId) is { IsTransferring: true })
        || (includePendingVirtualUsbSaves
            ? DokanUsbDriveProvider.IsVaultTransferring(vaultId)
            : DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId));

    /// <summary>The words of the dialog that refuses taking a vault off this PC (or deleting it) while its files move.</summary>
    internal static string TransferBlockTitle => Loc.T("転送中は実行できません");

    internal static string TransferBlockMessage => Loc.T("この保管庫では現在、ファイルの転送または Google ドライブへのアップロードを実行中です。データの破損を防ぐため、転送がすべて完了してからもう一度実行してください。");

    /// <summary>
    /// Why the vault cannot be taken off this PC (or deleted) now, or null when it can: its files are being transferred
    /// (<see cref="IsVaultBusyWithTransfers"/>), or its folder on this PC holds files not sent to Google Drive yet
    /// (<see cref="CloudFilesProvider.HasUnsentFiles"/>: an unlocked vault sends them by itself, so that counts as a
    /// transfer; a locked one has to be unlocked first). Deleting the folder then would lose them.
    /// </summary>
    internal async Task<(string Title, string Message)?> TransferBlockAsync(VaultProfile vault, bool checkUnsentSyncFolder = true, bool includePendingVirtualUsbSaves = true)
    {
        if (IsVaultBusyWithTransfers(vault.Id, includeExplorerProvider: checkUnsentSyncFolder, includePendingVirtualUsbSaves: includePendingVirtualUsbSaves)) return (TransferBlockTitle, TransferBlockMessage);
        var folder = vault.SyncFolder;
        var localOnly = VaultCatalog.LocalOnlyFolders(vault);
        if (checkUnsentSyncFolder && folder.Length > 0 && await Task.Run(() => CloudFilesProvider.HasFilesOpenForWriting(folder, localOnly)))
            return (Loc.T("編集中のファイルがあります"),
                Loc.F("このPCの保管庫フォルダー（{0}）内に、他のアプリで書き込み用に開いているファイルがあります。データの破損や未保存データの消失を防ぐため、ファイルを保存してアプリを閉じてからもう一度実行してください。", ShownFolder(folder)));
        var open = await Task.Run(() => checkUnsentSyncFolder
            ? VaultFilesInUse.FindInVault(vault)
            : DokanUsbDriveProvider.FindFileInUse(vault.Id));
        if (open is { } inUse)
            return (Loc.T("ファイルが使用中です"), VaultFilesInUse.OperationBlockedMessage(inUse));
        if (!checkUnsentSyncFolder || folder.Length == 0) return null;
        if (!await Task.Run(() => CloudFilesProvider.HasUnsentFiles(folder, localOnly, vault.Id))) return null;
        return _providerFor(vault.Id) is not null
            ? (TransferBlockTitle, TransferBlockMessage)
            : (Loc.T("未送信のファイルがあります"), Loc.F("このPCの保管庫フォルダー（{0}）に、Google ドライブへまだアップロードされていないファイルがあります。データの消失を防ぐため、保管庫を解錠してアップロードが完了してからもう一度実行してください。", ShownFolder(folder)));
    }

    /// <summary>The check of <see cref="TransferBlockAsync"/> with its dialog: false (and the dialog said why) when the vault's files are moving.</summary>
    private async Task<bool> IdleOrToldAsync(VaultProfile vault, Window? owner = null, bool checkUnsentSyncFolder = true, bool includePendingVirtualUsbSaves = true)
    {
        if (await TransferBlockAsync(vault, checkUnsentSyncFolder, includePendingVirtualUsbSaves) is not { } block) return true;
        Dialogs.Message(owner ?? DialogOwner, block.Title, block.Message);
        Refresh();
        return false;
    }

    /// <summary>
    /// "一覧から削除する…": refused while the vault's files are being transferred (checked when pressed and again right
    /// before anything is done), then asked with <see cref="RemoveSummary"/> (Google Drive's vault stays as it is; this
    /// PC's list, key of automatic unlocking, Explorer folder and the vault's folder on this PC go). Then the vault leaves
    /// the list and its key this PC, and its folder on this PC is deleted once Explorer has let go of it
    /// (<see cref="DeleteLocalFolderWhenReleasedAsync"/>).
    /// </summary>
    private async void Remove(VaultProfile vault) => await RunVaultMutationAsync(() => RemoveAsync(vault));

    private async Task RemoveAsync(VaultProfile vault)
    {
        if (!await IdleOrToldAsync(vault, includePendingVirtualUsbSaves: false)) return;
        if (!await ConfirmPendingVirtualUsbSavesAsync(DialogOwner, [vault.Id], Loc.T("一覧から削除する"), Loc.T("未送信の変更を破棄して削除する"))) return;
        if (!ConfirmRemove(DialogOwner, vault, _providerFor(vault.Id) is not null)) return;
        // (something may have started while the dialog was open)
        if (!await IdleOrToldAsync(vault, includePendingVirtualUsbSaves: false)) return;
        if (Windows.DokanUsbDriveProvider.PendingSaveCountFor(vault.Id) > 0
            && !await ConfirmPendingVirtualUsbSavesAsync(DialogOwner, [vault.Id], Loc.T("一覧から削除する"), Loc.T("未送信の変更を破棄して削除する")))
            return;
        // Locked first, while it is still in the list (opus M-9, run-5-opus N2): its transfers are called off, its
        // bridge disconnects and takes its folder out of Explorer (LockedExplorerFolder.HideWhileLocked, which notes the
        // files kept here that were in sync), and only then does the list change. Taken off the list before, a bridge
        // still starting could connect the folder again while it was being emptied.
        NativeUnlock.Lock(vault, forgetRemembered: false);
        await Queue.CancelVaultAsync(vault.Id);
        if (!await ReleasedByExplorerAsync(vault))
        {
            Dialogs.Message(DialogOwner, Loc.T("まだ削除できません"), Loc.T("エクスプローラー連携の終了が完了しませんでした。数秒おいてからもう一度お試しください。"));
            Refresh();
            return;
        }
        if (!Save(settings => settings with { Vaults = settings.Vaults.Where(item => item.Id != vault.Id).ToList() })) return;
        // Its key leaves this PC too: added again, it asks for the password. So does its encrypted search index.
        VaultCloudStatus.Clear(vault.Id);
        NativeUnlock.Forget(vault);
        ForgetSearchIndex(vault);
        _ = DeleteLocalFolderWhenReleasedAsync(vault);
        Dialogs.Message(DialogOwner, Loc.T("一覧から削除しました"),
            Loc.F("「{0}」をこのPCの一覧から削除しました。\nGoogle ドライブ上の保管庫ファイルはそのまま残っているため、いつでも「既存の保管庫を取り込み」から再度追加できます。", vault.Name),
            buttonText: Loc.T("OK"));
    }

    /// <summary>
    /// Set by the tray: a task that ends once the settings saved last are applied to the Explorer bridges (the bridges of
    /// vaults taken off the list, or changed, have stopped: their providers disconnected, their tasks ended). Null in the
    /// tests, where no bridge runs.
    /// </summary>
    internal Func<Task>? BridgesSettled { get; set; }

    /// <summary>
    /// Waits (at most half a minute) until the vault's bridge has let go of its Explorer folder: its provider is
    /// disconnected and Windows no longer has the folder registered as a sync root (a locked vault's bridge unregisters
    /// it, <see cref="LockedExplorerFolder.HideWhileLocked"/>). False when it did not in time.
    /// </summary>
    internal Task<bool> ReleasedByExplorerAsync(VaultProfile vault, bool includeVirtualUsb = true)
    {
        var folder = vault.SyncFolder;
        return Task.Run(async () =>
        {
            bool Held() => _providerFor(vault.Id) is not null
                || (folder.Length > 0 && Windows.ShellSyncRootRegistration.IsRegistered(folder))
                || (includeVirtualUsb && Windows.DokanUsbDriveProvider.IsMountedOrStopping(vault.Id));
            for (var wait = 0; wait < 60 && Held(); wait++) await Task.Delay(TimeSpan.FromMilliseconds(500));
            return !Held();
        });
    }

    /// <summary>
    /// The encrypted copy of a vault's search index on this PC goes with the vault (<see cref="Vault.NativeVault.DeleteSearchIndex"/>),
    /// unless another vault still in the list is the same vault folder.
    /// </summary>
    internal static void ForgetSearchIndex(VaultProfile vault)
    {
        if (vault.EncryptedFolder.Length == 0) return;
        if (AppSettings.Load().Vaults.Any(other => other.Id != vault.Id && string.Equals(other.EncryptedFolder, vault.EncryptedFolder, StringComparison.Ordinal))) return;
        Vault.NativeVault.DeleteSearchIndex(vault.EncryptedFolder);
    }

    /// <summary>"一覧から削除しますか？" with <see cref="RemoveSummary"/> ("しない" has the focus and Enter): true when confirmed.</summary>
    internal static bool ConfirmRemove(Window? owner, VaultProfile vault, bool hasActiveExplorerProvider = false) =>
        Dialogs.Confirm(owner, Loc.T("一覧から削除しますか？"), Loc.F("「{0}」をこのPCの CryptDrive の一覧から削除します。", vault.Name) + "\n" + RemoveTransferNote,
            Loc.T("一覧から削除する"), cancelFirst: true, cancelText: Loc.T("しない"), visual: RemoveSummary(vault, hasActiveExplorerProvider), width: RemoveDialogWidth);

    /// <summary>Under the summary of "一覧から削除しますか？": taking the vault off waits for its transfers.</summary>
    internal static string RemoveTransferNote => Loc.T("※ファイルの転送や Google ドライブへのアップロードが完了するまで、一覧から削除できません。");

    /// <summary>The width of "一覧から削除しますか？": its summary's sentences break between words, never one character alone on a line.</summary>
    internal const double RemoveDialogWidth = 620;

    /// <summary>For the tests: the last deletion of a vault's folder on this PC that was started.</summary>
    internal Task? LastLocalFolderDeletion { get; private set; }

    /// <summary>
    /// The vault's folder on this PC emptied of what is the vault's (<see cref="VaultCatalog.DeleteVaultFolder"/>), once
    /// the vault left the list: first its bridge has stopped for good (<see cref="BridgesSettled"/>) and Windows forgets
    /// the folder's sync root (waited for, up to a minute: a deletion a connected provider saw would delete the files
    /// from the vault too). Then the files found in sync with the vault (<see cref="CloudFilesProvider.InSyncFiles"/>)
    /// go one by one, with the folders left empty (<see cref="LocalCleanup"/>): a file not sent yet, or one put there
    /// meanwhile, stays with its folders (nothing of the user's is lost). True when the folder is gone.
    /// </summary>
    internal Task<bool> DeleteLocalFolderWhenReleasedAsync(VaultProfile vault)
    {
        var folder = vault.SyncFolder;
        if (folder.Length == 0) return Task.FromResult(true);
        var localOnly = VaultCatalog.LocalOnlyFolders(vault);
        var settled = BridgesSettled?.Invoke() ?? Task.CompletedTask;
        var deletion = Task.Run(async () =>
        {
            try { await settled.WaitAsync(TimeSpan.FromMinutes(1)); }
            catch (Exception error)
            {
                Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: the vault's bridge did not stop ({AppLog.Describe(error)}); its folder on this PC was left as it is.");
                return false;
            }
            for (var wait = 0; wait < 120 && (_providerFor(vault.Id) is not null || Windows.ShellSyncRootRegistration.IsRegistered(folder)); wait++)
                await Task.Delay(TimeSpan.FromMilliseconds(500));
            if (_providerFor(vault.Id) is not null || Windows.ShellSyncRootRegistration.IsRegistered(folder))
            {
                Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: Explorer still uses the vault's folder; it was left as it is.");
                return false;
            }
            var deleted = false;
            await RunSyncFolderCleanupExclusivelyAsync(vault.Id, folder, ct =>
            {
                if (ct.IsCancellationRequested) return;
                // Re-load current settings right before cleanup (P1-6a): if settings cannot be read, or another registered
                // vault or active provider now claims this folder (e.g. immediate re-import with the same name), abort safely.
                var current = AppSettings.Load();
                if (current.Unread)
                {
                    Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: settings.json could not be read; its folder on this PC was left as it is.");
                    return;
                }
                var others = current.Vaults.Where(other => other.Id != vault.Id).ToList();
                var fullFolder = Normalize(folder);
                if (VaultCatalog.VaultFolderDeletionProblem(folder, others) is not null
                    || Windows.ShellSyncRootRegistration.IsRegistered(folder)
                    || _providerFor(vault.Id) is not null
                    || others.Any(other => _providerFor(other.Id) is { } active && Normalize(active.Root).Equals(fullFolder, StringComparison.OrdinalIgnoreCase))
                    || _providers().Any(active => Normalize(active.Root).Equals(fullFolder, StringComparison.OrdinalIgnoreCase)))
                {
                    Console.WriteLine($"{AppLog.Redacted(vault.Id)}: folder is now claimed by another vault or cannot be deleted; background cleanup skipped.");
                    return;
                }
                try
                {
                    // (the files the vault holds, read before the note of those kept in sync at the lock goes)
                    var verified = CloudFilesProvider.InSyncFiles(folder, localOnly, vaultId: vault.Id);
                    deleted = VaultCatalog.DeleteVaultFolder(folder, others, verified, localOnly);
                    Windows.LockedExplorerFolder.TakeHiddenMark(folder);
                    // (the vault's sync baselines and conflict-copy records on this PC go too: they named its files, and the vault is
                    // no longer on this PC's list, Fable N-6. Its provider has let go of the folder above, so nothing writes them again)
                    Windows.SyncState.ForgetRecordsOf(folder, vault.Id);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"{AppLog.Redacted(vault.Id)}: could not clean up local folder: {AppLog.Describe(error)}");
                }
            });
            return deleted;
        });
        LastLocalFolderDeletion = deletion;
        return deletion;
    }

    /// <summary>The words typed to confirm deleting a vault for good (as GitHub asks for a repository's name).</summary>
    internal const string DeletePhrase = "delete my data";

    /// <summary>
    /// "保管庫を削除する…": deleting the vault itself, refused while its files are being transferred (checked when
    /// pressed, and again right before deleting), and guarded twice so it never happens by mistake. First the vault's
    /// current password (checked; without it nothing goes on), then a warning where <see cref="DeletePhrase"/> has to be
    /// typed by hand (pasting is refused) before "保管庫を削除する" can be pressed. Then the vault is locked (its transfers
    /// called off and stopped), its folder in Google Drive goes to Drive's trash (restorable there for 30 days), and it
    /// leaves this PC: the list, the key of automatic unlocking, its Explorer folder and its folder on this PC.
    /// </summary>
    private async void DeleteVault(VaultProfile vault) => await RunVaultMutationAsync(() => DeleteVaultAsync(vault));

    private async Task DeleteVaultAsync(VaultProfile vault)
    {
        await Task.Yield();
        if (!Google.GoogleAccount.IsVaultAccountSignedIn(vault))
        {
            Dialogs.Message(DialogOwner, Loc.T("保管庫を削除できません"), Loc.T("Google アカウントにログインすると削除できます。"));
            return;
        }
        if (!await IdleOrToldAsync(vault)) return;
        var windowTitle = $"CryptDrive - {vault.Name}";
        // Step 1: the vault's owner, by its password.
        if (Dialogs.AskSecret(DialogOwner, Loc.T("保管庫の削除：本人の確認"),
                Loc.F("「{0}」を削除する前に、本人確認のため保管庫の現在のパスワードを入力してください。", vault.Name),
                Loc.T("今のパスワード"), Loc.T("次へ"),
                verify: typed => VaultUnlocking.Attempt(() =>
                {
                    var key = VaultKeys.UnlockWithPassword(vault.EncryptedFolder, typed, preferOnline: true);
                    try { if (NativeUnlock.IsWrong(vault, key)) throw new System.Security.Cryptography.CryptographicException(Loc.T("この保管庫の鍵ではありません。")); }
                    finally { System.Security.Cryptography.CryptographicOperations.ZeroMemory(key); }
                }, Loc.T("パスワードが違います。")),
                verifying: Loc.T("確認中…"), windowTitle: windowTitle, cancelText: Dialogs.Stop) is null) return;
        // Step 2: the words typed by hand, then the deletion itself while the progress popup runs.
        var deleted = Dialogs.ConfirmTyped(DialogOwner, DeleteVaultQuestion(vault.Name),
            Loc.F("保管庫（{0}）を削除します。削除すると保管庫内のファイルはすべて使えなくなります。", vault.DrivePath.Length > 0 ? vault.DrivePath : vault.Name) + "\n\n" + DeleteVaultExplanation(vault, _providerFor(vault.Id) is not null),
            DeletePhrase, Loc.T("保管庫を削除する"),
            async () =>
            {
                if (!AppSettings.Load().Vaults.Any(v => v.Id == vault.Id)) return null;
                // (something may have started meanwhile: said in the dialog, nothing done)
                if (await TransferBlockAsync(vault) is { } block) return block.Message;
                // The vault is locked first: its transfers are called off and its Explorer bridge disconnects before
                // Drive trashes the vault (C-01, matching RemoveAsync). Its remembered key stays until Drive has
                // trashed the vault: a failed request leaves everything as it was.
                NativeUnlock.Lock(vault, forgetRemembered: false);
                await Queue.CancelVaultAsync(vault.Id);
                if (!await ReleasedByExplorerAsync(vault))
                    return Loc.T("エクスプローラー連携の終了が完了しませんでした。数秒おいてからもう一度お試しください。");
                await Google.GoogleDriveVaults.TrashVaultFolderAsync(vault, CancellationToken.None);
                return null;
            },
            Loc.T("削除中…"),
            progressHeading: Loc.T("保管庫を削除しています"),
            progressDetail: Loc.F("「{0}」を Google ドライブのごみ箱へ移動しています…", vault.Name),
            progressSubtext: Loc.T("このPCの連携とローカルデータも整理しています。しばらくお待ちください。"),
            progressAutomationId: "DeletingVaultProgressDialog");
        if (!deleted || !AppSettings.Load().Vaults.Any(v => v.Id == vault.Id)) { Refresh(); return; }
        // Only now, with the vault in Drive's trash and its bridge let go of its folder (locked above): this PC's list,
        // the key of automatic unlocking, and (once saved) what of the vault its folder on this PC holds.
        _vaultSettingsWindow?.Close();
        if (!Save(settings => settings with { Vaults = settings.Vaults.Where(item => item.Id != vault.Id).ToList() })) { Refresh(); return; }
        VaultCloudStatus.Clear(vault.Id);
        NativeUnlock.Forget(vault);
        ForgetSearchIndex(vault);
        _ = DeleteLocalFolderWhenReleasedAsync(vault);
        Dialogs.Message(DialogOwner, Loc.T("保管庫を削除しました"), Loc.F("「{0}」の保管庫フォルダーを Google ドライブのごみ箱へ移し、このPCの一覧とローカルデータを削除しました。30日以内であれば Google ドライブのごみ箱から復元できます（30日後に Google ドライブ側で自動削除されます）。", vault.Name), buttonText: Loc.T("OK"));
    }

    /// <summary>The question of the last step of deleting a vault: what it really does (Google Drive's trash) in its heading.</summary>
    internal static string DeleteVaultQuestion(string vaultName) => Loc.F("「{0}」を削除しますか？\n（Google ドライブのごみ箱へ移動）", vaultName);

    /// <summary>
    /// Shared two-row neutral summary card used by both single-vault removal (<see cref="RemoveSummary"/>) and
    /// Google account removal (<see cref="AccountRemoveSummary"/>): Row 1 states that Google Drive files stay intact
    /// (<c>RemoveSummaryCloud</c>); Row 2 states that this PC's local data is deleted (<c>RemoveSummaryPc</c>), optionally
    /// listing the local sync folder paths to be cleaned up.
    /// </summary>
    internal static Border BuildRemoveSummaryCard(
        string cloudTitle, string cloudResult, string cloudDetail,
        string pcTitle, string pcResult, string pcDetail,
        IReadOnlyList<string>? shownFolders = null)
    {
        var rows = new Grid();
        rows.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        rows.ColumnDefinitions.Add(new ColumnDefinition());
        void Row(string glyph, string what, string result, string detail, string automationId, IReadOnlyList<string>? folders = null)
        {
            var index = rows.RowDefinitions.Count;
            rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var icon = new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 18, Margin = new Thickness(0, 1, 12, 0), VerticalAlignment = VerticalAlignment.Top, Opacity = 0.85 };
            Grid.SetRow(icon, index);
            rows.Children.Add(icon);
            var text = new TextBlock { TextWrapping = TextWrapping.Wrap, LineHeight = 21, Margin = new Thickness(0, 0, 0, index == 0 ? 10 : 0) };
            text.Inlines.Add(new System.Windows.Documents.Run(what) { FontWeight = FontWeights.SemiBold });
            text.Inlines.Add(new System.Windows.Documents.Run(Loc.T("：")));
            text.Inlines.Add(new System.Windows.Documents.Run(result) { FontWeight = FontWeights.Bold });
            text.Inlines.Add(new System.Windows.Documents.LineBreak());
            text.Inlines.Add(new System.Windows.Documents.Run(detail) { FontSize = 12.5 });
            if (folders is { Count: > 0 })
            {
                foreach (var folder in folders)
                {
                    if (string.IsNullOrEmpty(folder)) continue;
                    text.Inlines.Add(new System.Windows.Documents.LineBreak());
                    text.Inlines.Add(new System.Windows.Documents.Run(folder) { FontSize = 12.5, FontFamily = new FontFamily("Segoe UI") });
                }
            }
            System.Windows.Automation.AutomationProperties.SetAutomationId(text, automationId);
            Grid.SetRow(text, index);
            Grid.SetColumn(text, 1);
            rows.Children.Add(text);
        }
        Row("", cloudTitle, cloudResult, cloudDetail, "RemoveSummaryCloud");
        Row("", pcTitle, pcResult, pcDetail, "RemoveSummaryPc", shownFolders);
        var panel = new Border
        {
            Child = rows, Padding = new Thickness(16, 12, 16, 12), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        panel.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        panel.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(panel, "RemoveSummary");
        return panel;
    }

    /// <summary>
    /// What "一覧から削除しますか？" does, in one plain panel the width of the dialog (a neutral card: nothing in it
    /// looks chosen or selectable): two rows, each with its icon, a bold result and why. Google Drive's vault stays as
    /// it is; this PC's data of the vault (the list, the key of automatic unlocking, the Explorer entry and the
    /// vault's folder on this PC with what is kept offline in it) is all deleted.
    /// </summary>
    internal static Border RemoveSummary(VaultProfile vault, bool hasActiveExplorerProvider = false)
    {
        var folder = LocalOfflineFolderForRemoval(vault, hasActiveExplorerProvider);
        return BuildRemoveSummaryCard(
            Loc.T("Google ドライブ上の保管庫"),
            Loc.T("そのまま残ります"),
            Loc.T("暗号化されたファイルは消えません。「既存の保管庫を取り込み」からいつでも戻せます。"),
            Loc.T("このPCのデータ"),
            Loc.T("すべて削除します"),
            folder is not null
                ? Loc.T("CryptDrive の一覧、自動解錠キー、エクスプローラーの表示、およびこのPCの保管庫フォルダー内のオフラインデータを削除します。")
                : Loc.T("CryptDrive の一覧と自動解錠キーを削除します。"),
            folder is not null ? [folder] : null);
    }

    /// <summary>
    /// What "アカウントをアプリから削除しますか？" does, reusing <see cref="BuildRemoveSummaryCard"/>: Google account and
    /// Google Drive vaults remain untouched, while this PC's sign-in record, registered vaults list, automatic unlock
    /// keys, Explorer entries, and local offline vault folders for the account are all deleted.
    /// </summary>
    internal static Border AccountRemoveSummary(IReadOnlyList<VaultProfile> ownVaults, Func<string, bool>? hasActiveExplorerProvider = null)
    {
        var folders = ownVaults
            .Select(vault => LocalOfflineFolderForRemoval(vault, hasActiveExplorerProvider?.Invoke(vault.Id) ?? false))
            .Where(folder => folder is not null)
            .Select(folder => folder!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var pcDetail = folders.Count > 0
            ? Loc.T("このPCのログイン情報、登録中の保管庫一覧、自動解錠キー、エクスプローラーの表示、およびこのPCの保管庫フォルダー内のオフラインデータをすべて削除します。")
            : ownVaults.Count > 0
                ? Loc.T("このPCのログイン情報、登録中の保管庫一覧、および自動解錠キーをすべて削除します。")
                : Loc.T("このPCに保存された Google アカウントのログイン情報を削除します。");
        return BuildRemoveSummaryCard(
            Loc.T("Google ドライブ上の保管庫"),
            Loc.T("そのまま残ります"),
            Loc.T("Google アカウント自体や、Google ドライブ上の暗号化された保管庫ファイルは消えません。"),
            Loc.T("このPCのデータ"),
            Loc.T("すべて削除します"),
            pcDetail,
            folders.Count > 0 ? folders : null);
    }

    /// <summary>Moves a vault in Google Drive into "/My Drive/CryptDrive" (a move inside Drive; the vault keeps working).</summary>
    private async void MoveIntoDriveCloudFolder(VaultProfile vault)
    {
        var shouldRefresh = false;
        await RunVaultMutationAsync(async () =>
        {
            try
            {
                if (!await IdleOrToldAsync(vault)) return;
                if (!Dialogs.Confirm(DialogOwner, Loc.F("「{0}」フォルダーへ移す", VaultCatalog.CloudFolderName),
                        Loc.F("保管庫「{0}」のフォルダーを Google ドライブ内の「/My Drive/{1}」へ移動します。\n\n・Google ドライブ内での移動のため、ファイルの再アップロードは起きず中身も変わりません。\n・Cryptomator アプリや別のPCでこの保管庫を使っている場合は、新しい場所から追加し直してください。", vault.Name, VaultCatalog.CloudFolderName), Loc.T("移す"), cancelText: Loc.T("しない")))
                    return;
                if (!await IdleOrToldAsync(vault)) return;
                var path = await Google.GoogleDriveVaults.MoveIntoCloudFolderAsync(vault, CancellationToken.None);
                if (!Save(current => current with { Vaults = current.Vaults.Select(item => item.Id == vault.Id ? item with { DrivePath = path } : item).ToList() })) return;
                Dialogs.Message(DialogOwner, Loc.T("移しました"), Loc.F("保管庫「{0}」を「{1}」へ移しました。", vault.Name, path));
                shouldRefresh = true;
            }
            catch (Exception error)
            {
                Dialogs.Message(DialogOwner, Loc.T("移せませんでした"), Loc.F("{0}\n\n保管庫は元の場所のままです。", error.Message));
                shouldRefresh = true;
            }
        });
        if (shouldRefresh) Refresh();
    }

    // ---------------------------------------------------------------- the Google account

    internal enum AuthFlowStage { Idle, PickingJson, VerifyingClient, SigningIn, SignInRetryable }

    private AuthFlowStage _authFlow;
    private bool IsAuthBusy => _authFlow != AuthFlowStage.Idle;
    private bool IsSigningIn => _authFlow is AuthFlowStage.SigningIn or AuthFlowStage.SignInRetryable;
    private bool IsVerifyingClient => _authFlow == AuthFlowStage.VerifyingClient;
    private bool IsPickingJson => _authFlow == AuthFlowStage.PickingJson;
    private string? _signInUrl;

    /// <summary>
    /// Triggered directly from the notification-area flyout's "Googleにログイン" button without opening a settings menu:
    /// signs in immediately if a key is already registered, or opens the JSON file picker directly.
    /// </summary>
    public void QuickSignInFromTray()
    {
        if (!StoreLicense.IsLicensed)
        {
            if (Google.GoogleAuth.HasClient)
            {
                Show(Page.Vaults);
                PromptLicenseUpgradeDialog();
            }
            else
            {
                Show(Page.Account);
                ShowGoogleSetupWizardDialog();
            }
            return;
        }
        // Already signing in (or choosing the file), or signed in meanwhile: "アカウント" (where the account is) shows why,
        // instead of the button doing nothing.
        if (IsAuthBusy || Google.GoogleAccount.IsSignedIn)
        {
            Show(Page.Account);
            return;
        }
        if (Google.GoogleAuth.HasClient)
        {
            _ = SignInToGoogleAsync(new Google.GoogleSignInRequest());
            return;
        }
        RegisterGoogleClientFromJson();
    }

    /// <summary>
    /// Wraps <see cref="DemoVaultCard"/> in the same <see cref="AccountGroup"/> frame used for real accounts.
    /// </summary>
    private Border DemoAccountGroup() =>
        AccountGroup(
            DemoVault.DemoAccountGroupKey,
            Loc.F("Google ドライブ · {0}（デモ表示）", DemoVault.DemoAccountEmail),
            [DemoVault.Profile],
            body => body.Children.Add(DemoVaultCard()),
            summaryOverride: Loc.F("{0} 個の保管庫（{1} 個解錠中）", 1, 1));

    /// <summary>
    /// Read-only remote Demo Vault card shown on "保管庫" while unlicensed.
    /// Mirrors <see cref="VaultRow"/> so users can preview real vault layout, sample videos, and AES-256
    /// Cryptomator <c>.c9r</c> encryption before purchase. Connects lazily only when opened.
    /// </summary>
    private Border DemoVaultCard()
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.Children.Add(new Image { Source = AppIconImage, Width = 32, Height = 32, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top });

        var body = new StackPanel();
        Grid.SetColumn(body, 1);

        var titleRow = new WrapPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleRow.Children.Add(Strong(Loc.T("デモ保管庫"), 15));
        titleRow.Children.Add(AccountBadge("#16A34A", Loc.T("閲覧専用デモ"), "DemoVaultBadge"));
        body.Children.Add(titleRow);

        body.Children.Add(new TextBlock
        {
            Text = Loc.T("/マイドライブ/CryptDrive/デモ保管庫（サンプル表示）"),
            FontSize = 12,
            Opacity = 0.7,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var status = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        status.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        status.ColumnDefinitions.Add(new ColumnDefinition());
        status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        status.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        status.Children.Add(new TextBlock
        {
            Text = "\uE785",
            FontFamily = IconFont,
            FontSize = 11,
            Foreground = (Brush)new BrushConverter().ConvertFromString("#16A34A")!,
            Margin = new Thickness(0, 2, 6, 0),
            VerticalAlignment = VerticalAlignment.Top
        });
        var stateWords = new TextBlock
        {
            Text = Loc.T("解錠中（インターネット経由でサンプル動画・暗号化ファイルを体験できます）"),
            FontSize = 12,
            TextWrapping = TextWrapping.Wrap
        };
        Grid.SetColumn(stateWords, 1);
        status.Children.Add(stateWords);
        var syncPreview = new TextBlock
        {
            Text = Loc.T("製品版ではエクスプローラーの左側に保管庫フォルダーが統合されます"),
            FontSize = 11.5,
            Opacity = 0.65,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Grid.SetRow(syncPreview, 1);
        Grid.SetColumn(syncPreview, 1);
        status.Children.Add(syncPreview);
        body.Children.Add(status);

        var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
        void AddAction(Button button) { button.Margin = new Thickness(0, 0, 8, 4); actions.Children.Add(button); }

        var lockBtn = ActionButton(Loc.T("ロックする"), () => PromptLicenseUpgradeDialog(demoReadOnly: true), glyph: "\uE72E");
        lockBtn.MinWidth = LockButtonWidth;
        System.Windows.Automation.AutomationProperties.SetAutomationId(lockBtn, "DemoLockVaultButton");
        AddAction(lockBtn);

        var openDemo = ActionButton(Loc.T("CryptDriveで開く"), () => OpenExplorer(DemoVault.VaultId), accent: true, glyph: "\uE838");
        System.Windows.Automation.AutomationProperties.SetAutomationId(openDemo, "OpenDemoVaultButton");
        AddAction(openDemo);

        var openExplorerBtn = ActionButton(Loc.T("エクスプローラーで開く"), () => PromptLicenseUpgradeDialog(demoReadOnly: true), glyph: "\uEC50");
        System.Windows.Automation.AutomationProperties.SetAutomationId(openExplorerBtn, "DemoOpenInExplorerButton");
        AddAction(openExplorerBtn);

        var settingsBtn = ActionButton(Loc.T("設定"), () => PromptLicenseUpgradeDialog(demoReadOnly: true), glyph: "\uE713");
        System.Windows.Automation.AutomationProperties.SetAutomationId(settingsBtn, "DemoVaultSettingsButton");
        AddAction(settingsBtn);

        var ciphertextBtn = ActionButton(Loc.T("暗号化されたファイルを見る"), () => LastDemoCiphertextOpenTaskForTesting = OpenDemoCiphertextFolderAsync(), glyph: "\uE8DA");
        System.Windows.Automation.AutomationProperties.SetAutomationId(ciphertextBtn, "OpenDemoCiphertextFolderButton");
        AddAction(ciphertextBtn);

        body.Children.Add(actions);
        grid.Children.Add(body);

        var below = new StackPanel();
        Grid.SetColumn(below, 1);
        Grid.SetRow(below, 1);
        below.Children.Add(Divider());
        var demoAutoUnlock = ToggleSwitch(false, on => { if (on) { PromptLicenseUpgradeDialog(demoReadOnly: true); Refresh(); } });
        System.Windows.Automation.AutomationProperties.SetAutomationId(demoAutoUnlock, "DemoAutoUnlockSwitch");
        below.Children.Add(QuickSetting(Loc.T("このPCで自動解錠する"), null, demoAutoUnlock));
        grid.Children.Add(below);

        var frame = Card(grid, 8);
        System.Windows.Automation.AutomationProperties.SetAutomationId(frame, "DemoVaultCard");
        return frame;
    }

    /// <summary>
    /// Clean single-CTA Google Drive connection card shown on "アカウント" while signed out and directly below STEP 1
    /// on "保管庫" while unlicensed and signed out. Opens the ADV-style step-by-step popup wizard
    /// (<see cref="ShowGoogleSetupWizardDialog"/>) instead of crowding the main page with inline tabs and screenshots.
    /// </summary>
    private Border DirectGoogleConnectCard()
    {
        var card = new StackPanel();
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "DirectGoogleConnectCard");

        if (Google.GoogleAuth.HasClient)
        {
            if (!StoreLicense.IsLicensed)
            {
                card.Children.Add(Strong(Loc.T("Google ドライブ API 接続キー（登録済み）"), 14));
                card.Children.Add(Caption(Loc.F("OAuth 接続キーの簡易確認は完了しています（プロジェクト: {0}）。Google ログインと Drive の読み書きは購入後に利用できます。", Google.GoogleAuth.ClientProject ?? Loc.T("登録済み"))));
                var actions = new WrapPanel { Margin = new Thickness(0, 8, 0, 0) };
                var openGuide = ActionButton(Loc.T("別の JSON キーに入れ替える…"), ShowGoogleSetupWizardDialog, glyph: "\uE8AB");
                openGuide.Margin = new Thickness(0, 0, 8, 4);
                System.Windows.Automation.AutomationProperties.SetAutomationId(openGuide, "OpenGoogleSetupWizardButton");
                actions.Children.Add(openGuide);
                var exportJson = ActionButton(Loc.T("接続キー（JSON）をバックアップ…"), ExportGoogleClientJson, glyph: "\uE74E");
                exportJson.Margin = new Thickness(0, 0, 0, 4);
                System.Windows.Automation.AutomationProperties.SetAutomationId(exportJson, "ExportGoogleClient");
                actions.Children.Add(exportJson);
                card.Children.Add(actions);
                var compact = Card(card, 10);
                compact.Padding = new Thickness(16, 10, 16, 10);
                return compact;
            }

            card.Children.Add(Strong(Loc.T("Google ドライブにログイン"), 15));
            card.Children.Add(Caption(Loc.F("接続キーは登録済みです（プロジェクト: {0}）。下のボタンを押すとブラウザーが開きます。", Google.GoogleAuth.ClientProject ?? "?")));
            var licensedActions = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 12, 0, 0) };
            var licensedGuide = ActionButton(Loc.T("別の JSON キーに入れ替える…"), ShowGoogleSetupWizardDialog, glyph: "\uE8AB");
            licensedGuide.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(licensedGuide, "OpenGoogleSetupWizardButton");
            DockPanel.SetDock(licensedGuide, Dock.Left);
            licensedActions.Children.Add(licensedGuide);
            var licensedSignIn = ActionButton(Loc.T("Google にログイン"),
                () => _ = SignInToGoogleAsync(new Google.GoogleSignInRequest()), accent: true, glyph: "\uE77B");
            licensedSignIn.Margin = new Thickness(8, 0, 0, 0);
            licensedSignIn.HorizontalAlignment = HorizontalAlignment.Right;
            System.Windows.Automation.AutomationProperties.SetAutomationId(licensedSignIn, "SignInGoogleButton");
            licensedActions.Children.Add(licensedSignIn);
            card.Children.Add(licensedActions);
            return Card(card, 16);
        }

        card.Children.Add(Strong(Loc.T("Google ドライブを接続"), 15));
        if (Google.GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true) is { } sister)
        {
            card.Children.Add(Caption(Loc.F("この PC で設定済みの PlainDrive の接続キー（プロジェクト: {0}）が見つかりました。そのまま共通で使えます。", sister.Project ?? Loc.T("設定済み"))));
            var actions = new WrapPanel { Margin = new Thickness(0, 12, 0, 0) };
            var importSister = ActionButton(
                Loc.T("PlainDrive の接続キー（JSON）を有効にする"),
                () => _ = ActivateSisterClientAsync(),
                accent: true,
                glyph: "\uE73E");
            importSister.Margin = new Thickness(0, 0, 8, 4);
            System.Windows.Automation.AutomationProperties.SetAutomationId(importSister, "ImportSisterGoogleClientButton");
            actions.Children.Add(importSister);

            var openWizard = ActionButton(Loc.T("Google ドライブ接続ガイドを開く…"), ShowGoogleSetupWizardDialog, accent: false, glyph: "\uE8E5");
            openWizard.Margin = new Thickness(0, 0, 0, 4);
            System.Windows.Automation.AutomationProperties.SetAutomationId(openWizard, "OpenGoogleSetupWizardButton");
            actions.Children.Add(openWizard);

            card.Children.Add(actions);
            return Card(card, 16);
        }
        card.Children.Add(Caption(Loc.T("初回のみ Google ドライブ接続用のキー（JSON ファイル）を設定します（無料）。ガイドに沿って順番に進められます。")));
        var defaultWizard = ActionButton(Loc.T("Google ドライブ接続ガイドを開く…"), ShowGoogleSetupWizardDialog, accent: true, glyph: "\uE8E5");
        System.Windows.Automation.AutomationProperties.SetAutomationId(defaultWizard, "OpenGoogleSetupWizardButton");
        var ctaRow = Row(defaultWizard);
        ctaRow.Margin = new Thickness(0, 12, 0, 0);
        card.Children.Add(ctaRow);
        return Card(card, 16);
    }

    internal readonly record struct VerifyTiming(
        int Step1Ms,
        int Step2Ms,
        int StepPauseMs,
        int CompleteHoldMs,
        int Step1Pct,
        int SpinnerMs,
        string Easing)
    {
        public static VerifyTiming Default => new(
            Step1Ms: 950,
            Step2Ms: 1250,
            StepPauseMs: 180,
            CompleteHoldMs: 500,
            Step1Pct: 50,
            SpinnerMs: 800,
            Easing: "easeOut");
    }

    private static VerifyTiming LoadVerifyTiming() => VerifyTiming.Default;

    internal enum StandaloneSetupCloseChoice
    {
        ContinueSetup,
        TryDemoVault,
        ExitApp
    }

    internal enum SisterClientPromptOutcome
    {
        Deferred,
        Enabled,
        ConfigureOther
    }

    internal SisterClientPromptOutcome PromptSisterClientStartupDialog(Google.GoogleAuth.SisterClientInfo sister)
    {
        var outcome = SisterClientPromptOutcome.Deferred;
        var closed = false;

        var promptDlg = Dialogs.Create(null, Loc.T("PlainDrive の接続キーが見つかりました"), 540);
        _activeSetupWizardDialog = promptDlg;
        try
        {
            System.Windows.Automation.AutomationProperties.SetAutomationId(promptDlg, "SisterClientPromptDialog");
            promptDlg.ShowInTaskbar = true;
            promptDlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var otherKeyLink = Dialogs.Link(Loc.T("別のキーを設定…"), maxWidth: 180, margin: new Thickness(12, 0, 8, 0));
            System.Windows.Automation.AutomationProperties.SetAutomationId(otherKeyLink, "SisterPromptOtherKeyLink");

            var laterBtn = Dialogs.Action(Loc.T("あとで"));
            System.Windows.Automation.AutomationProperties.SetAutomationId(laterBtn, "SisterPromptLaterButton");

            var enableBtn = Dialogs.Action(Loc.T("有効にする"), accent: true);
            System.Windows.Automation.AutomationProperties.SetAutomationId(enableBtn, "SisterPromptEnableButton");

            var body = Dialogs.Content(promptDlg, Dialogs.RoleFooter(promptDlg, back: laterBtn, accept: enableBtn, harm: DialogHarm.None, middle: otherKeyLink));
            body.Children.Add(Dialogs.Heading(Loc.T("PlainDrive の接続キー（JSON）を有効にしますか？")));
            body.Children.Add(Dialogs.Body(Loc.F("この PC で設定済みの PlainDrive の Google ドライブ接続キー（プロジェクト: {0}）をそのまま共通で使えます。\n\n「あとで」を選んだ場合も、デモ保管庫や設定画面を見たあと、「アカウント」画面からいつでも有効にできます。", sister.Project ?? Loc.T("設定済み"))));

            promptDlg.Closing += (_, e) =>
            {
                if (IsVerifyingClient && !CanBypassOwnedDialogCloseGuard)
                    e.Cancel = true;
            };
            promptDlg.Closed += (_, _) =>
            {
                closed = true;
                if (ReferenceEquals(_activeSetupWizardDialog, promptDlg))
                    _activeSetupWizardDialog = null;
            };

            otherKeyLink.Click += (_, _) =>
            {
                if (IsVerifyingClient || closed) return;
                outcome = SisterClientPromptOutcome.ConfigureOther;
                RememberDismissedSisterClient(sister.Id);
                promptDlg.Close();
            };

            laterBtn.Click += (_, _) =>
            {
                if (IsVerifyingClient || closed) return;
                outcome = SisterClientPromptOutcome.Deferred;
                RememberDismissedSisterClient(sister.Id);
                promptDlg.Close();
            };

            enableBtn.Click += async (_, _) =>
            {
                if (IsAuthBusy || closed) return;
                _authFlow = AuthFlowStage.VerifyingClient;
                enableBtn.Content = Loc.T("確認中…");
                enableBtn.IsEnabled = false;
                laterBtn.IsEnabled = false;
                otherKeyLink.IsEnabled = false;
                try
                {
                    await Google.GoogleAuth.VerifyClientConnectivityAsync(sister.Id, sister.Secret);
                    if (closed) return;
                    Google.GoogleAuth.RegisterClient(sister.Id, sister.Secret, sister.Project);
                    ClearDismissedSisterClient();
                    outcome = SisterClientPromptOutcome.Enabled;
                    if (_authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle;
                    promptDlg.Close();
                }
                catch (Exception error)
                {
                    if (_authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle;
                    if (!closed)
                    {
                        Dialogs.Message(promptDlg, Loc.T("接続キーを確認できませんでした"), error.Message);
                        enableBtn.Content = Loc.T("有効にする");
                        enableBtn.IsEnabled = true;
                        laterBtn.IsEnabled = true;
                        otherKeyLink.IsEnabled = true;
                        enableBtn.Focus();
                    }
                }
                finally
                {
                    if (_authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle;
                }
            };

            promptDlg.Loaded += (_, _) =>
            {
                ComeToFront(promptDlg);
                enableBtn.Focus();
            };

            Dialogs.Show(promptDlg);
        }
        finally
        {
            if (ReferenceEquals(_activeSetupWizardDialog, promptDlg) && (Dialogs.ShowForTesting is null || !promptDlg.IsVisible))
                _activeSetupWizardDialog = null;
        }

        if (outcome == SisterClientPromptOutcome.Deferred && !AllowClose)
            RememberDismissedSisterClient(sister.Id);
        return outcome;
    }

    internal async Task<bool> ActivateSisterClientAsync()
    {
        if (IsAuthBusy) return false;
        if (Google.GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true) is not { } sister)
        {
            Dialogs.Message(
                DialogOwner,
                Loc.T("PlainDrive の接続キーが見つかりませんでした"),
                Loc.T("PlainDrive の接続キー（google-client.json）が見つからないか、すでに同じキーが登録されています。"));
            if (IsVisible) Refresh();
            return false;
        }
        var verified = await RunUnlicensedClientVerificationDialogAsync(() => (sister.Id, sister.Secret, sister.Project));
        if (verified)
        {
            ClearDismissedSisterClient();
            if (IsVisible) Refresh();
        }
        return verified;
    }

    internal const double VerifyDonePopupWidth = 460, VerifyDonePopupHeight = 256;

    internal Window BuildVerifyDonePopup(Window? owner, Action onPurchase, Action onEnterApp)
    {
        var donePopup = Dialogs.Create(owner, Loc.T("登録完了"), VerifyDonePopupWidth);
        donePopup.SizeToContent = SizeToContent.Manual;
        FitToScreen(donePopup, VerifyDonePopupWidth, VerifyDonePopupHeight);
        System.Windows.Automation.AutomationProperties.SetAutomationId(donePopup, "GoogleSetupVerifyDonePopup");

        var popupPurchaseLink = Dialogs.Link(Loc.T("製品版購入へ進む…"), maxWidth: 200, margin: new Thickness(0));
        popupPurchaseLink.VerticalAlignment = VerticalAlignment.Center;
        System.Windows.Automation.AutomationProperties.SetAutomationId(popupPurchaseLink, "VerifyDonePopupPurchaseLink");
        popupPurchaseLink.Click += (_, _) =>
        {
            onPurchase();
            donePopup.Close();
        };

        var popupOkBtn = Dialogs.Action(Loc.T("OK（アプリを試す）"), accent: true);
        popupOkBtn.MinWidth = 156;
        popupOkBtn.Height = 32;
        popupOkBtn.Padding = new Thickness(14, 0, 14, 0);
        popupOkBtn.IsDefault = true;
        System.Windows.Automation.AutomationProperties.SetAutomationId(popupOkBtn, "VerifyDonePopupOkButton");
        popupOkBtn.Click += (_, _) =>
        {
            onEnterApp();
            donePopup.Close();
        };

        var popupBody = Dialogs.Content(donePopup, Dialogs.Footer(aside: popupPurchaseLink, popupOkBtn));
        popupBody.Children.Add(Dialogs.Heading(Loc.T("JSON の登録が完了しました！")));
        popupBody.Children.Add(new TextBlock
        {
            Text = Loc.T("OAuth 接続キーの簡易確認が完了し、登録しました（Google ログイン・Drive 読み書きは購入後）。\nこのままインターネット経由のデモ保管庫をお試しいただけます。"),
            FontSize = 13.5,
            Opacity = 0.88,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 21
        });
        donePopup.Loaded += (_, _) => popupOkBtn.Focus();
        return donePopup;
    }

    internal StandaloneSetupCloseChoice PromptStandaloneSetupCloseChoice(Window wizardDialog)
    {
        var choice = StandaloneSetupCloseChoice.ContinueSetup;
        var closeDlg = Dialogs.Create(wizardDialog, Loc.T("接続設定を中断しますか？"), 640);
        System.Windows.Automation.AutomationProperties.SetAutomationId(closeDlg, "SetupCloseChoiceDialog");

        var continueBtn = Dialogs.Action(Loc.T("設定を続ける"), resourceHost: closeDlg);
        System.Windows.Automation.AutomationProperties.SetAutomationId(continueBtn, "SetupCloseContinueButton");
        continueBtn.Click += (_, _) =>
        {
            choice = StandaloneSetupCloseChoice.ContinueSetup;
            closeDlg.Close();
        };

        var exitBtn = Dialogs.Action(Loc.T("アプリを終了"), resourceHost: closeDlg);
        System.Windows.Automation.AutomationProperties.SetAutomationId(exitBtn, "SetupCloseExitButton");
        exitBtn.Click += (_, _) =>
        {
            choice = StandaloneSetupCloseChoice.ExitApp;
            closeDlg.Close();
        };

        var tryDemoBtn = Dialogs.Action(Loc.T("設定せずにデモ保管庫を試す"), accent: true, resourceHost: closeDlg);
        System.Windows.Automation.AutomationProperties.SetAutomationId(tryDemoBtn, "SetupCloseTryDemoButton");
        tryDemoBtn.Click += (_, _) =>
        {
            choice = StandaloneSetupCloseChoice.TryDemoVault;
            closeDlg.Close();
        };

        var body = Dialogs.Content(closeDlg, Dialogs.RoleFooter(closeDlg, back: continueBtn, accept: tryDemoBtn, harm: DialogHarm.None, middle: exitBtn));
        body.Children.Add(Dialogs.Heading(Loc.T("接続設定を中断しますか？")));
        body.Children.Add(Dialogs.Body(Loc.T("Google ドライブの接続設定はあとからいつでも行えます。設定せずにデモ保管庫を試すか、アプリを終了するか選んでください。")));

        closeDlg.Loaded += (_, _) => tryDemoBtn.Focus();
        Dialogs.Show(closeDlg);
        return choice;
    }

    internal Window BuildConfirmPickedJsonPopup(Window? owner, string initialFile, Action<bool, string> onResult)
    {
        var currentFile = initialFile;

        var confirmPopup = Dialogs.Create(owner, Loc.T("JSON ファイルの選択確認"), 580);
        System.Windows.Automation.AutomationProperties.SetAutomationId(confirmPopup, "JsonPickedConfirmPopup");

        var fileNameBlock = new TextBlock
        {
            Text = Path.GetFileName(currentFile),
            ToolTip = currentFile,
            FontSize = 14,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(fileNameBlock, "ConfirmedJsonFileName");

        var backBtn = Dialogs.Action(Loc.T("戻る"), resourceHost: confirmPopup);
        System.Windows.Automation.AutomationProperties.SetAutomationId(backBtn, "CancelPickedJsonInPopupButton");
        backBtn.Click += (_, _) =>
        {
            onResult(false, currentFile);
            confirmPopup.Close();
        };

        var reselectBtn = Dialogs.Action(Loc.T("ファイルを選び直す…"), accent: false, glyph: "\uE838", resourceHost: confirmPopup);
        reselectBtn.Click += (_, _) =>
        {
            if (IsPickingJson) return;
            var repicked = PickClientJsonFile(confirmPopup);
            if (repicked is null) return;
            currentFile = repicked;
            fileNameBlock.Text = Path.GetFileName(currentFile);
            fileNameBlock.ToolTip = currentFile;
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(reselectBtn, "ReselectJsonInPopupButton");

        var proceedBtn = Dialogs.Action(Loc.T("OK（接続キーの確認へ進む）"), accent: true, resourceHost: confirmPopup);
        System.Windows.Automation.AutomationProperties.SetAutomationId(proceedBtn, "ProceedToVerifyButton");
        proceedBtn.Click += (_, _) =>
        {
            onResult(true, currentFile);
            confirmPopup.Close();
        };

        var body = Dialogs.Content(confirmPopup, Dialogs.RoleFooter(confirmPopup, back: backBtn, accept: proceedBtn, harm: DialogHarm.None, middle: reselectBtn));
        body.Children.Add(Dialogs.Heading(Loc.T("JSON ファイルを選択しました")));
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("選択したファイル："),
            FontSize = 13,
            Opacity = 0.78,
            Margin = new Thickness(0, 0, 0, 6)
        });
        body.Children.Add(Card(fileNameBlock, 12));
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("続いて OAuth 接続キーの簡易確認を行います（Google アカウントへのログインと Drive の読み書きは購入後に利用できます）。別のファイルを選ぶ場合は「ファイルを選び直す…」を押してください。"),
            FontSize = 13,
            Opacity = 0.82,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 10, 0, 4)
        });

        confirmPopup.Loaded += (_, _) => proceedBtn.Focus();
        return confirmPopup;
    }

    /// <summary>
    /// Opens the step-by-step Google Drive API setup wizard modal dialog
    /// (Start Choice → Muse 1..6 or Direct Client ID Input → Verify / Done).
    /// </summary>
    internal void ShowGoogleSetupWizardDialog() => ShowGoogleSetupWizardDialog(standaloneFirstWindow: false);

    internal void ShowGoogleSetupWizardDialog(bool standaloneFirstWindow, Action? onPurchaseRequested = null, Window? owner = null)
    {
        if (IsSetupWizardOpen)
        {
            if (_activeSetupWizardDialog is { IsVisible: true } existing)
            {
                existing.Activate();
                if (standaloneFirstWindow) ComeToFront(existing);
            }
            return;
        }

        var targetOwner = standaloneFirstWindow ? null : (owner ?? DialogOwner);
        if (Google.GoogleAuth.HasClient && !Dialogs.Confirm(
                targetOwner,
                Loc.T("接続キー（JSON）は登録済みです"),
                Loc.T("すでに Google ドライブの接続キー（JSON）が登録されています。新しく登録すると、現在の接続キーは上書きされます。\n\n別の JSON キーに入れ替えますか？"),
                Loc.T("別の JSON キーに入れ替える…"),
                cancelFirst: true,
                cancelText: Loc.T("戻る"),
                actionGlyph: "\uE8AB",
                cancelAtLeft: true))
            return;

        var dialog = Dialogs.Create(targetOwner, Loc.T("Google ドライブの接続設定"), 780);
        _activeSetupWizardDialog = dialog;
        try
        {
            ShowGoogleSetupWizardDialogCore(dialog, standaloneFirstWindow, onPurchaseRequested);
        }
        finally
        {
            if (ReferenceEquals(_activeSetupWizardDialog, dialog) && (Dialogs.ShowForTesting is null || !dialog.IsVisible))
                _activeSetupWizardDialog = null;
            if (IsVisible) Refresh();
        }
    }

    private void ShowGoogleSetupWizardDialogCore(Window dialog, bool standaloneFirstWindow, Action? onPurchaseRequested)
    {
        dialog.SizeToContent = SizeToContent.Manual;
        dialog.ResizeMode = ResizeMode.CanResize;
        dialog.MinWidth = 660;
        dialog.MinHeight = 490;
        FitToScreen(dialog, 780, 585);
        if (standaloneFirstWindow)
        {
            dialog.ShowInTaskbar = true;
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            dialog.Loaded += (_, _) => ComeToFront(dialog);
        }

        var closed = false;
        var closingProgrammatically = false;
        dialog.Closing += (_, e) =>
        {
            if (IsAuthBusy && !CanBypassOwnedDialogCloseGuard)
            {
                e.Cancel = true;
                return;
            }
            if (standaloneFirstWindow && !CanBypassOwnedDialogCloseGuard && !closingProgrammatically
                && (Dialogs.ShowForTesting is null || EnableStandaloneClosePromptForTesting.Value)
                && IsInitialSetupLocked)
            {
                if (!StoreLicense.IsLicensed)
                {
                    switch (PromptStandaloneSetupCloseChoice(dialog))
                    {
                        case StandaloneSetupCloseChoice.ContinueSetup:
                            e.Cancel = true;
                            return;
                        case StandaloneSetupCloseChoice.TryDemoVault:
                            Dispatcher.BeginInvoke(() =>
                            {
                                if (!IsVisible) ShowAndActivate();
                            }, System.Windows.Threading.DispatcherPriority.Background);
                            return;
                        case StandaloneSetupCloseChoice.ExitApp:
                            if (ExitRequested is not null) ExitRequested.Invoke();
                            else Application.Current?.Shutdown();
                            return;
                    }
                }
                var quit = Dialogs.Confirm(
                    dialog,
                    Loc.T("接続設定を中止して終了しますか？"),
                    Loc.T("Google ドライブの接続設定を中止して、アプリを終了しますか？"),
                    Loc.T("アプリを終了"),
                    cancelFirst: true,
                    cancelText: Loc.T("設定を続ける"));
                if (!quit)
                {
                    e.Cancel = true;
                    return;
                }
                if (ExitRequested is not null) ExitRequested.Invoke();
                else Application.Current?.Shutdown();
            }
        };
        dialog.Closed += (_, _) =>
        {
            closed = true;
            if (ReferenceEquals(_activeSetupWizardDialog, dialog))
                _activeSetupWizardDialog = null;
        };

        var bodyHost = new ContentControl { Focusable = false };
        var footerHost = new ContentControl { Focusable = false };

        var root = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(footerHost, Dock.Bottom);
        root.Children.Add(footerHost);
        root.Children.Add(bodyHost);
        dialog.Content = Dialogs.Frame(dialog, root);

        Action? activePrev = null;
        Action? activeNext = null;
        Action? rebuildCurrentWizardView = null;
        var draftClientId = "";
        var draftClientSecret = "";

        Action onWizardLanguageChanged = () => dialog.Dispatcher.BeginInvoke(() =>
        {
            if (closed) return;
            dialog.Title = Loc.T("Google ドライブの接続設定");
            if (!IsVerifyingClient) rebuildCurrentWizardView?.Invoke();
        });
        Loc.Changed += onWizardLanguageChanged;
        dialog.Closed += (_, _) => Loc.Changed -= onWizardLanguageChanged;

        var pendingLicenseRebuild = false;
        Window? activeVerifyDonePopup = null;

        void FlushPendingLicenseRebuild()
        {
            if (!pendingLicenseRebuild || closed || IsAuthBusy) return;
            pendingLicenseRebuild = false;
            rebuildCurrentWizardView?.Invoke();
        }

        Action onWizardLicenseChanged = () => dialog.Dispatcher.BeginInvoke(() =>
        {
            if (closed) return;
            if (StoreLicense.IsLicensed && activeVerifyDonePopup is { IsLoaded: true } openVerifyDone)
            {
                try { openVerifyDone.Close(); } catch (InvalidOperationException) { }
            }
            if (IsAuthBusy)
            {
                pendingLicenseRebuild = true;
                return;
            }
            pendingLicenseRebuild = false;
            rebuildCurrentWizardView?.Invoke();
        });
        StoreLicense.Changed += onWizardLicenseChanged;
        dialog.Closed += (_, _) => StoreLicense.Changed -= onWizardLicenseChanged;

        dialog.PreviewKeyDown += (_, e) =>
        {
            if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return;
            if (System.Windows.Input.Keyboard.FocusedElement is System.Windows.Controls.Primitives.TextBoxBase or PasswordBox or ComboBox or ComboBoxItem) return;
            if (e.Key == System.Windows.Input.Key.Left && activePrev is not null)
            {
                e.Handled = true;
                activePrev();
            }
            else if (e.Key == System.Windows.Input.Key.Right && activeNext is not null)
            {
                e.Handled = true;
                activeNext();
            }
        };

        void SetView(UIElement body, UIElement footer, Action? onPrev = null, Action? onNext = null)
        {
            activePrev = onPrev;
            activeNext = onNext;
            bodyHost.Content = body;
            footerHost.Content = footer;
        }

        static Border WizardFooter(UIElement? aside, params Button[] buttons)
        {
            var footer = Dialogs.Footer(aside, buttons);
            footer.Padding = new Thickness(20, 10, 20, 12);
            return footer;
        }

        static ScrollViewer WrapScrollable(UIElement content) => new()
        {
            Content = content,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(24, 10, 24, 14)
        };

        Button FooterNavButton(string text, Action click, bool accent = false, string? glyph = null, string? automationId = null, bool left = false)
        {
            var button = ActionButton(text, click, accent: accent, glyph: glyph);
            button.MinWidth = 100;
            button.Height = 32;
            button.Padding = new Thickness(14, 0, 14, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Margin = left ? new Thickness(0) : new Thickness(8, 0, 0, 0);
            if (automationId is not null) System.Windows.Automation.AutomationProperties.SetAutomationId(button, automationId);
            return button;
        }

        Button FooterAsyncButton(string text, Func<Task> click, bool accent = false, string? glyph = null, string? automationId = null)
        {
            var button = ActionButton(text, click, accent: accent, glyph: glyph);
            button.MinWidth = 110;
            button.Height = 32;
            button.Padding = new Thickness(14, 0, 14, 0);
            button.HorizontalContentAlignment = HorizontalAlignment.Center;
            button.VerticalContentAlignment = VerticalAlignment.Center;
            button.Margin = new Thickness(8, 0, 0, 0);
            if (automationId is not null) System.Windows.Automation.AutomationProperties.SetAutomationId(button, automationId);
            return button;
        }

        UIElement BuildSideNavZone(string glyph, string tooltip, string automationId, Thickness margin, Action? onClick) =>
            onClick is null
                ? new Border { Visibility = Visibility.Hidden }
                : CreateSideNavZoneButton(dialog, glyph, tooltip, automationId, margin, onClick);

        Grid BuildScreenshotStage(System.Windows.Media.Imaging.BitmapImage? image, string automationId, Action? onPrev, Action? onNext)
        {
            var stage = new Grid();
            stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            stage.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

            var prevZone = BuildSideNavZone("\uE76B", Loc.T("前の画面へ戻る"), "WizardStagePrevButton", new Thickness(0, 4, 4, 4), onPrev);
            Grid.SetColumn(prevZone, 0);
            stage.Children.Add(prevZone);

            if (image is not null)
            {
                var preview = new Image { Source = image, Stretch = Stretch.Uniform };
                RenderOptions.SetBitmapScalingMode(preview, BitmapScalingMode.HighQuality);
                var frame = new Border
                {
                    Child = preview,
                    CornerRadius = new CornerRadius(6),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(2),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Background = Brushes.Transparent
                };
                frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
                System.Windows.Automation.AutomationProperties.SetAutomationId(frame, automationId);
                Grid.SetColumn(frame, 1);
                stage.Children.Add(frame);
            }

            var nextZone = BuildSideNavZone("\uE76C", Loc.T("次の画面へ進む"), "WizardStageNextButton", new Thickness(4, 4, 0, 4), onNext);
            Grid.SetColumn(nextZone, 2);
            stage.Children.Add(nextZone);

            return stage;
        }

        (StackPanel Bar, FittedComboBox Picker) BuildWizardLanguageBar(bool enabled = true)
        {
            var bar = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            bar.Children.Add(new TextBlock
            {
                Text = "\uE774",
                FontFamily = IconFont,
                FontSize = 13.5,
                Opacity = 0.78,
                Margin = new Thickness(0, 0, 6, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            var langLabel = new TextBlock
            {
                Text = Loc.T("表示する言語"),
                FontSize = 12.5,
                Opacity = 0.78,
                Margin = new Thickness(0, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(langLabel, "WizardLanguageLabel");
            bar.Children.Add(langLabel);
            var picker = new FittedComboBox
            {
                Height = 28,
                FontSize = 12.5,
                Padding = new Thickness(8, 2, 8, 2),
                VerticalContentAlignment = VerticalAlignment.Center,
                IsEnabled = enabled,
                ToolTip = Loc.T("表示する言語")
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(picker, "WizardLanguagePicker");
            System.Windows.Automation.AutomationProperties.SetName(picker, Loc.T("表示する言語"));
            foreach (var (code, name) in Loc.Languages)
                picker.Items.Add(new ComboBoxItem { Content = code.Length == 0 ? Loc.T("自動（Windows の設定）") : name, Tag = code });
            var currentLang = AppSettings.Load().Language;
            var selected = picker.Items.Cast<ComboBoxItem>().FirstOrDefault(item => (string)item.Tag == currentLang);
            picker.SelectedItem = selected ?? picker.Items[0];
            picker.SelectionChanged += (_, _) =>
            {
                if (picker.SelectedItem is not ComboBoxItem { Tag: string code } || code == AppSettings.Load().Language) return;
                Dispatcher.BeginInvoke(() =>
                {
                    try { AppSettings.Update(s => s with { Language = code }); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Dialogs.Message(dialog, Loc.T("設定できませんでした"), error.Message);
                        return;
                    }
                    Loc.UseLanguage(code);
                    SettingsChanged?.Invoke();
                });
            };
            GuardDropDown(picker);
            bar.Children.Add(picker);
            return (bar, picker);
        }

        Grid BuildFixedGuideView(
            string viewAutomationId,
            string stepText,
            string headingText,
            string descriptionText,
            string? descriptionAutomationId,
            UIElement? actionBandContent,
            Grid stage,
            bool languagePickerEnabled = true,
            Action<ComboBox>? configureLanguagePicker = null)
        {
            var layout = new Grid { Margin = new Thickness(12, 2, 12, 6) };
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
            layout.RowDefinitions.Add(new RowDefinition { MinHeight = 106, Height = GridLength.Auto });
            layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            System.Windows.Automation.AutomationProperties.SetAutomationId(layout, viewAutomationId);

            // Row 0: Fixed Top Step Bar
            var topBar = new Grid { Margin = new Thickness(10, 0, 10, 0) };
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            topBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var indicator = new TextBlock
            {
                Text = stepText,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            indicator.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            System.Windows.Automation.AutomationProperties.SetAutomationId(indicator, "WizardStepIndicator");
            Grid.SetColumn(indicator, 0);
            topBar.Children.Add(indicator);

            var (langBar, langPicker) = BuildWizardLanguageBar(languagePickerEnabled);
            langBar.Margin = new Thickness(12, 0, 0, 0);
            configureLanguagePicker?.Invoke(langPicker);
            Grid.SetColumn(langBar, 1);
            topBar.Children.Add(langBar);

            Grid.SetRow(topBar, 0);
            layout.Children.Add(topBar);

            // Row 1: Heading + Description + Action Band (reserved minimum heights keep stage Y steady across steps while allowing WrapPanel expansion)
            var infoGrid = new Grid { Margin = new Thickness(10, 0, 10, 6) };
            infoGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            infoGrid.RowDefinitions.Add(new RowDefinition { MinHeight = 26, Height = GridLength.Auto });
            infoGrid.RowDefinitions.Add(new RowDefinition { MinHeight = 42, Height = GridLength.Auto });

            var headingBlock = new TextBlock
            {
                Text = headingText,
                FontSize = 18,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            Grid.SetRow(headingBlock, 0);
            infoGrid.Children.Add(headingBlock);

            var descBlock = new TextBlock
            {
                Text = descriptionText,
                FontSize = 14.5,
                LineHeight = 21,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Opacity = 0.95,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 3, 0, 0)
            };
            if (descriptionAutomationId is not null)
                System.Windows.Automation.AutomationProperties.SetAutomationId(descBlock, descriptionAutomationId);
            Grid.SetRow(descBlock, 1);
            infoGrid.Children.Add(descBlock);

            if (actionBandContent is not null)
            {
                var actionBandHost = new Border
                {
                    Child = actionBandContent,
                    Margin = new Thickness(0, 6, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetRow(actionBandHost, 2);
                infoGrid.Children.Add(actionBandHost);
            }

            Grid.SetRow(infoGrid, 1);
            layout.Children.Add(infoGrid);

            // Row 2: Fixed Screenshot Stage
            Grid.SetRow(stage, 2);
            layout.Children.Add(stage);
            return layout;
        }

        string? copiedPromptLanguage = null;
        var greenAccentBrush = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
        greenAccentBrush.Freeze();

        Action? showChoiceView = null;
        Action<int>? showMuseView = null;
        Action<Action>? showDirectInputView = null;
        Action<string, Action, Func<(string Id, string Secret, string? Project)>, string?>? showVerifyView = null;
        Action? showDoneView = null;

        UIElement BuildMuseTopActionBand()
        {
            var band = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };

            var storeBtn = ActionButton(
                Loc.T("Chrome ウェブストアで Muse を開く"),
                () => TryOpenBrowser(Google.GoogleApiSetupGuide.MuseStoreUrl),
                accent: false,
                glyph: "\uE8A7");
            storeBtn.Margin = new Thickness(0, 0, 8, 4);
            System.Windows.Automation.AutomationProperties.SetAutomationId(storeBtn, "OpenMuseStoreButton");
            band.Children.Add(storeBtn);

            var promptCopiedForLang = string.Equals(copiedPromptLanguage, Loc.EffectiveLanguage, StringComparison.Ordinal);
            var copyFeedback = new TextBlock
            {
                Text = promptCopiedForLang ? Loc.T("✓ コピーしました") : "",
                Foreground = greenAccentBrush,
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                MaxWidth = 280,
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 8, 4),
                Visibility = promptCopiedForLang ? Visibility.Visible : Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(copyFeedback, "CopyMusePromptFeedback");

            var copyBtn = ActionButton(Loc.T("プロンプトをコピー"), async () =>
            {
                var requestedLang = Loc.EffectiveLanguage;
                var promptText = await Google.GoogleApiSetupGuide.FetchLatestPromptAsync(requestedLang);
                if (closed || !string.Equals(Loc.EffectiveLanguage, requestedLang, StringComparison.Ordinal)) return;
                try
                {
                    Clipboard.SetText(promptText);
                    copiedPromptLanguage = requestedLang;
                    copyFeedback.Foreground = greenAccentBrush;
                    copyFeedback.Text = Loc.T("✓ コピーしました");
                    copyFeedback.Visibility = Visibility.Visible;
                }
                catch (System.Runtime.InteropServices.ExternalException error)
                {
                    copyFeedback.Foreground = Brushes.IndianRed;
                    copyFeedback.Text = Loc.F("コピーできませんでした：{0}", error.Message);
                    copyFeedback.Visibility = Visibility.Visible;
                }
            }, accent: false, glyph: "\uE8C8");
            copyBtn.Margin = new Thickness(0, 0, 8, 4);
            System.Windows.Automation.AutomationProperties.SetAutomationId(copyBtn, "CopyMusePromptButton");
            band.Children.Add(copyBtn);
            band.Children.Add(copyFeedback);

            if (Google.GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true) is { } sister)
            {
                var sisterBtn = ActionButton(
                    Loc.F("PlainDrive の設定済み接続キーを使う（プロジェクト: {0}）", sister.Project ?? Loc.T("設定済み")),
                    async () =>
                    {
                        if (IsAuthBusy || closed) return;
                        var activeAccounts = Google.GoogleAccounts.Current.Sessions.Count(session =>
                            session.State is not (Google.GoogleAccountState.Removed or Google.GoogleAccountState.Unread));
                        if (StoreLicense.IsLicensed && Google.GoogleAuth.HasClient && activeAccounts > 0)
                        {
                            if (await ReplaceGoogleClientCoreAsync(() => Google.GoogleAuth.StageClient(sister.Id, sister.Secret, sister.Project), activeAccounts, fileToOfferDelete: null) && !closed)
                            {
                                ClearDismissedSisterClient();
                                pendingLicenseRebuild = false;
                                if (Google.GoogleAccounts.Current.ActiveSessions.Count > 0)
                                    showDoneView!();
                                else
                                    rebuildCurrentWizardView?.Invoke();
                                return;
                            }
                            FlushPendingLicenseRebuild();
                            return;
                        }
                        var returnHere = rebuildCurrentWizardView ?? (() => showChoiceView!());
                        showVerifyView!("sister", returnHere, () => (sister.Id, sister.Secret, sister.Project), "PlainDrive (google-client.json)");
                    },
                    accent: false,
                    glyph: "\uE73E");
                sisterBtn.HorizontalAlignment = HorizontalAlignment.Left;
                sisterBtn.Margin = new Thickness(0, 0, 0, 4);
                System.Windows.Automation.AutomationProperties.SetAutomationId(sisterBtn, "WizardChoiceImportSisterJson");
                band.Children.Add(sisterBtn);
            }

            return band;
        }

        (Button DirectLink, Button SelectJsonBtn) BuildFooterJsonActions(
            string sourceKind,
            Action returnHere,
            bool accentJson = false,
            string selectAutomationId = "WizardChoiceSelectJson")
        {
            var directLink = Dialogs.Link(Loc.T("ID を直接入力"), maxWidth: 160, margin: new Thickness(0, 0, 4, 0));
            directLink.VerticalAlignment = VerticalAlignment.Center;
            System.Windows.Automation.AutomationProperties.SetAutomationId(directLink, "WizardDirectInputLink");
            directLink.Click += (_, _) => showDirectInputView!(returnHere);

            var selectJsonBtn = FooterAsyncButton(
                Loc.T("JSON ファイルを選択…"),
                () => PickAndConfirmJsonAsync(sourceKind, returnHere),
                accent: accentJson,
                glyph: "\uE8E5",
                automationId: selectAutomationId);
            selectJsonBtn.ToolTip = StoreLicense.IsLicensed
                ? Loc.T("ダウンロード済みの client_secret_….json を選択して Google にログインします")
                : Loc.T("ダウンロード済みの client_secret_….json を選択して OAuth 接続キーを簡易確認します");

            return (directLink, selectJsonBtn);
        }

        string? ConfirmPickedJsonFilePopup(string initialFile)
        {
            if (Dialogs.ShowForTesting is not null) return initialFile;

            var currentFile = initialFile;
            var confirmed = false;
            var confirmPopup = BuildConfirmPickedJsonPopup(dialog, initialFile, (ok, file) =>
            {
                confirmed = ok;
                currentFile = file;
            });
            Dialogs.Show(confirmPopup);
            return confirmed ? currentFile : null;
        }

        async Task PickAndConfirmJsonAsync(string sourceKind, Action onBack)
        {
            if (IsAuthBusy || closed) return;
            if (StoreLicense.IsLicensed)
            {
                if (await RegisterGoogleClientFromJsonAsync() && !closed)
                {
                    if (Google.GoogleAccounts.Current.ActiveSessions.Count > 0)
                    {
                        pendingLicenseRebuild = false;
                        showDoneView!();
                        return;
                    }
                    FlushPendingLicenseRebuild();
                    return;
                }
                FlushPendingLicenseRebuild();
                return;
            }
            var picked = PickClientJsonFile(dialog);
            if (picked is null || closed)
            {
                FlushPendingLicenseRebuild();
                return;
            }
            if (StoreLicense.IsLicensed)
            {
                if (await RegisterGoogleClientFromJsonAsync(preselectedFile: picked) && !closed)
                {
                    if (Google.GoogleAccounts.Current.ActiveSessions.Count > 0)
                    {
                        pendingLicenseRebuild = false;
                        showDoneView!();
                        return;
                    }
                    FlushPendingLicenseRebuild();
                    return;
                }
                FlushPendingLicenseRebuild();
                return;
            }
            var confirmedFile = ConfirmPickedJsonFilePopup(picked);
            if (confirmedFile is null || closed)
            {
                FlushPendingLicenseRebuild();
                return;
            }
            if (StoreLicense.IsLicensed)
            {
                if (await RegisterGoogleClientFromJsonAsync(preselectedFile: confirmedFile) && !closed)
                {
                    if (Google.GoogleAccounts.Current.ActiveSessions.Count > 0)
                    {
                        pendingLicenseRebuild = false;
                        showDoneView!();
                        return;
                    }
                    FlushPendingLicenseRebuild();
                    return;
                }
                FlushPendingLicenseRebuild();
                return;
            }
            showVerifyView!(sourceKind, onBack, () => Google.GoogleAuth.ReadClientJson(File.ReadAllText(confirmedFile)), Path.GetFileName(confirmedFile));
        }

        showVerifyView = (sourceKind, onBack, readAndValidateClient, selectedFileName) =>
        {
            if (IsAuthBusy || closed) return;
            _authFlow = AuthFlowStage.VerifyingClient;
            rebuildCurrentWizardView = null;

            const double verifyBtnWidth = 176;
            var isMuse = sourceKind == "muse";
            var stepText = isMuse
                ? Loc.T("かんたん自動設定（Muse） — 6 / 6")
                : Loc.T("接続キーの確認");
            var headingText = isMuse
                ? Loc.T("6. OAuth 接続キーの簡易確認")
                : Loc.T("OAuth 接続キーの簡易確認");
            var descriptionText = StoreLicense.IsLicensed ? Loc.T("Google 認証サーバーで OAuth 接続キーの有効性を確認します。") : Loc.T("選択した JSON ファイルを検査し、Google 認証サーバーで OAuth 接続キーの有効性を簡易確認します（実ログイン・Drive 読み書きは購入後）。");

            static (Grid Row, Grid IconHost, TextBlock Label) MakeVerifyRow(string text)
            {
                var row = new Grid { Margin = new Thickness(0, 7, 0, 7) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var iconHost = new Grid
                {
                    Width = 18,
                    Height = 18,
                    Margin = new Thickness(0, 2, 10, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                var pending = new System.Windows.Shapes.Ellipse
                {
                    Width = 4,
                    Height = 4,
                    Opacity = 0.3,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                pending.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, "TextFillColorPrimaryBrush");
                iconHost.Children.Add(pending);

                var label = new TextBlock
                {
                    Text = text,
                    FontSize = 14,
                    Opacity = 0.65,
                    TextWrapping = TextWrapping.NoWrap,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(label, 1);
                row.Children.Add(iconHost);
                row.Children.Add(label);
                return (row, iconHost, label);
            }

            static void StopSpinner(Grid iconHost)
            {
                if (iconHost.Tag is RotateTransform rt)
                {
                    rt.BeginAnimation(RotateTransform.AngleProperty, null);
                    iconHost.Tag = null;
                }
                iconHost.Children.Clear();
            }

            static void SetActive(Grid iconHost, TextBlock label, int spinnerMs)
            {
                StopSpinner(iconHost);
                var canvas = new Canvas
                {
                    Width = 16,
                    Height = 16,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var track = new System.Windows.Shapes.Ellipse
                {
                    Width = 16,
                    Height = 16,
                    StrokeThickness = 2,
                    Opacity = 0.2
                };
                track.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "TextFillColorPrimaryBrush");

                var spin = new RotateTransform(0, 8, 8);
                var arc = new System.Windows.Shapes.Path
                {
                    StrokeThickness = 2,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    Data = new PathGeometry(
                    [
                        new PathFigure(
                            new Point(8, 1),
                            [new ArcSegment(new Point(1, 8), new Size(7, 7), 0, isLargeArc: true, SweepDirection.Clockwise, isStroked: true)],
                            closed: false)
                    ]),
                    RenderTransform = spin
                };
                arc.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "AccentTextFillColorPrimaryBrush");

                canvas.Children.Add(track);
                canvas.Children.Add(arc);
                iconHost.Children.Add(canvas);
                iconHost.Tag = spin;
                spin.BeginAnimation(
                    RotateTransform.AngleProperty,
                    new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(spinnerMs)) { RepeatBehavior = RepeatBehavior.Forever });
                label.Opacity = 1;
                label.FontWeight = FontWeights.SemiBold;
            }

            void SetDone(Grid iconHost, TextBlock label, string text)
            {
                StopSpinner(iconHost);
                iconHost.Children.Add(new TextBlock
                {
                    Text = "\uE73E",
                    FontFamily = IconFont,
                    FontSize = 15,
                    Foreground = greenAccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                label.Text = text;
                label.Opacity = 1;
                label.FontWeight = FontWeights.Normal;
            }

            static void SetFailed(Grid iconHost, TextBlock label)
            {
                StopSpinner(iconHost);
                iconHost.Children.Add(new TextBlock
                {
                    Text = "\uE711",
                    FontFamily = IconFont,
                    FontSize = 15,
                    Foreground = Brushes.IndianRed,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                });
                label.Opacity = 1;
                label.Foreground = Brushes.IndianRed;
                label.FontWeight = FontWeights.SemiBold;
            }

            var cardContent = new StackPanel();
            cardContent.Children.Add(new TextBlock
            {
                Text = selectedFileName is { Length: > 0 }
                    ? Loc.F("選択されたファイル: {0}", selectedFileName)
                    : Loc.T("入力されたクライアント ID / シークレット"),
                FontSize = 12.5,
                Opacity = 0.72,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 0, 8)
            });

            var row1 = MakeVerifyRow(Loc.T("JSON ファイルの形式を検査します"));
            var row2 = MakeVerifyRow(Loc.T("Google 認証サーバーで OAuth 接続キーを確認します"));
            cardContent.Children.Add(row1.Row);
            cardContent.Children.Add(row2.Row);

            var progressCountText = new TextBlock
            {
                Text = "0 / 2",
                FontSize = 12.5,
                FontWeight = FontWeights.SemiBold,
                Opacity = 0.78,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 6, 0, 5)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(progressCountText, "ApiSetupVerifyProgressCount");
            cardContent.Children.Add(progressCountText);

            var fillBar = new Border
            {
                Height = 6,
                Width = 0,
                CornerRadius = new CornerRadius(3),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            fillBar.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");

            var trackBorder = new Border
            {
                Height = 6,
                CornerRadius = new CornerRadius(3),
                Margin = new Thickness(0, 0, 0, 4),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                ClipToBounds = true,
                Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x88, 0x88, 0x88)),
                Child = fillBar
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(trackBorder, "ApiSetupVerifyProgressBar");
            cardContent.Children.Add(trackBorder);

            var currentPct = 0.0;
            var animDone = false;
            trackBorder.SizeChanged += (_, _) =>
            {
                if (currentPct >= 100 && animDone && trackBorder.ActualWidth > 0)
                {
                    fillBar.BeginAnimation(FrameworkElement.WidthProperty, null);
                    fillBar.Width = trackBorder.ActualWidth;
                }
            };

            var errorText = new TextBlock
            {
                Foreground = Brushes.IndianRed,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 12, 0, 0),
                Visibility = Visibility.Collapsed
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(errorText, "ApiSetupVerifyErrorText");
            cardContent.Children.Add(errorText);

            var stageCard = Card(cardContent, 20);
            stageCard.MaxWidth = 560;
            stageCard.HorizontalAlignment = HorizontalAlignment.Stretch;
            stageCard.VerticalAlignment = VerticalAlignment.Center;
            stageCard.Margin = new Thickness(38, 0, 38, 0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(stageCard, "ApiSetupVerifyStageCard");

            var stage = new Grid();
            stage.Children.Add(stageCard);

            ComboBox? verifyLangPicker = null;
            var layout = BuildFixedGuideView(
                "ApiSetupVerifyPanel",
                stepText,
                headingText,
                descriptionText,
                descriptionAutomationId: null,
                actionBandContent: null,
                stage,
                languagePickerEnabled: false,
                configureLanguagePicker: picker => verifyLangPicker = picker);

            var busyBackBtn = FooterNavButton(Loc.T("戻る"), onBack, automationId: "WizardBackButton", left: true);
            busyBackBtn.IsEnabled = false;
            var busyStatusBtn = FooterNavButton(Loc.T("接続キーを確認中…"), () => { }, accent: true, automationId: "WizardVerifyStatusButton");
            busyStatusBtn.Width = verifyBtnWidth;
            busyStatusBtn.IsEnabled = false;

            SetView(layout, WizardFooter(busyBackBtn, busyStatusBtn), onPrev: null, onNext: null);

            void RenderSettledVerifyView(bool verified, int failedStep, string? failureMessage)
            {
                if (closed || IsVerifyingClient) return;
                var settledCardContent = new StackPanel();
                settledCardContent.Children.Add(new TextBlock
                {
                    Text = selectedFileName is { Length: > 0 }
                        ? Loc.F("選択されたファイル: {0}", selectedFileName)
                        : Loc.T("入力されたクライアント ID / シークレット"),
                    FontSize = 12.5,
                    Opacity = 0.72,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                    TextWrapping = TextWrapping.NoWrap,
                    Margin = new Thickness(0, 0, 0, 8)
                });
                var settledRow1 = MakeVerifyRow(Loc.T("JSON ファイルの形式を検査します"));
                var settledRow2 = MakeVerifyRow(Loc.T("Google 認証サーバーで OAuth 接続キーを確認します"));
                settledCardContent.Children.Add(settledRow1.Row);
                settledCardContent.Children.Add(settledRow2.Row);

                if (verified)
                {
                    SetDone(settledRow1.IconHost, settledRow1.Label, Loc.T("JSON ファイルの形式を確認しました（デスクトップ アプリ用）"));
                    SetDone(settledRow2.IconHost, settledRow2.Label, Loc.T("Google 認証サーバーで OAuth 接続キーを確認しました"));
                    var settledProgressText = new TextBlock
                    {
                        Text = "2 / 2",
                        FontSize = 12.5,
                        FontWeight = FontWeights.SemiBold,
                        Opacity = 0.78,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 6, 0, 5)
                    };
                    System.Windows.Automation.AutomationProperties.SetAutomationId(settledProgressText, "ApiSetupVerifyProgressCount");
                    settledCardContent.Children.Add(settledProgressText);

                    var settledFill = new Border
                    {
                        Height = 6,
                        CornerRadius = new CornerRadius(3),
                        HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    settledFill.SetResourceReference(Border.BackgroundProperty, "AccentFillColorDefaultBrush");
                    var settledTrack = new Border
                    {
                        Height = 6,
                        CornerRadius = new CornerRadius(3),
                        Margin = new Thickness(0, 0, 0, 4),
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        ClipToBounds = true,
                        Background = new SolidColorBrush(Color.FromArgb(0x2E, 0x88, 0x88, 0x88)),
                        Child = settledFill
                    };
                    System.Windows.Automation.AutomationProperties.SetAutomationId(settledTrack, "ApiSetupVerifyProgressBar");
                    settledCardContent.Children.Add(settledTrack);
                }
                else
                {
                    if (failedStep == 1) SetFailed(settledRow1.IconHost, settledRow1.Label);
                    else
                    {
                        SetDone(settledRow1.IconHost, settledRow1.Label, Loc.T("JSON ファイルの形式を確認しました（デスクトップ アプリ用）"));
                        SetFailed(settledRow2.IconHost, settledRow2.Label);
                    }
                    var settledError = new TextBlock
                    {
                        Text = failureMessage ?? "",
                        Foreground = Brushes.IndianRed,
                        FontSize = 13,
                        FontWeight = FontWeights.SemiBold,
                        TextWrapping = TextWrapping.Wrap,
                        Margin = new Thickness(0, 12, 0, 0)
                    };
                    System.Windows.Automation.AutomationProperties.SetAutomationId(settledError, "ApiSetupVerifyErrorText");
                    settledCardContent.Children.Add(settledError);
                }

                var settledCard = Card(settledCardContent, 20);
                settledCard.MaxWidth = 560;
                settledCard.HorizontalAlignment = HorizontalAlignment.Stretch;
                settledCard.VerticalAlignment = VerticalAlignment.Center;
                settledCard.Margin = new Thickness(38, 0, 38, 0);
                System.Windows.Automation.AutomationProperties.SetAutomationId(settledCard, "ApiSetupVerifyStageCard");

                var settledStage = new Grid();
                settledStage.Children.Add(settledCard);

                var settledLayout = BuildFixedGuideView(
                    "ApiSetupVerifyPanel",
                    isMuse ? Loc.T("かんたん自動設定（Muse） — 6 / 6") : Loc.T("接続キーの確認"),
                    isMuse ? Loc.T("6. OAuth 接続キーの簡易確認") : Loc.T("OAuth 接続キーの簡易確認"),
                    StoreLicense.IsLicensed ? Loc.T("Google 認証サーバーで OAuth 接続キーの有効性を確認します。") : Loc.T("選択した JSON ファイルを検査し、Google 認証サーバーで OAuth 接続キーの有効性を簡易確認します（実ログイン・Drive 読み書きは購入後）。"),
                    descriptionAutomationId: null,
                    actionBandContent: null,
                    settledStage,
                    languagePickerEnabled: true);

                if (verified)
                {
                    var isLicensed = StoreLicense.IsLicensed;
                    UIElement? footerAside = null;
                    if (!isLicensed)
                    {
                        var purchaseLink = Dialogs.Link(Loc.T("製品版購入へ進む…"), maxWidth: 200, margin: new Thickness(0));
                        purchaseLink.VerticalAlignment = VerticalAlignment.Center;
                        System.Windows.Automation.AutomationProperties.SetAutomationId(purchaseLink, "WizardDonePurchaseLink");
                        purchaseLink.Click += (_, _) =>
                        {
                            if (closed) return;
                            if (onPurchaseRequested is not null) onPurchaseRequested();
                            closingProgrammatically = true;
                            dialog.Close();
                            if (onPurchaseRequested is null) _ = PurchaseLicenseAsync();
                        };
                        footerAside = purchaseLink;
                    }
                    var okBtn = FooterNavButton(
                        isLicensed ? Loc.T("OK") : Loc.T("完了（アプリを試す）"),
                        () =>
                        {
                            if (closed) return;
                            closingProgrammatically = true;
                            dialog.Close();
                        },
                        accent: true,
                        automationId: "WizardDoneOkButton");
                    okBtn.Width = verifyBtnWidth;
                    okBtn.IsDefault = true;
                    SetView(settledLayout, WizardFooter(aside: footerAside, okBtn), onPrev: null, onNext: null);
                }
                else
                {
                    var backBtn = FooterNavButton(Loc.T("戻る"), onBack, automationId: "WizardBackButton", left: true);
                    Button actionBtn = sourceKind switch
                    {
                        "direct" => FooterNavButton(Loc.T("入力を修正する"), onBack, accent: true, automationId: "VerifyRetryDirectButton"),
                        "sister" => FooterNavButton(Loc.T("もう一度試す"), () => showVerifyView!(sourceKind, onBack, readAndValidateClient, selectedFileName), accent: true, automationId: "VerifyRetrySisterButton"),
                        _ => FooterAsyncButton(
                            Loc.T("ファイルを選び直す…"),
                            () => PickAndConfirmJsonAsync(sourceKind, onBack),
                            accent: true,
                            glyph: "\uE8E5",
                            automationId: "VerifyReselectJsonButton")
                    };
                    actionBtn.Width = verifyBtnWidth;
                    actionBtn.IsDefault = true;
                    SetView(settledLayout, WizardFooter(backBtn, actionBtn), onPrev: onBack, onNext: null);
                }
            }

            async Task RunVerifyAsync()
            {
                var timing = LoadVerifyTiming();
                var skipDelay = Dialogs.ShowForTesting is not null;
                var currentStep = 1;
                var succeeded = false;

                void AnimateProgress(double targetPct, int durationMs)
                {
                    currentPct = Math.Clamp(targetPct, 0, 100);
                    var targetWidth = Math.Max(0, trackBorder.ActualWidth * (currentPct / 100.0));
                    IEasingFunction? ease = timing.Easing switch
                    {
                        "linear" => null,
                        "easeInOut" => new CubicEase { EasingMode = EasingMode.EaseInOut },
                        _ => new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    if (durationMs <= 0 || skipDelay)
                    {
                        fillBar.BeginAnimation(FrameworkElement.WidthProperty, null);
                        fillBar.Width = targetWidth;
                    }
                    else
                    {
                        fillBar.BeginAnimation(
                            FrameworkElement.WidthProperty,
                            new DoubleAnimation(targetWidth, TimeSpan.FromMilliseconds(durationMs)) { EasingFunction = ease });
                    }
                }

                try
                {
                    if (!skipDelay)
                        await dialog.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.Loaded);
                    if (closed) return;

                    SetActive(row1.IconHost, row1.Label, timing.SpinnerMs);
                    AnimateProgress(timing.Step1Pct, timing.Step1Ms);
                    if (!skipDelay) await Task.Delay(timing.Step1Ms);
                    if (closed) return;
                    var client = readAndValidateClient();
                    SetDone(row1.IconHost, row1.Label, Loc.T("JSON ファイルの形式を確認しました（デスクトップ アプリ用）"));
                    progressCountText.Text = "1 / 2";
                    if (!skipDelay && timing.StepPauseMs > 0) await Task.Delay(timing.StepPauseMs);
                    if (closed) return;

                    currentStep = 2;
                    SetActive(row2.IconHost, row2.Label, timing.SpinnerMs);
                    AnimateProgress(100, timing.Step2Ms);
                    if (skipDelay)
                        await Google.GoogleAuth.VerifyClientConnectivityAsync(client.Id, client.Secret);
                    else
                        await Task.WhenAll(Google.GoogleAuth.VerifyClientConnectivityAsync(client.Id, client.Secret), Task.Delay(timing.Step2Ms));
                    if (closed) return;
                    Google.GoogleAuth.RegisterClient(client.Id, client.Secret, client.Project);
                    ClearDismissedSisterClient();
                    SetDone(row2.IconHost, row2.Label, Loc.T("Google 認証サーバーで OAuth 接続キーを確認しました"));
                    progressCountText.Text = "2 / 2";

                    animDone = true;
                    if (trackBorder.ActualWidth > 0)
                    {
                        fillBar.BeginAnimation(FrameworkElement.WidthProperty, null);
                        fillBar.Width = trackBorder.ActualWidth;
                    }
                    if (!skipDelay && timing.CompleteHoldMs > 0) await Task.Delay(timing.CompleteHoldMs);
                    if (closed) return;
                    succeeded = true;
                }
                catch (Exception error)
                {
                    if (closed) return;
                    if (currentStep == 1) SetFailed(row1.IconHost, row1.Label);
                    else SetFailed(row2.IconHost, row2.Label);

                    progressCountText.Visibility = Visibility.Collapsed;
                    trackBorder.Visibility = Visibility.Collapsed;
                    errorText.Text = error.Message;
                    errorText.Visibility = Visibility.Visible;

                    var errBackBtn = FooterNavButton(Loc.T("戻る"), onBack, automationId: "WizardBackButton", left: true);
                    Button errActionBtn = sourceKind switch
                    {
                        "direct" => FooterNavButton(Loc.T("入力を修正する"), onBack, accent: true, automationId: "VerifyRetryDirectButton"),
                        "sister" => FooterNavButton(Loc.T("もう一度試す"), () => showVerifyView!(sourceKind, onBack, readAndValidateClient, selectedFileName), accent: true, automationId: "VerifyRetrySisterButton"),
                        _ => FooterAsyncButton(
                            Loc.T("ファイルを選び直す…"),
                            () => PickAndConfirmJsonAsync(sourceKind, onBack),
                            accent: true,
                            glyph: "\uE8E5",
                            automationId: "VerifyReselectJsonButton")
                    };
                    errActionBtn.Width = verifyBtnWidth;
                    errActionBtn.IsDefault = true;
                    activePrev = onBack;
                    var failedStepSnapshot = currentStep;
                    var failedMessageSnapshot = error.Message;
                    rebuildCurrentWizardView = () => RenderSettledVerifyView(verified: false, failedStep: failedStepSnapshot, failureMessage: failedMessageSnapshot);
                    footerHost.Content = WizardFooter(errBackBtn, errActionBtn);
                    errActionBtn.Focus();
                }
                finally
                {
                    if (_authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle;
                    if (verifyLangPicker is not null) verifyLangPicker.IsEnabled = true;
                }

                if (!succeeded && !closed)
                {
                    FlushPendingLicenseRebuild();
                }
                else if (succeeded && !closed)
                {
                    var shouldFlushLicense = pendingLicenseRebuild;
                    pendingLicenseRebuild = false;
                    rebuildCurrentWizardView = () => RenderSettledVerifyView(verified: true, failedStep: 0, failureMessage: null);
                    if (IsVisible) Refresh();

                    if (shouldFlushLicense)
                    {
                        RenderSettledVerifyView(verified: true, failedStep: 0, failureMessage: null);
                        return;
                    }

                    var isLicensed = StoreLicense.IsLicensed;
                    UIElement? footerAside = null;
                    if (!isLicensed)
                    {
                        var pagePurchaseLink = Dialogs.Link(Loc.T("製品版購入へ進む…"), maxWidth: 200, margin: new Thickness(0));
                        pagePurchaseLink.VerticalAlignment = VerticalAlignment.Center;
                        System.Windows.Automation.AutomationProperties.SetAutomationId(pagePurchaseLink, "WizardDonePurchaseLink");
                        pagePurchaseLink.Click += (_, _) =>
                        {
                            if (closed) return;
                            if (onPurchaseRequested is not null) onPurchaseRequested();
                            closingProgrammatically = true;
                            dialog.Close();
                            if (onPurchaseRequested is null) _ = PurchaseLicenseAsync();
                        };
                        footerAside = pagePurchaseLink;
                    }

                    var doneBtn = FooterNavButton(
                        isLicensed ? Loc.T("OK") : Loc.T("完了（アプリを試す）"),
                        () =>
                        {
                            if (closed) return;
                            closingProgrammatically = true;
                            dialog.Close();
                        },
                        accent: true,
                        automationId: "WizardDoneOkButton");
                    doneBtn.Width = verifyBtnWidth;
                    doneBtn.IsDefault = true;
                    activePrev = null;
                    activeNext = null;
                    var settledFooter = WizardFooter(aside: footerAside, doneBtn);
                    footerHost.Content = settledFooter;

                    var wantsPurchase = false;
                    var enterApp = false;
                    if (!isLicensed && Dialogs.ShowForTesting is null)
                    {
                        var donePopup = BuildVerifyDonePopup(dialog, () => wantsPurchase = true, () => enterApp = true);
                        activeVerifyDonePopup = donePopup;
                        try { Dialogs.Show(donePopup); }
                        finally { activeVerifyDonePopup = null; }
                    }

                    if (!closed)
                    {
                        if (wantsPurchase)
                        {
                            if (onPurchaseRequested is not null) onPurchaseRequested();
                            closingProgrammatically = true;
                            dialog.Close();
                            if (onPurchaseRequested is null) _ = PurchaseLicenseAsync();
                        }
                        else if (enterApp)
                        {
                            closingProgrammatically = true;
                            dialog.Close();
                        }
                        else if (ReferenceEquals(footerHost.Content, settledFooter))
                        {
                            doneBtn.Focus();
                        }
                    }
                }
            }

            _ = RunVerifyAsync();
        };

        showDoneView = () =>
        {
            rebuildCurrentWizardView = () => showDoneView!();
            var panel = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 56, 0, 24)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(panel, "GoogleSetupWizardDoneView");

            var check = new TextBlock
            {
                Text = "\uE73E",
                FontFamily = IconFont,
                FontSize = 48,
                Foreground = greenAccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 0, 0, 16)
            };
            panel.Children.Add(check);

            var title = new TextBlock
            {
                Text = Loc.T("Google ドライブとの接続が完了しました！"),
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                TextAlignment = TextAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            panel.Children.Add(title);

            if (Google.GoogleAccounts.Current.ActiveSessions.FirstOrDefault()?.Email is { Length: > 0 } email)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = email,
                    FontSize = 13,
                    Opacity = 0.78,
                    TextAlignment = TextAlignment.Center,
                    Margin = new Thickness(0, 6, 0, 0)
                });
            }

            var licensedOkBtn = FooterNavButton(Loc.T("OK"), () => { closingProgrammatically = true; dialog.Close(); }, accent: true, automationId: "WizardDoneOkButton");
            licensedOkBtn.IsDefault = true;
            SetView(WrapScrollable(panel), WizardFooter(null, licensedOkBtn));
            licensedOkBtn.Focus();
        };

        showChoiceView = () =>
        {
            rebuildCurrentWizardView = () => showChoiceView!();
            var title = Loc.T("Google ドライブの接続設定");
            var description = Loc.T("Google ドライブ接続用のキー（JSON）を AI 拡張機能「Muse」で自動作成します。");
            var heroImage = LoadApiGuideImage("muse", 0);
            Action onNext = () => showMuseView!(1);
            var stage = BuildScreenshotStage(heroImage, "WizardChoicePreviewFrame", onPrev: null, onNext: onNext);
            var layout = BuildFixedGuideView(
                "GoogleSetupWizardChoiceView",
                Loc.T("セットアップガイド"),
                title,
                description,
                descriptionAutomationId: null,
                actionBandContent: BuildMuseTopActionBand(),
                stage);

            var cancelBtn = FooterNavButton(
                Loc.T("やめる"),
                () => { closingProgrammatically = true; dialog.Close(); },
                automationId: "WizardCancelButton",
                left: true);
            cancelBtn.IsCancel = true;

            var (directLink, selectJsonBtn) = BuildFooterJsonActions("choice", () => showChoiceView!());

            var proceedBtn = FooterNavButton(Loc.T("次へ"), onNext, accent: true, automationId: "WizardChoiceCreateApiKey");
            proceedBtn.IsDefault = true;
            SetView(layout, WizardFooter(cancelBtn, directLink, selectJsonBtn, proceedBtn), onPrev: null, onNext: onNext);
        };

        showDirectInputView = onBack =>
        {
            rebuildCurrentWizardView = () => showDirectInputView!(onBack);
            static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 10, 0, 4), FontWeight = FontWeights.SemiBold, FontSize = 12.5 };
            var panel = new StackPanel();
            System.Windows.Automation.AutomationProperties.SetAutomationId(panel, "GoogleSetupWizardDirectInputView");

            var directTopBar = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            directTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            directTopBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var directStepLabel = new TextBlock
            {
                Text = Loc.T("セットアップガイド"),
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
            directStepLabel.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
            Grid.SetColumn(directStepLabel, 0);
            directTopBar.Children.Add(directStepLabel);
            var (directLangBar, _) = BuildWizardLanguageBar();
            directLangBar.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(directLangBar, 1);
            directTopBar.Children.Add(directLangBar);
            panel.Children.Add(directTopBar);

            panel.Children.Add(Dialogs.Heading(Loc.T("クライアント ID を直接入力する（上級者向け）")));
            panel.Children.Add(Caption(Loc.T("JSON ファイルを使わず直接入力する場合は、Google Cloud に表示されたクライアント ID とクライアント シークレットを貼り付けて下のボタンを押してください。")));
            panel.Children.Add(Label(Loc.T("クライアント ID")));
            var clientId = new TextBox { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Stretch, Text = draftClientId };
            System.Windows.Automation.AutomationProperties.SetAutomationId(clientId, "WizardClientIdBox");
            panel.Children.Add(clientId);

            panel.Children.Add(Label(Loc.T("クライアント シークレット")));
            var clientSecret = new SecretBox { MaxWidth = 560, HorizontalAlignment = HorizontalAlignment.Stretch };
            clientSecret.Password = draftClientSecret;
            System.Windows.Automation.AutomationProperties.SetAutomationId(clientSecret, "WizardClientSecretBox");
            panel.Children.Add(clientSecret);

            var missing = new TextBlock
            {
                Text = Loc.T("クライアント ID とクライアント シークレットの両方を入力してください。"),
                Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap,
                Visibility = Visibility.Collapsed, Margin = new Thickness(0, 8, 0, 0)
            };
            panel.Children.Add(missing);

            async Task SignInManuallyAsync()
            {
                if (IsAuthBusy) return;
                var (id, secret) = (clientId.Text.Trim(), clientSecret.Password.Trim());
                if (id.Length == 0 || secret.Length == 0)
                {
                    missing.Visibility = Visibility.Visible;
                    if (id.Length == 0) clientId.Focus();
                    else clientSecret.FocusInput();
                    return;
                }
                missing.Visibility = Visibility.Collapsed;
                if (!StoreLicense.IsLicensed)
                {
                    showVerifyView!("direct", () => showDirectInputView!(onBack), () => (id, secret, (string?)null), null);
                    return;
                }
                var activeAccounts = Google.GoogleAccounts.Current.Sessions.Count(session => session.State is not (Google.GoogleAccountState.Removed or Google.GoogleAccountState.Unread));
                if (Google.GoogleAuth.HasClient && activeAccounts > 0)
                {
                    if (await ReplaceGoogleClientCoreAsync(() => Google.GoogleAuth.StageClient(id, secret, null), activeAccounts, fileToOfferDelete: null) && !closed)
                    {
                        pendingLicenseRebuild = false;
                        showDoneView!();
                        return;
                    }
                    FlushPendingLicenseRebuild();
                    return;
                }
                try
                {
                    Google.GoogleAuth.RegisterClient(id, secret, null);
                    ClearDismissedSisterClient();
                }
                catch (Exception error) when (error is InvalidOperationException or ArgumentException or IOException or UnauthorizedAccessException)
                {
                    Dialogs.Message(DialogOwner, Loc.T("登録できませんでした"), error.Message);
                    FlushPendingLicenseRebuild();
                    return;
                }
                if (IsVisible) Refresh();
                if (await SignInToGoogleAsync(new Google.GoogleSignInRequest()) && !closed)
                {
                    pendingLicenseRebuild = false;
                    showDoneView!();
                    return;
                }
                FlushPendingLicenseRebuild();
            }

            var backBtn = FooterNavButton(Loc.T("戻る"), onBack, automationId: "WizardBackButton", left: true);
            var signInBtn = FooterAsyncButton(
                StoreLicense.IsLicensed ? Loc.T("登録して Google にログイン") : Loc.T("登録して接続キーを確認"),
                SignInManuallyAsync, accent: true, automationId: "WizardDirectSignInButton");

            void EnterSignsIn(object sender, System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key != System.Windows.Input.Key.Enter || !signInBtn.IsEnabled) return;
                e.Handled = true;
                _ = SignInManuallyAsync();
            }
            clientId.KeyDown += EnterSignsIn;
            clientSecret.KeyDown += EnterSignsIn;
            clientId.TextChanged += (_, _) => { draftClientId = clientId.Text; missing.Visibility = Visibility.Collapsed; };
            clientSecret.PasswordChanged += () => { draftClientSecret = clientSecret.Password; missing.Visibility = Visibility.Collapsed; };

            SetView(WrapScrollable(panel), WizardFooter(backBtn, signInBtn));
        };

        showMuseView = step =>
        {
            var clamped = Math.Clamp(step, 1, 5);
            rebuildCurrentWizardView = () => showMuseView!(clamped);
            var image = LoadApiGuideImage("muse", clamped);
            Action onPrev = clamped == 1 ? () => showChoiceView!() : () => showMuseView!(clamped - 1);
            Action? onNext = clamped < 5 ? () => showMuseView!(clamped + 1) : null;

            string heading;
            string description;
            if (clamped == 1)
            {
                heading = Loc.T("1. Chrome に「Muse」の拡張機能を追加する");
                description = Loc.T("下のボタンからウェブストアを開き、「Muse from Meta」を追加します。");
            }
            else if (clamped == 2)
            {
                heading = Loc.T("2. プロンプトをコピーして Muse に貼り付ける");
                description = Loc.T("下のボタンでプロンプトをコピーし、Chrome 右上の Muse に貼り付けて送信します。");
            }
            else if (clamped == 3)
            {
                heading = Loc.T("3. Muse とやりとりして作業を進めてもらう");
                description = Loc.T("アカウント確認などに返答します（左上の赤丸「Muse」から作業画面を開けます）。");
            }
            else if (clamped == 4)
            {
                heading = Loc.T("4. JSON ファイルがダウンロードされるまで待つ");
                description = Loc.T("完了して右上にダウンロード表示が出たら、右下の「JSON ファイルを選択…」を押します。");
            }
            else
            {
                heading = Loc.T("5. ダウンロードした JSON ファイルを選択する");
                description = Loc.T("右下の「JSON ファイルを選択…」から、保存された JSON ファイルを選びます。");
            }

            var stage = BuildScreenshotStage(image, "MusePreviewFrame", onPrev, onNext);

            var layout = BuildFixedGuideView(
                "ApiSetupMusePanel",
                Loc.F("かんたん自動設定（Muse） — {0} / 6", clamped),
                heading,
                description,
                clamped == 3 ? "MuseTabGroupTip" : null,
                BuildMuseTopActionBand(),
                stage);

            var backBtn = FooterNavButton(Loc.T("戻る"), onPrev, automationId: "WizardBackButton", left: true);
            if (clamped < 5)
            {
                var (directLink, selectJsonBtn) = BuildFooterJsonActions("muse", () => showMuseView!(clamped));
                var nextBtn = FooterNavButton(Loc.T("次へ"), onNext!, accent: true, automationId: "WizardNextButton");
                nextBtn.IsDefault = true;
                SetView(layout, WizardFooter(backBtn, directLink, selectJsonBtn, nextBtn), onPrev, onNext);
            }
            else
            {
                var (directLink, selectJsonBtn) = BuildFooterJsonActions("muse", () => showMuseView!(5), accentJson: true, selectAutomationId: "SelectJsonSignInButton");
                selectJsonBtn.IsDefault = true;

                SetView(layout, WizardFooter(backBtn, directLink, selectJsonBtn), onPrev, onNext: null);
            }
        };

        showChoiceView();
        Dialogs.Show(dialog);
    }

    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, System.Windows.Media.Imaging.BitmapImage?> ApiGuideImageCache = new(StringComparer.Ordinal);

    /// <summary>
    /// Loads an optional embedded PNG for the in-app Google API setup wizard
    /// (<c>Assets/api-guide/{prefix}{step}.{lang}.png</c>, falling back to <c>.ja.png</c> then <c>.png</c>).
    /// Returns null gracefully without errors if the PNG asset has not been dropped into <c>Assets/api-guide/</c> yet.
    /// </summary>
    internal static System.Windows.Media.Imaging.BitmapImage? LoadApiGuideImage(string prefix, int step, string? language = null)
    {
        var lang = GuideLanguageCode(language);
        var cacheKey = $"{lang}:{prefix}{step}";
        if (ApiGuideImageCache.TryGetValue(cacheKey, out var cached)) return cached;

        string[] candidates = lang == "ja"
            ? [$"api-guide/{prefix}{step}.ja.png", $"api-guide/{prefix}{step}.png"]
            : [$"api-guide/{prefix}{step}.{lang}.png", $"api-guide/{prefix}{step}.ja.png", $"api-guide/{prefix}{step}.png"];
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        foreach (var fileName in candidates)
        {
            try
            {
                var uri = new Uri($"pack://application:,,,/CryptDrive;component/Assets/{fileName}", UriKind.Absolute);
                using var stream = Application.GetResourceStream(uri)?.Stream;
                if (stream is null) continue;
                var image = new System.Windows.Media.Imaging.BitmapImage();
                image.BeginInit();
                image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                image.StreamSource = stream;
                image.EndInit();
                image.Freeze();
                ApiGuideImageCache[cacheKey] = image;
                return image;
            }
            catch (Exception error) when (error is IOException or InvalidOperationException or UriFormatException or NotSupportedException)
            {
                continue;
            }
        }
        if (Application.Current is not null) ApiGuideImageCache[cacheKey] = null;
        return null;
    }

    /// <summary>Opens a Fluent modal zoom dialog displaying an API setup screenshot at full clarity, fitted to the screen.</summary>
    internal static void ShowApiGuideZoomDialog(Window? owner, string title, string caption, System.Windows.Media.Imaging.BitmapImage image)
    {
        var window = Dialogs.Create(owner, title, 1100);
        window.SizeToContent = SizeToContent.Manual;
        window.ResizeMode = ResizeMode.CanResize;
        window.MinWidth = 640;
        window.MinHeight = 460;
        var desiredWidth = Math.Clamp(image.PixelWidth + 64, 860, 1480);
        var desiredHeight = Math.Clamp(image.PixelHeight + 170, 620, 1040);
        FitToScreen(window, desiredWidth, desiredHeight);

        var close = Dialogs.Action(Loc.T("閉じる"), accent: true);
        close.IsDefault = true;
        close.IsCancel = true;
        close.Click += (_, _) => window.Close();
        System.Windows.Automation.AutomationProperties.SetAutomationId(close, "ApiGuideZoomCloseButton");

        var header = new StackPanel { Margin = new Thickness(24, 8, 24, 8) };
        header.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrWhiteSpace(caption))
            header.Children.Add(new TextBlock { Text = caption, TextWrapping = TextWrapping.Wrap, Opacity = 0.85, Margin = new Thickness(0, 4, 0, 0) });

        var zoomImage = new Image { Source = image, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(zoomImage, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetAutomationId(zoomImage, "ApiGuideZoomImage");
        var frame = new Border
        {
            Child = zoomImage,
            Margin = new Thickness(24, 4, 24, 12),
            Padding = new Thickness(4),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6)
        };
        frame.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");

        var root = new DockPanel { LastChildFill = true };
        var footer = Dialogs.Footer(close);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);
        root.Children.Add(frame);

        window.Content = Dialogs.Frame(window, root);
        Dialogs.Show(window);
    }

    [ThreadStatic] internal static Func<Window?, string?>? PickClientJsonForTesting;

    private string? PickClientJsonFile(Window? owner)
    {
        var owned = _authFlow == AuthFlowStage.Idle;
        if (owned) _authFlow = AuthFlowStage.PickingJson;
        try
        {
            if (PickClientJsonForTesting is { } testPicker)
                return testPicker(owner);
            var picker = new Microsoft.Win32.OpenFileDialog
            {
                Title = Loc.T("Google Cloud からダウンロードした JSON ファイルを選択"),
                Filter = Loc.T("OAuth クライアントの JSON (*.json)|*.json"),
                InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) is { Length: > 0 } profile && Directory.Exists(Path.Combine(profile, "Downloads")) ? Path.Combine(profile, "Downloads") : null
            };
            var picked = owner is { IsVisible: true } ? picker.ShowDialog(owner) == true : picker.ShowDialog() == true;
            return picked ? picker.FileName : null;
        }
        finally
        {
            if (owned && _authFlow == AuthFlowStage.PickingJson) _authFlow = AuthFlowStage.Idle;
        }
    }

    private async void RegisterGoogleClientFromJson()
    {
        try { await RegisterGoogleClientFromJsonAsync(); }
        catch (Exception error) { TellUnexpected(error); }
    }

    /// <summary>
    /// "JSON キーを選んで Google にログイン…" / "別の JSON キーに入れ替える…". The first key is registered and signed in
    /// with. Another key while accounts are kept here (案A, E-5): asked first, always (every account will need signing in
    /// again: their number is said); then the new key is staged beside the one registered, which stays, with every
    /// account, until a sign-in with the new key has worked (then it is registered in one step, and the accounts of the
    /// old key wait for their sign-in again, their vaults held until then). Called off or failed, the staged key goes and
    /// nothing changed. The same client again (a new secret only) is registered at once, no sign-in needed.
    /// </summary>
    internal async Task<bool> RegisterGoogleClientFromJsonAsync(string? preselectedFile = null)
    {
        if (IsAuthBusy) return false;
        var registry = Google.GoogleAccounts.Current;
        int Accounts() => registry.Sessions.Count(session => session.State is not (Google.GoogleAccountState.Removed or Google.GoogleAccountState.Unread));
        var replacing = StoreLicense.IsLicensed && Google.GoogleAuth.HasClient && Accounts() > 0;
        if (replacing && Busy)
        {
            Dialogs.Message(DialogOwner, Loc.T("転送中は JSON キーを入れ替えられません"), Loc.T("保管庫のファイルを転送しています。転送がすべて終わってから、もう一度お試しください。"));
            return false;
        }
        if (replacing && await Task.Run(() => VaultFilesInUse.FindInAnyVault(AppSettings.Load().Vaults.Where(NativeUnlock.IsUnlocked))) is var (_, openFile))
        {
            Dialogs.Message(DialogOwner, Loc.T("ファイルが使用中です"), VaultFilesInUse.OperationBlockedMessage(openFile));
            return false;
        }
        if (!StoreLicense.IsLicensed && Google.GoogleAuth.HasClient && !IsSetupWizardOpen && !Dialogs.Confirm(
                DialogOwner,
                Loc.T("接続キー（JSON）は登録済みです"),
                Loc.T("すでに Google ドライブの接続キー（JSON）が登録されています。新しく登録すると、現在の接続キーは上書きされます。\n\n別の JSON キーに入れ替えますか？"),
                Loc.T("別の JSON キーに入れ替える…"),
                cancelFirst: true,
                cancelText: Loc.T("戻る"),
                actionGlyph: "\uE8AB",
                cancelAtLeft: true))
            return false;
        var file = preselectedFile ?? PickClientJsonFile(DialogOwner);
        if (file is null) return false;
        if (!StoreLicense.IsLicensed)
        {
            var verified = await RunUnlicensedClientVerificationDialogAsync(() => Google.GoogleAuth.ReadClientJson(File.ReadAllText(file)));
            if (verified && IsVisible) Refresh();
            return verified;
        }
        // A file of another kind (a web app's client, a service account's key) is refused before anything changes.
        try { _ = Google.GoogleAuth.ReadClientJson(File.ReadAllText(file)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Dialogs.Message(DialogOwner, Loc.T("登録できませんでした"), error.Message);
            return false;
        }
        if (!replacing)
        {
            try
            {
                Google.GoogleAuth.RegisterClient(file);
                ClearDismissedSisterClient();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Dialogs.Message(DialogOwner, Loc.T("登録できませんでした"), error.Message);
                return false;
            }
            if (IsVisible) Refresh();
            // (offered only when this sign-in worked: one that failed or was called off may need the file again, neon H-11)
            var ok = await SignInToGoogleAsync(new Google.GoogleSignInRequest());
            if (ok) OfferToDeleteClientJson(file);
            return ok;
        }
        return await ReplaceGoogleClientAsync(file, Accounts());
    }

    /// <summary>
    /// Verifies and registers an OAuth client key while unlicensed, showing a 3-step progress modal with an explicit
    /// OK confirmation in interactive runs (and running directly without visual delay when <see cref="Dialogs.ShowForTesting"/> is active).
    /// </summary>
    private async Task<bool> RunUnlicensedClientVerificationDialogAsync(Func<(string Id, string Secret, string? Project)> readAndValidateClient)
    {
        var owned = _authFlow == AuthFlowStage.Idle;
        if (owned) _authFlow = AuthFlowStage.VerifyingClient;
        if (Dialogs.ShowForTesting is not null)
        {
            try
            {
                var client = readAndValidateClient();
                await Google.GoogleAuth.VerifyClientConnectivityAsync(client.Id, client.Secret);
                Google.GoogleAuth.RegisterClient(client.Id, client.Secret, client.Project);
                return true;
            }
            catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
            {
                Dialogs.Message(DialogOwner, Loc.T("接続キーを確認できませんでした"), error.Message);
                return false;
            }
            finally { if (owned && _authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle; }
        }

        try
        {
            var greenBrush = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
            greenBrush.Freeze();

            var verifyDialog = Dialogs.Create(DialogOwner, Loc.T("OAuth 接続キーの簡易確認"), 500);
            var okBtn = Dialogs.Action(Loc.T("確認中…"), accent: true);
            okBtn.Width = 104;
            okBtn.IsEnabled = false;
            okBtn.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(okBtn, "VerifyClientDialogOkButton");
            okBtn.Click += (_, _) => verifyDialog.Close();

            var body = Dialogs.Content(verifyDialog, Dialogs.Footer(okBtn));
            body.Children.Add(Dialogs.Heading(Loc.T("OAuth 接続キーの簡易確認")));

            static (Grid Row, TextBlock Icon, TextBlock Label) MakeStatusRow(string text)
            {
                var row = new Grid { Margin = new Thickness(0, 5, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.ColumnDefinitions.Add(new ColumnDefinition());
                var icon = new TextBlock
                {
                    Text = "\uEA3A",
                    FontFamily = IconFont,
                    FontSize = 14,
                    Width = 20,
                    Margin = new Thickness(0, 2, 8, 0),
                    Opacity = 0.45,
                    VerticalAlignment = VerticalAlignment.Top
                };
                var label = new TextBlock
                {
                    Text = text,
                    FontSize = 13.5,
                    Opacity = 0.65,
                    TextWrapping = TextWrapping.Wrap,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid.SetColumn(label, 1);
                row.Children.Add(icon);
                row.Children.Add(label);
                return (row, icon, label);
            }

            void SetActive(TextBlock icon, TextBlock label)
            {
                icon.Text = "\uEA3A";
                icon.Opacity = 1;
                icon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
                label.Opacity = 1;
                label.FontWeight = FontWeights.SemiBold;
            }

            void SetDone(TextBlock icon, TextBlock label, string text)
            {
                icon.Text = "\uE73E";
                icon.Opacity = 1;
                icon.Foreground = greenBrush;
                label.Text = text;
                label.Opacity = 1;
                label.FontWeight = FontWeights.Normal;
            }

            static void SetFailed(TextBlock icon, TextBlock label)
            {
                icon.Text = "\uE711";
                icon.Opacity = 1;
                icon.Foreground = Brushes.IndianRed;
                label.Opacity = 1;
                label.Foreground = Brushes.IndianRed;
                label.FontWeight = FontWeights.SemiBold;
            }

            var row1 = MakeStatusRow(Loc.T("JSON ファイルの形式を確認中…"));
            var row2 = MakeStatusRow(Loc.T("Google 認証サーバーで OAuth 接続キーを確認中…"));
            body.Children.Add(row1.Row);
            body.Children.Add(row2.Row);

            var progress = new ProgressBar { IsIndeterminate = true, Height = 4, Margin = new Thickness(0, 12, 0, 8) };
            body.Children.Add(progress);

            var summary = new TextBlock
            {
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 4, 0, 8),
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(summary);

            var inFlight = true;
            var succeeded = false;
            verifyDialog.Closing += (_, e) =>
            {
                if (inFlight && !CanBypassOwnedDialogCloseGuard) e.Cancel = true;
            };

            var started = false;
            verifyDialog.ContentRendered += async (_, _) =>
            {
                if (started) return;
                started = true;
                var currentStep = 1;
                try
                {
                    SetActive(row1.Icon, row1.Label);
                    await Task.Delay(400);
                    var client = readAndValidateClient();
                    SetDone(row1.Icon, row1.Label, Loc.T("JSON ファイルの形式を確認しました（デスクトップ アプリ用）"));

                    currentStep = 2;
                    SetActive(row2.Icon, row2.Label);
                    await Task.WhenAll(Google.GoogleAuth.VerifyClientConnectivityAsync(client.Id, client.Secret), Task.Delay(650));
                    Google.GoogleAuth.RegisterClient(client.Id, client.Secret, client.Project);
                    SetDone(row2.Icon, row2.Label, Loc.T("Google 認証サーバーで OAuth 接続キーを確認しました"));

                    progress.IsIndeterminate = false;
                    progress.Value = 100;
                    summary.Text = StoreLicense.IsLicensed
                        ? Loc.T("接続キー（JSON）を有効にしました。「Google にログイン」からログインできます。")
                        : Loc.T("OAuth 接続キーの簡易確認が完了しました！（実ログイン・Drive 読み書きは購入後に利用できます）");
                    summary.Foreground = greenBrush;
                    summary.Visibility = Visibility.Visible;
                    succeeded = true;
                    inFlight = false;
                    okBtn.Content = Loc.T("OK");
                    okBtn.IsEnabled = true;
                    okBtn.Focus();
                }
                catch (Exception error)
                {
                    if (currentStep == 1) SetFailed(row1.Icon, row1.Label);
                    else SetFailed(row2.Icon, row2.Label);
                    progress.Visibility = Visibility.Collapsed;
                    summary.Text = error.Message;
                    summary.Foreground = Brushes.IndianRed;
                    summary.Visibility = Visibility.Visible;
                    inFlight = false;
                    okBtn.Content = Loc.T("閉じる");
                    okBtn.IsEnabled = true;
                    okBtn.Focus();
                }
            };

            Dialogs.Show(verifyDialog);
            return succeeded;
        }
        finally { if (owned && _authFlow == AuthFlowStage.VerifyingClient) _authFlow = AuthFlowStage.Idle; }
    }

    /// <summary>
    /// Another JSON key while accounts are kept here (see <see cref="RegisterGoogleClientFromJsonAsync"/>): asked first,
    /// with the number of accounts; staged; registered only once a sign-in with it worked.
    /// </summary>
    internal Task<bool> ReplaceGoogleClientAsync(string file, int accounts, Func<string, string, bool>? confirm = null) =>
        ReplaceGoogleClientCoreAsync(() => Google.GoogleAuth.StageClient(file), accounts, file, confirm);

    private async Task<bool> ReplaceGoogleClientCoreAsync(
        Func<(string Id, string? Project, string Hash)> stageClient,
        int accounts,
        string? fileToOfferDelete,
        Func<string, string, bool>? confirm = null)
    {
        var registry = Google.GoogleAccounts.Current;
        var question = Loc.F("Google API の JSON キーを入れ替えると、ログイン中のすべての Google アカウント（{0} 件）で再ログインが必要になります。保管庫のデータと一覧は消えません。", accounts);
        if (!(confirm?.Invoke(Loc.T("別の JSON キーに入れ替えますか？"), question)
              ?? Dialogs.Confirm(DialogOwner, Loc.T("別の JSON キーに入れ替えますか？"), question, Loc.T("入れ替える"), cancelFirst: true, cancelText: Loc.T("しない")))) return false;
        // (a transfer or file open may have begun while the question was open: looked at again)
        if (Busy)
        {
            Dialogs.Message(DialogOwner, Loc.T("転送中は JSON キーを入れ替えられません"), Loc.T("保管庫のファイルを転送しています。転送がすべて終わってから、もう一度お試しください。"));
            return false;
        }
        if (await Task.Run(() => VaultFilesInUse.FindInAnyVault(AppSettings.Load().Vaults.Where(NativeUnlock.IsUnlocked))) is var (_, openNow))
        {
            Dialogs.Message(DialogOwner, Loc.T("ファイルが使用中です"), VaultFilesInUse.OperationBlockedMessage(openNow));
            return false;
        }
        (string Id, string? Project, string Hash) staged;
        try { staged = stageClient(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Dialogs.Message(DialogOwner, Loc.T("登録できませんでした"), error.Message);
            return false;
        }
        // The same client (a new secret only): every account goes on as it is (the very bytes staged, post-audit §7).
        if (staged.Id == Google.GoogleAuth.RegisteredClientId)
        {
            try { Google.GoogleAuth.PromotePendingClient(staged.Hash); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                Google.GoogleAuth.DiscardPendingClient();
                Dialogs.Message(DialogOwner, Loc.T("登録できませんでした"), error.Message);
                return false;
            }
            if (fileToOfferDelete is not null) OfferToDeleteClientJson(fileToOfferDelete);
            Refresh();
            return true;
        }
        var before = registry.Sessions.ToList();
        if (!await SignInToGoogleAsync(new Google.GoogleSignInRequest(UsePendingClient: true))) return false;
        // The accounts of the old key wait for their sign-in again: their vaults are held until then (and open by
        // themselves once it is done), account by account, never another's (M-4).
        var vaults = AppSettings.Load().Vaults;
        foreach (var session in before.Where(session => session.State == Google.GoogleAccountState.NeedsReauth))
            NativeUnlock.SuspendForAccount(VaultAccounts.Of(session, vaults));
        if (fileToOfferDelete is not null) OfferToDeleteClientJson(fileToOfferDelete);
        return true;
    }

    /// <summary>
    /// Once signing in with the downloaded client JSON has worked (not before: a sign-in that failed may need it again),
    /// asks whether to keep the downloaded JSON for backup (since Google Cloud does not allow re-downloading it) or
    /// delete the copy left in Downloads (CryptDrive keeps its own copy).
    /// </summary>
    private void OfferToDeleteClientJson(string file)
    {
        if (!Google.GoogleAccount.IsSignedIn || !Google.GoogleAuth.HasClient || !File.Exists(file)) return;
        if (!Dialogs.Confirm(DialogOwner, Loc.T("ダウンロード元の JSON ファイルをどうしますか？"),
                Loc.F("Google ドライブへのログインが完了し、接続キーをこの PC の CryptDrive 内に保存しました（後から「アカウント」画面で書き出すこともできます）。\n\n※ Google Cloud の仕様上、同じ JSON ファイルを後から再ダウンロードすることはできません。PC の買い替えや 2 台目の PC に備えて安全な場所に保管する場合は「残しておく」を選んでください。「ダウンロード」フォルダー（{0}）にそのまま残したくない場合のみ削除してください。", file),
                Loc.T("ダウンロード元の JSON を削除する"), cancelFirst: true, cancelText: Loc.T("残しておく")))
            return;
        try
        {
            File.Delete(file);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Dialogs.Message(DialogOwner, Loc.T("JSON ファイルを削除できませんでした"), Loc.F("{0}\n\nエクスプローラーで {1} を開き、手動で削除してください。", error.Message, file));
        }
        Refresh();
    }

    /// <summary>Exports the currently registered Google OAuth client JSON for backup to another PC or safe storage.</summary>
    private void ExportGoogleClientJson()
    {
        if (IsPickingJson || !Google.GoogleAuth.HasClient) return;
        var picker = new Microsoft.Win32.SaveFileDialog
        {
            Title = Loc.T("登録中の Google API 接続キー（JSON）をバックアップ"),
            Filter = Loc.T("OAuth クライアントの JSON (*.json)|*.json"),
            FileName = Google.GoogleAccount.Project is { Length: > 0 } proj
                ? $"cryptdrive-google-client-{proj}.json"
                : "cryptdrive-google-client.json"
        };
        var owned = _authFlow == AuthFlowStage.Idle;
        if (owned) _authFlow = AuthFlowStage.PickingJson;
        bool picked;
        var owner = DialogOwner;
        try { picked = owner is { IsVisible: true } ? picker.ShowDialog(owner) == true : picker.ShowDialog() == true; }
        finally { if (owned && _authFlow == AuthFlowStage.PickingJson) _authFlow = AuthFlowStage.Idle; }
        if (!picked) return;
        try
        {
            var json = File.ReadAllText(Google.GoogleAuth.ClientFile);
            Google.GoogleAuth.ReadClientJson(json);
            File.WriteAllText(picker.FileName, json, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            Dialogs.Message(DialogOwner, Loc.T("接続キー（JSON）をバックアップしました"), Loc.F("接続キーを {0} にバックアップしました。安全な場所に保管し、第三者には共有しないでください。", picker.FileName));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Dialogs.Message(DialogOwner, Loc.T("保存できませんでした"), error.Message);
        }
    }

    private Window? _activeSignInDialog;

    /// <summary>
    /// Opens the pre-sign-in / in-progress Fluent modal dialog (showing the anonymized 2-step unverified-app guide right
    /// beside the browser launch button) without greying out the Account tab. Returns true when Google sign-in completed.
    /// </summary>
    internal async Task<bool> SignInToGoogleAsync(Google.GoogleSignInRequest request, Action? register = null, bool showCompletionDialog = true)
    {
        if (!StoreLicense.IsLicensed)
        {
            Dialogs.Message(DialogOwner, Loc.T("製品版ライセンスが必要です"),
                Loc.T("Google アカウントへのログインと Google ドライブ上の保管庫作成は、製品版ライセンスをご購入いただくと利用できます。"));
            return false;
        }
        if (IsSigningIn)
        {
            if (_activeSignInDialog is { IsVisible: true } active) active.Activate();
            return false;
        }
        return await SignInToGoogleCoreAsync(request, register, showCompletionDialog);
    }

    internal static readonly AsyncLocal<Action<string>?> OpenBrowserForTesting = new();

    internal static Action<string>? OpenExplorerFolderForTesting { get; set; }
    internal Task? LastDemoCiphertextOpenTaskForTesting { get; private set; }
    private readonly SemaphoreSlim _openingDemoCiphertextGate = new(1, 1);

    internal async Task OpenDemoCiphertextFolderAsync()
    {
        if (!_openingDemoCiphertextGate.Wait(0)) return;
        var demoCancel = DemoVault.LifecycleToken;
        try
        {
            var folder = await Task.Run(() => DemoVault.EnsureLocalCiphertextFolderAsync(demoCancel));
            if (demoCancel.IsCancellationRequested) return;
            if (OpenExplorerFolderForTesting is { } open)
            {
                open(folder);
                return;
            }
            System.Diagnostics.Process.Start(Windows.SystemPrograms.Explorer(folder));
        }
        catch (OperationCanceledException error) when (Cancellation.IsRequested(error, demoCancel))
        {
            return;
        }
        catch (Exception error) when (error is IOException or HttpRequestException or System.ComponentModel.Win32Exception or UnauthorizedAccessException or InvalidOperationException || Cancellation.IsTimeout(error, demoCancel))
        {
            Dialogs.Message(this, Loc.T("暗号化されたファイルを開けませんでした"), error.Message);
        }
        finally
        {
            _openingDemoCiphertextGate.Release();
        }
    }

    private static void TryOpenBrowser(string address)
    {
        if (OpenBrowserForTesting.Value is { } open) { open(address); return; }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(address) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception error) { Console.Error.WriteLine($"Could not open the browser for Google sign-in: {Windows.AppLog.Describe(error)}"); }
    }

    internal static readonly string[] SupportedGuideLanguages = ["ja", "en", "zh-Hans", "zh-Hant", "ko", "de"];

    internal static string GuideLanguageCode(string? language = null)
    {
        var code = language ?? Loc.EffectiveLanguage;
        if (SupportedGuideLanguages.Contains(code, StringComparer.Ordinal)) return code;
        return string.IsNullOrEmpty(code) || code == "ja" ? "ja" : "en";
    }

    internal const int OAuthSlideCount = 4;

    /// <summary>Loads an embedded WPF resource PNG for the localized OAuth guide (safe in both app and headless tests).</summary>
    internal static System.Windows.Media.Imaging.BitmapImage? LoadGuideImage(int step, string? language = null) =>
        LoadGuideImage($"step{step}", language);

    /// <summary>
    /// Loads an embedded WPF resource PNG for the given OAuth guide step key (e.g. <c>"step1"</c>, <c>"step2b"</c>),
    /// falling back to <c>.ja.png</c> when a localized asset is not yet present.
    /// </summary>
    internal static System.Windows.Media.Imaging.BitmapImage? LoadGuideImage(string stepKey, string? language = null)
    {
        var lang = GuideLanguageCode(language);
        var primary = $"oauth-guide/{stepKey}.{lang}.png";
        var image = TryLoadGuideResource(primary, logOnError: lang == "ja");
        if (image is not null || lang == "ja") return image;
        return TryLoadGuideResource($"oauth-guide/{stepKey}.ja.png", logOnError: true);
    }

    private static System.Windows.Media.Imaging.BitmapImage? TryLoadGuideResource(string fileName, bool logOnError)
    {
        try
        {
            _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
            var image = new System.Windows.Media.Imaging.BitmapImage();
            image.BeginInit();
            image.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
            image.UriSource = new Uri($"pack://application:,,,/CryptDrive;component/Assets/{fileName}", UriKind.Absolute);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or UriFormatException or NotSupportedException)
        {
            if (logOnError)
                Console.Error.WriteLine($"Could not load OAuth guide image {fileName}: {AppLog.Describe(error)}");
            return null;
        }
    }

    /// <summary>
    /// Creates a full-height subtle-hover side navigation chevron button shared between the Google API setup wizard
    /// and the Google sign-in OAuth guide slideshow.
    /// </summary>
    private static Button CreateSideNavZoneButton(
        FrameworkElement resourceHost,
        string glyph,
        string tooltip,
        string automationId,
        Thickness margin,
        Action onClick)
    {
        var chevron = new TextBlock
        {
            Text = glyph,
            FontFamily = IconFont,
            FontSize = 22,
            Opacity = 0.65,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        var template = new ControlTemplate(typeof(Button));
        var borderFactory = new FrameworkElementFactory(typeof(Border));
        borderFactory.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        borderFactory.SetValue(Border.CornerRadiusProperty, new CornerRadius(8));
        var presenterFactory = new FrameworkElementFactory(typeof(ContentPresenter));
        presenterFactory.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        presenterFactory.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        borderFactory.AppendChild(presenterFactory);
        template.VisualTree = borderFactory;

        var button = new Button
        {
            Template = template,
            Content = chevron,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            Margin = margin,
            Background = Brushes.Transparent,
            Cursor = System.Windows.Input.Cursors.Hand,
            ToolTip = tooltip
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, automationId);
        System.Windows.Automation.AutomationProperties.SetName(button, tooltip);
        var hover = (Brush?)resourceHost.TryFindResource("SubtleFillColorSecondaryBrush")
            ?? (Brush?)Application.Current?.TryFindResource("SubtleFillColorSecondaryBrush")
            ?? new SolidColorBrush(Color.FromArgb(0x0F, 0, 0, 0));
        button.MouseEnter += (_, _) =>
        {
            if (!button.IsEnabled) return;
            button.Background = hover;
            chevron.Opacity = 1.0;
        };
        button.MouseLeave += (_, _) =>
        {
            button.Background = Brushes.Transparent;
            chevron.Opacity = 0.65;
        };
        button.IsVisibleChanged += (_, _) =>
        {
            if (!button.IsVisible)
            {
                button.Background = Brushes.Transparent;
                chevron.Opacity = 0.65;
            }
        };
        button.Click += (_, e) => { e.Handled = true; onClick(); };
        return button;
    }

    /// <summary>
    /// Builds the 4-slide Google OAuth visual slide-show card used inside the sign-in modal:
    /// Step 1 ("詳細") → Step 2 ("CryptDrive（安全ではないページ）に移動") → Alt pattern (direct red box) → Step 3 (Drive checkbox + "次へ").
    /// Uses <see cref="Dialogs.SteadyNote"/> for the 4 captions and a fixed-height image viewport so switching
    /// slides never shifts dialog height in any language.
    /// </summary>
    internal static (Border Card, Action<int> SelectSlide) BuildOAuthSlideShowCard(Window dialog, Action openDetail, Action<int> onSlideChanged)
    {
        var slides = new[]
        {
            LoadGuideImage("step1"),
            LoadGuideImage("step2"),
            LoadGuideImage("step2b"),
            LoadGuideImage("step3")
        };
        string[] captions =
        [
            Loc.T("手順 1/3：「確認されていません」と表示されたら、左下の「詳細」をクリックします（「詳細」がなく赤い枠が出た場合は「別パターン」へ）。"),
            Loc.T("手順 2/3：下に表示される「CryptDrive（安全ではないページ）に移動」をクリックします。"),
            Loc.T("別パターン（別アカウント追加時など）：「詳細」がなく最初から赤い枠が出た場合は、赤枠内の「CryptDrive に移動（安全でないサイト）」をクリックします。"),
            Loc.T("手順 3/3：「Google ドライブのすべてのファイルの参照、編集、作成、削除」に必ずチェックを入れて「次へ」を押します。")
        ];
        (string Label, string AutomationId, bool Wide)[] pillSpecs =
        [
            ("1", "OAuthSlideDot1", false),
            ("2", "OAuthSlideDot2", false),
            (Loc.T("別パターン"), "OAuthSlideDotAlt", true),
            ("3", "OAuthSlideDot3", false)
        ];
        var currentIndex = 0;

        var panel = new StackPanel();

        var topBar = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };
        var whyLink = Dialogs.Link(Loc.T("なぜこの画面が出るのですか？"), maxWidth: null, margin: new Thickness(8, 0, 0, 0));
        System.Windows.Automation.AutomationProperties.SetAutomationId(whyLink, "GoogleUnverifiedGuideButton");
        whyLink.Click += (_, e) => { e.Handled = true; openDetail(); };
        DockPanel.SetDock(whyLink, Dock.Right);
        topBar.Children.Add(whyLink);

        var dotsPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var dots = new Button[OAuthSlideCount];
        Action<int>? select = null;
        for (var i = 0; i < OAuthSlideCount; i++)
        {
            var target = i;
            var spec = pillSpecs[i];
            var dot = new Button
            {
                Content = spec.Label,
                Height = 26,
                MinWidth = spec.Wide ? 28 : 0,
                MinHeight = 0,
                Padding = spec.Wide ? new Thickness(10, 0, 10, 0) : new Thickness(0),
                Margin = new Thickness(0, 0, 6, 0),
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center
            };
            if (!spec.Wide) dot.Width = 28;
            System.Windows.Automation.AutomationProperties.SetAutomationId(dot, spec.AutomationId);
            dot.Click += (_, e) => { e.Handled = true; select?.Invoke(target); };
            dots[i] = dot;
            dotsPanel.Children.Add(dot);
        }
        topBar.Children.Add(dotsPanel);
        panel.Children.Add(topBar);

        var (captionArea, captionText) = Dialogs.SteadyNote(captions, () => new TextBlock
        {
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 19
        });
        captionArea.Margin = new Thickness(0, 0, 0, 10);
        System.Windows.Automation.AutomationProperties.SetAutomationId(captionText, "OAuthSlideCaption");
        panel.Children.Add(captionArea);

        var viewportRow = new Grid();
        viewportRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
        viewportRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        viewportRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });

        var prevArrow = CreateSideNavZoneButton(
            dialog,
            "\uE76B",
            Loc.T("前の手順"),
            "PrevOAuthSlideArrow",
            new Thickness(0, 2, 4, 2),
            () => select?.Invoke(currentIndex - 1));
        Grid.SetColumn(prevArrow, 0);
        viewportRow.Children.Add(prevArrow);

        var slideTransform = new TranslateTransform();
        var slideImage = new Image
        {
            Source = slides[0],
            Stretch = Stretch.Uniform,
            RenderTransform = slideTransform
        };
        RenderOptions.SetBitmapScalingMode(slideImage, BitmapScalingMode.HighQuality);
        System.Windows.Automation.AutomationProperties.SetAutomationId(slideImage, "OAuthGuideSlideImage");
        var imgFrame = new Border
        {
            Child = slideImage,
            Height = 264,
            Background = Brushes.White,
            BorderBrush = new SolidColorBrush(Color.FromRgb(0xD1, 0xD5, 0xDB)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(4),
            ClipToBounds = true
        };
        Grid.SetColumn(imgFrame, 1);
        viewportRow.Children.Add(imgFrame);

        var nextArrow = CreateSideNavZoneButton(
            dialog,
            "\uE76C",
            Loc.T("次の手順"),
            "NextOAuthSlideArrow",
            new Thickness(4, 2, 0, 2),
            () => select?.Invoke(currentIndex + 1));
        Grid.SetColumn(nextArrow, 2);
        viewportRow.Children.Add(nextArrow);

        panel.Children.Add(viewportRow);

        const int lastIndex = OAuthSlideCount - 1;
        select = target =>
        {
            var clamped = Math.Clamp(target, 0, lastIndex);
            var previous = currentIndex;
            var direction = clamped >= previous ? 1 : -1;
            currentIndex = clamped;
            slideImage.Source = slides[clamped];
            captionText.Text = captions[clamped];
            for (var i = 0; i < dots.Length; i++)
                AccentWhenReady(dots[i], i == clamped);
            prevArrow.IsEnabled = clamped > 0;
            prevArrow.Visibility = clamped > 0 ? Visibility.Visible : Visibility.Hidden;
            nextArrow.IsEnabled = clamped < lastIndex;
            nextArrow.Visibility = clamped < lastIndex ? Visibility.Visible : Visibility.Hidden;
            if (previous != clamped && dialog.IsVisible && SystemParameters.ClientAreaAnimation)
            {
                var ease = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut };
                slideTransform.BeginAnimation(TranslateTransform.XProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(direction * 32, 0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
                slideImage.BeginAnimation(UIElement.OpacityProperty,
                    new System.Windows.Media.Animation.DoubleAnimation(0.4, 1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = ease });
            }
            else
            {
                slideTransform.BeginAnimation(TranslateTransform.XProperty, null);
                slideTransform.X = 0;
                slideImage.BeginAnimation(UIElement.OpacityProperty, null);
                slideImage.Opacity = 1.0;
            }
            onSlideChanged(clamped);
        };
        select(0);

        var card = new Border
        {
            Child = panel,
            Padding = new Thickness(14, 12, 14, 12),
            Margin = new Thickness(0, 0, 0, 10),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        card.SetResourceReference(Border.BackgroundProperty, "CardBackgroundFillColorDefaultBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "GoogleUnverifiedGuideCard");
        return (card, select);
    }

    /// <summary>Opens a concise explanation popup explaining why Google displays the unverified-app screen for personal API keys.</summary>
    internal static void ShowGoogleUnverifiedGuideDetail(Window? owner)
    {
        var title = Loc.T("「このアプリは Google で確認されていません」と表示される理由");
        var window = Dialogs.Create(owner, title, 520);
        var close = Dialogs.Action(Loc.T("前の画面へ戻る"));
        close.Click += (_, _) => window.Close();
        System.Windows.Automation.AutomationProperties.SetAutomationId(close, "GoogleUnverifiedGuideCloseButton");
        var body = Dialogs.Content(window, Dialogs.RoleFooter(window, back: close, accept: null, harm: DialogHarm.Destructive));
        body.Children.Add(Dialogs.Heading(title));
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("自分専用の Google 接続キー（個人プロジェクト）を使って直接通信するため、Google の仕様で必ずこの確認画面が表示されます。異常や危険ではありません。"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22,
            Margin = new Thickness(0, 0, 0, 12)
        });
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("・接続先はあなた自身が作成した Google プロジェクトです。第三者や開発者にファイル・パスワードが渡ることはありません。\n・2つ目以降のアカウント追加時などは「詳細」がなく最初から赤い枠が出る場合がありますが、枠内のメールアドレスはご自身の接続キー発行アカウントですので、そのまま進んで問題ありません。"),
            TextWrapping = TextWrapping.Wrap,
            LineHeight = 22,
            Opacity = 0.9,
            Margin = new Thickness(0, 0, 0, 4)
        });
        Dialogs.Show(window);
    }

    private async Task<bool> SignInToGoogleCoreAsync(Google.GoogleSignInRequest request, Action? register, bool showCompletionDialog = true)
    {
        var signedIn = false;
        string? signedInEmail = null;
        _authFlow = AuthFlowStage.SigningIn;
        _signInUrl = null;
        using var cancel = new CancellationTokenSource();
        Page? returnTo = null;
        Task? pendingSignInTask = null;

        try
        {
            var title = request.Expected?.Email is { Length: > 0 } targetEmail
                ? Loc.F("{0} にログイン", targetEmail)
                : Loc.T("Google アカウントにログイン");
            var dialog = Dialogs.Create(DialogOwner, title, 640);
            var nextButton = Dialogs.Action(Loc.T("次へ"), accent: true);
            nextButton.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(nextButton, "NextOAuthSlideButton");
            var idleStartContent = Loc.T("既定のブラウザーでログインする");
            var startButton = Dialogs.Action(idleStartContent);
            System.Windows.Automation.AutomationProperties.SetAutomationId(startButton, "StartBrowserSignInButton");

            var dialogClosed = false;
            var currentSlide = 0;
            var startedOnce = false;
            var waiting = false;

            var backButton = Dialogs.Action(Loc.T("戻る"));
            backButton.Margin = new Thickness(0);
            System.Windows.Automation.AutomationProperties.SetAutomationId(backButton, "PrevOAuthSlideButton");

            var reopenLink = Dialogs.Link(Loc.T("もう一度開く"), maxWidth: null, margin: new Thickness(0));
            System.Windows.Automation.AutomationProperties.SetAutomationId(reopenLink, "ReopenBrowserSignInButton");
            reopenLink.Click += (_, _) =>
            {
                if (_signInUrl is { Length: > 0 } url) TryOpenBrowser(url);
            };

            var copyUrlText = Loc.T("URLをコピー");
            var copyUrlLink = Dialogs.Link(copyUrlText, maxWidth: null, margin: new Thickness(0));
            System.Windows.Automation.AutomationProperties.SetAutomationId(copyUrlLink, "CopyBrowserSignInUrlButton");
            System.Windows.Threading.DispatcherTimer? copyResetTimer = null;
            copyUrlLink.Click += (_, _) =>
            {
                if (_signInUrl is not { Length: > 0 } url) return;
                try { Dialogs.CopySecret(url); }
                catch (System.Runtime.InteropServices.ExternalException) { return; }
                if (copyUrlLink.Content is TextBlock label)
                {
                    var copiedText = Loc.T("コピーしました");
                    label.Text = copiedText;
                    label.ToolTip = copiedText;
                    copyResetTimer?.Stop();
                    copyResetTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
                    copyResetTimer.Tick += (_, _) =>
                    {
                        copyResetTimer.Stop();
                        if (dialogClosed) return;
                        label.Text = copyUrlText;
                        label.ToolTip = copyUrlText;
                    };
                    copyResetTimer.Start();
                }
            };

            var waitingLinksPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(12, 0, 0, 0),
                Visibility = Visibility.Collapsed
            };
            waitingLinksPanel.Children.Add(reopenLink);
            waitingLinksPanel.Children.Add(new TextBlock
            {
                Text = "·",
                Opacity = 0.5,
                Margin = new Thickness(8, 0, 8, 0),
                VerticalAlignment = VerticalAlignment.Center
            });
            waitingLinksPanel.Children.Add(copyUrlLink);

            var asideHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            asideHost.Children.Add(backButton);
            asideHost.Children.Add(waitingLinksPanel);

            var body = Dialogs.Content(dialog, Dialogs.Footer(asideHost, startButton, nextButton));
            body.Children.Add(Dialogs.Heading(title));
            var lead = Dialogs.Body(Loc.T("既定のブラウザーを開いて Google アカウントにログインします。ログインが完了すると自動的にこの画面へ戻ります。"));
            lead.Margin = new Thickness(0, 0, 0, 10);
            body.Children.Add(lead);

            void SyncFooter()
            {
                startButton.Visibility = Visibility.Visible;
                if (!startedOnce && !waiting)
                {
                    waitingLinksPanel.Visibility = Visibility.Collapsed;
                    if (currentSlide < OAuthSlideCount - 1)
                    {
                        nextButton.Visibility = Visibility.Visible;
                        nextButton.IsDefault = true;
                        AccentWhenReady(startButton, false);
                        startButton.Content = idleStartContent;
                        startButton.Opacity = 1.0;
                        startButton.IsHitTestVisible = startButton.Focusable = true;
                        startButton.IsDefault = false;
                        startButton.IsEnabled = true;
                    }
                    else
                    {
                        nextButton.Visibility = Visibility.Collapsed;
                        nextButton.IsDefault = false;
                        AccentWhenReady(startButton, true);
                        startButton.Content = idleStartContent;
                        startButton.Opacity = 1.0;
                        startButton.IsHitTestVisible = startButton.Focusable = startButton.IsDefault = true;
                        startButton.IsEnabled = true;
                    }
                    return;
                }

                waitingLinksPanel.Visibility = _signInUrl is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
                nextButton.Visibility = Visibility.Collapsed;
                nextButton.IsDefault = false;
                AccentWhenReady(startButton, true);
                if (waiting)
                {
                    startButton.IsHitTestVisible = startButton.Focusable = startButton.IsDefault = false;
                    startButton.Opacity = 0.85;
                    startButton.Content = Dialogs.BusyContent(Loc.T("ブラウザーでログイン中…"));
                }
                else
                {
                    startButton.Content = idleStartContent;
                    startButton.Opacity = 1.0;
                    startButton.IsHitTestVisible = startButton.Focusable = startButton.IsDefault = true;
                    startButton.IsEnabled = true;
                }
            }

            var (slideCard, selectSlide) = BuildOAuthSlideShowCard(dialog, () => ShowGoogleUnverifiedGuideDetail(dialog), index =>
            {
                currentSlide = index;
                SyncFooter();
            });
            body.Children.Add(slideCard);

            backButton.Click += (_, _) =>
            {
                if (!startedOnce && !waiting && currentSlide > 0)
                {
                    selectSlide(currentSlide - 1);
                    return;
                }
                cancel.Cancel();
                dialog.Close();
            };
            nextButton.Click += (_, _) => selectSlide(currentSlide + 1);
            dialog.PreviewKeyDown += (_, e) =>
            {
                if (e.Key == System.Windows.Input.Key.Left && currentSlide > 0)
                {
                    selectSlide(currentSlide - 1);
                    e.Handled = true;
                }
                else if (e.Key == System.Windows.Input.Key.Right && currentSlide < OAuthSlideCount - 1)
                {
                    selectSlide(currentSlide + 1);
                    e.Handled = true;
                }
                else if (e.Key == System.Windows.Input.Key.Escape)
                {
                    cancel.Cancel();
                    dialog.Close();
                    e.Handled = true;
                }
            };

            var errorText = new TextBlock
            {
                Foreground = Brushes.IndianRed,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 12.5,
                Visibility = Visibility.Collapsed,
                Margin = new Thickness(0, 0, 0, 8)
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(errorText, "GoogleSignInErrorText");
            body.Children.Add(errorText);

            void SetWaitingUi(bool isWaiting)
            {
                waiting = isWaiting;
                SyncFooter();
            }

            var registeredOnce = false;
            async Task RunBrowserSignInAsync()
            {
                try
                {
                    if (register is not null && !registeredOnce)
                    {
                        await Task.Run(register);
                        registeredOnce = true;
                    }
                    var result = await Google.GoogleAccounts.Current.SignInAsync(request, address =>
                    {
                        _signInUrl = address;
                        _ = dialog.Dispatcher.BeginInvoke(() =>
                        {
                            if (dialogClosed) return;
                            SyncFooter();
                        });
                        TrayApplication.SetSandboxOAuthActive(true);
                        TryOpenBrowser(address);
                    }, reason => dialog.Dispatcher.BeginInvoke(() =>
                    {
                        if (dialogClosed || !IsSigningIn) return;
                        _authFlow = AuthFlowStage.SignInRetryable;
                        errorText.Text = Loc.F("ログインできませんでした：{0}", reason);
                        errorText.Visibility = Visibility.Visible;
                        SetWaitingUi(false);
                    }), cancel.Token);
                    signedInEmail = result.Session.Email;
                    _chosenAccount = result.Session.Key;
                    AccountSignedIn(result.Session.Key);
                    if (IsVisible && _page == Page.Account) returnTo = _returnAfterSignIn;
                    _returnAfterSignIn = null;
                    if (!IsVisible) { _page = Page.Account; _toTop = true; }
                    signedIn = true;
                    if (!dialogClosed) dialog.Close();
                }
                catch (OperationCanceledException error) when (Cancellation.IsRequested(error, cancel.Token) || Cancellation.IsTimeout(error, cancel.Token))
                {
                    if (!dialogClosed && Cancellation.IsTimeout(error, cancel.Token))
                    {
                        _signInUrl = null;
                        errorText.Text = Loc.F("ログインしませんでした。{0}", (register is not null && Google.GoogleAuth.HasClient ? Loc.T("接続キーの登録は済んでいるため、「Googleにログイン」からやり直せます。") : ""));
                        errorText.Visibility = Visibility.Visible;
                        SetWaitingUi(false);
                    }
                }
                catch (Exception error)
                {
                    _signInUrl = null;
                    var msg = error is Google.GoogleWrongAccountException or Google.GoogleDriveApiDisabledException
                        ? error.Message
                        : Loc.F("ログインできませんでした：{0}", error.Message);
                    if (!dialogClosed)
                    {
                        errorText.Text = msg;
                        errorText.Visibility = Visibility.Visible;
                        SetWaitingUi(false);
                    }
                }
            }

            startButton.Click += (_, _) =>
            {
                startedOnce = true;
                if (_authFlow == AuthFlowStage.SignInRetryable && _signInUrl is { Length: > 0 } waitingUrl)
                {
                    _authFlow = AuthFlowStage.SigningIn;
                    errorText.Visibility = Visibility.Collapsed;
                    SetWaitingUi(true);
                    TrayApplication.SetSandboxOAuthActive(true);
                    TryOpenBrowser(waitingUrl);
                    return;
                }
                if (pendingSignInTask is { IsCompleted: false }) return;
                errorText.Visibility = Visibility.Collapsed;
                SetWaitingUi(true);
                pendingSignInTask = RunBrowserSignInAsync();
            };

            dialog.Closed += (_, _) =>
            {
                dialogClosed = true;
                copyResetTimer?.Stop();
                if (!signedIn)
                {
                    TrayApplication.SetSandboxOAuthActive(false);
                    cancel.Cancel();
                }
            };

            _activeSignInDialog = dialog;
            Dialogs.Show(dialog);
            if (pendingSignInTask is not null)
            {
                try { await pendingSignInTask; }
                catch (OperationCanceledException error) when (Cancellation.IsRequested(error, cancel.Token) || Cancellation.IsTimeout(error, cancel.Token)) { }
            }
        }
        finally
        {
            if (!signedIn) TrayApplication.ReleaseSandboxOAuthActive();
            else TrayApplication.ScheduleSandboxOAuthExpiry();
            _activeSignInDialog = null;
            if (IsSigningIn) _authFlow = AuthFlowStage.Idle;
            // (a staged JSON key whose sign-in did not work goes: the key registered and every account stay as they were, E-5)
            if (request.UsePendingClient && !signedIn) Google.GoogleAuth.DiscardPendingClient();
        }
        Page? reopenPopup = null;
        try
        {
            ApplySettings();
            if (returnTo is { } back && _page == Page.Account)
            {
                if (back is Page.AddVault or Page.CreateVault)
                {
                    reopenPopup = back;
                    ShowPage(Page.Vaults);
                }
                else
                {
                    ShowPage(back);
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException) { Console.Error.WriteLine($"After the sign-in: {Windows.AppLog.Describe(error)}"); }
        if (signedIn && signedInEmail is not null)
        {
            if (!IsVisible)
            {
                var prev = ShowActivated;
                ShowActivated = false;
                try
                {
                    Show();
                    if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
                }
                finally { ShowActivated = prev; }
            }
            if (!IsSetupWizardOpen && showCompletionDialog && reopenPopup is null)
                Dialogs.Message(DialogOwner, Loc.T("ログイン完了"), Loc.F("{0} で Google ドライブに接続しました。", signedInEmail), buttonText: Loc.T("OK"));
            if (reopenPopup == Page.AddVault) OpenAddVaultDialog();
            else if (reopenPopup == Page.CreateVault) OpenCreateVaultDialog();
        }
        return signedIn;
    }

    /// <summary>
    /// An account was signed in (here, or by another process): its vaults no longer wait for it (those with automatic
    /// unlocking open by themselves again, P1-6), and the vaults of earlier versions are looked for in its Drive.
    /// </summary>
    internal void AccountSignedIn(Google.GoogleAccountKey key)
    {
        if (Google.GoogleAccounts.Current.Find(key) is not { IsActive: true } session) return;
        NativeUnlock.ReleaseAccountHold(VaultAccounts.Of(session, AppSettings.Load().Vaults));
        _ = ProbeLegacyVaultsAsync();
    }

    /// <summary>Accounts whose Drive quota has been probed during the current opening of "アカウント" (A-P2-3).</summary>
    private readonly HashSet<Google.GoogleAccountKey> _accountSpaceAsked = [];

    /// <summary>Every account's space is asked again (after a sign-in or a reload).</summary>
    private static void ForgetGoogleSpace() => DriveSpace.ForgetAll();

    /// <summary>
    /// Another process signed in or out (a command's "reload", such as the "sign-in" of an AI agent's setup): what was
    /// remembered of the accounts goes (their space, the vaults found in a Drive), as after a sign-in here (post-fix S-3).
    /// </summary>
    internal void GoogleSignInReloaded()
    {
        _accountSpaceAsked.Clear();
        ForgetGoogleSpace();
        ForgetDriveVaults();
    }

    /// <summary>
    /// One account's space as a meter, as OneDrive's account page shows it: used of the whole, and what is free (each
    /// account its own, asked on its own: 案A). <paramref name="compact"/>: one line and a thinner bar.
    /// </summary>
    private UIElement StorageMeter(Google.GoogleAccountSession account, bool compact = false)
    {
        var panel = new StackPanel { Margin = new Thickness(compact ? 34 : 0, compact ? 8 : 10, 0, 0), MaxWidth = 520, HorizontalAlignment = HorizontalAlignment.Left };
        System.Windows.Automation.AutomationProperties.SetAutomationId(panel, "AccountStorage");
        if (DriveSpace.Last(account.Key) is not { } space)
        {
            var error = DriveSpace.Error(account.Key);
            var ask = _accountSpaceAsked.Add(account.Key);
            panel.Children.Add(error is not null && !ask ? Caption(Loc.F("空き容量を確認できませんでした：{0}", error)) : Working(Loc.T("空き容量を確認しています…"), 12));
            if (ask) _ = LoadGoogleSpaceAsync(account);
            return panel;
        }
        var (limit, usage) = space;
        var line = new DockPanel();
        var used = new TextBlock { Text = limit is > 0 ? Loc.F("{0} / {1} 使用", DriveSpace.Size(usage), DriveSpace.Size(limit.Value)) : Loc.F("{0} 使用", DriveSpace.Size(usage)), FontSize = 12 };
        var free = new TextBlock { Text = limit is > 0 ? Loc.F("空き {0}", DriveSpace.Size(Math.Max(0, limit.Value - usage))) : Loc.T("上限なし"), FontSize = 12, Opacity = 0.75 };
        DockPanel.SetDock(free, Dock.Right);
        line.Children.Add(free);
        line.Children.Add(used);
        panel.Children.Add(line);
        var fraction = DriveSpace.Used(limit, usage);
        var bar = new ProgressBar { Height = compact ? 4 : 6, Maximum = 1, Value = fraction, Margin = new Thickness(0, compact ? 4 : 6, 0, compact ? 0 : 4), MinWidth = 320 };
        if (fraction >= 0.9) bar.Foreground = Brushes.IndianRed;
        panel.Children.Add(bar);
        if (compact) panel.ToolTip = Loc.T("Google アカウントの容量です（Gmail・Google フォトと共有）。");
        else panel.Children.Add(Caption(Loc.T("Google アカウントの容量です（Gmail・Google フォトと共有）。")));
        return panel;
    }

    /// <summary>Asks one account's space (coalesced inside DriveSpace.GetAsync), then "アカウント" follows.</summary>
    private async Task LoadGoogleSpaceAsync(Google.GoogleAccountSession account)
    {
        try { await DriveSpace.GetAsync(account); }
        catch (Exception error) { Console.Error.WriteLine($"The space of a Google account could not be read: {Windows.AppLog.Describe(error)}"); }
        _ = Dispatcher.BeginInvoke(() => { if (_page is Page.Account) RefreshInBackground(); });
    }

    // ---------------------------------------------------------------- adding a vault

    /// <summary>Width of the modal popup window for "既存の保管庫を取り込み".</summary>
    internal const double AddVaultDialogWidth = 640;

    /// <summary>Width of the modal popup window for "Google ドライブ内の保管庫".</summary>
    internal const double DriveVaultsDialogWidth = 560;

    /// <summary>Width of the modal popup window for "新しい保管庫を作成".</summary>
    internal const double CreateVaultDialogWidth = 640;

    /// <summary>Width of the modal popup window for "Cryptomator や別のPCで作った保管庫を使うときの注意".</summary>
    internal const double ImportHelpDialogWidth = 520;

    private Window? _addVaultWindow;
    private Action? _refillAddVault;
    private Window? _driveVaultsWindow;
    private Action? _refillDriveVaults;
    private Window? _createVaultWindow;
    private Action? _refillCreateVault;

    /// <summary>For STA tests: overrides OS <see cref="Microsoft.Win32.OpenFolderDialog"/> in local vault migration.</summary>
    [ThreadStatic] internal static Func<string?>? PickLocalVaultFolderForTesting;

    /// <summary>For STA tests: overrides Google Drive folder source in Create Vault's folder picker child popup.</summary>
    [ThreadStatic] internal static Func<Google.GoogleAccountSession, Dialogs.DriveFolderSource>? DriveFolderSourceForTesting;

    /// <summary>
    /// Signed-out login gate for "既存の保管庫を取り込み" and "保管庫を新規作成": confirms sign-in with a compact
    /// modal popup, runs OAuth (or the setup wizard when no JSON key is registered), and opens the requested 640 DIP
    /// modal popup once a Google account is signed in.
    /// </summary>
    private async Task PromptSignInBeforeVaultDialogAsync(bool forCreate)
    {
        if (IsSigningIn || IsSetupWizardOpen) return;
        if (Dialogs.ShowForTesting is null && !IsVisible) return;

        var hasClient = Google.GoogleAuth.HasClient;
        var title = Loc.T("Google アカウントへのログインが必要です");
        var message = forCreate
            ? (hasClient
                ? Loc.T("新しい保管庫を作成するには、保存先の Google アカウントにログインしてください。\nログインが完了すると、続けて保管庫の作成画面が開きます。")
                : Loc.T("新しい保管庫を作成するには、Google ドライブの接続設定とログインが必要です。\n接続とログインが完了すると、続けて保管庫の作成画面が開きます。"))
            : (hasClient
                ? Loc.T("既存の保管庫を取り込むには、Google アカウントにログインしてください。\nログインが完了すると、続けて保管庫の取り込み画面が開きます。")
                : Loc.T("既存の保管庫を取り込むには、Google ドライブの接続設定とログインが必要です。\n接続とログインが完了すると、続けて保管庫の取り込み画面が開きます。"));
        var action = hasClient ? Loc.T("Google にログイン") : Loc.T("接続設定とログインへ進む…");

        if (!Dialogs.Confirm(DialogOwner ?? this, title, message, action,
                cancelText: Dialogs.Stop, width: 480, actionGlyph: "\uE77B", cancelAtLeft: true))
            return;

        if (hasClient)
        {
            var signedIn = await SignInToGoogleAsync(new Google.GoogleSignInRequest(), showCompletionDialog: false);
            if (!signedIn || !StoreLicense.IsLicensed || Google.GoogleAccounts.Current.ActiveSessions.Count == 0) return;
        }
        else
        {
            ShowGoogleSetupWizardDialog();
            if (!StoreLicense.IsLicensed || Google.GoogleAccounts.Current.ActiveSessions.Count == 0) return;
        }

        if (forCreate)
        {
            NewCreateForm();
            OpenCreateVaultDialog();
        }
        else
        {
            OpenAddVaultDialog();
        }
    }

    /// <summary>Opens "既存の保管庫を取り込み" as a 640 DIP modal popup over <see cref="CryptDriveWindow"/>.</summary>
    private void OpenAddVaultDialog()
    {
        if (!StoreLicense.IsLicensed) { PromptLicenseUpgradeDialog(); return; }
        if (Google.GoogleAccounts.Current.ActiveSessions.Count == 0)
        {
            _ = PromptSignInBeforeVaultDialogAsync(forCreate: false);
            return;
        }
        if (_addVaultWindow is { } open)
        {
            _refillAddVault?.Invoke();
            open.Activate();
            return;
        }
        var window = BuildAddVaultWindow();
        if (Dialogs.ShowForTesting is { } show) show(window);
        else if ((DialogOwner ?? this) is { IsVisible: true }) window.ShowDialog();
        else window.Close();
    }

    /// <summary>
    /// Builds the 640 DIP parent modal popup window for "既存の保管庫を取り込み" (not shown yet).
    /// Stays steady in the background while child popups ("Google ドライブ内の保管庫", unlock prompts,
    /// local vault upload confirmation, and import help) open centered over it.
    /// </summary>
    internal Window BuildAddVaultWindow()
    {
        var window = Dialogs.Create(DialogOwner ?? this, Loc.T("既存の保管庫を取り込み"), AddVaultDialogWidth);
        var closeBtn = Dialogs.Action(Loc.T("閉じる"), accent: false, resourceHost: window);
        AccentWhenReady(closeBtn, false);
        closeBtn.Margin = new Thickness(0);
        closeBtn.IsCancel = true;
        closeBtn.IsDefault = false;
        System.Windows.Automation.AutomationProperties.SetAutomationId(closeBtn, "AddVaultClose");
        closeBtn.Click += (_, _) => window.Close();

        var body = Dialogs.Content(window, Dialogs.Footer(aside: closeBtn));
        body.Margin = new Thickness(24, 4, 24, 14);

        var heading = Dialogs.Heading(Loc.T("既存の保管庫を取り込み"));
        heading.Margin = new Thickness(0, 0, 0, 6);
        body.Children.Add(heading);
        body.Children.Add(new TextBlock
        {
            Text = Loc.T("別のPCや Cryptomator で作成した保管庫を取り込みます。"),
            TextWrapping = TextWrapping.Wrap,
            Opacity = 0.78,
            FontSize = 12.5,
            Margin = new Thickness(0, 0, 0, 12)
        });

        var inner = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = inner,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(220, ModernChrome.WorkAreaOf(window).Height - 240),
            Padding = new Thickness(0)
        };
        var scrollBarShown = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, typeof(ScrollViewer));
        EventHandler followScrollBar = (_, _) => inner.Margin = VaultSettingsInnerMargin(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible);
        scrollBarShown.AddValueChanged(scroll, followScrollBar);
        window.Closed += (_, _) => scrollBarShown.RemoveValueChanged(scroll, followScrollBar);
        inner.Margin = VaultSettingsInnerMargin(false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "AddVaultScroll");
        body.Children.Add(scroll);

        void Refill()
        {
            inner.Children.Clear();
            AppendImportVaultCards(inner, ChosenAccount(), withAccount: true);
            inner.Children.Add(ImportHelpBar());
        }

        Refill();
        _addVaultWindow = window;
        _refillAddVault = Refill;
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_addVaultWindow, window)) return;
            _addVaultWindow = null;
            _refillAddVault = null;
        };
        return window;
    }

    /// <summary>Opens "Google ドライブ内の保管庫" over <see cref="_addVaultWindow"/> and immediately runs a fresh search.</summary>
    private void BeginDriveVaultsSearch(Google.GoogleAccountSession account)
    {
        if (!StoreLicense.IsLicensed) { Show(Page.Vaults); return; }
        OpenDriveVaultsDialog(account, startSearch: true);
    }

    /// <summary>Opens the 560 DIP child modal popup "Google ドライブ内の保管庫" over <see cref="_addVaultWindow"/>.</summary>
    private void OpenDriveVaultsDialog(Google.GoogleAccountSession account, bool startSearch = true)
    {
        if (_driveVaultsWindow is { } open)
        {
            if (startSearch) SearchDriveVaults(account);
            _refillDriveVaults?.Invoke();
            open.Activate();
            return;
        }
        var window = BuildDriveVaultsWindow(account, startSearch);
        if (Dialogs.ShowForTesting is { } show) show(window);
        else if ((_addVaultWindow ?? DialogOwner ?? this) is { IsVisible: true }) window.ShowDialog();
        else window.Close();
    }

    /// <summary>
    /// Builds the 560 DIP child modal popup "Google ドライブ内の保管庫" (not shown yet).
    /// All found candidates are selected by default on each fresh search; manual selections are preserved if the
    /// user cancels on the first unlock prompt.
    /// </summary>
    internal Window BuildDriveVaultsWindow(Google.GoogleAccountSession account, bool startSearch = true)
    {
        var window = Dialogs.Create(_addVaultWindow ?? DialogOwner ?? this, Loc.T("Google ドライブ内の保管庫"), DriveVaultsDialogWidth);

        var cancelBtn = Dialogs.Action(Dialogs.Stop, resourceHost: window);
        cancelBtn.Margin = new Thickness(0);
        cancelBtn.IsCancel = true;
        System.Windows.Automation.AutomationProperties.SetAutomationId(cancelBtn, "DriveVaultsCancelButton");

        var rescanBtn = Dialogs.Action(Loc.T("再読み込み"), glyph: "\uE72C", resourceHost: window);
        rescanBtn.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(rescanBtn, "RescanDriveVaultsButton");

        var importBtn = Dialogs.Action(Loc.T("取り込む"), accent: true, resourceHost: window);
        importBtn.Margin = new Thickness(8, 0, 0, 0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(importBtn, "ImportSelectedDriveVaultsButton");

        var body = Dialogs.Content(window, Dialogs.Footer(aside: cancelBtn, rescanBtn, importBtn));
        body.Margin = new Thickness(24, 4, 24, 14);

        var heading = Dialogs.Heading(Loc.T("Google ドライブ内の保管庫"));
        heading.Margin = new Thickness(0, 0, 0, 4);
        body.Children.Add(heading);

        var accountRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        var cloudIcon = new TextBlock
        {
            Text = "\uE753", FontFamily = IconFont, FontSize = 14, Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        cloudIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
        accountRow.Children.Add(cloudIcon);
        accountRow.Children.Add(new TextBlock
        {
            Text = GoogleDriveWithEmail(account.Email), FontSize = 12.5, Opacity = 0.8,
            VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
        });
        body.Children.Add(accountRow);

        var selectAllCheck = new CheckBox
        {
            IsThreeState = true,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 12, 0)
        };
        System.Windows.Automation.AutomationProperties.SetName(selectAllCheck, Loc.T("すべて選択"));
        System.Windows.Automation.AutomationProperties.SetAutomationId(selectAllCheck, "SelectAllDriveVaultsCheckBox");
        var selectAllLabel = new TextBlock
        {
            Text = Loc.T("すべて選択"),
            FontSize = 13,
            VerticalAlignment = VerticalAlignment.Center
        };
        var selectedCountText = new TextBlock
        {
            FontSize = 12,
            Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(selectedCountText, "SelectedDriveVaultsCount");

        var selectAllRow = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(selectAllCheck, Dock.Left);
        selectAllRow.Children.Add(selectAllCheck);
        DockPanel.SetDock(selectAllLabel, Dock.Left);
        selectAllRow.Children.Add(selectAllLabel);
        selectAllRow.Children.Add(selectedCountText);

        var selectAllBar = new Border
        {
            Child = selectAllRow,
            Padding = new Thickness(14, 6, 14, 6),
            Margin = new Thickness(0, 0, 0, 6),
            CornerRadius = new CornerRadius(6),
            Background = Brushes.Transparent,
            Visibility = Visibility.Collapsed
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(selectAllBar, "SelectAllDriveVaultsBar");

        var inner = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = inner,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0)
        };
        var scrollBarShown = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, typeof(ScrollViewer));
        EventHandler followScrollBar = (_, _) => inner.Margin = VaultSettingsInnerMargin(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible);
        scrollBarShown.AddValueChanged(scroll, followScrollBar);
        window.Closed += (_, _) => scrollBarShown.RemoveValueChanged(scroll, followScrollBar);
        inner.Margin = VaultSettingsInnerMargin(false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "DriveVaultsScroll");

        var resultsHost = new Grid
        {
            Height = Math.Min(260, Math.Max(180, ModernChrome.WorkAreaOf(window).Height - 280))
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(resultsHost, "DriveVaultsBodyHost");
        resultsHost.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        resultsHost.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        Grid.SetRow(selectAllBar, 0);
        Grid.SetRow(scroll, 1);
        resultsHost.Children.Add(selectAllBar);
        resultsHost.Children.Add(scroll);
        body.Children.Add(resultsHost);

        var selectedDriveVaults = new HashSet<string>(StringComparer.Ordinal);
        List<Google.DriveVault> currentCandidates = [];
        List<(Google.DriveVault Vault, CheckBox Check)> candidateChecks = [];
        var initializedSearch = -1;
        var syncingSelection = false;

        void UpdateButtons(bool searching)
        {
            var selectedCount = currentCandidates.Count(vault => selectedDriveVaults.Contains(vault.Location));
            ConfigureEnabled(cancelBtn, !IsImportingVault, null);
            ConfigureEnabled(rescanBtn, !searching && !IsImportingVault, null);
            var canImport = !searching && !IsImportingVault && selectedCount > 0;
            ConfigureEnabled(importBtn, canImport, searching ? null : Loc.T("取り込む保管庫にチェックを入れてください"));
            AccentWhenReady(importBtn, canImport);
            importBtn.IsDefault = canImport;
        }

        void SyncSelectionUi(bool searching)
        {
            syncingSelection = true;
            try
            {
                var total = currentCandidates.Count;
                var selectedCount = currentCandidates.Count(vault => selectedDriveVaults.Contains(vault.Location));
                selectAllBar.Visibility = !searching && total > 0 ? Visibility.Visible : Visibility.Collapsed;
                if (total > 0)
                {
                    selectAllCheck.IsChecked = selectedCount == 0 ? false : selectedCount == total ? true : null;
                    selectedCountText.Text = Loc.F("{0} / {1} 件選択中", selectedCount, total);
                }
                UpdateButtons(searching);
            }
            finally
            {
                syncingSelection = false;
            }
        }

        void ApplySelectAll(bool selectAll)
        {
            if (currentCandidates.Count == 0) return;
            syncingSelection = true;
            try
            {
                selectedDriveVaults.Clear();
                if (selectAll)
                {
                    foreach (var c in currentCandidates) selectedDriveVaults.Add(c.Location);
                }
                foreach (var (_, box) in candidateChecks)
                    box.IsChecked = selectAll;
            }
            finally
            {
                syncingSelection = false;
            }
            SyncSelectionUi(searching: false);
        }

        void ToggleSelectAll()
        {
            var currentSelectedCount = currentCandidates.Count(vault => selectedDriveVaults.Contains(vault.Location));
            ApplySelectAll(currentSelectedCount < currentCandidates.Count);
        }

        selectAllCheck.Click += (_, _) =>
        {
            if (syncingSelection) return;
            ToggleSelectAll();
        };
        Clickable(selectAllBar, ToggleSelectAll);

        void Refill()
        {
            inner.Children.Clear();
            candidateChecks.Clear();
            var mine = _driveVaultsAccount == account.Key;
            var searching = IsSearchingDriveVaults && mine;
            if (!mine || searching)
            {
                selectedDriveVaults.Clear();
                currentCandidates = [];
            }
            if (searching)
            {
                inner.Children.Add(Card(Working(Loc.T("Google ドライブの保管庫を探しています…"), 14, 13), bottom: 0));
                SyncSelectionUi(searching: true);
                return;
            }
            if (mine && _driveVaultsStatus.Length > 0)
            {
                selectedDriveVaults.Clear();
                currentCandidates = [];
                inner.Children.Add(Card(new TextBlock
                {
                    Text = _driveVaultsStatus,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = Brushes.IndianRed
                }, bottom: 0));
                SyncSelectionUi(searching: false);
                return;
            }
            var added = AppSettings.Load().Vaults.Select(vault => Vault.VaultStorage.RootKey(vault.EncryptedFolder)).ToHashSet(StringComparer.Ordinal);
            var candidates = mine && _driveVaults is not null
                ? _driveVaults.Where(vault => !added.Contains(Vault.VaultStorage.RootKey(vault.Location))).ToList()
                : [];
            currentCandidates = candidates;
            if (mine && initializedSearch != _driveVaultsSearch)
            {
                selectedDriveVaults.Clear();
                foreach (var v in candidates) selectedDriveVaults.Add(v.Location);
                initializedSearch = _driveVaultsSearch;
            }
            else
            {
                selectedDriveVaults.IntersectWith(candidates.Select(vault => vault.Location));
            }
            if (candidates.Count == 0)
            {
                inner.Children.Add(Card(new TextBlock
                {
                    Text = Loc.T("取り込める保管庫は見つかりませんでした（一覧に登録済みのものは除きます）。"),
                    TextWrapping = TextWrapping.Wrap,
                    Opacity = 0.8
                }, bottom: 0));
                SyncSelectionUi(searching: false);
                return;
            }
            foreach (var vault in candidates)
            {
                var row = new DockPanel();
                var check = new CheckBox
                {
                    IsChecked = selectedDriveVaults.Contains(vault.Location),
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                System.Windows.Automation.AutomationProperties.SetName(check, vault.Name);
                check.Checked += (_, _) =>
                {
                    if (syncingSelection) return;
                    selectedDriveVaults.Add(vault.Location);
                    SyncSelectionUi(searching: false);
                };
                check.Unchecked += (_, _) =>
                {
                    if (syncingSelection) return;
                    selectedDriveVaults.Remove(vault.Location);
                    SyncSelectionUi(searching: false);
                };
                candidateChecks.Add((vault, check));
                DockPanel.SetDock(check, Dock.Left);
                row.Children.Add(check);

                var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                text.Children.Add(new TextBlock { Text = vault.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(Caption(vault.DrivePath));
                row.Children.Add(text);

                var card = Card(row, bottom: 6);
                card.Padding = new Thickness(14, 10, 14, 10);
                Clickable(card, () => check.IsChecked = check.IsChecked != true);
                inner.Children.Add(card);
            }
            SyncSelectionUi(searching: false);
        }

        cancelBtn.Click += (_, _) => window.Close();
        rescanBtn.Click += (_, _) =>
        {
            if (!StoreLicense.IsLicensed) { window.Close(); Show(Page.Vaults); return; }
            SearchDriveVaults(account);
        };
        importBtn.Click += (_, _) =>
        {
            if (!StoreLicense.IsLicensed) { window.Close(); Show(Page.Vaults); return; }
            var chosen = currentCandidates.Where(vault => selectedDriveVaults.Contains(vault.Location)).ToList();
            if (chosen.Count == 0) return;
            ImportSelectedDriveVaults(chosen);
        };

        _driveVaultsWindow = window;
        _refillDriveVaults = Refill;
        window.Closing += (_, e) => { if (IsImportingVault) e.Cancel = true; };
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_driveVaultsWindow, window)) return;
            if (IsSearchingDriveVaults)
            {
                _driveVaultsSearch++;
                _driveVaultsStage = DriveVaultsStage.Idle;
            }
            _driveVaultsWindow = null;
            _refillDriveVaults = null;
        };

        if (startSearch) SearchDriveVaults(account);
        else Refill();
        return window;
    }

    private async void ImportSelectedDriveVaults(IReadOnlyList<Google.DriveVault> vaults)
    {
        if (IsImportingVault || vaults.Count == 0) return;
        var inUse = vaults.Select(v => v.Account).Where(k => k.HasValue).Select(k => k!.Value).Distinct().ToList();
        if (inUse.Any(key => Google.GoogleAccounts.Current.Find(key) is { } account && IsRemoving(account))) return;
        _driveVaultsStage = DriveVaultsStage.Importing;
        foreach (var key in inUse) _accountsInUse.Add(key);
        _refillDriveVaults?.Invoke();
        try { await ImportDriveVaultsAsync(vaults); }
        catch (Exception error) { TellUnexpected(error); }
        finally
        {
            if (_driveVaultsStage == DriveVaultsStage.Importing) _driveVaultsStage = DriveVaultsStage.Idle;
            foreach (var key in inUse) _accountsInUse.Remove(key);
            _refillDriveVaults?.Invoke();
        }
    }

    internal Task ImportDriveVaultsAsync(IReadOnlyList<Google.DriveVault> vaults)
    {
        var importedList = new List<(NativeUnlock.ImportedVault Result, bool UnlockedByRecovery)>();
        for (var i = 0; i < vaults.Count; i++)
        {
            var vault = vaults[i];
            // 1:1 Drive folder name = CryptDrive display name (validate & persist exact vault.Name; SafeFolderName sanitizes SyncFolder).
            if (VaultCatalog.NameProblem(vault.Name) is { } nameProblem)
            {
                Dialogs.Message(DialogOwner, Loc.T("取り込めませんでした"), nameProblem);
                continue;
            }
            if (vault.Account is not { } key || Google.GoogleAccounts.Current.Find(key) is not { IsActive: true } account
                || IsRemoving(account) || vault.AccountSub is { Length: > 0 } sub && account.Identity.Sub != sub)
            {
                Dialogs.Message(DialogOwner, Loc.T("Google にログインしていません"), Loc.T("「アカウント」で Google にログインしてから、もう一度お試しください。"));
                break;
            }
            var provisional = NewProfile(vault.Name, vault.Location, vault.DrivePath, account.Email, account.Identity.Sub);
            var windowTitle = $"CryptDrive - {provisional.Name}";
            NativeUnlock.ImportedVault? imported = null;
            var withRecovery = false;
            var promptText = vaults.Count > 1
                ? Loc.F("（{0} / {1} 件目）この保管庫のパスワードを入力してください。解錠に成功すると一覧に追加されます（Google ドライブ上のファイルは変更しません）。", i + 1, vaults.Count)
                : Loc.T("この保管庫のパスワードを入力してください。解錠に成功すると、そのまま一覧に追加されます（Google ドライブ上のファイルは変更しません）。");

            var enteredPassword = Dialogs.AskSecretWithOption(DialogOwner, Loc.F("「{0}」を取り込んで解錠", provisional.Name),
                promptText,
                Loc.T("パスワード"), Loc.T("取り込んで解錠"), VaultUnlocking.AutoUnlockOption, optionDefault: true,
                optionCaption: VaultUnlocking.AutoUnlockCaption,
                verify: (typed, remember) => VaultUnlocking.Attempt(() =>
                    imported = NativeUnlock.ImportAndUnlock(provisional, account, typed, isRecoveryKey: false, remember, AddNewProfile),
                    Loc.T("パスワードが違います。")),
                verifying: Loc.T("解錠中…"), windowTitle: windowTitle,
                alternative: (VaultUnlocking.ForgotPassword, () => withRecovery = true));

            var unlockedByRecovery = false;
            if (enteredPassword is null && withRecovery)
            {
                var enteredRecovery = Dialogs.AskSecretWithOption(DialogOwner, Loc.T("回復キーで解錠"),
                    VaultUnlocking.RecoveryKeyHelp,
                    VaultUnlocking.RecoveryKeyLabel, Loc.T("取り込んで解錠"), VaultUnlocking.AutoUnlockOption, optionDefault: true, hidden: false,
                    optionCaption: VaultUnlocking.AutoUnlockCaption,
                    verify: (typed, remember) =>
                    {
                        byte[]? decoded = null;
                        try { decoded = RecoveryKey.Decode(typed); }
                        catch (System.Security.Cryptography.CryptographicException error) { return Task.FromResult<string?>(error.Message); }
                        catch (Exception error) when (error is FormatException or ArgumentException) { return Task.FromResult<string?>(Loc.T("この保管庫の回復キーではありません。")); }
                        finally { if (decoded is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(decoded); }
                        return VaultUnlocking.Attempt(() =>
                            imported = NativeUnlock.ImportAndUnlock(provisional, account, typed, isRecoveryKey: true, remember, AddNewProfile),
                            Loc.T("この保管庫の回復キーではありません。"));
                    },
                    verifying: Loc.T("解錠中…"), windowTitle: windowTitle);
                if (enteredRecovery is not null) unlockedByRecovery = true;
            }

            if (imported is null) break;
            importedList.Add((imported, unlockedByRecovery));
        }

        if (importedList.Count == 0) return Task.CompletedTask;

        if (_driveVaultsStage == DriveVaultsStage.Importing) _driveVaultsStage = DriveVaultsStage.Idle;
        _driveVaultsWindow?.Close();
        _addVaultWindow?.Close();
        _settings = AppSettings.Load();
        ShowVaultsAfter(null);
        foreach (var (item, _) in importedList)
            if (NativeUnlock.HasKeyInMemory(item.Profile)) AnimateUnlocked(item.Profile.Id);

        var doneMessage = importedList.Count == 1
            ? (NativeUnlock.HasKeyInMemory(importedList[0].Result.Profile)
                ? Loc.F("保管庫「{0}」を追加して解錠しました。すぐに使えます。", importedList[0].Result.Profile.Name)
                : Loc.F("保管庫「{0}」を追加しました。「解錠する」を押して開いてください。", importedList[0].Result.Profile.Name))
            : (importedList.All(x => NativeUnlock.HasKeyInMemory(x.Result.Profile))
                ? Loc.F("{0} 個の保管庫を追加して解錠しました。すぐに使えます。", importedList.Count)
                : Loc.F("{0} 個の保管庫を追加しました。ロック中の保管庫は「解錠する」を押して開いてください。", importedList.Count));
        Dialogs.Message(DialogOwner, Loc.T("保管庫を追加しました"), doneMessage, buttonText: Loc.T("OK"));
        foreach (var (item, _) in importedList)
            if (item.CredentialError is { } credentialError)
                Dialogs.Message(DialogOwner, Loc.T("自動解錠を保存できませんでした"), credentialError);
        foreach (var (item, unlockedByRecovery) in importedList)
            if (unlockedByRecovery && NativeUnlock.HasKeyInMemory(item.Profile))
                VaultUnlocking.OfferNewPassword(item.Profile, DialogOwner);
        return Task.CompletedTask;
    }

    /// <summary>Moves a vault on this PC to Google Drive as it is (still encrypted), and adds it once it is there.</summary>
    private void MoveLocalVault(Google.GoogleAccountSession? chosen)
    {
        if (!StoreLicense.IsLicensed) { Show(Page.Vaults); return; }
        // (the account chosen when the move is asked for, kept to its end: E-9)
        if ((chosen ?? ChosenAccount()) is not { IsActive: true } account)
        {
            Dialogs.Message(DialogOwner, Loc.T("Google にログインしていません"), Loc.T("「アカウント」で Google にログインしてから、もう一度お試しください。"));
            return;
        }
        string? pickedFolder;
        if (PickLocalVaultFolderForTesting is { } testPicker)
        {
            pickedFolder = testPicker();
        }
        else
        {
            var dialog = new Microsoft.Win32.OpenFolderDialog
            {
                Title = Loc.T("Google ドライブへ移す保管庫のフォルダーを選択（vault.cryptomator があるフォルダー）")
            };
            var owner = _addVaultWindow ?? DialogOwner ?? this;
            pickedFolder = (owner is { IsVisible: true } ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true ? dialog.FolderName : null;
        }
        if (string.IsNullOrWhiteSpace(pickedFolder)) return;
        var folder = Normalize(pickedFolder);
        if (!TransferQueue.IsVaultFolder(folder))
        {
            Dialogs.Message(DialogOwner, Loc.T("保管庫ではありません"), Loc.T("このフォルダーには Cryptomator の保管庫（vault.cryptomator）が見つかりません。保管庫のフォルダーそのものを選んでください。"));
            return;
        }
        string vaultConfig;
        try { vaultConfig = File.ReadAllText(Path.Combine(folder, Crypto.VaultKeys.VaultConfigFile)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Dialogs.Message(DialogOwner, Loc.T("この保管庫は移せません"), error.Message);
            return;
        }
        if (!Crypto.CryptomatorVaultCreator.IsSupportedVaultConfig(vaultConfig))
        {
            Dialogs.Message(DialogOwner, Loc.T("この保管庫は移せません"), Loc.T("この保管庫の形式は CryptDrive で開けません（Cryptomator 1.7 以降の Vault Format 8 / SIV_GCM に対応しています）。"));
            return;
        }
        var name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)).Trim();
        if (VaultCatalog.NameProblem(name) is { } problem)
        {
            Dialogs.Message(DialogOwner, Loc.T("使えない名前です"), problem);
            return;
        }
        if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.EndsWith('.'))
        {
            Dialogs.Message(DialogOwner, Loc.T("使えない名前です"), Loc.T("フォルダー名に \\ / : * ? \" < > | は使えません。"));
            return;
        }
        MoveLocalVaultToDrive(folder, name, account);
    }

    private readonly SemaphoreSlim _movingLocalVaultGate = new(1, 1);

    private async void MoveLocalVaultToDrive(string folder, string name, Google.GoogleAccountSession account)
    {
        if (!_movingLocalVaultGate.Wait(0)) return;
        try { await MoveLocalVaultToDriveAsync(folder, name, account); }
        catch (Exception error) { TellUnexpected(error); }
        finally { _movingLocalVaultGate.Release(); }
    }

    internal async Task MoveLocalVaultToDriveAsync(string folder, string name, Google.GoogleAccountSession account)
    {
        if (IsRemoving(account) || !_accountsInUse.Add(account.Key)) return;
        try { await MoveLocalVaultToDriveCoreAsync(folder, name, account); }
        finally { _accountsInUse.Remove(account.Key); }
    }

    private async Task MoveLocalVaultToDriveCoreAsync(string folder, string name, Google.GoogleAccountSession account)
    {
        Google.DriveVault? existing;
        try { existing = await Google.GoogleDriveVaults.FindFolderAsync(account, name, CancellationToken.None); }
        catch (Exception error) { Dialogs.Message(DialogOwner, Loc.T("Google ドライブに接続できません"), error.Message); return; }
        var target = $"/My Drive/{VaultCatalog.CloudFolderName}/{name}";
        if (existing is not null && !Dialogs.Confirm(DialogOwner, Loc.T("同じ名前のフォルダーがあります"),
                Loc.F("Google ドライブの「{0}」内に「{1}」がすでに存在します。前回の移行の続きなら「続きから送る」を選んでください（送信済みのファイルはスキップされます）。別名で保存する場合は「やめる」を押してください。", VaultCatalog.CloudFolderName, name),
                Loc.T("続きから送る"), cancelText: Dialogs.Stop))
            return;
        long bytes;
        int files;
        try
        {
            // (what is moved, as it is moved: the vault's own files, never what a link inside its folder leads to)
            (bytes, files) = await Task.Run(() =>
            {
                var (all, _) = TransferQueue.VaultFilesOf(folder);
                return (all.Sum(file => new FileInfo(file).Length), all.Count);
            });
        }
        catch (Exception error)
        {
            Dialogs.Message(DialogOwner, Loc.T("この保管庫は移せません"), error.Message);
            return;
        }
        var message = Loc.T("暗号化されたまま Google ドライブへアップロードし、完了後に一覧へ追加します。\n途中で中断しても、もう一度実行すると続きから再開できます。");
        if (!Dialogs.Confirm(DialogOwner, Loc.T("保管庫を Google ドライブへアップロード"), message,
                Loc.T("アップロードを開始"), cancelText: Dialogs.Stop,
                visual: BuildLocalVaultUploadSummary(name, bytes, files, folder, account.Email, target),
                width: 520, actionGlyph: "\uE898"))
            return;
        var original = folder;
        void Arrived(Google.DriveVault vault) => OnLocalVaultUploaded(name, original, account, vault);
        _queue.CopyVaultToDrive(folder, name, account, Arrived);
        _addVaultWindow?.Close();
        if (_page != Page.Vaults) ShowPage(Page.Vaults);
        UpdateActivity();
    }

    /// <summary>Registers a local PC vault once its encrypted upload to Google Drive finishes.</summary>
    private void OnLocalVaultUploaded(string name, string originalFolder, Google.GoogleAccountSession account, Google.DriveVault vault)
    {
        var profile = NewProfile(name, vault.Location, vault.DrivePath, account.Email, account.Identity.Sub);
        try
        {
            _settings = AppSettings.Update(current =>
                current.Vaults.Any(item => Vault.VaultStorage.SameRoot(item.EncryptedFolder, vault.Location) && VaultAccounts.Recorded(item) is { } recorded
                                           && VaultAccounts.SameRecordedAccount(recorded, account.Identity))
                    ? current : AddNewProfile(current, profile), required: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Dialogs.Message(DialogOwner, Loc.T("設定できませんでした"), error.Message);
            return;
        }
        ApplySettings();
        Dialogs.Message(DialogOwner, Loc.T("Google ドライブへ移しました"),
            Loc.F("保管庫「{0}」を Google ドライブ（{1}）へ移行し、CryptDrive に追加しました。元の保管庫と同じパスワードで解錠すると中身が表示されます。\n\n元の保管庫（{2}）はそのまま残っています。中身を確認できたら削除できます。", name, vault.DrivePath, originalFolder));
    }

    /// <summary>"既存の保管庫を取り込み" page content (used by <see cref="BuildPageForTesting"/>).</summary>
    private void BuildAddVault()
    {
        var heading = Dialogs.Heading(Loc.T("既存の保管庫を取り込み"));
        heading.Margin = new Thickness(0, 0, 0, 6);
        var desc = new TextBlock
        {
            Text = Loc.T("別のPCや Cryptomator で作成した保管庫を取り込みます。"),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 12)
        };
        _content.Children.Add(heading);
        _content.Children.Add(desc);
        _still.Add(heading);
        _still.Add(desc);
        AppendImportVaultCards(_content, ChosenAccount(), withAccount: true);
        _content.Children.Add(ImportHelpBar());
        var close = Dialogs.Action(Loc.T("閉じる"), accent: false, resourceHost: this);
        AccentWhenReady(close, false);
        close.Margin = new Thickness(0);
        close.IsCancel = true;
        close.IsDefault = false;
        System.Windows.Automation.AutomationProperties.SetAutomationId(close, "AddVaultClose");
        close.Click += (_, _) => ShowPage(Page.Vaults);
        var footer = Dialogs.Footer(aside: close);
        footer.Margin = new Thickness(0, 10, 0, 0);
        footer.CornerRadius = (CornerRadius)(TryFindResource("OverlayCornerRadius") ?? new CornerRadius(8));
        _content.Children.Add(footer);
    }

    /// <summary>
    /// Clickable notice bar below the import cards matching <see cref="AccountGroup"/>'s frame and hover visual.
    /// Opens <see cref="ShowImportHelpDialog"/> without changing the parent popup's height.
    /// </summary>
    private Border ImportHelpBar()
    {
        var title = Loc.T("Cryptomator や別のPCで作った保管庫を使うときの注意");
        var chevron = new TextBlock
        {
            Text = "\uE76C", FontFamily = IconFont, FontSize = 12, Opacity = 0.75,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0)
        };
        var headerGrid = new Grid { Background = Brushes.Transparent };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition());
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        headerGrid.Children.Add(new TextBlock
        {
            Text = title, FontSize = 13, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(chevron, 1);
        headerGrid.Children.Add(chevron);

        var template = new ControlTemplate(typeof(Button));
        var templateBorder = new FrameworkElementFactory(typeof(Border));
        templateBorder.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        templateBorder.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        templateBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(6));
        templateBorder.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
        template.VisualTree = templateBorder;

        var button = new Button
        {
            Template = template, Content = headerGrid, Padding = new Thickness(8, 8, 8, 8),
            Background = Brushes.Transparent, Cursor = System.Windows.Input.Cursors.Hand,
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, Focusable = true
        };
        System.Windows.Automation.AutomationProperties.SetName(button, title);
        System.Windows.Automation.AutomationProperties.SetAutomationId(button, "ImportHelpButton");
        button.MouseEnter += (_, _) => button.Background = (Brush?)(button.TryFindResource("SubtleFillColorSecondaryBrush") ?? TryFindResource("SubtleFillColorSecondaryBrush")) ?? new SolidColorBrush(Color.FromArgb(0x0F, 0, 0, 0));
        button.MouseLeave += (_, _) => button.Background = Brushes.Transparent;
        button.Click += (_, _) => ShowImportHelpDialog();

        var outer = new Border
        {
            Child = button, Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(0, 2, 0, 2),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8)
        };
        outer.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        outer.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(outer, "ImportHelp");
        return outer;
    }

    /// <summary>Shows "Cryptomator や別のPCで作った保管庫を使うときの注意" in a 520 DIP modal popup.</summary>
    private void ShowImportHelpDialog()
    {
        var title = Loc.T("Cryptomator や別のPCで作った保管庫を使うときの注意");
        var window = Dialogs.Create(_addVaultWindow ?? DialogOwner ?? this, title, ImportHelpDialogWidth);
        var close = Dialogs.Action(Loc.T("閉じる"), accent: false, resourceHost: window);
        AccentWhenReady(close, false);
        close.Margin = new Thickness(0);
        close.IsCancel = true;
        close.IsDefault = false;
        System.Windows.Automation.AutomationProperties.SetAutomationId(close, "ImportHelpCloseButton");
        close.Click += (_, _) => window.Close();
        var body = Dialogs.Content(window, Dialogs.Footer(aside: close));
        body.Margin = new Thickness(24, 4, 24, 14);
        body.Children.Add(Dialogs.Heading(title));
        body.Children.Add(ImportHelp());
        Dialogs.Show(window);
    }

    /// <summary>
    /// What someone bringing in a vault made with Cryptomator or on another PC needs to know, structured into three
    /// scannable sections inside a framed card: passwords work as-is, recovery key formats differ, and syncing across
    /// multiple PCs happens automatically via Google Drive.
    /// </summary>
    private Border ImportHelp()
    {
        var sections = new StackPanel();
        (string Heading, string Body)[] items =
        [
            (Loc.T("パスワードはそのまま使えます"),
             Loc.T("Cryptomator や別のPCで設定したパスワードで、そのまま解錠できます。")),
            (Loc.T("回復キーは形式が異なります"),
             Loc.T("Cryptomator の回復キーは CryptDrive では入力できません。解錠後に保管庫の「設定」→「回復キー」から、CryptDrive 用の回復キーを控えてください（Cryptomator 側の回復キーも無効にはなりません）。")),
            (Loc.T("複数PCでそのまま同期できます"),
             Loc.T("保管庫のデータは Google ドライブ上に保存されるため、各PCで取り込むだけで同じ中身を使えます。変更は自動で同期されます。"))
        ];
        for (var i = 0; i < items.Length; i++)
        {
            if (i > 0)
            {
                var divider = Divider();
                divider.Margin = new Thickness(0, 10, 0, 10);
                sections.Children.Add(divider);
            }
            sections.Children.Add(new TextBlock
            {
                Text = items[i].Heading,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13.5,
                Margin = new Thickness(0, 0, 0, 3),
                TextWrapping = TextWrapping.Wrap
            });
            sections.Children.Add(new TextBlock
            {
                Text = items[i].Body,
                FontSize = 12.5,
                Opacity = 0.82,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap
            });
        }
        return Card(sections, bottom: 4);
    }

    /// <summary>
    /// The two ways to bring in a vault that exists already, on "既存の保管庫を取り込み":
    /// with <paramref name="withAccount"/>, the target Google account picker (or sign-in redirect card when signed out)
    /// sits above both cards; card 1 ("Google ドライブにある保管庫を取り込む") opens the child popup
    /// "Google ドライブ内の保管庫", and card 2 ("このPCにある保管庫を Google ドライブへ移行する") picks a local vault
    /// folder and shows the child upload confirmation popup.
    /// </summary>
    private void AppendImportVaultCards(Panel target, Google.GoogleAccountSession? account, bool withAccount)
    {
        var signedIn = account is not null;
        if (withAccount)
        {
            if (account is null)
            {
                target.Children.Add(SignInRedirectCard(Page.AddVault));
            }
            else
            {
                var multiple = Google.GoogleAccounts.Current.ActiveSessions.Count > 1;
                var choice = CloudAccountChoice(Loc.T("対象のアカウント"), Page.AddVault, _ => { ForgetDriveVaults(); Refresh(); });
                choice.Margin = new Thickness(2, 0, 2, multiple ? 2 : 10);
                target.Children.Add(choice);
                if (AccountChoiceCaption(Loc.T("選択した Google アカウントの Google ドライブを対象に、保管庫の取り込み・移行を行います。")) is { } caption)
                {
                    caption.Margin = new Thickness(2, 0, 2, 10);
                    target.Children.Add(caption);
                }
            }
        }

        var canAct = signedIn && StoreLicense.IsLicensed;
        var disabledReason = !StoreLicense.IsLicensed ? LicenseRequiredReason : Loc.T("Google アカウントにログインすると使えます");

        var driveDetails = new StackPanel();
        var searchBtn = ActionButton(Loc.T("Google ドライブ内の保管庫を探す"), () =>
        {
            if (account is not null) BeginDriveVaultsSearch(account);
        }, accent: canAct, glyph: "\uE721");
        System.Windows.Automation.AutomationProperties.SetAutomationId(searchBtn, "SearchDriveVaultsButton");
        searchBtn.HorizontalAlignment = HorizontalAlignment.Right;
        searchBtn.Margin = new Thickness(0, 10, 0, 0);
        ConfigureEnabled(searchBtn, canAct, disabledReason);
        driveDetails.Children.Add(searchBtn);
        var fromDrive = OptionCard("", Loc.T("Google ドライブにある保管庫を取り込む"),
            Loc.T("Google ドライブ内の保管庫を検索して、このPCに追加します。"), [], driveDetails);
        System.Windows.Automation.AutomationProperties.SetAutomationId(fromDrive, "ImportFromDrive");
        target.Children.Add(fromDrive);
        AccentWhenReady(searchBtn, canAct);

        var pcDetails = new StackPanel();
        var upload = ActionButton(Loc.T("PCの保管庫フォルダーを選んでアップロード…"), () => MoveLocalVault(account), accent: canAct, glyph: "\uE898");
        System.Windows.Automation.AutomationProperties.SetAutomationId(upload, "UploadLocalVaultButton");
        upload.HorizontalAlignment = HorizontalAlignment.Right;
        upload.Margin = new Thickness(0, 10, 0, 0);
        ConfigureEnabled(upload, canAct, disabledReason);
        pcDetails.Children.Add(upload);
        var fromPc = OptionCard("", Loc.T("このPCにある保管庫を Google ドライブへ移行する"),
            Loc.T("PC や外付けドライブにある保管庫を Google ドライブへアップロードします。元の保管庫はそのまま残ります。"), [], pcDetails);
        System.Windows.Automation.AutomationProperties.SetAutomationId(fromPc, "ImportFromPc");
        target.Children.Add(fromPc);
        AccentWhenReady(upload, canAct);
    }

    /// <summary>The vaults found in Google Drive; null until the user asks to look (nothing is looked for by itself).</summary>
    private IReadOnlyList<Google.DriveVault>? _driveVaults;
    internal enum DriveVaultsStage { Idle, Searching, Importing }

    /// <summary>The account whose Drive <see cref="_driveVaults"/> are of (案A: shown only for that account).</summary>
    private Google.GoogleAccountKey? _driveVaultsAccount;
    /// <summary>Why the last search failed ("" when it did not).</summary>
    private string _driveVaultsStatus = "";
    private DriveVaultsStage _driveVaultsStage;
    private bool IsSearchingDriveVaults => _driveVaultsStage == DriveVaultsStage.Searching;
    private bool IsImportingVault => _driveVaultsStage == DriveVaultsStage.Importing;
    /// <summary>Counts the times the vaults found were forgotten: a search started before that is not shown.</summary>
    private int _driveVaultsSearch;

    /// <summary>Discards previous Google Drive vault search state when switching accounts or starting a new search.</summary>
    private void ForgetDriveVaults()
    {
        _driveVaultsSearch++;
        _driveVaults = null;
        _driveVaultsAccount = null;
        _driveVaultsStatus = "";
        if (_driveVaultsStage == DriveVaultsStage.Searching)
            _driveVaultsStage = DriveVaultsStage.Idle;
    }

    /// <summary>Looks for the vaults in Google Drive (asked for by the user), then updates the Drive vaults child popup.</summary>
    private void SearchDriveVaults(Google.GoogleAccountSession account)
    {
        if (IsImportingVault) return;
        ForgetDriveVaults();
        _driveVaultsStage = DriveVaultsStage.Searching;
        _driveVaultsAccount = account.Key;
        var search = _driveVaultsSearch;
        _refillDriveVaults?.Invoke();
        _ = Task.Run(async () =>
        {
            IReadOnlyList<Google.DriveVault>? found = null;
            string status;
            // (the account chosen when the search began, to its end: never the one chosen meanwhile, Sol P1-9)
            try { found = await Google.GoogleDriveVaults.FindAsync(account, CancellationToken.None); status = ""; }
            catch (Exception error) { status = Loc.F("探せませんでした：{0}", error.Message); }
            _ = Dispatcher.BeginInvoke(() =>
            {
                // (forgotten meanwhile, by signing in to another account, closing the popup, or looking again: the newer search shows its own)
                if (search != _driveVaultsSearch) return;
                (_driveVaults, _driveVaultsStatus) = (found, status);
                if (_driveVaultsStage == DriveVaultsStage.Searching) _driveVaultsStage = DriveVaultsStage.Idle;
                _refillDriveVaults?.Invoke();
            });
        });
    }

    /// <summary>
    /// The default name of a new vault: "保管庫" (Vault, Tresor, 보관함, 保险库, 保險庫: the word for a vault, not the
    /// app's name), "保管庫 2", "保管庫 3"… when the list has one of that name already. ("保管庫" alone is the page's title,
    /// "Vaults" in English: the name is a template of its own so it says one vault in every language.)
    /// </summary>
    internal static string DefaultVaultName(IEnumerable<string> taken)
    {
        var names = taken.ToHashSet(StringComparer.CurrentCultureIgnoreCase);
        var name = Loc.F("保管庫{0}", "");
        for (var number = 2; names.Contains(name); number++) name = Loc.F("保管庫 {0}", number);
        return name;
    }

    /// <summary>The step of "新しい保管庫を作成" shown (1 to 3), the name typed and the Google Drive folder chosen (null: the default).</summary>
    private int _createStep = 1;
    private string? _createName;
    private Google.DriveFolder? _createParent;
    /// <summary>
    /// The account the open create form makes its vault in (post-audit §8): taken once when the form is opened anew (or
    /// set by the account's group it was opened from), kept through redraws and the detour to "アカウント", and changed
    /// only by an explicit choice in its box. Never another account by itself: lost meanwhile, the form asks again.
    /// </summary>
    private Google.GoogleAccountKey? _createAccountKey;
    private string? _createAccountLabel;

    /// <summary>A new create form from now on (its account taken again when it is drawn).</summary>
    private void NewCreateForm()
    {
        (_createStep, _createName, _createParent) = (1, null, null);
        (_createAccountKey, _createAccountLabel) = (null, null);
    }

    /// <summary>
    /// The account a create form submits to (post-audit §8): only the form's own key, while it is signed in, and a parent
    /// chosen in that very account's Drive (with an id); null otherwise (the form asks for a choice again).
    /// </summary>
    internal static Google.GoogleAccountSession? ResolveCreateAccount(Google.GoogleAccountRegistry registry, Google.GoogleAccountKey? selected, Google.DriveFolder? parent)
    {
        if (selected is not { } key || registry.Find(key) is not { IsActive: true } session) return null;
        if (parent is { } picked && (picked.Account != key || string.IsNullOrWhiteSpace(picked.Id))) return null;
        return session;
    }

    /// <summary>The Google Drive folder a new vault is made in, as a path ("/My Drive/CryptDrive" unless another was chosen).</summary>
    private string CreateParentPath => _createParent?.Path ?? Google.GoogleDriveVaults.DefaultParentPath;

    /// <summary>Opens "新しい保管庫を作成" as a 640 DIP modal popup over <see cref="CryptDriveWindow"/>.</summary>
    private void OpenCreateVaultDialog()
    {
        if (!StoreLicense.IsLicensed) { PromptLicenseUpgradeDialog(); return; }
        if (Google.GoogleAccounts.Current.ActiveSessions.Count == 0)
        {
            _ = PromptSignInBeforeVaultDialogAsync(forCreate: true);
            return;
        }
        if (_createVaultWindow is { } open)
        {
            open.Activate();
            return;
        }
        var window = BuildCreateVaultWindow();
        if (Dialogs.ShowForTesting is { } show) show(window);
        else if ((DialogOwner ?? this) is { IsVisible: true }) window.ShowDialog();
        else window.Close();
    }

    /// <summary>
    /// Builds the 640 DIP parent modal popup window for "新しい保管庫を作成" (not shown yet).
    /// Steps ①–③ stay inside this parent popup while "Google ドライブの作成場所を選ぶ" opens as a 520 DIP child popup
    /// centered over it; clicking "作成する" shows a dedicated creating progress popup followed by the completion popup.
    /// </summary>
    internal Window BuildCreateVaultWindow()
    {
        var window = Dialogs.Create(DialogOwner ?? this, Loc.T("新しい保管庫を作成"), CreateVaultDialogWidth);
        var footerHost = new ContentControl { Focusable = false };
        var body = Dialogs.Content(window, footerHost);
        body.Margin = new Thickness(24, 4, 24, 14);

        var heading = Dialogs.Heading(Loc.T("新しい保管庫を作成"));
        heading.Margin = new Thickness(0, 0, 0, 6);
        var desc = new TextBlock
        {
            Text = Loc.T("Google ドライブ上に新しい保管庫を作成します。"),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 12)
        };
        body.Children.Add(heading);
        body.Children.Add(desc);

        var inner = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = inner,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            MaxHeight = Math.Max(220, ModernChrome.WorkAreaOf(window).Height - 220),
            Padding = new Thickness(0)
        };
        var scrollBarShown = System.ComponentModel.DependencyPropertyDescriptor.FromProperty(ScrollViewer.ComputedVerticalScrollBarVisibilityProperty, typeof(ScrollViewer));
        EventHandler followScrollBar = (_, _) => inner.Margin = VaultSettingsInnerMargin(scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible);
        scrollBarShown.AddValueChanged(scroll, followScrollBar);
        window.Closed += (_, _) => scrollBarShown.RemoveValueChanged(scroll, followScrollBar);
        inner.Margin = VaultSettingsInnerMargin(false);
        System.Windows.Automation.AutomationProperties.SetAutomationId(scroll, "CreateVaultScroll");
        body.Children.Add(scroll);

        BuildCreateVaultContent(inner, footer => footerHost.Content = footer, dialog: window);

        _createVaultWindow = window;
        _refillCreateVault = null;
        window.Closing += (_, e) => { if (_creatingVault) e.Cancel = true; };
        window.Closed += (_, _) =>
        {
            if (!ReferenceEquals(_createVaultWindow, window)) return;
            _createVaultWindow = null;
            _refillCreateVault = null;
            if (!_creatingVault) NewCreateForm();
        };
        return window;
    }

    /// <summary>"新しい保管庫を作成" page content (used by <see cref="BuildPageForTesting"/>).</summary>
    private void BuildCreateVault()
    {
        var heading = Dialogs.Heading(Loc.T("新しい保管庫を作成"));
        heading.Margin = new Thickness(0, 0, 0, 6);
        var desc = new TextBlock
        {
            Text = Loc.T("Google ドライブ上に新しい保管庫を作成します。"),
            TextWrapping = TextWrapping.Wrap, Opacity = 0.75, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 12)
        };
        _content.Children.Add(heading);
        _content.Children.Add(desc);
        _still.Add(heading);
        _still.Add(desc);
        var footerHolder = new ContentControl { Focusable = false };
        BuildCreateVaultContent(_content, footer =>
        {
            if (footer is Border border)
            {
                border.Margin = new Thickness(0, 10, 0, 0);
                border.CornerRadius = (CornerRadius)(TryFindResource("OverlayCornerRadius") ?? new CornerRadius(8));
            }
            footerHolder.Content = footer;
        }, dialog: null);
        _content.Children.Add(footerHolder);
    }

    /// <summary>Builds the 3-step create vault form into <paramref name="target"/>.</summary>
    private void BuildCreateVaultContent(Panel target, Action<UIElement> setFooter, Window? dialog = null)
    {
        var resourceHost = (FrameworkElement?)dialog ?? this;
        var creating = false;

        void Leave()
        {
            if (creating) return;
            if (!_creatingVault) NewCreateForm();
            if (dialog is not null) dialog.Close();
            else ShowPage(Page.Vaults);
        }
        // (the form's account, taken once; a form opened with none signed in takes the one signed in on the way back)
        if (_createAccountKey is null)
        {
            var initial = ChosenAccount();
            (_createAccountKey, _createAccountLabel) = (initial?.Key, initial?.Email);
        }

        var backBtn = Dialogs.Action(Loc.T("戻る"), resourceHost: resourceHost);
        backBtn.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(backBtn, "CreateVaultBack");
        var cancelBtn = Dialogs.Action(Loc.T("やめる"), resourceHost: resourceHost);
        cancelBtn.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(cancelBtn, "CreateVaultCancel");
        var asideHost = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        asideHost.Children.Add(backBtn);
        asideHost.Children.Add(cancelBtn);

        var next1 = Dialogs.Action(Loc.T("次へ"), accent: true, resourceHost: resourceHost);
        next1.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(next1, "CreateVaultNext1");
        var next2 = Dialogs.Action(Loc.T("次へ"), accent: true, resourceHost: resourceHost);
        next2.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(next2, "CreateVaultNext2");
        var create = Dialogs.Action(Loc.T("作成する"), accent: true, glyph: "\uE710", resourceHost: resourceHost);
        create.Margin = new Thickness(0);
        System.Windows.Automation.AutomationProperties.SetAutomationId(create, "CreateVaultCreate");
        var createContent = create.Content;
        var footer = Dialogs.Footer(asideHost, next1, next2, create);

        // Left while a vault was being made, then opened again: that one is still being made (a second form would make
        // a second vault); the list shows it when it is done.
        if (_creatingVault)
        {
            backBtn.Visibility = next1.Visibility = next2.Visibility = create.Visibility = Visibility.Collapsed;
            cancelBtn.Visibility = Visibility.Visible;
            cancelBtn.Margin = new Thickness(0);
            cancelBtn.Click += (_, _) => Leave();
            target.Children.Add(Card(Working(Loc.T("Google ドライブに暗号化保管庫を作成しています…"), 14, 14), bottom: 0));
            setFooter(footer);
            return;
        }
        var signedIn = Google.GoogleDriveVaults.IsSignedIn;
        // (whether the form's own account can be submitted to now: its session, and a parent in its Drive, post-audit §8)
        bool AccountReady() => ResolveCreateAccount(Google.GoogleAccounts.Current, _createAccountKey, _createParent) is not null;
        // (a page built again keeps the name and place; signed out returns to step 1)
        _createStep = !signedIn ? 1 : Math.Clamp(_createStep, 1, 3);
        static TextBlock Label(string text) => new() { Text = text, Margin = new Thickness(0, 0, 0, 4), FontWeight = FontWeights.SemiBold };

        // The steps, as a line of three: current in the accent colour, upcoming ones dimmed.
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(steps, "CreateVaultSteps");
        target.Children.Add(steps);
        string[] stepNames = [Loc.T("① 名前"), Loc.T("② 保存先"), Loc.T("③ パスワード")];
        void DrawSteps()
        {
            steps.Children.Clear();
            for (var index = 0; index < stepNames.Length; index++)
            {
                if (index > 0) steps.Children.Add(new TextBlock { Text = "", FontFamily = IconFont, FontSize = 10, Opacity = 0.5, Margin = new Thickness(10, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
                var current = index + 1 == _createStep;
                var label = new TextBlock { Text = stepNames[index], FontWeight = current ? FontWeights.SemiBold : FontWeights.Normal, Opacity = index + 1 > _createStep ? 0.55 : 1, VerticalAlignment = VerticalAlignment.Center };
                if (current) label.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextFillColorPrimaryBrush");
                steps.Children.Add(label);
            }
        }

        // ---- step 1: the vault name alone
        var first = new StackPanel();
        // (the default, as long as it is left as it is, follows the language shown: built again in German, "Tresor")
        var defaultName = DefaultVaultName(AppSettings.Load().Vaults.Select(vault => vault.Name));
        var name = new TextBox { Text = _createName ?? defaultName, Margin = new Thickness(0, 0, 0, 4) };
        System.Windows.Automation.AutomationProperties.SetName(name, VaultFolderNameLabel);
        System.Windows.Automation.AutomationProperties.SetAutomationId(name, "VaultName");
        var nameProblem = new TextBlock { Text = "\u200B", Foreground = Brushes.IndianRed, FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Hidden };
        // (signed out: Google Drive is connected on "アカウント", which comes back here once signed in)
        if (!signedIn) first.Children.Add(SignInRedirectCard(Page.CreateVault));
        first.Children.Add(Label(VaultFolderNameLabel));
        first.Children.Add(name);
        // (the name is that of the vault's own folder in Google Drive, and what the app and Explorer show)
        var nameNote = Caption(VaultFolderNameNote);
        nameNote.Margin = new Thickness(0, 0, 0, 2);
        first.Children.Add(nameNote);
        first.Children.Add(nameProblem);

        // ---- step 2: the Google Drive account and destination folder
        var second = new StackPanel();
        // (what another account chosen redraws: set once the form below is complete)
        Action? accountChanged = null;
        if (signedIn)
        {
            // (another account chosen: the place goes back to its default, in that account's Drive)
            var account = CloudAccountChoice(Loc.T("保存先のアカウント"), Page.CreateVault, _ => { _createParent = null; accountChanged?.Invoke(); }, forCreate: true);
            account.Margin = new Thickness(0, 0, 0, Google.GoogleAccounts.Current.ActiveSessions.Count > 1 ? 2 : 10);
            second.Children.Add(account);
            if (AccountChoiceCaption(Loc.T("選択した Google アカウントの Google ドライブに保管庫を作成します。")) is { } caption)
            {
                caption.Margin = new Thickness(0, 0, 0, 10);
                second.Children.Add(caption);
            }
        }
        var placeTitle = Label(Loc.T("作成場所（Google ドライブ）"));
        second.Children.Add(placeTitle);

        var where = new TextBlock { FontFamily = new FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        System.Windows.Automation.AutomationProperties.SetAutomationId(where, "VaultLocation");
        var change = ActionButton(Loc.T("変更…"), () => { }, glyph: "\uE8DA");
        System.Windows.Automation.AutomationProperties.SetAutomationId(change, "ChangeVaultLocation");
        var whereNote = Caption("");
        var place = new Grid();
        place.ColumnDefinitions.Add(new ColumnDefinition());
        place.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var whereBox = new Border { Child = where, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1) };
        whereBox.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        whereBox.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        place.Children.Add(whereBox);
        change.Margin = new Thickness(8, 0, 0, 0);
        Grid.SetColumn(change, 1);
        place.Children.Add(change);
        second.Children.Add(place);
        second.Children.Add(whereNote);

        // ---- step 3: password, recovery key / auto-unlock options, and "作成する"
        var third = new StackPanel();
        var summary = new StackPanel();
        System.Windows.Automation.AutomationProperties.SetAutomationId(summary, "CreateVaultSummary");
        var summaryBox = new Border { Child = summary, Padding = new Thickness(10, 6, 10, 6), CornerRadius = new CornerRadius(6), BorderThickness = new Thickness(1), Margin = new Thickness(0, 0, 0, 8) };
        summaryBox.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        summaryBox.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        third.Children.Add(summaryBox);

        var matchGreenBrush = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
        matchGreenBrush.Freeze();

        var passLabel = Label(Loc.T("パスワード"));
        passLabel.Margin = new Thickness(0, 0, 0, 3);
        third.Children.Add(passLabel);
        // (named for password managers: Tab goes password → confirmation → options/create, the eye buttons left out)
        var password = new SecretBox { Margin = new Thickness(0, 0, 0, 4) };
        password.SetAutomationName(Loc.T("パスワード"), "VaultPassword");
        third.Children.Add(password);
        var lengthStatusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 0, 4),
            Visibility = Visibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(lengthStatusRow, "VaultPasswordLengthStatus");
        lengthStatusRow.Children.Add(new TextBlock
        {
            Text = "\u200B",
            FontSize = 12,
            Width = 0,
            VerticalAlignment = VerticalAlignment.Center
        });
        lengthStatusRow.Children.Add(new TextBlock
        {
            Text = "\uE711",
            FontFamily = IconFont,
            FontSize = 11,
            Foreground = Brushes.IndianRed,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        var lengthStatusText = new TextBlock
        {
            FontSize = 12,
            Foreground = Brushes.IndianRed,
            VerticalAlignment = VerticalAlignment.Center
        };
        lengthStatusRow.Children.Add(lengthStatusText);
        third.Children.Add(lengthStatusRow);

        var againLabel = Label(Loc.T("パスワード（確認）"));
        againLabel.Margin = new Thickness(0, 0, 0, 3);
        third.Children.Add(againLabel);
        var again = new SecretBox { Margin = new Thickness(0, 0, 0, 4) };
        again.SetAutomationName(Loc.T("パスワード（確認）"), "VaultPasswordConfirm");
        third.Children.Add(again);
        var matchStatusRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 0, 0, 2),
            Visibility = Visibility.Hidden
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(matchStatusRow, "VaultPasswordMatchStatus");
        matchStatusRow.Children.Add(new TextBlock
        {
            Text = "\u200B",
            FontSize = 12,
            Width = 0,
            VerticalAlignment = VerticalAlignment.Center
        });
        var matchStatusIcon = new TextBlock
        {
            FontFamily = IconFont,
            FontSize = 11,
            Margin = new Thickness(0, 0, 5, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        var matchStatusText = new TextBlock
        {
            FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center
        };
        matchStatusRow.Children.Add(matchStatusIcon);
        matchStatusRow.Children.Add(matchStatusText);
        third.Children.Add(matchStatusRow);

        var points = Caption(Loc.T("パスワードは 8 文字以上で設定してください。忘れると、回復キーがない限り誰にも（CryptDrive にも）中身を取り出せません。"));
        points.LineHeight = 18;
        points.Margin = new Thickness(0, 2, 0, 0);
        third.Children.Add(points);

        var optionsDivider = Divider();
        optionsDivider.Margin = new Thickness(0, 6, 0, 6);
        third.Children.Add(optionsDivider);

        // Keeping the key on this PC is on by default (can be unchecked), matching the unlock dialog.
        var autoUnlock = new CheckBox
        {
            Content = new TextBlock { Text = VaultUnlocking.AutoUnlockOption, TextWrapping = TextWrapping.Wrap },
            IsChecked = true,
            Margin = new Thickness(0, 2, 0, 0)
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(autoUnlock, "AutoUnlockAfterCreate");
        third.Children.Add(autoUnlock);
        var autoUnlockCaption = Caption(VaultUnlocking.AutoUnlockCaption);
        autoUnlockCaption.Margin = new Thickness(28, 0, 0, 0);
        third.Children.Add(autoUnlockCaption);
        var createError = new TextBlock
        {
            Foreground = Brushes.IndianRed,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 12.5,
            Margin = new Thickness(0, 8, 0, 0),
            Visibility = Visibility.Collapsed
        };
        System.Windows.Automation.AutomationProperties.SetAutomationId(createError, "CreateVaultError");
        third.Children.Add(createError);

        var form = new Grid();
        form.Children.Add(first);
        form.Children.Add(second);
        form.Children.Add(third);
        target.Children.Add(Card(form, bottom: 0));

        setFooter(footer);

        static void ShowStep(UIElement stepPanel, bool active)
        {
            stepPanel.Visibility = active ? Visibility.Visible : Visibility.Hidden;
            stepPanel.IsEnabled = active;
            stepPanel.IsHitTestVisible = active;
        }

        string VaultName() => name.Text.Trim();
        string? NameProblem() => VaultCatalog.NameProblem(VaultName());
        string? PasswordProblem() =>
            password.Password.Length == 0 ? Loc.T("パスワードを入力してください。")
            : password.Password.Length < VaultKeys.RecommendedPasswordLength ? Loc.F("最低 {0} 文字にしてください", VaultKeys.RecommendedPasswordLength)
            : again.Password != password.Password ? Loc.T("パスワードが一致しません")
            : null;
        void Summary()
        {
            summary.Children.Clear();
            void Line(string label, string value)
            {
                var line = new Grid { Margin = new Thickness(0, 1, 0, 1) };
                line.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
                line.ColumnDefinitions.Add(new ColumnDefinition());
                line.Children.Add(new TextBlock { Text = label, Opacity = 0.7, FontSize = 12, TextWrapping = TextWrapping.Wrap });
                var text = new TextBlock { Text = value, FontSize = 12.5, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(text, 1);
                line.Children.Add(text);
                summary.Children.Add(line);
            }
            // (the form's own account, even while it waits for a sign-in again: never another one shown for it)
            Line(Loc.T("アカウント"), GoogleDriveWithEmail((_createAccountKey is { } key ? Google.GoogleAccounts.Current.Find(key)?.Email : null) ?? _createAccountLabel));
            Line(Loc.T("Google ドライブ上の場所"), new Google.DriveFolder("", CreateParentPath).PathOf(VaultName().Length > 0 ? VaultName() : "…"));
        }
        void Update()
        {
            if (creating) return;
            // (a folder chosen in another account's Drive is not where this account's vault goes)
            if (_createParent?.Account is { } owner && owner != _createAccountKey) _createParent = null;
            var ready = signedIn && AccountReady();
            _createName = name.Text == defaultName ? null : name.Text;
            ShowStep(first, _createStep == 1);
            ShowStep(second, _createStep == 2);
            ShowStep(third, _createStep == 3);
            // Bottom-left is always a single button: "やめる" on step 1, "戻る" on steps 2 & 3.
            cancelBtn.Visibility = _createStep == 1 ? Visibility.Visible : Visibility.Collapsed;
            backBtn.Visibility = _createStep >= 2 ? Visibility.Visible : Visibility.Collapsed;
            cancelBtn.Margin = new Thickness(0);
            backBtn.Margin = new Thickness(0);
            next1.Visibility = _createStep == 1 ? Visibility.Visible : Visibility.Collapsed;
            next2.Visibility = _createStep == 2 ? Visibility.Visible : Visibility.Collapsed;
            create.Visibility = _createStep == 3 ? Visibility.Visible : Visibility.Collapsed;
            DrawSteps();
            var problem = NameProblem();
            var showNameProblem = problem is not null && name.Text.Length > 0;
            nameProblem.Text = showNameProblem ? problem! : "\u200B";
            nameProblem.Visibility = showNameProblem ? Visibility.Visible : Visibility.Hidden;
            where.Text = new Google.DriveFolder("", CreateParentPath).PathOf(VaultName().Length > 0 ? VaultName() : "…");
            whereNote.Text = _createParent is null
                ? Loc.F("既定の場所です。「{0}」フォルダーがない場合は自動で作成します。", VaultCatalog.CloudFolderName)
                : Loc.T("選んだフォルダーの中に作ります。");
            ConfigureEnabled(change, ready, Loc.T("Google アカウントにログインすると選べます"));
            // Step 1: "次へ" ready once signed in and name is valid.
            var canNext1 = signedIn && problem is null;
            ConfigureEnabled(next1, canNext1, !signedIn ? Loc.T("先に Google ドライブに接続してください") : problem);
            AccentWhenReady(next1, canNext1);
            // Step 2: "次へ" ready once signed in, account is active, and name is valid.
            var canNext2 = ready && problem is null;
            ConfigureEnabled(next2, canNext2,
                !signedIn ? Loc.T("先に Google ドライブに接続してください") : !ready ? Loc.T("Google アカウントにログインすると選べます") : problem);
            AccentWhenReady(next2, canNext2);
            // Step 3: "作成する" stays plain gray until both password boxes match and account/name are valid.
            var passwordProblem = PasswordProblem();
            var canCreate = ready && problem is null && passwordProblem is null;
            ConfigureEnabled(create, canCreate, !ready ? Loc.T("Google アカウントにログインすると選べます") : passwordProblem);
            AccentWhenReady(create, canCreate);
            var lengthAdvice = PasswordAdvice(password.Password);
            lengthStatusText.Text = lengthAdvice ?? "";
            lengthStatusRow.Visibility = lengthAdvice is null ? Visibility.Hidden : Visibility.Visible;
            if (again.Password.Length == 0)
            {
                matchStatusRow.Visibility = Visibility.Hidden;
            }
            else
            {
                var matched = again.Password == password.Password;
                var brush = matched ? matchGreenBrush : Brushes.IndianRed;
                matchStatusIcon.Text = matched ? "\uE73E" : "\uE711";
                matchStatusIcon.Foreground = brush;
                matchStatusText.Text = matched ? Loc.T("パスワードが一致しました！") : Loc.T("パスワードが一致しません");
                matchStatusText.Foreground = brush;
                matchStatusRow.Visibility = Visibility.Visible;
            }
            Summary();
        }

        void PickLocation()
        {
            if (creating) return;
            if (ResolveCreateAccount(Google.GoogleAccounts.Current, _createAccountKey, null) is not { } chosen)
            {
                Update();
                return;
            }
            var source = DriveFolderSourceForTesting?.Invoke(chosen) ?? Dialogs.DriveFolderSource.For(chosen);
            if (Dialogs.PickDriveFolder(dialog ?? DialogOwner ?? this, CreateParentPath, source, _createParent?.Id) is not { } picked) return;
            // (a folder of the form's own account only; one picked explicitly stays picked, also where its path is the default's)
            if (picked.Account is not null && picked.Account != _createAccountKey) return;
            _createParent = picked.Account is null ? picked with { Account = _createAccountKey } : picked;
            Update();
        }

        void Go(int step)
        {
            if (creating) return;
            if (step >= 2 && (!signedIn || NameProblem() is not null)) step = 1;
            if (step >= 3 && !AccountReady()) step = 2;
            _createStep = Math.Clamp(step, 1, 3);
            Update();
            // (the first box of the step takes the keyboard)
            Dispatcher.BeginInvoke(() =>
            {
                if (_createStep == 1) { name.Focus(); name.SelectAll(); }
                else if (_createStep == 2) { if (next2.IsEnabled) next2.Focus(); else change.Focus(); }
                else if (password.Password.Length == 0) password.FocusInput();
                else if (again.Password.Length == 0) again.FocusInput();
                else create.Focus();
            }, System.Windows.Threading.DispatcherPriority.Loaded);
        }
        void SetCreating(bool on)
        {
            creating = on;
            _creatingVault = on;
            password.IsEnabled = again.IsEnabled = autoUnlock.IsEnabled = backBtn.IsEnabled = cancelBtn.IsEnabled = !on;
            create.Content = createContent;
            ConfigureEnabled(create, !on, null);
            AccentWhenReady(create, !on);
        }
        accountChanged = Update;
        name.TextChanged += (_, _) => { createError.Visibility = Visibility.Collapsed; Update(); };
        password.PasswordChanged += () => { createError.Visibility = Visibility.Collapsed; Update(); };
        again.PasswordChanged += () => { createError.Visibility = Visibility.Collapsed; Update(); };
        next1.Click += (_, _) => Go(2);
        next2.Click += (_, _) => Go(3);
        backBtn.Click += (_, _) => { if (_createStep == 3) Go(2); else if (_createStep == 2) Go(1); };
        cancelBtn.Click += (_, _) => Leave();
        change.Click += (_, _) => PickLocation();
        async Task Create()
        {
            if (creating || _creatingVault || NameProblem() is not null || PasswordProblem() is not null) return;
            if (!StoreLicense.IsLicensed)
            {
                PromptLicenseUpgradeDialog();
                return;
            }
            // (the form's own account and parent, checked again now that "作成する" is pressed, and kept to the end: E-9 /
            // post-audit §8. Lost meanwhile: back to the destination/account step (2), keeping name and passwords)
            var parent = _createParent;
            if (ResolveCreateAccount(Google.GoogleAccounts.Current, _createAccountKey, parent) is not { } chosen)
            {
                Go(2);
                return;
            }
            createError.Text = "";
            createError.Visibility = Visibility.Collapsed;
            SetCreating(true);
            var vaultName = VaultName();
            var typedPassword = password.Password;
            var autoUnlockChecked = autoUnlock.IsChecked == true;

            CreateVaultResult? result = null;
            try
            {
                result = await Dialogs.RunProgressAsync(
                    dialog ?? DialogOwner ?? this,
                    Loc.T("保管庫を作成しています"),
                    Loc.F("Google ドライブに「{0}」を作成して解錠しています…", vaultName),
                    Loc.T("完了すると自動で次の画面に進みます。しばらくお待ちください。"),
                    "CreatingVaultProgressDialog",
                    () => CreateInGoogleDrive(vaultName, typedPassword, autoUnlockChecked, recoveryKey: true, chosen, parent));
            }
            finally
            {
                _creatingVault = false;
            }

            if (result?.Vault is not { } created)
            {
                SetCreating(false);
                if (result?.Error is { Length: > 0 } err)
                {
                    createError.Text = err;
                    createError.Visibility = Visibility.Visible;
                }
                Update();
                return;
            }

            password.Clear();
            again.Clear();
            creating = false;
            NewCreateForm();
            if (dialog is not null) dialog.Close();
            _settings = AppSettings.Load();
            ShowVaultsAfter(null);
            if (NativeUnlock.IsUnlocked(created)) AnimateUnlocked(created.Id);

            var createdDialog = Dialogs.Create(DialogOwner ?? this, Loc.T("保管庫を作成しました！"), 480);
            System.Windows.Automation.AutomationProperties.SetAutomationId(createdDialog, "VaultCreatedDialog");
            var okBtn = Dialogs.Action(Loc.T("OK"), accent: true, resourceHost: createdDialog);
            okBtn.Margin = new Thickness(0);
            okBtn.IsDefault = true;
            System.Windows.Automation.AutomationProperties.SetAutomationId(okBtn, "VaultCreatedOkButton");
            var createdBody = Dialogs.Content(createdDialog, Dialogs.Footer(okBtn));
            createdBody.Children.Add(Dialogs.Heading(Loc.T("保管庫を作成しました！")));
            createdBody.Children.Add(Dialogs.Body(NativeUnlock.IsUnlocked(created)
                ? Loc.F("保管庫「{0}」を作成して解錠しました。「CryptDriveで開く」からすぐに使えます。", vaultName)
                : Loc.F("保管庫「{0}」を作成しました。「解錠する」を押して開いてください。", vaultName)));
            if (result.CredentialError is { Length: > 0 } credErr)
            {
                createdBody.Children.Add(new TextBlock
                {
                    Text = Loc.F("自動解錠を保存できませんでした：{0}", credErr),
                    Foreground = Brushes.IndianRed,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 12.5,
                    Margin = new Thickness(0, 0, 0, 12)
                });
            }
            var optionCardStack = new StackPanel();
            var saveRecoveryKeyCheckBox = new CheckBox
            {
                Content = new TextBlock
                {
                    Text = Loc.T("回復キー（バックアップキー）を表示して保存する（推奨）"),
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap
                },
                IsChecked = true
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(saveRecoveryKeyCheckBox, "SaveRecoveryKeyCheckBox");
            optionCardStack.Children.Add(saveRecoveryKeyCheckBox);
            optionCardStack.Children.Add(new TextBlock
            {
                Text = Loc.T("パスワードを忘れたときに復旧するためのキーです。OK を押すと回復キーが表示されます（あとから保管庫の「設定」でも確認できます）。"),
                Margin = new Thickness(28, 4, 0, 0),
                FontSize = 12,
                Opacity = 0.8,
                TextWrapping = TextWrapping.Wrap
            });
            var optionCard = new Border
            {
                Child = optionCardStack,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 8)
            };
            optionCard.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
            optionCard.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
            createdBody.Children.Add(optionCard);
            var accepted = false;
            okBtn.Click += (_, _) => { accepted = true; createdDialog.Close(); };
            Dialogs.Show(createdDialog);

            if (accepted && saveRecoveryKeyCheckBox.IsChecked == true)
            {
                if (result.RecoveryKey is { } rk)
                    Dialogs.ShowRecoveryKey(DialogOwner ?? this, vaultName, created.DrivePath, rk);
                else if (result.RecoveryKeyError is { Length: > 0 } rkErr)
                    Dialogs.Message(DialogOwner ?? this, Loc.T("回復キーを表示できませんでした"), rkErr);
            }
        }
        async Task RunCreateAsync()
        {
            try { await Create(); }
            catch (Exception error)
            {
                // (the form comes back as it was, to try again)
                _creatingVault = false;
                SetCreating(false);
                createError.Text = error.Message;
                createError.Visibility = Visibility.Visible;
                Update();
            }
        }
        create.Click += (_, _) => _ = RunCreateAsync();

        void HandleEscapeKey(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key != System.Windows.Input.Key.Escape) return;
            if (OpenDropDown(e.OriginalSource as DependencyObject) is not null
                || OpenDropDown(System.Windows.Input.Keyboard.FocusedElement as DependencyObject) is not null)
                return;
            if (creating || _creatingVault)
            {
                e.Handled = true;
                return;
            }
            e.Handled = true;
            Leave();
        }

        if (dialog is not null) dialog.PreviewKeyDown += HandleEscapeKey;
        else target.PreviewKeyDown += HandleEscapeKey;

        // The keyboard as in a dialog: Enter goes on to the next step (or makes the vault on the last), once the step is
        // complete; otherwise it goes to the box still to fill in.
        form.PreviewKeyDown += (_, e) =>
        {
            if (OpenDropDown(e.OriginalSource as DependencyObject) is not null
                || OpenDropDown(System.Windows.Input.Keyboard.FocusedElement as DependencyObject) is not null)
                return;
            if (e.Key != System.Windows.Input.Key.Enter || creating || e.OriginalSource is CheckBox or Button) return;
            e.Handled = true;
            if (_createStep == 1) { if (signedIn && NameProblem() is null) Go(2); else { name.Focus(); name.SelectAll(); } }
            else if (_createStep == 2) { if (signedIn && AccountReady() && NameProblem() is null) Go(3); }
            else
            {
                if (PasswordProblem() is null) _ = RunCreateAsync();
                else if (password.Password.Length < VaultKeys.RecommendedPasswordLength) password.FocusInput();
                else again.FocusInput();
            }
        };
        Go(_createStep);
    }
    /// <summary>A vault is being made in Google Drive (from the form for a new vault).</summary>
    private bool _creatingVault;

    private sealed record CreateVaultResult(VaultProfile? Vault, string? RecoveryKey, string? Error, string? CredentialError, string? RecoveryKeyError);

    /// <summary>
    /// A form's main button in the accent colour only while it can be pressed: until then it is a plain button (greyed
    /// out), so a blue button never waits for something still to be typed.
    /// </summary>
    internal static void AccentWhenReady(Button button, bool ready)
    {
        if (ready && (button.TryFindResource("AccentButtonStyle") ?? Application.Current?.TryFindResource("AccentButtonStyle")) is Style accent)
            button.Style = accent;
        else button.ClearValue(FrameworkElement.StyleProperty);
    }

    /// <summary>A Windows 11 style option: icon, title, explanation, buttons and optional details below.</summary>
    private Border OptionCard(string glyph, string title, string description, UIElement[] actions, UIElement? details)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.Children.Add(new TextBlock
        {
            Text = glyph, FontFamily = IconFont, FontSize = 22, Margin = new Thickness(0, 2, 16, 0), VerticalAlignment = VerticalAlignment.Top,
            Foreground = (Brush?)TryFindResource("AccentTextFillColorPrimaryBrush") ?? SystemColors.HighlightBrush
        });
        var body = new StackPanel();
        Grid.SetColumn(body, 1);
        body.Children.Add(Strong(title, 15));
        body.Children.Add(new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap, Opacity = 0.75, Margin = new Thickness(0, 4, 0, 0) });
        if (actions.Length > 0) body.Children.Add(Row(actions));
        if (details is not null) body.Children.Add(details);
        grid.Children.Add(body);
        return Card(grid);
    }

    /// <summary>A vault for the list, with the Google account it was made in or found in (案A: carried from there, E-9).</summary>
    private static VaultProfile NewProfile(string name, string folder, string drivePath, string accountEmail, string? accountSub) => new()
    {
        Name = name,
        EncryptedFolder = folder,
        DrivePath = drivePath,
        ExplorerSync = true,
        AccountEmail = accountEmail,
        AccountSub = accountSub ?? ""
    };

    /// <summary>
    /// The settings with a vault added to the list (shown in Explorer in a folder of its own name, with the Google account
    /// it is in): the one planner of every registration, the window's and the command line's (post-audit P0-1b), run
    /// inside <see cref="AppSettings.Update"/> under its cross-process lock. A physical root already on the list (another
    /// profile of the same Drive folder, however written) is refused with an <see cref="IOException"/>: never two.
    /// </summary>
    internal static AppSettings AddNewProfile(AppSettings current, VaultProfile vault)
    {
        if (current.Vaults.Any(item => Vault.VaultStorage.SameRoot(item.EncryptedFolder, vault.EncryptedFolder)))
            throw new IOException(Loc.T("取り込める保管庫は見つかりませんでした（一覧に登録済みのものは除きます）。"));
        return current with
        {
            Vaults = [.. current.Vaults, vault with { SyncFolder = VaultCatalog.DefaultSyncFolder(vault.Name, current.Vaults) }]
        };
    }

    /// <summary>
    /// Puts a vault on the list durably (<see cref="AddNewProfile"/>, the settings' cross-process lock required): the
    /// settings written, or an exception (nothing written, nothing warmed up for it).
    /// </summary>
    private AppSettings SaveNewProfile(VaultProfile vault)
    {
        var saved = AppSettings.Update(current => AddNewProfile(current, vault), required: true);
        _settings = saved;
        // (its masterkey.cryptomator and vault.cryptomator kept on this PC from now on: its first unlock asks nothing of the cloud)
        _ = NativeUnlock.WarmUpAsync(saved.Vaults.Where(item => item.Id == vault.Id).ToList());
        return saved;
    }

    /// <summary>
    /// After a vault was made or brought in: switches to "保管庫" with no way "back" into the form that made it.
    /// <paramref name="save"/> puts the vault on the list first (null: saved already); a save that fails is said and
    /// nothing moves (false), never falling back to the unsaved profile.
    /// </summary>
    private bool ShowVaultsAfter(Func<AppSettings>? save)
    {
        if (save is not null)
        {
            try { save(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not save settings.json: {AppLog.Describe(error)}");
                Dialogs.Message(DialogOwner, Loc.T("設定できませんでした"), error.Message);
                return false;
            }
        }
        var from = _page;
        _back.Clear();
        _forward.Clear();
        _page = Page.Vaults;
        _toTop = true;
        _scroll.ScrollToTop();
        ApplySettings();
        Enter(from, Page.Vaults);
        return true;
    }

    /// <summary>
    /// Makes an empty vault in <paramref name="parent"/> ("/My Drive/CryptDrive" when null) and unlocks it here (its key kept on this PC only with
    /// <paramref name="autoUnlock"/>), with its recovery key (nothing more is written to the vault)
    /// when <paramref name="recoveryKey"/>: returns inline error / warning messages rather than spawning child popups.
    /// </summary>
    private async Task<CreateVaultResult> CreateInGoogleDrive(string name, string password, bool autoUnlock, bool recoveryKey, Google.GoogleAccountSession account, Google.DriveFolder? parent = null)
    {
        // (the account is in use until the vault is made: not signed out meanwhile, M-12)
        if (IsRemoving(account)) return new CreateVaultResult(null, null, Loc.T("削除中…"), null, null);
        _accountsInUse.Add(account.Key);
        try { return await CreateInGoogleDriveCore(name, password, autoUnlock, recoveryKey, account, parent); }
        finally { _accountsInUse.Remove(account.Key); }
    }

    private async Task<CreateVaultResult> CreateInGoogleDriveCore(string name, string password, bool autoUnlock, bool recoveryKey, Google.GoogleAccountSession account, Google.DriveFolder? parent)
    {
        VaultProfile vault;
        try
        {
            // One admission of the account across the parent's check, the folder's making and the vault's writing
            // (post-audit §8): signed in again or out meanwhile, nothing more is written.
            var folder = await account.Api.InOperationAsync(async token =>
            {
                if (parent is { } picked)
                {
                    // (the folder chosen, as it is now in this account's Drive: a folder, not in the trash, that very id)
                    var found = await account.Api.GetIncludingTrashAsync(picked.Id, token);
                    if (found is not { IsFolder: true, Trashed: false } || found.Id != picked.Id)
                        throw new IOException(Loc.T("Google ドライブに保管庫のフォルダーがありません。"));
                }
                var made = await Google.GoogleDriveVaults.NewFolderAsync(account, name, token, parent);
                // (its storage opened with this very account, explicitly: no pin, post-audit P0-1b)
                await Task.Run(() =>
                {
                    var storage = Vault.VaultStorage.Open(made.Location, account);
                    CryptomatorVaultCreator.Create(storage, password);
                }, token);
                return made;
            }, CancellationToken.None);
            vault = NewProfile(name, folder.Location, folder.DrivePath, account.Email, account.Identity.Sub);
            // Saved before it is unlocked or its recovery key is read: those resolve the profile on the list.
            SaveNewProfile(vault);
        }
        catch (Exception error)
        {
            return new CreateVaultResult(null, null, error.Message, null, null);
        }
        // Made here with this password: unlocked on this PC right away (before it is on the list, so Explorer's folder
        // starts unlocked). If Credential Manager write fails, fall back to memory-only unlock and report inline (C-06).
        string? credentialError = null;
        try { await Task.Run(() => NativeUnlock.UnlockWithPassword(vault, password, remember: autoUnlock)); }
        catch (Exception error) when (autoUnlock && error is IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            var unlocked = false;
            try { await Task.Run(() => NativeUnlock.UnlockWithPassword(vault, password, remember: false)); unlocked = true; }
            catch (Exception unlockError) when (unlockError is IOException or HttpRequestException or System.Security.Cryptography.CryptographicException)
            {
                Console.Error.WriteLine($"Could not unlock newly created vault: {Windows.AppLog.Describe(unlockError)}");
            }
            if (unlocked) credentialError = error.Message;
            else Console.Error.WriteLine($"Could not unlock newly created vault: {Windows.AppLog.Describe(error)}");
        }
        catch (Exception error) when (error is IOException or HttpRequestException or System.Security.Cryptography.CryptographicException)
        {
            Console.Error.WriteLine($"Could not unlock newly created vault: {Windows.AppLog.Describe(error)}");
        }
        if (!recoveryKey) return new CreateVaultResult(vault, null, null, credentialError, null);
        try { return new CreateVaultResult(vault, await Task.Run(() => NativeUnlock.RecoveryKey(vault, password)), null, credentialError, null); }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            // The vault is made: its recovery key can be shown later on its page.
            var recoveryKeyError = Loc.F("{0}\n\n保管庫は作成できています。保管庫カードの「設定」の「回復キー」からあとで表示できます。", error.Message);
            return new CreateVaultResult(vault, null, null, credentialError, recoveryKeyError);
        }
    }

    /// <summary>Builds the visual summary card shown in the local vault upload confirmation view.</summary>
    internal Border BuildLocalVaultUploadSummary(string name, long bytes, int files, string folder, string accountEmail, string target)
    {
        var greenBrush = (Brush)new BrushConverter().ConvertFromString("#16A34A")!;
        greenBrush.Freeze();

        var content = new StackPanel();
        content.Children.Add(new TextBlock { Text = Loc.T("保管庫"), FontSize = 11.5, Opacity = 0.7 });
        var vaultLine = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
        vaultLine.Inlines.Add(new System.Windows.Documents.Run(name) { FontWeight = FontWeights.SemiBold, FontSize = 14 });
        vaultLine.Inlines.Add(new System.Windows.Documents.Run(Loc.F("（{0}・{1:N0} ファイル）", FileSizes.Format(bytes), files)) { FontSize = 12.5 });
        content.Children.Add(vaultLine);

        var div1 = Divider();
        div1.Margin = new Thickness(0, 8, 0, 8);
        content.Children.Add(div1);

        content.Children.Add(new TextBlock { Text = Loc.T("このPCの元の場所"), FontSize = 11.5, Opacity = 0.7 });
        content.Children.Add(new TextBlock { Text = folder, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        content.Children.Add(new TextBlock
        {
            Text = Loc.T("元のフォルダーは削除されず、そのまま残ります"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = greenBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 3, 0, 0)
        });

        var div2 = Divider();
        div2.Margin = new Thickness(0, 8, 0, 8);
        content.Children.Add(div2);

        content.Children.Add(new TextBlock { Text = Loc.T("アップロード先"), FontSize = 11.5, Opacity = 0.7 });
        content.Children.Add(new TextBlock { Text = GoogleDriveWithEmail(accountEmail), FontSize = 12.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        content.Children.Add(new TextBlock { Text = target, FontSize = 12.5, Opacity = 0.8, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 1, 0, 0) });

        var card = new Border
        {
            Child = content,
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 12, 14, 12)
        };
        card.SetResourceReference(Border.BackgroundProperty, "SubtleFillColorSecondaryBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "CardStrokeColorDefaultBrush");
        System.Windows.Automation.AutomationProperties.SetAutomationId(card, "LocalVaultUploadSummary");
        return card;
    }
}
