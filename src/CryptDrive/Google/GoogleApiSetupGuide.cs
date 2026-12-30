using System.Diagnostics;
using System.Text.Json;

namespace CryptDrive.Google;

/// <summary>
/// docs\google-api-setup-guide.md, which tells how to make one's own Google API client (a desktop app's OAuth client):
/// shipped next to CryptDrive.exe, and on GitHub for a copy built from source. The prompt for an AI
/// assistant in it is also here, for the window's "プロンプトをコピー" button (a test keeps the two the same).
/// </summary>
public static class GoogleApiSetupGuide
{
    public const string FileName = "google-api-setup-guide.md";
    public const string HtmlFileName = "google-api-setup-guide.html";
    public const string PromptsFileName = "ai-prompts.json";

    /// <summary>Live web guide hosted on GitHub Pages of the public repository (main branch /docs folder), updatable anytime without shipping a new app version.</summary>
    public const string OnlineUrl = "https://hinatamaxxx.github.io/CryptDrive/" + HtmlFileName;

    /// <summary>Live plain-text Muse setup prompts JSON hosted on GitHub Pages, updatable anytime without rebuilding MSIX.</summary>
    public const string PromptsOnlineUrl = "https://hinatamaxxx.github.io/CryptDrive/" + PromptsFileName;

    /// <summary>Required top-level "schema" value in <see cref="PromptsOnlineUrl"/> so captive portals or unrelated JSON are rejected.</summary>
    public const string PromptsSchemaMarker = "cryptdrive-ai-prompts-1";

    internal const int MaxPromptsBytes = 256 * 1024;
    internal const int MaxSinglePromptChars = 32 * 1024;

    /// <summary>Chrome Web Store URL for the free Muse browser extension used in Mode A automated setup.</summary>
    public const string MuseStoreUrl = "https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd";

    private static readonly HttpClient ProbeHttp = new() { Timeout = TimeSpan.FromMilliseconds(1500) };
    private static readonly HttpClient PromptHttp = new() { Timeout = TimeSpan.FromSeconds(2) };

    /// <summary>The shipped Markdown guide (docs\ next to CryptDrive.exe).</summary>
    public static string LocalPath => Path.Combine(AppContext.BaseDirectory, "docs", FileName);

    /// <summary>The shipped fallback HTML guide (docs\ next to CryptDrive.exe, used before GitHub Pages is live or when offline).</summary>
    public static string LocalHtmlPath => Path.Combine(AppContext.BaseDirectory, "docs", HtmlFileName);

    /// <summary>Live web setup guide URL with the user's current UI language query parameter.</summary>
    internal static string LocalizedOnlineUrl => OnlineUrl + "?lang=" + Uri.EscapeDataString(Loc.EffectiveLanguage);

    /// <summary>
    /// Opens the live web setup guide (<see cref="OnlineUrl"/> with ?lang=&lt;language&gt;) so Google Cloud UI changes can be updated on
    /// the web without rebuilding CryptDrive; falls back to the local HTML copy only if the web page is not live yet (404) or unreachable.
    /// The check (up to 1.5 s) runs on the thread pool, so the window never freezes while it waits; the page is opened back on
    /// the caller's (UI) thread, where the caller's try/catch around the await sees a failure to open it.
    /// </summary>
    public static async Task OpenAsync()
    {
        var webTarget = LocalizedOnlineUrl;
        if (await IsWebGuideLiveAsync())
        {
            Process.Start(new ProcessStartInfo(webTarget) { UseShellExecute = true });
            return;
        }
        // Offline: the shipped copy (or a source build's repository copy), else the web URL; never another folder's docs\.
        var html = ResolveLocalHtml(AppContext.BaseDirectory);
        Process.Start(new ProcessStartInfo(html ?? webTarget) { UseShellExecute = true });
    }

    /// <summary>
    /// The local HTML guide to open when the web guide is not reachable, or null for the web URL. Only two places are trusted:
    /// docs\ next to CryptDrive.exe (<see cref="LocalHtmlPath"/>, shipped by the pack scripts), and the docs\ of the repository
    /// a source build runs from: the nearest ancestor folder that holds CryptDrive.slnx itself. Any other ancestor's docs\
    /// (C:\docs can be made by any user of this PC) is never opened.
    /// </summary>
    internal static string? ResolveLocalHtml(string baseDirectory)
    {
        var shipped = Path.Combine(baseDirectory, "docs", HtmlFileName);
        if (File.Exists(shipped)) return shipped;
        for (var folder = new DirectoryInfo(baseDirectory); folder is not null; folder = folder.Parent)
        {
            if (!File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) continue;
            var repository = Path.Combine(folder.FullName, "docs", HtmlFileName);
            return File.Exists(repository) ? repository : null;
        }
        return null;
    }

    private static async Task<bool> IsWebGuideLiveAsync()
    {
        try
        {
            // Task.Run: even SendAsync's synchronous start (proxy discovery, DNS) stays off the UI thread.
            return await Task.Run(async () =>
            {
                using var request = new HttpRequestMessage(HttpMethod.Head, OnlineUrl);
                using var response = await ProbeHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
                return response.IsSuccessStatusCode;
            });
        }
        catch (Exception) { return false; }
    }

    /// <summary>First 3 lines of <see cref="Prompt"/> so the user can see what will be copied before clicking Copy.</summary>
    public static string PromptPreview
    {
        get
        {
            var lines = Prompt.Replace("\r\n", "\n").Split('\n', StringSplitOptions.RemoveEmptyEntries);
            return string.Join("\n", lines.Take(3)) + "\n…";
        }
    }

    /// <summary>
    /// The prompt the window copies, localized for the current UI language (<see cref="PromptFor"/>).
    /// </summary>
    public static string Prompt => PromptFor(Loc.EffectiveLanguage);

    /// <summary>Normalizes <paramref name="language"/> to one of the 12 prompt language keys.</summary>
    public static string PromptLanguageKey(string? language) => language switch
    {
        "ja" => "ja",
        "de" => "de",
        "ko" => "ko",
        "zh-Hans" => "zh-Hans",
        "zh-Hant" => "zh-Hant",
        "es" => "es",
        "pt-BR" => "pt-BR",
        "fr" => "fr",
        "id" => "id",
        "th" => "th",
        "vi" => "vi",
        _ => "en",
    };

    /// <summary>Returns the Muse / browser-AI setup prompt localized for <paramref name="language"/>.</summary>
    public static string PromptFor(string? language) => PromptLanguageKey(language) switch
    {
        "ja" => AiPrompt,
        "de" => AiPromptGerman,
        "ko" => AiPromptKorean,
        "zh-Hans" => AiPromptSimplifiedChinese,
        "zh-Hant" => AiPromptTraditionalChinese,
        "es" => AiPromptSpanish,
        "pt-BR" => AiPromptPortuguese,
        "fr" => AiPromptFrench,
        "id" => AiPromptIndonesian,
        "th" => AiPromptThai,
        "vi" => AiPromptVietnamese,
        _ => AiPromptEnglish,
    };

