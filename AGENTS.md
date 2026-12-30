# CryptDrive 導入ガイド（AI エージェント向け / AGENTS.md）

この文書は、Claude・Codex・Antigravity などの AI エージェントが利用者と一緒に CryptDrive を導入するための仕様書です。利用者はリポジトリを渡して次のように依頼します。

> このリポジトリの CryptDrive を導入して。

エージェントはこの手順に沿って自律的に進めます。ただし「確認してから実行すること」に該当する場面では必ず事前に承認を得て、「利用者が行うこと」の場面では止めて利用者へ引き継いでください。

Google Cloud の画面構成は頻繁に変わります。ボタンの位置ではなく**最後にそろっているべき状態**をゴールにし、画面が異なるときは推測せず公式ドキュメントで確認してから進めてください。

---

## 進め方のルール

### エージェントが自律的に進めてよいこと

- 環境と状態の調査（OS バージョン、プロセス、`CryptDrive.exe status`、`gcloud` の有無など）
- Microsoft Store ページの起動（インストール自体は承認後）
- Google Cloud コンソールでの設定操作（ブラウザー操作ツールがあり、利用者が対象アカウントへログイン済みの場合）
- ダウンロード済み JSON の登録（`CryptDrive.exe register-google`）
- 導入完了の確認と結果報告

### 実行前に必ず利用者へ確認すること

- 使用する Google アカウント（保管庫を置く、またはすでに置いてあるアカウント）
- Google Cloud プロジェクトを新規作成するか既存を使うか（新規の場合はプロジェクト ID と名前）
- OAuth 公開ステータスを「本番環境」へ切り替えること（テスト中のままだと 7 日でログインが切れます）
- ソフトウェアの購入・インストール（Microsoft Store からの CryptDrive 購入・インストールや `gcloud` など）
- 保管庫の準備方法（新規作成／Google ドライブから取り込み／PC 上の保管庫を移行）と保管庫名
- 任意設定（マウント方式〔既定の標準モード / Dokan 別途導入による仮想 USB ドライブ D:〜Z:〕、自動解錠、Windows サインイン時の自動起動など）。任意でオープンソースの `Dokan` Library v2（`DokanSetup.exe`）を別途導入する場合は、導入前に利用者へ確認し、Windows のユーザーアカウント制御（UAC）承認は利用者本人が行う
- ファイルの削除（ダウンロードした JSON キーの削除を含む）

### 原則として利用者本人が行うこと

次の場面では作業を止め、利用者本人に操作を依頼します。

- Microsoft Store でのサインイン・購入・インストール
- Google アカウントへのログイン、パスワード入力、2 段階認証
- 利用規約やポリシーへの同意（Google Cloud 初回同意、Google API ユーザーデータポリシーなど）
- CryptDrive の「Googleにログイン」と同意画面（「詳細」→「（アプリ名）に移動」→「Google ドライブ権限にチェックして次へ」）
- 保管庫のパスワード・回復キーの入力と控えの保管
- Windows のユーザーアカウント制御（UAC）の承認

※ 内容と結果を明示したうえで、利用者からその操作を明示的に委任された場合のみ代行できます（許可はその 1 回限り）。購入操作やパスワード・回復キーの入力などツール・ポリシー上代行できない操作は常に利用者へ返します。代行時であっても、パスワード・回復キー・シークレットをチャットやログへ書き出してはいけません。

### 禁止事項（絶対にしてはいけないこと）

- Microsoft Store での購入操作を代行すること
- `client_id`・`client_secret`・パスワード・回復キーをチャット、ログ、スクリーンショット、GitHub へ出力すること
- `https://www.googleapis.com/auth/drive` 以外のスコープ（Gmail、カレンダーなど）を追加すること
- 請求先アカウント（支払い方法）を登録すること、割り当て引き上げを申請すること
- OAuth 公開ステータスを「テスト中」のまま終えること
- 保管庫やアカウントの削除（「一覧から削除する…」「保管庫を削除する…」「アカウントを削除…」）やデータの上書きを行うこと
- 開発用の実験機能（`CRYPTDRIVE_EXPERIMENTAL=1`）を提案・有効化すること

---

## ステップ 1：現在の状態を調べる

1. **OS の確認**：Windows 11（64 ビット版）であることを確認します。
2. **インストール有無の確認**：公式配布の Microsoft Store 版は `Get-AppxPackage -Name hinatamaxxx.CryptDrive` で確認でき、ターミナルから `CryptDrive.exe`（パッケージ実行エイリアス）で呼び出せます。
3. **状態の取得**：出力は UTF-8 のため、Windows PowerShell 5.1 では先にエンコーディングを設定してパイプで受け取ります。

