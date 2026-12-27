# CryptDrive

**日本語** | [English](docs/readme/README.en.md) | [简体中文](docs/readme/README.zh-Hans.md) | [繁體中文](docs/readme/README.zh-Hant.md) | [한국어](docs/readme/README.ko.md) | [Español](docs/readme/README.es.md) | [Português (Brasil)](docs/readme/README.pt-BR.md) | [Français](docs/readme/README.fr.md) | [Deutsch](docs/readme/README.de.md) | [Bahasa Indonesia](docs/readme/README.id.md) | [ไทย](docs/readme/README.th.md) | [Tiếng Việt](docs/readme/README.vi.md)

**CryptDrive** は、**ファイルを暗号化してローカルストレージ消費なしに Google ドライブへ直接アップロード**できる Windows 11 アプリです（**Cryptomator 1.7 以降の Vault Format 8 / `SIV_GCM` 互換**）。見た目も機能も Windows エクスプローラーに合わせて作った**「専用エクスプローラー」**へドラッグ＆ドロップやコピペ（移動・コピー）すればローカル容量消費なしで直接アップロードでき、**ローカルにも保持したいときは統合された「Windows エクスプローラー」**を使えばオンライン（クラウドのみ ☁）／オフライン（PC保存済み ✓）の状態を確認しながら普段通り扱えます。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/gifs/hero-vault-ja-dark.gif">
    <img src="docs/assets/gifs/hero-vault-ja.gif" alt="CryptDrive 動作プレビュー：専用エクスプローラー・ドラッグ＆ドロップ直接暗号化転送・Windows エクスプローラー統合と1クリック施錠" width="880">
  </picture>
</p>

保管庫内のファイル名も中身もあなたの PC 内で AES-256 暗号化してから送信します（パスワードで保護した鍵ファイル `masterkey.cryptomator` や、更新日時・サイズ・件数・保管庫フォルダー名自体は暗号化されずに Google ドライブ上に置かれます）。

- **Windows エクスプローラーに合わせた見た目と機能で違和感ゼロの「専用エクスプローラー」**：タブ、アドレスバー、ナビゲーション ウィンドウ、7 種類の表示切替、範囲選択、`F2` 名前変更、`Ctrl+F` 高速検索（ローカル暗号化検索インデックス）、ライト／ダークテーマまで Windows エクスプローラーと同じ感覚で迷わず操作できます。
- **専用エクスプローラーへ移動・コピー／ドラッグ＆ドロップするだけで直接暗号化アップロード（ローカル容量消費なし）**：Windows エクスプローラーから専用エクスプローラーへドラッグ＆ドロップやコピペ（移動 `Ctrl+X`→`Ctrl+V`／コピー `Ctrl+C`→`Ctrl+V`）するだけで、メモリ上でファイル名も中身も暗号化しながら直接 Google ドライブへアップロード。Google 側からも中身が見えず（自動スキャンの誤検知・アカウント停止リスクの低減）、外付け HDD / SSD からの大容量転送でも PC 容量を消費しません（動作ログ・同期記録・検索索引などの管理データはローカルに保存されます）。保管庫内の移動・コピーもクラウド完結（ダウンロード 0 バイト）です。
- **ローカルにも保持したいときは「Windows エクスプローラー」を使うだけ（オンライン／オフライン状態（☁／✓）の確認＆1クリック非表示）**：保管庫ごとに Windows エクスプローラーへ統合されるため、PC 側にもファイルを保持して使いたいときはいつもの Windows エクスプローラーを使えば OK。従来の「Cryptomator＋Gドライブアプリ」では出来なかったオンライン（クラウドのみ ☁）／オフライン（PC保存済み ✓）の状態確認や右クリック「空き領域を増やす」がそのまま使え、普段は自動解錠・離席や画面共有時は 1 クリックでロック＆非表示にできます（通知領域の「最近のアクティビティ」にも元のファイル名を表示）。
- **保管庫ごとに選べるデュアルマウント構成（0 バイト仮想 USB ドライブ `D:`／`Z:` ＋ ドライバ不要の通常モード）＆ Cryptomator 互換**：既定の**通常モード**は Windows 11 標準の Cloud Files API（`cldapi.dll`）直結で、追加ドライバ・パソコン版 Google ドライブ・管理者権限は一切不要。さらに別途導入のオープンソース **`Dokan` Library v2** を使えば**仮想 USB ドライブモード（`D:`〜`Z:`）**も選択でき、エクスプローラー左欄の「PC」外に外付け USB 風ドライブとして **ローカル SSD ファイル消費 0 バイト**でマウントできます（32 KiB チャンク RAM 即時復号による動画シーク再生、16 MiB〔約 16.8 MB〕以下の直接編集、16 MiB 超の新規順次ストリーミング送信に対応；既存の 16 MiB 超ファイルへの部分上書き・追記・後方シーク直接書き出しはローカル保存後にコピー）。全 12 言語対応＆**Cryptomator 1.7 以降（Vault Format 8 / `SIV_GCM`）と相互運用可能**なため iPhone・Android の Cryptomator アプリからも同じ保管庫を閲覧できます（旧方式 `SIV_CTRMAC` は非対応）。

