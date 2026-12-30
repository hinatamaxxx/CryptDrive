# 自分の Google API 接続キー（JSON）を用意する

CryptDrive で Google ドライブに接続するための JSON キーを作成します（初回のみ・無料・クレジットカード登録不要）。

- **図解付き Web ガイド（全 12 言語対応・`?lang=` 切替可）：** https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html

---

## 最後にそろっているべき状態

Google Cloud コンソールの画面構成は時期によって変わることがあります。ボタンの位置よりも、**最終的に次の状態になっていること**をゴールにして進めてください。

| 項目 | あるべき状態 | 理由 |
| --- | --- | --- |
| プロジェクト | 自分の Google アカウント所有の専用プロジェクト（新規作成時の推奨名: `CryptDrive - PlainDrive`、ID 案: `cryptdrive-plaindrive-<英数字>`。既存の `CryptDrive - PlainDrive`／`CryptDrive`／`PlainDrive` プロジェクトがあれば再利用推奨） | 他の用途と割り当てや設定を分けるため（Google Cloud の制約上、プロジェクト名に `/` は使用不可） |
| API | **Google Drive API** が有効 | 保管庫ファイルの読み書きに必須 |
| ブランディング | アプリ名 `CryptDrive / PlainDrive`（姉妹アプリ `PlainDrive` とも同じ OAuth キーを自然なログイン画面表示で共用できる推奨名）、サポートメール・連絡先メール、ホームページ `https://hinatamaxxx.github.io/CryptDrive/`、プライバシー ポリシー `https://hinatamaxxx.github.io/CryptDrive/privacy.html`、承認済みドメイン `hinatamaxxx.github.io` | これらを保存しないと「アプリを公開」が有効にならないため |
| 対象（Audience） | ユーザーの種類「外部」、公開ステータス「**本番環境**」 | 「テスト中」のままだと 403 エラーになり、ログインも 7 日で切れるため |
| データ アクセス（スコープ） | `https://www.googleapis.com/auth/drive` の 1 つだけ | Cryptomator 等の既存保管庫も扱うため `drive.file` では不足（基本の `openid` と `email` は自動要求のため追加不要） |
| クライアント | 種類「**デスクトップ アプリ**」（名前 `CryptDrive - PlainDrive` 等、「AI 搭載エージェントに使用する」はオフ） | CryptDrive は `http://127.0.0.1:<空きポート>/` と PKCE でログインを受け取るため。「ウェブ アプリケーション」では動作しません |
| 課金 | 請求先アカウント（支払い方法）をつながない | 無料枠の範囲内で安全に利用するため |
| 審査（検証） | 申請しない | 個人や少人数（合計 100 人まで）の利用には審査不要 |

---

## 手順

### 1. Muse で自動作成する

Google ドライブを使うアカウントで Chrome にログインし、Chrome 拡張機能の [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) に下記をコピペして実行します。JSON がダウンロードされたら、CryptDrive の「アカウント」画面からその JSON を選んでログインします。

```text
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
```

### 2. 本人の確認が必要な場面

Muse などのブラウザー操作 AI に任せた場合も、次の場面では本人確認のために一時停止します。

- 最初の「現在ログイン中の Google アカウントで登録してよいか」の確認
- 既存の `CryptDrive - PlainDrive`・`CryptDrive`・`PlainDrive` プロジェクトや OAuth クライアントが見つかったときの方針確認（再利用／追加発行か削除再発行か）
- Google アカウントへのログイン（未ログイン時・パスワード・2 段階認証）
- Google Cloud 初回の利用規約や「Google API サービスのユーザーデータに関するポリシー」への同意
- Google Workspace 組織アカウントの制限やプロジェクト作成上限に達した場合の確認
- ブラウザーがファイルダウンロード確認で一時停止した場合の許可

### 3. CryptDrive に JSON を登録してログインする

#### アプリの画面から登録する（通常の方法）

1. CryptDrive の設定ウィンドウで**「Google ドライブ接続ガイドを開く…」**（または左の**「アカウント」**）を開きます。
2. ウィザード内でダウンロードした JSON を選び、手順に沿って進みます（未購入の体験版でデモ保管庫だけ先に試す場合は、メイン画面に表示されているデモ保管庫カードの**「CryptDriveで開く」**から接続キー設定も Google ログインもなしで開けます。ご自身の保管庫を使う場合は、購入前に認証サーバー疎通と OAuth 接続キーの簡易確認を行い、製品版購入後に Google ログインと Google ドライブ読み書き確認を行います）。
   - ID とシークレットを直接入力したい場合は、ウィザードの**「ID を直接入力」**から**「登録して接続キーを確認」**（購入済み時は**「登録して Google にログイン」**）で登録できます。
   - 作成直後のウィンドウを閉じると Google 側でクライアント シークレットがマスク（非表示）されるため、作成画面が出たら**閉じる前にすぐ「JSON をダウンロード」**してください。
3. ブラウザーで Google の同意画面が開きます。**「このアプリは Google で確認されていません」**と表示されたら、左下の**「詳細」→「CryptDrive / PlainDrive（安全ではないページ）に移動」**と進みます（※別アカウント追加時などに「詳細」がなく最初から赤い枠が出た場合は、赤枠内の**「CryptDrive / PlainDrive に移動（安全でないサイト）」**をクリックします）。次のアクセス権限画面では、**Google ドライブの項目に必ずチェックを入れて「次へ」**を押してください。
4. ログイン完了後、ダウンロード元の JSON ファイルを残すか削除するか選べます（Google Cloud の仕様上、同じ JSON ファイルは再ダウンロードできないため、2 台目の PC などに備えて安全な場所へ保管しておくこともできます。登録済みキーは後から「アカウント」画面で書き出すことも可能です）。
5. 後からアカウントを切り替えたり削除したりする場合は、「アカウント」タブの各アカウントカード右上の **`⋯` メニュー**から**「ログアウト…」**または**「アカウントを削除…」**（Google ドライブ上の暗号化データを残したままローカル同期フォルダーも整理）を選べます。