```powershell
[Console]::OutputEncoding = [Text.Encoding]::UTF8
CryptDrive.exe status | Out-String
```

| 出力行 | 意味 |
| --- | --- |
| `package: Microsoft Store (MSIX, …)` | Microsoft Store 版が導入済み |
| `edition: full (…)` | 製品版ライセンスが有効（全機能利用可。未購入時は `edition: unlicensed (…)`） |
| `transport: Google Drive API (own client, project …)` | 自分の Google API キーでログイン済み（ステップ 3・4 は省略可） |
| `transport: none (client registered, not signed in)` | JSON 登録済み・未ログイン（ステップ 4 から進める） |
| `transport: none` | Google 未接続 |
| `google-client: yes (project …)` | 自分の Google API キーが登録済み |
| `google-sign-in: yes` / `no` | Google へログイン済みかどうか（直下に各アカウントごとの `- google-account: <メール>: <状態>` として `Active` や `NeedsReauth (…)` 等の `GoogleAccountState` 値を出力） |
| `vaults: N` | 登録済みの保管庫数と一覧（各保管庫の `auto-unlock`・`explorer`・`cli-mode: on/off` を表示） |

すでに完了しているステップは飛ばし、残りの手順だけを進めます。

---

## ステップ 2：CryptDrive を入れる

利用者の承認を得てから進めます。公式配布は **Microsoft Store** です。ビルドは不要で、管理者権限も要らず、ランタイムも同梱され、更新は Microsoft Store から自動で届きます。

1. Microsoft Store の CryptDrive ページを開きます。
   ```powershell
   Start-Process "ms-windows-store://pdp/?productid=9PDQ866BBNL0"
   ```
   ブラウザーで開く場合は `https://apps.microsoft.com/detail/9PDQ866BBNL0` を案内します。
2. Microsoft アカウントへのサインインと購入・インストール操作は利用者が行います（エージェントは購入操作を行いません）。

### 販売形態と事前準備の案内ポイント

- **本体無料ダウンロード＋買い切り永続アドオン（サブスクリプションなし）**：Microsoft Store から本体を無料でダウンロードでき、初回起動時にメイン画面へ表示されるデモ保管庫カードの「CryptDriveで開く」を選べば、OAuth 接続キーの設定も Google ログインもなしでネット経由の閲覧専用デモ保管庫をそのまま試せます。ご自身の保管庫を使うときは、購入前にアプリ内完結の認証サーバー疎通・OAuth 接続キー簡易確認を行い、買い切り永続アドオン（1 回払い・月額課金なし。価格は Microsoft Store の購入画面に表示されます）を購入後に Google ログインして保管庫数・ファイル数・容量の制限なく利用でき、個人・法人を問わず業務利用が可能です。
- **購入前に Google 接続キー（JSON）を準備できます**：ステップ 3 の個人用 Google Cloud デスクトップ OAuth キー（JSON）作成（約 5〜10 分・無料・クレジットカード不要）は、Microsoft Store で購入する前でも先に完了できます。

### ソースコードからの自分用ビルドについて

通常の導入は必ず Microsoft Store 版を案内します。利用者から「ソースコードから自分でビルドしたい」と明確な希望があった場合のみ、`README.md` の「開発者向け」を参照して利用者自身が使う PC 上でビルドします。

- 自分で使うためのビルドは、個人・業務を問わず自由です。
- ただし、ビルドした実行ファイル・インストーラー・パッケージ・改変版を、ほかの人へ配る・共有する・販売することはできません（`LICENSE.txt`）。
- 自分用ビルドは自動更新されないため、更新時は再ビルドが必要です。

---

## ステップ 3：Google Drive API 接続キー（JSON）を用意する

CryptDrive は開発者サーバーや共有キーを持たず、利用者自身の Google Cloud プロジェクトの「デスクトップ アプリ」用 OAuth キーで Google Drive API と直接 HTTPS 通信します。初回だけ 5〜10 分ほどかかることを利用者に伝えてから進めます。

### 最後にそろっているべき状態