対応 OS は **Windows 11（64 ビット）**、対応クラウドは **Google ドライブ** です。

> **製品識別（非提携の明記）**：CryptDrive は個人開発者 `ひなたMAX@hinatamaxxx` が制作した独立した Windows アプリです。独 abylonsoft 社の「abylon CRYPTDRIVE」、Google LLC（Google ドライブ）、Skymatic GmbH（Cryptomator）とは一切関係ありません。

---

## 入手方法（Microsoft Store）

公式配布は **Microsoft Store**（本体無料ダウンロード＋アプリ内買い切りアドオン）です：https://apps.microsoft.com/detail/9PDQ866BBNL0

- **本体無料ダウンロード＋買い切り（1 回払い・サブスクなし）**：無料でダウンロードして起動するとそのままメイン画面が開き、デモ保管庫カードの**「CryptDriveで開く」**を押すだけで OAuth 接続キーの設定も Google ログインもなしでネット経由の閲覧専用デモ保管庫を体験できます。ご自身の保管庫を使うときは購入前でも無料で OAuth 接続キーの簡易確認ができ（OAuth 未設定のまま購入へ進む場合も事前確認が表示されます）、アプリ内の買い切り永続アドオン（1 回払い・月額課金なし）を購入すると、実際の Google ログイン・Google ドライブ読み書き確認のうえご自身の Google ドライブ（無料枠や Google AI Plus / Pro / Ultra 等の大容量プラン）をそのまま使って、保管庫数・ファイル数・容量無制限ですべての機能を利用できます。
- **管理者権限不要・自動更新**：Microsoft Store 版は管理者権限不要でインストールでき、更新も自動配信されます。個人・法人を問わず業務利用が可能です。
- **自分の保管庫を使うときは初回のみ Google ドライブ API 設定が必要**：デモ保管庫のお試しは設定不要です。ご自身の保管庫を使うときのみ、初回にご自身の Google Cloud でデスクトップ OAuth 接続キー（JSON・無料・約 5〜10 分）を作成します。[Google API 設定ガイド](docs/google-api-setup-guide.md) の手順のほか、Chrome 拡張機能の [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) にプロンプトをコピペするだけで設定できます。

---

## 動作イメージ（GIF プレビュー）

### 1. ファイルを暗号化してローカルストレージ消費なしに Google ドライブへ直接アップロード

ローカルストレージに一時コピーを作らずメモリ上で暗号化しながら直接 Google ドライブへストリーム送信します。外付け SSD / HDD からの大容量ファイル転送でも C ドライブの空き容量を圧迫しません（動作ログ・同期記録・検索索引などの管理データはローカルに保存されます）。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/gifs/drag-drop-direct-ja-dark.gif">
    <img src="docs/assets/gifs/drag-drop-direct-ja.gif" alt="専用エクスプローラーへドラッグ＆ドロップし、ローカルストレージに一時コピーを作らず直接暗号化アップロードする様子" width="840">
  </picture>
</p>

### 2. Windows エクスプローラー統合と、離席・画面共有時の 1 クリック施錠＆非表示

普段は自動解錠で外付けドライブ感覚のまま扱い、離席や画面共有のときだけ 1 クリックでロックしてエクスプローラーから即座に非表示にできます。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/gifs/lock-and-tray-ja-dark.gif">
    <img src="docs/assets/gifs/lock-and-tray-ja.gif" alt="Windows エクスプローラー統合と 1 クリックでの施錠・非表示デモ" width="840">
  </picture>
</p>

### 3. ファイル名（`.c9r`）も中身も PC 内で AES-256 自動暗号化

アップロード前に PC 内でファイル名（AES-SIV）とファイル内容（32 KiB チャンクごとの AES-256-GCM）を自動暗号化します。Cryptomator Vault Format 8 互換のためスマートフォンからも同じ保管庫を閲覧できます。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/assets/gifs/cipher-transform-ja-dark.gif">
    <img src="docs/assets/gifs/cipher-transform-ja.gif" alt="PC 内でファイル名と中身が .c9r 暗号文に変換されて Google ドライブへ保存される仕組み" width="840">
  </picture>
</p>

### 4. ライト／ダーク外観テーマ即時切替（全 12 言語ネイティブ対応）

アプリ設定の「全般 → 外観（テーマ）」から、開いている全ウィンドウと通知領域パネルのライト／ダーク外観をワンクリックで即座に切り替えられます。

<p align="center">
  <img src="docs/assets/gifs/theme-dark-light-ja.gif" alt="アプリ設定からライトモードとダークモードをワンクリックで切り替える様子" width="840">
</p>

---

