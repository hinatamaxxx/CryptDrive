#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Generates the 5 high-contrast split-editorial 1920 × 1080 Japanese Microsoft Store Showcase PNGs
/// (<c>Showcase-1..5-ja.png</c>) from genuine off-screen rendered CryptDrive WPF windows at 2x scale.
/// Designed for instant legibility both full-screen and at Microsoft Store's 444 × 250 px carousel scale.
/// Gated behind <c>CRYPTDRIVE_STORE_SHOWCASE</c> (no-op when unset).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class StoreShowcaseScreenshots : IDisposable
{
    private const string FolderVariable = "CRYPTDRIVE_STORE_SHOWCASE";
    private const int CanvasWidth = 1920;
    private const int CanvasHeight = 1080;

    private static readonly FontFamily PosterFont = new("Meiryo, BIZ UDPGothic, Yu Gothic UI");
    private static readonly FontFamily MonoFont = new("Cascadia Mono, Consolas");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons");

    internal static readonly string[] ExpectedFileNames =
    [
        "Showcase-1-cryptomator-cipher-ja.png",
        "Showcase-2-virtual-usb-drive-ja.png",
        "Showcase-3-multi-account-lock-ja.png",
        "Showcase-4-standard-explorer-transfer-ja.png",
        "Showcase-5-one-time-buy-demo-tray-ja.png"
    ];

    private readonly string _root = Path.Combine(TestIsolation.Root, "store-showcase", Guid.NewGuid().ToString("N"));
    private readonly List<VaultProfile> _unlockedVaults = [];

    [Fact]
    public void Showcase_file_names_match_five_japanese_store_slides()
    {
        Assert.Equal(5, ExpectedFileNames.Length);
        Assert.All(ExpectedFileNames, name =>
        {
            Assert.StartsWith("Showcase-", name, StringComparison.Ordinal);
            Assert.EndsWith("-ja.png", name, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void Draws_five_japanese_dark_showcase_screenshots()
    {
        if (Environment.GetEnvironmentVariable(FolderVariable) is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);

        var previousTheme = AppTheme.Current;
        var previousSandbox = AppSettings.SandboxFolder;
        var previousCulture = Thread.CurrentThread.CurrentCulture;
        var previousUiCulture = Thread.CurrentThread.CurrentUICulture;

        try
        {
            // CRITICAL ICON RULE: always render with official production Blue/Emerald Store icons, never yellow dev icons.
            AppSettings.SandboxFolder = null;
            MsixPackage.KindForTesting.Value = PackageKind.Store;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
            VaultCatalog.IsDevModeForTesting.Value = false;

            VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "remembered");
            AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
            DriveSpace.SetForTesting((2L << 40, 312L << 30));

            OnSta(() =>
            {
                try
                {
                    Loc.SetForTesting("ja");
                    var jaCulture = new CultureInfo("ja-JP");
                    Thread.CurrentThread.CurrentCulture = jaCulture;
                    Thread.CurrentThread.CurrentUICulture = jaCulture;
                    Explorer.ShellIcons.TypeNameForTesting = (name, isDirectory) => StoreScreenshots.TypeName("ja", name, isDirectory);
                    AppTheme.Start(AppTheme.Dark);

                    var officialIcon = LoadOfficialAppIcon();

                    RenderShowcase1(Path.Combine(output, ExpectedFileNames[0]));
                    RenderShowcase2(Path.Combine(output, ExpectedFileNames[1]), officialIcon);
                    RenderShowcase3(Path.Combine(output, ExpectedFileNames[2]));
                    RenderShowcase4(Path.Combine(output, ExpectedFileNames[3]));
                    RenderShowcase5(Path.Combine(output, ExpectedFileNames[4]));
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                    Explorer.ShellIcons.TypeNameForTesting = null;
                    CryptDriveWindow.ShownFolderForTesting = null;
                    foreach (var vault in _unlockedVaults)
                    {
                        try { NativeUnlock.Forget(vault); }
                        catch (Exception) { }
                    }
                    _unlockedVaults.Clear();
                }
            });

            foreach (var fileName in ExpectedFileNames)
            {
                var path = Path.Combine(output, fileName);
                Assert.True(File.Exists(path), $"Missing showcase image: {path}");
                var info = new FileInfo(path);
                Assert.True(info.Length > 20_000, $"Showcase image unexpectedly small: {path} ({info.Length} bytes)");
                using var stream = File.OpenRead(path);
                var frame = BitmapFrame.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
                Assert.Equal(CanvasWidth, frame.PixelWidth);
                Assert.Equal(CanvasHeight, frame.PixelHeight);
                var header = new byte[26];
                using (var raw = File.OpenRead(path))
                    Assert.Equal(header.Length, raw.Read(header, 0, header.Length));
                Assert.Equal(2, header[25]); // PNG color type 2 = 24-bit opaque RGB (no alpha channel)
            }
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = previousCulture;
            Thread.CurrentThread.CurrentUICulture = previousUiCulture;
            AppTheme.Start(previousTheme);
            AppSettings.SandboxFolder = previousSandbox;
            MsixPackage.KindForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            VaultCatalog.IsDevModeForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
            GoogleAccounts.ForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
            DriveSpace.SetForTesting(null);
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = null;
            VaultKeys.RememberedFolderForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- Showcase 1

    private void RenderShowcase1(string outputPath)
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "s1-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "showcase1-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultFolder));

        var vault = new VaultProfile
        {
            Id = "sc1-main",
            Name = "メイン保管庫",
            EncryptedFolder = location,
            DrivePath = "/マイドライブ/CryptDrive/メイン保管庫",
            AccountEmail = "main@example.com",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "s1-explorer", "メイン保管庫"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        StoreLicense.LicensedForTesting.Value = true;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = "main@example.com";
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = 'Z' };
        new AppSettings { Theme = AppTheme.Dark, Vaults = [vault] }.Save();

        var key = VaultKeys.UnlockWithPassword(vaultFolder, "password");
        NativeUnlock.Unlock(vault, key, remember: false);
        _unlockedVaults.Add(vault);

        // Populate realistic Japanese creator / everyday folders and files
        using (var open = new NativeVault(location, key))
        {
            foreach (var folder in new[] { "仕事・契約書", "写真・RAW素材", "動画ライブラリ" })
                open.CreateDirectory(folder);
            var files = new (string Name, int Size, int DaysAgo)[]
            {
                ("4K動画素材_沖縄.mp4", 8_400_000, 1),
                ("確定申告_2026_控え.txt", 18_400, 3),
                ("パスポート控え.jpg", 1_240_000, 9),
            };
            foreach (var (name, size, daysAgo) in files)
                open.WriteAsync(name, new MemoryStream(new byte[size]), modifiedUtc: DateTime.UtcNow.AddDays(-daysAgo)).GetAwaiter().GetResult();
        }

        // Read genuine .c9r entries directly from the Cryptomator Format 8 vault on disk
        var (bucketPath, c9rEntries) = ReadRealCipherEntries(vaultFolder);

        // Render genuine dark-mode VaultExplorerWindow at compact 820 DIP width (scale 2.0) so all 5 columns
        // and all 6 rows fill the frame with zero scrollbar, zero clipped row, and true 1.35x magnification.
        var topCard = new Rect(782, 26, 1106, 496);
        const double bannerH = 48;
        var bodyH = topCard.Height - bannerH;
        const double expLogicalW = 820;
        const double expLogicalH = 368;
        var rawExplorer = DrawExplorer(vault, "4K動画素材_沖縄.mp4", expLogicalW, expLogicalH, scale: 2.0, expectedRows: 6);
        // Crop cleanly at exact aspect ratio of the top card body (keeps all 6 rows + clean bottom breathing room, zero distortion)
        var targetCropH = Math.Min(1.0, (expLogicalW * (bodyH / topCard.Width)) / expLogicalH);
        var explorerCropped = CropFraction(rawExplorer, 0, 0, 1.0, targetCropH);

        // Render high-impact dark Google Drive .c9r panel at 2.0x scale (4 LARGE rows with huge 解読不能 badges)
        var bottomCard = new Rect(782, 582, 1106, 470);
        var drivePanel = BuildGoogleDriveCipherPanel(bucketPath, c9rEntries, bottomCard.Width, bottomCard.Height);
        var driveBitmap = Shot(drivePanel, bottomCard.Width, bottomCard.Height, 2.0);

        var leftSpec = new EditorialPanelSpec(
            Width: 750,
            Background: VerticalGradient("#062C66", "#0B4DA2"),
            KickerText: "Cryptomator 互換（AES-256）",
            KickerFill: Color.FromRgb(0xFB, 0xBF, 0x24),
            KickerForeground: Color.FromRgb(0x0F, 0x17, 0x2A),
            HeadlineSize: 86,
            HeadlineLines:
            [
                ("Google ドライブを", Colors.White),
                ("誰にも見られない", Colors.White),
                ("暗号化ドライブ化！", Color.FromRgb(0xFD, 0xE0, 0x47))
            ],
            Benefits:
            [
                "中身もファイル名も AES-256 暗号化",
                "スマホや Mac からも同じ鍵で開ける"
            ],
            BenefitForeground: Colors.White,
            CheckAccent: Color.FromRgb(0x34, 0xD3, 0x99));

        var image = ComposeSplitCanvas(
            leftSpec,
            rightBackground: Brush("#ECF2FA"),
            dividerColor: Color.FromRgb(0x05, 0x23, 0x52),
            drawStage: dc =>
            {
                DrawBanneredWindowCard(
                    dc,
                    topCard,
                    bannerHeight: bannerH,
                    bannerFill: Color.FromRgb(0x06, 0x5F, 0x46),
                    bannerText: "手元の PC 画面：いつもの日本語ファイル名でそのまま操作",
                    shot: explorerCropped,
                    borderColor: Color.FromRgb(0x06, 0x5F, 0x46),
                    isLightStage: true);

                DrawWindow(
                    dc,
                    bottomCard,
                    driveBitmap,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0xC2, 0x41, 0x0C),
                    isLightStage: true);

                DrawCenterBridgeBadge(dc, centerX: 1335, centerY: 552, "PC 内で自動暗号化  ⇄  リアルタイム復号");
            });

        Save(image, outputPath);
    }

    // ---------------------------------------------------------------- Showcase 2

    private void RenderShowcase2(string outputPath, BitmapSource officialIcon)
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "s2-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "showcase2-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultFolder));

        var vault = new VaultProfile
        {
            Id = "sc2-usb",
            Name = "メイン保管庫",
            EncryptedFolder = location,
            DrivePath = "/マイドライブ/CryptDrive/メイン保管庫",
            AccountEmail = "main@example.com",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "s2-explorer", "メイン保管庫"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z",
            UsbAllowOtherSessions = false
        };

        StoreLicense.LicensedForTesting.Value = true;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = "main@example.com";
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = 'Z' };
        new AppSettings { Theme = AppTheme.Dark, Vaults = [vault] }.Save();

        var key = VaultKeys.UnlockWithPassword(vaultFolder, "password");
        NativeUnlock.Unlock(vault, key, remember: true);
        _unlockedVaults.Add(vault);

        // Top Windows 11 Dark File Explorer "PC" schematic (compact height, zero wasted dark space below drive tiles)
        var topTarget = new Rect(782, 28, 1106, 444);
        var explorerMock = BuildWindows11ThisPcPanel(officialIcon, topTarget.Width, topTarget.Height);
        var explorerMockBitmap = Shot(explorerMock, topTarget.Width, topTarget.Height, 2.0);

        // Render GENUINE off-screen BuildVaultSettingsWindow (Dark Mode) at 2.0x scale and crop cleanly around
        // the entire Virtual USB Drive settings card (toggle ON + Z: selector + sandbox row) for ~1.7x magnification!
        var win = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Dark };
        UiFonts.Apply(win);
        BitmapSource settingsCropped;
        double cropLogicalW, cropLogicalH;
        try
        {
            win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
            var dialog = win.BuildVaultSettingsWindow(vault.Id)!;
            try
            {
                dialog.ThemeMode = ThemeMode.Dark;
                UiFonts.Apply(dialog);
                var content = (FrameworkElement)dialog.Content;
                foreach (var button in LogicalDescendants(content).OfType<Button>().Where(b => b.IsDefault))
                    button.Style = (Style)win.FindResource("AccentButtonStyle");
                var settingsLogicalW = dialog.Width;
                content.Measure(new Size(settingsLogicalW, double.PositiveInfinity));
                var settingsLogicalH = Math.Ceiling(content.DesiredSize.Height);
                var fullSettings = Shot(content, settingsLogicalW, settingsLogicalH, 2.0);

                // Locate exact top/bottom of the genuine Virtual USB settings card (with symmetrical dark margins)
                var (cropTopY, cropBottomY) = FindSettingsUsbCardRange(content, settingsLogicalH);
                cropLogicalW = settingsLogicalW;
                cropLogicalH = Math.Max(120, cropBottomY - cropTopY);
                settingsCropped = CropFraction(
                    fullSettings,
                    0,
                    cropTopY / settingsLogicalH,
                    1.0,
                    cropLogicalH / settingsLogicalH);
            }
            finally
            {
                win.CloseVaultSettingsForTesting();
            }
        }
        finally
        {
            win.AllowClose = true;
            win.Close();
        }

        // Fit genuine cropped USB settings card across full right-stage width (~1.7x true unstretched magnification!)
        const double settingsBannerH = 52;
        var maxSettingsBodyW = 1106.0;
        var maxSettingsBodyH = 1052.0 - (topTarget.Bottom + 32) - settingsBannerH;
        var settingsScale = Math.Min(maxSettingsBodyW / cropLogicalW, maxSettingsBodyH / cropLogicalH);
        var settingsBodyW = Math.Round(cropLogicalW * settingsScale);
        var settingsBodyH = Math.Round(cropLogicalH * settingsScale);
        var settingsCardH = settingsBannerH + settingsBodyH;
        var availBottomTop = topTarget.Bottom + 28;
        var availBottomH = 1052.0 - availBottomTop;
        var bottomTarget = new Rect(
            782 + Math.Round((1106 - settingsBodyW) / 2),
            availBottomTop + Math.Round((availBottomH - settingsCardH) / 2),
            settingsBodyW,
            settingsCardH);

        var leftSpec = new EditorialPanelSpec(
            Width: 750,
            Background: VerticalGradient("#044E3A", "#058762"),
            KickerText: "ローカルストレージ消費 0 バイト",
            KickerFill: Colors.White,
            KickerForeground: Color.FromRgb(0x06, 0x4E, 0x3B),
            HeadlineSize: 86,
            HeadlineLines:
            [
                ("SSD 消費「0」で", Color.FromRgb(0xFE, 0xF0, 0x8A)),
                ("外付け USB 感覚の", Colors.White),
                ("D / Z ドライブ化！", Colors.White)
            ],
            Benefits:
            [
                "動画シーク再生・大量画像も容量 0B",
                "コピー整理・16MB以下の直編集に対応"
            ],
            BenefitForeground: Colors.White,
            CheckAccent: Color.FromRgb(0x6E, 0xE7, 0xB7),
            NoteText: "※オープンソースの「Dokan」別途導入時",
            NoteFill: Color.FromRgb(0x03, 0x38, 0x29),
            NoteBorder: Color.FromRgb(0xA7, 0xF3, 0xD0),
            NoteForeground: Color.FromRgb(0xA7, 0xF3, 0xD0));

        var image = ComposeSplitCanvas(
            leftSpec,
            rightBackground: Brush("#EAF5F0"),
            dividerColor: Color.FromRgb(0x03, 0x3A, 0x2B),
            drawStage: dc =>
            {
                DrawWindow(
                    dc,
                    topTarget,
                    explorerMockBitmap,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x0F, 0x76, 0x6E),
                    isLightStage: true);

                DrawBanneredWindowCard(
                    dc,
                    bottomTarget,
                    bannerHeight: settingsBannerH,
                    bannerFill: Color.FromRgb(0x0C, 0x4A, 0x6E),
                    bannerText: "CryptDrive 実画面（メイン保管庫の設定 ▶ 仮想 USB ドライブ）",
                    shot: settingsCropped,
                    borderColor: Color.FromRgb(0x02, 0x84, 0xC7),
                    isLightStage: true);
            });

        Save(image, outputPath);
    }

    // ---------------------------------------------------------------- Showcase 3

    private void RenderShowcase3(string outputPath)
    {
        var accountsFolder = Path.Combine(_root, "s3-accounts");
        var clientFile = Path.Combine(_root, "s3-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-showcase3","client_secret":"s-showcase3","project_id":"cryptdrive-showcase"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;

        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            PostTokenForTesting = (_, _) => Task.FromResult<(TokenReply, System.Text.Json.Nodes.JsonNode?)>((TokenReply.Indeterminate, null))
        };
        registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("main@example.com", "sub-user-main", "c-showcase3", "at-1", "rt-1", 3600),
            CancellationToken.None).GetAwaiter().GetResult();
        registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("work@example.com", "sub-studio-work", "c-showcase3", "at-2", "rt-2", 3600),
            CancellationToken.None).GetAwaiter().GetResult();

        var folder1 = CryptomatorVaultCreator.Create(Path.Combine(_root, "s3-v1"), "password").Folder;
        var folder2 = CryptomatorVaultCreator.Create(Path.Combine(_root, "s3-v2"), "password").Folder;
        var loc1 = VaultStorage.GoogleDrivePrefix + "s3-v1-" + Guid.NewGuid().ToString("N");
        var loc2 = VaultStorage.GoogleDrivePrefix + "s3-v2-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(loc1, folder1));
        VaultStorage.Register(new WindowPagesTests.DriveFolder(loc2, folder2));

        var sync2 = Path.Combine(_root, "s3-sync", "仕事・確定申告 2026");
        Directory.CreateDirectory(sync2);

        // Two separate Google accounts simultaneously mounted (Personal USB Z: + Work Standard Explorer)
        // so both accounts and every button render HUGE (~1.55x true UI magnification) with zero side margins.
        var v1 = new VaultProfile
        {
            Id = "sc3-v1",
            Name = "メディア・動画倉庫",
            EncryptedFolder = loc1,
            DrivePath = "/マイドライブ/CryptDrive/メディア・動画倉庫",
            AccountEmail = "main@example.com",
            AccountSub = "sub-user-main",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "s3-sync", "メディア・動画倉庫"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };
        var v2 = new VaultProfile
        {
            Id = "sc3-v2",
            Name = "仕事・確定申告 2026",
            EncryptedFolder = loc2,
            DrivePath = "/マイドライブ/CryptDrive/仕事・確定申告 2026",
            AccountEmail = "work@example.com",
            AccountSub = "sub-studio-work",
            ExplorerSync = true,
            SyncFolder = sync2,
            UsbDriveMount = false
        };

        StoreLicense.LicensedForTesting.Value = true;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = registry;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [v1.Id] = 'Z' };
        CryptDriveWindow.ShownFolderForTesting = shown => shown.Replace(Path.Combine(_root, "s3-sync"), @"C:\Users\you\CryptDrive");
        new AppSettings { Theme = AppTheme.Dark, Vaults = [v1, v2] }.Save();

        var key1 = VaultKeys.UnlockWithPassword(folder1, "password");
        var key2 = VaultKeys.UnlockWithPassword(folder2, "password");
        NativeUnlock.Unlock(v1, key1, remember: true);
        NativeUnlock.Unlock(v2, key2, remember: true);
        _unlockedVaults.Add(v1);
        _unlockedVaults.Add(v2);

        using var provider2 = new CloudFilesProvider(sync2, new NativeVaultBackend(new NativeVault(loc2, key2)));

        var win = new CryptDriveWindow(id => id == v2.Id ? provider2 : null, () => [provider2]) { ThemeMode = ThemeMode.Dark };
        UiFonts.Apply(win);

        BitmapSource croppedPane;
        double paneW, paneH;
        const double logicalW = 920;
        try
        {
            var page = win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, logicalW);
            page.Measure(new Size(logicalW - CryptDriveWindow.NavigationWidth, double.PositiveInfinity));
            var contentH = Math.Ceiling(page.DesiredSize.Height);
            var logicalH = Math.Clamp(contentH + CryptDriveWindow.HeaderHeight + 40, 620, 920);
            var fullShot = Shot((FrameworkElement)win.Content, logicalW, logicalH, 2.0);

            // Crop cleanly to the right 保管庫 content pane (skipping the left nav rail & top caption strip)
            var cropX = CryptDriveWindow.NavigationWidth;
            var cropY = CryptDriveWindow.HeaderHeight;
            paneW = logicalW - cropX;
            paneH = Math.Min(logicalH - cropY, contentH + 10);
            croppedPane = CropFraction(fullShot, cropX / logicalW, cropY / logicalH, paneW / logicalW, paneH / logicalH);
        }
        finally
        {
            win.AllowClose = true;
            win.Close();
            GoogleAccounts.ForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
            CryptDriveWindow.ShownFolderForTesting = null;
        }

        // Fill right stage across ~1090px width at ~1.55x true unstretched magnification with zero side voids
        const double stageX = 788;
        const double stageY = 98;
        const double maxW = 1094;
        const double maxH = 954;
        var drawScale = Math.Min(maxW / paneW, maxH / paneH);
        var drawW = Math.Round(paneW * drawScale);
        var drawH = Math.Round(paneH * drawScale);
        var target = new Rect(stageX + Math.Round((maxW - drawW) / 2), stageY + Math.Round((maxH - drawH) / 2), drawW, drawH);

        var leftSpec = new EditorialPanelSpec(
            Width: 750,
            Background: Brush("#F8FAFC"),
            KickerText: "複数アカウント対応 ・ 1 クリック非表示",
            KickerFill: Color.FromRgb(0x43, 0x38, 0xCA),
            KickerForeground: Colors.White,
            HeadlineSize: 86,
            HeadlineLines:
            [
                ("複数アカウントを", Color.FromRgb(0x0F, 0x17, 0x2A)),
                ("1 画面に集約 ＆", Color.FromRgb(0x0F, 0x17, 0x2A)),
                ("1 クリック即ロック", Color.FromRgb(0x43, 0x38, 0xCA))
            ],
            Benefits:
            [
                "個人用・仕事用の保管庫を同時マウント",
                "使用中アプリ検知で保存前の事故も防止"
            ],
            BenefitForeground: Color.FromRgb(0x1E, 0x29, 0x3B),
            CheckAccent: Color.FromRgb(0x05, 0x96, 0x69));

        var image = ComposeSplitCanvas(
            leftSpec,
            rightBackground: Brush("#11182E"),
            dividerColor: Color.FromRgb(0xCB, 0xD5, 0xE1),
            rightGlowColor: Color.FromArgb(0x40, 0x43, 0x38, 0xCA),
            drawStage: dc =>
            {
                DrawWindow(
                    dc,
                    target,
                    croppedPane,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x63, 0x66, 0xF1),
                    isLightStage: false);

                // Floating glowing amber callout cleanly above the card aligned with すべての保管庫をロックする
                DrawAmberCalloutPill(
                    dc,
                    leftAlignX: target.X,
                    y: Math.Max(22, target.Y - 72),
                    text: "🔒 離席・画面共有前に 1 クリックで全施錠！");
            });

        Save(image, outputPath);
    }

    // ---------------------------------------------------------------- Showcase 4

    private void RenderShowcase4(string outputPath)
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "s4-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "showcase4-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultFolder));

        var syncFolder = Path.Combine(_root, "s4-explorer", "仕事・確定申告 2026");
        Directory.CreateDirectory(syncFolder);
        var vault = new VaultProfile
        {
            Id = "sc4-std",
            Name = "仕事・確定申告 2026",
            EncryptedFolder = location,
            DrivePath = "/マイドライブ/CryptDrive/仕事・確定申告 2026",
            AccountEmail = "main@example.com",
            ExplorerSync = true,
            SyncFolder = syncFolder,
            UsbDriveMount = false
        };

        StoreLicense.LicensedForTesting.Value = true;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = "main@example.com";
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = null;
        new AppSettings { Theme = AppTheme.Dark, Vaults = [vault] }.Save();

        var key = VaultKeys.UnlockWithPassword(vaultFolder, "password");
        NativeUnlock.Unlock(vault, key, remember: false);
        _unlockedVaults.Add(vault);

        using (var open = new NativeVault(location, key))
        {
            foreach (var folder in new[] { "4K動画素材", "写真・RAW素材", "領収書・請求書" })
                open.CreateDirectory(folder);
            var files = new (string Name, int Size, int DaysAgo)[]
            {
                ("契約書_2026.zip", 389_000, 1),
                ("確定申告_控除まとめ.txt", 24_600, 2),
                ("スタジオ撮影_原本.jpg", 2_180_000, 6),
            };
            foreach (var (name, size, daysAgo) in files)
                open.WriteAsync(name, new MemoryStream(new byte[size]), modifiedUtc: DateTime.UtcNow.AddDays(-daysAgo)).GetAwaiter().GetResult();
        }

        // Genuine dark-mode 2-Tab VaultExplorerWindow at compact 820 × 368 DIP (scale 2.0) -> true 1.35x magnification!
        const double expW = 820;
        const double expH = 368;
        var expBitmap = DrawExplorer(vault, "契約書_2026.zip", expW, expH, scale: 2.0, openSecondTab: true, expectedRows: 6);
        const double upperW = 1106.0;
        var upperH = Math.Round(upperW * (expH / expW));
        var upperTarget = new Rect(782, 28, upperW, upperH);

        // Genuine dark-mode TransferStatusWindow (92.4 MB/s waveform) at scale 2.0, drawn HUGE (~1.7x) in lower-right
        var (transferBitmap, trW, trH) = DrawHighSpeedTransferWindow(vault, scale: 2.0);
        var trScale = Math.Min(780.0 / trW, 468.0 / trH);
        var rightW = Math.Round(trW * trScale);
        var rightH = Math.Round(trH * trScale);
        var lowerTarget = new Rect(1888 - rightW, 1050 - rightH, rightW, rightH);

        // High-contrast dark navy summary card filling the lower-left slot with zero overlap
        var infoY = upperTarget.Bottom + 24;
        var infoW = lowerTarget.X - 782 - 22;
        var infoH = 1050 - infoY;
        var infoTarget = new Rect(782, infoY, infoW, infoH);
        var infoCardBitmap = Shot(BuildStandardModeInfoCard(infoW, infoH), infoW, infoH, 2.0);

        var leftSpec = new EditorialPanelSpec(
            Width: 750,
            Background: VerticalGradient("#0F172A", "#1E3A8A"),
            KickerText: "追加ドライバー不要・管理者権限不要",
            KickerFill: Color.FromRgb(0x38, 0xBD, 0xF8),
            KickerForeground: Color.FromRgb(0x0F, 0x17, 0x2A),
            HeadlineSize: 86,
            HeadlineLines:
            [
                ("ドライバー不要の", Colors.White),
                ("「標準モード」＆", Color.FromRgb(0x38, 0xBD, 0xF8)),
                ("直接 暗号化転送！", Colors.White)
            ],
            Benefits:
            [
                "よく使うファイルは高速キャッシュ表示",
                "D&D で一時コピーなし直送信・速度グラフ付"
            ],
            BenefitForeground: Colors.White,
            CheckAccent: Color.FromRgb(0x34, 0xD3, 0x99));

        var image = ComposeSplitCanvas(
            leftSpec,
            rightBackground: Brush("#EBF1FA"),
            dividerColor: Color.FromRgb(0x0B, 0x13, 0x24),
            drawStage: dc =>
            {
                DrawWindow(
                    dc,
                    upperTarget,
                    expBitmap,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x33, 0x41, 0x55),
                    isLightStage: true);

                DrawWindow(
                    dc,
                    infoTarget,
                    infoCardBitmap,
                    cornerRadius: 14,
                    borderThickness: 2.2,
                    borderColor: Color.FromRgb(0x38, 0xBD, 0xF8),
                    isLightStage: true);

                DrawWindow(
                    dc,
                    lowerTarget,
                    transferBitmap,
                    cornerRadius: 14,
                    borderThickness: 3.0,
                    borderColor: Color.FromRgb(0x02, 0x84, 0xC7),
                    isLightStage: true,
                    heavyShadow: true);

                DrawFloatingTag(
                    dc,
                    x: lowerTarget.X,
                    y: Math.Max(upperTarget.Bottom + 8, lowerTarget.Y - 54),
                    text: "⚡ リアルタイム転送速度グラフ（92.4 MB/秒）",
                    fill: Color.FromRgb(0x02, 0x84, 0xC7),
                    foreground: Colors.White,
                    border: Color.FromRgb(0x7D, 0xD3, 0xFC),
                    fontSize: 23);
            });

        Save(image, outputPath);
    }

    // ---------------------------------------------------------------- Showcase 5

    private void RenderShowcase5(string outputPath)
    {
        // Part 1: Genuine dark-mode CryptDriveWindow in Trial/Unlicensed state with OAuth verified & Demo Vault
        var clientFile = Path.Combine(_root, "s5-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-showcase5","client_secret":"s-showcase5","project_id":"my-cryptdrive-project"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        StoreLicense.LicensedForTesting.Value = false;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = null;
        new AppSettings { Theme = AppTheme.Dark, Vaults = [] }.Save();

        BitmapSource trialCropped;
        double trialPaneW, trialPaneH;
        const double trialW = 920;
        const double trialH = 620;
        var trialWin = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Dark };
        UiFonts.Apply(trialWin);
        try
        {
            var page = trialWin.BuildPageForTesting(CryptDriveWindow.Page.Vaults, trialW);
            page.Measure(new Size(trialW - CryptDriveWindow.NavigationWidth, double.PositiveInfinity));
            var contentH = Math.Ceiling(page.DesiredSize.Height);
            var fullTrial = Shot((FrameworkElement)trialWin.Content, trialW, trialH, 2.0);

            // Crop cleanly to the right 保管庫 content pane (zero empty dark space below デモ保管庫 card)
            var cropX = CryptDriveWindow.NavigationWidth;
            var cropY = CryptDriveWindow.HeaderHeight;
            trialPaneW = trialW - cropX;
            var tightBottom = FindTrialContentBottomY((FrameworkElement)trialWin.Content, cropY, contentH);
            trialPaneH = Math.Clamp(tightBottom, 340, trialH - cropY);
            trialCropped = CropFraction(fullTrial, cropX / trialW, cropY / trialH, trialPaneW / trialW, trialPaneH / trialH);
        }
        finally
        {
            trialWin.AllowClose = true;
            trialWin.Close();
        }

        // Part 2: Genuine dark-mode TrayFlyoutWindow with active transfer, decrypted activity history & 2 TB Google Drive bar
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "s5-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "showcase5-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultFolder));
        var syncFolder = Path.Combine(_root, "s5-sync", "メイン保管庫");
        Directory.CreateDirectory(syncFolder);
        var vault = new VaultProfile
        {
            Id = "sc5-flyout",
            Name = "メイン保管庫",
            EncryptedFolder = location,
            DrivePath = "/マイドライブ/CryptDrive/メイン保管庫",
            AccountEmail = "main@example.com",
            ExplorerSync = true,
            SyncFolder = syncFolder
        };

        StoreLicense.LicensedForTesting.Value = true;
        GoogleAccount.SignedInForTesting.Value = "main@example.com";
        DriveSpace.SetForTesting((2L << 40, 312L << 30));
        new AppSettings { Theme = AppTheme.Dark, Vaults = [vault] }.Save();

        var key = VaultKeys.UnlockWithPassword(vaultFolder, "password");
        NativeUnlock.Unlock(vault, key, remember: false);
        _unlockedVaults.Add(vault);

        using var provider = new CloudFilesProvider(syncFolder, new NativeVaultBackend(new NativeVault(location, key)));
        var flyoutShot = DrawFlyout(vault, provider, scale: 2.0);
        GoogleAuth.ClientFileForTesting.Value = null;

        // Position Trial card upper-left and TrayFlyout bottom-right with generous clearance so
        // 製品版を購入..., デモ保管庫, ロックする, CryptDriveで開く, エクスプローラーで開く, and 暗号化されたファイルを見る stay 100% visible!
        var trialScale = Math.Min(796.0 / trialPaneW, 516.0 / trialPaneH);
        var trialDrawW = Math.Round(trialPaneW * trialScale);
        var trialDrawH = Math.Round(trialPaneH * trialScale);
        var trialTarget = new Rect(778, 80, trialDrawW, trialDrawH);

        const double flyW = TrayFlyoutWindow.FlyoutWidth;
        const double flyH = TrayFlyoutWindow.FlyoutHeight;
        var flyScale = Math.Min(540.0 / flyW, 756.0 / flyH);
        var flyDrawW = Math.Round(flyW * flyScale);
        var flyDrawH = Math.Round(flyH * flyScale);
        var flyTarget = new Rect(1894 - flyDrawW, 1048 - flyDrawH, flyDrawW, flyDrawH);

        // Emerald-accented dark promo card in the open bottom-left space below Trial card
        var promoY = trialTarget.Bottom + 24;
        var promoW = flyTarget.X - 778 - 22;
        var promoH = 1048 - promoY;
        var promoTarget = new Rect(778, promoY, promoW, promoH);
        var promoCardBitmap = Shot(BuildDemoVaultPromoCard(promoW, promoH), promoW, promoH, 2.0);

        var leftSpec = new EditorialPanelSpec(
            Width: 750,
            Background: Brush("#FFFDF9"),
            KickerText: "月額サブスクなし ・ 完全買い切り",
            KickerFill: Color.FromRgb(0x05, 0x96, 0x69),
            KickerForeground: Colors.White,
            HeadlineSize: 86,
            HeadlineLines:
            [
                ("追加の月額費用ゼロ！", Color.FromRgb(0x04, 0x78, 0x57)),
                ("設定不要の無料デモで", Color.FromRgb(0x0F, 0x17, 0x2A)),
                ("今すぐ試してから購入", Color.FromRgb(0x0F, 0x17, 0x2A))
            ],
            Benefits:
            [
                "購入前に OAuth 接続確認＆AI 設定案内付",
                "中継サーバーなし・Cryptomator 互換で安心"
            ],
            BenefitForeground: Color.FromRgb(0x1E, 0x29, 0x3B),
            CheckAccent: Color.FromRgb(0x05, 0x96, 0x69));

        var image = ComposeSplitCanvas(
            leftSpec,
            rightBackground: Brush("#0D1B2E"),
            dividerColor: Color.FromRgb(0xCB, 0xD5, 0xE1),
            rightGlowColor: Color.FromArgb(0x36, 0x05, 0x96, 0x69),
            drawStage: dc =>
            {
                DrawWindow(
                    dc,
                    trialTarget,
                    trialCropped,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x34, 0xD3, 0x99),
                    isLightStage: false);

                DrawFloatingTag(
                    dc,
                    x: trialTarget.X,
                    y: trialTarget.Y - 58,
                    text: "購入前の体験版（無料デモ保管庫 ＆ 接続確認済み）",
                    fill: Color.FromRgb(0x06, 0x5F, 0x46),
                    foreground: Colors.White,
                    border: Color.FromRgb(0x34, 0xD3, 0x99),
                    fontSize: 23);

                DrawWindow(
                    dc,
                    promoTarget,
                    promoCardBitmap,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x10, 0xB9, 0x81),
                    isLightStage: false);

                DrawWindow(
                    dc,
                    flyTarget,
                    flyoutShot,
                    cornerRadius: 14,
                    borderThickness: 2.5,
                    borderColor: Color.FromRgb(0x38, 0xBD, 0xF8),
                    isLightStage: false,
                    heavyShadow: true);

                DrawFloatingTag(
                    dc,
                    x: flyTarget.Right - 270,
                    y: flyTarget.Y - 58,
                    text: "製品版の常駐パネル",
                    fill: Color.FromRgb(0x02, 0x84, 0xC7),
                    foreground: Colors.White,
                    border: Color.FromRgb(0x7D, 0xD3, 0xFC),
                    fontSize: 23);
            });

        Save(image, outputPath);
    }

    // ---------------------------------------------------------------- Real Window Renderers

    private static RenderTargetBitmap DrawExplorer(VaultProfile vault, string selectedFileName, double width, double height, double scale, bool openSecondTab = false, int expectedRows = 7)
    {
        var host = new Explorer.ExplorerHost
        {
            Queue = new TransferQueue(System.Windows.Threading.Dispatcher.CurrentDispatcher),
            ShowTransfer = (_, _) => { },
            ProviderFor = _ => null,
            OpenSettings = _ => { }
        };
        var window = new Explorer.VaultExplorerWindow(host, vault.Id)
        {
            ThemeMode = ThemeMode.Dark,
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -20000,
            Top = -20000,
            Width = width,
            Height = height
        };
        UiFonts.Apply(window);
        try
        {
            window.Show();
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (window.RowsForTesting.Count < expectedRows && DateTime.UtcNow < end) Pump();
            Assert.Equal(expectedRows, window.RowsForTesting.Count);

            if (openSecondTab)
            {
                var newTab = typeof(Explorer.VaultExplorerWindow).GetMethod("NewTab", BindingFlags.NonPublic | BindingFlags.Instance);
                newTab?.Invoke(window, [new Explorer.ExplorerLocation(vault.Id, "4K動画素材"), null]);
                Pump();
                window.SetTabForTesting(0);
                var tabEnd = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                while (window.RowsForTesting.Count < expectedRows && DateTime.UtcNow < tabEnd) Pump();
            }

            if (width < 960 && window.ListForTesting.View is GridView gridView && gridView.Columns.Count >= 5)
            {
                // Compact user-resizable column widths so all 5 columns (名前, 状態, 更新日時, 種類, サイズ)
                // fit cleanly without horizontal scrolling or wasted middle gap at 820 DIP.
                double[] compactWidths = [198, 56, 124, 116, 76];
                for (var i = 0; i < compactWidths.Length; i++)
                    gridView.Columns[i].Width = compactWidths[i];
                Pump();
            }

            window.ListForTesting.SelectedItem = window.RowsForTesting.FirstOrDefault(row => row.Name == selectedFileName);
            Pump();
            return Shot((FrameworkElement)window.Content, width, height, scale);
        }
        finally
        {
            window.Close();
        }
    }

    private static (RenderTargetBitmap Image, double Width, double Height) DrawHighSpeedTransferWindow(VaultProfile vault, double scale)
    {
        const string from = @"D:\映像アーカイブ\沖縄4K素材";
        const string to = @"C:\Users\you\CryptDrive\仕事・確定申告 2026\4K動画素材";
        var job = new TransferJob(Loc.F("{0} をアップロード", "沖縄4K素材"), to, (_, token) => Task.Delay(Timeout.Infinite, token), vault.Id)
        {
            Kind = TransferKind.Upload,
            State = TransferState.Running,
            Progress = new TransferProgress(
                Path.Combine(from, "A014_Okinawa_4K60.mp4"),
                (long)(1.48 * (1L << 30)),
                (long)(2.40 * (1L << 30)),
                92.4 * (1 << 20),
                TimeSpan.FromSeconds(10),
                18,
                24)
        };
        var window = new TransferStatusWindow
        {
            ThemeMode = ThemeMode.Dark,
            ShowActivated = false,
            ShowInTaskbar = false,
            Left = -20000,
            Top = -20000,
            WindowStartupLocation = WindowStartupLocation.Manual
        };
        UiFonts.Apply(window);
        try
        {
            window.Add(job, new TransferPlaces(from, to));
            var section = window.SectionOf(job)!;
            for (var second = 0; second < 40; second++)
            {
                var mbps = second == 39
                    ? 92.4
                    : 81.5 + 10.5 * Math.Sin(second / 4.3) + (second % 5) * 1.15;
                section.History.Sample(TimeSpan.FromSeconds(second + 2), mbps * (1 << 20));
            }
            window.Refresh();
            window.Show();
            Pump();
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(TransferStatusWindow.WindowWidth, double.PositiveInfinity));
            var height = Math.Ceiling(root.DesiredSize.Height);
            return (Shot(root, TransferStatusWindow.WindowWidth, height, scale), TransferStatusWindow.WindowWidth, height);
        }
        finally
        {
            job.Cancel();
            window.Close();
        }
    }

    private static RenderTargetBitmap DrawFlyout(VaultProfile vault, CloudFilesProvider provider, double scale)
    {
        var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { ThemeMode = ThemeMode.Dark };
        UiFonts.Apply(window);
        var now = DateTime.Now;
        var log = new ActivityLog { Clock = () => now };
        window.Queue.Activities = log;
        void At(TimeSpan ago, Action add) { now = DateTime.Now - ago; add(); }
        At(TimeSpan.FromHours(2), () => log.AddDeleted(vault.Id, "仕事・契約書/古い下書き.txt", false));
        At(TimeSpan.FromMinutes(48), () => log.AddItems(vault.Id, ActivityKind.Uploaded, "写真・RAW素材",
            Enumerable.Range(1, 48).Select(index => ($"写真・RAW素材/DSC_{2000 + index}.jpg", false)).ToList()));
        At(TimeSpan.FromMinutes(27), () => log.AddItems(vault.Id, ActivityKind.Moved, "確定申告 2026", [("確定申告 2026/領収書.png", false)]));
        At(TimeSpan.FromMinutes(14), () => log.Add(new ActivityRecord(vault.Id, ActivityKind.Renamed, "契約書_最終版.txt", "仕事・契約書/契約書_最終版.txt", false, "仕事・契約書", now, OldName: "契約書_案.txt")));
        At(TimeSpan.FromMinutes(6), () => log.AddDownloaded(vault.Id, "写真・RAW素材/沖縄_夕日.jpg"));
        At(TimeSpan.FromSeconds(25), () => log.AddItems(vault.Id, ActivityKind.Uploaded, "写真・RAW素材", [("写真・RAW素材/家族写真.png", false)]));
        now = DateTime.Now;

        var started = new TaskCompletionSource();
        var running = new TransferJob(Loc.F("{0} をアップロード", "4K動画素材_沖縄.mp4"), "動画ライブラリ", async (job, token) =>
        {
            window.Queue.Report(job, new TransferProgress("4K動画素材_沖縄.mp4", (long)(1.48 * (1L << 30)), (long)(2.40 * (1L << 30)), 92.4 * (1 << 20), TimeSpan.FromSeconds(10), 0, 1), "");
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, vault.Id) { Kind = TransferKind.Upload, IconName = "4K動画素材_沖縄.mp4", IconIsDirectory = false };

        var flyout = new TrayFlyoutWindow(window, new TrayFlyoutActions(() => { }, _ => { }, () => { }, () => { }, (_, _, _) => { }, (_, _) => { }))
        {
            ThemeMode = ThemeMode.Dark
        };
        UiFonts.Apply(flyout);
        try
        {
            window.Queue.Enqueue(running);
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!started.Task.IsCompleted && DateTime.UtcNow < end) Pump();
            Pump();
            typeof(CryptDriveWindow).GetMethod("UpdateActivity", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Pump();
            typeof(TrayFlyoutWindow).GetMethod("RefreshAll", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(flyout, null);
            Pump();
            return Shot((FrameworkElement)flyout.Content, TrayFlyoutWindow.FlyoutWidth, TrayFlyoutWindow.FlyoutHeight, scale);
        }
        finally
        {
            running.Cancel();
            flyout.Close();
            window.AllowClose = true;
            window.Close();
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!running.Finished.IsCompleted && DateTime.UtcNow < end) Pump();
        }
    }

    private static (double TopY, double BottomY) FindSettingsUsbCardRange(FrameworkElement root, double totalHeight)
    {
        // Locate the complete rounded settings card containing 仮想 USB ドライブとしてマウント through サンドボックス...
        // so we can zoom into the genuine USB settings card at ~1.7x with clean symmetrical dark margins.
        double? usbTop = null;
        double? usbBottom = null;
        double? dangerTop = null;

        foreach (var tb in LogicalDescendants(root).OfType<TextBlock>())
        {
            var text = tb.Text ?? "";
            if (text.Contains("仮想 USB ドライブとしてマウント", StringComparison.Ordinal))
            {
                // Walk up to the enclosing rounded card Border if present
                DependencyObject? cur = tb;
                while (cur is not null)
                {
                    if (cur is Border b && b.CornerRadius.TopLeft > 0 && b.ActualHeight > 120)
                    {
                        var topPt = b.TranslatePoint(new Point(0, 0), root);
                        var botPt = b.TranslatePoint(new Point(0, b.ActualHeight), root);
                        if (topPt.Y > 40 && botPt.Y > topPt.Y + 120)
                        {
                            usbTop = Math.Max(0, Math.Round(topPt.Y - 6));
                            usbBottom = Math.Min(totalHeight, Math.Round(botPt.Y + 10));
                            return (usbTop.Value, usbBottom.Value);
                        }
                    }
                    cur = VisualTreeHelper.GetParent(cur) ?? LogicalTreeHelper.GetParent(cur);
                }
                var pt = tb.TranslatePoint(new Point(0, 0), root);
                if (pt.Y > 40) usbTop = Math.Min(usbTop ?? pt.Y, pt.Y - 26);
            }
            else if (text.Contains("サンドボックス", StringComparison.Ordinal)
                     || text.Contains("バックグラウンド", StringComparison.Ordinal)
                     || text.Contains("非推奨", StringComparison.Ordinal)
                     || text.Contains("開発ツール", StringComparison.Ordinal))
            {
                var pt = tb.TranslatePoint(new Point(0, tb.ActualHeight), root);
                if (pt.Y > 0) usbBottom = Math.Max(usbBottom ?? 0, pt.Y);
            }
            else if (text.Contains("一覧から外す", StringComparison.Ordinal)
                     || text.Contains("保管庫を削除", StringComparison.Ordinal)
                     || text.Contains("Google ドライブから削除", StringComparison.Ordinal))
            {
                var pt = tb.TranslatePoint(new Point(0, 0), root);
                if (pt.Y > 100) dangerTop = Math.Min(dangerTop ?? totalHeight, pt.Y);
            }
        }

        var top = Math.Max(0, Math.Round(usbTop ?? totalHeight * 0.36));
        double bottom;
        if (usbBottom is > 200 && dangerTop is > 200 && dangerTop > usbBottom + 16)
            bottom = Math.Min(totalHeight, Math.Round(usbBottom.Value + Math.Min(18, (dangerTop.Value - usbBottom.Value) * 0.40)));
        else if (usbBottom is > 200)
            bottom = Math.Min(totalHeight, Math.Round(usbBottom.Value + 18));
        else
            bottom = Math.Min(totalHeight, Math.Round(totalHeight * 0.72));
        return (top, bottom);
    }

    private static double FindTrialContentBottomY(FrameworkElement root, double cropY, double fallbackContentH)
    {
        // Tightly frame right below the デモ保管庫 card (zero empty dark band below the card)
        double? bottomInPane = null;
        foreach (var tb in LogicalDescendants(root).OfType<TextBlock>())
        {
            var text = tb.Text ?? "";
            if (text.Contains("このPCで自動解錠する", StringComparison.Ordinal)
                || text.Contains("暗号化されたファイルを見る", StringComparison.Ordinal))
            {
                var pt = tb.TranslatePoint(new Point(0, tb.ActualHeight), root);
                if (pt.Y > cropY + 120)
                    bottomInPane = Math.Max(bottomInPane ?? 0, pt.Y - cropY);
            }
        }
        return bottomInPane is > 200 ? Math.Round(bottomInPane.Value + 34) : Math.Round(fallbackContentH + 8);
    }

    private static FrameworkElement BuildStandardModeInfoCard(double width, double height)
    {
        var card = new Border
        {
            Width = width,
            Height = height,
            Background = Brush("#0F172A"),
            Padding = new Thickness(22, 24, 22, 24)
        };
        TextElement.SetFontFamily(card, PosterFont);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = "標準モードの特長",
            FontFamily = PosterFont,
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = Brush("#38BDF8"),
            Margin = new Thickness(0, 0, 0, 16)
        });
        stack.Children.Add(new Border
        {
            Height = 2,
            Background = Brush("#1E3A5F"),
            Margin = new Thickness(0, 0, 0, 24)
        });

        string[] items =
        [
            "追加ドライバー不要",
            "☁ / ✓ 高速キャッシュ",
            "外付けHDDから直転送"
        ];
        foreach (var item in items)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 24) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(32) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            row.Children.Add(new TextBlock
            {
                Text = "✓",
                FontFamily = PosterFont,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#34D399"),
                VerticalAlignment = VerticalAlignment.Top
            });

            var tb = new TextBlock
            {
                Text = item,
                FontFamily = PosterFont,
                FontSize = 23.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 33,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            Grid.SetColumn(tb, 1);
            row.Children.Add(tb);
            stack.Children.Add(row);
        }

        stack.Children.Add(new Border
        {
            Background = Brush("#0C2544"),
            BorderBrush = Brush("#38BDF8"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(12, 8, 12, 9),
            Margin = new Thickness(0, 6, 0, 0),
            Child = new TextBlock
            {
                Text = "Windows 11 標準機能のみで動作",
                FontFamily = PosterFont,
                FontSize = 18.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#BAE6FD"),
                TextAlignment = TextAlignment.Center
            }
        });

        card.Child = stack;
        return card;
    }

    private static FrameworkElement BuildDemoVaultPromoCard(double width, double height)
    {
        var card = new Border
        {
            Width = width,
            Height = height,
            Background = Brush("#072A22"),
            Padding = new Thickness(24, 22, 24, 22)
        };
        TextElement.SetFontFamily(card, PosterFont);

        var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        stack.Children.Add(new TextBlock
        {
            Text = "🎁 無料「デモ保管庫」の収録内容",
            FontFamily = PosterFont,
            FontSize = 25,
            FontWeight = FontWeights.Bold,
            Foreground = Brush("#6EE7B7"),
            Margin = new Thickness(0, 0, 0, 14)
        });
        stack.Children.Add(new Border
        {
            Height = 2,
            Background = Brush("#0F5141"),
            Margin = new Thickness(0, 0, 0, 16)
        });

        string[] lines =
        [
            "・コラム全 9 本『暗号化よもやま話』",
            "・60fps 機能紹介クリップ 5 本",
            "・本物の .c9r 復号（☁ → ✓）を即体験"
        ];
        foreach (var line in lines)
        {
            stack.Children.Add(new TextBlock
            {
                Text = line,
                FontFamily = PosterFont,
                FontSize = 23,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 33,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                Margin = new Thickness(0, 0, 0, 10)
            });
        }

        stack.Children.Add(new Border
        {
            Background = Brush("#0B3D31"),
            BorderBrush = Brush("#34D399"),
            BorderThickness = new Thickness(1.5),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 7, 14, 8),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = "※ログイン不要・設定不要で今すぐ開けます",
                FontFamily = PosterFont,
                FontSize = 20,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#A7F3D0")
            }
        });

        card.Child = stack;
        return card;
    }

    // ---------------------------------------------------------------- Showcase 1: High-Impact Google Drive Cipher Card (.c9r)

    private sealed record CipherEntry(string Name, bool IsDir, string SizeLabel);

    private static (string BucketBreadcrumb, List<CipherEntry> Entries) ReadRealCipherEntries(string vaultFolder)
    {
        var dRoot = Path.Combine(vaultFolder, "d");
        var rootBucket = Directory.EnumerateDirectories(dRoot)
            .SelectMany(Directory.EnumerateDirectories)
            .OrderByDescending(dir => Directory.EnumerateFileSystemEntries(dir, "*.c9r").Count())
            .First();
        var rel = Path.GetRelativePath(vaultFolder, rootBucket).Replace('\\', '/');
        var parts = rel.Split('/');
        var shortDir = parts.Length >= 3 ? $"{parts[0]} ＞ {parts[1]} ＞ {parts[2][..Math.Min(10, parts[2].Length)]}…" : rel;

        var list = new List<CipherEntry>();
        foreach (var entryPath in Directory.EnumerateFileSystemEntries(rootBucket, "*.c9r")
                     .OrderBy(p => Path.GetFileName(p) == "dirid.c9r" ? 0 : 1)
                     .ThenByDescending(p => Path.GetFileName(p).Length)
                     .ThenBy(p => Path.GetFileName(p), StringComparer.Ordinal))
        {
            var name = Path.GetFileName(entryPath);
            if (Directory.Exists(entryPath))
                list.Add(new CipherEntry(name, true, "—"));
            else
                list.Add(new CipherEntry(name, false, FormatBytes(new FileInfo(entryPath).Length)));
        }
        return (shortDir, list);
    }

    private static string FormatBytes(long bytes) => bytes switch
    {
        >= 1_048_576 => $"{bytes / 1_048_576.0:0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.#} KB",
        _ => $"{bytes} B"
    };

    private static FrameworkElement BuildGoogleDriveCipherPanel(string bucketBreadcrumb, List<CipherEntry> entries, double width, double height)
    {
        var root = new Grid
        {
            Width = width,
            Height = height,
            Background = Brush("#161922")
        };
        TextElement.SetFontFamily(root, PosterFont);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(54) }); // bold orange/amber top banner
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) }); // breadcrumb
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // 4 HUGE rows

        // 1. High-contrast amber/orange top banner
        var banner = new Border
        {
            Background = Brush("#9A3412"),
            Padding = new Thickness(20, 0, 20, 0)
        };
        var bannerStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        bannerStack.Children.Add(new TextBlock
        {
            Text = "\uE72E",
            FontFamily = IconFont,
            FontSize = 23,
            Foreground = Brush("#FDE68A"),
            Margin = new Thickness(0, 1, 12, 0),
            VerticalAlignment = VerticalAlignment.Center
        });
        bannerStack.Children.Add(new TextBlock
        {
            Text = "Google ドライブ保存側：ファイル名も中身も解読不能（.c9r 構造イメージ）",
            FontFamily = PosterFont,
            FontSize = 24,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        });
        banner.Child = bannerStack;
        Grid.SetRow(banner, 0);
        root.Children.Add(banner);

        // 2. Breadcrumb
        var crumb = new Border
        {
            Background = Brush("#1E2330"),
            BorderBrush = Brush("#2E3548"),
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(22, 0, 22, 0)
        };
        crumb.Child = new TextBlock
        {
            Text = $"保存先 ＞ メイン保管庫 ＞ {bucketBreadcrumb}（Cryptomator Format 8）",
            FontFamily = PosterFont,
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = Brush("#FCD34D"),
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(crumb, 1);
        root.Children.Add(crumb);

        // 3. 4 LARGE rows of genuine .c9r entries (skip dirid.c9r; prefer long ciphertext names so .c9r pops!)
        var candidates = entries.Where(e => !string.Equals(e.Name, "dirid.c9r", StringComparison.OrdinalIgnoreCase)).ToList();
        var picked = new List<CipherEntry>();
        picked.AddRange(candidates.Where(e => !e.IsDir).Take(2));
        picked.AddRange(candidates.Where(e => e.IsDir).Take(2));
        foreach (var extra in candidates)
        {
            if (picked.Count >= 4) break;
            if (!picked.Contains(extra)) picked.Add(extra);
        }
        var shown = picked.Take(4).ToList();

        var rowsGrid = new Grid { Margin = new Thickness(18, 12, 18, 14) };
        for (var i = 0; i < 4; i++)
            rowsGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        for (var i = 0; i < shown.Count; i++)
        {
            var item = shown[i];
            var rowBorder = new Border
            {
                Background = i % 2 == 0 ? Brush("#1E2433") : Brush("#191E2A"),
                BorderBrush = Brush("#2D3548"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 0, 18, 0),
                Margin = new Thickness(0, 5, 0, 5)
            };

            var rg = new Grid();
            rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            rg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            rg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(122) });

            var glyph = new TextBlock
            {
                Text = item.IsDir ? "\uE8B7" : "\uE72E",
                FontFamily = IconFont,
                FontSize = 25,
                Foreground = item.IsDir ? Brush("#FBBF24") : Brush("#FB7185"),
                VerticalAlignment = VerticalAlignment.Center
            };
            rg.Children.Add(glyph);

            // Preserve the trailing .c9r extension even for very long ciphertext names at 24.5pt Bold mono
            var displayName = item.Name.Length > 38 && item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase)
                ? $"{item.Name[..32]}….c9r"
                : item.Name;
            var nameBlock = new TextBlock
            {
                Text = displayName,
                FontFamily = MonoFont,
                FontSize = 24.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#F8FAFC"),
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(4, 0, 14, 0)
            };
            Grid.SetColumn(nameBlock, 1);
            rg.Children.Add(nameBlock);

            var crimsonBadge = new Border
            {
                Background = Brush("#DC2626"),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(16, 5, 16, 6),
                Margin = new Thickness(0, 0, 12, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Child = new TextBlock
                {
                    Text = "解読不能",
                    FontFamily = PosterFont,
                    FontSize = 23,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White
                }
            };
            Grid.SetColumn(crimsonBadge, 2);
            rg.Children.Add(crimsonBadge);

            var sizeBlock = new TextBlock
            {
                Text = item.SizeLabel,
                FontFamily = PosterFont,
                FontSize = 21,
                FontWeight = FontWeights.SemiBold,
                Foreground = Brush("#CBD5E1"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeBlock, 3);
            rg.Children.Add(sizeBlock);

            rowBorder.Child = rg;
            Grid.SetRow(rowBorder, i);
            rowsGrid.Children.Add(rowBorder);
        }

        Grid.SetRow(rowsGrid, 2);
        root.Children.Add(rowsGrid);

        return root;
    }

    // ---------------------------------------------------------------- Showcase 2: Zoomed Windows 11 Dark "PC" Explorer

    private static FrameworkElement BuildWindows11ThisPcPanel(BitmapSource officialIcon, double width, double height)
    {
        var root = new Grid
        {
            Width = width,
            Height = height,
            Background = Brush("#191919")
        };
        TextElement.SetFontFamily(root, PosterFont);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) }); // Tab bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) }); // Address bar
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Split Body

        // 1. Windows 11 Tab Bar
        var tabBar = new Grid { Background = Brush("#202020") };
        tabBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        tabBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tabBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 6, 0, 0) };
        var activeTab = new Border
        {
            Background = Brush("#2C2C2C"),
            CornerRadius = new CornerRadius(8, 8, 0, 0),
            Width = 220,
            Padding = new Thickness(14, 0, 12, 0),
            Child = new DockPanel
            {
                LastChildFill = true,
                Children =
                {
                    new TextBlock { Text = "\uE7F4", FontFamily = IconFont, FontSize = 16, Foreground = Brush("#60CDFF"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) },
                    new TextBlock { Text = "\uE8BB", FontFamily = IconFont, FontSize = 11, Foreground = Brush("#A0A0A0"), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right }.Also(t => DockPanel.SetDock(t, Dock.Right)),
                    new TextBlock { Text = "PC", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brush("#FFFFFF"), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        tabStrip.Children.Add(activeTab);
        tabStrip.Children.Add(new TextBlock { Text = "\uE710", FontFamily = IconFont, FontSize = 14, Foreground = Brush("#CCCCCC"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 2) });
        tabBar.Children.Add(tabStrip);

        var captions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        foreach (var glyph in new[] { "\uE921", "\uE922", "\uE8BB" })
            captions.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 12, Foreground = Brush("#CCCCCC"), Width = 42, TextAlignment = TextAlignment.Center });
        Grid.SetColumn(captions, 2);
        tabBar.Children.Add(captions);
        Grid.SetRow(tabBar, 0);
        root.Children.Add(tabBar);

        // 2. Navigation & Address Bar
        var addrRow = new Border { Background = Brush("#2C2C2C"), Padding = new Thickness(14, 6, 14, 6), BorderBrush = Brush("#363636"), BorderThickness = new Thickness(0, 0, 0, 1) };
        var addrGrid = new Grid();
        addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        addrGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });

        var navBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        foreach (var g in new[] { "\uE72B", "\uE72A", "\uE74A", "\uE72C" })
            navBtns.Children.Add(new TextBlock { Text = g, FontFamily = IconFont, FontSize = 15, Foreground = Brush("#B8B8B8"), Width = 32, TextAlignment = TextAlignment.Center });
        addrGrid.Children.Add(navBtns);

        var addrBox = new Border
        {
            Background = Brush("#383838"),
            BorderBrush = Brush("#4A4A4A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(0, 0, 12, 0),
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                VerticalAlignment = VerticalAlignment.Center,
                Children =
                {
                    new TextBlock { Text = "\uE7F4", FontFamily = IconFont, FontSize = 15, Foreground = Brush("#60CDFF"), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = ">   PC", FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Brush("#F8FAFC"), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        Grid.SetColumn(addrBox, 1);
        addrGrid.Children.Add(addrBox);

        var searchBox = new Border
        {
            Background = Brush("#383838"),
            BorderBrush = Brush("#4A4A4A"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(12, 0, 12, 0),
            Child = new DockPanel
            {
                Children =
                {
                    new TextBlock { Text = "\uE721", FontFamily = IconFont, FontSize = 14, Foreground = Brush("#A0A0A0"), VerticalAlignment = VerticalAlignment.Center }.Also(t => DockPanel.SetDock(t, Dock.Right)),
                    new TextBlock { Text = "PC の検索", FontSize = 14, Foreground = Brush("#A0A0A0"), VerticalAlignment = VerticalAlignment.Center }
                }
            }
        };
        Grid.SetColumn(searchBox, 2);
        addrGrid.Children.Add(searchBox);
        addrRow.Child = addrGrid;
        Grid.SetRow(addrRow, 1);
        root.Children.Add(addrRow);

        // 3. Split Body: Enlarged Left Navigation Sidebar (286px) + Main Devices & Drives Pane
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(286) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var navPane = new Border { Background = Brush("#1A1A1A"), BorderBrush = Brush("#2F2F2F"), BorderThickness = new Thickness(0, 0, 1, 0), Padding = new Thickness(10, 14, 10, 14) };
        var navList = new StackPanel();
        navList.Children.Add(NavRow("\uE80F", "#60CDFF", "ホーム", indent: 12, chevron: null));
        navList.Children.Add(NavRowWithIcon(officialIcon, "仕事・確定申告", indent: 6));
        navList.Children.Add(NavDivider());
        navList.Children.Add(NavRow("\uE7F4", "#60CDFF", "PC", indent: 6, chevron: "\uE70D", selected: true));
        navList.Children.Add(NavRow("\uEDA2", "#CBD5E1", "ローカル ディスク (C:)", indent: 22, chevron: "\uE76C", fontSize: 16.5));

        // Root-level highlighted entry directly below PC with standard Windows drive icon + vivid emerald callout pill
        var pinnedContainer = new Border
        {
            Background = Brush("#102B33"),
            BorderBrush = Brush("#34D399"),
            BorderThickness = new Thickness(2),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 8, 8, 9),
            Margin = new Thickness(0, 10, 0, 10)
        };
        var pinnedStack = new StackPanel();
        var pinnedTop = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        pinnedTop.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = IconFont, FontSize = 11, Foreground = Brush("#94A3B8"), Width = 14, VerticalAlignment = VerticalAlignment.Center });
        pinnedTop.Children.Add(new TextBlock { Text = "\uEDA2", FontFamily = IconFont, FontSize = 20, Foreground = Brush("#6EE7B7"), Width = 28, VerticalAlignment = VerticalAlignment.Center });
        pinnedTop.Children.Add(new TextBlock
        {
            Text = "メイン保管庫 (Z:)",
            FontFamily = PosterFont,
            FontSize = 19.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        });
        pinnedStack.Children.Add(pinnedTop);

        pinnedStack.Children.Add(new Border
        {
            Background = Brush("#6EE7B7"),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(6, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = "★ 左サイドバーに常時表示！",
                FontFamily = PosterFont,
                FontSize = 16.5,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#064E3B")
            }
        });
        pinnedContainer.Child = pinnedStack;
        navList.Children.Add(pinnedContainer);

        navList.Children.Add(NavRow("\uE774", "#94A3B8", "ネットワーク", indent: 6, chevron: "\uE76C"));
        navPane.Child = navList;
        body.Children.Add(navPane);

        // Right Main Pane: HUGE Devices and Drives Tiles
        var mainGrid = new Grid { Margin = new Thickness(24, 20, 24, 16) };
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var headerDock = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 18) };
        var sectionHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sectionHeader.Children.Add(new TextBlock { Text = "\uE70D", FontFamily = IconFont, FontSize = 14, Foreground = Brush("#CBD5E1"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 0) });
        sectionHeader.Children.Add(new TextBlock { Text = "デバイスとドライブ (2)", FontFamily = PosterFont, FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brush("#F8FAFC"), VerticalAlignment = VerticalAlignment.Center });
        DockPanel.SetDock(sectionHeader, Dock.Left);
        headerDock.Children.Add(sectionHeader);

        var disclaimer = new TextBlock
        {
            Text = "※Windows 11 エクスプローラー表示イメージ",
            FontFamily = PosterFont,
            FontSize = 14.5,
            Foreground = Brush("#94A3B8"),
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(disclaimer, Dock.Right);
        headerDock.Children.Add(disclaimer);

        Grid.SetRow(headerDock, 0);
        mainGrid.Children.Add(headerDock);

        var tilesGrid = new Grid { VerticalAlignment = VerticalAlignment.Top };
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(0.92, GridUnitType.Star) });
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        tilesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.18, GridUnitType.Star) });

        var cTile = DriveTile(
            title: "ローカル ディスク (C:)",
            usageText: "空き 118 GB / 476 GB",
            fillFraction: 0.752,
            barColor: "#38BDF8",
            highlighted: false,
            badgeText: null);
        Grid.SetColumn(cTile, 0);
        tilesGrid.Children.Add(cTile);

        var zTile = DriveTile(
            title: "メイン保管庫 (Z:)",
            usageText: "空き領域 1.69 TB / 2.00 TB",
            fillFraction: 0.156,
            barColor: "#34D399",
            highlighted: true,
            badgeText: "ローカル SSD 消費 0 バイト");
        Grid.SetColumn(zTile, 2);
        tilesGrid.Children.Add(zTile);

        Grid.SetRow(tilesGrid, 1);
        mainGrid.Children.Add(tilesGrid);

        Grid.SetColumn(mainGrid, 1);
        body.Children.Add(mainGrid);
        Grid.SetRow(body, 2);
        root.Children.Add(body);

        return root;
    }

    private static FrameworkElement NavDivider() => new Border { Height = 1, Background = Brush("#2F2F2F"), Margin = new Thickness(8, 8, 8, 8) };

    private static FrameworkElement NavRow(string glyph, string glyphHex, string text, double indent, string? chevron, bool selected = false, double fontSize = 18)
    {
        var border = new Border
        {
            Background = selected ? Brush("#2D2D2D") : Brushes.Transparent,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(indent, 7, 8, 7),
            Margin = new Thickness(0, 1, 0, 1)
        };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (selected)
            sp.Children.Add(new Border { Width = 3.5, Height = 20, CornerRadius = new CornerRadius(2), Background = Brush("#38BDF8"), Margin = new Thickness(-6, 0, 6, 0) });
        sp.Children.Add(new TextBlock { Text = chevron ?? "", FontFamily = IconFont, FontSize = 10, Foreground = Brush("#9A9A9A"), Width = 14, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = glyph, FontFamily = IconFont, FontSize = 18, Foreground = Brush(glyphHex), Width = 26, VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = PosterFont,
            FontSize = fontSize,
            FontWeight = selected ? FontWeights.Bold : FontWeights.SemiBold,
            Foreground = Brush("#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });
        border.Child = sp;
        return border;
    }

    private static FrameworkElement NavRowWithIcon(BitmapSource icon, string text, double indent)
    {
        var border = new Border { Padding = new Thickness(indent, 7, 6, 7), Margin = new Thickness(0, 1, 0, 1) };
        var sp = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        sp.Children.Add(new TextBlock { Text = "\uE76C", FontFamily = IconFont, FontSize = 10, Foreground = Brush("#9A9A9A"), Width = 14, VerticalAlignment = VerticalAlignment.Center });
        var img = new Image { Source = icon, Width = 22, Height = 22, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        sp.Children.Add(img);
        sp.Children.Add(new TextBlock
        {
            Text = text,
            FontFamily = PosterFont,
            FontSize = 17.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brush("#F8FAFC"),
            VerticalAlignment = VerticalAlignment.Center
        });
        border.Child = sp;
        return border;
    }

    private static FrameworkElement DriveTile(string title, string usageText, double fillFraction, string barColor, bool highlighted, string? badgeText)
    {
        var tile = new Border
        {
            Background = highlighted ? Brush("#112C3B") : Brush("#242424"),
            BorderBrush = highlighted ? Brush("#34D399") : Brush("#3A3A3A"),
            BorderThickness = new Thickness(highlighted ? 2.8 : 1.2),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(16, 18, 16, 18)
        };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(highlighted ? 78 : 66) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var iconBox = new Border
        {
            Width = highlighted ? 64 : 54,
            Height = highlighted ? 64 : 54,
            CornerRadius = new CornerRadius(12),
            Background = highlighted ? Brush("#154354") : Brush("#30343D"),
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock
            {
                Text = "\uEDA2",
                FontFamily = IconFont,
                FontSize = highlighted ? 36 : 30,
                Foreground = highlighted ? Brush("#A7F3D0") : Brush("#CBD5E1"),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        grid.Children.Add(iconBox);

        var info = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
        info.Children.Add(new TextBlock
        {
            Text = title,
            FontFamily = PosterFont,
            FontSize = highlighted ? 24 : 19,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        var barTrack = new Border
        {
            Height = highlighted ? 18 : 15,
            Background = Brush("#363B44"),
            CornerRadius = new CornerRadius(4),
            Margin = new Thickness(0, 12, 0, 10),
            ClipToBounds = true
        };
        var barGrid = new Grid();
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(fillFraction, GridUnitType.Star) });
        barGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(Math.Max(0.01, 1.0 - fillFraction), GridUnitType.Star) });
        barGrid.Children.Add(new Border { Background = Brush(barColor), CornerRadius = new CornerRadius(4) });
        barTrack.Child = barGrid;
        info.Children.Add(barTrack);

        info.Children.Add(new TextBlock
        {
            Text = usageText,
            FontFamily = PosterFont,
            FontSize = highlighted ? 18 : 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = highlighted ? Brush("#E0F2FE") : Brush("#CBD5E1")
        });

        if (badgeText is not null)
        {
            info.Children.Add(new Border
            {
                Background = Brush("#6EE7B7"),
                CornerRadius = new CornerRadius(9),
                Padding = new Thickness(12, 5, 12, 5),
                Margin = new Thickness(0, 12, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = badgeText,
                    FontFamily = PosterFont,
                    FontSize = 18,
                    FontWeight = FontWeights.Bold,
                    Foreground = Brush("#064E3B")
                }
            });
        }

        Grid.SetColumn(info, 1);
        grid.Children.Add(info);
        tile.Child = grid;
        return tile;
    }

    // ---------------------------------------------------------------- Split Editorial Canvas & Poster Typography

    private sealed record EditorialPanelSpec(
        double Width,
        Brush Background,
        string KickerText,
        Color KickerFill,
        Color KickerForeground,
        double HeadlineSize,
        (string Text, Color Color)[] HeadlineLines,
        string[] Benefits,
        Color BenefitForeground,
        Color CheckAccent,
        string? NoteText = null,
        Color? NoteFill = null,
        Color? NoteBorder = null,
        Color? NoteForeground = null);

    private static BitmapSource ComposeSplitCanvas(
        EditorialPanelSpec leftSpec,
        Brush rightBackground,
        Color dividerColor,
        Action<DrawingContext> drawStage,
        Color? rightGlowColor = null)
    {
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        TextOptions.SetTextRenderingMode(visual, TextRenderingMode.ClearType);
        using (var dc = visual.RenderOpen())
        {
            // Right stage full surface
            dc.DrawRectangle(rightBackground, null, new Rect(leftSpec.Width, 0, CanvasWidth - leftSpec.Width, CanvasHeight));

            if (rightGlowColor is { } glow)
            {
                var radial = new RadialGradientBrush
                {
                    Center = new Point(0.55, 0.45),
                    GradientOrigin = new Point(0.55, 0.45),
                    RadiusX = 0.55,
                    RadiusY = 0.55,
                    GradientStops =
                    [
                        new GradientStop(glow, 0.0),
                        new GradientStop(Color.FromArgb(0, glow.R, glow.G, glow.B), 1.0)
                    ]
                };
                dc.DrawRectangle(radial, null, new Rect(leftSpec.Width, 0, CanvasWidth - leftSpec.Width, CanvasHeight));
            }

            // Left editorial panel (rendered via WPF layout for exact vertical centering and auto-fit poster headlines)
            var leftBitmap = RenderEditorialPanel(leftSpec);
            dc.DrawImage(leftBitmap, new Rect(0, 0, leftSpec.Width, CanvasHeight));

            // Crisp 2px architectural divider between left editorial panel and right stage
            dc.DrawRectangle(new SolidColorBrush(dividerColor), null, new Rect(leftSpec.Width - 1, 0, 2, CanvasHeight));

            // Right stage cards & callouts
            drawStage(dc);
        }

        var image = new RenderTargetBitmap(CanvasWidth, CanvasHeight, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return image;
    }

    private static RenderTargetBitmap RenderEditorialPanel(EditorialPanelSpec spec)
    {
        const double padLeft = 34;
        const double padRight = 26;
        var availW = spec.Width - padLeft - padRight;

        var container = new Grid
        {
            Width = spec.Width,
            Height = CanvasHeight,
            Background = spec.Background
        };

        var stack = new StackPanel
        {
            Margin = new Thickness(padLeft, 40, padRight, 40),
            VerticalAlignment = VerticalAlignment.Center
        };
        TextElement.SetFontFamily(stack, PosterFont);

        // 1. Kicker Pill Badge (28px Bold)
        var kicker = new Border
        {
            Background = new SolidColorBrush(spec.KickerFill),
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(20, 9, 20, 10),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 0, 0, 0),
            Child = new TextBlock
            {
                Text = spec.KickerText,
                FontFamily = PosterFont,
                FontSize = 28,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(spec.KickerForeground)
            }
        };
        stack.Children.Add(kicker);

        // 2. 3-Line Poster Headline (target 86px, auto-fit by 1px steps to fit availW without right-edge clipping)
        var headlineSize = spec.HeadlineSize;
        while (headlineSize > 68)
        {
            var fitsAll = true;
            foreach (var (lineText, _) in spec.HeadlineLines)
            {
                var probe = new TextBlock
                {
                    Text = lineText,
                    FontFamily = PosterFont,
                    FontSize = headlineSize,
                    FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.NoWrap
                };
                probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                if (probe.DesiredSize.Width > availW)
                {
                    fitsAll = false;
                    break;
                }
            }
            if (fitsAll) break;
            headlineSize -= 1;
        }

        var headlineStack = new StackPanel { Margin = new Thickness(0, 22, 0, 22) };
        foreach (var (lineText, lineColor) in spec.HeadlineLines)
        {
            headlineStack.Children.Add(new TextBlock
            {
                Text = lineText,
                FontFamily = PosterFont,
                FontSize = headlineSize,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(lineColor),
                LineHeight = Math.Round(headlineSize * 1.20),
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                TextWrapping = TextWrapping.NoWrap,
                Margin = new Thickness(0, 0, 0, 4)
            });
        }
        stack.Children.Add(headlineStack);

        // 3. 2 Bold Checkmark Benefit Lines (30px Bold, hanging indent, clean 1-2 line wrap)
        foreach (var benefit in spec.Benefits)
        {
            var row = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var check = new TextBlock
            {
                Text = "✓",
                FontFamily = PosterFont,
                FontSize = 31,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(spec.CheckAccent),
                VerticalAlignment = VerticalAlignment.Top
            };
            row.Children.Add(check);

            var textBlock = new TextBlock
            {
                Text = benefit,
                FontFamily = PosterFont,
                FontSize = 30,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(spec.BenefitForeground),
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 41,
                LineStackingStrategy = LineStackingStrategy.BlockLineHeight
            };
            Grid.SetColumn(textBlock, 1);
            row.Children.Add(textBlock);
            stack.Children.Add(row);
        }

        // 4. Optional Compact Note Pill (24px Bold)
        if (spec.NoteText is { Length: > 0 } && spec.NoteFill is { } nf && spec.NoteBorder is { } nb && spec.NoteForeground is { } nfg)
        {
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(nf),
                BorderBrush = new SolidColorBrush(nb),
                BorderThickness = new Thickness(1.8),
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(18, 9, 18, 10),
                Margin = new Thickness(0, 28, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Child = new TextBlock
                {
                    Text = spec.NoteText,
                    FontFamily = PosterFont,
                    FontSize = 24,
                    FontWeight = FontWeights.Bold,
                    Foreground = new SolidColorBrush(nfg)
                }
            });
        }

        container.Children.Add(stack);
        return Shot(container, spec.Width, CanvasHeight, 1.0);
    }

    private static void DrawBanneredWindowCard(
        DrawingContext dc,
        Rect frame,
        double bannerHeight,
        Color bannerFill,
        string bannerText,
        BitmapSource shot,
        Color borderColor,
        bool isLightStage)
    {
        DrawCardShadow(dc, frame, cornerRadius: 14, isLightStage, heavyShadow: false);

        var clip = new RectangleGeometry(frame, 14, 14);
        dc.PushClip(clip);

        // Integrated top banner
        var bannerEl = new Border
        {
            Width = frame.Width,
            Height = bannerHeight,
            Background = new SolidColorBrush(bannerFill),
            Padding = new Thickness(20, 0, 20, 0),
            Child = new TextBlock
            {
                Text = bannerText,
                FontFamily = PosterFont,
                FontSize = 24,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var bannerBmp = Shot(bannerEl, frame.Width, bannerHeight, 1.0);
        dc.DrawImage(bannerBmp, new Rect(frame.X, frame.Y, frame.Width, bannerHeight));

        // Crisp dark window body below banner
        var bodyRect = new Rect(frame.X, frame.Y + bannerHeight, frame.Width, frame.Height - bannerHeight);
        dc.DrawRectangle(Brush("#202020"), null, bodyRect);
        dc.DrawImage(shot, bodyRect);
        dc.Pop();

        dc.DrawGeometry(null, new Pen(new SolidColorBrush(borderColor), 2.5), clip);
    }

    private static void DrawWindow(
        DrawingContext dc,
        Rect frame,
        BitmapSource shot,
        double cornerRadius = 14,
        double borderThickness = 2.5,
        Color? borderColor = null,
        bool isLightStage = false,
        bool heavyShadow = false)
    {
        DrawCardShadow(dc, frame, cornerRadius, isLightStage, heavyShadow);

        var corners = new RectangleGeometry(frame, cornerRadius, cornerRadius);
        dc.PushClip(corners);
        dc.DrawRectangle(Brush("#202020"), null, frame);
        dc.DrawImage(shot, frame);
        dc.Pop();

        var edge = borderColor ?? Color.FromArgb(0x90, 0x94, 0xA3, 0xB8);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(edge), borderThickness), corners);
    }

    private static void DrawCardShadow(DrawingContext dc, Rect frame, double cornerRadius, bool isLightStage, bool heavyShadow)
    {
        var rings = heavyShadow ? 16 : 12;
        var baseAlpha = isLightStage
            ? (heavyShadow ? 15 : 10)
            : (heavyShadow ? 22 : 15);
        var yOffset = heavyShadow ? 14.0 : 10.0;
        for (var ring = 1; ring <= rings; ring++)
        {
            var spread = ring * 2.4;
            var alpha = (byte)Math.Max(2, baseAlpha - ring + 1);
            var shadowColor = isLightStage
                ? Color.FromArgb(alpha, 0x0F, 0x17, 0x2A)
                : Color.FromArgb(alpha, 0x00, 0x00, 0x00);
            dc.DrawRoundedRectangle(
                new SolidColorBrush(shadowColor),
                null,
                new Rect(frame.X - spread, frame.Y - spread + yOffset, frame.Width + 2 * spread, frame.Height + 2 * spread),
                cornerRadius + spread,
                cornerRadius + spread);
        }
    }

    private static void DrawCenterBridgeBadge(DrawingContext dc, double centerX, double centerY, string text)
    {
        var pill = new Border
        {
            Background = Brush("#0F172A"),
            BorderBrush = Brush("#38BDF8"),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(28),
            Padding = new Thickness(28, 10, 28, 11),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = PosterFont,
                FontSize = 26,
                FontWeight = FontWeights.Bold,
                Foreground = Brushes.White
            }
        };
        pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = Math.Ceiling(pill.DesiredSize.Width);
        var h = Math.Ceiling(pill.DesiredSize.Height);
        var rect = new Rect(centerX - w / 2, centerY - h / 2, w, h);

        for (var ring = 1; ring <= 8; ring++)
        {
            var spread = ring * 2.4;
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb((byte)(18 - ring), 0x0F, 0x17, 0x2A)),
                null,
                new Rect(rect.X - spread, rect.Y - spread + 4, rect.Width + 2 * spread, rect.Height + 2 * spread),
                28 + spread, 28 + spread);
        }

        var bmp = Shot(pill, w, h, 1.0);
        dc.DrawImage(bmp, rect);
    }

    private static void DrawAmberCalloutPill(DrawingContext dc, double leftAlignX, double y, string text)
    {
        var pill = new Border
        {
            Background = Brush("#1E1B4B"),
            BorderBrush = Brush("#F59E0B"),
            BorderThickness = new Thickness(3),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(20, 10, 20, 11),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = PosterFont,
                FontSize = 26,
                FontWeight = FontWeights.Bold,
                Foreground = Brush("#FEF08A")
            }
        };
        pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = Math.Ceiling(pill.DesiredSize.Width);
        var h = Math.Ceiling(pill.DesiredSize.Height);
        var rect = new Rect(Math.Clamp(leftAlignX, 0, CanvasWidth - w - 16), y, w, h);

        for (var ring = 1; ring <= 6; ring++)
        {
            var spread = ring * 2.2;
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb((byte)(20 - ring * 2), 0xF5, 0x9E, 0x0B)),
                null,
                new Rect(rect.X - spread, rect.Y - spread + 2, rect.Width + 2 * spread, rect.Height + 2 * spread),
                14 + spread, 14 + spread);
        }

        var bmp = Shot(pill, w, h, 1.0);
        dc.DrawImage(bmp, rect);
    }

    private static void DrawFloatingTag(
        DrawingContext dc,
        double x,
        double y,
        string text,
        Color fill,
        Color foreground,
        Color? border = null,
        double fontSize = 22)
    {
        var pill = new Border
        {
            Background = new SolidColorBrush(fill),
            BorderBrush = new SolidColorBrush(border ?? fill),
            BorderThickness = new Thickness(border is not null ? 2 : 0),
            CornerRadius = new CornerRadius(11),
            Padding = new Thickness(16, 7, 16, 8),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = PosterFont,
                FontSize = fontSize,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(foreground)
            }
        };
        pill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var w = Math.Ceiling(pill.DesiredSize.Width);
        var h = Math.Ceiling(pill.DesiredSize.Height);
        var clampedX = Math.Clamp(x, 0, CanvasWidth - w - 16);
        var rect = new Rect(clampedX, y, w, h);

        for (var ring = 1; ring <= 5; ring++)
        {
            var spread = ring * 2.0;
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb((byte)(16 - ring * 2), 0x02, 0x06, 0x17)),
                null,
                new Rect(rect.X - spread, rect.Y - spread + 4, rect.Width + 2 * spread, rect.Height + 2 * spread),
                11 + spread, 11 + spread);
        }

        var bmp = Shot(pill, w, h, 1.0);
        dc.DrawImage(bmp, rect);
    }

    // ---------------------------------------------------------------- Shared Helpers

    private static BitmapSource CropFraction(BitmapSource src, double xFrac, double yFrac, double wFrac, double hFrac)
    {
        var x = Math.Clamp((int)Math.Floor(src.PixelWidth * xFrac), 0, Math.Max(0, src.PixelWidth - 1));
        var y = Math.Clamp((int)Math.Floor(src.PixelHeight * yFrac), 0, Math.Max(0, src.PixelHeight - 1));
        var w = Math.Clamp((int)Math.Ceiling(src.PixelWidth * wFrac), 1, src.PixelWidth - x);
        var h = Math.Clamp((int)Math.Ceiling(src.PixelHeight * hFrac), 1, src.PixelHeight - y);
        var cropped = new CroppedBitmap(src, new Int32Rect(x, y, w, h));
        cropped.Freeze();
        return cropped;
    }

    private static LinearGradientBrush VerticalGradient(string topHex, string bottomHex)
    {
        var g = new LinearGradientBrush
        {
            StartPoint = new Point(0.1, 0),
            EndPoint = new Point(0.9, 1),
            GradientStops =
            [
                new GradientStop((Color)ColorConverter.ConvertFromString(topHex), 0.0),
                new GradientStop((Color)ColorConverter.ConvertFromString(bottomHex), 1.0)
            ]
        };
        g.Freeze();
        return g;
    }

    private static BitmapSource LoadOfficialAppIcon()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream("CryptDrive.Assets.CryptDrive.ico")
            ?? throw new InvalidOperationException("Official CryptDrive.ico embedded resource is missing.");
        var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).First();
        best.Freeze();
        return best;
    }

    private static SolidColorBrush Brush(string hex)
    {
        var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex)!;
        brush.Freeze();
        return brush;
    }

    private static RenderTargetBitmap Shot(FrameworkElement root, double width, double height, double scale)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var shot = new RenderTargetBitmap(
            (int)Math.Ceiling(width * scale),
            (int)Math.Ceiling(height * scale),
            96 * scale,
            96 * scale,
            PixelFormats.Pbgra32);
        shot.Render(root);
        return shot;
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var inner in LogicalDescendants(child)) yield return inner;
        }
    }

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
            System.Windows.Threading.DispatcherPriority.Background,
            () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Thread.Sleep(20);
    }

    private static void OnSta(Action draw)
    {
        System.Runtime.ExceptionServices.ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { draw(); }
            catch (Exception error) { failure = System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error); }
            finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromMinutes(3)), "Showcase screenshots were not drawn in time.");
        failure?.Throw();
    }

    private static void Save(BitmapSource image, string path)
    {
        var opaque = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(opaque));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}

file static class ShowcaseExtensions
{
    public static T Also<T>(this T value, Action<T> action)
    {
        action(value);
        return value;
    }
}