    /// <summary>
    /// Fetches the latest plain-text Muse setup prompt for <paramref name="language"/> from GitHub Pages
    /// (<see cref="PromptsOnlineUrl"/>), falling back silently to the built-in localized <see cref="PromptFor"/>
    /// on any network error, timeout, invalid schema, missing language key, or oversized response.
    /// </summary>
    public static async Task<string> FetchLatestPromptAsync(string? language = null, HttpClient? httpClient = null, CancellationToken cancellationToken = default)
    {
        var key = PromptLanguageKey(language ?? Loc.EffectiveLanguage);
        var fallback = PromptFor(key);
        var client = httpClient ?? PromptHttp;
        try
        {
            // Task.Run: keep synchronous proxy discovery / DNS off the WPF UI thread.
            return await Task.Run(async () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(2));
                var ct = timeout.Token;

                using var request = new HttpRequestMessage(HttpMethod.Get, PromptsOnlineUrl);
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode || response.Content.Headers.ContentLength > MaxPromptsBytes)
                    return fallback;

                await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                using var ms = new MemoryStream();
                var buffer = new byte[8192];
                var total = 0;
                while (true)
                {
                    var maxRead = Math.Min(buffer.Length, MaxPromptsBytes + 1 - total);
                    var read = await stream.ReadAsync(buffer.AsMemory(0, maxRead), ct).ConfigureAwait(false);
                    if (read == 0) break;
                    total += read;
                    if (total > MaxPromptsBytes) return fallback;
                    ms.Write(buffer, 0, read);
                }
                if (total == 0) return fallback;

                using var doc = JsonDocument.Parse(ms.ToArray());
                if (doc.RootElement.ValueKind != JsonValueKind.Object) return fallback;
                if (!doc.RootElement.TryGetProperty("schema", out var schemaEl)
                    || schemaEl.ValueKind != JsonValueKind.String
                    || !string.Equals(schemaEl.GetString(), PromptsSchemaMarker, StringComparison.Ordinal))
                    return fallback;
                if (!doc.RootElement.TryGetProperty("prompts", out var promptsEl) || promptsEl.ValueKind != JsonValueKind.Object)
                    return fallback;
                if (!promptsEl.TryGetProperty(key, out var langEl) || langEl.ValueKind != JsonValueKind.String)
                    return fallback;

                var text = langEl.GetString();
                if (string.IsNullOrWhiteSpace(text) || text.Length > MaxSinglePromptChars || text.Contains('\0'))
                    return fallback;
                return text;
            }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception) { return fallback; }
    }

    /// <summary>The guide's Muse / browser-AI end-to-end setup prompt, word for word.</summary>
    public const string AiPrompt = """
        Google Cloud で、CryptDrive（Google ドライブ上の暗号化保管庫を使う Windows アプリ）用の Google Drive API（デスクトップ用 OAuth クライアント）を最初から最後まで自動でセットアップし、JSON キーをダウンロードしてください。

        開始時のアカウント確認:
        まずブラウザーで Google Cloud コンソール（https://console.cloud.google.com/）を開いてログイン状態を確認してください。
        - Google にログインしていない場合は、Google Drive API を登録したい Google アカウントでログインするよう私に案内して待機してください。
        - ログイン済みの場合は、画面右上のアイコン等から現在ログイン中の Google アカウント（複数 Google アカウント同時ログイン時は意図しない authuser に切り替わっていないかも確認）を示し、「現在ログイン中のこの Google アカウント（<メールアドレス>）で CryptDrive 用の Google Drive API を設定してよいですか？」と私に確認を取り、私が了承してから作業を開始してください。
        - 会社・学校の Google Workspace 組織アカウントで「外部（External）」が選べない、またはプロジェクト作成が組織ポリシーで制限されている場合は、無理に進めず制限の旨を伝えて個人 @gmail.com アカウントの利用または組織管理者への確認を案内して停止してください。

        CryptDrive の参照情報（Web にアクセスできる場合は最新のセットアップ手順ページ https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html を先に確認して画面名の変更があれば最新手順を優先し、ページを取得できない場合はこの指示文に書かれた以下の手順だけで進めてください）:
        - 公式リポジトリ: https://github.com/hinatamaxxx/CryptDrive
        - AI 向け導入仕様書（AGENTS.md）: https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - セットアップ手順ページ: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - 仕様: CryptDrive は外部ソフトを介さず、Google Drive API と直接通信します。作成するのはデスクトップ アプリ用の OAuth クライアント（対象＝外部・本番環境、審査不要・課金不要、スコープ＝ https://www.googleapis.com/auth/drive のみ）です。今回の作業は Google Cloud 上の OAuth クライアント作成と JSON のダウンロードまでで、CryptDrive 本体のインストールは行いません。

        既存プロジェクト・既存キーがある場合の判断と影響の説明（重要）:
        - すでに「CryptDrive - PlainDrive」「CryptDrive」（cryptdrive-*）または姉妹アプリ「PlainDrive」（plaindrive-*）プロジェクトが存在する場合: いきなり新規プロジェクトを作る前に、プロジェクト選択一覧に既存の CryptDrive - PlainDrive、CryptDrive（cryptdrive-*）、または PlainDrive（plaindrive-*）プロジェクトがないか確認してください。すでに存在していた場合は勝手に新規作成も削除もせず、必ず私に次のように確認してください。
          「すでに『<プロジェクト名>』（ID: <プロジェクトID>）が見つかりました。2 台目の PC 設定・JSON キー紛失時の再発行・途中再開のいずれでも、この既存プロジェクトをそのまま再利用するのがおすすめです（プロジェクト作成上限も消費しません）。① この既存プロジェクトを使って設定確認・キー発行を進めるか、② 新しく別プロジェクトを作るか、どちらにしますか？」
          既存プロジェクトを使う場合は、下の状態 2〜7（Google Drive API 有効化・ブランディング・本番環境への公開漏れ〔テスト中のまま放置〕・スコープ https://www.googleapis.com/auth/drive）を順番に点検し、不足や未公開があれば自動で補完してください（必要に応じてブランディングのアプリ名を「CryptDrive / PlainDrive」へ更新することも提案してください）。
        - すでに OAuth クライアント（API 接続キー）がある場合／JSON キーを紛失した場合／削除した場合の影響: プロジェクト内にすでに「デスクトップ アプリ」の OAuth クライアント（CryptDrive 等）が存在する場合、勝手に削除せず、以下の事実と影響を私にわかりやすく説明したうえで方法 A・B のどちらにするか確認してください。
          - JSON キー紛失・再ダウンロード不可の仕様: Google Cloud の仕様上、作成直後のダイアログを閉じた後は同じ JSON（既存のクライアント シークレット）を再ダウンロードできません（1 台目の PC の CryptDrive に登録済みなら PC 内に設定が残っていますが、新しい PC 用や再登録用に新しい JSON が必要な場合は再発行が必要です）。
          - キー（OAuth クライアント）を削除した場合の影響: Google ドライブ上の暗号化保管庫のデータ（.c9r ファイル）やパスワード・回復キーは一切消えません（OAuth キーはあくまでアプリが Google ドライブへ接続するための通行証です）。ただし、既存の OAuth クライアントを削除すると、その古いキーを使ってすでにログインしている他の PC（1 台目の PC など）の接続・トークン更新が無効になり、その PC でも新しい JSON キーの再登録と再ログインが必要になります。
          - 選べる 2 つの方法（私に選ばせてください）:
            - 方法 A（既存クライアントを残したまま新規追加・おすすめ）: 既存のクライアントは削除せずそのまま残し、新しく「デスクトップ アプリ」クライアント（例: CryptDrive-2 等）を追加作成して新しい JSON をダウンロードする（他の PC のログインを切らさずに新しい JSON を入手できます）。
            - 方法 B（古いクライアントを削除して新規発行）: 紛失したキーの悪用防止や整理のために古いキーを無効化したい場合のみ、既存クライアントを削除してから新しく「デスクトップ アプリ」クライアントを作成して JSON をダウンロードする（他の PC がある場合は再登録が必要になる点を了承のうえ実行）。
          - ※ 既存クライアントの種類が誤って「ウェブ アプリケーション」等になっていた場合は CryptDrive では動かない（redirect_uri_mismatch になる）ため、種類「デスクトップ アプリ」のクライアントを新規作成してください。

        最初から最後まで自動で整える状態:
        1. プロジェクト: 既存の CryptDrive - PlainDrive、CryptDrive（cryptdrive-*）、または PlainDrive（plaindrive-*）プロジェクトがない場合（または私が新規作成を選んだ場合）に新しいプロジェクトを作成（名前: CryptDrive - PlainDrive、ID の案: cryptdrive-plaindrive-<好きな英数字>）。親リソースは「組織なし」のままとし、$300 無料トライアルの開始ボタンは絶対に押さないでください。
        2. API: 「API とサービス」→「ライブラリ」で Google Drive API を有効にする（既存プロジェクトで「管理」表示なら有効化済み）。
        3. 「Google Auth Platform」のブランディング: アプリ名に「CryptDrive / PlainDrive」（姉妹アプリ PlainDrive とも同じ JSON キーを自然なログイン画面表示で共用できる推奨名）を入力し、「ユーザー サポート メール」と「デベロッパーの連絡先情報」には、Google Cloud コンソールのプルダウンや画面に表示されている現在ログイン中の Google アカウントのメールアドレスを選択・入力する。ホームページに https://hinatamaxxx.github.io/CryptDrive/ 、プライバシー ポリシー リンクに https://hinatamaxxx.github.io/CryptDrive/privacy.html 、承認済みドメインに hinatamaxxx.github.io を入れて保存する（未入力だと「アプリを公開」が押せません）。
        4. 対象（Audience）: ユーザーの種類は「外部」。作成後、公開ステータスで「アプリを公開」→「確認」を押して「本番環境」にする（テスト中のままだと 7 日でログインが切れ、未登録ユーザーは 403 エラーになります。既存プロジェクトでテスト中のままだった場合も必ず本番環境へ切り替える）。審査申請は行わない。
        5. データ アクセス（スコープ）: https://www.googleapis.com/auth/drive のみを追加して保存する。ほかのスコープは追加しない。
        6. クライアント: 種類「デスクトップ アプリ」、名前「CryptDrive - PlainDrive」（または「CryptDrive / PlainDrive」。既存クライアントを残して追加する場合は「CryptDrive-2」等）。「このクライアントを AI 搭載エージェントに使用する」にはチェックを入れない。作成直後のダイアログを閉じるとシークレットがマスクされて再取得できなくなるため、必ず閉じる前に「JSON をダウンロード」を押し、Downloads フォルダーへの保存完了を確認してから閉じる。
        7. 請求先アカウント（支払い方法・クレジットカード）は登録しない。割り当ての引き上げも申請しない。

        想定トラブル・例外時の動き方:
        - 新旧コンソール画面の両対応: 左メニューが新しい「Google Auth Platform（概要 / ブランディング / 対象 / データアクセス / クライアント）」でも、従来の「API とサービス → OAuth 同意画面 / 認証情報」でも、同じ最終状態（1〜7）に整えてください。
        - 「未構成」の初期ウィザード: OAuth 同意画面／Google Auth Platform が未開始の場合は、「開始（Get started）」からアプリ名・サポートメール・対象（外部）・連絡先メールを入力して進めてください。
        - プロジェクト作成数の上限（Quota）到達時: 新規作成時にプロジェクト作成数の上限に達していた場合は、不要な既存プロジェクトを再利用するか整理するか私に相談してください（他アプリや使用中のプロジェクトは絶対に削除しないでください）。
        - 課金・審査の誤操作厳禁: $300 無料トライアル開始ボタン、請求先アカウント（クレジットカード）登録、「本番環境」切替後に表示される「審査（確認）のために送信（Prepare for verification）」ボタンは絶対に押さないでください（個人利用は審査不要・課金不要）。

        進め方の約束:
        - 上の 1〜7 の画面操作は、あなたが最初から最後まで自動で進めてください。
        - 私に確認や操作を求めるのは、最初の Google アカウント確認、既存プロジェクト／既存 OAuth クライアントが見つかったときの方針確認（再利用／追加発行か削除再発行か）、Google アカウントへのログイン（パスワード・2 段階認証）、Google Cloud 初回の利用規約同意、Workspace 制限・プロジェクト作成上限到達時、またはブラウザーがダウンロード確認で止まった場合だけにしてください。
        - 「テスト中」のまま作業を終えないでください。審査（検証）申請も送信しないでください。
        - クライアント ID とクライアント シークレットの値はチャットやログに一切書かないでください。
        - 画面の名称や場所が変わっていたら推測せず、Google 公式ドキュメント（https://developers.google.com/workspace/guides/create-credentials）で確認してから進めてください。
        - 完了したら、上の 1〜7 がすべて整っていること（既存プロジェクト再利用・追加発行／削除再発行のどれを行ったかも含む）と、JSON ファイルのダウンロードが完了したことを一覧で報告してください。
        """;

    /// <summary><see cref="AiPrompt"/> in English.</summary>
    public const string AiPromptEnglish = """
        Please automatically set up the Google Drive API (Desktop app OAuth client) in Google Cloud for CryptDrive (a Windows app for encrypted vaults on Google Drive) from start to finish in the browser, and download the JSON key file.

        Initial account check:
        First, open the Google Cloud console (https://console.cloud.google.com/) in the browser and check the sign-in status.
        - If no Google account is signed in, ask me to sign in with the Google account where I want to register the Google Drive API and wait until I finish signing in.
        - If already signed in, check the top-right account icon to identify the currently signed-in Google account (if multiple Google accounts are signed in, also verify it has not switched to an unintended authuser), ask me: "Is it okay to set up the Google Drive API for CryptDrive under this currently signed-in Google account (<email>)?", and begin only after I confirm.
        - If this is a work or school Google Workspace account where "External" cannot be selected or project creation is blocked by organization policy, do not force through; explain the restriction, recommend using a personal @gmail.com account or consulting the organization admin, and stop.

        Reference information for CryptDrive (if you can access the web, check the latest setup guide page https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html first and prioritize any updated UI labels there; if that page cannot be fetched, complete everything using the instructions in this prompt alone):
        - Official repository: https://github.com/hinatamaxxx/CryptDrive
        - AI agent setup spec (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Setup guide page: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Spec: CryptDrive talks directly to the Google Drive API with no helper software. Create a Desktop app OAuth client with Audience = External and In production (no verification, no billing) and scope = https://www.googleapis.com/auth/drive only. This task only sets up the OAuth client in Google Cloud and downloads its JSON; do not install CryptDrive.

        Handling existing projects and existing OAuth keys (IMPORTANT):
        - If a "CryptDrive - PlainDrive", "CryptDrive" (cryptdrive-*), or sister-app "PlainDrive" (plaindrive-*) project already exists: Before creating a new project, check the project selector for any existing CryptDrive - PlainDrive, CryptDrive (cryptdrive-*), or PlainDrive (plaindrive-*) project. If found, do NOT create a new one or delete it on your own—always ask me:
          "I found an existing project '<Project Name>' (ID: <Project ID>). Whether you are setting up a 2nd PC, re-issuing a lost JSON key, or resuming setup, reusing this existing project is recommended (and saves your project quota). Would you like to (1) reuse this existing project to verify settings and issue a key, or (2) create a brand-new project?"
          If reusing the existing project, inspect items 2–7 below in order (Google Drive API enabled, Branding, Publishing status not left in Testing, scope https://www.googleapis.com/auth/drive) and automatically fix anything missing or unpublished (also offer to update Branding App name to "CryptDrive / PlainDrive" if desired).
        - If an OAuth client (API key) already exists / JSON key was lost / impact of deleting a key: If a "Desktop app" OAuth client (such as CryptDrive) already exists in the project, do NOT delete it automatically. Clearly explain the facts and impact below and let me choose Method A or Method B:
          - Lost JSON cannot be re-downloaded: By Google Cloud design, once the post-creation dialog is closed, the same JSON (existing client secret) cannot be downloaded again (a 1st PC where CryptDrive is already configured keeps its copy locally, but a new JSON must be issued for a 2nd PC or re-registration).
          - Impact of deleting an OAuth client: Your encrypted vault files (.c9r), password, and recovery key on Google Drive are NEVER deleted or rendered unreadable (the OAuth key is only an access pass for the app to connect to Google Drive). However, deleting an existing OAuth client invalidates tokens (invalid_client) on any other PCs already signed in with that old key, requiring re-registration of the new JSON and re-sign-in on those PCs.
          - Two options (ask me to choose):
            - Method A (Keep existing client & add a new one — Recommended): Leave the existing client intact and create an additional "Desktop app" client (e.g., CryptDrive-2) to download a fresh JSON without disconnecting any other PC.
            - Method B (Delete old client & issue a new one): Only if I want to revoke a lost key or tidy up—delete the existing client, then create a new "Desktop app" client and download its JSON (after I acknowledge that other PCs will need to re-register).
          - Note: If an existing client has the wrong type (such as "Web application"), it will fail in CryptDrive with redirect_uri_mismatch, so create a new client of type "Desktop app".

        Target final state to complete end to end:
        1. Project: If no existing CryptDrive - PlainDrive, CryptDrive (cryptdrive-*), or PlainDrive (plaindrive-*) project exists (or I chose to create a new one), create a new project (name: CryptDrive - PlainDrive, suggested ID: cryptdrive-plaindrive-<letters-and-digits>). Keep Location as "No organization", and NEVER click the $300 free trial activation button.
        2. API: Enable Google Drive API under "APIs & Services" → "Library" (if an existing project already shows "Manage", it is already enabled).
        3. Branding under "Google Auth Platform": Set App name to "CryptDrive / PlainDrive" (recommended so the exact same OAuth JSON key works across both sister apps CryptDrive and PlainDrive with natural sign-in branding), and for both "User support email" and "Developer contact information", select or enter the email address of the currently signed-in Google account shown in the Google Cloud console dropdown/screen. Set Application home page to https://hinatamaxxx.github.io/CryptDrive/ , Privacy policy link to https://hinatamaxxx.github.io/CryptDrive/privacy.html , and Authorized domains to hinatamaxxx.github.io , then save (required before "Publish app" is enabled).
        4. Audience: Set User type to "External". After creation, under Publishing status click "Publish app" → "Confirm" to switch to "In production" (leaving it in Testing causes 7-day token expiry and 403 errors for unlisted users; also switch to In production if an existing project was left in Testing). Do not submit for verification.
        5. Data access (scopes): Add only https://www.googleapis.com/auth/drive and save. Do not add any other scope.
        6. Client: Type "Desktop app", name "CryptDrive - PlainDrive" (or "CryptDrive / PlainDrive", or "CryptDrive-2" when adding alongside an existing client). Leave "Use this client for an AI-powered agent" unchecked. Because closing the post-creation dialog masks the secret permanently, click "Download JSON" before closing and confirm the file finished saving to Downloads before closing the dialog.
        7. Do not attach a billing account (payment method / credit card) and do not request a quota increase.

        Handling console variations & edge cases:
        - New & legacy console menus: Whether the left menu shows the newer "Google Auth Platform (Overview / Branding / Audience / Data access / Clients)" or the legacy "APIs & Services → OAuth consent screen / Credentials", bring it to the exact same final state (1–7).
        - Unconfigured initial wizard: If OAuth consent screen / Google Auth Platform is not configured yet, click "Get started" and fill in App name, User support email, Audience (External), and Contact email to proceed.
        - Project creation quota reached: If creating a new project hits the project quota limit, consult me on whether to reuse or clean up an unused project (NEVER delete other apps' or active projects).
        - Never trigger billing or verification: NEVER click the $300 free trial button, attach a billing account/credit card, or click "Prepare for verification" after switching to "In production" (personal use needs neither verification nor billing).

        Ground rules:
        - Handle steps 1–7 end to end automatically in the browser.
        - Ask me ONLY for: initial Google account confirmation, decision when an existing project or existing OAuth client is found (reuse / add vs. delete & reissue), Google account sign-in (password / 2-Step Verification), initial Google Cloud Terms of Service consent, Workspace restrictions or project quota limits, or if the browser pauses on a download confirmation.
        - Do not finish while Publishing status is still "Testing", and do not submit the app for verification.
        - Never print or paste the client ID or client secret into chat or logs.
        - If a screen or menu name has changed, do not guess—check Google's official documentation (https://developers.google.com/workspace/guides/create-credentials) first.
        - When finished, report a checklist confirming items 1–7 (including whether an existing project was reused and whether a client was added or deleted/reissued) and that the JSON file download is complete.
        """;

    /// <summary><see cref="AiPrompt"/> in German.</summary>
    public const string AiPromptGerman = """
        Bitte richte in Google Cloud automatisch von Anfang bis Ende im Browser die Google Drive API (OAuth-Client vom Typ Desktop-App) für CryptDrive (eine Windows-App für verschlüsselte Tresore auf Google Drive) ein und lade die JSON-Schlüsseldatei herunter.

        Kontoprüfung zu Beginn:
        Öffne zuerst die Google Cloud Console (https://console.cloud.google.com/) im Browser und prüfe den Anmeldestatus.
        - Wenn kein Google-Konto angemeldet ist, bitte mich, mich mit dem gewünschten Google-Konto für die Google Drive API anzumelden, und warte, bis ich angemeldet bin.
        - Wenn bereits ein Konto angemeldet ist, prüfe über das Kontosymbol oben rechts das aktuell angemeldete Google-Konto (bei mehreren angemeldeten Konten auch prüfen, ob nicht ungewollt ein falscher authuser aktiv ist), frage mich: „Soll die Google Drive API für CryptDrive unter diesem aktuell angemeldeten Google-Konto (<E-Mail-Adresse>) eingerichtet werden?“, und starte erst nach meiner Bestätigung.
        - Falls es sich um ein Google-Workspace-Organisationskonto (Firma/Schule) handelt, bei dem „Extern (External)“ nicht wählbar ist oder die Projekterstellung durch Organisationsrichtlinien blockiert wird, erzwinge nichts, erkläre die Einschränkung, empfiehl ein privates @gmail.com-Konto oder Rücksprache mit dem Administrator und stoppe.

        Referenzinformationen zu CryptDrive (wenn du Webzugriff hast, prüfe zuerst die aktuelle Anleitung https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html und gib geänderten Oberflächenbezeichnungen Vorrang; falls nicht abrufbar, führe alles ausschließlich nach diesen Anweisungen aus):
        - Offizielles Repository: https://github.com/hinatamaxxx/CryptDrive
        - KI-Einrichtungsspezifikation (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Einrichtungsanleitung: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Spezifikation: CryptDrive kommuniziert direkt mit der Google Drive API ohne Zusatzsoftware. Erstelle einen Desktop-App-OAuth-Client (Zielgruppe = Extern / External, In Produktion / In production, keine Verifizierung, keine Abrechnung, Bereich = ausschließlich https://www.googleapis.com/auth/drive). Diese Aufgabe umfasst nur OAuth-Client und JSON-Download; installiere CryptDrive nicht.

        Umgang mit vorhandenen Projekten und OAuth-Schlüsseln (WICHTIG):
        - Falls bereits ein Projekt „CryptDrive - PlainDrive“, „CryptDrive“ (cryptdrive-*) oder der Schwester-App „PlainDrive“ (plaindrive-*) existiert: Prüfe vor dem Anlegen eines neuen Projekts die Projektauswahl auf vorhandene Projekte dieser Namen. Falls eines vorhanden ist, lege NICHT eigenmächtig ein neues an und lösche nichts, sondern frage mich:
          „Das vorhandene Projekt ‚<Projektname>‘ (ID: <Projekt-ID>) wurde gefunden. Sowohl für einen 2. PC als auch bei verlorenem JSON-Schlüssel oder Fortsetzung der Einrichtung wird empfohlen, dieses Projekt wiederzuverwenden (schont auch das Projektkontingent). Möchtest du (1) dieses bestehende Projekt prüfen und einen Schlüssel erstellen oder (2) ein neues Projekt anlegen?“
          Bei Wiederverwendung prüfe die Punkte 2–7 der Reihe nach (Google Drive API aktiviert, Branding, Produktionsstatus nicht im Testmodus, Bereich https://www.googleapis.com/auth/drive) und ergänze Fehlendes automatisch (biete bei Bedarf auch an, den Branding-App-Namen auf „CryptDrive / PlainDrive“ zu aktualisieren).
        - Falls bereits ein OAuth-Client existiert / JSON verloren ging / Auswirkungen einer Löschung: Existiert im Projekt bereits ein Desktop-App-OAuth-Client (z. B. CryptDrive), lösche ihn NICHT automatisch. Erkläre mir zuerst klar die Fakten und Auswirkungen und lass mich zwischen Methode A und B wählen:
          - Verlorenes JSON nicht erneut herunterladbar: Google Cloud erlaubt nach dem Schließen des Erstellungsdialogs keinen erneuten Download derselben JSON-Datei (vorhandenes Client-Secret bleibt maskiert; ein bereits eingerichteter 1. PC behält seine lokale Konfiguration, aber für einen 2. PC oder eine Neueinrichtung ist ein neuer Schlüssel nötig).
          - Auswirkungen beim Löschen eines OAuth-Clients: Verschlüsselte Tresordateien (.c9r), Passwort und Wiederherstellungsschlüssel auf Google Drive werden NIEMALS gelöscht oder unlesbar (der OAuth-Schlüssel ist nur der Verbindungsausweis). Das Löschen macht jedoch bestehende Tokens anderer PCs ungültig (invalid_client), sodass dort der neue JSON-Schlüssel neu registriert und neu angemeldet werden muss.
          - Zwei Optionen (lass mich wählen):
            - Methode A (Vorhandenen Client behalten & neuen hinzufügen – Empfohlen): Bestehenden Client unverändert lassen und einen zusätzlichen Desktop-App-Client (z. B. CryptDrive-2) erstellen und dessen JSON herunterladen, ohne andere PCs abzumelden.
            - Methode B (Alten Client löschen & neu ausstellen): Nur wenn ein verlorener Schlüssel gesperrt oder aufgeräumt werden soll – alten Client löschen, neuen Desktop-App-Client anlegen und JSON herunterladen (nach meinem Einverständnis, dass andere PCs neu angemeldet werden müssen).
          - Hinweis: Hat ein bestehender Client den falschen Typ (z. B. „Webanwendung“), scheitert CryptDrive mit redirect_uri_mismatch – erstelle dann einen neuen Client vom Typ „Desktop-App“.

        Zielzustand, der von Anfang bis Ende automatisch eingerichtet wird:
        1. Projekt: Falls kein Projekt CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) oder PlainDrive (plaindrive-*) vorhanden ist (oder ich Neuanlage wähle), neues Projekt erstellen (Name: CryptDrive - PlainDrive, ID-Vorschlag: cryptdrive-plaindrive-<Zeichen>). Speicherort „Keine Organisation“ belassen; niemals auf die $300-Testguthaben-Schaltfläche klicken.
        2. API: Google Drive API unter „APIs & Dienste“ → „Bibliothek“ aktivieren (steht dort „Verwalten“, ist sie bereits aktiv).
        3. Branding unter „Google Auth Platform“: App-Name „CryptDrive / PlainDrive“ (empfohlen, damit derselbe OAuth-JSON-Schlüssel mit passendem Anmeldenamen auch in der Schwester-App PlainDrive nutzbar ist); für „E-Mail-Adresse für Nutzersupport“ und „Kontaktinformationen des Entwicklers“ die E-Mail-Adresse des aktuell angemeldeten Google-Kontos aus dem Dropdown/Bildschirm wählen bzw. eintragen. Startseite https://hinatamaxxx.github.io/CryptDrive/ , Datenschutzerklärung https://hinatamaxxx.github.io/CryptDrive/privacy.html und autorisierte Domain hinatamaxxx.github.io eintragen und speichern (nötig für „App veröffentlichen“).
        4. Zielgruppe (Audience): Nutzertyp „Extern (External)“. Danach unter Veröffentlichungsstatus auf „App veröffentlichen (Publish app)“ → „Bestätigen (Confirm)“ klicken, um auf „In Produktion (In production)“ umzustellen (im Testmodus laufen Tokens nach 7 Tagen ab und nicht eingetragene Nutzer erhalten Fehler 403; auch bei bestehenden Projekten prüfen und umstellen). Keine Verifizierung beantragen.
        5. Datenzugriff (Scopes): Ausschließlich https://www.googleapis.com/auth/drive hinzufügen und speichern. Keine weiteren Bereiche hinzufügen.
        6. Client: Typ „Desktop-App (Desktop app)“, Name „CryptDrive - PlainDrive“ (oder „CryptDrive / PlainDrive“ bzw. bei zusätzlichem Client z. B. „CryptDrive-2“). „Diesen Client für einen KI-gestützten Agenten verwenden“ NICHT aktivieren. Vor dem Schließen des Dialogs zwingend „JSON herunterladen (Download JSON)“ klicken und prüfen, dass die Datei im Ordner Downloads gespeichert wurde.
        7. Kein Rechnungskonto (keine Zahlungsmethode/Kreditkarte) verknüpfen und keine Kontingenterhöhung beantragen.

        Umgang mit Konsolenvarianten & Sonderfällen:
        - Neue & klassische Menüs: Sowohl über die neue „Google Auth Platform (Übersicht / Branding / Zielgruppe / Datenzugriff / Clients)“ als auch über das klassische „APIs & Dienste → OAuth-Zustimmungsbildschirm / Anmeldedaten“ denselben Endzustand (1–7) herstellen.
        - Unkonfigurierter Startassistent: Falls noch nicht eingerichtet, über „Erste Schritte (Get started)“ App-Name, Support-E-Mail, Zielgruppe (Extern) und Kontakt-E-Mail ausfüllen.
        - Projektkontingent erreicht: Falls das Projektlimit erreicht ist, mit mir klären, ob ein ungenutztes Projekt wiederverwendet oder bereinigt werden soll (NIEMALS fremde oder aktive Projekte löschen).
        - Keine Abrechnung/Verifizierung auslösen: NIEMALS $300-Testguthaben, Rechnungskonto/Kreditkarte oder „Zur Verifizierung vorbereiten (Prepare for verification)“ anklicken (Privatnutzung erfordert weder Verifizierung noch Abrechnung).

        Spielregeln:
        - Führe die Schritte 1–7 automatisch von Anfang bis Ende im Browser aus.
        - Frage mich NUR bei: anfänglicher Google-Kontobestätigung, Entscheidung bei vorhandenem Projekt/OAuth-Client (Wiederverwendung / Zusatzclient vs. Löschen & Neuausstellung), Google-Anmeldung (Passwort / 2FA), erstmaliger Zustimmung zu den Google-Cloud-Nutzungsbedingungen, Workspace-Einschränkungen/Projektlimit oder Download-Rückfrage des Browsers.
        - Beende die Aufgabe nicht im Status „Test (Testing)“ und reiche die App nicht zur Verifizierung ein.
        - Gib Client-ID und Client-Secret niemals im Chat oder in Protokollen aus.
        - Wenn sich Bildschirm- oder Menünamen geändert haben, rate nicht, sondern prüfe zuerst https://developers.google.com/workspace/guides/create-credentials .
        - Berichte nach Abschluss in einer Checkliste, dass Punkte 1–7 erfüllt sind (inklusive ob ein bestehendes Projekt wiederverwendet und ob ein Client hinzugefügt oder gelöscht/neu erstellt wurde) und der JSON-Download abgeschlossen ist.
        """;

    /// <summary><see cref="AiPrompt"/> in Korean.</summary>
    public const string AiPromptKorean = """
        Google Cloud에서 CryptDrive(Google 드라이브의 암호화 보관함을 사용하는 Windows 앱)용 Google Drive API(데스크톱 앱 OAuth 클라이언트)를 브라우저에서 처음부터 끝까지 자동으로 설정하고 JSON 키 파일을 다운로드해 주세요.

        시작 시 계정 확인:
        먼저 브라우저에서 Google Cloud 콘솔(https://console.cloud.google.com/)을 열어 로그인 상태를 확인해 주세요.
        - Google에 로그인되어 있지 않다면 Google Drive API를 등록할 Google 계정으로 로그인하도록 안내하고 대기해 주세요.
        - 이미 로그인되어 있다면 화면 오른쪽 위 아이콘 등으로 현재 로그인된 Google 계정(다중 계정 로그인 시 의도치 않은 authuser로 전환되지 않았는지도 확인)을 보여 주고, "현재 로그인된 이 Google 계정(<이메일 주소>)으로 CryptDrive용 Google Drive API를 설정해도 될까요?"라고 물어본 뒤 제가 승인하면 작업을 시작해 주세요.
        - 회사·학교의 Google Workspace 조직 계정이라 '외부(External)'를 선택할 수 없거나 조직 정책으로 프로젝트 생성이 제한된 경우 무리하게 진행하지 말고 제한 사항을 알린 뒤 개인 @gmail.com 계정 사용 또는 조직 관리자 문의를 안내하고 중단해 주세요.

        CryptDrive 참고 정보(웹에 접근할 수 있다면 최신 설정 가이드 https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html 을 먼저 확인해 화면 명칭 변경 시 최신 안내를 우선하고, 열 수 없으면 아래 지침만으로 끝까지 진행해 주세요):
        - 공식 저장소: https://github.com/hinatamaxxx/CryptDrive
        - AI 에이전트 설정 사양(AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - 설정 가이드 페이지: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - 사양: CryptDrive는 별도 보조 프로그램 없이 Google Drive API와 직접 통신합니다. 데스크톱 앱 OAuth 클라이언트(대상 = 외부·프로덕션, 심사 불필요·결제 불필요, 범위 = https://www.googleapis.com/auth/drive 만)를 생성합니다. 이번 작업은 Google Cloud의 OAuth 클라이언트 생성과 JSON 다운로드까지이며 CryptDrive 본체는 설치하지 마세요.

        기존 프로젝트·기존 키가 있을 때의 판단과 영향 설명(중요):
        - 이미 'CryptDrive - PlainDrive', 'CryptDrive'(cryptdrive-*) 또는 자매 앱 'PlainDrive'(plaindrive-*) 프로젝트가 있는 경우: 새 프로젝트를 만들기 전에 프로젝트 선택 목록에서 기존 CryptDrive - PlainDrive, CryptDrive(cryptdrive-*) 또는 PlainDrive(plaindrive-*) 프로젝트가 있는지 확인하세요. 이미 존재한다면 임의로 새로 만들거나 삭제하지 말고 반드시 저에게 다음과 같이 확인해 주세요:
          "이미 '<프로젝트 이름>'(ID: <프로젝트 ID>) 프로젝트가 있습니다. 두 번째 PC 설정·JSON 키 분실 재발급·중단 후 재개 어느 경우든 기존 프로젝트를 재사용하는 것을 권장합니다(프로젝트 생성 한도도 아낄 수 있습니다). ① 이 기존 프로젝트를 사용해 설정 점검 및 키 발급을 진행할까요, ② 새 프로젝트를 별도로 만들까요?"
          기존 프로젝트를 사용할 때는 아래 2~7번 상태(Google Drive API 사용 설정, 브랜딩, 프로덕션 게시 누락[테스트 중 방치], 범위 https://www.googleapis.com/auth/drive)를 순서대로 점검해 누락이나 미게시 항목을 자동 보완해 주세요 (원하는 경우 브랜딩 앱 이름을 'CryptDrive / PlainDrive'로 업데이트할지도 함께 안내해 주세요).
        - 이미 OAuth 클라이언트(API 연결 키)가 있는 경우 / JSON 키를 분실한 경우 / 삭제 시 영향: 프로젝트 안에 이미 '데스크톱 앱' OAuth 클라이언트(CryptDrive 등)가 있다면 임의로 삭제하지 말고, 아래 사실과 영향을 알기 쉽게 설명한 뒤 방법 A·B 중 선택하게 해 주세요.
          - JSON 키 분실 시 재다운로드 불가: Google Cloud 정책상 생성 직후 대화상자를 닫으면 같은 JSON(기존 클라이언트 보안 비밀번호)을 다시 다운로드할 수 없습니다(첫 번째 PC의 CryptDrive에는 설정이 남아 있지만 새 PC나 재등록용 JSON은 새로 발급해야 합니다).
          - 키(OAuth 클라이언트) 삭제 시 영향: Google 드라이브의 암호화 보관함 파일(.c9r)과 비밀번호·복구 키는 절대 삭제되거나 복호화 불가가 되지 않습니다(OAuth 키는 연결용 통행증일 뿐입니다). 다만 기존 클라이언트를 삭제하면 해당 구 키로 로그인된 다른 PC의 토큰이 무효화(invalid_client)되어 그 PC에서도 새 JSON 키 재등록 및 재로그인이 필요합니다.
          - 선택 가능한 2가지 방법(제게 선택을 물어봐 주세요):
            - 방법 A(기존 클라이언트 유지 + 새로 추가 · 권장): 기존 클라이언트는 삭제하지 않고 그대로 둔 채 새 '데스크톱 앱' 클라이언트(예: CryptDrive-2)를 추가 생성해 새 JSON을 다운로드합니다(다른 PC 로그인을 끊지 않고 새 JSON 확보).
            - 방법 B(기존 클라이언트 삭제 후 재발급): 분실된 키의 악용 방지나 정리를 위해 구 키를 폐기하고 싶을 때만 기존 클라이언트를 삭제한 뒤 새 '데스크톱 앱' 클라이언트를 생성해 JSON을 다운로드합니다(다른 PC 재등록 필요에 동의한 후 실행).
          - ※ 기존 클라이언트 유형이 잘못되어('웹 애플리케이션' 등) 있다면 CryptDrive에서 redirect_uri_mismatch 오류가 발생하므로 '데스크톱 앱' 유형으로 새로 생성해 주세요.

        처음부터 끝까지 자동으로 맞출 최종 상태:
        1. 프로젝트: 기존 CryptDrive - PlainDrive, CryptDrive(cryptdrive-*) 또는 PlainDrive(plaindrive-*) 프로젝트가 없거나 제가 새로 만들기를 선택한 경우 새 프로젝트를 생성(이름: CryptDrive - PlainDrive, ID 제안: cryptdrive-plaindrive-<영문숫자>). 위치는 '조직 없음'으로 두고 $300 무료 평가판 시작 버튼은 절대 누르지 마세요.
        2. API: 'API 및 서비스' → '라이브러리'에서 Google Drive API 사용 설정(기존 프로젝트에서 '관리'로 표시되면 이미 활성화된 상태).
        3. 'Google Auth Platform' 브랜딩: 앱 이름에 'CryptDrive / PlainDrive'(자매 앱 PlainDrive와도 동일한 OAuth JSON 키를 자연스러운 로그인 화면 표시로 함께 쓸 수 있는 권장 이름) 입력, '사용자 지원 이메일'과 '개발자 연락처 정보'에는 Google Cloud 콘솔 드롭다운/화면에 표시된 현재 로그인 Google 계정 이메일을 선택·입력. 홈페이지 https://hinatamaxxx.github.io/CryptDrive/ , 개인정보처리방침 https://hinatamaxxx.github.io/CryptDrive/privacy.html , 승인된 도메인 hinatamaxxx.github.io 입력 후 저장(미입력 시 '앱 게시' 비활성).
        4. 대상(Audience): 사용자 유형 '외부(External)'. 생성 후 게시 상태에서 '앱 게시(Publish app)' → '확인(Confirm)'을 눌러 '프로덕션(In production)'으로 전환(테스트 중이면 7일 후 만료되고 미등록 사용자는 403 오류 발생. 기존 프로젝트가 테스트 중이어도 반드시 전환). 심사(검증) 제출 금지.
        5. 데이터 액세스(범위): https://www.googleapis.com/auth/drive 만 추가하고 저장. 다른 범위는 추가하지 마세요.
        6. 클라이언트: 유형 '데스크톱 앱(Desktop app)', 이름 'CryptDrive - PlainDrive'(또는 'CryptDrive / PlainDrive', 기존 클라이언트 유지 추가 시 'CryptDrive-2' 등). '이 클라이언트를 AI 기반 에이전트에 사용' 체크 해제. 생성 직후 대화상자를 닫으면 보안 비밀번호가 가려지므로 닫기 전에 반드시 'JSON 다운로드'를 누르고 Downloads 폴더 저장 완료를 확인한 뒤 닫아 주세요.
        7. 결제 계정(결제 수단·신용카드)은 등록하지 말고 할당량 상향도 신청하지 마세요.

        콘솔 화면 차이 및 예외 상황 대처:
        - 신·구 콘솔 모두 대응: 왼쪽 메뉴가 새 'Google Auth Platform(개요 / 브랜딩 / 대상 / 데이터 액세스 / 클라이언트)'이든 기존 'API 및 서비스 → OAuth 동의 화면 / 사용자 인증 정보'이든 동일한 최종 상태(1~7)로 맞춰 주세요.
        - 미구성 초기 마법사: OAuth 동의 화면 / Google Auth Platform이 시작 전이라면 '시작하기(Get started)'에서 앱 이름·지원 이메일·대상(외부)·연락처 이메일을 입력해 진행하세요.
        - 프로젝트 생성 한도(Quota) 도달 시: 새 프로젝트 생성 한도에 걸리면 불필요한 기존 프로젝트 재사용 또는 정리 여부를 제게 상의하세요(다른 앱이나 사용 중인 프로젝트는 절대 삭제 금지).
        - 결제·심사 오조작 엄금: $300 무료 체험 시작, 결제 계정/신용카드 등록, 프로덕션 전환 후 나타나는 '검증 준비(Prepare for verification)' 버튼은 절대 누르지 마세요(개인 사용은 심사·과금 불필요).

        진행 약속:
        - 위 1~7번 화면 조작은 처음부터 끝까지 자동으로 진행해 주세요.
        - 제게 확인·조작을 요청하는 경우는 첫 Google 계정 확인, 기존 프로젝트/기존 OAuth 클라이언트 발견 시 방침 선택(재사용/추가 발급 vs 삭제 재발급), Google 로그인(비밀번호·2단계 인증), Google Cloud 최초 약관 동의, Workspace 제한·프로젝트 한도 도달, 브라우저 다운로드 확인 창이 뜰 때로만 한정해 주세요.
        - '테스트 중' 상태로 마치지 말고 앱 검증(심사) 신청도 제출하지 마세요.
        - 클라이언트 ID와 클라이언트 보안 비밀번호 값은 채팅이나 로그에 절대 출력하지 마세요.
        - 화면 명칭이나 위치가 바뀌었다면 추측하지 말고 Google 공식 문서(https://developers.google.com/workspace/guides/create-credentials)를 먼저 확인해 주세요.
        - 완료되면 1~7번이 모두 완료되었는지(기존 프로젝트 재사용 여부와 추가 발급/삭제 재발급 중 무엇을 수행했는지 포함)와 JSON 파일 다운로드 완료 여부를 목록으로 보고해 주세요.
        """;

    /// <summary><see cref="AiPrompt"/> in Simplified Chinese.</summary>
    public const string AiPromptSimplifiedChinese = """
        请在浏览器中全程自动完成 Google Cloud 上的配置，为 CryptDrive（一款在 Google 云端硬盘上使用加密保险库的 Windows 应用）启用 Google Drive API（桌面应用 OAuth 客户端），并下载 JSON 密钥文件。

        开始前的账号确认：
        请先在浏览器中打开 Google Cloud 控制台（https://console.cloud.google.com/）并检查登录状态。
        - 如果尚未登录 Google，请提示我使用需要注册 Google Drive API 的 Google 账号登录，并等待我完成登录。
        - 如果已登录，请通过右上角头像确认当前登录的 Google 账号（多账号同时登录时请同时确认未误切到其他 authuser），向我确认：“是否使用当前已登录的 Google 账号（<邮箱地址>）为 CryptDrive 配置 Google Drive API？”待我同意后再开始操作。
        - 如果是公司或学校的 Google Workspace 组织账号，导致无法选择“外部（External）”或组织策略限制创建项目，请勿强行继续，直接说明受限原因，建议改用个人 @gmail.com 账号或联系管理员后停止。

        CryptDrive 参考信息（若可联网，请先查看最新配置指南 https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html ，如界面名称有变请优先遵循最新指南；若无法打开，仅按本提示词步骤即可完成）：
        - 官方仓库：https://github.com/hinatamaxxx/CryptDrive
        - AI 代理配置规范（AGENTS.md）：https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - 配置指南页面：https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - 规格说明：CryptDrive 无需辅助软件，直接与 Google Drive API 通信。需创建“桌面应用”类型的 OAuth 客户端（目标受众 = 外部且为正式版/In production，无需审核、无需绑定付款，范围仅限 https://www.googleapis.com/auth/drive）。本次任务仅完成 Google Cloud 中的 OAuth 客户端配置并下载 JSON，请勿安装 CryptDrive 本体。

        遇到已有项目或已有 OAuth 密钥时的判断与影响说明（重要）：
        - 若已存在“CryptDrive - PlainDrive”、“CryptDrive”（cryptdrive-*）或姊妹应用“PlainDrive”（plaindrive-*）项目：在创建新项目前，请先检查项目选择器中是否已有这些项目。若已存在，切勿擅自新建或删除，务必先向我确认：
          “检测到已有项目‘<项目名称>’（ID：<项目ID>）。无论是配置第 2 台电脑、JSON 密钥丢失后重发，还是接着上次继续配置，都建议直接复用该现有项目（也可节省项目配额）。请问：① 复用此现有项目检查配置并签发密钥，还是 ② 新建一个项目？”
          选择复用现有项目时，请按顺序核查下方第 2～7 项（Google Drive API 已启用、品牌信息、发布状态是否仍停留在测试中、权限范围 https://www.googleapis.com/auth/drive），如有缺失或未发布请自动补全（如需要，也可一并建议将品牌宣传中的应用名称更新为“CryptDrive / PlainDrive”）。
        - 若已有 OAuth 客户端（API 连接密钥）／JSON 丢失／删除密钥的影响：若项目中已存在“桌面应用”OAuth 客户端（如 CryptDrive），请勿擅自删除，先向我清楚说明以下事实与影响，再让我选择方案 A 或方案 B：
          - 丢失 JSON 无法重复下载：按照 Google Cloud 机制，创建完成对话框关闭后将无法再次下载同一份 JSON（现有客户端密钥会被隐藏；第 1 台已配置的电脑本地仍保留配置，但新电脑或重新注册需重新签发新 JSON）。
          - 删除 OAuth 客户端的影响：Google 云端硬盘中的加密保险库文件（.c9r）、密码和恢复密钥绝对不会丢失或无法解密（OAuth 密钥只是连接通行证）。但删除旧客户端会导致正在使用旧密钥的其他电脑令牌失效（invalid_client），需在那些电脑上重新导入新 JSON 并重新登录。
          - 两种可选方案（请让我选择）：
            - 方案 A（保留旧客户端并新增一个・推荐）：不删除旧客户端，直接新增一个“桌面应用”客户端（例如 CryptDrive-2）并下载新 JSON，不会影响其他电脑的现有登录状态。
            - 方案 B（删除旧客户端并重新签发）：仅当我需要作废丢失密钥或清理旧项时，删除原有客户端后再新建“桌面应用”客户端并下载 JSON（需先告知并获我同意其他电脑需重新注册）。
          - ※ 若已有客户端类型误选为“Web 应用”等，CryptDrive 会报 redirect_uri_mismatch 无法使用，请新建“桌面应用”类型客户端。

        需全程自动完成的最终状态：
        1. 项目：若不存在现有 CryptDrive - PlainDrive、CryptDrive（cryptdrive-*）或 PlainDrive（plaindrive-*）项目（或我选择新建），则创建新项目（名称：CryptDrive - PlainDrive，建议 ID：cryptdrive-plaindrive-<字母数字>）。位置保持“无组织”，绝不点击 $300 免费试用激活按钮。
        2. API：在“API 和服务”→“库”中启用 Google Drive API（若现有项目已显示“管理”，说明已启用）。
        3. “Google Auth Platform”品牌设置：应用名称填“CryptDrive / PlainDrive”（推荐，可与姊妹应用 PlainDrive 共用同一份 OAuth JSON 密钥并自然显示登录名称）；“用户支持电子邮件”和“开发者联系信息”均选择或填写 Google Cloud 控制台下拉菜单/页面中显示的当前登录 Google 账号邮箱。应用首页填 https://hinatamaxxx.github.io/CryptDrive/ ，隐私权政策链接填 https://hinatamaxxx.github.io/CryptDrive/privacy.html ，已获授权的网域填 hinatamaxxx.github.io 并保存（未填写将无法点击“发布应用”）。
        4. 目标受众（Audience）：用户类型选“外部（External）”。创建后在发布状态点击“发布应用（Publish app）”→“确认（Confirm）”切换为“正式版（In production）”（停留在测试中会导致 7 天登录过期且未添加用户出现 403 错误；现有项目若仍为测试中也必须切换）。不要提交审核验证。
        5. 数据访问（范围）：仅添加 https://www.googleapis.com/auth/drive 并保存，不要添加其他范围。
        6. 客户端：类型选“桌面应用（Desktop app）”，名称填“CryptDrive - PlainDrive”（或“CryptDrive / PlainDrive”；保留旧客户端新增时可填“CryptDrive-2”等）。不要勾选“将此客户端用于 AI 驱动的代理”。创建对话框关闭后密钥将被永久隐藏，务必在关闭前点击“下载 JSON”并确认已保存至 Downloads 文件夹后再关闭。
        7. 不要关联结算账号（付款方式/信用卡），也不要申请提升配额。

        常见界面差异与异常处理：
        - 兼容新旧控制台：无论左侧菜单是新版“Google Auth Platform（概览 / 品牌 / 目标受众 / 数据访问 / 客户端）”还是旧版“API 和服务 → OAuth 同意屏幕 / 凭据”，均需配置到相同的最终状态（1～7）。
        - 未配置时的初始向导：若 OAuth 同意屏幕 / Google Auth Platform 尚未配置，请点击“开始使用（Get started）”按提示填写应用名称、支持邮箱、受众（外部）和联系邮箱后继续。
        - 触发项目数量上限（Quota）：若新建项目受配额限制，请与我商量复用还是清理闲置项目（绝对不要删除其他应用或正在使用的项目）。
        - 严禁误点计费与审核：绝对不要点击 $300 免费试用、绑定结算账号/信用卡，或切换至“正式版”后出现的“准备验证（Prepare for verification）”按钮（个人使用无需审核也无需付费）。

        执行约定：
        - 上述第 1～7 项页面操作请全程自动完成。
        - 仅在以下情况暂停询问我：首次确认 Google 账号、发现已有项目或已有 OAuth 客户端时确认策略（复用/新增还是删除重发）、Google 账号登录（密码/两步验证）、首次同意 Google Cloud 服务条款、遇到 Workspace 限制或项目上限，或浏览器弹出下载确认提示时。
        - 切勿在发布状态仍为“测试中”时结束，也不要提交应用审核。
        - 切勿在聊天记录或日志中输出客户端 ID 或客户端密钥。
        - 若界面名称或位置有变化，请勿猜测，先查阅 Google 官方文档（https://developers.google.com/workspace/guides/create-credentials）。
        - 完成后请用清单汇报 1～7 项均已就绪（说明是否复用了已有项目，以及执行了新增还是删除重发），并确认 JSON 文件已下载完成。
        """;

    /// <summary><see cref="AiPrompt"/> in Traditional Chinese.</summary>
    public const string AiPromptTraditionalChinese = """
        請在瀏覽器中全程自動完成 Google Cloud 的設定，為 CryptDrive（一款在 Google 雲端硬碟上使用加密保管庫的 Windows 應用程式）建立 Google Drive API（電腦版應用程式 OAuth 用戶端），並下載 JSON 金鑰檔案。

        開始前的帳戶確認：
        請先於瀏覽器開啟 Google Cloud 主控台（https://console.cloud.google.com/）並確認登入狀態。
        - 若尚未登入 Google，請提示我使用要註冊 Google Drive API 的 Google 帳戶登入並等待我完成。
        - 若已登入，請透過右上角圖示確認目前登入的 Google 帳戶（同時登入多個帳戶時也請確認未誤切至其他 authuser），並詢問我：「是否使用目前登入的 Google 帳戶（<電子郵件>）為 CryptDrive 設定 Google Drive API？」待我確認後再開始作業。
        - 若為公司或學校的 Google Workspace 組織帳戶，導致無法選擇「外部（External）」或組織政策限制建立專案，請勿強行繼續，請說明限制原因並建議改用個人 @gmail.com 帳戶或洽詢組織管理員後停止。

        CryptDrive 參考資訊（若可連網，請先查看最新設定指南 https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html ，若介面名稱變更請以最新指南為準；無法開啟時僅依本提示詞步驟完成）：
        - 官方儲存庫：https://github.com/hinatamaxxx/CryptDrive
        - AI 代理設定規格（AGENTS.md）：https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - 設定指南頁面：https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - 規格：CryptDrive 不經輔助軟體，直接與 Google Drive API 通訊。請建立「電腦版應用程式」OAuth 用戶端（目標對象＝外部、正式版／In production，無須審查與付費，範圍僅限 https://www.googleapis.com/auth/drive）。本次作業僅涵蓋建立 OAuth 用戶端與下載 JSON，請勿安裝 CryptDrive 本體。

        遇到既有專案或既有 OAuth 金鑰時的判斷與影響說明（重要）：
        - 若已存在「CryptDrive - PlainDrive」、「CryptDrive」（cryptdrive-*）或姊妹應用「PlainDrive」（plaindrive-*）專案：在建立新專案前，請先檢查專案選擇器中是否已有這些專案。若已存在，切勿擅自新建或刪除，務必先向我確認：
          「已找到既有專案『<專案名稱>』（ID：<專案ID>）。無論是設定第 2 台電腦、遺失 JSON 重新發行或接續先前設定，皆建議直接沿用此既有專案（也能節省專案配額）。請問：① 沿用此既有專案檢查設定並發行金鑰，或 ② 新建另一個專案？」
          沿用既有專案時，請依序檢查下方狀態 2～7（Google Drive API 啟用、品牌資訊、發布狀態是否仍停在測試中、範圍 https://www.googleapis.com/auth/drive），有缺漏或未發布請自動補齊（如需要，也可一併建議將品牌宣傳中的應用程式名稱更新為「CryptDrive / PlainDrive」）。
        - 若已有 OAuth 用戶端（API 連線金鑰）／遺失 JSON／刪除金鑰的影響：若專案內已存在「電腦版應用程式」OAuth 用戶端（如 CryptDrive），請勿擅自刪除，先清楚說明下列事實與影響並讓我選擇方式 A 或 B：
          - 遺失 JSON 無法重新下載：依 Google Cloud 規格，關閉建立對話方塊後即無法再次下載同一份 JSON（既有用戶端密鑰會被遮罩；第 1 台已設定的電腦本機仍保有設定，但新電腦或重新註冊需重新發行新 JSON）。
          - 刪除 OAuth 用戶端的影響：Google 雲端硬碟上的加密保管庫檔案（.c9r）、密碼與復原金鑰絕對不會遺失或無法解密（OAuth 金鑰僅為連線通行證）。但刪除舊用戶端會使其他使用舊金鑰登入的電腦權杖失效（invalid_client），屆時其他電腦需重新匯入新 JSON 並重新登入。
          - 兩種選擇（請讓我決定）：
            - 方式 A（保留既有用戶端並新增一個・推薦）：不刪除既有用戶端，另行新增一個「電腦版應用程式」用戶端（例如 CryptDrive-2）並下載新 JSON，不會中斷其他電腦的登入。
            - 方式 B（刪除舊用戶端並重新發行）：僅於我想作廢遺失金鑰或整理時，刪除原用戶端再建立新的「電腦版應用程式」用戶端並下載 JSON（需先確認我了解其他電腦需重新註冊）。
          - ※ 若既有用戶端類型誤設為「網路應用程式」等，CryptDrive 會發生 redirect_uri_mismatch 而無法運作，請新建「電腦版應用程式」類型。

        從頭到尾自動完成的最終狀態：
        1. 專案：若不存在既有 CryptDrive - PlainDrive、CryptDrive（cryptdrive-*）或 PlainDrive（plaindrive-*）專案（或我選擇新建），則建立新專案（名稱：CryptDrive - PlainDrive，建議 ID：cryptdrive-plaindrive-<英數字>）。位置維持「無機構」，切勿點擊 $300 免費試用按鈕。
        2. API：在「API 和服務」→「程式庫」啟用 Google Drive API（既有專案若顯示「管理」即已啟用）。
        3. 「Google Auth Platform」品牌設定：應用程式名稱填入「CryptDrive / PlainDrive」（推薦，可與姊妹應用 PlainDrive 共用同一份 OAuth JSON 金鑰並自然顯示登入名稱）；「使用者支援電子郵件」與「開發人員聯絡資訊」均選擇或輸入 Google Cloud 主控台下拉選單／畫面上顯示的目前登入 Google 帳戶信箱。首頁填 https://hinatamaxxx.github.io/CryptDrive/ 、隱私權政策連結填 https://hinatamaxxx.github.io/CryptDrive/privacy.html 、已授權網域填 hinatamaxxx.github.io 並儲存（未填寫將無法按下「發布應用程式」）。
        4. 目標對象（Audience）：使用者類型設為「外部（External）」。建立後於發布狀態點選「發布應用程式（Publish app）」→「確認（Confirm）」切換為「正式版（In production）」（維持測試中會於 7 天失效且未登錄使用者會出現 403 錯誤；既有專案若仍為測試中也務必切換）。不要提交驗證審查。
        5. 資料存取（範圍）：僅新增 https://www.googleapis.com/auth/drive 並儲存，不要加入其他範圍。
        6. 用戶端：類型「電腦版應用程式（Desktop app）」，名稱「CryptDrive - PlainDrive」（或「CryptDrive / PlainDrive」；保留既有並新增時用「CryptDrive-2」等）。不要勾選「將此用戶端用於 AI 代理程式」。關閉對話方塊後密鑰會被遮罩，務必在關閉前按「下載 JSON」並確認已存入 Downloads 資料夾後再關閉。
        7. 不要連結帳單帳戶（付款方式／信用卡），也不要申請提高配額。

        常見畫面差異與例外處理：
        - 新舊主控台皆支援：無論左側選單是新版「Google Auth Platform（總覽 / 品牌 / 目標對象 / 資料存取 / 用戶端）」或舊版「API 和服務 → OAuth 同意畫面 / 憑證」，都請整理成相同的最終狀態（1～7）。
        - 尚未設定的初始精靈：若 OAuth 同意畫面／Google Auth Platform 尚未啟動，請從「開始使用（Get started）」填入應用程式名稱、支援信箱、目標對象（外部）與聯絡信箱繼續。
        - 達到專案數量上限（Quota）：若新建專案遇上限，請與我討論沿用或整理閒置專案（絕不刪除其他應用程式或使用中的專案）。
        - 嚴禁誤按計費與審查：絕不點擊 $300 免費試用、綁定帳單帳戶／信用卡，或切換「正式版」後顯示的「準備驗證（Prepare for verification）」按鈕（個人使用免審查免付費）。

        執行約定：
        - 上述 1～7 的畫面操作請由你全程自動執行。
        - 僅在以下情況向我確認或請求操作：首次確認 Google 帳戶、發現既有專案／既有 OAuth 用戶端時選擇方式（沿用／新增或刪除重發）、Google 登入（密碼／兩步驟驗證）、首次同意 Google Cloud 服務條款、遇到 Workspace 限制或專案上限，或瀏覽器跳出下載確認時。
        - 切勿停留在「測試中」結束，也不要提交驗證申請。
        - 切勿在對話或記錄中輸出用戶端 ID 或用戶端密鑰。
        - 若畫面名稱或位置變更，切勿猜測，請先查詢 Google 官方文件（https://developers.google.com/workspace/guides/create-credentials）。
        - 完成後請以清單回報 1～7 皆已完成（含是否沿用既有專案及採用新增或刪除重發）與 JSON 檔案下載完成。
        """;

    /// <summary><see cref="AiPrompt"/> in Spanish.</summary>
    public const string AiPromptSpanish = """
        Por favor, configura automáticamente de principio a fin en el navegador la API de Google Drive (cliente OAuth de tipo Aplicación de escritorio) en Google Cloud para CryptDrive (una aplicación de Windows para bóvedas cifradas en Google Drive) y descarga el archivo JSON de la clave.

        Verificación inicial de la cuenta:
        Primero abre Google Cloud Console (https://console.cloud.google.com/) en el navegador y comprueba el estado de inicio de sesión.
        - Si no hay ninguna cuenta de Google conectada, pídeme que inicie sesión con la cuenta de Google donde deseo registrar la API de Google Drive y espera a que termine.
        - Si ya hay una sesión iniciada, comprueba el icono de cuenta arriba a la derecha para identificar la cuenta activa (si hay varias cuentas conectadas, verifica también que no haya cambiado a un authuser no deseado), pregúntame: «¿Está bien configurar la API de Google Drive para CryptDrive en esta cuenta de Google conectada (<correo>)?» y comienza solo tras mi confirmación.
        - Si es una cuenta organizativa de Google Workspace (empresa/escuela) donde no se puede elegir «Externo (External)» o la política bloquea la creación de proyectos, no fuerces el proceso: explica la restricción, sugiere usar una cuenta personal @gmail.com o consultar al administrador y detente.

        Información de referencia de CryptDrive (si tienes acceso web, consulta primero la guía actualizada https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html y prioriza los nombres de pantalla recientes; si no puedes abrirla, sigue únicamente estas instrucciones):
        - Repositorio oficial: https://github.com/hinatamaxxx/CryptDrive
        - Especificación para agentes IA (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Página de la guía: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Especificación: CryptDrive se comunica directamente con la API de Google Drive sin software auxiliar. Crea un cliente OAuth de tipo Aplicación de escritorio (Público = Externo y En producción, sin verificación ni facturación; alcance = solo https://www.googleapis.com/auth/drive). Esta tarea solo cubre el cliente OAuth en Google Cloud y la descarga del JSON; no instales CryptDrive.

        Cómo actuar si ya existen un proyecto o claves OAuth (IMPORTANTE):
        - Si ya existe un proyecto «CryptDrive - PlainDrive», «CryptDrive» (cryptdrive-*) o de la app hermana «PlainDrive» (plaindrive-*): antes de crear uno nuevo, revisa el selector de proyectos. Si encuentras alguno, NO crees uno nuevo ni lo borres por tu cuenta; pregúntame siempre:
          «Encontré el proyecto existente "<Nombre>" (ID: <ID>). Tanto para configurar un segundo PC, reemitir un JSON perdido o retomar la configuración, se recomienda reutilizar este proyecto (además ahorra tu cuota de proyectos). ¿Prefieres (1) reutilizar este proyecto para revisar la configuración y emitir una clave, o (2) crear un proyecto nuevo?»
          Si se reutiliza, verifica en orden los pasos 2–7 (API de Google Drive habilitada, Marca, estado de publicación no dejado en Pruebas, alcance https://www.googleapis.com/auth/drive) y completa automáticamente lo que falte (ofrece también actualizar el Nombre de la app en Desarrollo de la marca a «CryptDrive / PlainDrive» si lo deseo).
        - Si ya existe un cliente OAuth / se perdió el JSON / impacto de eliminarlo: Si ya hay un cliente OAuth de «Aplicación de escritorio» (como CryptDrive), NO lo elimines automáticamente. Explícame primero con claridad estos hechos y déjame elegir entre el Método A y el Método B:
          - El JSON perdido no se puede volver a descargar: Por diseño de Google Cloud, al cerrar el diálogo de creación ya no es posible volver a descargar el mismo JSON (el secreto queda enmascarado; un primer PC ya configurado mantiene sus datos localmente, pero para un segundo PC o re-registro hace falta emitir un nuevo JSON).
          - Impacto de eliminar un cliente OAuth: Tus archivos cifrados (.c9r), contraseña y clave de recuperación en Google Drive NUNCA se borran ni dejan de descifrarse (la clave OAuth es solo un pase de conexión). Sin embargo, eliminar el cliente invalida los tokens (invalid_client) en otros PC que usen esa clave antigua, obligando a registrar el nuevo JSON e iniciar sesión de nuevo allí.
          - Dos opciones (pídeme que elija):
            - Método A (Mantener el cliente existente y añadir uno nuevo — Recomendado): Dejar intacto el cliente actual y crear un cliente adicional de «Aplicación de escritorio» (p. ej., CryptDrive-2) para descargar un JSON nuevo sin desconectar otros PC.
            - Método B (Eliminar el cliente antiguo y emitir uno nuevo): Solo si deseo revocar una clave perdida o limpiar; eliminar el cliente anterior, crear uno nuevo de «Aplicación de escritorio» y descargar su JSON (tras confirmar que acepto re-registrar otros PC).
          - Nota: Si el cliente existente tiene un tipo incorrecto (como «Aplicación web»), fallará con redirect_uri_mismatch en CryptDrive; crea uno nuevo de tipo «Aplicación de escritorio».

        Estado final a configurar automáticamente de principio a fin:
        1. Proyecto: Si no existe ningún proyecto CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) ni PlainDrive (plaindrive-*) (o elijo crear uno nuevo), crea uno nuevo (nombre: CryptDrive - PlainDrive, ID sugerido: cryptdrive-plaindrive-<caracteres>). Deja la ubicación en «Sin organización» y NUNCA pulses el botón de prueba gratuita de $300.
        2. API: Habilita Google Drive API en «APIs y servicios» → «Biblioteca» (si aparece «Administrar», ya está habilitada).
        3. Marca (Branding) en «Google Auth Platform»: Nombre de la aplicación «CryptDrive / PlainDrive» (recomendado para reutilizar la misma clave JSON en ambas apps hermanas CryptDrive y PlainDrive con marca natural al iniciar sesión); en «Correo electrónico de asistencia al usuario» y «Información de contacto del desarrollador», selecciona o escribe el correo de la cuenta de Google conectada que figura en la consola. Página principal https://hinatamaxxx.github.io/CryptDrive/ , Política de privacidad https://hinatamaxxx.github.io/CryptDrive/privacy.html y Dominios autorizados hinatamaxxx.github.io , y guarda (necesario para activar «Publicar aplicación»).
        4. Público (Audience): Tipo de usuario «Externo (External)». Tras crearlo, en Estado de publicación pulsa «Publicar aplicación (Publish app)» → «Confirmar (Confirm)» para pasar a «En producción (In production)» (en Pruebas los tokens caducan a los 7 días y usuarios no listados reciben error 403; cámbialo también si un proyecto existente seguía en Pruebas). No envíes a verificación.
        5. Acceso a datos (alcances): Añade únicamente https://www.googleapis.com/auth/drive y guarda. No añadas ningún otro alcance.
        6. Cliente: Tipo «Aplicación de escritorio (Desktop app)», nombre «CryptDrive - PlainDrive» (o «CryptDrive / PlainDrive», o «CryptDrive-2» si añades junto a uno existente). Deja desmarcada «Usar este cliente para un agente impulsado por IA». Antes de cerrar el diálogo de creación (que oculta el secreto permanentemente), pulsa «Descargar JSON» y verifica que terminó de guardarse en Descargas antes de cerrar.
        7. No vincules cuenta de facturación ni método de pago, y no solicites aumento de cuota.

        Variaciones de consola y casos especiales:
        - Menús nuevos y clásicos: Tanto en «Google Auth Platform (Descripción general / Marca / Público / Acceso a datos / Clientes)» como en el menú clásico «APIs y servicios → Pantalla de consentimiento de OAuth / Credenciales», logra el mismo estado final (1–7).
        - Asistente inicial sin configurar: Si aún no está configurado, pulsa «Comenzar (Get started)» y completa nombre de la app, correo de soporte, público (Externo) y correo de contacto.
        - Límite de cuota de proyectos alcanzado: Si llegas al límite al crear un proyecto, consúltame si reutilizar o limpiar uno en desuso (NUNCA elimines proyectos activos o de otras apps).
        - Prohibido activar cobros o verificación: NUNCA pulses la prueba de $300, ni añadas tarjeta/facturación, ni pulses «Preparar para la verificación (Prepare for verification)» tras pasar a producción (el uso personal no requiere verificación ni pago).

        Reglas de ejecución:
        - Realiza automáticamente los pasos 1–7 de principio a fin en el navegador.
        - Detente para preguntarme SOLO en: confirmación inicial de la cuenta Google, decisión ante proyecto o cliente OAuth existente (reutilizar / añadir vs. eliminar y reemitir), inicio de sesión Google (contraseña / 2FA), aceptación inicial de los Términos de Google Cloud, restricciones de Workspace o cuota de proyectos, o si el navegador pide confirmar la descarga.
        - No termines en estado «Pruebas (Testing)» ni envíes la app a verificación.
        - Nunca imprimas ni pegues el ID de cliente ni el secreto de cliente en el chat o los registros.
        - Si cambió algún nombre de menú, no adivines: consulta primero https://developers.google.com/workspace/guides/create-credentials .
        - Al finalizar, entrega una lista confirmando los puntos 1–7 (incluyendo si se reutilizó un proyecto y si se añadió o eliminó/reemitió el cliente) y que la descarga del JSON finalizó.
        """;

    /// <summary><see cref="AiPrompt"/> in Brazilian Portuguese.</summary>
    public const string AiPromptPortuguese = """
        Configure automaticamente do início ao fim no navegador, no Google Cloud, a Google Drive API (cliente OAuth do tipo App para computador) para o CryptDrive (aplicativo Windows para cofres criptografados no Google Drive) e baixe o arquivo JSON da chave.

        Verificação inicial da conta:
        Primeiro abra o Console do Google Cloud (https://console.cloud.google.com/) no navegador e verifique o status de login.
        - Se não houver nenhuma Conta do Google conectada, peça que eu faça login com a conta em que desejo registrar a Google Drive API e aguarde.
        - Se já houver sessão ativa, verifique pelo ícone no canto superior direito qual Conta do Google está conectada (se houver várias contas logadas, confirme também se não trocou para um authuser indesejado), pergunte: “Posso configurar a Google Drive API para o CryptDrive nesta Conta do Google conectada (<e-mail>)?” e só comece após minha confirmação.
        - Se for uma conta organizacional Google Workspace (empresa/escola) em que “Externo (External)” não possa ser escolhido ou políticas bloqueiem a criação de projetos, não force: explique a restrição, recomende usar uma conta pessoal @gmail.com ou consultar o administrador e pare.

        Informações de referência do CryptDrive (se tiver acesso à web, verifique primeiro o guia atualizado https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html e priorize nomes de tela atualizados; caso contrário, siga apenas estas instruções):
        - Repositório oficial: https://github.com/hinatamaxxx/CryptDrive
        - Especificação para agentes IA (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Página do guia: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Especificação: o CryptDrive comunica-se diretamente com a Google Drive API sem software auxiliar. Crie um cliente OAuth “App para computador” (Público-alvo = Externo e Em produção, sem verificação nem faturamento; escopo = somente https://www.googleapis.com/auth/drive). Esta tarefa abrange apenas o cliente OAuth no Google Cloud e o download do JSON; não instale o CryptDrive.

        Como agir se já existirem projeto ou chaves OAuth (IMPORTANTE):
        - Se já existir um projeto "CryptDrive - PlainDrive", "CryptDrive" (cryptdrive-*) ou do app irmão "PlainDrive" (plaindrive-*): antes de criar um novo, verifique o seletor de projetos. Se encontrar algum, NÃO crie outro nem exclua por conta própria; sempre me pergunte:
          “Encontrei o projeto existente ‘<Nome do projeto>’ (ID: <ID>). Seja para configurar um 2º PC, reemitir um JSON perdido ou retomar o setup, recomenda-se reutilizar este projeto (também economiza sua cota de projetos). Você prefere (1) reutilizar este projeto para conferir os ajustes e emitir uma chave ou (2) criar um projeto novo?”
          Se reutilizar, verifique em ordem os itens 2–7 (Google Drive API ativada, Marca, status de publicação não deixado em Testes, escopo https://www.googleapis.com/auth/drive) e corrija automaticamente o que faltar (ofereça também atualizar o Nome do app no Branding para "CryptDrive / PlainDrive" se desejado).
        - Se já existir um cliente OAuth / JSON perdido / impacto de exclusão: Se já houver um cliente OAuth “App para computador” (como CryptDrive), NÃO o exclua automaticamente. Explique claramente os fatos e impactos abaixo e deixe-me escolher entre o Método A e o Método B:
          - JSON perdido não pode ser baixado novamente: Pela arquitetura do Google Cloud, após fechar a caixa de criação não é possível baixar o mesmo JSON outra vez (o segredo fica oculto; o 1º PC já configurado mantém sua configuração local, mas para um 2º PC ou recadastro é preciso emitir um novo JSON).
          - Impacto de excluir um cliente OAuth: Seus arquivos criptografados (.c9r), senha e chave de recuperação no Google Drive NUNCA são apagados nem ficam ilegíveis (a chave OAuth é apenas o passe de conexão). Porém, excluir o cliente antigo invalida os tokens (invalid_client) em outros PCs logados com ela, exigindo cadastrar o novo JSON e fazer login novamente neles.
          - Duas opções (peça-me para escolher):
            - Método A (Manter cliente existente e adicionar novo — Recomendado): Manter o cliente atual intacto e criar um novo cliente “App para computador” (ex.: CryptDrive-2) para baixar um JSON novo sem desconectar outros PCs.
            - Método B (Excluir cliente antigo e emitir novo): Somente se eu quiser revogar uma chave perdida ou organizar — excluir o cliente existente, criar um novo “App para computador” e baixar o JSON (após confirmar que aceito recadastrar outros PCs).
          - Nota: Se o cliente existente tiver o tipo errado (como “Aplicativo da Web”), falhará no CryptDrive com redirect_uri_mismatch; crie um novo do tipo “App para computador”.

        Estado final a configurar automaticamente do início ao fim:
        1. Projeto: Se não existir projeto CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) ou PlainDrive (plaindrive-*) (ou se eu escolher criar novo), crie um novo projeto (nome: CryptDrive - PlainDrive, ID sugerido: cryptdrive-plaindrive-<caracteres>). Mantenha o local como "Sem organização" e NUNCA clique no botão de teste gratuito de $300.
        2. API: Ative a Google Drive API em “APIs e serviços” → “Biblioteca” (se mostrar “Gerenciar”, já está ativada).
        3. Marca (Branding) no “Google Auth Platform”: Nome do app “CryptDrive / PlainDrive” (recomendado para reutilizar a mesma chave JSON nos dois apps irmãos CryptDrive e PlainDrive com marca natural no login); em “E-mail de suporte do usuário” e “Dados de contato do desenvolvedor”, selecione ou informe o e-mail da Conta do Google logada exibido no console. Página inicial https://hinatamaxxx.github.io/CryptDrive/ , Política de privacidade https://hinatamaxxx.github.io/CryptDrive/privacy.html e Domínios autorizados hinatamaxxx.github.io , e salve (obrigatório para liberar “Publicar aplicativo”).
        4. Público-alvo (Audience): Tipo de usuário “Externo (External)”. Depois, em Status de publicação clique em “Publicar aplicativo (Publish app)” → “Confirmar (Confirm)” para mudar para “Em produção (In production)” (em Testes os tokens expiram em 7 dias e usuários não listados recebem erro 403; mude também se um projeto existente estava em Testes). Não envie para verificação.
        5. Acesso a dados (escopos): Adicione somente https://www.googleapis.com/auth/drive e salve. Não adicione nenhum outro escopo.
        6. Cliente: Tipo “App para computador (Desktop app)”, nome “CryptDrive - PlainDrive” (ou “CryptDrive / PlainDrive”, ou “CryptDrive-2” ao adicionar junto a um existente). Deixe desmarcada “Usar este cliente para um agente com tecnologia de IA”. Antes de fechar a janela de criação (que oculta o segredo permanentemente), clique em “Fazer download do JSON” e confirme que foi salvo em Downloads antes de fechar.
        7. Não vincule conta de faturamento (cartão/pagamento) e não solicite aumento de cota.

        Variações de console e casos especiais:
        - Menus novo e clássico: Tanto no novo “Google Auth Platform (Visão geral / Marca / Público-alvo / Acesso a dados / Clientes)” quanto no clássico “APIs e serviços → Tela de permissão OAuth / Credenciais”, entregue o mesmo estado final (1–7).
        - Assistente inicial não configurado: Se ainda não configurado, clique em “Começar (Get started)” e preencha nome do app, e-mail de suporte, público (Externo) e e-mail de contato.
        - Cota de criação de projetos atingida: Se bater o limite de projetos, consulte-me se devo reutilizar ou limpar um projeto sem uso (NUNCA exclua projetos ativos ou de outros apps).
        - Proibido acionar cobrança ou verificação: NUNCA clique na avaliação de US$ 300, nem cadastre cartão/faturamento, nem clique em “Preparar para verificação (Prepare for verification)” após mudar para produção (uso pessoal não exige verificação nem pagamento).

        Regras de condução:
        - Execute os passos 1–7 automaticamente do início ao fim no navegador.
        - Pare para me consultar APENAS em: confirmação inicial da Conta do Google, decisão quando houver projeto ou cliente OAuth existente (reutilizar / adicionar vs. excluir e reemitir), login Google (senha / 2FA), aceite inicial dos Termos do Google Cloud, restrições Workspace / limite de projetos, ou se o navegador pedir confirmação de download.
        - Não encerre no status “Testes (Testing)” nem envie o app para verificação.
        - Nunca exiba nem cole o ID do cliente ou o segredo do cliente no chat ou em logs.
        - Se algum nome de tela mudou, não adivinhe: consulte primeiro https://developers.google.com/workspace/guides/create-credentials .
        - Ao concluir, apresente uma lista confirmando os itens 1–7 (informando se um projeto existente foi reutilizado e se o cliente foi adicionado ou excluído/reemitido) e que o download do JSON terminou.
        """;

    /// <summary><see cref="AiPrompt"/> in French.</summary>
    public const string AiPromptFrench = """
        Veuillez configurer automatiquement de bout en bout dans le navigateur l’API Google Drive (client OAuth de type Application de bureau) dans Google Cloud pour CryptDrive (application Windows pour coffres chiffrés sur Google Drive) et télécharger le fichier JSON de la clé.

        Vérification initiale du compte :
        Ouvrez d’abord la console Google Cloud (https://console.cloud.google.com/) dans le navigateur et vérifiez l’état de connexion.
        - Si aucun compte Google n’est connecté, demandez-moi de me connecter au compte Google souhaité pour l’API Google Drive et attendez que j’aie terminé.
        - Si un compte est déjà connecté, vérifiez via l’icône en haut à droite le compte actif (en cas de multi-comptes, vérifiez aussi qu’un mauvais authuser n’est pas sélectionné), demandez-moi : « Puis-je configurer l’API Google Drive pour CryptDrive sur ce compte Google actuellement connecté (<adresse e-mail>) ? » et ne commencez qu’après ma confirmation.
        - S’il s’agit d’un compte d’organisation Google Workspace (entreprise/école) où « Externe (External) » est indisponible ou où la création de projet est bloquée par la stratégie, ne forcez pas : expliquez la limite, recommandez un compte personnel @gmail.com ou l’administrateur, puis arrêtez.

        Références CryptDrive (si vous avez accès au Web, vérifiez d’abord le guide à jour https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html et privilégiez les intitulés récents ; sinon suivez uniquement les instructions ci-dessous) :
        - Dépôt officiel : https://github.com/hinatamaxxx/CryptDrive
        - Spécification pour agents IA (AGENTS.md) : https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Page du guide : https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Spécification : CryptDrive communique directement avec l’API Google Drive sans logiciel tiers. Créez un client OAuth « Application de bureau » (Audience = Externe et En production, sans validation ni facturation ; champ d’application = uniquement https://www.googleapis.com/auth/drive). Cette tâche couvre uniquement le client OAuth dans Google Cloud et le téléchargement du JSON ; n’installez pas CryptDrive.

        Gestion d’un projet ou d’une clé OAuth déjà existants (IMPORTANT) :
        - Si un projet « CryptDrive - PlainDrive », « CryptDrive » (cryptdrive-*) ou de l’app sœur « PlainDrive » (plaindrive-*) existe déjà : avant d’en créer un nouveau, vérifiez le sélecteur de projets. S’il en existe un, ne créez pas de nouveau projet et ne supprimez rien sans mon accord ; demandez-moi toujours :
          « Le projet existant “<Nom du projet>” (ID : <ID>) a été trouvé. Pour un 2e PC, une réémission après perte du JSON ou une reprise, il est recommandé de réutiliser ce projet (cela préserve aussi votre quota de projets). Souhaitez-vous (1) réutiliser ce projet existant pour vérifier les réglages et émettre une clé, ou (2) créer un nouveau projet ? »
          En cas de réutilisation, vérifiez dans l’ordre les étapes 2 à 7 (API Google Drive activée, Branding, statut publié et non laissé en Test, scope https://www.googleapis.com/auth/drive) et complétez automatiquement tout élément manquant (proposez aussi de mettre à jour le nom de l’application dans Branding vers « CryptDrive / PlainDrive » si souhaité).
        - Si un client OAuth existe déjà / perte du JSON / impact d’une suppression : Si un client OAuth « Application de bureau » (ex. CryptDrive) existe déjà, NE le supprimez pas automatiquement. Expliquez clairement les faits suivants puis laissez-moi choisir entre la Méthode A et la Méthode B :
          - Impossible de retélécharger un JSON perdu : Par conception dans Google Cloud, une fois la boîte de création fermée, le même JSON (secret existant) ne peut plus être téléchargé (un 1er PC déjà configuré conserve sa copie locale, mais un 2e PC ou une réinscription nécessite un nouveau JSON).
          - Impact de la suppression d’un client OAuth : Vos fichiers chiffrés (.c9r), votre mot de passe et votre clé de récupération sur Google Drive ne sont JAMAIS supprimés ni rendus illisibles (la clé OAuth sert uniquement de laissez-passer de connexion). En revanche, supprimer l’ancien client révoque les jetons (invalid_client) des autres PC qui l’utilisent, obligeant à réimporter le nouveau JSON et à se reconnecter dessus.
          - Deux options (laissez-moi choisir) :
            - Méthode A (Conserver le client existant et en ajouter un nouveau — Recommandée) : Laisser le client actuel intact et créer un client « Application de bureau » supplémentaire (ex. CryptDrive-2) pour télécharger un nouveau JSON sans déconnecter les autres PC.
            - Méthode B (Supprimer l’ancien client et en réémettre un) : Uniquement si je veux révoquer une clé perdue ou faire du ménage — supprimer le client existant, créer un nouveau client « Application de bureau » et télécharger le JSON (après mon accord sur la réinscription des autres PC).
          - Remarque : Si le client existant a un mauvais type (ex. « Application Web »), CryptDrive échouera avec redirect_uri_mismatch ; créez un nouveau client « Application de bureau ».

        État final à configurer automatiquement de bout en bout :
        1. Projet : S’il n’existe aucun projet CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) ou PlainDrive (plaindrive-*) (ou si je choisis d’en créer un nouveau), créez un nouveau projet (nom : CryptDrive - PlainDrive, ID suggéré : cryptdrive-plaindrive-<caractères>). Laissez l’emplacement sur « Aucune organisation » et ne cliquez JAMAIS sur le bouton d’essai gratuit de 300 $.
        2. API : Activez l’API Google Drive sous « API et services » → « Bibliothèque » (si « Gérer » s’affiche, elle est déjà activée).
        3. Branding sous « Google Auth Platform » : Nom de l’application « CryptDrive / PlainDrive » (recommandé pour réutiliser la même clé JSON sur les deux apps sœurs CryptDrive et PlainDrive avec un affichage naturel à la connexion) ; pour « Adresse e-mail d’assistance utilisateur » et « Coordonnées du développeur », sélectionnez ou saisissez l’e-mail du compte Google connecté affiché dans la console. Page d’accueil https://hinatamaxxx.github.io/CryptDrive/ , Politique de confidentialité https://hinatamaxxx.github.io/CryptDrive/privacy.html et Domaines autorisés hinatamaxxx.github.io , puis enregistrez (requis pour activer « Publier l’application »).
        4. Audience : Type d’utilisateur « Externe (External) ». Ensuite, sous État de publication, cliquez sur « Publier l’application (Publish app) » → « Confirmer (Confirm) » pour passer « En production (In production) » (en mode Test les jetons expirent au bout de 7 jours et les utilisateurs non listés ont une erreur 403 ; basculez aussi si un projet existant était resté en Test). Ne demandez aucune validation.
        5. Accès aux données (champs d’application) : Ajoutez uniquement https://www.googleapis.com/auth/drive et enregistrez. N’ajoutez aucun autre champ.
        6. Client : Type « Application de bureau (Desktop app) », nom « CryptDrive - PlainDrive » (ou « CryptDrive / PlainDrive », ou « CryptDrive-2 » si ajouté à côté d’un existant). Laissez décochée « Utiliser ce client pour un agent basé sur l’IA ». Avant de fermer la boîte de création (qui masque ensuite le secret), cliquez sur « Télécharger le fichier JSON » et vérifiez l’enregistrement dans Téléchargements avant de fermer.
        7. N’associez aucun compte de facturation (paiement/carte) et ne demandez aucune hausse de quota.

        Gestion des variantes de console et cas particuliers :
        - Nouveaux et anciens menus : Que le menu affiche la nouvelle « Google Auth Platform (Présentation / Branding / Audience / Accès aux données / Clients) » ou l’ancien « API et services → Écran d’autorisation OAuth / Identifiants », atteignez exactement le même état final (1–7).
        - Assistant initial non configuré : Si non encore configuré, cliquez sur « Premiers pas (Get started) » et renseignez nom, e-mail d’assistance, audience (Externe) et e-mail de contact.
        - Quota de projets atteint : En cas de limite de création de projet, consultez-moi pour réutiliser ou nettoyer un projet inutilisé (NE supprimez JAMAIS des projets actifs ou d’autres apps).
        - Aucune facturation ni validation : NE cliquez JAMAIS sur l’essai de 300 $, sur l’ajout d’une carte/facturation, ni sur « Préparer la validation (Prepare for verification) » après passage en production (usage personnel sans validation ni paiement).

        Règles de conduite :
        - Exécutez automatiquement les étapes 1–7 de bout en bout dans le navigateur.
        - Ne m’interrogez QUE pour : la confirmation initiale du compte Google, le choix face à un projet ou client OAuth existant (réutiliser / ajouter vs supprimer et réémettre), la connexion Google (mot de passe / 2FA), l’acceptation initiale des conditions Google Cloud, les restrictions Workspace ou limites de quota, ou si le navigateur demande confirmation pour télécharger.
        - Ne terminez pas en état « Test (Testing) » et ne soumettez pas l’application à la validation.
        - N’affichez jamais l’ID client ni le secret client dans le chat ou les journaux.
        - Si un intitulé a changé, ne devinez pas : consultez d’abord https://developers.google.com/workspace/guides/create-credentials .
        - Une fois terminé, fournissez une liste confirmant les points 1–7 (en précisant si un projet a été réutilisé et si un client a été ajouté ou supprimé/réémis) ainsi que la fin du téléchargement du fichier JSON.
        """;

    /// <summary><see cref="AiPrompt"/> in Indonesian.</summary>
    public const string AiPromptIndonesian = """
        Tolong siapkan Google Drive API (klien OAuth aplikasi Desktop) secara otomatis dari awal hingga akhir di browser pada Google Cloud untuk CryptDrive (aplikasi Windows untuk brankas terenkripsi di Google Drive), lalu unduh file kunci JSON-nya.

        Pemeriksaan akun di awal:
        Buka Google Cloud Console (https://console.cloud.google.com/) di browser terlebih dahulu dan periksa status login.
        - Jika belum masuk ke akun Google, minta saya masuk dengan akun Google yang ingin didaftarkan untuk Google Drive API dan tunggu sampai saya selesai.
        - Jika sudah masuk, periksa ikon akun di kanan atas untuk memastikan akun Google yang aktif (jika beberapa akun masuk bersamaan, pastikan juga tidak berpindah ke authuser yang keliru), lalu tanyakan kepada saya: "Apakah boleh menyiapkan Google Drive API untuk CryptDrive menggunakan akun Google yang sedang masuk ini (<email>)?" dan mulai hanya setelah saya menyetujui.
        - Jika ini akun organisasi Google Workspace (kantor/sekolah) yang tidak dapat memilih "Eksternal (External)" atau pembuatan proyek dibatasi kebijakan organisasi, jangan dipaksakan; jelaskan batasannya, sarankan memakai akun @gmail.com pribadi atau menghubungi admin organisasi, lalu berhenti.

        Informasi referensi CryptDrive (jika bisa mengakses web, periksa dulu panduan terbaru https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html dan utamakan nama menu terbaru; jika tidak bisa diakses, selesaikan hanya dengan instruksi dalam prompt ini):
        - Repositori resmi: https://github.com/hinatamaxxx/CryptDrive
        - Spesifikasi setup agen AI (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Halaman panduan: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Spesifikasi: CryptDrive berkomunikasi langsung dengan Google Drive API tanpa aplikasi perantara. Buat klien OAuth "Aplikasi desktop" (Audiens = Eksternal & Dalam produksi, tanpa verifikasi dan tanpa penagihan, cakupan/scope = hanya https://www.googleapis.com/auth/drive). Tugas ini hanya menyiapkan klien OAuth di Google Cloud dan mengunduh JSON-nya; jangan pasang CryptDrive.

        Penanganan proyek atau kunci OAuth yang sudah ada (PENTING):
        - Jika proyek "CryptDrive - PlainDrive", "CryptDrive" (cryptdrive-*), atau aplikasi saudara "PlainDrive" (plaindrive-*) sudah ada: sebelum membuat proyek baru, periksa pemilih proyek terlebih dahulu. Jika ditemukan, JANGAN membuat proyek baru atau menghapusnya sendiri—selalu tanyakan kepada saya:
          "Ditemukan proyek yang sudah ada '<Nama Proyek>' (ID: <ID Proyek>). Baik untuk setelan PC ke-2, menerbitkan ulang JSON yang hilang, maupun melanjutkan setelan, disarankan memakai ulang proyek ini (juga menghemat kuota proyek). Apakah Anda ingin (1) memakai ulang proyek ini untuk memeriksa setelan & menerbitkan kunci, atau (2) membuat proyek baru?"
          Jika memakai ulang proyek yang ada, periksa poin 2–7 secara berurutan (Google Drive API aktif, Branding, status publikasi tidak tertinggal di Pengujian, cakupan https://www.googleapis.com/auth/drive) dan lengkapi yang kurang secara otomatis (tawarkan juga untuk memperbarui Nama aplikasi di Branding menjadi "CryptDrive / PlainDrive" jika diinginkan).
        - Jika klien OAuth sudah ada / JSON hilang / dampak penghapusan kunci: Jika sudah ada klien OAuth "Aplikasi desktop" (seperti CryptDrive), JANGAN langsung menghapusnya. Jelaskan fakta dan dampaknya dengan jelas lalu minta saya memilih Metode A atau B:
          - JSON yang hilang tidak bisa diunduh ulang: Sesuai mekanisme Google Cloud, setelah dialog pembuatan ditutup, JSON yang sama (rahasia klien lama) tidak dapat diunduh lagi (PC pertama yang sudah terkonfigurasi tetap menyimpan salinannya secara lokal, tetapi PC baru atau pendaftaran ulang memerlukan JSON baru).
          - Dampak menghapus klien OAuth: File brankas terenkripsi (.c9r), kata sandi, dan kunci pemulihan di Google Drive TIDAK PERNAH terhapus atau gagal didekripsi (kunci OAuth hanyalah kartu akses koneksi). Namun menghapus klien lama membuat token di PC lain menjadi tidak valid (invalid_client), sehingga PC lain harus mendaftarkan JSON baru dan login ulang.
          - Dua pilihan (minta saya memilih):
            - Metode A (Pertahankan klien lama & tambahkan baru — Disarankan): Biarkan klien yang ada dan buat klien "Aplikasi desktop" tambahan (mis. CryptDrive-2) lalu unduh JSON baru tanpa memutus login PC lain.
            - Metode B (Hapus klien lama & terbitkan baru): Hanya jika saya ingin mencabut kunci yang hilang atau merapikan—hapus klien lama lalu buat klien "Aplikasi desktop" baru dan unduh JSON-nya (setelah saya menyetujui bahwa PC lain perlu mendaftar ulang).
          - Catatan: Jika klien yang ada bertipe salah (seperti "Aplikasi web"), CryptDrive akan gagal dengan redirect_uri_mismatch; buat klien baru bertipe "Aplikasi desktop".

        Kondisi akhir yang harus disiapkan otomatis dari awal sampai akhir:
        1. Proyek: Jika belum ada proyek CryptDrive - PlainDrive, CryptDrive (cryptdrive-*), atau PlainDrive (plaindrive-*) (atau saya memilih buat baru), buat proyek baru (nama: CryptDrive - PlainDrive, saran ID: cryptdrive-plaindrive-<huruf-angka>). Biarkan Lokasi di "Tidak ada organisasi" dan JANGAN PERNAH klik tombol uji coba gratis $300.
        2. API: Aktifkan Google Drive API di "API & Layanan" → "Perpustakaan" (jika pada proyek lama sudah tampil "Kelola", berarti sudah aktif).
        3. Branding di "Google Auth Platform": Nama aplikasi "CryptDrive / PlainDrive" (disarankan agar kunci JSON OAuth yang sama dapat dipakai bersama di aplikasi saudara CryptDrive dan PlainDrive dengan tampilan login alami); pada "Email dukungan pengguna" dan "Info kontak developer", pilih atau masukkan email akun Google yang sedang masuk di dropdown/layar konsol. Beranda https://hinatamaxxx.github.io/CryptDrive/ , Kebijakan privasi https://hinatamaxxx.github.io/CryptDrive/privacy.html , dan Domain resmi hinatamaxxx.github.io , lalu simpan (wajib agar "Publikasikan aplikasi" aktif).
        4. Audiens (Audience): Jenis pengguna "Eksternal (External)". Setelah dibuat, pada Status publikasi klik "Publikasikan aplikasi (Publish app)" → "Konfirmasi (Confirm)" untuk beralih ke "Dalam produksi (In production)" (jika tetap Pengujian, token kedaluwarsa 7 hari dan pengguna non-daftar terkena error 403; ubah juga jika proyek lama masih Pengujian). Jangan ajukan verifikasi.
        5. Akses data (cakupan): Tambahkan hanya https://www.googleapis.com/auth/drive lalu simpan. Jangan tambah cakupan lain.
        6. Klien: Tipe "Aplikasi desktop (Desktop app)", nama "CryptDrive - PlainDrive" (atau "CryptDrive / PlainDrive", atau "CryptDrive-2" bila menambah di samping klien lama). Jangan centang "Gunakan klien ini untuk agen berbasis AI". Karena menutup dialog menyembunyikan rahasia secara permanen, wajib klik "Download JSON" sebelum menutup dan pastikan file selesai tersimpan di Downloads sebelum menutup dialog.
        7. Jangan tautkan akun penagihan (kartu/pembayaran) dan jangan ajukan kenaikan kuota.

        Penanganan variasi konsol & kondisi khusus:
        - Menu baru & lama: Baik menu kiri menampilkan "Google Auth Platform (Ringkasan / Branding / Audiens / Akses data / Klien)" maupun menu lama "API & Layanan → Layar izin OAuth / Kredensial", wujudkan kondisi akhir (1–7) yang sama.
        - Wizard awal belum dikonfigurasi: Jika belum diatur, klik "Mulai (Get started)" lalu isi nama aplikasi, email dukungan, audiens (Eksternal), dan email kontak untuk lanjut.
        - Kuota pembuatan proyek tercapai: Jika pembuatan proyek mentok batas kuota, diskusikan dengan saya untuk memakai ulang atau membersihkan proyek tak terpakai (JANGAN PERNAH hapus proyek aktif atau aplikasi lain).
        - Larangan memicu penagihan/verifikasi: JANGAN PERNAH klik uji coba gratis $300, menambah penagihan/kartu kredit, atau menekan "Siapkan untuk verifikasi (Prepare for verification)" setelah beralih ke produksi (penggunaan pribadi tidak butuh verifikasi maupun pembayaran).

        Aturan pelaksanaan:
        - Jalankan langkah 1–7 secara otomatis dari awal sampai akhir di browser.
        - Berhenti dan tanya saya HANYA untuk: konfirmasi akun Google di awal, pilihan saat proyek/klien OAuth sudah ada (pakai ulang / tambah baru vs hapus & terbitkan ulang), login Google (sandi / 2FA), persetujuan awal Ketentuan Layanan Google Cloud, pembatasan Workspace / batas kuota proyek, atau jika browser meminta konfirmasi unduhan.
        - Jangan akhiri saat status masih "Pengujian (Testing)" dan jangan kirim aplikasi untuk verifikasi.
        - Jangan pernah mencetak atau menempelkan Client ID maupun Client Secret ke chat atau log.
        - Jika nama layar/menu berubah, jangan menebak—periksa dulu dokumentasi resmi Google (https://developers.google.com/workspace/guides/create-credentials).
        - Setelah selesai, laporkan daftar centang konfirmasi poin 1–7 (termasuk apakah proyek lama dipakai ulang serta apakah klien ditambahkan atau dihapus/diterbitkan ulang) dan bahwa unduhan file JSON selesai.
        """;

    /// <summary><see cref="AiPrompt"/> in Thai.</summary>
    public const string AiPromptThai = """
        โปรดตั้งค่า Google Drive API (ไคลเอ็นต์ OAuth สำหรับแอปเดสก์ท็อป) บน Google Cloud ให้โดยอัตโนมัติตั้งแต่ต้นจนจบผ่านเบราว์เซอร์สำหรับ CryptDrive (แอป Windows สำหรับตู้นิรภัยเข้ารหัสบน Google Drive) แล้วดาวน์โหลดไฟล์คีย์ JSON

        การตรวจสอบบัญชีก่อนเริ่ม:
        เปิด Google Cloud Console (https://console.cloud.google.com/) ในเบราว์เซอร์ก่อนแล้วตรวจสถานะการลงชื่อเข้าใช้
        - หากยังไม่ได้ลงชื่อเข้าใช้ Google ให้แจ้งผมลงชื่อเข้าใช้ด้วยบัญชี Google ที่ต้องการลงทะเบียน Google Drive API แล้วรอจนเสร็จ
        - หากลงชื่อเข้าใช้อยู่แล้ว ให้ตรวจไอคอนบัญชีมุมขวาบนเพื่อระบุบัญชี Google ที่ใช้อยู่ (หากลงชื่อเข้าใช้หลายบัญชี ให้ตรวจด้วยว่าไม่ได้สลับไปที่ authuser อื่นโดยไม่ตั้งใจ) แล้วถามผมว่า “ต้องการตั้งค่า Google Drive API สำหรับ CryptDrive ด้วยบัญชี Google ที่ลงชื่อเข้าใช้อยู่นี้ (<อีเมล>) ใช่ไหม?” และเริ่มทำหลังผมยืนยันแล้วเท่านั้น
        - หากเป็นบัญชีองค์กร Google Workspace (บริษัท/โรงเรียน) ที่เลือก “ภายนอก (External)” ไม่ได้ หรือนโยบายองค์กรจำกัดการสร้างโปรเจกต์ อย่าฝืนทำต่อ ให้แจ้งข้อจำกัด แนะนำให้ใช้บัญชี @gmail.com ส่วนตัวหรือติดต่อผู้ดูแลระบบ แล้วหยุดการทำงาน

        ข้อมูลอ้างอิงของ CryptDrive (หากเข้าเว็บได้ ให้ตรวจคู่มือล่าสุดที่ https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html ก่อนและยึดชื่อเมนูที่อัปเดตเป็นหลัก หากเปิดไม่ได้ให้ทำตามคำสั่งในพรอมต์นี้ทั้งหมด):
        - คลังโค้ดทางการ: https://github.com/hinatamaxxx/CryptDrive
        - ข้อมูลจำเพาะสำหรับ AI (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - หน้าคู่มือตั้งค่า: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - ข้อกำหนด: CryptDrive สื่อสารกับ Google Drive API โดยตรงโดยไม่ผ่านซอฟต์แวร์เสริม สร้างไคลเอ็นต์ OAuth แบบ “แอปเดสก์ท็อป” (กลุ่มเป้าหมาย = ภายนอก และใช้งานจริง/In production ไม่ต้องส่งตรวจสอบ ไม่ต้องผูกการชำระเงิน ขอบเขต = https://www.googleapis.com/auth/drive เท่านั้น) งานนี้จบที่การสร้างไคลเอ็นต์ OAuth และดาวน์โหลด JSON ไม่ต้องติดตั้งตัวแอป CryptDrive

        การจัดการเมื่อพบโปรเจกต์หรือคีย์ OAuth เดิม (สำคัญ):
        - หากมีโปรเจกต์ “CryptDrive - PlainDrive”, “CryptDrive” (cryptdrive-*) หรือแอปพี่น้อง “PlainDrive” (plaindrive-*) อยู่แล้ว: ก่อนสร้างโปรเจกต์ใหม่ ให้ตรวจสอบรายการเลือกโปรเจกต์ก่อน หากพบแล้ว ห้ามสร้างใหม่หรือลบทิ้งเอง ให้ถามผมเสมอว่า:
          “พบโปรเจกต์เดิมชื่อ ‘<ชื่อโปรเจกต์>’ (ID: <รหัสโปรเจกต์>) ไม่ว่าจะเป็นการตั้งค่าพีซีเครื่องที่ 2 การออกไฟล์ JSON ใหม่เพราะทำหาย หรือทำต่อจากเดิม แนะนำให้ใช้โปรเจกต์เดิมนี้ต่อ (ช่วยประหยัดโควต้าโปรเจกต์ด้วย) คุณต้องการ (1) ใช้โปรเจกต์เดิมนี้เพื่อตรวจการตั้งค่าและออกคีย์ หรือ (2) สร้างโปรเจกต์ใหม่?”
          หากใช้โปรเจกต์เดิม ให้ตรวจรายการ 2–7 ตามลำดับ (เปิด Google Drive API, แบรนด์, สถานะเผยแพร่ที่ไม่ค้างอยู่โหมดทดสอบ, ขอบเขต https://www.googleapis.com/auth/drive) แล้วเติมส่วนที่ขาดหรือยังไม่เผยแพร่ให้โดยอัตโนมัติ (และเสนอให้อัปเดตชื่อแอปในหน้าการสร้างแบรนด์เป็น “CryptDrive / PlainDrive” หากต้องการ)
        - หากมีไคลเอ็นต์ OAuth อยู่แล้ว / ทำไฟล์ JSON หาย / ผลกระทบเมื่อลบคีย์: หากในโปรเจกต์มีไคลเอ็นต์ OAuth แบบ “แอปเดสก์ท็อป” (เช่น CryptDrive) อยู่แล้ว ห้ามลบอัตโนมัติ ให้อธิบายข้อเท็จจริงและผลกระทบด้านล่างให้ชัดเจนแล้วให้ผมเลือกวิธี A หรือ B:
          - ทำ JSON หายจะดาวน์โหลดซ้ำไม่ได้: ตามข้อกำหนดของ Google Cloud เมื่อปิดกล่องหลังสร้างแล้วจะดาวน์โหลด JSON เดิม (client secret เดิม) ซ้ำไม่ได้ (พีซีเครื่องแรกที่ตั้งค่าไว้แล้วยังเก็บค่าไว้ในเครื่อง แต่หากใช้กับเครื่องใหม่หรือลงทะเบียนใหม่ต้องออก JSON ใหม่)
          - ผลกระทบเมื่อลบไคลเอ็นต์ OAuth: ไฟล์ตู้นิรภัยเข้ารหัส (.c9r) รหัสผ่าน และคีย์กู้คืนบน Google Drive จะไม่ถูกลบหรือถอดรหัสไม่ได้เด็ดขาด (คีย์ OAuth เป็นเพียงบัตรผ่านเชื่อมต่อ) แต่การลบไคลเอ็นต์เดิมจะทำให้โทเค็นของพีซีเครื่องอื่นที่ใช้คีย์เก่านั้นหมดอายุ (invalid_client) และต้องนำเข้า JSON ใหม่และลงชื่อเข้าใช้ใหม่บนเครื่องเหล่านั้น
          - 2 ทางเลือก (ให้ผมเลือก):
            - วิธี A (คงไคลเอ็นต์เดิมไว้แล้วเพิ่มอันใหม่ — แนะนำ): ไม่ลบไคลเอ็นต์เดิม แต่สร้างไคลเอ็นต์ “แอปเดสก์ท็อป” เพิ่ม (เช่น CryptDrive-2) แล้วดาวน์โหลด JSON ใหม่ โดยไม่ตัดการเชื่อมต่อของพีซีเครื่องอื่น
            - วิธี B (ลบไคลเอ็นต์เดิมแล้วออกใหม่): ใช้เฉพาะเมื่อต้องการยกเลิกคีย์ที่ทำหายหรือจัดระเบียบ โดยลบอันเดิมแล้วสร้างไคลเอ็นต์ “แอปเดสก์ท็อป” ใหม่และดาวน์โหลด JSON (หลังผมรับทราบว่าพีซีเครื่องอื่นต้องลงทะเบียนใหม่)
          - หมายเหตุ: หากไคลเอ็นต์เดิมตั้งประเภทผิด (เช่น “เว็บแอปพลิเคชัน”) CryptDrive จะเกิดข้อผิดพลาด redirect_uri_mismatch ให้สร้างไคลเอ็นต์ใหม่ประเภท “แอปเดสก์ท็อป”

        สถานะปลายทางที่ต้องตั้งค่าอัตโนมัติตั้งแต่ต้นจนจบ:
        1. โปรเจกต์: หากไม่มีโปรเจกต์ CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) หรือ PlainDrive (plaindrive-*) เดิม (หรือผมเลือกสร้างใหม่) ให้สร้างโปรเจกต์ใหม่ (ชื่อ: CryptDrive - PlainDrive, ID แนะนำ: cryptdrive-plaindrive-<ตัวอักษรและตัวเลข>) คงตำแหน่งเป็น “ไม่มีองค์กร” และห้ามกดปุ่มทดลองใช้ฟรี $300 เด็ดขาด
        2. API: เปิดใช้ Google Drive API ใน “API และบริการ” → “ไลบรารี” (หากโปรเจกต์เดิมขึ้นว่า “จัดการ” แสดงว่าเปิดแล้ว)
        3. การสร้างแบรนด์ (Branding) ใน “Google Auth Platform”: ชื่อแอป “CryptDrive / PlainDrive” (แนะนำเพื่อให้ใช้ไฟล์ JSON OAuth เดียวกันได้ทั้ง CryptDrive และแอปพี่น้อง PlainDrive ด้วยชื่อหน้าจอลงชื่อเข้าใช้ที่เหมาะสม); ช่อง “อีเมลฝ่ายสนับสนุนผู้ใช้” และ “ข้อมูลติดต่อนักพัฒนาซอฟต์แวร์” ให้เลือกหรือกรอกอีเมลบัญชี Google ที่กำลังลงชื่อเข้าใช้ตามที่แสดงในคอนโซล หน้าแรก https://hinatamaxxx.github.io/CryptDrive/ , นโยบายความเป็นส่วนตัว https://hinatamaxxx.github.io/CryptDrive/privacy.html และโดเมนที่ได้รับอนุญาต hinatamaxxx.github.io แล้วบันทึก (จำเป็นเพื่อให้กด “เผยแพร่แอป” ได้)
        4. กลุ่มเป้าหมาย (Audience): ประเภทผู้ใช้ “ภายนอก (External)” หลังสร้างแล้วในสถานะการเผยแพร่ให้กด “เผยแพร่แอป (Publish app)” → “ยืนยัน (Confirm)” เพื่อเปลี่ยนเป็น “ใช้งานจริง (In production)” (หากค้างอยู่โหมดทดสอบ โทเค็นจะหมดอายุใน 7 วันและผู้ใช้ที่ไม่ได้เพิ่มชื่อจะเจอ error 403; หากโปรเจกต์เดิมยังเป็นโหมดทดสอบก็ต้องเปลี่ยนเช่นกัน) ห้ามส่งตรวจสอบยืนยัน
        5. การเข้าถึงข้อมูล (ขอบเขต): เพิ่มเฉพาะ https://www.googleapis.com/auth/drive แล้วบันทึก ห้ามเพิ่มขอบเขตอื่น
        6. ไคลเอ็นต์: ประเภท “แอปเดสก์ท็อป (Desktop app)” ชื่อ “CryptDrive - PlainDrive” (หรือ “CryptDrive / PlainDrive” หรือ “CryptDrive-2” เมื่อเพิ่มคู่กับของเดิม) ไม่ต้องติ๊ก “ใช้ไคลเอ็นต์นี้สำหรับเอเจนต์ที่ขับเคลื่อนด้วย AI” เมื่อปิดหน้าต่างสร้างแล้วรหัสลับจะถูกซ่อนถาวร จึงต้องกด “ดาวน์โหลด JSON” ก่อนปิดและตรวจว่าไฟล์บันทึกในโฟลเดอร์ Downloads เรียบร้อยแล้ว
        7. ไม่ผูกบัญชีการเรียกเก็บเงิน (บัตรเครดิต/วิธีชำระเงิน) และไม่ขอเพิ่มโควต้า

        การรับมือความต่างของคอนโซลและข้อยกเว้น:
        - รองรับทั้งเมนูใหม่และเก่า: ไม่ว่าเมนูซ้ายจะเป็นแบบใหม่ “Google Auth Platform (ภาพรวม / การสร้างแบรนด์ / กลุ่มเป้าหมาย / การเข้าถึงข้อมูล / ไคลเอ็นต์)” หรือแบบเดิม “API และบริการ → หน้าจอขอความยินยอม OAuth / ข้อมูลเข้าสู่ระบบ” ให้จัดทำให้ได้สถานะปลายทาง (1–7) เหมือนกัน
        - วิซาร์ดเริ่มต้นที่ยังไม่ตั้งค่า: หากยังไม่เริ่มตั้งค่า ให้กด “เริ่มต้นใช้งาน (Get started)” กรอกชื่อแอป อีเมลฝ่ายสนับสนุน กลุ่มเป้าหมาย (ภายนอก) และอีเมลติดต่อเพื่อดำเนินการต่อ
        - เมื่อเต็มโควต้าจำนวนโปรเจกต์: หากสร้างโปรเจกต์ใหม่ไม่ได้เพราะถึงขีดจำกัด ให้ปรึกษาผมว่าจะใช้โปรเจกต์ที่ไม่ได้ใช้ต่อหรือจัดการอย่างไร (ห้ามลบโปรเจกต์ของแอปอื่นหรือที่ใช้งานอยู่เด็ดขาด)
        - ห้ามกดเรียกเก็บเงินหรือส่งตรวจสอบ: ห้ามกดปุ่มทดลองใช้ฟรี $300, การผูกบัญชีการเรียกเก็บเงิน/บัตรเครดิต หรือปุ่ม “เตรียมพร้อมสำหรับการยืนยัน (Prepare for verification)” หลังเปลี่ยนเป็นใช้งานจริง (การใช้งานส่วนตัวไม่ต้องตรวจสอบและไม่มีค่าใช้จ่าย)

        ข้อตกลงในการทำงาน:
        - ดำเนินการขั้นตอน 1–7 บนเบราว์เซอร์โดยอัตโนมัติตั้งแต่ต้นจนจบ
        - หยุดถามผมเฉพาะเมื่อ: ยืนยันบัญชี Google ตอนเริ่ม, ตัดสินใจเมื่อพบโปรเจกต์/ไคลเอ็นต์ OAuth เดิม (ใช้ซ้ำ/เพิ่มใหม่ หรือ ลบแล้วออกใหม่), ลงชื่อเข้าใช้ Google (รหัสผ่าน/2FA), ยอมรับข้อกำหนด Google Cloud ครั้งแรก, ติดข้อจำกัด Workspace หรือโควต้าโปรเจกต์ หรือเบราว์เซอร์ถามยืนยันการดาวน์โหลด
        - อย่าจบงานในสถานะ “ทดสอบ (Testing)” และอย่าส่งแอปเพื่อตรวจสอบยืนยัน
        - ห้ามพิมพ์หรือวาง Client ID และ Client Secret ลงในแชตหรือบันทึกเด็ดขาด
        - หากชื่อหน้าจอหรือเมนูเปลี่ยน อย่าเดา ให้ตรวจเอกสารทางการของ Google ที่ https://developers.google.com/workspace/guides/create-credentials ก่อน
        - เมื่อเสร็จสิ้น ให้รายงานรายการตรวจสอบยืนยันข้อ 1–7 (รวมถึงระบุว่าใช้โปรเจกต์เดิมหรือไม่ และเพิ่มไคลเอ็นต์หรือลบแล้วออกใหม่) พร้อมยืนยันว่าดาวน์โหลดไฟล์ JSON เรียบร้อยแล้ว
        """;

    /// <summary><see cref="AiPrompt"/> in Vietnamese.</summary>
    public const string AiPromptVietnamese = """
        Hãy tự động thiết lập từ đầu đến cuối trên trình duyệt Google Drive API (OAuth client loại Ứng dụng máy tính) trên Google Cloud cho CryptDrive (ứng dụng Windows cho kho mã hóa trên Google Drive) và tải xuống tệp khóa JSON.

        Kiểm tra tài khoản ban đầu:
        Trước tiên hãy mở Google Cloud Console (https://console.cloud.google.com/) trên trình duyệt và kiểm tra trạng thái đăng nhập.
        - Nếu chưa đăng nhập Google, hãy hướng dẫn tôi đăng nhập bằng tài khoản Google muốn đăng ký Google Drive API và chờ tôi hoàn tất.
        - Nếu đã đăng nhập, hãy kiểm tra biểu tượng tài khoản ở góc trên bên phải để xác định tài khoản Google hiện tại (nếu đăng nhập nhiều tài khoản Google cùng lúc, kiểm tra thêm để tránh bị chuyển nhầm sang authuser khác), rồi hỏi tôi: “Bạn có đồng ý thiết lập Google Drive API cho CryptDrive trên tài khoản Google đang đăng nhập này (<email>) không?” và chỉ bắt đầu sau khi tôi xác nhận.
        - Nếu đây là tài khoản tổ chức Google Workspace (công ty/trường học) không chọn được “Bên ngoài (External)” hoặc bị chính sách tổ chức chặn tạo dự án, đừng cố tiếp tục; hãy báo rõ giới hạn, khuyên dùng tài khoản @gmail.com cá nhân hoặc hỏi quản trị viên rồi dừng lại.

        Thông tin tham khảo của CryptDrive (nếu truy cập được web, hãy xem trước hướng dẫn mới nhất https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html và ưu tiên tên mục giao diện mới; nếu không mở được trang, cứ hoàn thành chỉ bằng hướng dẫn dưới đây):
        - Kho mã nguồn chính thức: https://github.com/hinatamaxxx/CryptDrive
        - Đặc tả thiết lập cho AI agent (AGENTS.md): https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md
        - Trang hướng dẫn: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html
        - Đặc tả: CryptDrive kết nối trực tiếp với Google Drive API không qua phần mềm trung gian. Tạo OAuth client loại Ứng dụng máy tính (Đối tượng = Bên ngoài & Đang sản xuất/In production, không cần xác minh hay thanh toán, phạm vi = chỉ https://www.googleapis.com/auth/drive). Tác vụ này chỉ thiết lập OAuth client trên Google Cloud và tải JSON; không cài đặt CryptDrive.

        Xử lý khi đã có dự án hoặc khóa OAuth sẵn (QUAN TRỌNG):
        - Nếu đã có dự án “CryptDrive - PlainDrive”, “CryptDrive” (cryptdrive-*) hoặc ứng dụng chị em “PlainDrive” (plaindrive-*): trước khi tạo dự án mới, hãy kiểm tra danh sách chọn dự án. Nếu đã tồn tại, KHÔNG tự ý tạo mới hay xóa mà luôn hỏi tôi:
          “Đã tìm thấy dự án sẵn có ‘<Tên dự án>’ (ID: <ID dự án>). Dù bạn đang thiết lập PC thứ 2, cấp lại JSON bị mất hay tiếp tục phần dang dở, nên tái sử dụng dự án này (cũng tiết kiệm hạn mức dự án). Bạn muốn (1) dùng lại dự án này để kiểm tra cấu hình & cấp khóa, hay (2) tạo một dự án mới?”
          Nếu dùng lại dự án sẵn có, hãy kiểm tra lần lượt các mục 2–7 (bật Google Drive API, Xây dựng thương hiệu, trạng thái xuất bản tránh để ở Thử nghiệm, phạm vi https://www.googleapis.com/auth/drive) và tự động bổ sung phần thiếu hoặc chưa xuất bản (đồng thời đề xuất cập nhật Tên ứng dụng ở mục Thương hiệu thành “CryptDrive / PlainDrive” nếu tôi muốn).
        - Nếu đã có OAuth client / bị mất tệp JSON / ảnh hưởng khi xóa khóa: Nếu trong dự án đã có OAuth client loại “Ứng dụng máy tính” (như CryptDrive), KHÔNG tự xóa. Hãy giải thích rõ các sự thật và ảnh hưởng sau rồi để tôi chọn Cách A hoặc Cách B:
          - Không thể tải lại JSON đã mất: Theo cơ chế Google Cloud, sau khi đóng hộp thoại tạo, không thể tải lại chính tệp JSON đó (mã bí mật bị che; PC thứ 1 đã cấu hình vẫn lưu cục bộ, nhưng PC mới hoặc đăng ký lại cần cấp JSON mới).
          - Ảnh hưởng khi xóa OAuth client: Các tệp kho mã hóa (.c9r), mật khẩu và khóa khôi phục trên Google Drive KHÔNG BAO GIỜ bị xóa hay không giải mã được (khóa OAuth chỉ là thẻ thông hành kết nối). Tuy nhiên, xóa client cũ sẽ làm mất hiệu lực token (invalid_client) trên các PC khác đang dùng khóa đó, buộc phải nạp lại JSON mới và đăng nhập lại trên các máy đó.
          - Hai lựa chọn (để tôi chọn):
            - Cách A (Giữ client cũ & thêm client mới — Khuyên dùng): Giữ nguyên client hiện có và tạo thêm một client “Ứng dụng máy tính” mới (ví dụ CryptDrive-2) để tải JSON mới mà không làm gián đoạn đăng nhập trên PC khác.
            - Cách B (Xóa client cũ & cấp mới): Chỉ dùng khi tôi muốn thu hồi khóa bị mất hoặc dọn gọn—xóa client cũ rồi tạo mới “Ứng dụng máy tính” và tải JSON (sau khi tôi xác nhận chấp nhận phải đăng ký lại trên PC khác).
          - Lưu ý: Nếu client sẵn có sai loại (như “Ứng dụng web”), CryptDrive sẽ lỗi redirect_uri_mismatch; hãy tạo mới loại “Ứng dụng máy tính”.

        Trạng thái đích cần tự động hoàn tất từ đầu đến cuối:
        1. Dự án: Nếu chưa có dự án CryptDrive - PlainDrive, CryptDrive (cryptdrive-*) hay PlainDrive (plaindrive-*) (hoặc tôi chọn tạo mới), tạo dự án mới (tên: CryptDrive - PlainDrive, gợi ý ID: cryptdrive-plaindrive-<chữ-và-số>). Giữ Vị trí là “Không có tổ chức” và KHÔNG BAO GIỜ nhấn nút dùng thử miễn phí $300.
        2. API: Bật Google Drive API tại “API và Dịch vụ” → “Thư viện” (nếu dự án cũ hiện “Quản lý” tức là đã bật).
        3. Xây dựng thương hiệu (Branding) trong “Google Auth Platform”: Tên ứng dụng “CryptDrive / PlainDrive” (khuyến nghị để dùng chung cùng một khóa JSON OAuth cho cả hai ứng dụng chị em CryptDrive và PlainDrive với tên đăng nhập tự nhiên); ở “Email hỗ trợ người dùng” và “Thông tin liên hệ của nhà phát triển”, chọn hoặc nhập email của tài khoản Google đang đăng nhập hiển thị trên console. Trang chủ https://hinatamaxxx.github.io/CryptDrive/ , Chính sách quyền riêng tư https://hinatamaxxx.github.io/CryptDrive/privacy.html , Miền được ủy quyền hinatamaxxx.github.io rồi lưu (bắt buộc để bật nút “Xuất bản ứng dụng”).
        4. Đối tượng (Audience): Loại người dùng “Bên ngoài (External)”. Sau khi tạo, tại Trạng thái xuất bản nhấn “Xuất bản ứng dụng (Publish app)” → “Xác nhận (Confirm)” để chuyển sang “Đang sản xuất (In production)” (để ở Thử nghiệm sẽ hết hạn sau 7 ngày và báo lỗi 403 với người chưa thêm danh sách; nếu dự án cũ đang ở Thử nghiệm cũng phải chuyển). Không gửi yêu cầu xác minh.
        5. Quyền truy cập dữ liệu (phạm vi): Chỉ thêm https://www.googleapis.com/auth/drive rồi lưu. Không thêm phạm vi nào khác.
        6. Ứng dụng khách (Client): Loại “Ứng dụng máy tính (Desktop app)”, tên “CryptDrive - PlainDrive” (hoặc “CryptDrive / PlainDrive”, hoặc “CryptDrive-2” khi thêm cùng client cũ). Bỏ chọn “Sử dụng ứng dụng khách này cho tác nhân hỗ trợ AI”. Do đóng hộp thoại sẽ ẩn vĩnh viễn mã bí mật, bắt buộc nhấn “Tải JSON xuống” trước khi đóng và xác nhận tệp đã lưu xong vào Downloads rồi mới đóng.
        7. Không liên kết tài khoản thanh toán (thẻ/phương thức thanh toán) và không yêu cầu tăng hạn mức.

        Xử lý biến thể giao diện & tình huống ngoại lệ:
        - Hỗ trợ cả menu mới và cũ: Dù menu trái là “Google Auth Platform (Tổng quan / Xây dựng thương hiệu / Đối tượng / Quyền truy cập dữ liệu / Ứng dụng khách)” hay cũ “API và Dịch vụ → Màn hình xin phép OAuth / Thông tin xác thực”, đều đưa về cùng trạng thái đích (1–7).
        - Trình hướng dẫn ban đầu chưa cấu hình: Nếu chưa thiết lập, nhấn “Bắt đầu (Get started)” rồi điền tên ứng dụng, email hỗ trợ, đối tượng (Bên ngoài) và email liên hệ để tiếp tục.
        - Khi chạm hạn mức tạo dự án (Quota): Nếu vượt giới hạn số dự án, hãy hỏi tôi nên tái sử dụng hay dọn bớt dự án không dùng (TUYỆT ĐỐI không xóa dự án đang dùng hoặc của ứng dụng khác).
        - Nghiêm cấm nhấn nhầm thanh toán/xác minh: TUYỆT ĐỐI không nhấn dùng thử $300, gắn thẻ/thanh toán, hay nút “Chuẩn bị xác minh (Prepare for verification)” sau khi chuyển sang sản xuất (dùng cá nhân không cần xác minh hay trả phí).

        Nguyên tắc thực hiện:
        - Tự động thao tác các bước 1–7 từ đầu đến cuối trên trình duyệt.
        - CHỈ dừng hỏi tôi khi: xác nhận tài khoản Google ban đầu, chọn hướng xử lý khi có sẵn dự án/OAuth client (dùng lại / thêm mới hay xóa cấp lại), đăng nhập Google (mật khẩu / xác minh 2 bước), đồng ý Điều khoản Google Cloud lần đầu, gặp giới hạn Workspace/hạn mức dự án, hoặc trình duyệt hỏi xác nhận tải xuống.
        - Không kết thúc khi trạng thái vẫn là “Thử nghiệm (Testing)” và không gửi ứng dụng để xác minh.
        - Tuyệt đối không in hay dán Client ID và Client Secret vào khung chat hoặc nhật ký.
        - Nếu tên màn hình/menu thay đổi, đừng đoán—hãy kiểm tra tài liệu chính thức của Google (https://developers.google.com/workspace/guides/create-credentials) trước.
        - Khi hoàn tất, hãy báo cáo danh sách kiểm tra xác nhận mục 1–7 (gồm việc có dùng lại dự án sẵn có không và đã thêm mới hay xóa cấp lại) cùng xác nhận đã tải xong tệp JSON.
        """;
}
