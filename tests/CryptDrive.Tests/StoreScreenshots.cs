#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The Microsoft Store listing's screenshots (1920 x 1080 PNG), drawn from CryptDrive's own windows off screen: its
/// explorer on a vault with a few files, the transfer window over it, the window's pages (a vault's settings window over
/// its page), and the notification area's panel ("最近のアクティビティ") over the explorer, at their first size, as the
/// full product shows them, on a quiet background, in the light and the dark look, in each of the 12 languages of the
/// Store's listings (Partner Center's ja-jp, en-us, zh-cn, zh-tw, ko-kr, es-es, pt-br, fr-fr, de-de, id-id, th-th,
/// vi-vn), each with its own folder and file names
/// and in Windows' own font for it (<see cref="UiFonts"/>). Written to "&lt;folder&gt;\&lt;locale&gt;\Screenshot-&lt;name&gt;[-dark].png":
/// each locale's folder is dragged as it is onto its listing. Plain pictures of the app: no marks, no words added. Only
/// when <c>CRYPTDRIVE_STORE_SCREENSHOTS</c> names the folder to write to (Pack-StoreMsix.ps1 sets it); otherwise nothing
/// is drawn. As the other window tests: a settings file and a vault of the test's own, a pretended Google account.
/// </summary>
[Collection(LanguageCollection.Name)]
[LegacyArchiveVerification(TestAntiPattern.AP2_MediaGeneratorInTests, replacedBy: "UiVisualParityFormalTests", reason: "Store PNG asset generator gated by env var")]
public sealed class StoreScreenshots : IDisposable
{
    private const string FolderVariable = "CRYPTDRIVE_STORE_SCREENSHOTS";
    private const double Scale = 1.3;
    private readonly string _root = Path.Combine(TestIsolation.Root, "screenshots", Guid.NewGuid().ToString("N"));

    /// <summary>The pictures of each language and look, in the listing's order.</summary>
    internal static readonly string[] Names = ["0-explorer", "1-vaults", "2-vault", "3-general", "4-transfer", "5-activity"];

    /// <summary>
    /// A listing's language: CryptDrive's language code, Partner Center's locale (the folder's name), and the names of the
    /// folders and files the pictures show, as someone of that language would name them (no Japanese in the others).
    /// </summary>
    internal sealed record Listing(string Language, string Locale, Samples Names)
    {
        /// <summary>The region a Windows of this language has: its dates and numbers ("12/3/2026 9:05 AM", "1.211 KB").</summary>
        public string Culture => UiFonts.Tag(Language);
    }

