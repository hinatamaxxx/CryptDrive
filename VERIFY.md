# CryptDrive 第三者検証・追試ガイド

CryptDrive（開発者：`ひなたMAX@hinatamaxxx`）は、コードと検証方法をすべて公開しているので、**利用者自身や手元の AI（Claude / ChatGPT / Gemini など）にソースコード・数学証明・自動テスト・GitHub Actions の実行ログをそのまま読み込ませて確認してもらって大丈夫です**。もし不具合や検証の不備が見つかったら、GitHub Issues や Security Advisories から教えてもらえると助かります。

---

## 1. 手元の AI にリポジトリを読み込ませて確認する（コピペ用プロンプト）

このリポジトリの URL またはローカルクローンをお使いの AI に渡し、下のプロンプトをそのまま実行できます。

```text
この CryptDrive 公開リポジトリを第三者の視点でじっくり確認してください。
次の 5 点について、実ファイル・行番号付きで確認し、もし不具合や検証の不備があれば具体的なコード箇所と再現手順を教えてください。

1. 秘密情報・外部送信の不在：
   - 開発者サーバーへのファイル・パスワード・暗号鍵・トークン送信やテレメトリ／セッションリプレイ SDK が存在しないこと
   - 個人ローカルパス・OAuth シークレット・リフレッシュトークンが混入していないこと
2. ファイル安全と削除境界（Fail-Closed）：
   - Google ドライブ側の削除がごみ箱移動（trash）のみであり、完全削除（DELETE）や無通知データ消失経路がないこと
   - Cloud Files API（NOTIFY_DELETE / NOTIFY_RENAME）と仮想 USB（Dokan）で、未確定の削除・移動・通信断・親フォルダー置換時にデータ消失しないこと
3. 暗号仕様と鍵管理：
   - Cryptomator Vault Format 8（AES-256-GCM / SIV / Scrypt）互換であり、マスター鍵や平文バッファが終了・ロック時にゼロ消去されること
4. テストの健全性（形骸化・スキップ・裏口の有無）：
   - `tests/` に `Skip =` や無意味なアサートがないこと
   - `ArchitectureInvariantTests.cs` / `ZeroGapModelCheckingAndDstTests.cs` / `DeterministicStateMachineFuzzTests.cs` に内蔵されているサボタージュ自己検品が機能していること
5. 数学証明（`formal/*.lean`）の健全性：
   - `sorry` / `axiom` の不正導入がなく、`golden-vectors.json` が C# 実装テストと実際に照合されていること
```

---

## 2. 手元の Windows 11 で 1 コマンド追試する

### 前提
- Windows 11（Cloud Files API `cldapi.dll` 標準搭載）
- [.NET 10 SDK](https://dotnet.microsoft.com/)

### ビルド＆全自動テスト（1 コマンド）
リポジトリ直下で以下を実行すると、警告 0 でビルドしたうえで暗号・VFS・同期状態機械・UI レイアウト・実 Windows Cloud Files API テストを含む全自動テストを実行します。

```powershell
dotnet test CryptDrive.slnx -c Release --filter "FullyQualifiedName!~OutOfProcess_"
```

> **補足**：`OutOfProcess_` を除外することで、デスクトップに実ウィンドウを一瞬表示するプロセス外スモークを除いたヘッドレス自動テスト群を安全に一括実行します。実 Windows の Cloud Files API テストは `%TEMP%` 配下の一時シンクルートに対して実行され、終了時（`finally`）に必ず `CfUnregisterSyncRoot` と一時ディレクトリー削除を行います（万一環境上無効化したい場合のみ `CRYPTDRIVE_CLOUD_FILES_TESTS=0` を指定してください）。

### Lean 4 数学証明の再検証（任意）
`formal/` に含まれる純粋数学・データ安全コア証明（**Lean 4.37.1・11 モジュール**〔コア仕様 9 モジュール＋`EmitGoldenVectors.lean`＋`VerifyAll.lean`〕・`sorry` 0 件・独自公理 0 件）は、GitHub Actions（[`.github/workflows/verify.yml`](.github/workflows/verify.yml)）で毎回自動検証されています。Lean 4.37.1 は有限テストでは到達できない無限領域（$0 \dots \infty$ チャンク算術、任意長 `SyncState` 準同型ログ再生、HTTP 308 停止性、VFS／削除安全不変条件）専用として構成しており、UI レイアウトや視覚契約は実 WPF ウィンドウ描画テストで直接検証しています。手元で再検証する場合は `elan` で `leanprover/lean4:v4.37.1` を導入し、`.github/workflows/verify.yml` の Lean 検証ステップをそのまま実行できます。

---

## 3. 何が検証されていて、どこが外部環境の境界か

詳細な検証の仕組み（一般向けの概要と技術詳細）は [docs/verification.html](https://hinatamaxxx.github.io/CryptDrive/verification.html)、全バージョンの変更履歴は [CHANGELOG.md](CHANGELOG.md)（Web 版：[docs/changelog.html](https://hinatamaxxx.github.io/CryptDrive/changelog.html)）を参照してください。

### 自動検証で担保している範囲（v1.1.12 の 4 つの検証ゲート）
- **全コードの機械検査（本番コードの全メソッド台帳監査 ＆ 実 C# 状態機械・実画面テスト）**：十数万行の本番コードを読み飛ばしなく一通り確認するため、全メソッドを機械的にリストアップして台帳化し一通り確認。あわせて `ZeroGapModelCheckingAndDstTests.cs` / `DeterministicStateMachineFuzzTests.cs` / `ArchitectureInvariantTests.cs` / 実 STA WPF 描画テストで非同期競合・サボタージュ自己検品・UI 視覚契約・テスト専用裏口不在を機械検証。
- **削除・上書きの安全チェック（実 C# CFG 支配・対象束縛データフロー静的検証＋37 変異サボタージュ自己証明）**：`DEFAULT` と `STORE_BUILD` の両ビルド構成に対し、Roslyn `ControlFlowGraph` と `ISymbol`／メンバーパス束縛で破壊的シンク支配ガード・`await` 分断／ハンドル閉鎖 TOCTOU 失効・関数間呼び出し契約・メモリゼロ消去・ロック規律を直接検査（わざとバグを仕込んだ 37 種類の偽バグ変異体すべてで赤になることを自己証明済み）。
- **暗号・同期計算の数学検証（Lean 4.37.1 純粋数学・データ安全コア `formal/*.lean`・11 モジュール ＋ ゴールデンベクター生バイト突合）**：Cryptomator Format 8 無限サイズチャンク境界演算、任意長同期ログ準同型再生、HTTP 308 分割アップロード停止性、ファイル名正規化、仮想 FS・削除安全不変条件を数学証明し、C# テストで実コード出力と生バイト照合。
- **実際の環境での動作テスト（実バイナリ `Kill-9` 強制終了・更新復帰 ＆ 実 Windows Cloud Files API `cldapi.dll` ＆ 実 Google ドライブ 2 端末同時競合検証）**：書き込み中の実プロセス強制終了・更新後復帰、一時シンクルート上の実 CFAPI 操作、および実 Google Drive API v3 での 2 端末同時上書き・空フォルダー削除競合を実機環境で検証。

### 外部環境に依存する境界（証明・単体テストだけでは完全保証できない領域）
- **Windows OS / Explorer / Dokan ドライバー / Google Drive API の将来の仕様変更や外部障害**は、数学証明の対象外です。これらに対しては「推測で上書き・削除せず、Fail-Closed（拒否・待機・競合コピー退避・ユーザー通知）に倒す」設計で実害を防いでいます。
- **Microsoft Store 配信バイナリの署名・パッケージ化**は Microsoft Store 側の審査・署名基盤で行われます。公開 GitHub Actions（`verify.yml`）は `contents: read` のみの検証専用ワークフローであり、非公式バイナリの配布は一切行いません。
