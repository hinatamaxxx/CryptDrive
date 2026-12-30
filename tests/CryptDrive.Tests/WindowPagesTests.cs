#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// CryptDrive's window as it is drawn, on a WPF (STA) thread, never shown: every page fits the window's first size
/// without scrolling, the vault's buttons keep their places whether it is locked or not, and a greyed-out control says
/// why. The window reads settings from a file of the test's own, a vault "in Google Drive" that is a folder of the test,
/// and a Google account that is pretended (nothing of this PC's is read or written, and nothing goes to Google).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class WindowPagesTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "pages", Guid.NewGuid().ToString("N"));

    /// <summary>A folder on this PC that the window takes for a vault in Google Drive ("googledrive:…").</summary>
    internal sealed class DriveFolder(string location, string folder) : IVaultStorage
    {
        private readonly LocalVaultStorage _local = new(folder);
        public string Location => location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => _local.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => _local.List(directory);
        public byte[] ReadAllBytes(string path) => _local.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            _local.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => _local.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            _local.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => _local.CreateDirectory(path);
        public void Delete(string path) => _local.Delete(path);
        public void Move(string oldPath, string newPath) => _local.Move(oldPath, newPath);
        public void Dispose() { }
    }

    internal static void OnSta(Action test)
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
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA test did not finish");
        failure?.Throw();
    }

    /// <summary>A vault made in a folder of the test, as the window sees one in Google Drive, on a settings file of the test's own.</summary>
    private (VaultProfile Vault, byte[] Key) Setup()
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "test-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive",
            ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive")
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        DriveSpace.SetForTesting((2L << 40, 200L << 30));
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    /// <summary>
    /// CryptDrive's explorer in windows of their own: "開く" brings the one used last forward (with the vault in a tab);
    /// "新しいウィンドウで開く" opens another, a little down and to the right of the one before it (inside the screen). They
    /// share one host (the settings' changes reach each), and leave the list as they close. (They are shown without taking
    /// the focus; activating one is said by the test.)
    /// </summary>
    [Fact]
    public void TheExplorerOpensInWindowsOfItsOwnAndAPlainOpenGoesToTheOneUsedLast()
    {
        var (vault, key) = Setup();
        // (unlocked with a folder in it, as the explorer is used: its list is laid out, so the templates it keeps for every
        // window are sealed here, not left tied to this test's thread)
        NativeUnlock.Unlock(vault, key, remember: false);
        using (var open = new NativeVault(vault.EncryptedFolder, key)) open.CreateDirectory("写真");
        try
        {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            var shown = new List<Explorer.VaultExplorerWindow>();
            window.ShowExplorerForTesting = explorer =>
            {
                shown.Add(explorer);
                // (shown without taking the focus, as the other explorer tests do)
                explorer.ShowActivated = false;
                explorer.Show();
                PumpUntil(() => explorer.RowsForTesting.Count > 0);
            };
            try
            {
                window.OpenExplorer(vault.Id);
                var first = Assert.Single(window.ExplorerWindows);
                var host = window.ExplorerHostForTesting;
                Assert.Same(first, Assert.Single(shown));
                var area = ModernChrome.WorkAreaOf(first);
                first.Width = 800;
                first.Height = 500;
                first.Left = area.Left + 40;
                first.Top = area.Top + 40;
                first.UpdateLayout();
                // A plain "開く": the same window, no other.
                window.OpenExplorer(vault.Id);
                Assert.Same(first, Assert.Single(window.ExplorerWindows));
                Assert.Single(shown);

                // "新しいウィンドウで開く": a second window, 24 px down and to the right of the first (inside the work area).
                window.OpenExplorer(vault.Id, newWindow: true);
                Assert.Equal(2, window.ExplorerWindows.Count);
                var second = window.ExplorerWindows[^1];
                Assert.NotSame(first, second);
                Assert.Equal(WindowStartupLocation.Manual, second.WindowStartupLocation);
                Assert.Equal((area.Left + 64, area.Top + 64, 800.0, 500.0), (second.Left, second.Top, second.Width, second.Height));

                // A plain "開く" goes to the one used last: the second, then the first once it is activated again.
                window.OpenExplorer(vault.Id);
                Assert.Equal(2, shown.Count);
                Assert.Same(second, window.ExplorerWindows[^1]);
                window.ExplorerActivated(first);
                Assert.Same(first, window.ExplorerWindows[^1]);

                // The settings' changes reach every explorer window, through the host they share (made with the first).
                Assert.NotNull(host);
                Assert.Same(host, window.ExplorerHostForTesting);

                // Closed, each leaves the list; the last one closed, the next "開く" opens a new window.
                second.Close();
                Assert.Same(first, Assert.Single(window.ExplorerWindows));
                first.Close();
                Assert.Empty(window.ExplorerWindows);
                Assert.Null(window.ExplorerHostForTesting);
                window.OpenExplorer(vault.Id);
                Assert.Equal(3, shown.Count);
                Assert.NotNull(window.ExplorerHostForTesting);
                Assert.NotSame(host, window.ExplorerHostForTesting);
            }
            finally
            {
                foreach (var explorer in window.ExplorerWindows.ToList()) explorer.Close();
                window.AllowClose = true;
                window.Close();
            }
        });
        }
        finally { NativeUnlock.Forget(vault); }
    }

    /// <summary>
    /// The lists of "全般" ("表示する言語" and the three of "通知領域アイコンの動作") are each as wide as their own choices
    /// need, and no wider (owner, 2026-12-05: as Windows 11's Settings, no empty room at their right; no longer one width
    /// for the three): the same width whatever is chosen (the box never grows or shrinks when another choice is picked),
    /// the widest choice still fitting it, in every language of the app and in both the Japanese and the English Windows'
    /// fonts. "使わない" is said without its old note in parentheses.
    /// </summary>
    [Fact]
    public void TheListsOfGeneralAreEachAsWideAsTheirOwnChoices()
    {
        Setup();
        OnSta(() =>
        {
            try
            {
                foreach (var (ui, _) in Loc.Languages.Where(language => language.Code.Length > 0))
                foreach (var font in new FontFamily?[] { null, new("Segoe UI Variable Text, Segoe UI") })
                {
                    Loc.SetForTesting(ui);
                    var window = NewWindow();
                    if (font is not null) window.FontFamily = font;
                    try
                    {
                        var page = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                        var pickers = All<ComboBox>(page).ToList();
                        var language = pickers.Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "LanguagePicker");
                        Assert.Equal(Loc.Languages.Count, language.Items.Count);
                        Assert.Equal(Loc.T("自動（Windows の設定）"), ((ComboBoxItem)language.Items[0]).Content);
                        Assert.Equal(Loc.Languages.Skip(1).Select(item => item.Name), language.Items.Cast<ComboBoxItem>().Skip(1).Select(item => (string)item.Content));
                        var trays = pickers.Where(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "TrayClickPicker").ToList();
                        Assert.Equal(3, trays.Count);
                        var shownWidths = new List<double>();
                        foreach (var picker in pickers)
                        {
                            Assert.IsType<FittedComboBox>(picker);
                            Assert.True(double.IsNaN(picker.Width) && picker.MinWidth == 0, "a list keeps no width of its own");
                            var widths = new List<double>();
                            foreach (var item in picker.Items.Cast<ComboBoxItem>().ToList())
                            {
                                picker.SelectedItem = item;
                                page.Measure(new Size(page.Width, double.PositiveInfinity));
                                page.Arrange(new Rect(page.DesiredSize));
                                page.UpdateLayout();
                                widths.Add(picker.ActualWidth);
                            }
                            // One width whatever is chosen.
                            Assert.All(widths, width => Assert.Equal(widths[0], width, 0.5));
                            // As wide as the widest choice's words need (with the box's padding and chevron), and no wider.
                            var widest = picker.Items.Cast<object>().Max(item => CryptDriveWindow.TextWidth(picker, item));
                            var chrome = picker.Padding.Left + 38 + picker.BorderThickness.Left + picker.BorderThickness.Right;
                            Assert.True(widths[0] + 0.5 >= widest + chrome - 2, $"{ui}: {widths[0]:0.0} DIP for {widest:0.0} DIP of words");
                            Assert.True(widths[0] <= widest + chrome + 24, $"{ui}: {widths[0]:0.0} DIP is wider than {widest:0.0} DIP of words need");
                            shownWidths.Add(widths[0]);
                        }
                        // (each its own width: the three lists of the notification-area icon are no longer made as wide as each other)
                        Assert.True(trays.Select(box => Math.Round(box.ActualWidth)).Distinct().Count() > 1, string.Join(", ", trays.Select(box => box.ActualWidth)));
                        Assert.Contains(trays.SelectMany(box => box.Items.Cast<ComboBoxItem>()), item => (string)item.Content == Loc.T("使わない"));
                        Assert.DoesNotContain(trays.SelectMany(box => box.Items.Cast<ComboBoxItem>()), item => ((string)item.Content).Contains('（'));
                        output.WriteLine($"{ui} {font?.Source ?? "(theme)"}: {string.Join(" / ", shownWidths.Select(width => width.ToString("0")))} DIP");
                    }
                    finally { window.AllowClose = true; window.Close(); }
                }
            }
            finally { Loc.SetForTesting(Loc.Source); }
        });
    }

    private static CryptDriveWindow NewWindow()
    {
        var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
        return window;
    }

    /// <summary>The page's height without the experimental features (folded away, and not in a release).</summary>
    private static double Height(StackPanel page, double width)
    {
        page.Measure(new Size(width, double.PositiveInfinity));
        var height = page.DesiredSize.Height;
        foreach (UIElement child in page.Children)
            if (VaultCatalog.ExperimentalFeatures && child is Border { Child: StackPanel stack } folded && stack.Children.Count > 0 && stack.Children[0] is ToggleButton)
                height -= folded.DesiredSize.Height + folded.Margin.Top + folded.Margin.Bottom;
        return height;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    private static string Words(Button button) => button.Content switch
    {
        string text => text,
        TextBlock textBlock => textBlock.Text,
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };

    /// <summary>
    /// Every page of the window fits its first size (the 567 px under the strip at the top) without scrolling, as the
    /// Microsoft Store's package shows them ("更新とバージョン情報" of the Store).
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EveryPageFitsTheWindowWithoutScrolling(bool store)
    {
        var (vault, key) = Setup();
        Windows.MsixPackage.KindForTesting.Value = store ? Windows.PackageKind.Store : Windows.PackageKind.None;
        Windows.StoreLicense.LicensedForTesting.Value = true;
        // (as a release shows the pages: without the experimental features)
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        try
        {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                Assert.NotNull(window.TryFindResource("AccentButtonStyle"));
                // What the page has of the window opened at its first size: below the strip at the top (and the layer's border).
                var viewport = CryptDriveWindow.DefaultHeight - CryptDriveWindow.HeaderHeight - 1;
                var heights = new List<string>();
                var problems = new List<string>();
                void Check(string name, CryptDriveWindow.Page page, double? limit = null)
                {
                    var content = window.BuildPageForTesting(page, CryptDriveWindow.DefaultWidth);
                    var width = content.Width + content.Margin.Left + content.Margin.Right;
                    var height = Height(content, width);
                    var max = limit ?? viewport;
                    heights.Add($"{name}: {height:0}");
                    if (height > max) problems.Add($"{name} is {height:0} px high, more than the {max:0} px shown (the parts: {string.Join(", ", content.Children.OfType<FrameworkElement>().Select(part => $"{part.GetType().Name} {part.DesiredSize.Height:0}"))})");
                }
                foreach (var unlocked in new[] { false, true })
                {
                    if (unlocked) NativeUnlock.Unlock(vault, key, remember: false);
                    var state = unlocked ? "unlocked" : "locked";
                    Check($"保管庫 ({state})", CryptDriveWindow.Page.Vaults);
                    var vaultsPage = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var texts = All<TextBlock>(vaultsPage).Select(block => block.Text).ToList();
                    // Upfront paid app (no trial bar, no in-app purchase button, no fixed price: T0-7).
                    Assert.DoesNotContain("Microsoft Store で製品版を購入する", texts);
                    Assert.DoesNotContain(texts, text => text.Contains('¥') || text.Contains("$29.99"));
                }
                Check("アカウント", CryptDriveWindow.Page.Account);
                Check("新しい保管庫を作成", CryptDriveWindow.Page.CreateVault);
                Check("既存の保管庫を取り込み", CryptDriveWindow.Page.AddVault);
                Check("全般", CryptDriveWindow.Page.General);
                Check("更新", CryptDriveWindow.Page.Updates);
                Check("このアプリについて", CryptDriveWindow.Page.About);
                // Updates are Store-only (Velopack removed): always shows the Microsoft Store update card.
                var updates = All<TextBlock>(window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth)).Select(block => block.Text).ToList();
                Assert.Contains("更新は Microsoft Store から自動で配信されます。", updates);
                Assert.Contains("Microsoft Store で確認", updates);
                Assert.DoesNotContain(updates, text => text.Contains("自動でインストール"));
                var updateToggles = All<System.Windows.Controls.Primitives.ToggleButton>(window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth));
                if (store) Assert.Empty(updateToggles);
                else Assert.All(updateToggles, toggle => Assert.Equal("StoreUpdatePreviewToggle", System.Windows.Automation.AutomationProperties.GetAutomationId(toggle)));
                var updateButtons = All<Button>(window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth)).Select(Words).ToList();
                if (store) Assert.Contains("更新を確認", updateButtons);
                else Assert.DoesNotContain("更新を確認", updateButtons);
                // "アカウント" is a page of its own; locking every vault is at the top of "保管庫".
                Assert.Contains("すべての保管庫をロックする", All<Button>(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth)).Select(Words));
                Assert.DoesNotContain("すべての保管庫をロックする", All<Button>(window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth)).Select(Words));
                // Signed out (no Google API client registered either): "アカウント" with the sign-in form, and the
                // pages that lead there, fit as well.
                Google.GoogleAccount.SignedInForTesting.Value = null;
                Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
                try
                {
                    Assert.False(Google.GoogleAccount.IsSignedIn);
                    Check("保管庫 (signed out)", CryptDriveWindow.Page.Vaults);
                    // Signed-out Account embeds the in-app visual API setup wizard with 310 px full-window screenshots,
                    // which intentionally scrolls inside the page ScrollViewer while staying compact overall.
                    Check("アカウント (signed out)", CryptDriveWindow.Page.Account, limit: 900);
                    Check("新しい保管庫を作成 (signed out)", CryptDriveWindow.Page.CreateVault);
                    // Signed-out AddVault places SignInRedirectCard above both disabled import cards (live UI uses the
                    // 480 DIP login gate or AddVaultScroll), while signed-in AddVault fits well within the 567 px viewport.
                    Check("既存の保管庫を取り込み (signed out)", CryptDriveWindow.Page.AddVault, limit: 650);
                }
                finally
                {
                    Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
                    Google.GoogleAuth.ClientFileForTesting.Value = null;
                }
                output.WriteLine($"store: {store}, viewport: {viewport:0}");
                foreach (var line in heights) output.WriteLine(line);
                Assert.True(problems.Count == 0, string.Join("\n", problems.Concat(heights)));
            }
            finally
            {
                NativeUnlock.Forget(vault);
                window.AllowClose = true;
                window.Close();
            }
        });
        }
        finally
        {
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Windows.MsixPackage.KindForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            Reset();
        }
    }

    /// <summary>
    /// Every main page of the window fits its default viewport without scrolling in all 12 supported languages.
    /// </summary>
    [Fact]
    public void EveryPageFitsTheWindowWithoutScrollingInEveryLanguage()
    {
        var (vault, key) = Setup();
        Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.Store;
        Windows.StoreLicense.LicensedForTesting.Value = true;
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        try
        {
            OnSta(() =>
            {
                var problems = new List<string>();
                var maxByPage = new Dictionary<string, (double Height, string Lang)>(StringComparer.Ordinal);
                var viewport = CryptDriveWindow.DefaultHeight - CryptDriveWindow.HeaderHeight - 1;
                try
                {
                    foreach (var (code, _) in Loc.Languages.Where(l => l.Code.Length > 0))
                    {
                        Loc.SetForTesting(code);
                        var window = NewWindow();
                        try
                        {
                            void Check(string name, CryptDriveWindow.Page page, double? limit = null)
                            {
                                var content = window.BuildPageForTesting(page, CryptDriveWindow.DefaultWidth);
                                var width = content.Width + content.Margin.Left + content.Margin.Right;
                                var height = Height(content, width);
                                if (!maxByPage.TryGetValue(name, out var prev) || height > prev.Height)
                                    maxByPage[name] = (height, code);
                                var max = limit ?? viewport;
                                if (height > max)
                                    problems.Add($"[{code}] {name} is {height:0} px high, more than {max:0} px");
                            }

                            NativeUnlock.Forget(vault);
                            Check("Vaults (locked)", CryptDriveWindow.Page.Vaults);
                            NativeUnlock.Unlock(vault, key, remember: false);
                            Check("Vaults (unlocked)", CryptDriveWindow.Page.Vaults);
                            Check("Account", CryptDriveWindow.Page.Account);
                            Check("CreateVault", CryptDriveWindow.Page.CreateVault);
                            Check("AddVault", CryptDriveWindow.Page.AddVault);
                            Check("General", CryptDriveWindow.Page.General);
                            Check("Updates", CryptDriveWindow.Page.Updates);
                            Check("About", CryptDriveWindow.Page.About);

                            Google.GoogleAccount.SignedInForTesting.Value = null;
                            Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
                            try
                            {
                                Check("Vaults (signed out)", CryptDriveWindow.Page.Vaults);
                                Check("Account (signed out)", CryptDriveWindow.Page.Account, limit: 900);
                                Check("CreateVault (signed out)", CryptDriveWindow.Page.CreateVault);
                                // Signed-out AddVault places SignInRedirectCard above both disabled import cards (up to ~613 px in de).
                                Check("AddVault (signed out)", CryptDriveWindow.Page.AddVault, limit: 650);
                            }
                            finally
                            {
                                Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
                                Google.GoogleAuth.ClientFileForTesting.Value = null;
                            }
                        }
                        finally
                        {
                            NativeUnlock.Forget(vault);
                            window.AllowClose = true;
                            window.Close();
                        }
                    }
                    foreach (var (name, peak) in maxByPage)
                        output.WriteLine($"max {name}: {peak.Height:0.0} DIP ({peak.Lang})");
                    Assert.True(problems.Count == 0, string.Join("\n", problems));
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                }
            });
        }
        finally
        {
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Windows.MsixPackage.KindForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            Reset();
        }
    }

    /// <summary>
    /// Every page in trial mode (<see cref="Windows.StoreLicense.IsLicensed"/> == false, both with and without a
    /// verified Google API client) fits the window's default viewport without scrolling.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void EveryTrialPageFitsTheWindowWithoutScrolling(bool hasClient)
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, $"trial-settings-{hasClient}.json");
        new AppSettings().Save();
        var clientJson = Path.Combine(_root, "trial-google-client.json");
        if (hasClient)
            File.WriteAllText(clientJson, """{"installed":{"client_id":"123.apps.googleusercontent.com","project_id":"demo-proj","client_secret":"secret"}}""");
        Google.GoogleAuth.ClientFileForTesting.Value = hasClient ? clientJson : Path.Combine(_root, "missing-client.json");
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAccounts.ForTesting.Value = new Google.GoogleAccountRegistry(null, null);
        Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.Store;
        Windows.StoreLicense.LicensedForTesting.Value = false;
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var viewport = CryptDriveWindow.DefaultHeight - CryptDriveWindow.HeaderHeight - 1;
                    var heights = new List<string>();
                    var problems = new List<string>();
                    void Check(string name, CryptDriveWindow.Page page)
                    {
                        var content = window.BuildPageForTesting(page, CryptDriveWindow.DefaultWidth);
                        var width = content.Width + content.Margin.Left + content.Margin.Right;
                        var height = Height(content, width);
                        heights.Add($"{name}: {height:0} (inner width: {content.Width:0})");
                        if (height > viewport)
                            problems.Add($"{name} is {height:0} px high, more than the {viewport:0} px shown (the parts: {string.Join(", ", content.Children.OfType<FrameworkElement>().Select(part => $"{part.GetType().Name} {part.DesiredSize.Height:0}"))})");
                    }

                    Check("保管庫 (trial)", CryptDriveWindow.Page.Vaults);
                    Check("アカウント (trial)", CryptDriveWindow.Page.Account);
                    Check("全般 (trial)", CryptDriveWindow.Page.General);
                    Check("更新 (trial)", CryptDriveWindow.Page.Updates);
                    Check("このアプリについて (trial)", CryptDriveWindow.Page.About);

                    output.WriteLine($"hasClient: {hasClient}, viewport: {viewport:0}");
                    foreach (var line in heights) output.WriteLine(line);
                    Assert.True(problems.Count == 0, string.Join("\n", problems.Concat(heights)));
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
            Windows.MsixPackage.KindForTesting.Value = null;
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Google.GoogleAuth.ClientFileForTesting.Value = null;
            Google.GoogleAccounts.ForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            Reset();
        }
    }

    [Fact]
    public void TheVaultsButtonsKeepTheirPlacesAndSayWhyTheyAreGreyedOut()
    {
        var (vault, key) = Setup();
        try
        {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                List<Button> Buttons(CryptDriveWindow.Page page) =>
                    All<Button>(window.BuildPageForTesting(page, CryptDriveWindow.DefaultWidth))
                        .Where(button => Words(button) is "CryptDriveで開く" or "エクスプローラーで開く" or "解錠する" or "ロックする" or "設定").ToList();
                var accent = window.TryFindResource("AccentButtonStyle");
                string Glyph(Button button) => ((TextBlock)((StackPanel)button.Content).Children[0]).Text;

                // Locked: "解錠する" (the open padlock) leads in the accent colour; the two ways to open it are there but
                // greyed out (not in the accent colour), saying to unlock first.
                var locked = Buttons(CryptDriveWindow.Page.Vaults);
                Assert.Equal(["解錠する", "CryptDriveで開く", "エクスプローラーで開く", "設定"], locked.Select(Words));
                Assert.Equal(CryptDriveWindow.LockButtonWidth, locked[0].MinWidth);
                Assert.True(locked[0].IsEnabled);
                Assert.Same(accent, locked[0].Style);
                Assert.Equal("\uE785", Glyph(locked[0]));
                foreach (var open in locked.Skip(1).Take(2))
                {
                    Assert.False(open.IsEnabled);
                    Assert.NotSame(accent, open.Style);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, open.Opacity);
                    // (dimmed once: its words keep the normal text colour, not the theme's faint disabled one as well)
                    Assert.Equal(window.TryFindResource("TextFillColorPrimaryBrush"), open.Foreground);
                    Assert.True(ToolTipService.GetShowOnDisabled(open));
                    Assert.Equal("先に「解錠する」を押すと開けます", open.ToolTip);
                }

                // Unlocked: "ロックする" (the closed padlock) takes the place of "解錠する", as wide; "CryptDriveで開く" is in
                // the accent colour, then Explorer, then "設定": every button stays where it was.
                NativeUnlock.Unlock(vault, key, remember: false);
                var unlocked = Buttons(CryptDriveWindow.Page.Vaults);
                Assert.Equal(["ロックする", "CryptDriveで開く", "エクスプローラーで開く", "設定"], unlocked.Select(Words));
                Assert.Equal("\uE72E", Glyph(unlocked[0]));
                Assert.NotSame(accent, unlocked[0].Style);
                Assert.Equal(CryptDriveWindow.LockButtonWidth, unlocked[0].MinWidth);
                // (not connected to Explorer yet in the test: both ways of opening it wait for the connection together,
                // greyed out with the same words, and neither is in the accent colour yet: the one rule of OpenProblem)
                foreach (var open in unlocked.Skip(1).Take(2))
                {
                    Assert.False(open.IsEnabled);
                    Assert.Equal(CryptDriveWindow.PreparingConnection, open.ToolTip);
                }
                Assert.NotSame(accent, unlocked[1].Style);

                NativeUnlock.Lock(vault);

                // "保管庫" groups the vaults under the Google account (its address in the group's header). The account's
                // space, its ⋯ menu and signing out are on "アカウント", not here.
                var list = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                // (the address as it is, never in brackets)
                Assert.Contains("Google ドライブ · someone@example.com", All<TextBlock>(list).Select(block => block.Text));
                Assert.DoesNotContain(All<TextBlock>(list), block => block.Text.Contains("（someone@example.com"));
                Assert.DoesNotContain(All<Button>(list), button => Words(button) is "ログアウトする" or "ログアウト…");
                Assert.DoesNotContain(All<Button>(list), button => System.Windows.Automation.AutomationProperties.GetName(button) == "アカウントの操作");
                Assert.Empty(All<ProgressBar>(list));
                // (案A: the group's key is the account's own, "gdrive:" and its address)
                var group = All<Border>(list).Single(border => border.Tag is string key && key == CryptDriveWindow.AccountKey("someone@example.com"));
                Assert.Contains(All<Border>(group), card => card.Tag is string id && id == vault.Id);
                Assert.Contains(All<TextBlock>(group), block => block.Text == "Google ドライブ · someone@example.com");
                // The bar at the top: "すべての保管庫をロックする" on the left (for every account; nothing to lock now: greyed
                // out, saying so), "既存の保管庫を取り込み" and "保管庫を新規作成" on the right, above the groups.
                Assert.DoesNotContain(All<Button>(group), button => Words(button) is "保管庫を新規作成" or "既存の保管庫を取り込み" or "すべての保管庫をロックする");
                var top = list.Children.OfType<Grid>().Single(grid => System.Windows.Automation.AutomationProperties.GetAutomationId(grid) == "VaultTopButtons");
                // ("既存の保管庫を取り込み" first, "保管庫を新規作成" at the far right)
                Assert.Equal(["すべての保管庫をロックする", "既存の保管庫を取り込み", "保管庫を新規作成"], All<Button>(top).Select(Words));
                // The account's header has no tooltip (a large one hid the vaults' cards; it is said on "アカウント").
                Assert.All(All<TextBlock>(group).Where(block => block.Text == "Google ドライブ · someone@example.com"), block => Assert.Null(block.ToolTip));
                var lockAll = All<Button>(top).Single(button => Words(button) == "すべての保管庫をロックする");
                Assert.Equal((0, HorizontalAlignment.Left), (Grid.GetColumn(lockAll), lockAll.HorizontalAlignment));
                var adding = top.Children.OfType<WrapPanel>().Single(panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "VaultAddButtons");
                Assert.Equal((0, 1, HorizontalAlignment.Right), (Grid.GetRow(adding), Grid.GetColumn(adding), adding.HorizontalAlignment));
                Assert.False(lockAll.IsEnabled);
                Assert.Equal(CryptDriveWindow.NothingToLock, lockAll.ToolTip);
                Assert.True(list.Children.IndexOf(top) < list.Children.IndexOf(group));
                // The pages they open start with the account (signed in: chosen already), every account signed in, and
                // "別の Google アカウントを追加・管理…" that opens "アカウント".
                foreach (var adder in new[] { CryptDriveWindow.Page.CreateVault, CryptDriveWindow.Page.AddVault })
                {
                    var choice = All<ComboBox>(window.BuildPageForTesting(adder, CryptDriveWindow.DefaultWidth)).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "CloudAccount");
                    Assert.Equal(0, choice.SelectedIndex);
                    Assert.Equal("Google ドライブ · someone@example.com", choice.SelectedItem?.ToString());
                    Assert.Equal(["Google ドライブ · someone@example.com", "別の Google アカウントを追加・管理…"], choice.Items.Cast<object>().Select(item => item.ToString()));
                }

                // The card is the same compact card always: no › to unfold it and no settings inside it, and one switch
                // only, "このPCで自動解錠する" (a vault is always in Windows Explorer while it is unlocked: no switch for that).
                var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var card = All<Border>(page).First(border => border.Tag is string id && id == vault.Id);
                // Locked, the card still says where the vault's folder is on this PC (quieter, Explorer hiding it then),
                // so the card keeps its height; a right click on it opens no menu (copying the path is not offered).
                var lockedPath = All<TextBlock>(card).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "VaultSyncFolder");
                Assert.Equal(vault.SyncFolder, lockedPath.Text);
                Assert.Equal(0.55, lockedPath.Opacity);
                Assert.Equal(TextTrimming.CharacterEllipsis, lockedPath.TextTrimming);
                Assert.Contains("エクスプローラーから隠されます", (string)lockedPath.ToolTip);
                Assert.Null(lockedPath.ContextMenu);
                Assert.DoesNotContain(All<TextBlock>(card), block => block.RenderTransform is System.Windows.Media.RotateTransform);
                Assert.DoesNotContain(All<Button>(card), button => System.Windows.Automation.AutomationProperties.GetName(button) is "設定を開く" or "設定を閉じる");
                Assert.DoesNotContain(All<TextBlock>(card), block => block.Text is "保管庫フォルダー名" or "一覧から削除（Google ドライブには残す）");
                var cardRows = ((Grid)card.Child).Children.OfType<StackPanel>().First(panel => Grid.GetRow(panel) == 1);
                var switches = cardRows.Children.OfType<Grid>().Where(row => All<ToggleButton>(row).Any(toggle => toggle is not CheckBox)).ToList();
                Assert.Single(switches);
                Assert.Contains(All<TextBlock>(switches[0]), block => block.Text == "このPCで自動解錠する");
                Assert.DoesNotContain(All<TextBlock>(page), block => block.Text.Contains("このPCのエクスプローラーに表示する"));
                // The machine's Credential Manager is on "全般" (it holds the keys of every vault), not in a vault's card;
                // "全般" has no "registry" reset any more.
                Assert.DoesNotContain("資格情報マネージャーを開く", All<Button>(page).Select(Words));
                var general = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                Assert.Contains("資格情報マネージャーを開く", All<Button>(general).Select(Words));
                Assert.DoesNotContain(All<TextBlock>(general), block => block.Text.Contains("レジストリ"));
                Assert.DoesNotContain("すべて解除する", All<Button>(general).Select(Words));
                // "通知領域アイコンの動作": each of the three lists as wide as its own choices need (owner, 2026-12-05: no
                // longer one width for the three, and no 280 DIP floor; TheListsOfGeneralAreEachAsWideAsTheirOwnChoices).
                var clicks = All<ComboBox>(general).Where(box => box.Items.OfType<ComboBoxItem>().Any(item => item.Tag is Windows.TrayClickAction)).ToList();
                Assert.Equal(3, clicks.Count);
                Assert.All(clicks, box => Assert.IsType<FittedComboBox>(box));
                Assert.All(clicks, box => Assert.Equal(0, box.MinWidth));

                // Locked, the card's "このPCで自動解錠する" is greyed out (changed only while unlocked) and still shows the setting.
                var lockedSwitch = All<ToggleButton>(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth))
                    .Single(toggle => System.Windows.Automation.AutomationProperties.GetAutomationId(toggle) == "AutoUnlockSwitch");
                Assert.False(lockedSwitch.IsEnabled);
                Assert.False(lockedSwitch.IsChecked);
                Assert.Equal("保管庫を解錠すると変更できます", lockedSwitch.ToolTip);

                // "設定" opens the vault's settings in a window of their own: "保管庫の設定" as its heading, then one framed
                // sheet for the one vault (its name large at the top with its state and "名前を変更する…", where it is one
                // line each, then two slim cards inside the frame); "閉じる" at the bottom. Deleting is a plain row: only
                // its button is red. The window is lower than CryptDrive's own.
                var prevDriverInstalled = Windows.DokanUsbDriveProvider.DriverInstalledForTesting.Value;
                Windows.DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
                Window? dialog = null;
                try
                {
                    dialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    Assert.Equal("保管庫の設定 - CryptDrive", dialog.Title);
                    Assert.Equal(CryptDriveWindow.VaultSettingsWidth, dialog.Width);
                    Assert.InRange(dialog.Width, 620, 660);
                    var scroller = All<ScrollViewer>(dialog).Single(scroll => System.Windows.Automation.AutomationProperties.GetAutomationId(scroll) == "VaultSettingsScroll");
                    // (the sheet makes room for the scroll bar while it shows: it never touches it)
                    Assert.Equal(new Thickness(0), ((FrameworkElement)scroller.Content).Margin);
                    Assert.Equal(new Thickness(0, 0, CryptDriveWindow.VaultSettingsScrollGap, 0), CryptDriveWindow.VaultSettingsInnerMargin(true));
                    Assert.True(CryptDriveWindow.VaultSettingsScrollGap >= 12);
                    var texts = All<TextBlock>(dialog).Select(block => block.Text).ToList();
                    Assert.Contains("保管庫の設定", texts);
                    Assert.DoesNotContain("「CryptDrive」の設定", texts);
                    foreach (var gone in new[] { "保管庫の情報", "基本設定", "セキュリティ", "削除・危険な操作" })
                        Assert.DoesNotContain(gone, texts);
                    foreach (var heading in new[] { "パスワード", "回復キー", "一覧から削除（Google ドライブには残す）", "保管庫の削除（Google ドライブのごみ箱へ移動）" })
                        Assert.Contains(heading, texts);
                    Assert.DoesNotContain("保管庫の名前", texts);
                    // Everything is in one frame: which vault at its top (the name large, its state, renaming it), then the rest.
                    var sheet = All<Border>(dialog).Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "VaultSettingsSheet");
                    var name = All<TextBlock>(sheet).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "VaultSettingsName");
                    Assert.Equal("CryptDrive", name.Text);
                    Assert.True(name.FontSize >= 16);
                    Assert.Contains(All<TextBlock>(sheet), block => block.Text == "ロック中");
                    var rename = All<Button>(sheet).Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "RenameVaultButton");
                    Assert.Equal("名前を変更する…", Words(rename));
                    Assert.Equal("Google ドライブに作成される保管庫フォルダーの名前です。", rename.ToolTip);
                    Assert.Same(name.Parent is FrameworkElement who ? who.Parent : null, rename.Parent);
                    foreach (var id in new[] { "VaultSettingsSecurity", "VaultSettingsDanger" })
                        Assert.Contains(All<Border>(sheet), border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == id);
                    // The sheet's buttons on the right are as wide as each other (as Windows 11's Settings), as wide as the
                    // widest of them, their words in their middle.
                    var sheetButtons = All<Button>(sheet).Where(button => Words(button) is "名前を変更する…" or "パスワードを変更する…" or "回復キーを表示する…" or "一覧から削除する…" or "保管庫を削除する…").ToList();
                    Assert.Equal(5, sheetButtons.Count);
                    Assert.Single(sheetButtons.Select(button => button.MinWidth).Distinct());
                    Assert.True(sheetButtons[0].MinWidth >= sheetButtons.Max(button => CryptDriveWindow.NaturalWidth(button)) - 0.5);
                    Assert.All(sheetButtons, button => Assert.Equal(HorizontalAlignment.Center, button.HorizontalContentAlignment));
                    // (one line is always reserved for DangerTransferNote as Visibility.Hidden when idle so SizeToContent.Height never jumps)
                    var idleNote = All<TextBlock>(sheet).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "DangerTransferNote");
                    Assert.Equal(Visibility.Hidden, idleNote.Visibility);
                    // Fits within a 16:9 1920x1080 @ 150% work area (672 - 32 = 640 DIP) without clipping.
                    var content = (FrameworkElement)dialog.Content;
                    content.Measure(new Size(dialog.Width, double.PositiveInfinity));
                    Assert.True(content.DesiredSize.Height <= 640, $"the vault's settings are {content.DesiredSize.Height:0} px high");
                    // (and in one line: "名前を変更する…" at the top ends where the cards' buttons below it end)
                    content.Arrange(new Rect(content.DesiredSize));
                    var edges = sheetButtons.Select(button => button.TranslatePoint(new Point(button.ActualWidth, 0), sheet).X).ToList();
                    Assert.True(edges.Max() - edges.Min() < 1, string.Join(", ", edges.Select(edge => edge.ToString("0.0"))));
                    var widths = sheetButtons.Select(button => button.ActualWidth).ToList();
                    Assert.True(widths.Max() - widths.Min() < 1, string.Join(", ", widths.Select(width => width.ToString("0.0"))));
                    // (the password is asked every time: the row never says it can be shown without one)
                    Assert.DoesNotContain(texts, text => text.Contains("パスワードなしで表示"));
                    // Where it is: plain words (no text box: a click shows no caret or underline, nothing is selected),
                    // cut with … when long; a right click on them opens no menu (copying a path is not offered).
                    TextBlock InfoBlock(string id) => All<TextBlock>(dialog).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == id);
                    string Info(string id) => InfoBlock(id).Text;
                    Assert.DoesNotContain(All<TextBox>(dialog), box => System.Windows.Automation.AutomationProperties.GetAutomationId(box).StartsWith("VaultInfo", StringComparison.Ordinal));
                    Assert.Equal("Google ドライブ · someone@example.com", Info("VaultInfoAccount"));
                    Assert.Equal("/My Drive/CryptDrive/CryptDrive", Info("VaultInfoDrivePath"));
                    Assert.Equal(vault.SyncFolder, Info("VaultInfoSyncFolder"));
                    foreach (var id in new[] { "VaultInfoAccount", "VaultInfoDrivePath", "VaultInfoSyncFolder" })
                        Assert.Equal(TextTrimming.CharacterEllipsis, InfoBlock(id).TextTrimming);
                    foreach (var id in new[] { "VaultInfoAccount", "VaultInfoDrivePath", "VaultInfoSyncFolder" })
                        Assert.Null(InfoBlock(id).ContextMenu);
                    // Plain words that do not react to the pointer at all (owner, 2026-12-05): no tooltip, not hit, nor the
                    // lines around them and the state's badge.
                    foreach (var id in new[] { "VaultInfoAccount", "VaultInfoDrivePath", "VaultInfoSyncFolder" })
                        Assert.True(InfoBlock(id).ToolTip is null && !InfoBlock(id).IsHitTestVisible, id);
                    Assert.False(ById<Grid>(dialog, "VaultSettingsInfo").IsHitTestVisible);
                    Assert.False(ById<Border>(dialog, "VaultStateBadge").IsHitTestVisible);
                    // What deleting does is said in the dialog that asks: Drive's trash, and everything of this PC.
                    var explanation = CryptDriveWindow.DeleteVaultExplanation(vault);
                    Assert.Contains("30日以内であれば復元でき、30日後に Google ドライブの仕様により自動削除されます", explanation);
                    Assert.Contains(vault.SyncFolder, explanation);
                    Assert.Contains("すべて削除します", explanation);
                    Assert.Contains("完了するまで、削除できません", explanation);
                    Assert.DoesNotContain("残ります", explanation);
                    Assert.Equal("「CryptDrive」を削除しますか？\n（Google ドライブのごみ箱へ移動）", CryptDriveWindow.DeleteVaultQuestion("CryptDrive"));
                    // No red card: the danger rows sit in the same plain card as any other, and only the delete button is red.
                    var removeButton = All<Button>(dialog).Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "RemoveVaultButton");
                    var deleteButton = All<Button>(dialog).Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "DeleteVaultButton");
                    static Border CardOf(DependencyObject element)
                    {
                        for (var node = LogicalTreeHelper.GetParent(element); node is not null; node = LogicalTreeHelper.GetParent(node))
                            if (node is Border border && border.Child is StackPanel) return border;
                        throw new InvalidOperationException("no card");
                    }
                    Assert.Same(CardOf(deleteButton), CardOf(removeButton));
                    foreach (var border in All<Border>(dialog))
                        if (border.Background is SolidColorBrush { Color: var tint })
                            Assert.False(tint.R == CryptDriveWindow.DangerColor.R && tint.G == CryptDriveWindow.DangerColor.G && tint.B == CryptDriveWindow.DangerColor.B, "a red card");
                    Assert.NotEqual(CryptDriveWindow.DangerColor, (removeButton.Background as SolidColorBrush)?.Color);
                    Assert.DoesNotContain(All<TextBlock>(dialog), block => block.ReadLocalValue(TextBlock.ForegroundProperty) is SolidColorBrush { Color: var color } && color == CryptDriveWindow.DangerColor);
                    Assert.True(removeButton.IsEnabled);
                    Assert.True(deleteButton.IsEnabled);
                    // Headless as every window of CryptDrive's: no OS title bar, a strip with × only (a dialog is not resized).
                    Assert.NotNull(System.Windows.Shell.WindowChrome.GetWindowChrome(dialog));
                    var captions = All<StackPanel>(dialog).Single(panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "DialogCaptionButtons");
                    Assert.Equal(["閉じる"], All<Button>(captions).Select(button => System.Windows.Automation.AutomationProperties.GetName(button)));
                    var settingsButtons = All<Button>(dialog).Where(button => !System.Windows.Shell.WindowChrome.GetIsHitTestVisibleInChrome(button) && Words(button) != "OK（設定を適用）" && System.Windows.Automation.AutomationProperties.GetAutomationId(button) != "PanelCloseButton").ToList();
                    var words = settingsButtons.Select(Words).ToList();
                    Assert.Equal(["名前を変更する…", "パスワードを変更する…", "回復キーを表示する…", "一覧から削除する…", "保管庫を削除する…"], words);
                    // (buttons of a normal, easy-to-press size; deleting in the danger colour)
                    Assert.All(settingsButtons, button => Assert.True(button.Padding.Top >= 6, Words(button)));
                    // Deleting does not look like the main button: the theme's usual background and outline, only its
                    // words red (quietly: the light or the dark look's red); a faint red wash under the pointer only.
                    var delete = All<Button>(dialog).Single(button => Words(button) == "保管庫を削除する…");
                    Assert.Equal(DependencyProperty.UnsetValue, delete.ReadLocalValue(Control.BackgroundProperty));
                    Assert.Equal(DependencyProperty.UnsetValue, delete.ReadLocalValue(Control.BorderBrushProperty));
                    Assert.Equal(CryptDriveWindow.DangerTextColor(ModernChrome.IsDark()), ((SolidColorBrush)delete.Foreground).Color);
                    Assert.NotEqual(Brushes.White, delete.Foreground);
                    var hover = (SolidColorBrush)delete.Resources["ButtonBackgroundPointerOver"];
                    Assert.InRange(hover.Color.A, 0x10, 0x40);
                    Assert.InRange(((SolidColorBrush)delete.Resources["ButtonBackgroundPressed"]).Color.A, hover.Color.A, 0x50);
                    Assert.Equal(System.Windows.Media.Color.FromRgb(0xF8, 0x71, 0x71), CryptDriveWindow.DangerTextColor(dark: true));
                    Assert.Equal(CryptDriveWindow.DangerColor, CryptDriveWindow.DangerTextColor(dark: false));
                    Assert.Contains(All<Button>(dialog), button => button.Content as string == "OK（設定を適用）");
                    var panelCloseButton = All<Button>(dialog).Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "PanelCloseButton");
                    Assert.Equal("閉じる", panelCloseButton.Content as string);
                    Assert.Equal(Dock.Left, DockPanel.GetDock(panelCloseButton));

                    // A new name shows at once at the top of the sheet and in the window's title; unlocked, the state says so.
                    (AppSettings.Load() with { Vaults = [vault with { Name = "仕事" }] }).Save();
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.ApplySettings();
                    Assert.Equal("保管庫の設定 - 仕事", dialog.Title);
                    Assert.Contains(All<TextBlock>(dialog), block => block.Text == "仕事" && System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "VaultSettingsName");
                    Assert.Contains(All<TextBlock>(dialog), block => block.Text == "解錠中");
                    NativeUnlock.Lock(vault);

                    // Bottom-left "閉じる" closes the dialog without mutating settings.
                    var closed = false;
                    dialog.Closed += (_, _) => closed = true;
                    var beforeSettings = AppSettings.Load().Vaults.Single(v => v.Id == vault.Id);
                    panelCloseButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.True(closed);
                    Assert.Equal(beforeSettings, AppSettings.Load().Vaults.Single(v => v.Id == vault.Id));
                }
                finally
                {
                    Windows.DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriverInstalled;
                    window.CloseVaultSettingsForTesting();
                    (AppSettings.Load() with { Vaults = [vault] }).Save();
                }
                Assert.Null(window.BuildVaultSettingsWindow("no-such-vault"));
            }
            finally
            {
                NativeUnlock.Forget(vault);
                window.AllowClose = true;
                window.Close();
            }
        });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// An unlocked vault in Explorer: "使用中（…）" on one line, its folder on this PC on a line of its own under it (never
    /// broken in the middle: shortened with … when narrow, the whole path on the pointer).
    /// </summary>
    [Fact]
    public void AVaultInUseShowsItsFolderOnALineOfItsOwn()
    {
        var (vault, key) = Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                NativeUnlock.Unlock(vault, key, remember: false);
                Directory.CreateDirectory(vault.SyncFolder);
                // (never started: nothing is registered with Windows)
                using var provider = new Windows.CloudFilesProvider(vault.SyncFolder, new NativeVaultBackend(new NativeVault(vault.EncryptedFolder, key)));
                var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { ThemeMode = ThemeMode.Light };
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var texts = All<TextBlock>(page).ToList();
                    var state = texts.Single(block => block.Text.StartsWith("使用中", StringComparison.Ordinal));
                    Assert.Equal("使用中（エクスプローラーの左側に「CryptDrive」として表示しています）", state.Text);
                    Assert.DoesNotContain(vault.SyncFolder, state.Text);
                    var path = texts.Single(block => block.Text == vault.SyncFolder);
                    Assert.Same(state.Parent, path.Parent);
                    Assert.Equal(Grid.GetRow(state) + 1, Grid.GetRow(path));
                    Assert.Equal(Grid.GetColumn(state), Grid.GetColumn(path));
                    Assert.Equal(TextWrapping.NoWrap, path.TextWrapping);
                    Assert.Equal(TextTrimming.CharacterEllipsis, path.TextTrimming);
                    Assert.Equal(vault.SyncFolder, path.ToolTip);
                    Assert.True(path.Opacity < 1);
                    // "エクスプローラーで開く" works at once (the Explorer folder is connected).
                    Assert.True(All<Button>(page).Single(button => Words(button) == "エクスプローラーで開く").IsEnabled);
                }
                finally
                {
                    NativeUnlock.Forget(vault);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// "新しい保管庫を作成" is three steps (① 名前 → ② 保存先 → ③ パスワード), one shown at a time; the
    /// name is "保管庫" at first and the place is "/My Drive/CryptDrive/保管庫" with 2 location radios and "変更…".
    /// "既存の保管庫を取り込み" has the target account above both cards, both card buttons in accent blue,
    /// bottom-left standard gray "閉じる", and the notes bar below.
    /// </summary>
    [Fact]
    public void TheNewVaultWizardAndTheImportPageAreLaidOutInSteps()
    {
        Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var create = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    var steps = All<StackPanel>(create).Single(panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "CreateVaultSteps");
                    Assert.Equal(["① 名前", "② 保存先", "③ パスワード"], steps.Children.OfType<TextBlock>().Where(block => block.Text.Length > 1).Select(block => block.Text));
                    var name = All<TextBox>(create).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "VaultName");
                    // (the list has "CryptDrive" already: the default name is free)
                    Assert.Equal("保管庫", name.Text);
                    var place = All<TextBlock>(create).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "VaultLocation");
                    Assert.Equal("/My Drive/CryptDrive/保管庫", place.Text);
                    name.Text = "仕事";
                    Assert.Equal("/My Drive/CryptDrive/仕事", place.Text);
                    Assert.Equal("保管庫フォルダー名", CryptDriveWindow.VaultFolderNameLabel);
                    Assert.Equal("保管庫フォルダー名", System.Windows.Automation.AutomationProperties.GetName(name));
                    Assert.Contains(All<Button>(create), button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == "ChangeVaultLocation");
                    Assert.Contains(All<ComboBox>(create), box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "CloudAccount");
                    Assert.Empty(All<RadioButton>(create));
                    // Step 1 shown; destination (step 2) and password + options (step 3) stay Hidden (reserving height) and disabled.
                    var password = All<FrameworkElement>(create).First(element => element is SecretBox);
                    var step3Panel = (FrameworkElement)password.Parent;
                    Assert.Equal(Visibility.Hidden, step3Panel.Visibility);
                    Assert.False(step3Panel.IsEnabled);
                    Assert.False(step3Panel.IsHitTestVisible);
                    var next1 = ById<Button>(create, "CreateVaultNext1");
                    var next2 = ById<Button>(create, "CreateVaultNext2");
                    var createBtn = ById<Button>(create, "CreateVaultCreate");
                    var accentStyle = window.TryFindResource("AccentButtonStyle");
                    Assert.True(next1.IsEnabled);
                    Assert.Same(accentStyle, next1.Style);
                    name.Text = "a/b";
                    // (a button that cannot be pressed is never blue)
                    Assert.False(next1.IsEnabled);
                    Assert.NotSame(accentStyle, next1.Style);
                    name.Text = "仕事";
                    Assert.Same(accentStyle, next1.Style);
                    // Step 2: destination & account -> "次へ" enabled and accent blue.
                    Press(next1);
                    Assert.True(next2.IsEnabled);
                    Assert.Same(accentStyle, next2.Style);
                    // Step 3: password + options -> "作成する" stays plain gray until both passwords match.
                    Press(next2);
                    Assert.False(createBtn.IsEnabled);
                    Assert.NotSame(accentStyle, createBtn.Style);
                    var secrets = All<SecretBox>(create).ToList();
                    secrets[0].Password = "pass-word";
                    Assert.False(createBtn.IsEnabled);
                    Assert.NotSame(accentStyle, createBtn.Style);
                    secrets[1].Password = "pass-word";
                    Assert.True(createBtn.IsEnabled);
                    Assert.Same(accentStyle, createBtn.Style);
                    Assert.DoesNotContain(All<CheckBox>(create), box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "ShowRecoveryKeyAfterCreate");
                    Assert.Contains(All<CheckBox>(create), box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "AutoUnlockAfterCreate" && box.IsChecked == true);

                    var import = window.BuildPageForTesting(CryptDriveWindow.Page.AddVault, CryptDriveWindow.DefaultWidth);
                    var fromDrive = All<Border>(import).Single(card => System.Windows.Automation.AutomationProperties.GetAutomationId(card) == "ImportFromDrive");
                    var accountBox = All<ComboBox>(import).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "CloudAccount");
                    Assert.DoesNotContain(All<ComboBox>(fromDrive), box => ReferenceEquals(box, accountBox));
                    Assert.DoesNotContain(All<TextBlock>(fromDrive), block => block.Text == "対象のアカウント");
                    Assert.Contains(All<TextBlock>(import), block => block.Text == "対象のアカウント");
                    var accountRow = Assert.IsType<Grid>(accountBox.Parent);
                    Assert.True(import.Children.IndexOf(accountRow) >= 0 && import.Children.IndexOf(accountRow) < import.Children.IndexOf(fromDrive));
                    var searchDriveBtn = ById<Button>(fromDrive, "SearchDriveVaultsButton");
                    Assert.Equal("Google ドライブ内の保管庫を探す", Words(searchDriveBtn));
                    Assert.Equal(HorizontalAlignment.Right, searchDriveBtn.HorizontalAlignment);
                    Assert.Equal(0, searchDriveBtn.Margin.Right);
                    Assert.Same(accentStyle, searchDriveBtn.Style);
                    var fromPc = All<Border>(import).Single(card => System.Windows.Automation.AutomationProperties.GetAutomationId(card) == "ImportFromPc");
                    var uploadLocalBtn = ById<Button>(fromPc, "UploadLocalVaultButton");
                    Assert.Equal("PCの保管庫フォルダーを選んでアップロード…", Words(uploadLocalBtn));
                    Assert.Equal(HorizontalAlignment.Right, uploadLocalBtn.HorizontalAlignment);
                    Assert.Equal(0, uploadLocalBtn.Margin.Right);
                    Assert.Same(accentStyle, uploadLocalBtn.Style);
                    Assert.True(import.Children.IndexOf(fromDrive) < import.Children.IndexOf(fromPc));
                    var help = All<Border>(import).Single(card => System.Windows.Automation.AutomationProperties.GetAutomationId(card) == "ImportHelp");
                    var helpBtn = ById<Button>(help, "ImportHelpButton");
                    Assert.Contains(All<TextBlock>(helpBtn), block => block.Text == "Cryptomator や別のPCで作った保管庫を使うときの注意");
                    Assert.DoesNotContain(All<TextBlock>(import), block => block.Text == "取り込み元のクラウド アカウント");
                    var addClose = ById<Button>(import, "AddVaultClose");
                    Assert.Equal("閉じる", Words(addClose));
                    Assert.Equal(Dock.Left, DockPanel.GetDock(addClose));
                    Assert.Equal(new Thickness(0), addClose.Margin);
                    Assert.True(addClose.IsCancel);
                    Assert.False(addClose.IsDefault);
                    Assert.NotSame(accentStyle, addClose.Style);
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// The cloud account chosen at the top of "保管庫を新規作成" and "既存の保管庫を取り込み" is drawn in its box from the first
    /// layout, its list never opened: the icon and the account's words, each with a size of its own (a box whose item is a
    /// ready-made element draws a picture of it that stays blank until the list has been opened once).
    /// </summary>
    [Fact]
    public void TheCloudAccountIsDrawnInItsBoxBeforeTheListIsEverOpened()
    {
        Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    foreach (var adder in new[] { CryptDriveWindow.Page.CreateVault, CryptDriveWindow.Page.AddVault })
                    {
                        var page = window.BuildPageForTesting(adder, CryptDriveWindow.DefaultWidth);
                        if (adder == CryptDriveWindow.Page.CreateVault)
                            Press(ById<Button>(page, "CreateVaultNext1"));
                        var choice = All<ComboBox>(page).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "CloudAccount");
                        // (laid out in the window as the page is shown, the list never opened)
                        page.Measure(new Size(page.Width, double.PositiveInfinity));
                        page.Arrange(new Rect(page.DesiredSize));
                        page.UpdateLayout();
                        Assert.False(choice.IsDropDownOpen);

                        Assert.Equal("Google ドライブ · someone@example.com", choice.SelectionBoxItem?.ToString());
                        var box = Visuals<ContentPresenter>(choice).Single(presenter => Equals(presenter.Content, choice.SelectionBoxItem));
                        var texts = Visuals<TextBlock>(box).ToList();
                        var words = texts.Single(block => block.Text == "Google ドライブ · someone@example.com");
                        Assert.True(words.ActualWidth > 0 && words.ActualHeight > 0, $"the account's words are {words.ActualWidth}×{words.ActualHeight}");
                        var icon = texts.Single(block => block.Text == "\uE753");
                        Assert.True(icon.ActualWidth > 0, $"the icon is {icon.ActualWidth} wide");
                        Assert.False(choice.IsDropDownOpen);
                    }
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    private static T ById<T>(DependencyObject root, string id) where T : DependencyObject =>
        All<T>(root).Single(element => System.Windows.Automation.AutomationProperties.GetAutomationId(element) == id);

    private static void Press(Button button) => button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    /// <summary>
    /// The menu on the left has five pages ("保管庫", "アカウント", "全般", "更新", "このアプリについて"), each selected on
    /// its own. "アカウント" holds Google Drive's card (the address, "接続中", the space, the vaults of the list in it, the
    /// Google API project, replacing the JSON key and signing out); with no vault yet, it says the account stays
    /// connected.
    /// </summary>
    [Fact]
    public void TheAccountPageIsAPageOfItsOwnInTheMenu()
    {
        Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var account = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    // (real buttons, flat: a click from a window in the back works at the first press)
                    var items = window.NavigationForTesting.Children.OfType<Button>().ToList();
                    Assert.Equal(5, window.NavigationForTesting.Children.Count);
                    Assert.All(items, item => Assert.Same(CryptDriveWindow.FlatTemplate, item.Template));
                    Assert.Equal([CryptDriveWindow.Page.Vaults, CryptDriveWindow.Page.Account, CryptDriveWindow.Page.General, CryptDriveWindow.Page.Updates, CryptDriveWindow.Page.About],
                        items.Select(item => (CryptDriveWindow.Page)item.Tag));
                    Assert.Equal(["保管庫", "アカウント", "全般", "更新", "このアプリについて"], items.Select(item => System.Windows.Automation.AutomationProperties.GetName(item)));
                    // (the selected item has the filled background: "アカウント" only)
                    Assert.Equal([CryptDriveWindow.Page.Account], items.Where(item => item.Background is SolidColorBrush { Color.A: > 0 } or not SolidColorBrush).Select(item => (CryptDriveWindow.Page)item.Tag));
                    Assert.Equal(CryptDriveWindow.Page.Account, window.CurrentPageForTesting);

                    var texts = All<TextBlock>(account).Select(block => block.Text).ToList();
                    Assert.Contains("アカウント", texts);
                    Assert.DoesNotContain("保管庫の保存先となるクラウド アカウントの接続と容量を管理します。複数の Google アカウントに同時ログインできます。", texts);
                    // (案A: "＋ Google アカウントを追加…" at the top, the accounts signed in under their heading)
                    Assert.Equal("Google アカウントを追加…", Words(ById<Button>(account, "AddGoogleAccount")));
                    Assert.Contains("ログイン中のアカウント", texts);
                    var card = ById<StackPanel>(account, "GoogleAccountCard");
                    Assert.Contains(All<TextBlock>(card), block => block.Text == "Google ドライブ");
                    Assert.Equal("someone@example.com", ById<TextBlock>(card, "AccountEmail").Text);
                    Assert.Contains(All<TextBlock>(ById<StackPanel>(card, "AccountStatus")), block => block.Text == "接続中");
                    Assert.Single(All<ProgressBar>(card));
                    Assert.Contains(texts, text => text.Contains("使用"));
                    Assert.StartsWith("1 個", string.Concat(ById<TextBlock>(card, "AccountVaultCount").Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)));
                    // The project and its explanation live on a card of their own at the bottom (not on each account's card),
                    // with no inline guide hyperlink; "別の JSON キーに入れ替える…" opens the overwrite confirmation → setup wizard.
                    var api = ById<StackPanel>(account, "GoogleApiCard");
                    Assert.Contains(All<TextBlock>(api), block => block.Text == "Google API 接続（全アカウント共通）");
                    var project = ById<TextBlock>(api, "AccountProject").Inlines.ToList();
                    Assert.Equal("プロジェクト：test-project（自分の OAuth クライアントで直接通信）", Assert.IsType<System.Windows.Documents.Run>(project[0]).Text);
                    // (how CryptDrive talks to Google Drive is said here, under the project: no tooltip on "保管庫"'s account header)
                    Assert.Contains(project.OfType<System.Windows.Documents.Run>(), run => run.Text == "自分の Google API 登録を使い、CryptDrive が Google ドライブと直接通信します。暗号化・復号もこのPCの中で行います。");
                    Assert.Empty(project.OfType<System.Windows.Documents.Hyperlink>());
                    // (no "switching" any more: signing out and removing this account live in the card's top-right overflow menu,
                    // "保管庫の一覧を開く" is a standard gray Fluent button, and the JSON key lives on the common card)
                    Assert.Equal(["AccountMoreButton", "OpenAccountVaults"], All<Button>(card).Select(System.Windows.Automation.AutomationProperties.GetAutomationId));
                    var more = ById<Button>(card, "AccountMoreButton");
                    Assert.Equal(["ログアウト…", "アカウントを削除…"], more.ContextMenu!.Items.OfType<MenuItem>().Select(item => (string)item.Header));
                    var openVaultsBtn = ById<Button>(card, "OpenAccountVaults");
                    Assert.Equal("保管庫の一覧を開く", Words(openVaultsBtn));
                    Assert.Same(DependencyProperty.UnsetValue, openVaultsBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                    Assert.Equal(["別の JSON キーに入れ替える…", "接続キー（JSON）をバックアップ…"], All<Button>(api).Select(Words));
                    Assert.True(more.IsEnabled);
                    var replaceBtn = ById<Button>(api, "ReplaceGoogleClient");
                    Assert.True(replaceBtn.IsEnabled);
                    Assert.Equal(Google.GoogleAuth.HasClient, ById<Button>(api, "ExportGoogleClient").IsEnabled);

                    // Clicking "別の JSON キーに入れ替える…" with a registered client opens the overwrite confirmation popup,
                    // and confirming opens the Muse setup guide ("Google ドライブの接続設定").
                    var tempClientJson = Path.Combine(_root, "account-api-card-client.json");
                    File.WriteAllText(tempClientJson, """{"installed":{"client_id":"existing-id.apps.googleusercontent.com","project_id":"test-project","client_secret":"existing-secret"}}""");
                    var prevClientFile = Google.GoogleAuth.ClientFileForTesting.Value;
                    var prevShow = Dialogs.ShowForTesting;
                    try
                    {
                        Google.GoogleAuth.ClientFileForTesting.Value = tempClientJson;
                        var shownTitles = new List<string>();
                        Dialogs.ShowForTesting = dlg =>
                        {
                            shownTitles.Add(dlg.Title);
                            if (dlg.Title == "接続キー（JSON）は登録済みです")
                                Press(ById<Button>(dlg, "ConfirmOkButton"));
                            else
                                dlg.Close();
                        };
                        Press(replaceBtn);
                        Assert.Equal(["接続キー（JSON）は登録済みです", "Google ドライブの接続設定"], shownTitles);
                    }
                    finally
                    {
                        Dialogs.ShowForTesting = prevShow;
                        Google.GoogleAuth.ClientFileForTesting.Value = prevClientFile;
                    }

                    // No vault on the list: the account stays signed in all the same, with the standard gray button to the list.
                    (AppSettings.Load() with { Vaults = [] }).Save();
                    var empty = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    var none = ById<TextBlock>(empty, "AccountVaultCount");
                    Assert.StartsWith("0 個", string.Concat(none.Inlines.OfType<System.Windows.Documents.Run>().Select(run => run.Text)));
                    Assert.Empty(none.Inlines.OfType<System.Windows.Documents.Hyperlink>());
                    var emptyOpenVaultsBtn = ById<Button>(empty, "OpenAccountVaults");
                    Assert.Equal("保管庫の一覧を開く", Words(emptyOpenVaultsBtn));
                    Assert.Same(DependencyProperty.UnsetValue, emptyOpenVaultsBtn.ReadLocalValue(FrameworkElement.StyleProperty));

                    // "保管庫" from the menu: selected there (and on the pages opened from it).
                    foreach (var page in new[] { CryptDriveWindow.Page.Vaults, CryptDriveWindow.Page.CreateVault, CryptDriveWindow.Page.AddVault })
                    {
                        window.BuildPageForTesting(page, CryptDriveWindow.DefaultWidth);
                        var selected = window.NavigationForTesting.Children.OfType<Button>().Where(item => item.Background is SolidColorBrush { Color.A: > 0 } or not SolidColorBrush).Select(item => (CryptDriveWindow.Page)item.Tag);
                        Assert.Equal([CryptDriveWindow.Page.Vaults], selected);
                    }
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// An account's group on "保管庫" folds away with a click on its header (the chevron turns, the vaults' cards hide),
    /// still saying how many vaults it has and how many are unlocked; folded stays folded for the next time (in the
    /// settings), and a click unfolds it again.
    /// </summary>
    [Fact]
    public void AnAccountsGroupFoldsAwayAndStaysFolded()
    {
        var (vault, key) = Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var toggle = ById<ToggleButton>(page, "AccountGroupToggle");
                    var body = ById<StackPanel>(page, "AccountGroupBody");
                    Assert.True(toggle.IsChecked);
                    Assert.Equal(Visibility.Visible, body.Visibility);
                    Assert.Equal(System.Windows.Input.Cursors.Hand, toggle.Cursor);
                    Assert.Equal("1 個の保管庫", ById<TextBlock>(page, "AccountGroupSummary").Text);
                    Assert.Contains(All<Border>(body), card => card.Tag is string id && id == vault.Id);
                    Assert.Empty(AppSettings.Load().CollapsedAccounts);

                    // Folded: the cards hide, the header still says what is in it; kept in the settings.
                    toggle.IsChecked = false;
                    Assert.Equal(Visibility.Collapsed, body.Visibility);
                    // (案A: the account's own key, "gdrive:" and its address)
                    Assert.Equal([CryptDriveWindow.AccountKey("someone@example.com")], AppSettings.Load().CollapsedAccounts);
                    NativeUnlock.Unlock(vault, key, remember: false);
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    Assert.False(ById<ToggleButton>(page, "AccountGroupToggle").IsChecked);
                    Assert.Equal(Visibility.Collapsed, ById<StackPanel>(page, "AccountGroupBody").Visibility);
                    Assert.Equal("1 個の保管庫（1 個解錠中）", ById<TextBlock>(page, "AccountGroupSummary").Text);
                    // (locking every vault is above the groups, folded or not)
                    Assert.True(All<Button>(ById<Grid>(page, "VaultTopButtons")).Single(button => Words(button) == "すべての保管庫をロックする").IsEnabled);

                    // Unfolded again.
                    ById<ToggleButton>(page, "AccountGroupToggle").IsChecked = true;
                    Assert.Equal(Visibility.Visible, ById<StackPanel>(page, "AccountGroupBody").Visibility);
                    Assert.Empty(AppSettings.Load().CollapsedAccounts);
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    Assert.True(ById<ToggleButton>(page, "AccountGroupToggle").IsChecked);
                }
                finally
                {
                    NativeUnlock.Forget(vault);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// The second choice of the account's box on "保管庫を新規作成" and "既存の保管庫を取り込み" opens "アカウント" (the box
    /// goes back to the account).
    /// </summary>
    [Fact]
    public void AnotherAccountInTheAccountsBoxOpensTheAccountPage()
    {
        Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    foreach (var adder in new[] { CryptDriveWindow.Page.CreateVault, CryptDriveWindow.Page.AddVault })
                    {
                        var page = window.BuildPageForTesting(adder, CryptDriveWindow.DefaultWidth);
                        var choice = ById<ComboBox>(page, "CloudAccount");
                        Assert.Equal(adder, window.CurrentPageForTesting);
                        choice.SelectedIndex = 1;
                        Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                        Assert.Equal(CryptDriveWindow.Page.Account, window.CurrentPageForTesting);
                        Assert.Equal(0, choice.SelectedIndex);
                        Assert.Contains(All<StackPanel>(page), panel => System.Windows.Automation.AutomationProperties.GetAutomationId(panel) == "GoogleAccountCard");
                    }
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// Signed out, "保管庫" has a short card that opens "アカウント" (not the whole sign-in form), the vaults on the list
    /// still in their group under it; "保管庫を新規作成" and "既存の保管庫を取り込み" lead to "アカウント" too, which has the
    /// sign-in form and says where signing in comes back to.
    /// </summary>
    [Fact]
    public void SignedOutThePagesLeadToTheAccountPage()
    {
        Setup();
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    Assert.False(Google.GoogleAccount.IsSignedIn);
                    var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var texts = All<TextBlock>(vaults).Select(block => block.Text).ToList();
                    Assert.Contains("Google ドライブの接続設定が必要です", texts);
                    Assert.Contains("保管庫を作成・解錠するには、Google ドライブ接続用のキー（JSON・無料）を設定してログインしてください。", texts);
                    Assert.DoesNotContain("Google ドライブを接続", texts);
                    Assert.Empty(All<TextBox>(vaults));
                    Assert.Contains("Google ドライブ（未ログイン）", texts);
                    Assert.Equal("1 個の保管庫", ById<TextBlock>(vaults, "AccountGroupSummary").Text);
                    var open = ById<Button>(vaults, "OpenAccountSettings");
                    Assert.Equal("接続設定ウィザードを開く…", Words(open));
                    var prevShow = Dialogs.ShowForTesting;
                    var openedChoiceView = false;
                    Dialogs.ShowForTesting = dlg =>
                    {
                        try
                        {
                            ById<Grid>(dlg, "GoogleSetupWizardChoiceView");
                            openedChoiceView = true;
                        }
                        finally { dlg.Close(); }
                    };
                    try
                    {
                        Press(open);
                    }
                    finally { Dialogs.ShowForTesting = prevShow; }
                    Assert.True(openedChoiceView);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                    Assert.DoesNotContain(All<TextBlock>(vaults), block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "ReturnAfterSignIn");

                    foreach (var (adder, title) in new[] { (CryptDriveWindow.Page.CreateVault, "新しい保管庫を作成"), (CryptDriveWindow.Page.AddVault, "既存の保管庫を取り込み") })
                    {
                        var page = window.BuildPageForTesting(adder, CryptDriveWindow.DefaultWidth);
                        Assert.DoesNotContain(All<TextBlock>(page), block => block.Text == "Google ドライブを接続");
                        Assert.Empty(All<ComboBox>(page));
                        ById<Border>(page, "SignInRedirect");
                        var go = ById<Button>(page, "GoToAccountSignIn");
                        Assert.Equal("アカウント設定でログインする…", Words(go));
                        Press(go);
                        Assert.Equal(CryptDriveWindow.Page.Account, window.CurrentPageForTesting);
                        Assert.Contains(All<TextBlock>(page), block => block.Text == "Google ドライブを接続");
                        Assert.Equal($"ログインが完了すると「{title}」に戻ります。", ById<TextBlock>(page, "ReturnAfterSignIn").Text);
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
            Google.GoogleAuth.ClientFileForTesting.Value = null;
            Reset();
        }
    }

    private static IEnumerable<T> Visuals<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found) yield return found;
            foreach (var inner in Visuals<T>(child)) yield return inner;
        }
    }

    [Fact]
    public void AGreyedOutControlSaysWhyWhenThePointerRestsOnIt()
    {
        OnSta(() =>
        {
            // Dimmed once, clearly but still readable (not 0.42 on top of the theme's own faint disabled text).
            Assert.InRange(CryptDriveWindow.DisabledOpacity, 0.55, 0.65);
            var button = CryptDriveWindow.ConfigureEnabled(new Button(), false, "理由", "説明");
            Assert.False(button.IsEnabled);
            Assert.Equal(CryptDriveWindow.DisabledOpacity, button.Opacity);
            Assert.NotEqual(System.Windows.BaseValueSource.Default, System.Windows.DependencyPropertyHelper.GetValueSource(button, Control.ForegroundProperty).BaseValueSource);
            Assert.True(ToolTipService.GetShowOnDisabled(button));
            Assert.Equal("理由", button.ToolTip);
            CryptDriveWindow.ConfigureEnabled(button, true, "理由", "説明");
            Assert.True(button.IsEnabled);
            Assert.Equal(1.0, button.Opacity);
            Assert.Equal(System.Windows.BaseValueSource.Default, System.Windows.DependencyPropertyHelper.GetValueSource(button, Control.ForegroundProperty).BaseValueSource);
            Assert.Equal("説明", button.ToolTip);

            // The switch is dimmed once, not twice (its own "disabled" look gives way to the local value).
            var toggle = CryptDriveWindow.ConfigureEnabled(CryptDriveWindow.ToggleSwitch(false, _ => { }), false, "理由");
            toggle.ApplyTemplate();
            toggle.Measure(new Size(200, 50));
            Assert.Equal(CryptDriveWindow.DisabledOpacity, toggle.Opacity);
            var item = CryptDriveWindow.ConfigureEnabled(new MenuItem(), false, CryptDriveWindow.NothingToLock);
            Assert.True(ToolTipService.GetShowOnDisabled(item));
            Assert.Equal(CryptDriveWindow.NothingToLock, item.ToolTip);
        });
    }

    [Fact]
    public void ThePasswordBoxIsNamedAndItsEyeIsLeftOutOfTheTabOrder()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            box.SetAutomationName("パスワード（確認）", "VaultPasswordConfirm");
            var eye = box.Children.OfType<Button>().Single();
            Assert.False(eye.IsTabStop);
            Assert.False(eye.Focusable);
            foreach (var input in box.Children.OfType<Control>().Where(control => control is PasswordBox or TextBox))
            {
                Assert.Equal("VaultPasswordConfirm", System.Windows.Automation.AutomationProperties.GetAutomationId(input));
                Assert.Equal("パスワード（確認）", System.Windows.Automation.AutomationProperties.GetName(input));
            }
        });
    }

    /// <summary>
    /// CryptDrive's explorer opened on a vault "in Google Drive" (a folder of the test), shown for real on a WPF thread:
    /// it lists the vault's top straight from the vault (no Windows Explorer folder), folders first, goes into a folder
    /// and back, and closes without leaving anything behind.
    /// </summary>
    [Fact]
    public async Task TheExplorerListsAVaultAndGoesIntoItsFolders()
    {
        var (vault, key) = Setup();
        try
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            using (var open = new NativeVault(vault.EncryptedFolder, key))
            {
                open.CreateDirectory("写真");
                open.CreateDirectory("写真/2026");
                await open.WriteAsync("readme.txt", new MemoryStream("hello"u8.ToArray()));
            }
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var host = new Explorer.ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new Explorer.VaultExplorerWindow(host, vault.Id) { ThemeMode = ThemeMode.Light, ShowActivated = false };
                try
                {
                    window.Show();
                    PumpUntil(() => window.RowsForTesting.Count == 2);
                    Assert.Equal(["写真", "readme.txt"], window.RowsForTesting.Select(row => row.Name));
                    Assert.True(window.RowsForTesting[0].IsDirectory);
                    Assert.Equal("CryptDrive - CryptDrive", window.Title);

                    window.OpenLocation(vault.Id, "写真");
                    PumpUntil(() => window.RowsForTesting.Count == 1 && window.RowsForTesting[0].Name == "2026");
                    Assert.Equal("写真 - CryptDrive", window.Title);
                    Assert.Equal(2, window.PanesForTesting.Count);
                }
                finally
                {
                    window.Close();
                    NativeUnlock.Forget(vault);
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>Lets the window's thread work (and the explorer's listings come back) until <paramref name="done"/>, 20 seconds at most.</summary>
    private static void PumpUntil(Func<bool> done)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, "the explorer did not show the folder in time");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void AboutReadsTheLicenseAndTheOpenSourceInsideTheApp()
    {
        Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var about = window.BuildPageForTesting(CryptDriveWindow.Page.About, CryptDriveWindow.DefaultWidth);
                    // CryptDrive's own terms first, then the third-party notices, each opened by "内容を表示".
                    Assert.Equal(2, All<Button>(about).Count(button => Words(button) == "内容を表示"));
                    var githubButton = Assert.Single(All<Button>(about), button => Words(button) == "GitHubで開く");
                    var githubPath = Assert.Single(All<System.Windows.Shapes.Path>(githubButton));
                    Assert.Equal(System.Windows.Media.Stretch.Uniform, githubPath.Stretch);
                    Assert.NotNull(githubPath.Data);
                    Assert.False(githubPath.Data.IsEmpty());
                    Assert.Contains(All<TextBlock>(about), block => block.Text == "\uE943");
                    // Each section's buttons are as wide as each other ("ガイドとリンク", "ライセンスと著作権表示"): one width per
                    // section, not one for the whole page.
                    var links = All<Button>(about).Where(button => Words(button) is "ガイドを開く" or "GitHubで開く" or "サポートとログ").ToList();
                    Assert.Equal(3, links.Count);
                    Assert.Single(links.Select(button => button.MinWidth).Distinct());
                    Assert.All(links, button => Assert.Equal(HorizontalAlignment.Center, button.HorizontalContentAlignment));
                    Assert.True(links[0].MinWidth < 180, $"Expected compact equalized width for About buttons, got {links[0].MinWidth}.");
                    var views = All<Button>(about).Where(button => Words(button) == "内容を表示").ToList();
                    Assert.Single(views.Select(button => button.MinWidth).Distinct());
                    Assert.True(links[0].MinWidth > views[0].MinWidth);
                    var rows = All<TextBlock>(about).Select(block => block.Text).ToList();
                    Assert.True(rows.IndexOf("サードパーティ製ソフトウェアと参考資料の通知") is >= 0 and var noticeRow && rows.IndexOf("ソフトウェア利用規約（ライセンス）") > noticeRow);
                    Assert.Contains("利用している外部ライブラリ（MIT License）、準拠仕様、設計・アイコン制作の参考資料を確認できます。", rows);
                    Assert.Contains("CryptDrive 本体の利用規約です（商用ライセンス：個人・法人利用可、再配布・転売禁止）。", rows);
                    var versionLine = $"バージョン {CryptDrive.Windows.AppUpdater.CurrentVersion}（Cryptomator Vault Format 8 互換）";
                    Assert.True(rows.IndexOf(versionLine) is >= 0 and var ver && rows.IndexOf("© hinatamaxxx") > ver && rows.IndexOf("ガイドとリンク") > ver);
                    // The texts are in the app (not only on GitHub).
                    Assert.Contains("CryptDrive", CryptDriveWindow.EmbeddedText("LICENSE.txt"));
                    Assert.Contains("Permission is hereby granted", CryptDriveWindow.EmbeddedText("THIRD-PARTY-NOTICES.txt"));

                    // The notices say first that CryptDrive itself is not open source; the MIT License is folded, for the components.
                    var document = CryptDriveWindow.OpenSourceDocument();
                    Assert.Empty(All<TextBox>(document));
                    var texts = All<TextBlock>(document).Select(block => block.Text).ToList();
                    Assert.StartsWith("CryptDrive 本体は商用ソフトウェアであり、オープンソース（MIT ライセンス）ではありません。", texts.First(text => text.Length > 2));
                    foreach (var name in new[] { ".NET Runtime / WPF / Windows Forms & .NET Libraries", "Vanara (Vanara.PInvoke.CldApi, Vanara.PInvoke.Kernel32, Vanara.PInvoke.Ole, Vanara.Core, Vanara.PInvoke.Cryptography, Vanara.PInvoke.Rpc, Vanara.PInvoke.Security)", "GitHub Primer Octicons (mark-github-16)", "DokanNet (.NET wrapper for Dokan user-mode file system)", "LTRData.Extensions / LTRData.Extensions.Native", "Copyright (c) 2011-2025 Olof Lagerkvist, LTR Data", "Google Drive API v3" })
                        Assert.Contains(name, texts);
                    Assert.DoesNotContain(texts, text => text.Contains("Velopack", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain(texts, text => text.Contains("T3 Code", StringComparison.OrdinalIgnoreCase));
                    Assert.DoesNotContain("MIT License", texts);
                    Assert.Contains("外部コンポーネント（.NET / Vanara / GitHub Octicons / DokanNet / LTRData.Extensions）の MIT License 原文を表示", texts);
                    // ① the libraries, ② the specifications, ③ the public references consulted (no code copied), in that order,
                    // each library and reference with its web pages as links.
                    var first = texts.IndexOf("内部で利用している外部コンポーネント・同梱ランタイム");
                    var second = texts.IndexOf("準拠している公開仕様");
                    var third = texts.IndexOf("設計・OS連携検証・UI・アイコン制作で参考にした公開資料（コード非転載）");
                    Assert.True(first >= 0 && second > first && third > second, $"{first} {second} {third}");
                    foreach (var name in new[] { "Microsoft Windows-classic-samples — CloudMirror", "ownCloud / Nextcloud / Cryptomator", "Microsoft WinUI 3 (microsoft-ui-xaml)", "Chromium", "yomiyasu (nanaism/yomiyasu)", "アプリアイコン制作参考およびシステム UI フォント" })
                        Assert.Contains(name, texts);
                    var documentLinks = All<TextBlock>(document).SelectMany(block => block.Inlines.OfType<System.Windows.Documents.Hyperlink>()).Select(link => link.NavigateUri.AbsoluteUri).ToList();
                    foreach (var url in new[] { "https://github.com/dotnet/runtime", "https://github.com/dotnet/wpf", "https://github.com/dotnet/winforms", "https://github.com/dahall/Vanara",
                                 "https://docs.cryptomator.org/security/vault/", "https://developers.google.com/drive/api/v3/about-sdk",
                                 "https://github.com/microsoft/Windows-classic-samples/tree/main/Samples/CloudMirror", "https://github.com/owncloud/client",
                                 "https://github.com/nextcloud/desktop", "https://github.com/microsoft/microsoft-ui-xaml", "https://chromium.googlesource.com/chromium/src",
                                 "https://github.com/nanaism/yomiyasu", "https://github.com/RianStudio/app_logo_design_skill",
                                 "https://github.com/sergiobanhos/generate-icons", "https://github.com/microsoft/fluentui-system-icons",
                                 "https://github.com/primer/octicons", "https://github.com/dokan-dev/dokan-dotnet",
                                 "https://github.com/LTRData/Library" })
                        Assert.Contains(url, documentLinks);
                    Assert.DoesNotContain("https://github.com/velopack/velopack", documentLinks);
                    Assert.All(documentLinks, url => Assert.StartsWith("https://", url));
                    // THIRD-PARTY-NOTICES.txt matches the Store-only 3-section structure (no Velopack, no Section 4).
                    var noticesText = CryptDriveWindow.EmbeddedText("THIRD-PARTY-NOTICES.txt");
                    foreach (var part in new[] { "1. Third-Party Libraries Used (MIT License)", "2. Public Specifications Implemented Independently in C#", "3. Reference Samples, Open-Source Findings, UI & Icon Design References", "Generate-AppIcon.ps1", "microsoft-ui-xaml", "nanaism/yomiyasu", "RianStudio/app_logo_design_skill", "Invertocat", "https://github.com/primer/octicons", "DokanNet", "https://github.com/dokan-dev/dokan-dotnet", "LTRData.Extensions / LTRData.Extensions.Native", "Copyright (c) 2011-2025 Olof Lagerkvist, LTR Data", "https://github.com/LTRData/Library" })
                        Assert.Contains(part, noticesText);
                    Assert.DoesNotContain("Velopack", noticesText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("4. Development Architecture", noticesText, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains(texts, text => text.StartsWith("Permission is hereby granted", StringComparison.Ordinal));
                    Assert.DoesNotContain(texts, text => text.Contains("rclone", StringComparison.OrdinalIgnoreCase));

                    // The terms: headings and clause cards at 14 px (no TextBox to change colour when pointed at or clicked),
                    // shown in Japanese: the Japanese alone, and its copy button says it copies the Japanese.
                    var license = CryptDriveWindow.LicenseDocument();
                    Assert.Empty(All<TextBox>(license));
                    var blocks = All<TextBlock>(license).ToList();
                    var words = blocks.Select(block => block.Text).ToList();
                    Assert.Contains("1. 許諾されること", words);
                    Assert.Contains("公式配布版の利用（個人・法人・業務利用可）", words);
                    Assert.DoesNotContain("英語の条文を表示（English）", words);
                    Assert.DoesNotContain("1. Permitted Uses", words);
                    Assert.Contains(words, text => text.StartsWith("著作権者が公式の販売窓口（Microsoft Store 等）で提供する製品版を購入した利用者（個人・個人事業主・法人・団体を含みます）は", StringComparison.Ordinal));
                    Assert.All(blocks.Where(block => block.Text.Length > 60), block => Assert.True(block.FontSize >= 14, block.Text));
                    Assert.Equal(["利用規約をコピー（日本語）"], All<Button>(license).Select(Words));
                    // What it copies: the titles and the Japanese terms only.
                    var raw = CryptDriveWindow.EmbeddedText("LICENSE.txt");
                    var japanese = CryptDriveWindow.LicenseTextOf(raw, "日本語");
                    Assert.Contains("Copyright", japanese);
                    Assert.Contains("1. 許諾されること", japanese);
                    Assert.DoesNotContain("1. Permitted Uses", japanese);
                    var english = CryptDriveWindow.LicenseTextOf(raw, "English");
                    Assert.Contains("1. Permitted Uses", english);
                    Assert.DoesNotContain("1. 許諾されること", english);

                    // Shown in every other language: that language's 7 clauses (with its own copy button),
                    // and the authoritative Japanese terms folded below with a copy button of their own.
                    var (_, parsedLicenses) = CryptDriveWindow.ParseLicense(raw);
                    Assert.Equal(12, parsedLicenses.Count);
                    Assert.Equal(7, parsedLicenses["日本語"].Clauses.Count);
                    foreach (var (code, bannerName) in Loc.Languages.Where(l => l.Code is not ("" or Loc.Source)))
                    {
                        Assert.True(parsedLicenses.TryGetValue(bannerName, out var parsed), $"LICENSE.txt missing section '{bannerName}' for {code}");
                        Assert.Equal(7, parsed!.Clauses.Count);
                        var copied = CryptDriveWindow.LicenseTextOf(raw, bannerName);
                        Assert.Contains("Copyright", copied);
                        Assert.Contains(parsed.Clauses[0].Title, copied);
                        Assert.DoesNotContain("1. 許諾されること", copied);

                        Loc.SetForTesting(code);
                        var other = CryptDriveWindow.LicenseDocument();
                        var otherWords = All<TextBlock>(other).Select(block => block.Text).ToList();
                        Assert.Contains(parsed.Clauses[0].Title, otherWords);
                        Assert.Contains(parsed.Clauses[6].Title, otherWords);
                        Assert.Contains("1. 許諾されること", otherWords);
                        if (code == "th") Assert.DoesNotContain(otherWords, text => text.Contains("ได้นอกจากนี้", StringComparison.Ordinal));
                        var buttons = All<Button>(other).Select(Words).ToList();
                        Assert.Equal(2, buttons.Count);
                        Assert.Equal(Loc.F("利用規約をコピー（{0}）", bannerName), buttons[0]);
                        Assert.Equal(Loc.T("利用規約をコピー（日本語）"), buttons[1]);
                    }
                    Loc.SetForTesting(Loc.Source);
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    [Fact]
    public void TheRemoveDialogsSummarySaysWhatStaysAndWhatGoesWithNothingLookingChosen()
    {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var vault = new VaultProfile { Name = "CryptDrive", SyncFolder = @"C:\Users\someone\CryptDrive\CryptDrive" };
            var summary = CryptDriveWindow.RemoveSummary(vault);
            string Row(string id) => string.Concat(All<TextBlock>(summary).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == id)
                .Inlines.Select(inline => inline is System.Windows.Documents.Run run ? run.Text : "\n"));
            var cloud = Row("RemoveSummaryCloud");
            Assert.StartsWith("Google ドライブ上の保管庫：そのまま残ります", cloud);
            Assert.Contains("「既存の保管庫を取り込み」からいつでも戻せます", cloud);
            var pc = Row("RemoveSummaryPc");
            Assert.StartsWith("このPCのデータ：すべて削除します", pc);
            Assert.Contains(vault.SyncFolder, pc);
            Assert.Contains("オフラインデータを削除します。\n" + vault.SyncFolder, pc);
            // One plain panel the dialog's width: a thin neutral line, no green, no two boxes side by side that look selectable.
            Assert.Equal(HorizontalAlignment.Stretch, summary.HorizontalAlignment);
            Assert.Equal(new Thickness(1), summary.BorderThickness);
            Assert.Empty(All<Border>(summary));
            Assert.DoesNotContain(All<TextBlock>(summary), block => block.Foreground is SolidColorBrush { Color: var color } && color == (Color)ColorConverter.ConvertFromString("#16A34A"));
            Assert.Single(((Grid)summary.Child).ColumnDefinitions, column => column.Width.IsStar);
            Assert.True(CryptDriveWindow.RemoveDialogWidth >= 600);
            Assert.Contains("完了するまで、一覧から削除できません", CryptDriveWindow.RemoveTransferNote);
        });
    }

    [Theory]
    [InlineData(100, 300, 600, 0)]      // seen whole: nothing moves
    [InlineData(400, 800, 600, 216)]    // its lower part below the edge: up until its bottom is seen (with the margin)
    [InlineData(100, 1200, 600, 84)]    // taller than the window: its title stays in sight
    [InlineData(10, 700, 600, 0)]       // its title at the top already: it stays
    public void AnOpenedSectionGlidesIntoSight(double top, double bottom, double viewport, double expected) =>
        Assert.Equal(expected, CryptDriveWindow.ScrollToShow(top, bottom, viewport));

    [Fact]
    public void TheRecoveryKeyFileSaysWhatItIsFor()
    {
        var text = Dialogs.RecoveryKeyFile("CryptDrive", "/My Drive/CryptDrive/CryptDrive", "ABCD-EFGH");
        Assert.Contains("CryptDrive", text);
        Assert.Contains("/My Drive/CryptDrive/CryptDrive", text);
        Assert.Contains("ABCD-EFGH", text);
    }

    /// <summary>The settings file, the pretended account and its space go back to nothing (no other test sees them).</summary>
    /// <summary>
    /// "一覧から削除する…" and "保管庫を削除する…" wait for the vault's transfers: while one of its transfers waits or runs,
    /// both buttons of its settings are greyed out (saying why) and the check made when they are pressed (and again right
    /// before anything is done) refuses; a file of its folder on this PC not sent to Google Drive yet refuses too (a
    /// locked vault is asked to be unlocked first). Once nothing moves, taking it off deletes its folder on this PC.
    /// </summary>
    [Fact]
    public void TakingAVaultOffThisPcOrDeletingItWaitsForItsTransfers()
    {
        var (vault, _) = Setup();
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    T Wait<T>(Task<T> task)
                    {
                        var frame = new DispatcherFrame();
                        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                        Dispatcher.PushFrame(frame);
                        return task.GetAwaiter().GetResult();
                    }
                    Assert.False(window.IsVaultBusyWithTransfers(vault.Id));
                    Assert.Null(Wait(window.TransferBlockAsync(vault)));

                    // A transfer of the vault, still running.
                    var running = new TaskCompletionSource();
                    var job = window.Queue.Enqueue(new TransferJob("upload.bin", "", (_, _) => running.Task, vault.Id));
                    Assert.True(window.Queue.HasActiveJobs(vault.Id));
                    Assert.False(window.Queue.HasActiveJobs("another-vault"));
                    Assert.True(window.IsVaultBusyWithTransfers(vault.Id));
                    var block = Wait(window.TransferBlockAsync(vault));
                    Assert.NotNull(block);
                    Assert.Equal("転送中は実行できません", block!.Value.Title);
                    Assert.Equal("この保管庫では現在、ファイルの転送または Google ドライブへのアップロードを実行中です。データの破損を防ぐため、転送がすべて完了してからもう一度実行してください。", block.Value.Message);
                    var dialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    try
                    {
                        foreach (var id in new[] { "RemoveVaultButton", "DeleteVaultButton" })
                        {
                            var button = All<Button>(dialog).Single(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) == id);
                            Assert.False(button.IsEnabled, id);
                            Assert.Equal("ファイルの転送・アップロードが終わるまで実行できません", button.ToolTip);
                        }
                        var busyNote = All<TextBlock>(dialog).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "DangerTransferNote");
                        Assert.Equal(Visibility.Visible, busyNote.Visibility);
                        Assert.Equal("※ファイルの転送やアップロードが完了するまで、どちらも実行できません。", busyNote.Text);
                        var busyContent = (FrameworkElement)dialog.Content;
                        busyContent.Measure(new Size(dialog.Width, double.PositiveInfinity));
                        var busyHeight = busyContent.DesiredSize.Height;
                        Assert.True(busyHeight <= 640, $"busy vault settings height {busyHeight:0.0} > 640 DIP");
                    }
                    finally { window.CloseVaultSettingsForTesting(); }

                    // Done: nothing moves any more, and both can be pressed again (height stays 0.0 DIP invariant with SizeToContent.Height).
                    running.SetResult();
                    Wait(job.Finished.ContinueWith(_ => true, TaskScheduler.Default));
                    Assert.False(window.IsVaultBusyWithTransfers(vault.Id));
                    Assert.Null(Wait(window.TransferBlockAsync(vault)));
                    dialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    try
                    {
                        Assert.Equal(SizeToContent.Height, dialog.SizeToContent);
                        Assert.All(All<Button>(dialog).Where(button => System.Windows.Automation.AutomationProperties.GetAutomationId(button) is "RemoveVaultButton" or "DeleteVaultButton"),
                            button => Assert.True(button.IsEnabled));
                        var idleNote = All<TextBlock>(dialog).Single(block => System.Windows.Automation.AutomationProperties.GetAutomationId(block) == "DangerTransferNote");
                        Assert.Equal(Visibility.Hidden, idleNote.Visibility);
                    }
                    finally { window.CloseVaultSettingsForTesting(); }

                    // A file made in its folder on this PC and not sent yet (the vault locked: unlock it first).
                    Directory.CreateDirectory(Path.Combine(vault.SyncFolder, "Docs"));
                    var unsent = Path.Combine(vault.SyncFolder, "Docs", "new.txt");
                    File.WriteAllText(unsent, "made here");
                    block = Wait(window.TransferBlockAsync(vault));
                    Assert.Equal("未送信のファイルがあります", block!.Value.Title);
                    Assert.Contains(vault.SyncFolder, block.Value.Message);
                    // (and the folder is never deleted while it holds one)
                    Assert.False(Wait(window.DeleteLocalFolderWhenReleasedAsync(vault)));
                    Assert.Equal("made here", File.ReadAllText(unsent));

                    // Sent (gone from here): taken off this PC, the vault's folder goes with everything in it.
                    File.Delete(unsent);
                    Assert.Null(Wait(window.TransferBlockAsync(vault)));
                    Assert.True(Wait(window.DeleteLocalFolderWhenReleasedAsync(vault)));
                    Assert.False(Directory.Exists(vault.SyncFolder));
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    [Fact]
    public void Vaults_and_Account_pages_align_LicenseOnboardingCard_top_Y_coordinate()
    {
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        try
        {
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = false;
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    static double CardTopY(Panel page)
                    {
                        page.Measure(new Size(CryptDriveWindow.DefaultWidth, double.PositiveInfinity));
                        page.Arrange(new Rect(0, 0, CryptDriveWindow.DefaultWidth, page.DesiredSize.Height));
                        page.UpdateLayout();
                        var card = ById<Border>(page, "LicenseOnboardingCard");
                        return card.TranslatePoint(new Point(0, 0), page).Y;
                    }

                    var vaultsY = CardTopY(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth));
                    var accountY = CardTopY(window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth));
                    Assert.True(Math.Abs(vaultsY - accountY) < 0.5, $"Expected LicenseOnboardingCard Y to match between Vaults ({vaultsY}) and Account ({accountY}).");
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
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void TopLevelPagesHaveHeadingOnlyAndAlignedTopContent()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-top-level-headings.json");
        new AppSettings().Save();
        string[] removedDescriptions =
        [
            "Google ドライブ上の暗号化保管庫を管理します。",
            "保管庫の保存先となるクラウド アカウントの接続と容量を管理します。複数の Google アカウントに同時ログインできます。",
            "表示と言語、自動開始、通知領域アイコン、自動解錠の鍵を設定します。",
            "CryptDrive を最新の状態に保ちます。",
            "CryptDrive のバージョンや互換性、設定ガイド、利用規約、外部コンポーネントの著作権表示を確認できます。"
        ];
        CryptDriveWindow.Page[] pages =
        [
            CryptDriveWindow.Page.Vaults,
            CryptDriveWindow.Page.Account,
            CryptDriveWindow.Page.General,
            CryptDriveWindow.Page.Updates,
            CryptDriveWindow.Page.About
        ];
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    double? expectedTopY = null;
                    foreach (var kind in pages)
                    {
                        var page = window.BuildPageForTesting(kind, CryptDriveWindow.DefaultWidth);
                        page.Measure(new Size(CryptDriveWindow.DefaultWidth, double.PositiveInfinity));
                        page.Arrange(new Rect(0, 0, CryptDriveWindow.DefaultWidth, page.DesiredSize.Height));
                        page.UpdateLayout();

                        var texts = All<TextBlock>(page).Select(b => b.Text).ToList();
                        foreach (var removed in removedDescriptions)
                            Assert.DoesNotContain(removed, texts);

                        var firstContent = Assert.IsAssignableFrom<FrameworkElement>(page.Children[1]);
                        var topY = firstContent.TranslatePoint(new Point(0, 0), page).Y - firstContent.Margin.Top;
                        if (expectedTopY is null)
                            expectedTopY = topY;
                        else
                            Assert.True(Math.Abs(expectedTopY.Value - topY) < 0.5, $"Expected {kind} top content Y ({topY}) to match Vaults ({expectedTopY.Value}).");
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
            Reset();
        }
    }

    [Fact]
    public void VaultTopButtonsAndEmptyAccountCardOpenAddAndCreateVaultPopups()
    {
        Setup();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                var prevShow = Dialogs.ShowForTesting;
                Window? opened = null;
                Dialogs.ShowForTesting = dlg => opened = dlg;
                try
                {
                    var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var top = ById<Grid>(vaults, "VaultTopButtons");
                    var importBtn = All<Button>(top).Single(b => Words(b) == "既存の保管庫を取り込み");
                    var createBtn = All<Button>(top).Single(b => Words(b) == "保管庫を新規作成");

                    // Clicking "既存の保管庫を取り込み" opens the 640 DIP modal popup over Page.Vaults.
                    Press(importBtn);
                    Assert.NotNull(opened);
                    Assert.Equal("既存の保管庫を取り込み", opened!.Title);
                    Assert.Equal(CryptDriveWindow.AddVaultDialogWidth, opened.Width);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                    Assert.NotNull(ById<Border>(opened, "ImportFromDrive"));
                    Assert.NotNull(ById<Border>(opened, "ImportFromPc"));
                    Assert.NotNull(ById<Border>(opened, "ImportHelp"));
                    var closeBtn = ById<Button>(opened, "AddVaultClose");
                    var accent = opened.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(accent);
                    Assert.Equal("閉じる", Words(closeBtn));
                    Assert.NotSame(accent, closeBtn.Style);
                    Assert.Equal(Dock.Left, DockPanel.GetDock(closeBtn));
                    Assert.Equal(new Thickness(0), closeBtn.Margin);
                    Assert.True(closeBtn.IsCancel);
                    Assert.False(closeBtn.IsDefault);
                    Assert.Same(accent, ById<Button>(opened, "SearchDriveVaultsButton").Style);
                    Assert.Same(accent, ById<Button>(opened, "UploadLocalVaultButton").Style);

                    var addClosed = false;
                    opened.Closed += (_, _) => addClosed = true;
                    Press(closeBtn);
                    Assert.True(addClosed);
                    opened = null;

                    // Clicking "保管庫を新規作成" opens the 640 DIP modal popup over Page.Vaults.
                    Press(createBtn);
                    Assert.NotNull(opened);
                    Assert.Equal("新しい保管庫を作成", opened!.Title);
                    Assert.Equal(CryptDriveWindow.CreateVaultDialogWidth, opened.Width);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                    Assert.NotNull(ById<StackPanel>(opened, "CreateVaultSteps"));
                    var createClosed = false;
                    opened.Closed += (_, _) => createClosed = true;
                    Press(ById<Button>(opened, "CreateVaultCancel"));
                    Assert.True(createClosed);
                    opened = null;

                    // EmptyAccountCard buttons also open the 640 DIP modal popups.
                    new AppSettings().Save();
                    vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var emptyCard = ById<StackPanel>(vaults, "EmptyAccountCard");
                    Press(ById<Button>(emptyCard, "EmptyAccountImportVault"));
                    Assert.NotNull(opened);
                    Assert.Equal("既存の保管庫を取り込み", opened!.Title);
                    Assert.Equal(CryptDriveWindow.AddVaultDialogWidth, opened.Width);
                    opened.Close();
                    opened = null;

                    vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    emptyCard = ById<StackPanel>(vaults, "EmptyAccountCard");
                    Press(ById<Button>(emptyCard, "EmptyAccountCreateVault"));
                    Assert.NotNull(opened);
                    Assert.Equal("新しい保管庫を作成", opened!.Title);
                    Assert.Equal(CryptDriveWindow.CreateVaultDialogWidth, opened.Width);
                    opened.Close();
                    opened = null;
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    opened?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void CreateVaultPopupUsesUnifiedFooterInPlaceFolderPickerAndInPlaceRecoveryKeyCompletion()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "create-popup-settings.json");
        new AppSettings().Save();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var createdFolderId = "new-vault-folder-" + Guid.NewGuid().ToString("N");
        var localBacking = Path.Combine(_root, "created-vault-backing");
        Directory.CreateDirectory(localBacking);
        VaultStorage.Register(new DriveFolder(VaultStorage.GoogleDrivePrefix + createdFolderId, localBacking));

        var fakeDrive = new FakeDriveSearchHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (req.Method == HttpMethod.Post && url.Contains("/drive/v3/files", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"id":"{{createdFolderId}}","name":"MyNewVault","mimeType":"application/vnd.google-apps.folder"}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/custom-sub", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"custom-sub","name":"Work","mimeType":"application/vnd.google-apps.folder","trashed":false}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/root", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"root","name":"My Drive","mimeType":"application/vnd.google-apps.folder","trashed":false}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"files":[]}""", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        var session = registry.AddForTesting("creator@example.com", sub: "sub-creator");
        Google.GoogleAccounts.ForTesting.Value = registry;

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                var childWindowsOpened = new List<string>();
                var prevShow = Dialogs.ShowForTesting;
                var prevFolderSource = CryptDriveWindow.DriveFolderSourceForTesting;
                var createdSubfolders = new List<Google.DriveFolder>
                {
                    new("cd-id", "/My Drive/CryptDrive", session.Key)
                };
                CryptDriveWindow.DriveFolderSourceForTesting = acc => new Dialogs.DriveFolderSource(
                    _ => Task.FromResult(new Google.DriveFolder("root", "/My Drive", acc.Key)),
                    (parent, _) => Task.FromResult<IReadOnlyList<Google.DriveFolder>>(parent.Id == "root" ? [.. createdSubfolders] : []),
                    (parent, folderName, _) =>
                    {
                        var made = new Google.DriveFolder("custom-sub", parent.PathOf(folderName), acc.Key);
                        createdSubfolders.Add(made);
                        return Task.FromResult(made);
                    });

                Window? popup = null;
                try
                {
                    var openedDialogs = new List<(string AutomationId, string Title)>();
                    var sawProgressSpinner = false;
                    var sawRecoveryKeyText = false;
                    var folderPickerOpens = 0;
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg) ?? "";
                        openedDialogs.Add((id, dlg.Title));
                        childWindowsOpened.Add(dlg.Title);
                        if (dlg.Title == "Google ドライブの作成場所を選ぶ")
                        {
                            Assert.Equal(520, dlg.Width);
                            var cancelPicker = All<Button>(dlg).Single(b => Words(b) == "やめる" && b.IsCancel);
                            var newFolderBtn = ById<Button>(dlg, "NewDriveFolder");
                            var chooseBtn = All<Button>(dlg).Single(b => Words(b) == "このフォルダーを選ぶ");
                            Assert.Equal(Dock.Left, DockPanel.GetDock(cancelPicker));
                            var rightPanel = Assert.IsType<StackPanel>(chooseBtn.Parent);
                            Assert.Same(rightPanel, newFolderBtn.Parent);
                            Assert.Equal(["新しいフォルダー…", "このフォルダーを選ぶ"], rightPanel.Children.OfType<Button>().Select(Words));

                            dlg.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                            var tree = ById<TreeView>(dlg, "DriveFolders");
                            PumpUntil(() => ById<TextBlock>(dlg, "DriveFolderSelected").Text == "選択中：/My Drive/CryptDrive");

                            folderPickerOpens++;
                            if (folderPickerOpens == 1)
                            {
                                // 1st open: click "やめる" -> closes ONLY the child picker, leaving parent popup open on Step 2
                                Press(cancelPicker);
                            }
                            else
                            {
                                // 2nd open: select "/My Drive", create "Work" inline (0 extra AskName popups), then choose it
                                var rootItem = Assert.IsType<TreeViewItem>(tree.Items[0]);
                                rootItem.IsSelected = true;
                                Assert.Equal("選択中：/My Drive", ById<TextBlock>(dlg, "DriveFolderSelected").Text);
                                var countBeforeInline = childWindowsOpened.Count;
                                Press(newFolderBtn);
                                Assert.Equal(countBeforeInline, childWindowsOpened.Count);
                                var inlinePanel = ById<Border>(dlg, "InlineNewDriveFolderPanel");
                                Assert.Equal(Visibility.Visible, inlinePanel.Visibility);
                                ById<TextBox>(dlg, "InlineNewDriveFolderName").Text = "Work";
                                Press(ById<Button>(dlg, "ConfirmInlineNewDriveFolder"));
                                PumpUntil(() => ById<TextBlock>(dlg, "DriveFolderSelected").Text == "選択中：/My Drive/Work");
                                Assert.Equal(Visibility.Collapsed, inlinePanel.Visibility);
                                Assert.Equal(countBeforeInline, childWindowsOpened.Count);
                                Press(chooseBtn);
                            }
                        }
                        else if (id == "CreatingVaultProgressDialog")
                        {
                            Assert.Equal(480, dlg.Width);
                            Assert.Contains(All<TextBlock>(dlg), tb => tb.Text == "保管庫を作成しています");
                            Assert.NotNull(ById<Border>(dlg, "ProgressStatusCard"));
                            Assert.Empty(ById<StackPanel>(dlg, "DialogCaptionButtons").Children);
                            sawProgressSpinner = All<FrameworkElement>(dlg).Any(el => el.RenderTransform is System.Windows.Media.RotateTransform);
                        }
                        else if (id == "VaultCreatedDialog")
                        {
                            Assert.Equal(480, dlg.Width);
                            Assert.Contains(All<TextBlock>(dlg), tb => tb.Text == "保管庫を作成しました！");
                            var saveCheck = ById<CheckBox>(dlg, "SaveRecoveryKeyCheckBox");
                            Assert.True(saveCheck.IsChecked);
                            var okBtn = ById<Button>(dlg, "VaultCreatedOkButton");
                            Assert.Equal("OK", Words(okBtn));
                            Assert.True(okBtn.IsDefault);
                            Assert.False(okBtn.IsCancel); // Esc dismisses without accepting the recovery-key option.
                            Press(okBtn);
                        }
                        else if (All<TextBox>(dlg).Any(tb => System.Windows.Automation.AutomationProperties.GetAutomationId(tb) == "VaultRecoveryKey"))
                        {
                            var rkBox = ById<TextBox>(dlg, "VaultRecoveryKey");
                            sawRecoveryKeyText = rkBox.Text.Length > 0;
                            var okBtn = ById<Button>(dlg, "RecoveryKeyOkButton");
                            Assert.Equal("OK", Words(okBtn));
                            Assert.True(okBtn.IsDefault);
                            Assert.True(okBtn.IsCancel);
                            Press(okBtn);
                        }
                    };
                    popup = window.BuildCreateVaultWindow();
                    Assert.Equal(CryptDriveWindow.CreateVaultDialogWidth, popup.Width);
                    var popupClosed = false;
                    popup.Closed += (_, _) => popupClosed = true;

                    var back = ById<Button>(popup, "CreateVaultBack");
                    var cancel = ById<Button>(popup, "CreateVaultCancel");
                    var next1 = ById<Button>(popup, "CreateVaultNext1");
                    var next2 = ById<Button>(popup, "CreateVaultNext2");
                    var create = ById<Button>(popup, "CreateVaultCreate");

                    foreach (var button in new[] { back, cancel, next1, next2, create })
                    {
                        Assert.Equal(112, button.MinWidth);
                        Assert.Equal(32, button.MinHeight);
                        Assert.Equal(new Thickness(16, 5, 16, 6), button.Padding);
                    }

                    var accentStyle = popup.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(accentStyle);

                    // Step 1 (① 名前): bottom-left has only "やめる", bottom-right has "次へ"
                    Assert.Equal(Visibility.Collapsed, back.Visibility);
                    Assert.Equal(Visibility.Visible, cancel.Visibility);
                    Assert.Equal(Visibility.Visible, next1.Visibility);
                    Assert.Same(accentStyle, next1.Style);
                    var popupRoot = Assert.IsAssignableFrom<UIElement>(popup.Content);
                    double PopupHeight()
                    {
                        popupRoot.Measure(new Size(popup.Width, double.PositiveInfinity));
                        return popupRoot.DesiredSize.Height;
                    }
                    var step1Height = PopupHeight();
                    ById<TextBox>(popup, "VaultName").Text = "MyNewVault";
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01);

                    // Step 1 -> Step 2 (② 保存先): no radio buttons; default path shown directly with "変更…"
                    Press(next1);
                    Assert.Equal(Visibility.Visible, back.Visibility);
                    Assert.Equal(Visibility.Collapsed, cancel.Visibility);
                    Assert.Equal(Visibility.Visible, next2.Visibility);
                    Assert.Empty(All<RadioButton>(popup));
                    Assert.Equal("/My Drive/CryptDrive/MyNewVault", ById<TextBlock>(popup, "VaultLocation").Text);
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01,
                        $"Expected constant CreateVault height across Step 1 ({step1Height:0.##}) and Step 2 ({PopupHeight():0.##})");

                    // 1st click on ChangeVaultLocation opens 520 DIP child folder picker over parent popup; canceling leaves parent open on Step 2
                    Press(ById<Button>(popup, "ChangeVaultLocation"));
                    Assert.False(popupClosed);
                    Assert.Equal(1, folderPickerOpens);
                    Assert.Equal(Visibility.Visible, ById<StackPanel>(popup, "CreateVaultSteps").Visibility);
                    Assert.Equal("/My Drive/CryptDrive/MyNewVault", ById<TextBlock>(popup, "VaultLocation").Text);

                    // 2nd click opens child folder picker again, creates "Work" inline (no AskName popup), chooses it -> updates Step 2
                    Press(ById<Button>(popup, "ChangeVaultLocation"));
                    Assert.False(popupClosed);
                    Assert.Equal(2, folderPickerOpens);
                    Assert.Equal(Visibility.Visible, ById<StackPanel>(popup, "CreateVaultSteps").Visibility);
                    Assert.Equal("/My Drive/Work/MyNewVault", ById<TextBlock>(popup, "VaultLocation").Text);

                    // Step 2 -> Step 3 (③ パスワード): 8-char minimum + inline length & match status; AutoUnlock ON; no ShowRecoveryKeyAfterCreate
                    Press(next2);
                    Assert.Equal(Visibility.Visible, create.Visibility);
                    Assert.False(create.IsEnabled);
                    Assert.NotSame(accentStyle, create.Style);
                    Assert.DoesNotContain(All<CheckBox>(popup), cb => System.Windows.Automation.AutomationProperties.GetAutomationId(cb) == "ShowRecoveryKeyAfterCreate");
                    Assert.True(ById<CheckBox>(popup, "AutoUnlockAfterCreate").IsChecked);
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01,
                        $"Expected constant CreateVault height on Step 3 empty ({PopupHeight():0.##} vs {step1Height:0.##})");

                    var secrets = All<SecretBox>(popup).ToList();
                    var lengthStatus = ById<StackPanel>(popup, "VaultPasswordLengthStatus");
                    var matchStatus = ById<StackPanel>(popup, "VaultPasswordMatchStatus");
                    Assert.Equal(Visibility.Hidden, lengthStatus.Visibility);
                    Assert.Equal(Visibility.Hidden, matchStatus.Visibility);

                    secrets[0].Password = "1234567";
                    Assert.Equal(Visibility.Visible, lengthStatus.Visibility);
                    Assert.Contains(All<TextBlock>(lengthStatus), tb => tb.Text == "最低 8 文字にしてください");
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01,
                        $"Expected constant CreateVault height when length status shows ({PopupHeight():0.##} vs {step1Height:0.##})");
                    secrets[1].Password = "1234567";
                    Assert.Equal(Visibility.Visible, matchStatus.Visibility);
                    Assert.Contains(All<TextBlock>(matchStatus), tb => tb.Text == "パスワードが一致しました！");
                    Assert.False(create.IsEnabled);
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01);

                    secrets[0].Password = "strong-passphrase";
                    Assert.Equal(Visibility.Hidden, lengthStatus.Visibility);
                    Assert.Contains(All<TextBlock>(matchStatus), tb => tb.Text == "パスワードが一致しません");
                    Assert.False(create.IsEnabled);
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01);

                    secrets[1].Password = "strong-passphrase";
                    Assert.Contains(All<TextBlock>(matchStatus), tb => tb.Text == "パスワードが一致しました！");
                    Assert.True(create.IsEnabled);
                    Assert.Same(accentStyle, create.Style);
                    Assert.True(Math.Abs(PopupHeight() - step1Height) < 0.01);

                    // Clicking "作成する" shows progress popup -> closes create popup -> shows "保管庫を作成しました！" popup -> shows Recovery Key popup
                    openedDialogs.Clear();
                    Press(create);
                    PumpUntil(() => sawRecoveryKeyText);
                    Assert.True(popupClosed);
                    Assert.True(sawProgressSpinner);
                    Assert.Equal(3, openedDialogs.Count);
                    Assert.Equal("CreatingVaultProgressDialog", openedDialogs[0].AutomationId);
                    Assert.Equal("VaultCreatedDialog", openedDialogs[1].AutomationId);
                    Assert.Equal("CryptDrive - MyNewVault", openedDialogs[2].Title);
                    Assert.Single(AppSettings.Load().Vaults);
                    Assert.True(NativeUnlock.IsUnlocked(AppSettings.Load().Vaults[0]));
                }
                finally
                {
                    foreach (var v in AppSettings.Load().Vaults) NativeUnlock.Forget(v);
                    CryptDriveWindow.DriveFolderSourceForTesting = prevFolderSource;
                    Dialogs.ShowForTesting = prevShow;
                    popup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            fakeDrive.Dispose();
            Reset();
        }
    }

    [Fact]
    public void ImportHelpBarMatchesAccountGroupFrameHoverVisualAndOpensModalPopupWithoutResizingParent()
    {
        Setup();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                Window? addPopup = null;
                Window? helpPopup = null;
                var prevShow = Dialogs.ShowForTesting;
                Dialogs.ShowForTesting = dlg => helpPopup = dlg;
                try
                {
                    var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var accountFrame = All<Border>(vaults).Single(b => b.Tag is string key && key == CryptDriveWindow.AccountKey("someone@example.com"));
                    var accountToggle = ById<ToggleButton>(accountFrame, "AccountGroupToggle");

                    addPopup = window.BuildAddVaultWindow();
                    Assert.Equal(CryptDriveWindow.AddVaultDialogWidth, addPopup.Width);
                    var help = ById<Border>(addPopup, "ImportHelp");
                    var header = ById<Button>(help, "ImportHelpButton");

                    Assert.Equal(new Thickness(8, 6, 8, 6), accountFrame.Padding);
                    Assert.Equal(accountFrame.Padding, help.Padding);
                    Assert.Equal(new Thickness(8, 8, 8, 8), accountToggle.Padding);
                    Assert.Equal(accountToggle.Padding, header.Padding);
                    Assert.Equal(Brushes.Transparent, header.Background);
                    Assert.Contains(All<TextBlock>(header), tb => tb.Text == "\uE76C");

                    var expectedHover = header.TryFindResource("SubtleFillColorSecondaryBrush");
                    Assert.NotNull(expectedHover);
                    header.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseEnterEvent });
                    Assert.Same(expectedHover, header.Background);
                    header.RaiseEvent(new System.Windows.Input.MouseEventArgs(System.Windows.Input.Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
                    Assert.Equal(Brushes.Transparent, header.Background);

                    // Measure parent popup content before and after clicking the notice bar: height must not change.
                    var addRoot = Assert.IsAssignableFrom<UIElement>(addPopup.Content);
                    addRoot.Measure(new Size(addPopup.Width, double.PositiveInfinity));
                    var heightBefore = addRoot.DesiredSize.Height;

                    Press(header);
                    Assert.NotNull(helpPopup);
                    Assert.Equal("Cryptomator や別のPCで作った保管庫を使うときの注意", helpPopup!.Title);
                    Assert.Equal(CryptDriveWindow.ImportHelpDialogWidth, helpPopup.Width);
                    var helpText = string.Join("\n", All<TextBlock>(helpPopup).Select(t => t.Text));
                    Assert.Contains("パスワードはそのまま使えます", helpText);
                    Assert.Contains("Cryptomator や別のPCで設定したパスワードで、そのまま解錠できます。", helpText);
                    Assert.Contains("回復キーは形式が異なります", helpText);
                    Assert.Contains("複数PCでそのまま同期できます", helpText);
                    Assert.Contains("Google ドライブ上に保存されるため", helpText);

                    addRoot.Measure(new Size(addPopup.Width, double.PositiveInfinity));
                    Assert.Equal(heightBefore, addRoot.DesiredSize.Height);

                    var helpClosed = false;
                    helpPopup.Closed += (_, _) => helpClosed = true;
                    var closeBtn = ById<Button>(helpPopup, "ImportHelpCloseButton");
                    Assert.Equal("閉じる", Words(closeBtn));
                    Assert.Equal(Dock.Left, DockPanel.GetDock(closeBtn));
                    Assert.Equal(new Thickness(0), closeBtn.Margin);
                    Assert.False(closeBtn.IsDefault);
                    Assert.True(closeBtn.IsCancel);
                    Assert.NotSame(helpPopup.TryFindResource("AccentButtonStyle"), closeBtn.Style);
                    Press(closeBtn);
                    Assert.True(helpClosed);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    helpPopup?.Close();
                    addPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    private sealed class FakeDriveSearchHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public void ImportVaultSkipsConfirmationAlwaysQueriesFreshAndSupportsSelectAllBar()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "import-popups-settings.json");
        new AppSettings().Save();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

                    var includeSecondVault = false;
                    var returnEmptyVaults = false;
                    var fakeDrive = new FakeDriveSearchHandler(req =>
                    {
                        var url = req.RequestUri?.ToString() ?? "";
                        if (url.Contains("vault.cryptomator", StringComparison.Ordinal))
                        {
                            var filesJson = returnEmptyVaults
                                ? """{"files":[]}"""
                                : includeSecondVault
                                    ? """{"files":[{"id":"cfg1","name":"vault.cryptomator","parents":["folder1"]},{"id":"cfg2","name":"vault.cryptomator","parents":["folder2"]}]}"""
                                    : """{"files":[{"id":"cfg1","name":"vault.cryptomator","parents":["folder1"]}]}""";
                            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                            {
                                Content = new StringContent(filesJson, System.Text.Encoding.UTF8, "application/json")
                            };
                        }
            if (url.Contains("/files/folder1", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"folder1","name":"MyVault","mimeType":"application/vnd.google-apps.folder","parents":["root"],"ownedByMe":true}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/folder2", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"folder2","name":"SecondVault","mimeType":"application/vnd.google-apps.folder","parents":["root"],"ownedByMe":true}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/root", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"root","name":"My Drive","mimeType":"application/vnd.google-apps.folder"}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"files":[]}""", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        registry.AddForTesting("alice@example.com", sub: "sub-alice");
        Google.GoogleAccounts.ForTesting.Value = registry;

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                Window? addPopup = null;
                Window? drivePopup = null;
                var childWindowsOpened = new List<string>();
                var prevShow = Dialogs.ShowForTesting;
                try
                {
                    Dialogs.ShowForTesting = dlg =>
                    {
                        childWindowsOpened.Add(dlg.Title);
                        if (dlg.Title == "Google ドライブ内の保管庫") drivePopup = dlg;
                    };
                    addPopup = window.BuildAddVaultWindow();
                    var addPopupClosed = false;
                    addPopup.Closed += (_, _) => addPopupClosed = true;
                    Assert.Equal(CryptDriveWindow.AddVaultDialogWidth, addPopup.Width);

                    var fromDrive = ById<Border>(addPopup, "ImportFromDrive");
                    var fromPc = ById<Border>(addPopup, "ImportFromPc");
                    var accountBox = ById<ComboBox>(addPopup, "CloudAccount");
                    var accountRow = Assert.IsType<Grid>(accountBox.Parent);
                    var addInner = Assert.IsType<StackPanel>(ById<ScrollViewer>(addPopup, "AddVaultScroll").Content);

                    // Target account picker sits outside and above ImportFromDrive; both card buttons are right-aligned.
                    Assert.DoesNotContain(All<ComboBox>(fromDrive), b => ReferenceEquals(b, accountBox));
                    Assert.DoesNotContain(All<TextBlock>(fromDrive), t => t.Text == "対象のアカウント");
                    Assert.True(addInner.Children.IndexOf(accountRow) >= 0 && addInner.Children.IndexOf(accountRow) < addInner.Children.IndexOf(fromDrive));
                    Assert.True(addInner.Children.IndexOf(fromDrive) < addInner.Children.IndexOf(fromPc));
                    Assert.Contains(All<TextBlock>(fromDrive), t => t.Text == "Google ドライブ内の保管庫を検索して、このPCに追加します。");
                    Assert.DoesNotContain(All<TextBlock>(fromDrive), t => t.Text.Contains("vault.cryptomator", StringComparison.Ordinal));
                    Assert.Contains(All<TextBlock>(fromPc), t => t.Text == "PC や外付けドライブにある保管庫を Google ドライブへアップロードします。元の保管庫はそのまま残ります。");

                    var searchBtn = ById<Button>(fromDrive, "SearchDriveVaultsButton");
                    var uploadBtn = ById<Button>(fromPc, "UploadLocalVaultButton");
                    var addCloseBtn = ById<Button>(addPopup, "AddVaultClose");
                    var addAccent = addPopup.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(addAccent);
                    Assert.Equal(HorizontalAlignment.Right, searchBtn.HorizontalAlignment);
                    Assert.Equal(0, searchBtn.Margin.Right);
                    Assert.Same(addAccent, searchBtn.Style);
                    Assert.Equal(HorizontalAlignment.Right, uploadBtn.HorizontalAlignment);
                    Assert.Equal(0, uploadBtn.Margin.Right);
                    Assert.Same(addAccent, uploadBtn.Style);
                    Assert.Equal("閉じる", Words(addCloseBtn));
                    Assert.Equal(Dock.Left, DockPanel.GetDock(addCloseBtn));
                    Assert.Equal(new Thickness(0), addCloseBtn.Margin);
                    Assert.True(addCloseBtn.IsCancel);
                    Assert.False(addCloseBtn.IsDefault);
                    Assert.NotSame(addAccent, addCloseBtn.Style);

                    // First click: opens 560 DIP child popup directly (no pre-search confirmation!) while parent stays open behind it.
                    Press(searchBtn);
                    Assert.False(addPopupClosed);
                    Assert.Equal("既存の保管庫を取り込み", addPopup.Title);
                    Assert.Equal(["Google ドライブ内の保管庫"], childWindowsOpened);
                    Assert.NotNull(drivePopup);
                    Assert.Equal(CryptDriveWindow.DriveVaultsDialogWidth, drivePopup!.Width);
                    Assert.Contains(All<TextBlock>(drivePopup), t => t.Text == "Google ドライブ · alice@example.com");

                    var driveClosed = false;
                    drivePopup.Closed += (_, _) => driveClosed = true;
                    var driveAccent = drivePopup.TryFindResource("AccentButtonStyle");
                    var cancelBtn = ById<Button>(drivePopup, "DriveVaultsCancelButton");
                    var rescanBtn = ById<Button>(drivePopup, "RescanDriveVaultsButton");
                    var importBtn = ById<Button>(drivePopup, "ImportSelectedDriveVaultsButton");
                    Assert.Equal("やめる", Words(cancelBtn));
                    Assert.True(cancelBtn.IsCancel);
                    Assert.Equal(Dock.Left, DockPanel.GetDock(cancelBtn));
                    Assert.Equal(new Thickness(0), cancelBtn.Margin);
                    Assert.NotSame(driveAccent, cancelBtn.Style);

                    var rightPanel = Assert.IsType<StackPanel>(rescanBtn.Parent);
                    Assert.Same(rightPanel, importBtn.Parent);
                    Assert.Equal(HorizontalAlignment.Right, rightPanel.HorizontalAlignment);
                    Assert.Equal(["再読み込み", "取り込む"], rightPanel.Children.OfType<Button>().Select(Words));
                    Assert.Equal(new Thickness(0), rescanBtn.Margin);
                    Assert.Equal(new Thickness(8, 0, 0, 0), importBtn.Margin);

                    // Measure constant window height across searching, populated candidates, and empty candidates.
                    var driveRoot = Assert.IsAssignableFrom<UIElement>(drivePopup.Content);
                    Assert.NotNull(ById<Grid>(drivePopup, "DriveVaultsBodyHost"));
                    driveRoot.Measure(new Size(drivePopup.Width, double.PositiveInfinity));
                    var searchingHeight = driveRoot.DesiredSize.Height;

                    // Wait for background Drive search to populate the checkbox rows (default all selected).
                    var scroll = ById<ScrollViewer>(drivePopup, "DriveVaultsScroll");
                    PumpUntil(() => All<CheckBox>(scroll).Any());
                    driveRoot.Measure(new Size(drivePopup.Width, double.PositiveInfinity));
                    var populatedHeight = driveRoot.DesiredSize.Height;
                    Assert.True(Math.Abs(populatedHeight - searchingHeight) < 0.01,
                        $"Expected DriveVaultsWindow height to stay constant ({searchingHeight:0.##} vs {populatedHeight:0.##})");
                    Assert.Contains(All<TextBlock>(scroll), t => t.Text == "MyVault");
                    Assert.Single(All<Button>(drivePopup), b => Words(b) == "取り込む");
                    Assert.True(rescanBtn.IsEnabled);
                    Assert.True(importBtn.IsEnabled);
                    Assert.True(importBtn.IsDefault);
                    Assert.Same(driveAccent, importBtn.Style);
                    Assert.Equal(Visibility.Visible, ById<Border>(drivePopup, "SelectAllDriveVaultsBar").Visibility);
                    Assert.Equal(true, ById<CheckBox>(drivePopup, "SelectAllDriveVaultsCheckBox").IsChecked);
                    Assert.Equal("1 / 1 件選択中", ById<TextBlock>(drivePopup, "SelectedDriveVaultsCount").Text);

                    // Rescan with empty results: height must still be identical (0.0 DIP delta).
                    returnEmptyVaults = true;
                    Press(rescanBtn);
                    PumpUntil(() => rescanBtn.IsEnabled && !All<CheckBox>(scroll).Any());
                    Assert.Equal(Visibility.Collapsed, ById<Border>(drivePopup, "SelectAllDriveVaultsBar").Visibility);
                    driveRoot.Measure(new Size(drivePopup.Width, double.PositiveInfinity));
                    var emptyHeight = driveRoot.DesiredSize.Height;
                    Assert.True(Math.Abs(emptyHeight - searchingHeight) < 0.01,
                        $"Expected DriveVaultsWindow empty height ({emptyHeight:0.##}) to equal searching height ({searchingHeight:0.##})");
                    returnEmptyVaults = false;

                    // Clicking "やめる" closes ONLY _driveVaultsWindow, revealing the steady _addVaultWindow behind it!
                    Press(cancelBtn);
                    Assert.True(driveClosed);
                    Assert.False(addPopupClosed);
                    Assert.Equal("既存の保管庫を取り込み", addPopup.Title);
                    Assert.NotNull(ById<Border>(addPopup, "ImportFromDrive"));

                    // Drive adds a 2nd vault between searches; clicking search again always queries fresh results!
                    drivePopup = null;
                    includeSecondVault = true;
                    Press(ById<Button>(addPopup, "SearchDriveVaultsButton"));
                    Assert.False(addPopupClosed);
                    Assert.NotNull(drivePopup);
                    scroll = ById<ScrollViewer>(drivePopup!, "DriveVaultsScroll");
                    PumpUntil(() => All<CheckBox>(scroll).Count() == 2);

                    var selectAllCheck = ById<CheckBox>(drivePopup, "SelectAllDriveVaultsCheckBox");
                    var countText = ById<TextBlock>(drivePopup, "SelectedDriveVaultsCount");
                    importBtn = ById<Button>(drivePopup, "ImportSelectedDriveVaultsButton");
                    var rowBoxes = All<CheckBox>(scroll).ToList();

                    // Default all selected
                    Assert.Equal(true, selectAllCheck.IsChecked);
                    Assert.Equal("2 / 2 件選択中", countText.Text);
                    Assert.All(rowBoxes, b => Assert.True(b.IsChecked));
                    Assert.True(importBtn.IsEnabled);

                    // Click SelectAll when all checked -> goes straight to all unchecked (never stops on null)
                    selectAllCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(false, selectAllCheck.IsChecked);
                    Assert.Equal("0 / 2 件選択中", countText.Text);
                    Assert.All(rowBoxes, b => Assert.False(b.IsChecked));
                    Assert.False(importBtn.IsEnabled);
                    Assert.False(importBtn.IsDefault);
                    Assert.NotSame(driveAccent, importBtn.Style);
                    Assert.Equal("取り込む保管庫にチェックを入れてください", importBtn.ToolTip);

                    // Click SelectAll when none checked -> all checked
                    selectAllCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(true, selectAllCheck.IsChecked);
                    Assert.Equal("2 / 2 件選択中", countText.Text);
                    Assert.All(rowBoxes, b => Assert.True(b.IsChecked));

                    // Uncheck 1 row -> partial (null)
                    rowBoxes[0].IsChecked = false;
                    Assert.Null(selectAllCheck.IsChecked);
                    Assert.Equal("1 / 2 件選択中", countText.Text);
                    Assert.True(importBtn.IsEnabled);

                    // Click SelectAll when partial -> all checked, then click again -> all unchecked
                    selectAllCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(true, selectAllCheck.IsChecked);
                    Assert.Equal("2 / 2 件選択中", countText.Text);
                    Assert.All(rowBoxes, b => Assert.True(b.IsChecked));

                    selectAllCheck.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(false, selectAllCheck.IsChecked);
                    Assert.Equal("0 / 2 件選択中", countText.Text);
                    Assert.Equal(["Google ドライブ内の保管庫", "Google ドライブ内の保管庫"], childWindowsOpened);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    drivePopup?.Close();
                    addPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            fakeDrive.Dispose();
            Reset();
        }
    }

    [Fact]
    public void SignedOutVaultTopButtonsShowLoginRequiredPopupAndOpenTargetPopupAfterSignIn()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "signedout-gate-settings.json");
        new AppSettings().Save();
        var clientJson = Path.Combine(_root, "signedout-gate-client.json");
        File.WriteAllText(clientJson, """{"installed":{"client_id":"gate-client","project_id":"gate-proj","client_secret":"gate-secret"}}""");

        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevClient = Google.GoogleAuth.ClientFileForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        var prevOpenBrowser = CryptDriveWindow.OpenBrowserForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        Google.GoogleAuth.ClientFileForTesting.Value = clientJson;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        static Google.GoogleAccountRegistry NewRegistry(string folder, string email, string sub, out Action<string> completeCallback)
        {
            var pending = System.Threading.Channels.Channel.CreateUnbounded<MemoryStream>();
            completeCallback = signInUrl =>
            {
                var query = new Uri(signInUrl).Query.TrimStart('?').Split('&')
                    .Select(p => p.Split('=', 2))
                    .ToDictionary(p => p[0], p => p.Length > 1 ? Uri.UnescapeDataString(p[1]) : "");
                var redirect = new Uri($"{query["redirect_uri"]}/?state={Uri.EscapeDataString(query["state"])}&code=test-code");
                var req = System.Text.Encoding.ASCII.GetBytes($"GET {redirect.PathAndQuery} HTTP/1.1\r\nHost: {redirect.Authority}\r\nConnection: close\r\n\r\n");
                var stream = new MemoryStream();
                stream.Write(req);
                stream.Position = 0;
                pending.Writer.TryWrite(stream);
            };
            var payload = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($$"""{"email":"{{email}}","sub":"{{sub}}"}"""))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var idToken = $"header.{payload}.sig";
            return new Google.GoogleAccountRegistry(folder, null)
            {
                DriveCheckForTesting = (_, _) => Task.CompletedTask,
                FlowForTesting = () => new Google.GoogleAuth
                {
                    OfficialPageCheckForTesting = _ => Task.FromResult(false),
                    AcceptForTesting = async ct => await pending.Reader.ReadAsync(ct),
                    PostTokenForTesting = (_, _) => Task.FromResult<System.Text.Json.Nodes.JsonNode>(new System.Text.Json.Nodes.JsonObject
                    {
                        ["access_token"] = "access-token",
                        ["refresh_token"] = "refresh-token",
                        ["expires_in"] = 3600,
                        ["scope"] = "openid https://www.googleapis.com/auth/userinfo.email " + Google.GoogleAuth.DriveScope,
                        ["id_token"] = idToken
                    })
                }
            };
        }

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var registry1 = NewRegistry(Path.Combine(_root, "acc-create"), "alice@example.com", "sub-alice", out var completeCreateOAuth);
                Google.GoogleAccounts.ForTesting.Value = registry1;

                var window = NewWindow();
                window.WindowStartupLocation = WindowStartupLocation.Manual;
                window.Left = -20000;
                window.Top = -20000;
                window.ShowActivated = false;
                window.Show();

                var prevShow = Dialogs.ShowForTesting;
                var openedTitles = new List<string>();
                Window? lastTargetPopup = null;
                try
                {
                    var vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var top = ById<Grid>(vaults, "VaultTopButtons");
                    var importBtn = All<Button>(top).Single(b => Words(b) == "既存の保管庫を取り込み");
                    var createBtn = All<Button>(top).Single(b => Words(b) == "保管庫を新規作成");

                    // 1. Clicking "保管庫を新規作成" while signed out shows the 480 DIP login-required popup; cancelling stops there.
                    Dialogs.ShowForTesting = dlg =>
                    {
                        openedTitles.Add(dlg.Title);
                        if (dlg.Title == "Google アカウントへのログインが必要です")
                        {
                            Assert.Equal(480, dlg.Width);
                            var bodyText = string.Join("\n", All<TextBlock>(dlg).Select(t => t.Text));
                            Assert.Contains("新しい保管庫を作成するには、保存先の Google アカウントにログインしてください。", bodyText);
                            var cancelBtn = ById<Button>(dlg, "ConfirmCancelButton");
                            var okBtn = ById<Button>(dlg, "ConfirmOkButton");
                            Assert.Equal("やめる", Words(cancelBtn));
                            Assert.Equal(Dock.Left, DockPanel.GetDock(cancelBtn));
                            Assert.Equal(new Thickness(0), cancelBtn.Margin);
                            Assert.Equal("Google にログイン", Words(okBtn));
                            var accent = dlg.TryFindResource("AccentButtonStyle");
                            Assert.NotNull(accent);
                            Assert.Same(accent, okBtn.Style);
                            Press(cancelBtn);
                        }
                    };
                    Press(createBtn);
                    Assert.Equal(["Google アカウントへのログインが必要です"], openedTitles);

                    // 2. Confirming opens OAuth guide dialog; cancelling OAuth does not open "新しい保管庫を作成".
                    openedTitles.Clear();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        openedTitles.Add(dlg.Title);
                        if (dlg.Title == "Google アカウントへのログインが必要です")
                            Press(ById<Button>(dlg, "ConfirmOkButton"));
                        else if (dlg.Title == "Google アカウントにログイン")
                            dlg.Close();
                    };
                    Press(createBtn);
                    Assert.Equal(["Google アカウントへのログインが必要です", "Google アカウントにログイン"], openedTitles);

                    // 3. Confirming and completing OAuth suppresses "ログイン完了" and opens the 640 DIP CreateVault modal popup.
                    openedTitles.Clear();
                    lastTargetPopup = null;
                    CryptDriveWindow.OpenBrowserForTesting.Value = completeCreateOAuth;
                    Dialogs.ShowForTesting = dlg =>
                    {
                        openedTitles.Add(dlg.Title);
                        if (dlg.Title == "Google アカウントへのログインが必要です")
                            Press(ById<Button>(dlg, "ConfirmOkButton"));
                        else if (dlg.Title == "Google アカウントにログイン")
                            Press(ById<Button>(dlg, "StartBrowserSignInButton"));
                        else if (dlg.Title == "新しい保管庫を作成")
                            lastTargetPopup = dlg;
                    };
                    Press(createBtn);
                    PumpUntil(() => lastTargetPopup is not null);
                    Assert.DoesNotContain("ログイン完了", openedTitles);
                    Assert.Equal(["Google アカウントへのログインが必要です", "Google アカウントにログイン", "新しい保管庫を作成"], openedTitles);
                    Assert.Equal(CryptDriveWindow.CreateVaultDialogWidth, lastTargetPopup!.Width);
                    Assert.NotNull(ById<StackPanel>(lastTargetPopup, "CreateVaultSteps"));
                    lastTargetPopup.Close();
                    lastTargetPopup = null;

                    // 4. Signed out again: clicking "既存の保管庫を取り込み" shows its dedicated login-required popup,
                    //    and completing OAuth suppresses "ログイン完了" and opens the 640 DIP AddVault modal popup.
                    var registry2 = NewRegistry(Path.Combine(_root, "acc-import"), "bob@example.com", "sub-bob", out var completeImportOAuth);
                    Google.GoogleAccounts.ForTesting.Value = registry2;
                    CryptDriveWindow.OpenBrowserForTesting.Value = completeImportOAuth;
                    vaults = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    top = ById<Grid>(vaults, "VaultTopButtons");
                    importBtn = All<Button>(top).Single(b => Words(b) == "既存の保管庫を取り込み");
                    openedTitles.Clear();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        openedTitles.Add(dlg.Title);
                        if (dlg.Title == "Google アカウントへのログインが必要です")
                        {
                            Assert.Equal(480, dlg.Width);
                            var bodyText = string.Join("\n", All<TextBlock>(dlg).Select(t => t.Text));
                            Assert.Contains("既存の保管庫を取り込むには、Google アカウントにログインしてください。", bodyText);
                            var cancelBtn = ById<Button>(dlg, "ConfirmCancelButton");
                            var okBtn = ById<Button>(dlg, "ConfirmOkButton");
                            Assert.Equal("やめる", Words(cancelBtn));
                            Assert.Equal(Dock.Left, DockPanel.GetDock(cancelBtn));
                            Assert.Equal(new Thickness(0), cancelBtn.Margin);
                            Assert.Equal("Google にログイン", Words(okBtn));
                            var accent = dlg.TryFindResource("AccentButtonStyle");
                            Assert.NotNull(accent);
                            Assert.Same(accent, okBtn.Style);
                            Press(okBtn);
                        }
                        else if (dlg.Title == "Google アカウントにログイン")
                            Press(ById<Button>(dlg, "StartBrowserSignInButton"));
                        else if (dlg.Title == "既存の保管庫を取り込み")
                            lastTargetPopup = dlg;
                    };
                    Press(importBtn);
                    PumpUntil(() => lastTargetPopup is not null);
                    Assert.DoesNotContain("ログイン完了", openedTitles);
                    Assert.Equal(["Google アカウントへのログインが必要です", "Google アカウントにログイン", "既存の保管庫を取り込み"], openedTitles);
                    Assert.Equal(CryptDriveWindow.AddVaultDialogWidth, lastTargetPopup!.Width);
                    Assert.NotNull(ById<Border>(lastTargetPopup, "ImportFromDrive"));
                    lastTargetPopup.Close();
                    lastTargetPopup = null;
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    lastTargetPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            CryptDriveWindow.OpenBrowserForTesting.Value = prevOpenBrowser;
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            Google.GoogleAuth.ClientFileForTesting.Value = prevClient;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void TopmostBrowserReturnTarget_IgnoresUnrelatedTopLevelWindowsAndSelectsOwnedModal()
    {
        OnSta(() =>
        {
            var main = NewWindow();
            main.ShowActivated = false;
            main.ShowInTaskbar = false;
            main.Left = -20000;
            main.Top = -20000;
            Window? unrelated = null;
            Window? unrelatedChild = null;
            Window? ownedModal = null;
            Window? nestedModal = null;
            try
            {
                main.Show();

                // Independent visible window (Owner == null, like VaultExplorerWindow) and its own child dialog.
                unrelated = new Window { Width = 120, Height = 80, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
                unrelated.Show();
                unrelatedChild = new Window { Owner = unrelated, Width = 100, Height = 60, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
                unrelatedChild.Show();

                // Without any modal owned by main, unrelated windows must never be returned.
                Assert.Same(main, main.TopmostBrowserReturnTarget([main, unrelated, unrelatedChild]));

                // With a modal owned by main, TopmostBrowserReturnTarget returns that owned modal (and ignores later unrelated windows).
                ownedModal = new Window { Owner = main, Width = 100, Height = 60, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
                ownedModal.Show();
                Assert.Same(ownedModal, main.TopmostBrowserReturnTarget([main, ownedModal, unrelated, unrelatedChild]));

                // Nested child modal (Owner chain: nestedModal -> ownedModal -> main) is preferred over its parent modal.
                nestedModal = new Window { Owner = ownedModal, Width = 90, Height = 50, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000 };
                nestedModal.Show();
                Assert.Same(nestedModal, main.TopmostBrowserReturnTarget([main, ownedModal, nestedModal, unrelated, unrelatedChild]));
            }
            finally
            {
                nestedModal?.Close();
                ownedModal?.Close();
                unrelatedChild?.Close();
                unrelated?.Close();
                main.AllowClose = true;
                main.Close();
            }
        });
    }

    [Fact]
    public void ComeToFront_SkipsHiddenWindowRestoresMinimizedAndBringForwardKeepsMainHiddenBehindStandaloneWizard()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "come-to-front-settings.json");
        new AppSettings().Save();
        var prevClientFile = Google.GoogleAuth.ClientFileForTesting.Value;
        var prevSignedIn = Google.GoogleAccount.SignedInForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "missing-client.json");
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAccounts.ForTesting.Value = new Google.GoogleAccountRegistry(null, null);
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var prevShow = Dialogs.ShowForTesting;
                var main = NewWindow();
                Window? standalone = null;
                try
                {
                    Dialogs.ShowForTesting = _ => { };

                    // 1. ComeToFront is a safe no-op on a non-visible window (does not show or change WindowState).
                    standalone = new Window { Width = 140, Height = 90, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, WindowState = WindowState.Minimized };
                    CryptDriveWindow.ComeToFront(standalone);
                    Assert.False(standalone.IsVisible);
                    Assert.Equal(WindowState.Minimized, standalone.WindowState);

                    // 2. ComeToFront restores WindowState.Minimized to WindowState.Normal when the window is visible.
                    standalone.Show();
                    standalone.WindowState = WindowState.Minimized;
                    Assert.True(standalone.IsVisible);
                    CryptDriveWindow.ComeToFront(standalone);
                    Assert.Equal(WindowState.Normal, standalone.WindowState);
                    standalone.Close();
                    standalone = null;

                    // 3. When main is hidden while the standalone Google Setup Wizard is visible, BringForwardFromBrowser()
                    //    must NOT unhide main and must restore/bring forward the standalone wizard instead.
                    var wizardChecked = false;
                    Dialogs.ShowForTesting = dialog =>
                    {
                        dialog.ShowActivated = false;
                        dialog.ShowInTaskbar = false;
                        dialog.Left = -20000;
                        dialog.Top = -20000;
                        dialog.Show();
                        dialog.WindowState = WindowState.Minimized;
                        Assert.False(main.IsVisible);
                        Assert.True(dialog.IsVisible);

                        main.BringForwardFromBrowser();

                        Assert.False(main.IsVisible);
                        Assert.Equal(WindowState.Normal, dialog.WindowState);
                        Assert.Same(dialog, main.TopmostBrowserReturnTarget([main, dialog]));
                        wizardChecked = true;
                        dialog.Close();
                    };

                    main.ShowGoogleSetupWizardDialog(standaloneFirstWindow: true);
                    Assert.True(wizardChecked);
                    Assert.False(main.IsVisible);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    standalone?.Close();
                    main.AllowClose = true;
                    main.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAuth.ClientFileForTesting.Value = prevClientFile;
            Google.GoogleAccount.SignedInForTesting.Value = prevSignedIn;
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            Reset();
        }
    }

    [Fact]
    public void DriveVaultsPopupSupportsMultiSelectImportAndKeepsSelectionOnFirstCancel()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "multi-import-settings.json");
        new AppSettings().Save();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var id1 = "multi-" + Guid.NewGuid().ToString("N");
        var id2 = "multi-" + Guid.NewGuid().ToString("N");
        var folder1 = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-one"), "pass-one").Folder;
        var folder2 = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-two"), "pass-two").Folder;
        VaultStorage.Register(new DriveFolder(VaultStorage.GoogleDrivePrefix + id1, folder1));
        VaultStorage.Register(new DriveFolder(VaultStorage.GoogleDrivePrefix + id2, folder2));

        var fakeDrive = new FakeDriveSearchHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (url.Contains("vault.cryptomator", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"files":[{"id":"cfg1","name":"vault.cryptomator","parents":["{{id1}}"]},{"id":"cfg2","name":"vault.cryptomator","parents":["{{id2}}"]}]}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains($"/files/{id1}", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"id":"{{id1}}","name":"VaultOne","mimeType":"application/vnd.google-apps.folder","parents":["root"],"ownedByMe":true}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains($"/files/{id2}", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent($$"""{"id":"{{id2}}","name":"VaultTwo","mimeType":"application/vnd.google-apps.folder","parents":["root"],"ownedByMe":true}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/root", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"id":"root","name":"My Drive","mimeType":"application/vnd.google-apps.folder"}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("""{"files":[]}""", System.Text.Encoding.UTF8, "application/json")
            };
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        var session = registry.AddForTesting("alice@example.com", sub: "sub-alice");
        Google.GoogleAccounts.ForTesting.Value = registry;

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                Window? addPopup = null;
                Window? drivePopup = null;
                var prevShow = Dialogs.ShowForTesting;
                var childWindowsOpened = new List<string>();
                string? doneDialogMessage = null;
                var cancelFirstUnlock = true;
                try
                {
                    Dialogs.ShowForTesting = dlg =>
                    {
                        childWindowsOpened.Add(dlg.Title);
                        if (dlg.Title == "Google ドライブ内の保管庫")
                        {
                            drivePopup = dlg;
                        }
                        else if (dlg.Title == "CryptDrive - VaultOne")
                        {
                            // Auto-unlock checked by default
                            var autoCheck = All<CheckBox>(dlg).Single();
                            Assert.True(autoCheck.IsChecked);
                            var dlgClosed = false;
                            dlg.Closed += (_, _) => dlgClosed = true;
                            if (cancelFirstUnlock)
                            {
                                // Cancel on 1st unlock prompt -> returns to _driveVaultsWindow preserving selection
                                Press(All<Button>(dlg).Single(b => Words(b) == "しない"));
                                Assert.True(dlgClosed);
                            }
                            else
                            {
                                Assert.Contains(All<TextBlock>(dlg), t => t.Text.Contains("（1 / 2 件目）", StringComparison.Ordinal));
                                All<SecretBox>(dlg).Single().Password = "pass-one";
                                Press(All<Button>(dlg).Single(b => Words(b) == "取り込んで解錠"));
                                PumpUntil(() => dlgClosed);
                            }
                        }
                        else if (dlg.Title == "CryptDrive - VaultTwo")
                        {
                            Assert.True(All<CheckBox>(dlg).Single().IsChecked);
                            Assert.Contains(All<TextBlock>(dlg), t => t.Text.Contains("（2 / 2 件目）", StringComparison.Ordinal));
                            var dlgClosed = false;
                            dlg.Closed += (_, _) => dlgClosed = true;
                            All<SecretBox>(dlg).Single().Password = "pass-two";
                            Press(All<Button>(dlg).Single(b => Words(b) == "取り込んで解錠"));
                            PumpUntil(() => dlgClosed);
                        }
                        else if (dlg.Title == "保管庫を追加しました")
                        {
                            doneDialogMessage = string.Join("\n", All<TextBlock>(dlg).Select(t => t.Text));
                            Press(ById<Button>(dlg, "MessageDialogOkButton"));
                        }
                    };
                    addPopup = window.BuildAddVaultWindow();
                    var addPopupClosed = false;
                    addPopup.Closed += (_, _) => addPopupClosed = true;

                    // Clicking SearchDriveVaultsButton opens _driveVaultsWindow over _addVaultWindow
                    Press(ById<Button>(addPopup, "SearchDriveVaultsButton"));
                    Assert.False(addPopupClosed);
                    Assert.NotNull(drivePopup);
                    var drivePopupClosed = false;
                    drivePopup!.Closed += (_, _) => drivePopupClosed = true;

                    var scroll = ById<ScrollViewer>(drivePopup, "DriveVaultsScroll");
                    PumpUntil(() => All<CheckBox>(scroll).Count() == 2);

                    var boxes = All<CheckBox>(scroll).ToList();
                    var importBtn = ById<Button>(drivePopup, "ImportSelectedDriveVaultsButton");
                    // Default all selected; uncheck VaultTwo to verify manual edit is preserved when canceling 1st password dialog
                    Assert.All(boxes, b => Assert.True(b.IsChecked));
                    boxes[1].IsChecked = false;
                    Assert.True(importBtn.IsEnabled);

                    // Click Import -> opens AskSecretWithOption for VaultOne -> canceled -> both popups remain open and selection [true, false] is preserved
                    Press(importBtn);
                    Assert.False(drivePopupClosed);
                    Assert.False(addPopupClosed);
                    Assert.Empty(AppSettings.Load().Vaults);
                    var boxesAfterCancel = All<CheckBox>(scroll).ToList();
                    Assert.Equal([true, false], boxesAfterCancel.Select(b => b.IsChecked == true));

                    // Re-check VaultTwo and unlock BOTH VaultOne and VaultTwo sequentially via AskSecretWithOption
                    cancelFirstUnlock = false;
                    boxesAfterCancel[1].IsChecked = true;
                    Press(ById<Button>(drivePopup, "ImportSelectedDriveVaultsButton"));

                    // Closes BOTH _driveVaultsWindow and _addVaultWindow, reloads settings, and shows completion dialog
                    Assert.True(drivePopupClosed);
                    Assert.True(addPopupClosed);
                    Assert.NotNull(doneDialogMessage);
                    Assert.Contains("2 個の保管庫を追加して解錠しました", doneDialogMessage);
                    Assert.Equal(CryptDriveWindow.Page.Vaults, window.CurrentPageForTesting);
                    var saved = AppSettings.Load().Vaults;
                    Assert.Equal(2, saved.Count);
                    Assert.Equal(["VaultOne", "VaultTwo"], saved.Select(v => v.Name));
                    Assert.All(saved, v => Assert.True(NativeUnlock.IsUnlocked(v)));
                }
                finally
                {
                    foreach (var v in AppSettings.Load().Vaults) NativeUnlock.Forget(v);
                    Dialogs.ShowForTesting = prevShow;
                    drivePopup?.Close();
                    addPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            fakeDrive.Dispose();
            Reset();
        }
    }

    [Fact]
    public void CreateVaultAllThreeStepsFitDefaultWindowHeightAndLocationRadiosWork()
    {
        Setup();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                var prevShow = Dialogs.ShowForTesting;
                try
                {
                    var viewport = CryptDriveWindow.DefaultHeight - CryptDriveWindow.HeaderHeight - 1;
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    var width = page.Width + page.Margin.Left + page.Margin.Right;
                    Assert.Contains(All<TextBlock>(page), tb => tb.Text == "Google ドライブ上に新しい保管庫を作成します。");

                    // Step 1 fits without scrolling
                    var h1 = Height(page, width);
                    Assert.True(h1 <= viewport, $"Step 1 height {h1:0} exceeded viewport {viewport:0}");

                    // Step 2 fits without scrolling, has no radio buttons, and canceling the folder picker preserves the default location
                    Press(ById<Button>(page, "CreateVaultNext1"));
                    var h2 = Height(page, width);
                    Assert.True(h2 <= viewport, $"Step 2 height {h2:0} exceeded viewport {viewport:0}");

                    Assert.Empty(All<RadioButton>(page));
                    var beforeLocation = ById<TextBlock>(page, "VaultLocation").Text;
                    var sawFolderPicker = false;
                    Dialogs.ShowForTesting = dlg =>
                    {
                        if (dlg.Title == "Google ドライブの作成場所を選ぶ")
                        {
                            sawFolderPicker = true;
                            Press(All<Button>(dlg).Single(b => Words(b) == "やめる" && b.IsCancel));
                        }
                    };
                    Press(ById<Button>(page, "ChangeVaultLocation"));
                    Assert.True(sawFolderPicker);
                    Assert.Equal(beforeLocation, ById<TextBlock>(page, "VaultLocation").Text);

                    // Step 3 fits without scrolling initially AND when both inline password status rows are visible
                    Press(ById<Button>(page, "CreateVaultNext2"));
                    var h3 = Height(page, width);
                    Assert.True(h3 <= viewport, $"Step 3 height {h3:0} exceeded viewport {viewport:0}");
                    var secrets = All<SecretBox>(page).ToList();
                    secrets[0].Password = "short";
                    secrets[1].Password = "mismatch";
                    Assert.Equal(Visibility.Visible, ById<StackPanel>(page, "VaultPasswordLengthStatus").Visibility);
                    Assert.Equal(Visibility.Visible, ById<StackPanel>(page, "VaultPasswordMatchStatus").Visibility);
                    var h3WithStatus = Height(page, width);
                    Assert.True(h3WithStatus <= viewport, $"Step 3 height with status rows {h3WithStatus:0} exceeded viewport {viewport:0}");
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void ZeroVaultsPageShowsUnifiedEmptyAccountCardInsteadOfOnboardingCards()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "zero-vaults-settings.json");
        new AppSettings().Save();
        Google.GoogleAccount.SignedInForTesting.Value = "solo@example.com";
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var texts = All<TextBlock>(page).Select(t => t.Text).ToList();
                    Assert.DoesNotContain("保管庫を新規作成（はじめての方におすすめ）", texts);
                    Assert.DoesNotContain("既存の保管庫を取り込み（Cryptomator 形式対応）", texts);
                    Assert.DoesNotContain("Google ドライブにある保管庫を取り込む", texts);

                    var emptyCard = ById<StackPanel>(page, "EmptyAccountCard");
                    Assert.Contains(All<TextBlock>(emptyCard), t => t.Text == "このアカウントにはまだ保管庫がありません");
                    var importBtn = ById<Button>(emptyCard, "EmptyAccountImportVault");
                    var createBtn = ById<Button>(emptyCard, "EmptyAccountCreateVault");
                    Assert.Equal(["既存の保管庫を取り込み", "保管庫を新規作成"], All<Button>(emptyCard).Select(Words));

                    var actions = Assert.IsType<StackPanel>(importBtn.Parent);
                    Assert.Same(actions, createBtn.Parent);
                    Assert.Equal(HorizontalAlignment.Right, actions.HorizontalAlignment);
                    Assert.Equal(new Thickness(0), importBtn.Margin);
                    Assert.Equal(new Thickness(8, 0, 0, 0), createBtn.Margin);

                    var accent = window.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(accent);
                    Assert.NotSame(accent, importBtn.Style);
                    Assert.Same(accent, createBtn.Style);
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
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public async Task GoogleDriveVaultsFindAsyncDeduplicatesSharedParentsAndRootRequests()
    {
        var requests = new System.Collections.Concurrent.ConcurrentBag<string>();
        using var fakeDrive = new FakeDriveSearchHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            requests.Add(url);
            if (url.Contains("vault.cryptomator", StringComparison.Ordinal))
            {
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
                {
                    Content = new StringContent("""{"files":[{"id":"cfg1","name":"vault.cryptomator","parents":["v1"]},{"id":"cfg2","name":"vault.cryptomator","parents":["v2"]},{"id":"cfg3","name":"vault.cryptomator","parents":["v3"]}]}""",
                        System.Text.Encoding.UTF8, "application/json")
                };
            }
            if (url.Contains("/files/v1", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"v1","name":"Alpha","mimeType":"application/vnd.google-apps.folder","parents":["cryptdrive"],"ownedByMe":true}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("/files/v2", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"v2","name":"Beta","mimeType":"application/vnd.google-apps.folder","parents":["cryptdrive"],"ownedByMe":true}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("/files/v3", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"v3","name":"Gamma","mimeType":"application/vnd.google-apps.folder","parents":["cryptdrive"],"ownedByMe":false}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("/files/cryptdrive", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"cryptdrive","name":"CryptDrive","mimeType":"application/vnd.google-apps.folder","parents":["root-id"],"ownedByMe":true}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("/files/root", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"root-id","name":"My Drive","mimeType":"application/vnd.google-apps.folder"}""", System.Text.Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(System.Net.HttpStatusCode.NotFound);
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        var session = registry.AddForTesting("fast@example.com", sub: "sub-fast");

        var found = await Google.GoogleDriveVaults.FindAsync(session, CancellationToken.None);
        Assert.Equal(3, found.Count);
        Assert.Equal(["/My Drive/CryptDrive/Alpha", "/My Drive/CryptDrive/Beta", "/My Drive/CryptDrive/Gamma"], found.Select(v => v.DrivePath));
        Assert.Equal([true, true, false], found.Select(v => v.OwnedByMe));

        // 1 Search + 1 root + 3 vault folders + 1 shared CryptDrive parent = 6 requests total (zero duplicate root/parent fetches!)
        Assert.Equal(6, requests.Count);
        Assert.Single(requests, u => u.Contains("/files/root", StringComparison.Ordinal));
        Assert.Single(requests, u => u.Contains("/files/cryptdrive", StringComparison.Ordinal));
    }

    [Fact]
    public void AskSecretEnforcesEightCharMinimumOnlyForNewPasswordsAndAllowsShortUnlock()
    {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var prevShow = Dialogs.ShowForTesting;
            try
            {
                // 1. confirm: true, hidden: true -> enforces >= 8 chars and inline status rows
                Dialogs.ShowForTesting = dlg =>
                {
                    var boxes = All<SecretBox>(dlg).ToList();
                    Assert.Equal(2, boxes.Count);
                    var ok = All<Button>(dlg).Single(b => Words(b) == "設定する");
                    var cancel = All<Button>(dlg).Single(b => Words(b) == "しない");
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    Assert.False(ok.IsEnabled);
                    Assert.Equal(Dock.Left, DockPanel.GetDock(cancel));
                    Assert.Equal(new Thickness(0), cancel.Margin);

                    var lengthRow = ById<StackPanel>(dlg, "SecretLengthStatus");
                    var matchRow = ById<StackPanel>(dlg, "SecretMatchStatus");
                    Assert.Equal(Visibility.Hidden, lengthRow.Visibility);
                    Assert.Equal(Visibility.Hidden, matchRow.Visibility);

                    var dlgRoot = Assert.IsAssignableFrom<UIElement>(dlg.Content);
                    (double Height, double SecondBoxY) MeasureDialog()
                    {
                        dlgRoot.Measure(new Size(dlg.Width, double.PositiveInfinity));
                        dlgRoot.Arrange(new Rect(0, 0, dlg.Width, dlgRoot.DesiredSize.Height));
                        return (dlgRoot.DesiredSize.Height, boxes[1].TranslatePoint(new Point(0, 0), dlgRoot).Y);
                    }
                    var baseline = MeasureDialog();

                    boxes[0].Password = "1234567";
                    Assert.Equal(Visibility.Visible, lengthRow.Visibility);
                    Assert.Contains(All<TextBlock>(lengthRow), t => t.Text == "最低 8 文字にしてください");
                    var afterShort = MeasureDialog();
                    Assert.True(Math.Abs(afterShort.Height - baseline.Height) < 0.01);
                    Assert.True(Math.Abs(afterShort.SecondBoxY - baseline.SecondBoxY) < 0.01);

                    boxes[1].Password = "1234567";
                    Assert.Equal(Visibility.Visible, matchRow.Visibility);
                    Assert.Contains(All<TextBlock>(matchRow), t => t.Text == "パスワードが一致しました！");
                    Assert.False(ok.IsEnabled);
                    var afterShortMatch = MeasureDialog();
                    Assert.True(Math.Abs(afterShortMatch.Height - baseline.Height) < 0.01);
                    Assert.True(Math.Abs(afterShortMatch.SecondBoxY - baseline.SecondBoxY) < 0.01);

                    boxes[0].Password = "12345678";
                    Assert.Equal(Visibility.Hidden, lengthRow.Visibility);
                    Assert.Contains(All<TextBlock>(matchRow), t => t.Text == "パスワードが一致しません");
                    Assert.False(ok.IsEnabled);
                    var afterMismatch = MeasureDialog();
                    Assert.True(Math.Abs(afterMismatch.Height - baseline.Height) < 0.01);
                    Assert.True(Math.Abs(afterMismatch.SecondBoxY - baseline.SecondBoxY) < 0.01);

                    boxes[1].Password = "12345678";
                    Assert.Contains(All<TextBlock>(matchRow), t => t.Text == "パスワードが一致しました！");
                    Assert.True(ok.IsEnabled);
                    var afterMatch = MeasureDialog();
                    Assert.True(Math.Abs(afterMatch.Height - baseline.Height) < 0.01);
                    Assert.True(Math.Abs(afterMatch.SecondBoxY - baseline.SecondBoxY) < 0.01);
                    Press(ok);
                };
                var newPass = Dialogs.AskSecret(null, "新しいパスワード", "説明", "新しいパスワード", "設定する", hidden: true, confirm: true, advice: CryptDriveWindow.PasswordAdvice);
                Assert.Equal("12345678", newPass);

                // 2. confirm: false -> legacy < 8 char unlock still works cleanly
                Dialogs.ShowForTesting = dlg =>
                {
                    var box = All<SecretBox>(dlg).Single();
                    var ok = All<Button>(dlg).Single(b => Words(b) == "解錠する");
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    Assert.False(ok.IsEnabled);
                    box.Password = "abc";
                    Assert.True(ok.IsEnabled);
                    Press(ok);
                };
                var unlockPass = Dialogs.AskSecret(null, "解錠", "説明", "パスワード", "解錠する", hidden: true, confirm: false);
                Assert.Equal("abc", unlockPass);
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
            }
        });
    }

    [Fact]
    public void StandardizedPopupFootersPlaceCancelLeftAndPrimaryAccentRightmost()
    {
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var prevShow = Dialogs.ShowForTesting;
            try
            {
                void AssertCancelAsideOkRight(Window dlg, string cancelLabel, string okLabel)
                {
                    var cancel = All<Button>(dlg).Single(b => Words(b) == cancelLabel);
                    var ok = All<Button>(dlg).Single(b => Words(b) == okLabel);
                    Assert.Equal(Dock.Left, DockPanel.GetDock(cancel));
                    Assert.Equal(new Thickness(0), cancel.Margin);
                    Assert.True(cancel.IsCancel);
                    var rightPanel = Assert.IsType<StackPanel>(ok.Parent);
                    Assert.Equal(HorizontalAlignment.Right, rightPanel.HorizontalAlignment);
                    Assert.Same(ok, rightPanel.Children.OfType<Button>().Last());
                }

                // 1. Dialogs.Confirm (default cancelAtLeft = true)
                Dialogs.ShowForTesting = dlg =>
                {
                    AssertCancelAsideOkRight(dlg, "しない", "実行する");
                    dlg.Close();
                };
                Dialogs.Confirm(null, "確認", "本文", "実行する");

                // 2. Dialogs.AskName
                Dialogs.ShowForTesting = dlg =>
                {
                    AssertCancelAsideOkRight(dlg, "しない", "決定する");
                    dlg.Close();
                };
                Dialogs.AskName(null, "名前", "ラベル", "Test", selectStem: false);

                // 3. Dialogs.ConfirmWithCheck
                Dialogs.ShowForTesting = dlg =>
                {
                    AssertCancelAsideOkRight(dlg, "しない", "実行する");
                    dlg.Close();
                };
                Dialogs.ConfirmWithCheck(null, "確認", "本文", "オプション", _ => "メモ", "実行する");

                // 4. Dialogs.AskSecretWithOption without alternative -> cancel aside left, ok right
                Dialogs.ShowForTesting = dlg =>
                {
                    AssertCancelAsideOkRight(dlg, "しない", "解錠する");
                    dlg.Close();
                };
                Dialogs.AskSecretWithOption(null, "解錠", "本文", "パスワード", "解錠する", null);

                // 5. Dialogs.AskSecretWithOption with alternative -> cancel at far left, middle = [link], accept = ok at far right
                Dialogs.ShowForTesting = dlg =>
                {
                    var cancel = All<Button>(dlg).Single(b => Words(b) == "しない");
                    var ok = All<Button>(dlg).Single(b => Words(b) == "解錠する");
                    var link = All<Button>(dlg).Single(b => Words(b) == "回復キーを使う");
                    Assert.Equal(Dock.Left, DockPanel.GetDock(cancel));
                    var rightPanel = Assert.IsType<StackPanel>(ok.Parent);
                    Assert.Same(rightPanel, link.Parent);
                    Assert.Equal(["回復キーを使う", "解錠する"], rightPanel.Children.OfType<Button>().Select(Words));
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    dlg.Close();
                };
                Dialogs.AskSecretWithOption(null, "解錠", "本文", "パスワード", "解錠する", null, alternative: ("回復キーを使う", () => { }));

                // 6. BuildDriveFolderPicker -> "やめる" aside left, right panel = ["新しいフォルダー…", "このフォルダーを選ぶ"]
                var folderSource = new Dialogs.DriveFolderSource(
                    _ => Task.FromResult(new Google.DriveFolder("root", "/My Drive")),
                    (_, _) => Task.FromResult<IReadOnlyList<Google.DriveFolder>>([]),
                    (_, name, _) => Task.FromResult(new Google.DriveFolder("new", "/My Drive/" + name)));
                var picker = Dialogs.BuildDriveFolderPicker(null, "/My Drive", folderSource, out _);
                try
                {
                    var create = ById<Button>(picker, "NewDriveFolder");
                    var cancel = All<Button>(picker).Single(b => Words(b) == "やめる" && b.IsCancel);
                    var choose = All<Button>(picker).Single(b => Words(b) == "このフォルダーを選ぶ");
                    Assert.Equal(Dock.Left, DockPanel.GetDock(cancel));
                    Assert.True(cancel.IsCancel);
                    var rightPanel = Assert.IsType<StackPanel>(choose.Parent);
                    Assert.Same(rightPanel, create.Parent);
                    Assert.Equal(["新しいフォルダー…", "このフォルダーを選ぶ"], rightPanel.Children.OfType<Button>().Select(Words));
                }
                finally { picker.Close(); }
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
            }
        });
    }

    [Fact]
    public void MoveLocalVaultToDriveShowsVisualSummaryCardConfirmation()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "move-local-settings.json");
        new AppSettings().Save();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var localVaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "LocalSampleVault"), "pass-word-123").Folder;
        var invalidDir = Path.Combine(_root, "NotAVaultFolder");
        Directory.CreateDirectory(invalidDir);
        var driveHasExisting = false;
        using var fakeDrive = new FakeDriveSearchHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (url.Contains("/files/root", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"root","name":"My Drive","mimeType":"application/vnd.google-apps.folder"}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("LocalSampleVault", StringComparison.Ordinal))
            {
                var body = driveHasExisting
                    ? """{"files":[{"id":"existing-id","name":"LocalSampleVault","mimeType":"application/vnd.google-apps.folder","parents":["cd"]}]}"""
                    : """{"files":[]}""";
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(body, System.Text.Encoding.UTF8, "application/json") };
            }
            if (url.Contains("CryptDrive", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"files":[{"id":"cd","name":"CryptDrive","mimeType":"application/vnd.google-apps.folder","parents":["root"]}]}""", System.Text.Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"files":[]}""", System.Text.Encoding.UTF8, "application/json") };
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        _ = registry.AddForTesting("migrate@example.com", sub: "sub-mig");
        Google.GoogleAccounts.ForTesting.Value = registry;

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                var prevShow = Dialogs.ShowForTesting;
                var prevPick = CryptDriveWindow.PickLocalVaultFolderForTesting;
                var childWindowsOpened = new List<string>();
                Window? addPopup = null;
                string? invalidErrorText = null;
                string? uploadSummaryText = null;
                double uploadDialogWidth = 0;
                var sawExistingFolderConfirm = false;
                try
                {
                    Dialogs.ShowForTesting = dlg =>
                    {
                        childWindowsOpened.Add(dlg.Title);
                        if (dlg.Title == "保管庫ではありません")
                        {
                            invalidErrorText = string.Join("\n", All<TextBlock>(dlg).Select(t => t.Text));
                            Press(ById<Button>(dlg, "MessageDialogOkButton"));
                        }
                        else if (dlg.Title == "同じ名前のフォルダーがあります")
                        {
                            sawExistingFolderConfirm = true;
                            Assert.Equal("続きから送る", Words(ById<Button>(dlg, "ConfirmOkButton")));
                            Assert.Equal("やめる", Words(ById<Button>(dlg, "ConfirmCancelButton")));
                            Press(ById<Button>(dlg, "ConfirmOkButton"));
                        }
                        else if (dlg.Title == "保管庫を Google ドライブへアップロード")
                        {
                            uploadDialogWidth = dlg.Width;
                            var summary = ById<Border>(dlg, "LocalVaultUploadSummary");
                            uploadSummaryText = string.Join("\n", All<TextBlock>(summary).Select(t => t.Text));
                            Assert.Equal("アップロードを開始", Words(ById<Button>(dlg, "ConfirmOkButton")));
                            var cancelBtn = ById<Button>(dlg, "ConfirmCancelButton");
                            Assert.Equal("やめる", Words(cancelBtn));
                            Assert.Equal(Dock.Left, DockPanel.GetDock(cancelBtn));
                            // Cancel ("やめる") closes ONLY this confirmation popup, leaving _addVaultWindow open
                            Press(cancelBtn);
                        }
                    };
                    addPopup = window.BuildAddVaultWindow();
                    var addPopupClosed = false;
                    addPopup.Closed += (_, _) => addPopupClosed = true;

                    // 1. Picking an invalid folder shows Dialogs.Message child popup (no AskName popup) and keeps _addVaultWindow open
                    CryptDriveWindow.PickLocalVaultFolderForTesting = () => invalidDir;
                    Press(ById<Button>(addPopup, "UploadLocalVaultButton"));
                    Assert.False(addPopupClosed);
                    Assert.Equal(["保管庫ではありません"], childWindowsOpened);
                    Assert.NotNull(invalidErrorText);
                    Assert.Contains("vault.cryptomator", invalidErrorText);

                    // 2. Picking a valid vault skips AskName and opens 520 DIP "保管庫を Google ドライブへアップロード" child confirmation popup
                    childWindowsOpened.Clear();
                    CryptDriveWindow.PickLocalVaultFolderForTesting = () => localVaultDir;
                    Press(ById<Button>(addPopup, "UploadLocalVaultButton"));
                    PumpUntil(() => uploadSummaryText is not null);
                    Assert.False(addPopupClosed);
                    Assert.Equal(["保管庫を Google ドライブへアップロード"], childWindowsOpened);
                    Assert.Equal(520, uploadDialogWidth);
                    Assert.Contains("LocalSampleVault", uploadSummaryText);
                    Assert.Contains(localVaultDir, uploadSummaryText);
                    Assert.Contains("元のフォルダーは削除されず、そのまま残ります", uploadSummaryText);
                    Assert.Contains("Google ドライブ · migrate@example.com", uploadSummaryText);
                    Assert.Contains("/My Drive/CryptDrive/LocalSampleVault", uploadSummaryText);

                    // 3. When /My Drive/CryptDrive/LocalSampleVault already exists on Drive: confirms "同じ名前のフォルダーがあります" -> then upload summary confirm
                    childWindowsOpened.Clear();
                    uploadSummaryText = null;
                    driveHasExisting = true;
                    Press(ById<Button>(addPopup, "UploadLocalVaultButton"));
                    PumpUntil(() => uploadSummaryText is not null);
                    Assert.False(addPopupClosed);
                    Assert.True(sawExistingFolderConfirm);
                    Assert.Equal(["同じ名前のフォルダーがあります", "保管庫を Google ドライブへアップロード"], childWindowsOpened);
                }
                finally
                {
                    CryptDriveWindow.PickLocalVaultFolderForTesting = prevPick;
                    Dialogs.ShowForTesting = prevShow;
                    addPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void ZeroVaultAccountGroupOpensExpandedEvenWhenPreviouslyCollapsedInSettings()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "zero-vault-expanded-settings.json");
        var key = CryptDriveWindow.AccountKey("empty@example.com");
        new AppSettings { CollapsedAccounts = [key] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "empty@example.com";
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    var group = All<Border>(page).Single(b => b.Tag is string k && k == key);
                    var toggle = ById<ToggleButton>(group, "AccountGroupToggle");
                    var body = ById<StackPanel>(group, "AccountGroupBody");
                    Assert.True(toggle.IsChecked);
                    Assert.Equal(Visibility.Visible, body.Visibility);
                    Assert.DoesNotContain(key, AppSettings.Load().CollapsedAccounts ?? []);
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
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void AddVaultRecoveryKeyInPlaceAndCreateVaultErrorAndNoRecoveryKeyFlows()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "recovery-and-create-edge-settings.json");
        new AppSettings().Save();
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        var prevAccounts = Google.GoogleAccounts.ForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var recVaultId = "rec-" + Guid.NewGuid().ToString("N");
        var recFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "rec-vault"), "initial-pass").Folder;
        var recKeyBytes = VaultKeys.UnlockWithPassword(recFolder, "initial-pass");
        var recoveryKey = RecoveryKey.Encode(recKeyBytes);
        System.Security.Cryptography.CryptographicOperations.ZeroMemory(recKeyBytes);
        VaultStorage.Register(new DriveFolder(VaultStorage.GoogleDrivePrefix + recVaultId, recFolder));

        var newVaultId = "norec-" + Guid.NewGuid().ToString("N");
        var newVaultBacking = Path.Combine(_root, "norec-backing");
        Directory.CreateDirectory(newVaultBacking);
        VaultStorage.Register(new DriveFolder(VaultStorage.GoogleDrivePrefix + newVaultId, newVaultBacking));

        var failCreate = true;
        using var fakeDrive = new FakeDriveSearchHandler(req =>
        {
            var url = req.RequestUri?.ToString() ?? "";
            if (req.Method == HttpMethod.Post && url.Contains("/drive/v3/files", StringComparison.Ordinal))
            {
                if (failCreate)
                    return new HttpResponseMessage(System.Net.HttpStatusCode.InternalServerError) { Content = new StringContent("""{"error":{"message":"Simulated Drive error"}}""", System.Text.Encoding.UTF8, "application/json") };
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent($$"""{"id":"{{newVaultId}}","name":"QuietVault","mimeType":"application/vnd.google-apps.folder"}""", System.Text.Encoding.UTF8, "application/json") };
            }
            if (url.Contains("vault.cryptomator", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent($$"""{"files":[{"id":"cfg1","name":"vault.cryptomator","parents":["{{recVaultId}}"]}]}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains($"/files/{recVaultId}", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent($$"""{"id":"{{recVaultId}}","name":"RecoveredVault","mimeType":"application/vnd.google-apps.folder","parents":["root"],"ownedByMe":true}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("CryptDrive", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"files":[{"id":"cd","name":"CryptDrive","mimeType":"application/vnd.google-apps.folder","parents":["root"]}]}""", System.Text.Encoding.UTF8, "application/json") };
            if (url.Contains("/files/root", StringComparison.Ordinal))
                return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"id":"root","name":"My Drive","mimeType":"application/vnd.google-apps.folder"}""", System.Text.Encoding.UTF8, "application/json") };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("""{"files":[]}""", System.Text.Encoding.UTF8, "application/json") };
        });

        var registry = new Google.GoogleAccountRegistry(null, null, handler: fakeDrive);
        _ = registry.AddForTesting("edge@example.com", sub: "sub-edge");
        Google.GoogleAccounts.ForTesting.Value = registry;

        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                var prevShow = Dialogs.ShowForTesting;
                var childWindowsOpened = new List<string>();
                Window? addPopup = null;
                Window? drivePopup = null;
                Window? createPopup = null;
                var sawNewPasswordSet = false;
                try
                {
                    Dialogs.ShowForTesting = dlg =>
                    {
                        childWindowsOpened.Add(dlg.Title);
                        if (dlg.Title == "Google ドライブ内の保管庫")
                        {
                            drivePopup = dlg;
                        }
                        else if (dlg.Title == "CryptDrive - RecoveredVault" && All<SecretBox>(dlg).Count() == 1)
                        {
                            // Password prompt -> auto-unlock default ON -> click "回復キーを使う"
                            Assert.True(All<CheckBox>(dlg).Single().IsChecked);
                            Press(All<Button>(dlg).Single(b => Words(b) == VaultUnlocking.ForgotPassword));
                        }
                        else if (dlg.Title == "CryptDrive - RecoveredVault" && All<TextBox>(dlg).Any(tb => System.Windows.Automation.AutomationProperties.GetAutomationId(tb) == "VaultRecoveryKey"))
                        {
                            // Recovery key prompt -> auto-unlock default ON -> enter recovery key -> unlock
                            Assert.True(All<CheckBox>(dlg).Single().IsChecked);
                            var dlgClosed = false;
                            dlg.Closed += (_, _) => dlgClosed = true;
                            ById<TextBox>(dlg, "VaultRecoveryKey").Text = recoveryKey;
                            Press(All<Button>(dlg).Single(b => Words(b) == "取り込んで解錠"));
                            PumpUntil(() => dlgClosed);
                        }
                        else if (dlg.Title == "保管庫を追加しました")
                        {
                            Press(ById<Button>(dlg, "MessageDialogOkButton"));
                        }
                        else if (dlg.Title == "「RecoveredVault」を解錠しました")
                        {
                            Press(All<Button>(dlg).Single(b => Words(b) == "新しいパスワードを設定する…"));
                        }
                        else if (dlg.Title == "CryptDrive - RecoveredVault" && All<SecretBox>(dlg).Count() == 2)
                        {
                            // OfferNewPassword -> AskSecret(..., confirm: true) enforces 8-char minimum
                            var newSecrets = All<SecretBox>(dlg).ToList();
                            var setBtn = All<Button>(dlg).Single(b => Words(b) == "設定する");
                            Assert.False(setBtn.IsEnabled);
                            newSecrets[0].Password = "1234567";
                            newSecrets[1].Password = "1234567";
                            Assert.False(setBtn.IsEnabled);
                            newSecrets[0].Password = "new-strong-password";
                            newSecrets[1].Password = "new-strong-password";
                            Assert.True(setBtn.IsEnabled);
                            var dlgClosed = false;
                            dlg.Closed += (_, _) => dlgClosed = true;
                            Press(setBtn);
                            PumpUntil(() => dlgClosed);
                        }
                        else if (dlg.Title == "新しいパスワードを設定しました")
                        {
                            sawNewPasswordSet = true;
                            Press(ById<Button>(dlg, "MessageDialogOkButton"));
                        }
                    };

                    // 1. AddVault child popup flow: Recovery Key unlock -> completion message -> OfferNewPassword (8-char minimum)
                    addPopup = window.BuildAddVaultWindow();
                    var addClosed = false;
                    addPopup.Closed += (_, _) => addClosed = true;
                    Press(ById<Button>(addPopup, "SearchDriveVaultsButton"));
                    Assert.NotNull(drivePopup);
                    var driveClosed = false;
                    drivePopup!.Closed += (_, _) => driveClosed = true;
                    var scroll = ById<ScrollViewer>(drivePopup, "DriveVaultsScroll");
                    PumpUntil(() => All<CheckBox>(scroll).Any());
                    Press(ById<Button>(drivePopup, "ImportSelectedDriveVaultsButton"));

                    Assert.True(driveClosed);
                    Assert.True(addClosed);
                    Assert.True(sawNewPasswordSet);
                    Assert.Single(AppSettings.Load().Vaults, v => v.Name == "RecoveredVault");
                    drivePopup = null;
                    addPopup = null;

                    // 2. CreateVault: failure closes progress popup and displays inline CreateVaultError; retry with SaveRecoveryKeyCheckBox=false skips recovery key popup!
                    var createDialogs = new List<string>();
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg) ?? dlg.Title;
                        createDialogs.Add(id);
                        if (id == "VaultCreatedDialog")
                        {
                            var saveCheck = ById<CheckBox>(dlg, "SaveRecoveryKeyCheckBox");
                            Assert.True(saveCheck.IsChecked);
                            saveCheck.IsChecked = false;
                            Press(ById<Button>(dlg, "VaultCreatedOkButton"));
                        }
                    };
                    createPopup = window.BuildCreateVaultWindow();
                    var createClosed = false;
                    createPopup.Closed += (_, _) => createClosed = true;
                    ById<TextBox>(createPopup, "VaultName").Text = "QuietVault";
                    Press(ById<Button>(createPopup, "CreateVaultNext1"));
                    Press(ById<Button>(createPopup, "CreateVaultNext2"));
                    var createSecrets = All<SecretBox>(createPopup).ToList();
                    createSecrets[0].Password = "quiet-passphrase";
                    createSecrets[1].Password = "quiet-passphrase";
                    Assert.True(ById<CheckBox>(createPopup, "AutoUnlockAfterCreate").IsChecked);
                    Press(ById<Button>(createPopup, "CreateVaultCreate"));

                    PumpUntil(() => ById<TextBlock>(createPopup, "CreateVaultError").Visibility == Visibility.Visible);
                    Assert.Equal(["CreatingVaultProgressDialog"], createDialogs);
                    Assert.False(createClosed);

                    // Retry after Drive succeeds -> progress popup -> closes create popup -> VaultCreatedDialog (unchecked) -> NO recovery key popup!
                    createDialogs.Clear();
                    failCreate = false;
                    Press(ById<Button>(createPopup, "CreateVaultCreate"));
                    PumpUntil(() => createDialogs.Contains("VaultCreatedDialog"));
                    Assert.True(createClosed);
                    Assert.Equal(["CreatingVaultProgressDialog", "VaultCreatedDialog"], createDialogs);
                    Assert.Contains(AppSettings.Load().Vaults, v => v.Name == "QuietVault");
                    createPopup = null;
                }
                finally
                {
                    foreach (var v in AppSettings.Load().Vaults) NativeUnlock.Forget(v);
                    Dialogs.ShowForTesting = prevShow;
                    drivePopup?.Close();
                    addPopup?.Close();
                    createPopup?.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            Google.GoogleAccounts.ForTesting.Value = prevAccounts;
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
            Reset();
        }
    }

    [Fact]
    public void ConfirmTyped_AlwaysVisibleGrayToAccentAndDeletingProgressDialog()
    {
        OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            Loc.SetForTesting(Loc.Source);
            var owner = NewWindow();
            var prevShow = Dialogs.ShowForTesting;
            try
            {
                // 1. Success flow: button stays visible (disabled gray -> enabled accent on exact match),
                //    clicking opens DeletingVaultProgressDialog (480 DIP, status card, no close button, Closing canceled while running),
                //    and both dialogs close cleanly when apply returns null.
                var successTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                Window? progressWindow = null;
                var progressClosed = false;
                var cancelObserved = false;
                var confirmClosed = false;

                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    if (id == "DeletingVaultProgressDialog")
                    {
                        progressWindow = dlg;
                        Assert.Equal(480, dlg.Width);
                        Assert.Contains(All<TextBlock>(dlg), tb => tb.Text == "保管庫を削除しています");
                        Assert.NotNull(ById<Border>(dlg, "ProgressStatusCard"));
                        Assert.Contains(All<FrameworkElement>(dlg), el => el.RenderTransform is System.Windows.Media.RotateTransform);
                        Assert.Empty(ById<StackPanel>(dlg, "DialogCaptionButtons").Children);
                        dlg.ShowActivated = false;
                        dlg.Opacity = 0;
                        dlg.Closing += (_, e) => { if (e.Cancel) cancelObserved = true; };
                        dlg.Closed += (_, _) => progressClosed = true;
                        dlg.Show();
                        dlg.Close();
                        Assert.True(cancelObserved);
                        Assert.False(progressClosed);
                        return;
                    }

                    dlg.Closed += (_, _) => confirmClosed = true;
                    var ok = ById<Button>(dlg, "ConfirmOkButton");
                    var cancel = ById<Button>(dlg, "ConfirmCancelButton");
                    var box = ById<TextBox>(dlg, "ConfirmPhrase");
                    var accentStyle = dlg.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(accentStyle);

                    // Initially: visible, disabled, 0.6 opacity, standard gray (not accent)
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    Assert.False(ok.IsEnabled);
                    Assert.Equal(0.6, ok.Opacity, precision: 2);
                    Assert.NotSame(accentStyle, ok.Style);

                    // Partial text: still visible, disabled, 0.6 opacity, standard gray
                    box.Text = "delete my";
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    Assert.False(ok.IsEnabled);
                    Assert.Equal(0.6, ok.Opacity, precision: 2);
                    Assert.NotSame(accentStyle, ok.Style);

                    // Exact phrase: visible, enabled, 1.0 opacity, accent style
                    box.Text = "delete my data";
                    Assert.Equal(Visibility.Visible, ok.Visibility);
                    Assert.True(ok.IsEnabled);
                    Assert.Equal(1.0, ok.Opacity, precision: 2);
                    Assert.Same(accentStyle, ok.Style);

                    Press(ok);
                    Assert.NotNull(progressWindow);
                    Assert.False(ok.IsEnabled);
                    Assert.False(cancel.IsEnabled);
                    Assert.NotSame(accentStyle, ok.Style);
                    Assert.False(progressClosed);
                    Assert.False(confirmClosed);

                    successTcs.SetResult(null);
                    PumpUntil(() => progressClosed && confirmClosed);
                };

                var deleted = Dialogs.ConfirmTyped(
                    owner,
                    "「TestVault」を削除しますか？",
                    "削除確認メッセージ",
                    "delete my data",
                    "保管庫を削除する",
                    () => successTcs.Task,
                    "削除中…",
                    progressHeading: "保管庫を削除しています",
                    progressDetail: "「TestVault」を Google ドライブのごみ箱へ移動しています…",
                    progressSubtext: "このPCの連携とローカルデータも整理しています。しばらくお待ちください。",
                    progressAutomationId: "DeletingVaultProgressDialog");

                Assert.True(deleted);
                Assert.True(cancelObserved);
                Assert.True(progressClosed);
                Assert.True(confirmClosed);

                // 2. Error flow: apply returns an error -> progress dialog closes, ConfirmTyped stays open with red error text.
                var errorTcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
                var errorProgressClosed = false;
                var errorConfirmClosed = false;

                Dialogs.ShowForTesting = dlg =>
                {
                    var id = System.Windows.Automation.AutomationProperties.GetAutomationId(dlg);
                    if (id == "DeletingVaultProgressDialog")
                    {
                        dlg.Closed += (_, _) => errorProgressClosed = true;
                        return;
                    }

                    dlg.Closed += (_, _) => errorConfirmClosed = true;
                    var ok = ById<Button>(dlg, "ConfirmOkButton");
                    var cancel = ById<Button>(dlg, "ConfirmCancelButton");
                    var box = ById<TextBox>(dlg, "ConfirmPhrase");
                    var accentStyle = dlg.TryFindResource("AccentButtonStyle");
                    Assert.NotNull(accentStyle);

                    box.Text = "delete my data";
                    Press(ok);
                    errorTcs.SetResult("削除に失敗しました（テストエラー）");
                    PumpUntil(() => errorProgressClosed && ok.IsEnabled);

                    Assert.False(errorConfirmClosed);
                    Assert.Same(accentStyle, ok.Style);
                    Assert.Contains(All<TextBlock>(dlg), tb =>
                        tb.Visibility == Visibility.Visible
                        && tb.Foreground == Brushes.IndianRed
                        && tb.Text == "削除に失敗しました（テストエラー）");

                    Press(cancel);
                    Assert.True(errorConfirmClosed);
                };

                var deletedOnError = Dialogs.ConfirmTyped(
                    owner,
                    "「TestVault」を削除しますか？",
                    "削除確認メッセージ",
                    "delete my data",
                    "保管庫を削除する",
                    () => errorTcs.Task,
                    "削除中…",
                    progressHeading: "保管庫を削除しています",
                    progressDetail: "「TestVault」を Google ドライブのごみ箱へ移動しています…",
                    progressSubtext: "このPCの連携とローカルデータも整理しています。しばらくお待ちください。",
                    progressAutomationId: "DeletingVaultProgressDialog");

                Assert.False(deletedOnError);
                Assert.True(errorProgressClosed);
                Assert.True(errorConfirmClosed);
            }
            finally
            {
                Dialogs.ShowForTesting = prevShow;
                owner.AllowClose = true;
                owner.Close();
            }
        });
    }

    [Fact]
    public void BuildVaultSettingsWindow_uses_Grid_star_row_so_ScrollViewer_stays_bounded_and_scrolls_to_DeleteVaultButton()
    {
        var (vault, _) = Setup();
        // Add a preceding vault so index > 0 ("いちばん上に移す" row is rendered too: worst-case unlocked usable height).
        var firstVault = new VaultProfile
        {
            Name = "FirstVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "first-" + Guid.NewGuid().ToString("N"),
            DrivePath = "/My Drive/CryptDrive/FirstVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "FirstVault")
        };
        new AppSettings { Vaults = [firstVault, vault] }.Save();
        Windows.StoreLicense.LicensedForTesting.Value = true;
        Windows.DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    var dialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    try
                    {
                        var scroll = ById<ScrollViewer>(dialog, "VaultSettingsScroll");
                        var applyBtn = ById<Button>(dialog, "VaultSettingsApplyButton");
                        var deleteBtn = ById<Button>(dialog, "DeleteVaultButton");
                        var usbToggle = ById<ToggleButton>(dialog, "UsbDriveMountToggle");
                        var subOptions = ById<StackPanel>(dialog, "UsbDriveSubOptions");

                        // Dialogs.Panel must place VaultSettingsScroll inside a Grid (star-row), never an unbounded StackPanel.
                        var bodyContainer = Assert.IsType<Grid>(scroll.Parent);
                        var contentGrid = Assert.IsType<Grid>(bodyContainer.Parent);
                        Assert.Equal(2, contentGrid.RowDefinitions.Count);
                        Assert.Equal(GridUnitType.Auto, contentGrid.RowDefinitions[0].Height.GridUnitType);
                        Assert.Equal(GridUnitType.Star, contentGrid.RowDefinitions[1].Height.GridUnitType);
                        Assert.True(double.IsPositiveInfinity(scroll.MaxHeight));
                        Assert.True(dialog.MaxHeight >= 320);

                        var root = (FrameworkElement)dialog.Content;

                        // Full natural height (with moves + Security + all 3 Virtual USB rows + Danger) fits <= 640 DIP with zero height delta on toggle.
                        const double fhd150MaxHeight = 672 - 2 * CryptDriveWindow.ScreenMargin;
                        Assert.Contains(All<Button>(dialog), b => Words(b) == "いちばん上に移す");
                        Assert.Equal(Visibility.Visible, subOptions.Visibility);
                        root.Measure(new Size(dialog.Width, double.PositiveInfinity));
                        var naturalHeightOff = root.DesiredSize.Height;
                        output.WriteLine($"VaultSettings natural DesiredSize.Height (all rows + moves): {naturalHeightOff:0.0} DIP (width={dialog.Width:0.0})");
                        Assert.True(naturalHeightOff <= fhd150MaxHeight, $"natural desired {naturalHeightOff:0.0} > {fhd150MaxHeight}");

                        usbToggle.IsChecked = true;
                        usbToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        root.InvalidateMeasure();
                        root.Measure(new Size(dialog.Width, double.PositiveInfinity));
                        Assert.Equal(naturalHeightOff, root.DesiredSize.Height);

                        usbToggle.IsChecked = false;
                        usbToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        root.InvalidateMeasure();
                        root.Measure(new Size(dialog.Width, double.PositiveInfinity));
                        Assert.Equal(naturalHeightOff, root.DesiredSize.Height);

                        // On 16:9 1920x1080 @ 150% (work area 672 DIP -> MaxHeight 640 DIP): fits cleanly within MaxHeight, apply button visible, no vertical scrollbar.
                        root.Measure(new Size(dialog.Width, fhd150MaxHeight));
                        root.Arrange(new Rect(0, 0, dialog.Width, root.DesiredSize.Height));
                        root.UpdateLayout();
                        Assert.True(root.DesiredSize.Height <= fhd150MaxHeight, $"root desired {root.DesiredSize.Height:0.0} > {fhd150MaxHeight}");
                        Assert.Equal(Visibility.Collapsed, scroll.ComputedVerticalScrollBarVisibility);
                        var applyBottom = applyBtn.TranslatePoint(new Point(0, applyBtn.ActualHeight), root).Y;
                        Assert.True(applyBottom <= fhd150MaxHeight + 0.5, $"apply button bottom {applyBottom:0.0} clipped past {fhd150MaxHeight}");

                        // On a short 480 DIP screen: ScrollViewer viewport is strictly bounded above the footer and scrolls to DeleteVaultButton.
                        const double shortMaxHeight = 480;
                        root.Measure(new Size(dialog.Width, shortMaxHeight));
                        root.Arrange(new Rect(0, 0, dialog.Width, shortMaxHeight));
                        root.UpdateLayout();
                        Assert.True(root.DesiredSize.Height <= shortMaxHeight + 0.5, $"short desired {root.DesiredSize.Height:0.0} > {shortMaxHeight}");
                        Assert.True(scroll.ViewportHeight > 0 && scroll.ViewportHeight < scroll.ExtentHeight,
                            $"expected scrollable viewport ({scroll.ViewportHeight:0.0} < {scroll.ExtentHeight:0.0})");
                        var applyBottomShort = applyBtn.TranslatePoint(new Point(0, applyBtn.ActualHeight), root).Y;
                        Assert.True(applyBottomShort <= shortMaxHeight + 0.5, $"apply button clipped on short screen ({applyBottomShort:0.0} > {shortMaxHeight})");

                        scroll.ScrollToBottom();
                        root.UpdateLayout();
                        var deleteBottomInScroll = deleteBtn.TranslatePoint(new Point(0, deleteBtn.ActualHeight), scroll).Y;
                        Assert.True(deleteBottomInScroll <= scroll.ActualHeight + 1.0,
                            $"DeleteVaultButton bottom ({deleteBottomInScroll:0.0}) should be scrolled into view (<= {scroll.ActualHeight:0.0})");
                    }
                    finally { window.CloseVaultSettingsForTesting(); }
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
            Windows.DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Reset();
        }
    }

    [Fact]
    public void WinUI3_layout_spacing_and_surface_contracts_hold_on_real_WPF_layout()
    {
        Setup();
        Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    // 1. Symmetric 24 DIP left and right visual gutters at DefaultWidth (924 DIP) with NavigationWidth = 208.
                    Assert.Equal(208, CryptDriveWindow.NavigationWidth);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    var scrollWidth = CryptDriveWindow.DefaultWidth - CryptDriveWindow.NavigationWidth - 1;
                    var leftGutter = page.Margin.Left;
                    var rightVisualGutter = scrollWidth - page.Margin.Left - page.Width;
                    Assert.Equal(24, leftGutter, 0.01);
                    Assert.Equal(24, rightVisualGutter, 0.01);
                    Assert.Equal(leftGutter, rightVisualGutter, 0.01);
                    Assert.Equal(667, page.Width, 0.01);

                    // Real WPF Measure/Arrange check on the navigation pane and page content.
                    var nav = window.NavigationForTesting;
                    var navButtons = nav.Children.OfType<Button>().ToList();
                    Assert.Equal(5, navButtons.Count);
                    nav.Measure(new Size(CryptDriveWindow.NavigationWidth, double.PositiveInfinity));
                    nav.Arrange(new Rect(0, 0, CryptDriveWindow.NavigationWidth, nav.DesiredSize.Height));
                    nav.UpdateLayout();

                    // 2. Every NavigationItem has WinUI 3 standard MinHeight == 36 and ActualHeight >= 36.
                    foreach (var navButton in navButtons)
                    {
                        Assert.Equal(36, navButton.MinHeight);
                        Assert.True(navButton.ActualHeight >= 36, $"NavigationItem ActualHeight={navButton.ActualHeight:0.0} < 36");
                    }

                    // 3. Dialogs.Footer matches WinUI 3 ContentDialog CommandSpace: top 1px divider border and (24,16,24,16) padding.
                    var okButton = Dialogs.Action("OK", accent: true, resourceHost: window);
                    Assert.Equal(32, okButton.MinHeight);
                    Assert.Equal(112, okButton.MinWidth);
                    var footer = Dialogs.Footer(okButton);
                    Assert.Equal(new Thickness(0, 1, 0, 0), footer.BorderThickness);
                    Assert.Equal(new Thickness(24, 16, 24, 16), footer.Padding);
                    footer.Measure(new Size(460, double.PositiveInfinity));
                    footer.Arrange(new Rect(0, 0, 460, footer.DesiredSize.Height));
                    footer.UpdateLayout();
                    Assert.True(footer.ActualHeight >= 32 + 16 + 16 + 1, $"Footer ActualHeight={footer.ActualHeight:0.0}");

                    // 4. Fixed-height unlicensed verify-done popup (460x256) fits all 12 locales (including 4-line es/fr) with zero clipping.
                    Assert.Equal(256, CryptDriveWindow.VerifyDonePopupHeight);
                    foreach (var lang in Loc.Languages)
                    {
                        Loc.SetForTesting(lang.Code);
                        var popup = window.BuildVerifyDonePopup(null, () => { }, () => { });
                        var popupRoot = Assert.IsAssignableFrom<FrameworkElement>(popup.Content);
                        popupRoot.Measure(new Size(CryptDriveWindow.VerifyDonePopupWidth, double.PositiveInfinity));
                        Assert.True(popupRoot.DesiredSize.Height <= CryptDriveWindow.VerifyDonePopupHeight,
                            $"GoogleSetupVerifyDonePopup clipped in '{lang.Code}': desired={popupRoot.DesiredSize.Height:0.0} > {CryptDriveWindow.VerifyDonePopupHeight}");
                    }
                    Loc.SetForTesting(Loc.Source);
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
            Windows.MsixPackage.KindForTesting.Value = null;
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Reset();
        }
    }

    private static void Reset()
    {
        AppSettings.PathForTesting.Value = null;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        DriveSpace.SetForTesting(null);
    }

    internal static VaultExplorerWindow NewGateExplorer(ExplorerHost? host = null, ThemeMode? theme = null, string? vaultId = null)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        host ??= new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
            ShowTransfer = (_, _) => { },
            ProviderFor = _ => null,
            OpenSettings = _ => { }
        };
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = theme ?? ThemeMode.Light, ShowActivated = false };
    }

    internal static void LayoutElement(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    internal static void LayoutWindow(VaultExplorerWindow window) =>
        LayoutElement((FrameworkElement)window.Content, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight);

    internal static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        if (condition()) return;
        var frame = new DispatcherFrame();
        var check = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
        {
            if (condition()) frame.Continue = false;
        }, Dispatcher.CurrentDispatcher);
        var limit = new DispatcherTimer(timeout, DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        check.Stop();
        limit.Stop();
    }

    internal static Rect InsetItemRect(ListView list, ExplorerRow row, double inset = 4)
    {
        var item = Assert.IsType<ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(row));
        var bounds = item.TransformToVisual(list).TransformBounds(new Rect(0, 0, item.ActualWidth, item.ActualHeight));
        return new Rect(bounds.X + inset, bounds.Y + inset, Math.Max(4, bounds.Width - inset * 2), Math.Max(4, bounds.Height - inset * 2));
    }

    internal static IReadOnlyList<string> SelectedNames(ListView list) =>
        list.SelectedItems.Cast<ExplorerRow>().Select(row => row.Name).Order(StringComparer.Ordinal).ToList();

    internal static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindByAutomationId<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    internal static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match) return match;
            if (FindVisualChild<T>(child) is { } deeper) return deeper;
        }
        return null;
    }

    internal static IEnumerable<DependencyObject> VisualDescendants(DependencyObject root)
    {
        if (root is not (Visual or System.Windows.Media.Media3D.Visual3D)) yield break;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var d in VisualDescendants(child)) yield return d;
        }
    }

    internal static IEnumerable<DependencyObject> AllLogicalDescendants(DependencyObject root)
    {
        yield return root;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var inner in AllLogicalDescendants(child)) yield return inner;
    }

    [Fact]
    public void StoreUpdateCard_locks_primary_button_width_and_zero_horizontal_shift_across_languages()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "update-width-settings.json");
        new AppSettings().Save();
        Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.Store;
        Windows.StoreLicense.LicensedForTesting.Value = true;
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        try
        {
            OnSta(() =>
            {
                try
                {
                    foreach (var lang in new[] { "ja", "en", "de", "fr" })
                    {
                        Loc.SetForTesting(lang);
                        Windows.StorePackageUpdater.ResetForTesting();
                        var window = NewWindow();
                        try
                        {
                            (double PrimaryWidth, double StoreX) Measure(string primaryId)
                            {
                                var page = window.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth);
                                page.Measure(new Size(page.Width, double.PositiveInfinity));
                                page.Arrange(new Rect(0, 0, page.Width, page.DesiredSize.Height));
                                page.UpdateLayout();
                                var card = Assert.IsType<Border>(FindByAutomationId<DependencyObject>(page, "StoreUpdateCard"));
                                var primary = Assert.IsType<Button>(FindByAutomationId<DependencyObject>(card, primaryId));
                                var storeBtn = Assert.IsType<Button>(FindByAutomationId<DependencyObject>(card, "OpenMicrosoftStoreButton"));
                                return (primary.ActualWidth, storeBtn.TranslatePoint(new Point(0, 0), card).X);
                            }

                            var idle = Measure("StoreCheckUpdateButton");
                            Windows.StorePackageUpdater.SimulateExternalUpdateBlockedForTesting("9.9.9");
                            var pending = Measure("StoreInstallUpdateButton");

                            Assert.Equal(idle.PrimaryWidth, pending.PrimaryWidth);
                            Assert.Equal(idle.StoreX, pending.StoreX);
                        }
                        finally
                        {
                            Windows.StorePackageUpdater.ResetForTesting();
                            window.AllowClose = true;
                            window.Close();
                        }
                    }

                    // Non-Store preview toggle carries an accessible UIA Name.
                    Loc.SetForTesting("ja");
                    Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.None;
                    var devWin = NewWindow();
                    try
                    {
                        var page = devWin.BuildPageForTesting(CryptDriveWindow.Page.Updates, CryptDriveWindow.DefaultWidth);
                        var toggle = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(
                            FindByAutomationId<DependencyObject>(page, "StoreUpdatePreviewToggle"));
                        Assert.Equal(Loc.T("更新動作のテストモード（開発・確認用）"), AutomationProperties.GetName(toggle));
                    }
                    finally
                    {
                        devWin.AllowClose = true;
                        devWin.Close();
                    }
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                }
            });
        }
        finally
        {
            Windows.StorePackageUpdater.ResetForTesting();
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Windows.MsixPackage.KindForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            Reset();
        }
    }

    [Fact]
    public void SisterOAuthPreviewToggle_switches_unconfigured_sister_preview_and_restores_state_without_touching_disk()
    {
        Directory.CreateDirectory(_root);
        AppSettings.PathForTesting.Value = Path.Combine(_root, "sister-preview-settings.json");
        new AppSettings().Save();
        var clientJson = Path.Combine(_root, "real-google-client.json");
        var originalJson = """{"installed":{"client_id":"real-client.apps.googleusercontent.com","project_id":"real-proj","client_secret":"real-secret"}}""";
        File.WriteAllText(clientJson, originalJson);
        Google.GoogleAuth.ClientFileForTesting.Value = clientJson;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAccounts.ForTesting.Value = new Google.GoogleAccountRegistry(null, null);
        Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.None;
        Windows.StoreLicense.LicensedForTesting.Value = false;
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = NewWindow();
                try
                {
                    // Before preview: real client is configured -> OnboardingImportSisterClientButton is not shown.
                    Assert.True(Google.GoogleAuth.HasClient);
                    var beforePage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.Null(FindByAutomationId<DependencyObject>(beforePage, "OnboardingImportSisterClientButton"));
                    var toggle = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(
                        FindByAutomationId<DependencyObject>(beforePage, "SisterOAuthPreviewToggle"));
                    Assert.Equal(Loc.T("OAuth・姉妹アプリ連携のテストモード（開発・確認用）"), AutomationProperties.GetName(toggle));

                    // Turn preview ON -> SisterAvailableUnconfigured -> OnboardingImportSisterClientButton is visible!
                    toggle.IsChecked = true;
                    var onPage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.False(Google.GoogleAuth.HasClient);
                    Assert.NotNull(FindByAutomationId<DependencyObject>(onPage, "OnboardingImportSisterClientButton"));
                    Assert.NotNull(FindByAutomationId<DependencyObject>(onPage, "ImportSisterGoogleClientButton"));
                    Assert.NotNull(FindByAutomationId<DependencyObject>(onPage, "SisterOAuthPreviewStartupDialogButton"));
                    Assert.NotNull(FindByAutomationId<DependencyObject>(onPage, "SisterOAuthPreviewWizardButton"));

                    // Turn preview OFF -> restores real client untouched on disk!
                    var toggleOn = Assert.IsType<System.Windows.Controls.Primitives.ToggleButton>(
                        FindByAutomationId<DependencyObject>(onPage, "SisterOAuthPreviewToggle"));
                    toggleOn.IsChecked = false;
                    var restoredPage = window.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                    Assert.True(Google.GoogleAuth.HasClient);
                    Assert.Equal("real-proj", Google.GoogleAuth.ClientProject);
                    Assert.Null(FindByAutomationId<DependencyObject>(restoredPage, "OnboardingImportSisterClientButton"));
                    Assert.Equal(originalJson, File.ReadAllText(clientJson));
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
            Google.GoogleAuth.ClientFileForTesting.Value = null;
            Google.GoogleAccounts.ForTesting.Value = null;
            Windows.StoreLicense.LicensedForTesting.Value = null;
            Windows.MsixPackage.KindForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            Reset();
        }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