    /// <summary>
    /// The type names (File Explorer's "種類" column) a Windows of each language shows for the pictures' folders and
    /// files: Windows gives this PC's own, which in a Japanese Windows put Japanese into every language's pictures.
    /// </summary>
    internal static string? TypeName(string language, string name, bool isDirectory)
    {
        var kind = isDirectory ? "folder" : Path.GetExtension(name).ToLowerInvariant();
        return (language, kind) switch
        {
            ("ja", "folder") => "ファイル フォルダー", ("ja", ".txt") => "テキスト ドキュメント", ("ja", ".zip") => "圧縮 (zip 形式) フォルダー", ("ja", ".jpg") => "JPG ファイル", ("ja", ".mp4") => "MP4 ファイル",
            ("en", "folder") => "File folder", ("en", ".txt") => "Text Document", ("en", ".zip") => "Compressed (zipped) Folder", ("en", ".jpg") => "JPG File", ("en", ".mp4") => "MP4 File",
            ("zh-Hans", "folder") => "文件夹", ("zh-Hans", ".txt") => "文本文档", ("zh-Hans", ".zip") => "压缩(zipped)文件夹", ("zh-Hans", ".jpg") => "JPG 文件", ("zh-Hans", ".mp4") => "MP4 文件",
            ("zh-Hant", "folder") => "檔案資料夾", ("zh-Hant", ".txt") => "文字文件", ("zh-Hant", ".zip") => "壓縮的 (zipped) 資料夾", ("zh-Hant", ".jpg") => "JPG 檔案", ("zh-Hant", ".mp4") => "MP4 檔案",
            ("ko", "folder") => "파일 폴더", ("ko", ".txt") => "텍스트 문서", ("ko", ".zip") => "압축(ZIP) 폴더", ("ko", ".jpg") => "JPG 파일", ("ko", ".mp4") => "MP4 파일",
            ("es", "folder") => "Carpeta de archivos", ("es", ".txt") => "Documento de texto", ("es", ".zip") => "Carpeta comprimida (en zip)", ("es", ".jpg") => "Archivo JPG", ("es", ".mp4") => "Archivo MP4",
            ("pt-BR", "folder") => "Pasta de arquivos", ("pt-BR", ".txt") => "Documento de Texto", ("pt-BR", ".zip") => "Pasta compactada (zipada)", ("pt-BR", ".jpg") => "Arquivo JPG", ("pt-BR", ".mp4") => "Arquivo MP4",
            ("fr", "folder") => "Dossier de fichiers", ("fr", ".txt") => "Document texte", ("fr", ".zip") => "Dossier compressé (zippé)", ("fr", ".jpg") => "Fichier JPG", ("fr", ".mp4") => "Fichier MP4",
            ("de", "folder") => "Dateiordner", ("de", ".txt") => "Textdokument", ("de", ".zip") => "ZIP-komprimierter Ordner", ("de", ".jpg") => "JPG-Datei", ("de", ".mp4") => "MP4-Datei",
            ("id", "folder") => "Folder file", ("id", ".txt") => "Dokumen Teks", ("id", ".zip") => "Folder Terkompresi (zip)", ("id", ".jpg") => "File JPG", ("id", ".mp4") => "File MP4",
            ("th", "folder") => "โฟลเดอร์ไฟล์", ("th", ".txt") => "เอกสารข้อความ", ("th", ".zip") => "โฟลเดอร์บีบอัด (zip)", ("th", ".jpg") => "ไฟล์ JPG", ("th", ".mp4") => "ไฟล์ MP4",
            ("vi", "folder") => "Thư mục tệp", ("vi", ".txt") => "Tài liệu Văn bản", ("vi", ".zip") => "Thư mục nén (zip)", ("vi", ".jpg") => "Tệp JPG", ("vi", ".mp4") => "Tệp MP4",
            _ => null
        };
    }

    /// <summary>
    /// The names in one language: the vault's three folders and four files (the zip is the one selected), the PC's
    /// folder a transfer comes from, and what the activity panel lists.
    /// </summary>
    internal sealed record Samples(
        string Work, string Photos, string Taxes,
        string Budget, string Contract, string TripVideo, string Passport,
        string TripPhotos, string Beach, string FamilyPhoto, string Notes, string NotesFinal, string Receipt, string OldDraft);