| 項目 | あるべき状態 | 理由 |
| --- | --- | --- |
| プロジェクト | 利用者の Google アカウントが所有する専用プロジェクト（新規作成時の推奨名: `CryptDrive - PlainDrive`、ID 案: `cryptdrive-plaindrive-<英数字>`。既存の `CryptDrive - PlainDrive`／`CryptDrive`／`PlainDrive` プロジェクトがあれば再利用推奨） | 割り当てと権限を他用途と分けるため（Google Cloud の制約上、プロジェクト名に `/` は使用不可） |
| API | Google Drive API が有効 | 保管庫の読み書きに必須 |
| ブランディング | アプリ名 `CryptDrive / PlainDrive`（姉妹アプリ `PlainDrive` とも同じ OAuth キーを自然なログイン画面表示で共用できる推奨名）、サポートメール・連絡先メール、ホームページ `https://hinatamaxxx.github.io/CryptDrive/`、プライバシー ポリシー `https://hinatamaxxx.github.io/CryptDrive/privacy.html`、承認済みドメイン `hinatamaxxx.github.io` | これらを保存しないと「アプリを公開」が有効にならないため |
| 対象（Audience） | ユーザーの種類「外部」、公開ステータス「本番環境」 | 「テスト中」だと 403 エラーや 7 日失効が起きるため |
| データアクセス（スコープ） | `https://www.googleapis.com/auth/drive` のみ（`openid`・`email` は自動要求のため追加不要。正は `src/CryptDrive/Google/GoogleAuth.cs` の `Scopes`） | 既存の Cryptomator 保管庫も読み書きするため |
| クライアント | 種類「デスクトップ アプリ」（「AI 搭載エージェントに使用する」はオフ） | `http://127.0.0.1:<空きポート>` と PKCE で認証を受け取るため |
| 登録 | `CryptDrive.exe register-google` で登録済み（キーは `%APPDATA%\CryptDrive\google-client.json`、アカウント別トークンは DPAPI で `%LOCALAPPDATA%\CryptDrive\google-accounts\<key>.bin` へ保存） | CryptDrive がここから読み込む |
| 課金・審査 | 請求先アカウント未登録、審査（検証）は申請しない | 無料枠で安全に個人・少人数（100 人まで）利用するため |

### 進め方

利用者自身が進める場合は [docs/google-api-setup-guide.md](docs/google-api-setup-guide.md)（Web 版：`https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html`）を案内します。エージェントが進める手順は次のとおりです。

1. **プロジェクト作成と API 有効化**：まず既存の `CryptDrive - PlainDrive`・`CryptDrive`・`PlainDrive` プロジェクトがないか確認し、新規作成する場合のみ作成します。`gcloud` が導入・ログイン済みならコマンドで作成できます。なければコンソールで作成します。
   ```powershell
   gcloud projects create <プロジェクトID> --name="CryptDrive - PlainDrive"
   gcloud services enable drive.googleapis.com --project=<プロジェクトID>
   ```
2. **Google Auth Platform の設定**（CLI 非対応のためブラウザー操作または利用者への案内）：
   - ブランディング：`https://console.cloud.google.com/auth/branding?project=<プロジェクトID>`
   - 対象：`https://console.cloud.google.com/auth/audience?project=<プロジェクトID>`（「アプリを公開」は確認後に実行）
   - データアクセス：`https://console.cloud.google.com/auth/scopes?project=<プロジェクトID>`
   - クライアント：`https://console.cloud.google.com/auth/clients?project=<プロジェクトID>`（デスクトップ アプリを作成し JSON をダウンロード）
3. **CryptDrive への登録**：
   ```powershell
   CryptDrive.exe register-google "<ダウンロードした JSON のパス>" | Out-String
   ```
   登録後、`status` の `google-client:` が `yes (project …, not signed in yet)` になります。ダウンロードした元 JSON を削除してよいか利用者へ確認してから片付けます。

