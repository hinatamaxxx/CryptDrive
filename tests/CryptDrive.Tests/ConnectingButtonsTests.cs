#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Windows;
using System.Windows.Controls;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// A vault's card opens it two ways, "CryptDriveで開く" and "エクスプローラーで開く", and the two follow one rule (owner
/// 2026-12-05: signed in again with an account whose vault was on the list, "Google ドライブに接続しています…" let
/// CryptDrive's explorer open while Windows Explorer's button was greyed out). Both are greyed out together while the
/// vault is locked, while no one or another account is signed in, and while its Explorer folder is still being connected
/// after unlocking; both say the same why under the pointer; both light up together once the bridge has connected (the
/// tray builds the page again then). The window reads a settings file of the test's own, a vault "in Google Drive" that
/// is a folder of the test, and a pretended Google account; it is never shown.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ConnectingButtonsTests : IDisposable
{
    private const string Preparing = "Google ドライブへの接続を準備しています。数秒で開けるようになります。";

    private readonly string _root = Path.Combine(TestIsolation.Root, "connecting", Guid.NewGuid().ToString("N"));

    private (VaultProfile Vault, byte[] Key) Setup(string accountEmail = "")
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "test-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive",
            ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive"), AccountEmail = accountEmail
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        // (signed out, the pages never read this PC's Google API client)
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
        DriveSpace.SetForTesting((2L << 40, 200L << 30));
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private static void Reset()
    {
        AppSettings.PathForTesting.Value = null;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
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
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };

    /// <summary>The card's two ways of opening the vault, as the page shows them now: "CryptDriveで開く", then "エクスプローラーで開く".</summary>
    private static (Button CryptDrive, Button Explorer) OpenButtons(DependencyObject page)
    {
        var buttons = All<Button>(page).ToList();
        return (buttons.Single(button => Words(button) == "CryptDriveで開く"), buttons.Single(button => Words(button) == "エクスプローラーで開く"));
    }

    /// <summary>Both greyed out (dimmed once, not in the accent colour), each saying <paramref name="why"/> under the pointer.</summary>
    private static void BothGreyedOut(CryptDriveWindow window, DependencyObject page, string why)
    {
        var (cryptDrive, explorer) = OpenButtons(page);
        foreach (var button in new[] { cryptDrive, explorer })
        {
            Assert.False(button.IsEnabled, $"{Words(button)} can be pressed");
            Assert.Equal(CryptDriveWindow.DisabledOpacity, button.Opacity);
            Assert.NotSame(window.TryFindResource("AccentButtonStyle"), button.Style);
            Assert.True(ToolTipService.GetShowOnDisabled(button));
            Assert.Equal(why, button.ToolTip);
        }
    }

    /// <summary>
    /// Locked, then unlocked while the bridge is connecting the Explorer folder, then connected, then disconnected again:
    /// the two buttons are greyed out and light up together, on the same page built again (as the tray builds it when the
    /// bridge reports its provider), and while connecting both say Gemini 4 Neon's words, not "お待ちください".
    /// </summary>
    [Fact]
    public void BothWaysOfOpeningWaitTogetherWhileGoogleDriveIsBeingConnected()
    {
        var (vault, key) = Setup();
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                // (the bridge's provider, as the tray keeps it: none until the bridge has connected the Explorer folder)
                Windows.CloudFilesProvider? connected = null;
                var window = new CryptDriveWindow(id => id == vault.Id ? connected : null, () => connected is null ? [] : [connected]) { ThemeMode = ThemeMode.Light };
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    // Locked: both say to unlock first.
                    BothGreyedOut(window, page, "先に「解錠する」を押すと開けます");

                    // Unlocked, the Explorer folder not connected yet (the state line says it is connecting): both wait,
                    // CryptDrive's explorer too.
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    Assert.Contains(All<TextBlock>(page), block => block.Text == "解錠済み　Google ドライブに接続しています…");
                    BothGreyedOut(window, page, Preparing);
                    Assert.Equal(Preparing, CryptDriveWindow.PreparingConnection);
                    Assert.DoesNotContain("お待ちください", (string)OpenButtons(page).Explorer.ToolTip);
                    // (a provider reported, but its folder not there yet: still connecting)
                    using var provider = new Windows.CloudFilesProvider(vault.SyncFolder, new NativeVaultBackend(new NativeVault(vault.EncryptedFolder, key)));
                    connected = provider;
                    if (Directory.Exists(vault.SyncFolder)) Directory.Delete(vault.SyncFolder);
                    window.Refresh();
                    BothGreyedOut(window, page, Preparing);

                    // Connected (the provider reported, its folder there; never started: nothing is registered with
                    // Windows): the page built again, both can be pressed, "CryptDriveで開く" in the accent colour.
                    Directory.CreateDirectory(vault.SyncFolder);
                    window.Refresh();
                    Assert.Contains(All<TextBlock>(page), block => block.Text.StartsWith("使用中", StringComparison.Ordinal));
                    var (cryptDrive, explorer) = OpenButtons(page);
                    Assert.True(cryptDrive.IsEnabled);
                    Assert.True(explorer.IsEnabled);
                    Assert.Equal(1.0, cryptDrive.Opacity);
                    Assert.Equal(1.0, explorer.Opacity);
                    Assert.Same(window.TryFindResource("AccentButtonStyle"), cryptDrive.Style);
                    Assert.Null(cryptDrive.ToolTip);
                    Assert.Null(explorer.ToolTip);

                    // The bridge gone again (its provider no longer reported): both wait again, together.
                    connected = null;
                    window.Refresh();
                    BothGreyedOut(window, page, Preparing);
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
    /// Signed out (locked or still unlocked), the two buttons say the same: sign in to open it (not "解錠できます" on one
    /// and "開けます" on the other, nor "お待ちください" for a vault whose bridge cannot connect without a sign-in).
    /// </summary>
    [Fact]
    public void SignedOutBothSayToSignIn()
    {
        var (vault, key) = Setup();
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                Google.GoogleAccount.SignedInForTesting.Value = null;
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    Assert.False(Google.GoogleAccount.IsSignedIn);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    BothGreyedOut(window, page, "Google アカウントにログインすると開けます");
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    BothGreyedOut(window, page, "Google アカウントにログインすると開けます");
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
    /// Another Google account's vault (its bridge never runs for the account signed in now): both buttons say whose vault
    /// it is, unlocked too (never "Google ドライブに接続しています" for a connection that will not come).
    /// </summary>
    [Fact]
    public void AnotherAccountsVaultSaysWhoseItIsOnBoth()
    {
        var (vault, key) = Setup(accountEmail: "other@example.com");
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    Assert.True(CryptDriveWindow.IsOtherAccounts(vault));
                    // (案A: the vault's own account, signed out on this PC, is named: signing in to it makes it usable)
                    var why = Loc.F("{0} にログインすると使えます", "other@example.com");
                    Assert.Contains("other@example.com", why);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    BothGreyedOut(window, page, why);
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    BothGreyedOut(window, page, why);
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
    /// The rule itself: locked says to unlock first; unlocked, a vault with a folder of its own in Windows Explorer waits
    /// for it to be connected; a vault without one (Explorer not used for it) is never waited for, so CryptDrive's explorer
    /// is not greyed out for good by a connection that never comes.
    /// </summary>
    [Fact]
    public void OnlyAVaultShownInExplorerWaitsForItsConnection()
    {
        Loc.SetForTesting(Loc.Source);
        var shown = new VaultProfile { Name = "Shown", EncryptedFolder = VaultStorage.GoogleDrivePrefix + "x", ExplorerSync = true, SyncFolder = Path.Combine(_root, "Shown") };
        Assert.True(CryptDriveWindow.ShownInExplorer(shown));
        Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(shown, unlocked: false, usable: true, explorerReady: false));
        Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(shown, unlocked: false, usable: true, explorerReady: true));
        Assert.Equal(Preparing, CryptDriveWindow.OpenProblem(shown, unlocked: true, usable: true, explorerReady: false));
        Assert.Null(CryptDriveWindow.OpenProblem(shown, unlocked: true, usable: true, explorerReady: true));

        foreach (var notShown in new[] { shown with { ExplorerSync = false }, shown with { SyncFolder = "" } })
        {
            Assert.False(CryptDriveWindow.ShownInExplorer(notShown));
            Assert.Null(CryptDriveWindow.OpenProblem(notShown, unlocked: true, usable: true, explorerReady: false));
            Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(notShown, unlocked: false, usable: true, explorerReady: false));
        }
    }

    /// <summary>The words while connecting are Gemini 4 Neon's, in every language of the app, letter for letter.</summary>
    [Fact]
    public void TheWordsWhileConnectingAreNeonsInEveryLanguage()
    {
        var expected = new Dictionary<string, string>
        {
            [Loc.Source] = Preparing,
            ["en"] = "Preparing connection to Google Drive. You'll be able to open it in a few seconds.",
            ["de"] = "Verbindung zu Google Drive wird vorbereitet. Das Öffnen ist in wenigen Sekunden möglich.",
            ["ko"] = "Google 드라이브 연결을 준비하고 있습니다. 몇 초 후에 열 수 있습니다.",
            ["zh-Hans"] = "正在准备连接到 Google 云端硬盘，几秒后即可打开。",
            ["zh-Hant"] = "正在準備連線至 Google 雲端硬碟，幾秒後即可開啟。"
        };
        try
        {
            foreach (var (language, words) in expected)
            {
                Loc.SetForTesting(language);
                Assert.Equal(words, CryptDriveWindow.PreparingConnection);
            }
        }
        finally { Loc.SetForTesting(Loc.Source); }
    }

    /// <summary>
    /// The buttons light up by themselves: when a vault's bridge reports its provider (or that it stopped), the tray builds
    /// the window's page again (on the window's thread), and building it again in the background covers "保管庫".
    /// </summary>
    [Fact]
    public void TheBridgeConnectingBuildsTheVaultsPageAgain()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var source = Path.Combine(folder!.FullName, "src", "CryptDrive");

        var tray = File.ReadAllText(Path.Combine(source, "Windows", "TrayApplication.cs"));
        var start = tray.IndexOf("await _bridge(vault, virtualUsb, stop.Token, provider =>", StringComparison.Ordinal);
        Assert.True(start >= 0, "the tray no longer hands its bridges a callback for their provider");
        var callback = tray[start..tray.IndexOf("catch (OperationCanceledException)", start, StringComparison.Ordinal)];
        Assert.Contains("_providers[vault.Id] = provider;", callback);
        Assert.Contains("Dispatcher.BeginInvoke", callback);
        Assert.Contains("_window.RefreshInBackground();", callback);

        var window = File.ReadAllText(Path.Combine(source, "Upload", "CryptDriveWindow.cs"));
        var refresh = window.IndexOf("public void RefreshInBackground()", StringComparison.Ordinal);
        Assert.True(refresh >= 0);
        var body = window[refresh..window.IndexOf("Refresh();", refresh, StringComparison.Ordinal)];
        Assert.Contains("Page.Vaults", body);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