    internal static readonly Listing[] Listings =
    [
        new("ja", "ja-jp", new("仕事", "写真", "確定申告 2026", "家計簿 2026.txt", "契約書.zip", "旅行の動画.mp4", "パスポート.jpg",
            "旅行の写真", "海.jpg", "家族写真.png", "メモ.txt", "メモ_最終版.txt", "領収書.png", "古い下書き.txt")),
        new("en", "en-us", new("Work", "Photos", "Taxes 2026", "Budget 2026.txt", "Contract.zip", "Trip video.mp4", "Passport.jpg",
            "Trip photos", "Beach.jpg", "Family photo.png", "Notes.txt", "Notes final.txt", "Receipt.png", "Old draft.txt")),
        new("zh-Hans", "zh-cn", new("工作", "照片", "2026 年报税", "2026 家庭账本.txt", "合同.zip", "旅行视频.mp4", "护照.jpg",
            "旅行照片", "海边.jpg", "全家福.png", "笔记.txt", "笔记_最终版.txt", "收据.png", "旧草稿.txt")),
        new("zh-Hant", "zh-tw", new("工作", "相片", "2026 報稅", "2026 家庭帳本.txt", "合約.zip", "旅行影片.mp4", "護照.jpg",
            "旅行相片", "海邊.jpg", "全家福.png", "筆記.txt", "筆記_最終版.txt", "收據.png", "舊草稿.txt")),
        new("ko", "ko-kr", new("업무", "사진", "연말정산 2026", "가계부 2026.txt", "계약서.zip", "여행 동영상.mp4", "여권.jpg",
            "여행 사진", "바다.jpg", "가족 사진.png", "메모.txt", "메모_최종.txt", "영수증.png", "이전 초안.txt")),
        new("es", "es-es", new("Trabajo", "Fotos", "Impuestos 2026", "Presupuesto 2026.txt", "Contrato.zip", "Video del viaje.mp4", "Pasaporte.jpg",
            "Fotos del viaje", "Playa.jpg", "Foto familiar.png", "Notas.txt", "Notas final.txt", "Recibo.png", "Borrador antiguo.txt")),
        new("pt-BR", "pt-br", new("Trabalho", "Fotos", "Imposto de Renda 2026", "Orçamento 2026.txt", "Contrato.zip", "Vídeo da viagem.mp4", "Passaporte.jpg",
            "Fotos da viagem", "Praia.jpg", "Foto em família.png", "Notas.txt", "Notas final.txt", "Recibo.png", "Rascunho antigo.txt")),
        new("fr", "fr-fr", new("Travail", "Photos", "Impôts 2026", "Budget 2026.txt", "Contrat.zip", "Vidéo de voyage.mp4", "Passeport.jpg",
            "Photos de voyage", "Plage.jpg", "Photo de famille.png", "Notes.txt", "Notes final.txt", "Reçu.png", "Ancien brouillon.txt")),
        new("de", "de-de", new("Arbeit", "Fotos", "Steuererklärung 2026", "Haushaltsbuch 2026.txt", "Vertrag.zip", "Reisevideo.mp4", "Reisepass.jpg",
            "Reisefotos", "Strand.jpg", "Familienfoto.png", "Notizen.txt", "Notizen final.txt", "Quittung.png", "Alter Entwurf.txt")),
        new("id", "id-id", new("Pekerjaan", "Foto", "Pajak 2026", "Anggaran 2026.txt", "Kontrak.zip", "Video perjalanan.mp4", "Paspor.jpg",
            "Foto perjalanan", "Pantai.jpg", "Foto keluarga.png", "Catatan.txt", "Catatan akhir.txt", "Kwitansi.png", "Draf lama.txt")),
        new("th", "th-th", new("งาน", "รูปภาพ", "ภาษี 2026", "งบประมาณ 2026.txt", "สัญญา.zip", "วิดีโอท่องเที่ยว.mp4", "หนังสือเดินทาง.jpg",
            "รูปท่องเที่ยว", "ทะเล.jpg", "รูปครอบครัว.png", "บันทึก.txt", "บันทึก_ฉบับสมบูรณ์.txt", "ใบเสร็จ.png", "ร่างเก่า.txt")),
        new("vi", "vi-vn", new("Công việc", "Ảnh", "Thuế 2026", "Ngân sách 2026.txt", "Hợp đồng.zip", "Video du lịch.mp4", "Hộ chiếu.jpg",
            "Ảnh du lịch", "Bãi biển.jpg", "Ảnh gia đình.png", "Ghi chú.txt", "Ghi chú cuối.txt", "Hóa đơn.png", "Bản nháp cũ.txt")),
    ];

    /// <summary>The 12 listings are CryptDrive's 12 languages, each with names of its own (two files and one folder at least differ from the Japanese).</summary>
    [Fact]
    public void Each_listing_is_one_of_the_apps_languages_with_names_of_its_own()
    {
        Assert.Equal(Loc.Languages.Where(language => language.Code.Length > 0).Select(language => language.Code).Order(), Listings.Select(listing => listing.Language).Order());
        Assert.Equal(["ja-jp", "en-us", "zh-cn", "zh-tw", "ko-kr", "es-es", "pt-br", "fr-fr", "de-de", "id-id", "th-th", "vi-vn"], Listings.Select(listing => listing.Locale));
        var japanese = Listings[0].Names;
        foreach (var listing in Listings.Skip(1))
        {
            var names = listing.Names;
            // (no Japanese kana in another language's names: a Japanese file name in a German picture is what this prevents)
            Assert.DoesNotContain(Values(names), name => name.Any(letter => letter is >= '\u3040' and <= '\u30FF'));
            Assert.NotEqual(japanese.Contract, names.Contract);
            Assert.NotEqual(japanese.Budget, names.Budget);
            Assert.NotEqual(japanese.Work, names.Work);
        }
        foreach (var listing in Listings)
        {
            Assert.Equal(Values(listing.Names).Count(), Values(listing.Names).Distinct().Count());
            // (every folder and file the explorer shows has its type name in the listing's language)
            var names = listing.Names;
            foreach (var folder in new[] { names.Work, names.Photos, names.Taxes }) Assert.NotNull(TypeName(listing.Language, folder, true));
            foreach (var file in new[] { names.Budget, names.Contract, names.TripVideo, names.Passport }) Assert.NotNull(TypeName(listing.Language, file, false));
            if (listing.Language != "ja") Assert.DoesNotContain(new[] { ".txt", ".zip", ".jpg", ".mp4" }.Select(kind => TypeName(listing.Language, "a" + kind, false)!), type => type.Any(letter => letter is >= '\u3040' and <= '\u30FF'));
        }
    }

