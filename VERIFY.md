# CryptDrive 第三者検証・追試ガイド（Don't Trust, Verify）

CryptDrive（開発者：`ひなたMAX@hinatamaxxx`）は、「作者の言葉を信じてください」ではなく、**利用者自身や手元の AI（Claude / ChatGPT / Gemini など）がソースコード・数学証明・自動テスト・GitHub Actions の実行ログをそのまま監査・追試できる**ことを前提に公開しています。

---

## 1. 手元の AI にこのリポジトリを敵対的監査させる（コピペ用プロンプト）

このリポジトリの URL またはローカルクローンをお使いの AI に渡し、下のプロンプトをそのまま実行してください。

```text
この CryptDrive 公開リポジトリを第三者のセキュリティ監査員として敵対的に検証してください。
次の 5 点を実ファイル・行番号付きで確認し、問題があれば具体的なコード箇所と再現手順を示してください。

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
`formal/` に含まれる純粋数学コア証明（Lean 4.37.1・13 モジュール・`sorry` 0 件・独自公理 0 件）は、GitHub Actions（[`.github/workflows/verify.yml`](.github/workflows/verify.yml)）で毎回自動検証されています。手元で再検証する場合は `elan` で `leanprover/lean4:v4.37.1` を導入し、`.github/workflows/verify.yml` の Lean 検証ステップをそのまま実行できます。

---

## 3. 何が検証されていて、どこが正直な限界か

### 自動検証で担保している範囲
- **Lean 4.37.1 純粋数学コア証明（`formal/*.lean`）＋ ゴールデンベクター生バイト突合**：Cryptomator チャンク境界演算、同期ログ再生代数、ファイル名正規化、仮想 FS 状態不変条件、UI 寸法・間隔規則。
- **実 C# 直結 BFS 全状態モデル検査 ＆ 対象束縛 DST / 決定論ファズ（`ZeroGapModelCheckingAndDstTests.cs` / `DeterministicStateMachineFuzzTests.cs`）**：通信断・レスポンス消失・競合上書き・親フォルダー置換・ロック／終了の組合せに対して、無通知データ消失 0 件・平文 RAM バッファゼロ消去を機械検証。
- **実 Windows Cloud Files API（`cldapi.dll`）＆ 実 STA WPF 描画テスト**：一時シンクルートでのオンライン専用プレースホルダー移動・非空ディレクトリー削除拒否・ロック／解錠、および実ダイアログのヘッダーレス Chrome・ボタン役割順序・破壊的操作のデフォルトフォーカスを検証。
- **サボタージュ自己検品 ＆ 静的 AST 不変条件（`ArchitectureInvariantTests.cs`）**：テスト形骸化・`Skip =`・テスト専用モード分岐・DLL ハイジャック・機密ログ漏洩を機械ブロック。

### 正直な境界（証明・単体テストだけでは完全保証できない外部領域）
- **Windows OS / Explorer / Dokan ドライバー / Google Drive API の将来の仕様変更や外部障害**は、数学証明の対象外です。これらに対しては「推測で上書き・削除せず、Fail-Closed（拒否・待機・競合コピー退避・ユーザー通知）に倒す」設計で実害を防いでいます。
- **Microsoft Store 配信バイナリの署名・パッケージ化**は Microsoft Store 側の審査・署名基盤で行われます。公開 GitHub Actions（`verify.yml`）は `contents: read` のみの検証専用ワークフローであり、非公式バイナリの配布は一切行いません。