## 公式サイト・ドキュメント

- **公式サイト（製品概要・比較・FAQ）**：https://hinatamaxxx.github.io/CryptDrive/
- **Google Drive API 設定ガイド（約 5〜10 分・図解付き）**：[Web 版](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html) / [Markdown 版](docs/google-api-setup-guide.md)
- **活用ガイド・実践コラム一覧（全 8 記事）**：[活用ガイドトップ](https://hinatamaxxx.github.io/CryptDrive/guides/)
  - [Google ドライブを SSD 消費 0 バイトの仮想 USB ドライブ（D:/Z:）として暗号化マウントする方法｜Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html)
  - [生成 AI の出力画像や大量の動画・画像ファイルで埋まる SSD を解放する暗号化保管庫ワークフロー](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html)
  - [見られたくない個人データやプライベートな趣味ファイルを Google ドライブに暗号化保存する方法｜ローカルストレージを空けながらファイル名も秘匿](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html)
  - [画面共有や離席時にプライベートフォルダーを非表示にする方法｜ロック 1 回で隠せる保管庫運用](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html)
  - [Google ドライブを Windows 11 で暗号化する方法｜クライアント側暗号化の実践手順](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html)
  - [Google ドライブのフォルダーにパスワードはかけられる？標準仕様と安全な解決策](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html)
  - [Cryptomator の保管庫を WinFsp・同期アプリなしで使う方法｜Windows 標準 Cloud Files API 直結](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html)
  - [Windows 向け Google ドライブ暗号化ソフト比較｜CryptDrive・Cryptomator・VeraCrypt・OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html)
- **サポート・トラブル解決**：https://hinatamaxxx.github.io/CryptDrive/support.html
- **お問い合わせ・要望フォーム**：https://hinatamaxxx.github.io/CryptDrive/contact.html
- **プライバシーポリシー**：[docs/privacy.html](https://hinatamaxxx.github.io/CryptDrive/privacy.html)
- **技術アーキテクチャ詳細**：[docs/architecture.md](docs/architecture.md)
- **AI エージェント向け導入手順**：[AGENTS.md](AGENTS.md)

---

## はじめかた（4 ステップ）

1. **Google の接続キー（JSON）を用意する（初回のみ・無料・約 5〜10 分）**
   ご自身の Google Cloud プロジェクトで「デスクトップ アプリ」用の接続キーを発行します。手順は [Google API 設定ガイド](docs/google-api-setup-guide.md) で案内しているほか、Chrome 拡張機能の [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) にプロンプトをコピペするだけで設定できます。
2. **Google ドライブへ接続する**
   アプリ内の**「Google ドライブ接続ガイドを開く…」**（または設定ウィンドウの「アカウント」）からウィザードを開き、ダウンロードした JSON を選んで（またはクライアント ID・シークレットを手入力して）**「登録して接続キーを確認」**／**「登録して Google にログイン」**を押します。ログイン時は多言語対応の 3 ステップ案内モーダルが表示され、ブラウザー（CryptDrive の表示言語と同期）で「このアプリは Google で確認されていません」と出たら、「詳細」→「（アプリ名）に移動」→「Google ドライブ権限にチェックして次へ」と進みます。2 つ目以降の Google アカウントも、同じ画面の**「＋ Google アカウントを追加…」**から追加して同時ログインできます。
3. **保管庫を用意する**
   - **新しく作る**：右上の「保管庫を新規作成」から、① 名前 → ② 保存先（既定 `/My Drive/CryptDrive`）→ ③ パスワード（8 文字以上）の 3 ステップで完了します。作成画面の**「回復キー（バックアップキー）を表示して保存する（推奨）」**（既定オン）をオンのまま作成し、表示された**回復キー**を安全な場所に保管してください（後から保管庫の「設定」でも再表示できます）。
   - **Google ドライブ上の保管庫を取り込む**：「既存の保管庫を取り込み」→「Google ドライブ内の保管庫を探す」で、既存の Cryptomator 保管庫もそのまま見つかります。
   - **PC 上の Cryptomator 保管庫を移す**：「このPCにある保管庫を Google ドライブへ移行する」で、暗号化されたまま送信できます（元保管庫は消えません）。
   - ※ おすすめは**保管庫を 1 つだけ作り、その中を D ドライブのようにフォルダーで整理する運用**です。パスワード 1 つで管理できます。
4. **解錠して開く**
   保管庫カードの「解錠する」でパスワードを入力し、「CryptDriveで開く」を押せばすぐに使えます。

---

## 画面構成

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/explorer-dark.webp">
        <img src="docs/assets/screenshots/ja/explorer.webp" alt="専用エクスプローラー">
      </picture>
      <br><strong>専用エクスプローラー</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/vaults-dark.webp">
        <img src="docs/assets/screenshots/ja/vaults.webp" alt="保管庫一覧と自動解錠設定">
      </picture>
      <br><strong>保管庫一覧と自動解錠設定</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/transfer-dark.webp">
        <img src="docs/assets/screenshots/ja/transfer.webp" alt="転送の速度グラフと進捗">
      </picture>
      <br><strong>転送の速度グラフと進捗</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/activity-dark.webp">
        <img src="docs/assets/screenshots/ja/activity.webp" alt="通知領域の最近のアクティビティと容量表示">
      </picture>
      <br><strong>通知領域の最近のアクティビティと容量表示</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/vault-dark.webp">
        <img src="docs/assets/screenshots/ja/vault.webp" alt="保管庫の設定と回復キー管理">
      </picture>
      <br><strong>保管庫の設定と回復キー管理</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="docs/assets/screenshots/ja/general-dark.webp">
        <img src="docs/assets/screenshots/ja/general.webp" alt="外観テーマと 12 言語表示設定">
      </picture>
      <br><strong>外観テーマと 12 言語表示設定</strong>
    </td>
  </tr>
</table>

### 設定ウィンドウ（左ナビゲーション）

- **保管庫**
  Google アカウントごとの折り畳み枠に、登録した保管庫カードが登録順で並びます。複数の Google アカウントに同時ログインしていれば、アカウントを切り替えることなく、異なるアカウントの保管庫も並行して解錠・利用できます。上部に「すべての保管庫をロックする」「既存の保管庫を取り込み」「保管庫を新規作成」を配置しています。カードには状態・ローカルフォルダー場所・操作ボタン（解錠／ロック、CryptDriveで開く、エクスプローラーで開く、設定）と「このPCで自動解錠する」スイッチがまとまっています。
- **アカウント**
  複数の Google アカウントへの同時ログインに対応しており、接続中の各アカウントのメールアドレス、空き容量、登録保管庫数を一覧で確認できます。「＋ Google アカウントを追加…」（12 言語×3 ステップの OAuth 案内モーダル付き）でのアカウント追加、各アカウントカード右上の「⋯」メニューからの個別ログアウト（接続中）およびアカウント削除（登録保管庫・自動解錠キー・検索索引・ローカル保管庫フォルダーを一括削除し、Google ドライブ上の暗号化データはそのまま残します）、未ログインアカウントの再ログイン、全アカウント共通の Google API 接続（別 JSON キーへの入れ替え）もここから行えます（個別ログアウト時は該当アカウントの解錠中保管庫のみを先にロックします）。
- **全般**
  外観（ライト／ダーク／自動、即時切替）、表示言語（日本語・English・简体中文・繁體中文・한국어・Español・Português (Brasil)・Français・Deutsch・Bahasa Indonesia・ไทย・Tiếng Việt の 12 言語）、Windows サインイン時の自動起動、通知領域アイコンのクリック動作、CryptDrive エクスプローラーの削除確認ダイアログ表示切替、Windows 資格情報マネージャーへのショートカットを備えています。
- **更新**
  バージョンと更新状態を確認できます（Microsoft Store 版は Store が自動更新します）。
- **このアプリについて**
  バージョン、互換性情報、設定ガイド、CryptDrive 本体の利用規約、および外部部品の著作権表示をアプリ内で閲覧できます。

### 通知領域アイコンと「最近のアクティビティ」パネル

- **初期設定の動作**：左クリック・右クリックで Windows 11 の OneDrive 風縦長パネル（通知領域パネル）を開き、左ダブルクリックで CryptDrive エクスプローラーを開きます（動作は「全般」で変更可）。
- **最近のアクティビティ**：進行中の転送と最近の履歴（アップロード、ダウンロード、PCへ保存…、移動、コピー、名前変更、削除、失敗）が新しい順に表示されます。履歴はメモリのみに保持され、保管庫をロックすると消去されます。下部に接続中の Google アカウントごとの空き容量を表示します。

---

## 日常の使い方

### CryptDrive エクスプローラー

Windows 11 のエクスプローラーと同じ操作感（タブ、アドレスバー、ナビゲーション ウィンドウ、7 種類の表示切替、F2 名前変更、Delete 削除、範囲選択〔項目チェックボックス有効時は既存選択を保つ追加選択〕、Ctrl+N 別ウィンドウ、Ctrl+F 検索、Ctrl+L で実際のローカルパス表示、Windows 11 Fluent 2 のダーク／ライト階層テーマ）で保管庫を直接操作できます。

- **アップロード**：ドラッグ＆ドロップ、「ファイルを追加…」「フォルダーを追加…」、または Windows エクスプローラーからの Ctrl+V。ローカルストレージに一時コピーを作らず暗号化送信します。速度グラフ・60fps 滑らか進捗バー付きの転送ウィンドウで一時停止・再開・中止でき、エクスプローラーを閉じても転送は継続します。転送中は Windows 標準 API により自動スリープの抑止、空き容量・Google ドライブ容量の事前チェック、および転送中のシャットダウン／再起動警告を行います。
- **保管庫内の移動・コピー**：ドラッグ、Ctrl+X → Ctrl+V、Ctrl+C → Ctrl+V。ファイル本体を PC へダウンロード／再アップロードせず、Google Drive API とディレクトリ ID・ファイル名メタデータの更新で完結します（フォルダーのコピーは配下の項目を再帰的に処理するため、ファイル数が多い場合は件数に応じた時間がかかります）。コピーした項目を Windows エクスプローラーへ貼り付けることも可能です。
- **ファイルを開く**：動画・音声を含め既定のアプリで開けます。仮想 USB ドライブ モードまたは標準モードでマウント済みの保管庫はマウント先のパスを直接開くため編集内容が保管庫へ反映されます（標準モードのオンライン専用ファイルは進捗表示付きで取得します）。未マウントの保管庫は `%TEMP%\CryptDrive-open` に読み取り専用の一時コピーを作成して開き（ウィンドウ終了時や次回起動時に削除を試行）、デモ保管庫は常に読み取り専用です。
- **PCへ保存…**：選択したファイルやフォルダーを復号して任意の PC フォルダーへ書き出します（事前に保存先の空き容量を確認し、同名ファイルは上書きせず `名前 (2)` とします）。
- **削除と他端末同期**：削除は確認のうえ非楽観的に実行し、フォルダー削除も子ファイル 1 件ずつ進捗を表示しながら Google ドライブのごみ箱へ移動します（30 日以内なら Google ドライブ側から復元できますが、ごみ箱内では `.c9r` などの暗号化ファイル名のまま表示されます）。他端末の変更は 1 分ごとに確認し、同時編集時は上書きせず両方残します。なお、`desktop.ini`・`Thumbs.db`・`.DS_Store`・Office ロックファイル（`~$*` 等）・`*.tmp`・`*.crdownload`・`*.part` などの一時ファイルはクラウド同期から自動除外されます。

### Windows 標準のエクスプローラー（標準モードと仮想 USB ドライブの推奨使い分け）

解錠している保管庫は Windows エクスプローラーからそのまま扱え、ロックすると即座に非表示になります。マウント方式は**保管庫ごとに切り替えられる**ため、用途に合わせて使い分けるのがおすすめです。

- **標準モード（エクスプローラー統合・既定）＝「日常使い・編集するファイル」向け**：普段の書類（Word / Excel / PowerPoint）、メモ、PDF 追記、制作中の作業ファイル、外出先（オフライン）でも開きたい資料、追加ドライバー（Dokan）を入れたくない PC に最適です。開いたファイルだけが PC 側にキャッシュされるため 2 回目以降の読み書きがローカル SSD 並みに高速で、16 MiB（約 16.8 MB）を超える大型ファイルの上書き保存も制限なく行えます（右クリック「このデバイス上に常に保持する」「空き領域を増やす」でオンライン／オフラインをいつでも切り替えられます）。
- **仮想 USB ドライブ モード（`D:`〜`Z:`、Dokan 別途導入時）＝「動画・自炊した電子書籍・バックアップ保管庫」向け**：映画・録画などの動画ライブラリ（シーク再生）、自炊した電子書籍・マンガ（大容量の PDF / ZIP / CBZ をビューアから直接閲覧）、生成 AI 画像・写真アーカイブ、普段は触らない大容量バックアップに最適です。必要な 32 KiB チャンクだけを RAM 上で即時復号するため、何十 GB 開いてもファイル本体のローカル SSD 消費が常に 0 バイトで済み、「空き領域を増やす」の手間やロック後の復号キャッシュ残存もありません。
- **おすすめの併用と大量アップロードのコツ**：「日常・書類用＝標準モード」「動画・自炊本・バックアップ用＝仮想 USB（`Z:`）」のように用途別に保管庫を分けて同時解錠すると両方の長所を活かせます（別保管庫どうしの移動は再暗号化通信が発生するため、同じ用途のデータは 1 つの保管庫内でフォルダー分けするのがおすすめです）。また、**大量のファイルをまとめてアップロード（退避）するときは、`Z:` や統合フォルダー経由よりも上の「CryptDrive エクスプローラー」へ直接ドラッグ＆ドロップ（または貼り付け）するほうが、Windows エクスプローラーのアイコン読み取りや Windows Defender のスキャン読み戻しが割り込まず、一番速く安定して転送できます。**

---

## 解錠とセキュリティ

- **パスワード管理と強度**：パスワード自体はどこにも保存せず PC の外にも出しません。Google ドライブ保管庫の鍵ファイル（`masterkey.cryptomator`）の控えを Windows DPAPI でローカル保護して照合するため、素早く解錠できます。新規作成時は 8 文字以上が必須ですが、オフライン総当たり試行に備えて**単語を並べた長いパスフレーズやパスワード管理アプリによるランダム文字列**を強く推奨します。
- **このPCで自動解錠する（新規作成・解錠・取り込み時は既定オン）**：オンにすると、パスワードではなく解錠鍵を Windows 資格情報マネージャー（DPAPI 保護）へ `CryptDrive: 保管庫名` として保管します（新規作成・解錠・取り込みダイアログの「次回からこのPCで自動的に解錠する」は既定でオンのため、共有 PC や持ち出し PC ではチェックを外すか、保管庫カードのスイッチをオフにしてください。保管庫カードからオフ→オンへ再有効化するときは必ずパスワードを再確認します）。
- **ロックする**：転送中・他アプリによるファイル使用中（動画再生などの読み取りハンドルを含む）でなければ 1 クリックで即座にロックします。メモリ上の保管庫鍵バイト列をゼロ消去し、エクスプローラーのナビゲーション ウィンドウの項目と、中身がこの PC に無いクラウド専用プレースホルダーを非表示にします（この PC にデータが無い場合のみフォルダー自体も片付けます）。自動解錠キーは資格情報マネージャーに残したままロックされます（キーを削除したい場合は各保管庫カードの「このPCで自動解錠する」をオフにするか、保管庫／アカウントを一覧から削除します）。開いたファイルや常時保持したファイルはロック後も復号状態で `%USERPROFILE%\CryptDrive` に残るため、右クリック「空き領域を増やす」で解放するか、離席時は `Win+L` で画面ロックしてください。
- **脅威モデルと境界・4 層の検証可能なセキュリティ基盤（詳細は [SECURITY.md](SECURITY.md)）**：`masterkey.cryptomator` は Google ドライブ上に置かれるため、機密性はパスワード強度に依存します（ハードウェア鍵やパスキーで守った鍵による暗号化には非対応）。更新日時・ファイルサイズ・件数・保管庫フォルダー名は暗号化されず、Google ドライブへの書き込み権限を奪った攻撃者による削除・巻き戻し・暗号文の入れ替えは検知できません。また、OAuth スコープはドライブ全体（`drive`）であり、有償の第三者セキュリティ診断会社による手動コード・暗号監査は未実施ですが、① **Microsoft Store 公式審査・Microsoft デジタル署名 MSIX のみでの配布**（ストア外の単体 `.exe` 配布なし）、② **GitHub 全ソースコード公開 ＆ 公式非公開脆弱性報告窓口（[SECURITY.md](SECURITY.md)）**、③ **GitHub Secret Scanning（Push Protection）＆ Dependabot 脆弱性常時監視**、④ **開発者サーバーゼロ設計**（PC ⇄ Google 公式 API 間の直接 HTTPS 通信・自動 RFC テストベクター検証）の 4 層で透明性と安全性を担保しています。
- **回復キー（`XXXX-XXXX-…`）**：パスワードを忘れたときに解錠・パスワード再設定ができる鍵です。「設定」→「回復キーを表示する…」からいつでも確認でき（パスワード再確認あり）、コピー時は Windows クリップボード履歴やクラウド同期に残らない形でコピーします。
- **パスワード変更と `.bkup` の仕様**：鍵ファイルだけを書き換えるため即座に終わります。Cryptomator と同じ仕様で変更前の鍵ファイル控え（`masterkey.cryptomator.XXXXXXXX.bkup`）を残します。パスワード漏えいの恐れがある場合は、パスワード変更ではなく新しい保管庫を作ってデータを移してください。
- **保管庫の削除（2 段階確認）**：「一覧から削除する…」は一覧・自動解錠キー・エクスプローラーの表示に加え、このPCの保管庫フォルダー（オフラインデータを含む）を削除します（Google ドライブ上の保管庫は残ります）。「保管庫を削除する…」（赤ボタン）はパスワード確認のあと `delete my data` を手入力することで、Google ドライブのごみ箱へ移動し PC 側も片付けます。

---

## Cryptomator からの移行・併用

CryptDrive は Vault Format 8（`SIV_GCM`）を変換せずにそのまま読み書きするため、**片道移行ではありません**。同じ保管庫を Windows では CryptDrive、Mac・Linux・スマートフォンでは Cryptomator で併用できます。

| 項目 | Cryptomator との互換仕様 |
| --- | --- |
| ファイル名 | AES-SIV 暗号化（`.c9r`）。暗号化後のファイル名（`.c9r` を含む）が保管庫の短縮閾値（既定 220 文字）を超えると `.c9s` 形式で保存 |
| ファイル内容 | AES-256-GCM（32 KiB チャンク単位） |
| フォルダー構造 | `dir.c9r` と控えの `dirid.c9r` |
| 鍵ファイル | `masterkey.cryptomator`（scrypt + RFC 3394 AES Key Wrap）。どちらでパスワード変更しても相互に解錠可 |
| 鍵ファイル控え | `masterkey.cryptomator.XXXXXXXX.bkup`（SHA-256 先頭 4 バイト）。既存の控えは消しません |
| 回復キー | **形式が異なります**（Cryptomator は 44 個の英単語、CryptDrive は英数字 `XXXX-XXXX-…`）。ただし保管庫の鍵自体は共通のため、Cryptomator の 44 語回復キーも Cryptomator 側で引き続き有効です |

各暗号プリミティブ（scrypt、AES-SIV、RFC 3394 など）は RFC の公開テストベクタとの一致を自動テストで検証しています。詳細は [docs/architecture.md](docs/architecture.md) をご覧ください。

---

## Google ドライブの制限

2026 年 11 月時点の仕様です。最新値は [Drive API の制限](https://developers.google.com/workspace/drive/api/guides/limits) をご確認ください。

| 制限項目 | 値 | CryptDrive での影響 |
| --- | --- | --- |
| アップロード量 | 1 アカウント 1 日 750 GB まで | 大容量移行は複数日に分かれます（上限時は約 24 時間後に続きから送信可能） |
| 保存容量 | Google アカウント容量（Gmail・フォトと共有） | 「アカウント」と通知領域パネルに空き容量を表示 |
| 最大ファイルサイズ | 1 ファイル 5 TB まで | 実用上の上限なし |
| 未検証アプリの上限 | 合計 100 ユーザーまで | 個人・家族・少人数利用では問題なし |
| ログイン有効期限 | 公開ステータス「テスト中」だと 7 日 | ガイドどおり「本番環境」にすれば再ログイン不要 |
| API 利用料 | 通常利用は無料 | 請求先アカウントを登録しなければ課金なし |

---

## プライバシー・アンインストール・トラブル対処

### プライバシー

現在の Google ドライブ連携において、CryptDrive は開発者サーバーを持たず、保管庫データは利用者の PC と Google Drive API の間で直接 HTTPS 通信します（これとは別に、ログイン完了ページ・設定ガイド到達確認・設定プロンプト `ai-prompts.json` 取得・購入前デモ保管庫取得のためのユーザー情報を含まない `GET`/`HEAD` 要求を GitHub Pages へ送ります。Microsoft Store 版の購入・ライセンス確認には Microsoft Store と Windows 標準の `Windows.Services.Store` API のみを使用し、開発者サーバーは一切介しません）。OAuth トークンや鍵控えは Windows DPAPI、ローカル検索索引は AES-256-GCM で保護し、テレメトリや解析情報は一切送信しません（※今後のアップデートで OneDrive 連携などを追加する場合は、認証や通信の仕組みが変わる可能性があり、その際はアップデート内容およびプライバシーポリシーでお知らせします）。詳細は [プライバシーポリシー](docs/privacy.html) をご覧ください。

### アンインストール

Windows の「設定」→「アプリ」→「インストールされているアプリ」からアンインストールします。Google ドライブ上の保管庫はそのまま残ります。

Microsoft Store 版では、アンインストール後に**資格情報マネージャーの自動解錠キー**と **`%USERPROFILE%\CryptDrive` の復号済みファイル**が残ります。不要であれば、アンインストール前に各保管庫カードの「このPCで自動解錠する」をオフにする（または「アカウント」ページの各カード右上「⋯」→「アカウントを削除…」で該当アカウントの自動解錠キーとローカル保管庫フォルダーを一括削除する）か、アンインストール後に Windows 資格情報マネージャーの `CryptDrive:` 項目と `%USERPROFILE%\CryptDrive` を削除してください。

### うまくいかないとき

| 症状 | よくある原因と対処 |
| --- | --- |
| `redirect_uri_mismatch` | 接続キーの種類が「デスクトップ アプリ」ではない |
| `access_denied` / アプリを使えない | 公開ステータスが「テスト中」のまま。「対象」で「アプリを公開」を押す |
| 7 日ほどでログインが切れる | 公開ステータスが「テスト中」のまま |
| Google ドライブへのアクセスが許可されませんでした | 同意画面で Google ドライブのチェックを外して許可した |
| 1 日のアップロード上限に達しました | Google ドライブの 750 GB 上限。約 24 時間後に再試行 |
| 仮想 USB ドライブへの上書きコピー時に「使用中のフォルダー／ファイル」と出る | フォルダー（特に大容量の `.exe` / `.msi` 等を含むもの）を開いたまま上書きすると、Windows Defender のスキャンやアイコン読み取りと重なって一時的に使用中になることがあります。数秒〜数十秒待って **「再試行」** を押すか、上書き先フォルダーを閉じてからコピーしてください |

動作ログは Microsoft Store 版では `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs` に 1 日 1 ファイルで出力されます。

---

## 更新履歴

*v0.7〜v0.18（2026/10–11）の試作・全面刷新（外部ツール依存を全撤廃し、純 C# 暗号エンジンと Windows 11 ネイティブ統合へ再設計）を経て正式公開しました。*

- **v1.1.7**（2026/12/21）：標準モードと仮想 USB ドライブ モードの内部状態管理を統合・軽量化し、並列同期時の変更検知精度を向上。標準モードでの外部シンボリックリンク／ジャンクション除外保護、アプリ終了・Windows シャットダウン時の一時閲覧ファイル優先消去と終了応答性、ブリッジ終了時の鍵メモリ消去を改善。
- **v1.1.6**（2026/12/20）：大容量ファイルの仮想 USB ストリーミング書き込みおよび暗号化ファイル名処理時のメモリ消去（ゼロクリア）を強化。標準モードでの一覧展開の部分失敗時リカバリと空ファイル同期時の暗号ヘッダー検証、長いファイル名（.c9s）や特殊名フォルダー削除時の保護を改善。
- **v1.1.5**（2026/12/20）：仮想 USB ドライブでの保存時の一時通信断・競合に対する自動再送と別名保護、閲覧専用共有フォルダーの書き込み保護マウント、フォルダー削除中の移動済みファイル保護を追加。動画再生時の先読み安定化と、大量フォルダー環境での変更反映速度・エラー時の再試行抑止を改善。
- **v1.1.4**（2026/12/19）：アプリ内での Microsoft Store 更新確認・安全な「更新して再起動」（転送・使用中ファイル保護、外部 Store 更新の即時検知・自動再起動）を追加。プライバシーポリシーのアンインストール時案内を拡充。
- **v1.1.3**（2026/12/19）：macOS / iOS 版 Cryptomator の NFD（濁点分解）ファイル名互換、1601 年以前のタイムスタンプ処理、破損したローカル状態ファイルの自動復旧を改善。
- **v1.1.2**（2026/12/19）：スタートメニューの「CryptDrive（設定）」と「CryptDrive Explorer（専用エクスプローラー）」の起動動作を 1:1 に統一。
- **v1.1.1**（2026/12/19）：別 PC への導入直後および「購入を復元」時の Microsoft Store オンライン所有権照会を改善。
- **v1.1.0**（2026/12/18）：ローカル SSD 消費 0 バイトの「仮想 USB ドライブ モード（Dokan 連携・D:〜Z:）」を追加。検索クリア（×）ボタン、Google ドライブ削除／ごみ箱状態の自動検知、ログイン後の最前面復帰、16:9 設定画面レイアウトを改善。
- **v1.0.3**（2026/12/14）：Microsoft Store 初回公開（全 12 言語対応、設定不要の閲覧専用デモ保管庫、購入前 OAuth 接続確認ガード＆無料 AI 設定プロンプト搭載）。

---

## 開発者向け・ライセンス

### 自分でビルドする場合（.NET 10 SDK が必要）

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Microsoft Store 提出用 MSIX とストア画像
```

AI エージェントに導入を任せる場合は [AGENTS.md](AGENTS.md) を参照してください。

### ライセンス

ソースコードは公開しています。誰でも閲覧・監査でき、**自分で使うためにソースコードからビルドすることは、個人・業務を問わず自由です**（[LICENSE.txt](LICENSE.txt)）。Microsoft Store 版も個人・法人を問わず業務で利用できます。

ただし、ビルドした実行ファイル・インストーラー・パッケージ・改変版を第三者へ配布・公開・共有・販売することは禁止しています。自分用ビルドは自動更新されないため、すぐに自動更新付きで使いたい場合は Microsoft Store から入手してください。

なお、CryptDrive は「現状のまま」（AS IS）で無保証にて提供されます（ただし、著作権者の故意または重大な過失による損害、および消費者契約法その他の法令により免責や責任制限が認められない場合を除きます。消費者契約法その他の適用法令により著作権者が軽過失に基づく損害賠償責任を負う場合、賠償責任は利用者が本ソフトウェアのライセンスに対して現実に支払った対価の額を上限とします）。重要なファイルについては利用者自身の責任で別の媒体等にも独立したバックアップを保管してください（詳細は [LICENSE.txt](LICENSE.txt) および [プライバシーポリシー](docs/privacy.html) をご確認ください）。

内部で利用している外部部品（.NET Runtime、Vanara、GitHub Octicons、DokanNet、LTRData.Extensions）には各ソフトウェアの MIT License が適用されます（[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt)。自己完結型ビルドに含まれる Windows ネイティブ ランタイム バイナリは Microsoft .NET Library / Windows SDK 再配布ライセンスに基づき再配布しています。なお、仮想 USB ドライブ モード用の `Dokan` Library v2〔`dokan2.dll` / `dokan2.sys`〕は同梱しておらず、希望する利用者が別途インストールする外部ソフトウェアです）。暗号化エンジン、Google Drive API v3 クライアント、および CryptDrive エクスプローラー（`src/CryptDrive/Explorer`）は、公開仕様・.NET 10 WPF Fluent テーマ（MIT）・Windows 公開 API に基づいて C# で独自実装しています（詳細は [docs/architecture.md](docs/architecture.md)）。