    private static IEnumerable<string> Values(Samples names) =>
        typeof(Samples).GetProperties().Where(property => property.PropertyType == typeof(string)).Select(property => (string)property.GetValue(names)!);

    [Fact]
    public void Draws_the_store_listings_screenshots()
    {
        if (Environment.GetEnvironmentVariable(FolderVariable) is not { Length: > 0 } output) return;
        Directory.CreateDirectory(output);
        // (the folder holds this run's screenshots only: none left from an earlier set, in it or in a locale's folder)
        foreach (var old in Directory.EnumerateFiles(output, "Screenshot-*.png", SearchOption.AllDirectories)) File.Delete(old);
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "shot-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive",
            ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive")
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "you@example.com";
        DriveSpace.SetForTesting((2L << 40, 312L << 30));
        Windows.MsixPackage.KindForTesting.Value = Windows.PackageKind.Store;
        Windows.StoreLicense.LicensedForTesting.Value = true;
        // (the Store's package has no experimental features: the pictures show what buyers get)
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        var look = AppTheme.Current;
        try
        {
            OnSta(() =>
            {
                try
                {
                    NativeUnlock.Unlock(vault, key, remember: false);
                    // (the test's folders are under this PC's user profile: the picture shows a user's of no one)
                    CryptDriveWindow.ShownFolderForTesting = shown => shown.Replace(Path.Combine(_root, "explorer"), @"C:\Users\you\CryptDrive");
                    // The vault's Explorer folder as connected (never started: nothing is registered with Windows).
                    Directory.CreateDirectory(vault.SyncFolder);
                    using var provider = new Windows.CloudFilesProvider(vault.SyncFolder, new NativeVaultBackend(new NativeVault(location, key)));
                    foreach (var listing in Listings)
                    {
                        Loc.SetForTesting(listing.Language);
                        // (dates and numbers as that language's Windows writes them; the type names its File Explorer gives)
                        Thread.CurrentThread.CurrentCulture = new System.Globalization.CultureInfo(listing.Culture);
                        Explorer.ShellIcons.TypeNameForTesting = (name, isDirectory) => TypeName(listing.Language, name, isDirectory);
                        var place = Path.Combine(output, listing.Locale);
                        Directory.CreateDirectory(place);
                        FillVault(vault, key, listing.Names);
                        foreach (var dark in new[] { false, true })
                        {
                            // (the look the pages, the frames and the transfer window pick their colours from)
                            AppTheme.Start(dark ? AppTheme.Dark : AppTheme.Light);
                            // (the dark pictures show "ダーク" chosen on the switch of "外観（テーマ）"; the light ones the default, "自動")
                            (AppSettings.Load() with { Theme = dark ? AppTheme.Dark : "" }).Save();
                            var theme = dark ? ThemeMode.Dark : ThemeMode.Light;
                            var suffix = dark ? "-dark" : "";
                            string FileOf(string name) => Path.Combine(place, $"Screenshot-{name}{suffix}.png");
                            const double explorerWidth = Explorer.VaultExplorerWindow.DefaultWidth, explorerHeight = Explorer.VaultExplorerWindow.DefaultHeight;
                            var explorer = DrawExplorer(vault, listing.Names, theme);
                            Save(Compose(explorer, explorerWidth, explorerHeight, dark), FileOf("0-explorer"));
                            Save(Compose(explorer, explorerWidth, explorerHeight, dark, DrawTransferWindow(vault, listing.Names, theme)), FileOf("4-transfer"));
                            var flyout = DrawFlyout(vault, listing.Names, theme, provider);
                            Save(Compose(explorer, explorerWidth, explorerHeight, dark, flyout, cornered: true), FileOf("5-activity"));
                            var pages = new (string Name, CryptDriveWindow.Page Page, string? Vault)[]
                            {
                                ("1-vaults", CryptDriveWindow.Page.Vaults, null),
                                ("2-vault", CryptDriveWindow.Page.Vaults, vault.Id),
                                ("3-general", CryptDriveWindow.Page.General, null),
                            };
                            foreach (var (name, page, vaultId) in pages)
                            {
                                var window = NewWindow(provider, theme);
                                try { Save(Draw(window, page, vaultId, theme, dark), FileOf(name)); }
                                finally { window.AllowClose = true; window.Close(); }
                            }
                        }
                    }
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                    Explorer.ShellIcons.TypeNameForTesting = null;
                    CryptDriveWindow.ShownFolderForTesting = null;
                    NativeUnlock.Forget(vault);
                }
            });
            // (each picture in both looks, in each language's folder: 6 × 2 × 12)
            foreach (var listing in Listings)
                Assert.Equal(Names.SelectMany(name => new[] { $"Screenshot-{name}.png", $"Screenshot-{name}-dark.png" }).Order(),
                    Directory.EnumerateFiles(Path.Combine(output, listing.Locale), "Screenshot-*.png").Select(Path.GetFileName).Order());
            Assert.Equal(Names.Length * 2 * Listings.Length, Directory.EnumerateFiles(output, "Screenshot-*.png", SearchOption.AllDirectories).Count());
        }
        finally
        {
            AppTheme.Start(look);
            Windows.MsixPackage.KindForTesting.Value = null;
            Windows.StoreLicense.LicensedForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
            Google.GoogleAccount.SignedInForTesting.Value = null;
            DriveSpace.SetForTesting(null);
        }
    }