公式リファレンス：[OAuth 同意画面](https://developers.google.com/workspace/guides/configure-oauth-consent) / [認証情報の作成](https://developers.google.com/workspace/guides/create-credentials) / [デスクトップアプリの OAuth](https://developers.google.com/identity/protocols/oauth2/native-app)

---

## ステップ 4：Google にログインする（利用者操作）

コマンドまたはアプリ画面からログインを開始します（有効時間は 5 分以内）。

```powershell
CryptDrive.exe sign-in | Out-String
# 既存アカウントを再ログインする場合:
# CryptDrive.exe sign-in --account <アドレス> | Out-String
```

アプリ画面から行う場合は、**「Google ドライブ接続ガイドを開く…」**（または左メニュー**「アカウント」**の登録済み画面から「＋ Google アカウントを追加…」／「ログインする…」）を押し、ウィザード内で「登録して接続キーを確認」または「登録して Google にログイン」へ進みます。多言語対応の 3 ステップ案内モーダルが表示され、手順 3 の「既定のブラウザーでログインする」を押すと既定のブラウザーで Google 同意画面が開きます（表示言語は CryptDrive の表示言語と同期され、待機中はモーダル内に「もう一度開く · URLをコピー」が出ます）。

ブラウザーで Google 同意画面が開いたら、利用者に次の操作を依頼します。

1. 保管庫用の Google アカウントを選ぶ。
2. 「このアプリは Google で確認されていません」と出たら**「詳細」→「CryptDrive / PlainDrive（安全ではないページ）に移動」→「Google ドライブ権限にチェックして次へ」**を押す（Google ドライブのチェックは外さない）。

完了後、`CryptDrive.exe status | Out-String` で `transport: Google Drive API (own client, …)`、`google-sign-in: yes`、および `- google-account: <メール>: Active` が表示されることを確認します。

---

## ステップ 5：保管庫を用意する

どの方法で始めるか利用者に確認します。迷っている場合は「**保管庫を 1 つだけ作り、中をフォルダー分けする**」運用（パスワード 1 つで済むため最も簡単）を提案してください。

### 3 つの用意方法

- **新しく作る**：設定ウィンドウの「保管庫」右上**「保管庫を新規作成」**から、① 名前 → ② 保存先（既定 `/My Drive/CryptDrive`）→ ③ パスワード（8 文字以上必須、利用者が入力）の 3 ステップで進みます。作成後に表示される**回復キー（`XXXX-XXXX-…`）**は必ず利用者本人が控えます（エージェントは読み取ったり控えないこと）。
- **Google ドライブにある既存保管庫を取り込む**：右上の**「既存の保管庫を取り込み」→「Google ドライブ内の保管庫を探す」**（または `CryptDrive.exe add-vault`）。コマンドでは `CryptDrive.exe drive-vaults [--account <アドレス>]` で一覧を確認し、`CryptDrive.exe add-drive-vault <location> [--account <アドレス>]` で取り込めます（Google ドライブ上のフォルダー名と異なる別名指定は不可。複数の Google アカウントへ同時ログインしている場合は `--account <アドレス>` の指定が必須です）。他人が所有する共有保管庫は既定で拒否されるため、持ち主が確実で取り込む意思を確認できたときだけ `--shared` を付けます。
- **PC にある Cryptomator 保管庫をアップロードする**：「このPCにある保管庫を Google ドライブへ移行する」で暗号化のまま送信します（元保管庫は消えません。Google ドライブの 1 日 750 GB 上限を超える場合は数日に分かれます）。

解錠（パスワードまたは回復キーの入力）は利用者が行います。

---

## ステップ 6：任意の設定と基本操作の案内

基本導入が終わったら、次の項目が必要かどうか利用者に確認します。

- **このPCで自動解錠する（新規作成・解錠・取り込み時は既定オン）**：新規作成・解錠・取り込みダイアログの「次回からこのPCで自動的に解錠する」チェックボックスは既定でオンです。オンにすると、パスワード自体は保存せず解錠鍵のみを Windows 資格情報マネージャー（DPAPI 保護）へ `CryptDrive: <保管庫名>` として保管します。共有 PC や持ち出し PC ではチェックを外すか、保管庫カードの「このPCで自動解錠する」スイッチをオフにするよう案内します。
- **Windows エクスプローラー統合（選べる 2 つのマウント方式・保管庫ごとに切替可）**：
  - **標準モード（Dokan 未導入時の既定・追加ドライバー不要）**：Windows 11 標準の Cloud Files API（`cldapi.dll`）でエクスプローラー左欄にフォルダー統合します（解錠中のみ表示・ロック時は非表示。右クリックで「このデバイス上に常に保持する」／「空き領域を増やす」を切り替えられます。なお、`Dokan` 導入済み環境での新規追加時の既定は仮想 USB ドライブ モードです）。
  - **仮想 USB ドライブ モード（`D:`〜`Z:`・ローカル SSD 消費 0 バイト）**：利用者がオープンソースの `Dokan` Library v2（`https://github.com/dokan-dev/dokany/releases` 上部 `Assets` の `DokanSetup.exe`）を別途導入した場合のみ選択できます（導入後は PC 再起動不要でアプリ画面の表示時やマウント時に `System32\dokan2.dll` を自動検知して固定読み込みします）。外付け USB ドライブ感覚で `D:`〜`Z:` にマウントされ、32 KiB チャンクのメモリ即時復号でローカル SSD を 0 バイトしか消費しません（「PCへ保存…」書き出し時や設定・ログ・暗号化索引を除く）。16 MiB 以下の直接編集と新規コピーのストリーミング送信に対応しています（16 MiB 超の部分上書きや編集ソフトからの直接書き出しは非対応のため、一度 PC 側に保存してからコピーするか、CryptDrive エクスプローラーへドロップするよう案内します）。
- **Windows サインイン時の自動起動（既定オン）**：「全般」ページで切り替えられます。
- **外観と言語**：「全般」の「表示と言語」でライト／ダーク／自動と 12 言語を即時切り替えできます。
- **CryptDrive エクスプローラー**：保管庫カードの「CryptDriveで開く」、通知領域アイコンの左ダブルクリック、または `CryptDrive.exe explore [保管庫名]` で開きます。ドラッグ＆ドロップで一時コピーなしの暗号化アップロード、保管庫内の 0 バイト即時移動・コピー、「PCへ保存…」による復号書き出し、Ctrl+F 検索（索引は AES-256-GCM でローカル保護）、項目チェックボックス有効時の追加的な範囲選択、非楽観的な削除進捗、および転送中の OS 標準保護（スリープ抑止・空き容量／Drive 容量チェック・シャットダウン警告）と使用中ファイル保護を備えています。
- **1 クリック即時ロック**：保管庫のロックは転送中・ファイル使用中でなければ確認画面なしで即座に完了し、自動解錠キーは保持されます（キーを消したい場合は自動解錠スイッチをオフにするか、保管庫／アカウントを削除します）。

### CLI・自動バックアップ専用モード（`CliMode`・v1.1.12〜）

スクリプト連携・定期バックアップ・AI エージェントからの安全なファイル受け渡しに使う保管庫は、利用者が CryptDrive の対象保管庫「設定」画面で **「CLI・自動バックアップ専用モード」を明示的にオン** にします（既定はオフであり、通常の個人保管庫は CLI からの読み書きをすべて拒否します）。

- **前提条件**：製品版ライセンス（`FullLicense`）有効、対象保管庫の自動解錠がオン（DPAPI 保護鍵がこの PC に保存済み）、かつ対象保管庫の `cli-mode: on`（Windows エクスプローラー非表示・ローカル SSD 消費 0 バイト・Dokan ドライバー不要。アプリ内「CryptDriveで開く」は引き続き利用可能）。コマンド引数に平文パスワードを渡す必要はありません。
- **主なサブコマンド**（`CryptDrive.exe status` で `cli-mode: on` の保管庫のみ対象）：
  - `CryptDrive.exe ls <vault>[:<path>] [--recursive] [--json]` — 保管庫内の一覧を取得
  - `CryptDrive.exe put <local-path> <vault>:<remote-path> [--skip-unchanged]` — ローカルファイル／フォルダーを暗号化して直接アップロード
  - `CryptDrive.exe get <vault>:<remote-path> <local-path>` — ファイルを復号してローカルへ取得
  - `CryptDrive.exe mv <vault>:<src-path> [<vault>:]<dst-path>` — 保管庫内の移動・名前変更（ダウンロード 0 バイト）
  - `CryptDrive.exe rm <vault>:<remote-path>` — ファイルをごみ箱移動、または空フォルダーを安全削除（`rm` 実行前は必ず利用者へ確認すること）

関連ドキュメント：[検証設計（verification.html）](https://hinatamaxxx.github.io/CryptDrive/verification.html) / [バージョン履歴（changelog.html）](https://hinatamaxxx.github.io/CryptDrive/changelog.html) / [VERIFY.md](https://github.com/hinatamaxxx/CryptDrive/blob/main/VERIFY.md) / [CHANGELOG.md](https://github.com/hinatamaxxx/CryptDrive/blob/main/CHANGELOG.md)

---

## ステップ 7：完了確認と報告

```powershell
CryptDrive.exe status | Out-String
```

`running: yes`、`google-client: yes`、`google-sign-in: yes`（および `- google-account: <メール>: Active`）、保管庫 1 件以上を確認します。あわせて「アカウント」ページおよび通知領域パネルに Google ドライブの空き容量が表示されることも確認し、実施内容・利用者操作・残っている任意設定を簡潔に報告します。

---

## うまくいかないとき

まず `CryptDrive.exe status | Out-String` で状態を確認します。ログは Microsoft Store 版では `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`（通常パスは `%LOCALAPPDATA%\CryptDrive\logs`）に 1 日 1 ファイルで出力されます。保管庫内データを調べる前には必ず利用者へ確認してください。

| 症状 | よくある原因と対処 |
| --- | --- |
| `redirect_uri_mismatch` | クライアントの種類が「デスクトップ アプリ」ではない |
| `access_denied` / アプリを使えないと表示される | 公開ステータスが「テスト中」のまま。「対象」で「アプリを公開」を押す |
| `Google Drive API has not been used in project …` | Drive API が未有効。有効にして数分待つ |
| 7 日ほどでログインが切れる | 公開ステータスが「テスト中」のまま |
| Google ドライブへのアクセスが許可されませんでした | 同意画面で Google ドライブのチェックを外して許可した |
| `register-google` が拒否する | デスクトップ アプリ用の JSON（`"installed"` を含む）ではない |
| `Rate Limit Exceeded` / 一時的に混み合っています | 短時間の大量アクセス。CryptDrive が自動で待って再試行する |
| ログインがタイムアウトする | 5 分以内に完了する必要がある。再度「Googleにログイン」から実行 |
| 1 日のアップロード上限に達しました | Google ドライブの 1 日 750 GB 上限。約 24 時間後に再実行 |
| 仮想 USB ドライブ（`D:`〜`Z:`）が選べない | オープンソースの `Dokan` Library v2（`DokanSetup.exe`）が未導入。導入後、PC 再起動不要で設定画面を開き直すかマウント操作を行うと自動検知される |
| 仮想 USB ドライブ上で大きなファイルの直接上書き保存がエラーになる | 一時ファイルを作らないストリーミング方式のため、16 MiB 超の部分上書き・後方シーク直接保存は非対応。一度 PC のローカルフォルダーに保存してからコピーするか、CryptDrive エクスプローラーへドロップする |

---

## Google 側の仕様が変わったとき

- **コンソールの画面名や場所が変わった**：上の「最後にそろっているべき状態」を基準に、Google 公式ドキュメントで最新の場所を確認します。
- **要求スコープが変わった**：`src/CryptDrive/Google/GoogleAuth.cs` の `Scopes` を正として、このガイドと README を合わせて更新します。
- **API 料金や未検証アプリの制限が変わった**：README の「Google ドライブの制限」を最新値に更新し、無料利用できなくなる変更があれば作業を止めて利用者へ相談します。

---

## アンインストール

Windows の「設定」→「アプリ」→「インストールされているアプリ」から「CryptDrive」をアンインストールします。設定、Google 登録・ログイン情報、ログは削除されます。

Microsoft Store 版のアンインストール後も次は PC に残るため、必要に応じて利用者に確認のうえ片付けます（アンインストール前に「アカウント」ページの各カード右上「⋯」→「アカウントを削除…」を使うと、そのアカウントの自動解錠キー・検索索引・ローカル保管庫フォルダーをまとめて削除できます。Google ドライブ上のファイルは残ります）。

1. **自動解錠キー**：アンインストール前に各保管庫カードの「このPCで自動解錠する」スイッチをオフにするか、Windows の「資格情報マネージャー」から `CryptDrive: <保管庫名>`（旧版は `CryptDrive:Vault:…`）を削除します。
2. **ローカルの保管庫フォルダー（`%USERPROFILE%\CryptDrive`）**：標準モードで開いたファイルや常時保持ファイルは復号状態で残ります。不要なら CryptDrive 終了後に削除します（Google ドライブ上の保管庫データには影響しません）。なお、仮想 USB ドライブ モードはメモリ上で復号するため、仮想 USB ドライブ モード専用で使っていた保管庫はローカル SSD へ復号ファイルキャッシュを作りません（以前に標準モードで取得したファイル、「PCへ保存…」で明示的に書き出したファイル、または他アプリが使用中で残った `%TEMP%\CryptDrive-open` 内の一時コピーを除く）。
3. **別途導入した `Dokan Library`（任意）**：仮想 USB ドライブ モードのために利用者が別途導入し、ほかのアプリでも使っていない場合は、Windows の「設定」→「アプリ」→「インストールされているアプリ」から `Dokan Library` をアンインストールできます。

Google Cloud プロジェクトが不要な場合は、利用者の確認を得てからコンソールで削除します（削除後 30 日間は復元可能です）。