#### コマンドで登録する（AI エージェント導入時・[AGENTS.md](../AGENTS.md)）

Microsoft Store 版では、ターミナルからそのまま `CryptDrive.exe` を呼び出せます。

```powershell
[Console]::OutputEncoding = [Text.Encoding]::UTF8
CryptDrive.exe register-google "<ダウンロードした JSON のパス>" | Out-String
CryptDrive.exe sign-in | Out-String
CryptDrive.exe status | Out-String
```

- `register-google` は接続キーを `%APPDATA%\CryptDrive\google-client.json` に保存します。
- `sign-in` はブラウザーを開き、認証後のトークンを Windows DPAPI で暗号化して `%LOCALAPPDATA%\CryptDrive\google-accounts\<key>.bin` に保存します。
- `status` で `transport: Google Drive API (own client, project <プロジェクト ID>)` と `google-sign-in: yes`（および `- google-account: <メールアドレス>: <状態>` として `Active`〔要再認証時は `NeedsReauth (…)`〕等の `GoogleAccountState` 値）が表示されれば完了です。ダウンロードした元の JSON ファイルは、2 台目の PC 用に安全な場所へ保管するか、不要であれば手動で削除してください。

---

## 画面が変わっていて迷ったとき

自分で設定していて画面表示が違った場合は、開いている画面のスクリーンショットと一緒に次の説明文を普段お使いの AI（ChatGPT・Claude・Gemini など）へ貼って質問してください。

```text
CryptDrive（Google ドライブ上の暗号化保管庫を使う Windows アプリ）のために、Google Cloud で OAuth クライアントを作っています。
CryptDrive: https://github.com/hinatamaxxx/CryptDrive （AI 向け仕様書: https://github.com/hinatamaxxx/CryptDrive/blob/main/AGENTS.md 、手順: https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html ）
仕様: CryptDrive 用の Google Drive API OAuth クライアント／種類＝デスクトップ アプリ（「AI 搭載エージェントに使用する」はオフ）／対象＝外部・本番環境（テスト中のままだと 403 になるため必ず「アプリを公開」する。審査不要・課金不要）／スコープ＝ https://www.googleapis.com/auth/drive のみ。
添付のスクリーンショットが今開いている画面です。次はどこを押せばいいですか？
```

---

## うまくいかないとき

| 症状 | よくある原因と対処 |
| --- | --- |
| `redirect_uri_mismatch` | クライアントの種類が「デスクトップ アプリ」になっていません。デスクトップ アプリで作り直してください。 |
| `access_denied` / アプリを使えないと表示される | 公開ステータスが「テスト中」のままです。「対象」画面で**「アプリを公開」**を押せば、JSON を作り直さずそのままログインできます。 |
| `Google Drive API has not been used in project … or it is disabled` | Google Drive API が有効になっていません。ライブラリから有効にし、数分待ってから再試行してください。 |
| 7 日ほどでログインが切れる | 公開ステータスが「テスト中」のままです。「本番環境」へ切り替えてください。 |
| `Rate Limit Exceeded` / アクセスが一時的に混み合っています | 短時間に大量の読み書きが集中しています。CryptDrive が自動で待って再試行します。 |
| `register-google` がエラーで断る | 「デスクトップ アプリ」の JSON（`"installed"` を含むファイル）ではありません。ダウンロードしたファイルを確認してください。 |
| JSON をダウンロードする前に作成ダイアログを閉じてしまった | Google Cloud はダイアログを閉じるとクライアント シークレットをマスク表示（再閲覧不可）にします。「クライアント」画面から新しいシークレットを追加するか、デスクトップ アプリのクライアントを作り直して直後にダウンロードしてください。 |
| JSON キーを紛失した／2 台目の PC で設定したい／すでに `CryptDrive - PlainDrive`／`CryptDrive`／`PlainDrive` プロジェクトやキーがある | 既存のプロジェクトをそのまま使い、**既存のクライアントを削除せず**新しい「デスクトップ アプリ」クライアント（`CryptDrive-2` 等）を追加作成して JSON をダウンロードすれば、1 台目の PC のログインを切らさずに 2 台目でも使えます（上の Muse プロンプトは既存プロジェクト・既存キーの自動検知と選択にも対応しています）。 |
| 誤って OAuth クライアント（API 接続キー）を削除してしまった | **Google ドライブ上の暗号化保管庫（`.c9r` データ）やパスワード・回復キーは一切消えません**（OAuth キーは接続用の通行証です）。同じプロジェクトで新しい「デスクトップ アプリ」クライアントを作成して JSON をダウンロードし、CryptDrive で再登録・再ログインすれば元の保管庫をそのまま開けます。 |
| 複数の Google アカウントにログイン中で意図しないアカウントが開く | ブラウザー URL の `authuser` 切り替えや右上のプロフィールアイコンで対象アカウントを確認するか、シークレット（プライベート）ウィンドウで対象アカウントのみにログインして作業してください。 |
| ログイン画面が開かない | `sign-in` が出力した URL（`https://accounts.google.com/o/oauth2/v2/auth?…`）を同じ PC のブラウザーで開いてください（5 分以内）。 |

動作ログは Microsoft Store 版では `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`（自分用ビルドでは `%LOCALAPPDATA%\CryptDrive\logs`）に 1 日 1 ファイルで保存されます。