    /// <summary>On a UI thread of its own, as the window tests (72 pictures take longer than their minute).</summary>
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
        Assert.True(thread.Join(TimeSpan.FromMinutes(10)), "the screenshots were not drawn in time");
        failure?.Throw();
    }

    private static CryptDriveWindow NewWindow(Windows.CloudFilesProvider provider, ThemeMode theme)
    {
        var window = new CryptDriveWindow(id => provider, () => new[] { provider }) { ThemeMode = theme };
        UseLanguage(window);
        return window;
    }

    /// <summary>
    /// The language shown and Windows' own font for it, as the app sets them on its windows (<see cref="UiFonts"/>): on
    /// a Japanese Windows, "\" is drawn as "\" (not "¥") in the other languages' pictures, and Chinese and Korean in their
    /// own letterforms.
    /// </summary>
    private static void UseLanguage(Window window) => UiFonts.Apply(window);

    private static void Pump()
    {
        var frame = new System.Windows.Threading.DispatcherFrame();
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, () => frame.Continue = false);
        System.Windows.Threading.Dispatcher.PushFrame(frame);
        Thread.Sleep(20);
    }

    /// <summary>The vault's folders and files in the language shown (made in the vault for the picture; the language before's taken away).</summary>
    private static void FillVault(VaultProfile vault, byte[] key, Samples names)
    {
        using var open = new NativeVault(vault.EncryptedFolder, key);
        foreach (var entry in open.List("")) open.Delete(entry.Path);
        foreach (var folder in new[] { names.Work, names.Photos, names.Taxes }) open.CreateDirectory(folder);
        foreach (var (name, size) in new[] { (names.Budget, 12_800), (names.Contract, 389_000), (names.TripVideo, 8_400_000), (names.Passport, 1_240_000) })
            open.WriteAsync(name, new MemoryStream(new byte[size]), modifiedUtc: DateTime.UtcNow.AddDays(-(Array.IndexOf(new[] { names.Budget, names.Contract, names.TripVideo, names.Passport }, name) * 3 + 2))).GetAwaiter().GetResult();
    }

    /// <summary>
    /// CryptDrive's explorer on the vault, with its folders and files and the zip selected, shown off screen until it lists
    /// them, then drawn as the window is.
    /// </summary>
    private static RenderTargetBitmap DrawExplorer(VaultProfile vault, Samples names, ThemeMode theme)
    {
        var host = new Explorer.ExplorerHost
        {
            Queue = new TransferQueue(System.Windows.Threading.Dispatcher.CurrentDispatcher),
            ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
        };
        var window = new Explorer.VaultExplorerWindow(host, vault.Id) { ThemeMode = theme, ShowActivated = false, ShowInTaskbar = false };
        UseLanguage(window);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        (window.Left, window.Top, window.Width, window.Height) = (-20000, -20000, Explorer.VaultExplorerWindow.DefaultWidth, Explorer.VaultExplorerWindow.DefaultHeight);
        try
        {
            window.Show();
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(20);
            while (window.RowsForTesting.Count < 7 && DateTime.UtcNow < end) Pump();
            Assert.Equal(7, window.RowsForTesting.Count);
            // (one file selected, as the selection is drawn)
            window.ListForTesting.SelectedItem = window.RowsForTesting.FirstOrDefault(row => row.Name == names.Contract);
            Pump();
            return Shot((FrameworkElement)window.Content, Explorer.VaultExplorerWindow.DefaultWidth, Explorer.VaultExplorerWindow.DefaultHeight);
        }
        finally { window.Close(); }
    }

    /// <summary>The transfer window with an upload under way (its speeds of the last 40 seconds), drawn as it is shown.</summary>
    private static (RenderTargetBitmap Image, double Width, double Height) DrawTransferWindow(VaultProfile vault, Samples names, ThemeMode theme)
    {
        var (from, to) = ($@"C:\Users\you\Pictures\{names.TripPhotos}", $@"C:\Users\you\CryptDrive\CryptDrive\{names.Photos}");
        var job = new TransferJob(Loc.F("{0} をアップロード", names.TripPhotos), to, (_, token) => Task.Delay(Timeout.Infinite, token), vault.Id) { Kind = TransferKind.Upload };
        job.State = TransferState.Running;
        job.Progress = new TransferProgress(Path.Combine(from, "IMG_2048.jpg"), 734L << 20, 1210L << 20, 18.4 * (1 << 20), TimeSpan.FromSeconds(26), 41, 96);
        var window = new Windows.TransferStatusWindow { ThemeMode = theme, ShowActivated = false, ShowInTaskbar = false, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual };
        UseLanguage(window);
        try
        {
            window.Add(job, new Windows.TransferPlaces(from, to));
            var section = window.SectionOf(job)!;
            for (var second = 0; second < 40; second++)
                section.History.Sample(TimeSpan.FromSeconds(second + 2), (14 + 5 * Math.Sin(second / 4.0) + second % 7 * 0.4) * (1 << 20));
            window.Refresh();
            window.Show();
            Pump();
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(Windows.TransferStatusWindow.WindowWidth, double.PositiveInfinity));
            var height = Math.Ceiling(root.DesiredSize.Height);
            return (Shot(root, Windows.TransferStatusWindow.WindowWidth, height), Windows.TransferStatusWindow.WindowWidth, height);
        }
        finally
        {
            job.Cancel();
            window.Close();
        }
    }

    /// <summary>
    /// The notification area's panel (340 × 480) after a while of use, in the language shown: a video uploading (its own
    /// icon with the ↑ badge, its bar and ✕), then what finished, newest first, each with its own Windows icon (a photo
    /// sent, one fetched, a save to this PC, a rename, a move, 48 photos in one line, a deletion), and the Google Drive space.
    /// </summary>
    private static (RenderTargetBitmap Image, double Width, double Height) DrawFlyout(VaultProfile vault, Samples names, ThemeMode theme, Windows.CloudFilesProvider provider)
    {
        var window = NewWindow(provider, theme);
        var now = DateTime.Now;
        var log = new ActivityLog { Clock = () => now };
        window.Queue.Activities = log;
        void At(TimeSpan ago, Action add) { now = DateTime.Now - ago; add(); }
        At(TimeSpan.FromHours(2), () => log.AddDeleted(vault.Id, $"{names.Work}/{names.OldDraft}", false));
        At(TimeSpan.FromMinutes(52), () => log.AddItems(vault.Id, ActivityKind.Uploaded, names.Photos, Enumerable.Range(1, 48).Select(index => ($"{names.Photos}/IMG_{2000 + index}.jpg", false)).ToList()));
        At(TimeSpan.FromMinutes(31), () => log.AddItems(vault.Id, ActivityKind.Moved, names.Taxes, [($"{names.Taxes}/{names.Receipt}", false)]));
        At(TimeSpan.FromMinutes(18), () => log.Add(new ActivityRecord(vault.Id, ActivityKind.Renamed, names.NotesFinal, $"{names.Work}/{names.NotesFinal}", false, names.Work, now, OldName: names.Notes)));
        At(TimeSpan.FromMinutes(9), () => log.AddItems(vault.Id, ActivityKind.SavedToPc, @"C:\Users\you\Downloads", [($@"C:\Users\you\Downloads\{names.Budget}", false)], onPc: true));
        At(TimeSpan.FromMinutes(4), () => log.AddDownloaded(vault.Id, $"{names.Photos}/{names.FamilyPhoto}"));
        At(TimeSpan.FromSeconds(20), () => log.AddItems(vault.Id, ActivityKind.Uploaded, names.Photos, [($"{names.Photos}/{names.Beach}", false)]));
        now = DateTime.Now;
        var started = new TaskCompletionSource();
        var running = new TransferJob(Loc.F("{0} をアップロード", names.TripVideo), names.Photos, async (job, token) =>
        {
            window.Queue.Report(job, new TransferProgress(names.TripVideo, 734L << 20, 1210L << 20, 18.4 * (1 << 20), TimeSpan.FromSeconds(26), 0, 1), "");
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, token);
        }, vault.Id) { Kind = TransferKind.Upload, IconName = names.TripVideo, IconIsDirectory = false };
        var flyout = new Windows.TrayFlyoutWindow(window, new Windows.TrayFlyoutActions(() => { }, _ => { }, () => { }, () => { }, (_, _, _) => { }, (_, _) => { })) { ThemeMode = theme };
        UseLanguage(flyout);
        try
        {
            window.Queue.Enqueue(running);
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            while (!started.Task.IsCompleted && DateTime.UtcNow < end) Pump();
            Pump();
            // (the window works out what is moving once a second: done here now, so the line under "CryptDrive" matches the bar)
            typeof(CryptDriveWindow).GetMethod("UpdateActivity", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(window, null);
            Pump();
            typeof(Windows.TrayFlyoutWindow).GetMethod("RefreshAll", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(flyout, null);
            Pump();
            const double width = Windows.TrayFlyoutWindow.FlyoutWidth, height = Windows.TrayFlyoutWindow.FlyoutHeight;
            return (Shot((FrameworkElement)flyout.Content, width, height), width, height);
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

    /// <summary>
    /// The window at its first size; with <paramref name="vaultId"/>, that vault's settings window open over it (as "設定"
    /// opens it).
    /// </summary>
    private static BitmapSource Draw(CryptDriveWindow window, CryptDriveWindow.Page page, string? vaultId, ThemeMode theme, bool dark)
    {
        const double width = CryptDriveWindow.DefaultWidth, height = CryptDriveWindow.DefaultHeight;
        window.BuildPageForTesting(page, width);
        var shot = Shot((FrameworkElement)window.Content, width, height);
        if (vaultId is null) return Compose(shot, width, height, dark);
        var dialog = window.BuildVaultSettingsWindow(vaultId)!;
        try
        {
            dialog.ThemeMode = theme;
            UseLanguage(dialog);
            var content = (FrameworkElement)dialog.Content;
            // (the app's accent style for "閉じる", as the app's resources give it: the test has no Application)
            foreach (var button in LogicalDescendants(content).OfType<System.Windows.Controls.Button>().Where(button => button.IsDefault))
                button.Style = (Style)window.FindResource("AccentButtonStyle");
            content.Measure(new Size(dialog.Width, double.PositiveInfinity));
            var dialogHeight = Math.Ceiling(content.DesiredSize.Height);
            return Compose(shot, width, height, dark, (Shot(content, dialog.Width, dialogHeight), dialog.Width, dialogHeight));
        }
        finally { window.CloseVaultSettingsForTesting(); }
    }

    private static IEnumerable<DependencyObject> LogicalDescendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var inner in LogicalDescendants(child)) yield return inner;
        }
    }

    private static RenderTargetBitmap Shot(FrameworkElement root, double width, double height)
    {
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        var shot = new RenderTargetBitmap((int)Math.Ceiling(width * Scale), (int)Math.Ceiling(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        shot.Render(root);
        return shot;
    }

    /// <summary>The window's solid background (ModernChrome's: #202020 dark, #F3F3F3 light) under its own layers.</summary>
    private static SolidColorBrush WindowBack(bool dark) => new(dark ? Color.FromRgb(0x20, 0x20, 0x20) : Color.FromRgb(0xF3, 0xF3, 0xF3));

    /// <summary>
    /// The window drawn at <see cref="Scale"/> in the middle of a 1920 × 1080 image, on a quiet background (dark for the
    /// dark look), with a soft shadow and Windows 11's corners; a small window (a dialog, the transfer window) over it in
    /// its middle, at its real size. With <paramref name="cornered"/> (the notification area's panel), the window stands a
    /// little to the left and the panel at the image's bottom right, where it opens above the notification area. Each
    /// window draws its own title strip (no OS title bar is added).
    /// </summary>
    private static BitmapSource Compose(BitmapSource shot, double width, double height, bool dark, (RenderTargetBitmap Image, double Width, double Height)? over = null, bool cornered = false)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            var background = dark
                ? new LinearGradientBrush(Color.FromRgb(0x1C, 0x22, 0x3A), Color.FromRgb(0x0B, 0x0E, 0x1A), new Point(0, 0), new Point(1, 1))
                : new LinearGradientBrush(Color.FromRgb(0xEE, 0xF2, 0xFF), Color.FromRgb(0xC7, 0xD2, 0xFE), new Point(0, 0), new Point(1, 1));
            dc.DrawRectangle(background, null, new Rect(0, 0, 1920, 1080));
            var frame = new Rect((1920 - width * Scale) / 2 - (cornered ? 150 : 0), (1080 - height * Scale) / 2, width * Scale, height * Scale);
            DrawWindow(dc, frame, shot, dark, 12, 5);
            if (over is { } small)
            {
                var size = new Size(small.Width * Scale, small.Height * Scale);
                var place = cornered
                    ? new Rect(new Point(1920 - size.Width - 40, 1080 - size.Height - 40), size)
                    : new Rect(new Point(frame.X + (frame.Width - size.Width) / 2, frame.Y + (frame.Height - size.Height) / 2), size);
                DrawWindow(dc, place, small.Image, dark, 14, 7);
            }
        }
        var image = new RenderTargetBitmap(1920, 1080, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        return image;
    }

    /// <summary>A window's picture with its shadow (<paramref name="rings"/> soft rings), its corners and its thin edge.</summary>
    private static void DrawWindow(DrawingContext dc, Rect frame, BitmapSource shot, bool dark, int rings, byte shade)
    {
        for (var ring = 1; ring <= rings; ring++)
        {
            var spread = ring * 2.5;
            var shadow = dark ? Color.FromArgb((byte)(shade * 2), 0, 0, 0) : Color.FromArgb(shade, 0x1E, 0x1B, 0x4B);
            dc.DrawRoundedRectangle(new SolidColorBrush(shadow), null, new Rect(frame.X - spread, frame.Y - spread + 10, frame.Width + 2 * spread, frame.Height + 2 * spread), 10 + spread, 10 + spread);
        }
        var corners = new RectangleGeometry(frame, 10, 10);
        dc.PushClip(corners);
        dc.DrawRectangle(WindowBack(dark), null, frame);
        dc.DrawImage(shot, frame);
        dc.Pop();
        var edge = dark ? Color.FromArgb(0x50, 0x80, 0x80, 0x80) : Color.FromArgb(0x30, 0, 0, 0);
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(edge), 1), corners);
    }

    private static void Save(BitmapSource image, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
