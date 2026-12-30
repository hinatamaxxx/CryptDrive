# CryptDrive 更新履歴（Changelog）

開発者：**ひなたMAX@hinatamaxxx**（英語表記：`hinatamaxxx`）  
対象 OS：Windows 11（64 ビット x64）／ 暗号形式：Cryptomator Vault Format 8（`SIV_GCM`）

本ファイルは **最新バージョンを先頭（Newest-First）** に記録しています。各バージョンは **一般利用者向けの要約** と、第三者・AI 監査人向けの **変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）** で構成されています。

- 公式 Web 版バージョン履歴：[docs/changelog.html](https://hinatamaxxx.github.io/CryptDrive/changelog.html)
- 検証設計・安全性証明の解説：[docs/verification.html](https://hinatamaxxx.github.io/CryptDrive/verification.html)
- 第三者検証・1 コマンド追試ガイド：[VERIFY.md](VERIFY.md)

---

## 1.1.12（2026-12-30）

### 利用者向け要約（Highlights）
- **【新機能】保管庫ごとのドライバーレス「CLI・自動バックアップ専用モード」（`CliMode`）**：保管庫設定から個別に ON/OFF 切替可能（既定 OFF のため個人用保管庫は CLI・AI からのアクセスを拒否）。ON にした保管庫は Windows エクスプローラー左欄から非表示・ローカル容量 0 バイト・Dokan ドライバー不要のまま、アプリ内「CryptDriveで開く」と `CryptDrive.exe` の `ls` / `put` / `get` / `mv` / `rm`（DPAPI 自動解錠鍵利用・CLI への平文パスワード入力不要）で安全にスクリプト連携・自動バックアップできます。
- **Windows 11「Windows Update」風インライン更新 UX**：モーダルダイアログを廃し、画面上部 56px 固定高バナー（全状態でボタン位置ずれ `0.0 px`）で更新確認・ライブ進捗・`最終確認: YYYY/MM/DD HH:mm`・アプリ内更新完了バナー（`✓ バージョン X.Y.Z に更新しました`）を表示。権限が許す環境では `IStoreContext3` によりサイレント取得・適用し 2 段階 OS ポップアップを解消します。
- **2 端末同時編集・削除競合・255 文字ファイル名境界のデータ保護強化**：Google ドライブ側での複数端末同時上書き時に旧リビジョンを競合コピー退避（無通知上書きゼロ）、空フォルダー削除直後に別端末がファイルを足した場合の自動復帰（`UntrashAsync`）、HTTP 429/5xx リトライ前の版番再検証、255 UTF-16 文字境界と絵文字（サロゲートペア）対応の競合コピー名調整および Windows 長パス（`longPathAware`）対応を実装。
- **仮想 USB ドライブ（`Z:`）Store MSIX カスタムボリュームアイコン ＆ 安定性向上**：MSIX の `HKCU` レジストリ仮想化を回避しつつディスク書き込み 0 バイト・ワイルドカード一覧汚染なしで仮想 USB ドライブにカスタムアイコンを表示。未送信保存通知・メモリ解放競合防止・リネーム時の `ObjectId` 束縛も強化しました。
- **抜本的な検証基盤の再設計（Zero-Loophole Mechanical Verification Overhaul）**：実 C# コードに対する Roslyn デュアル構成（`DEFAULT` + `STORE_BUILD`）CFG 支配・データフロー静的検証（**37 変異サボタージュ自己証明**）、全本番メソッド分割台帳監査、Lean 4.37.1 公開証明の **純粋数学・データ安全コア 11 モジュール** への精鋭化、実バイナリ `Kill-9` 強制終了・更新復帰検証を導入しました。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- **CLI・自動バックアップ専用モード（`CliMode`）**：
  - `src/CryptDrive/Upload/VaultProfile.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Vaults.cs`, `src/CryptDrive/Windows/TrayApplication.cs`, `src/CryptDrive/Program.cs`
  - 保管庫ごとのオプトイン設定 `CliMode`（既定 `false`）を追加。`CliMode == true` の保管庫のみ `CryptDrive.exe ls`（`--recursive`, `--json`）・`put`（`--skip-unchanged`）・`get`・`mv`・`rm` を許可し、既定の個人保管庫は拒否。自動解錠鍵（DPAPI）で解錠しつつ `using` / `finally` で鍵バッファを即ゼロ消去。`RunVaultBridgeAsync` で旧 Cloud Files SyncRoot を確実に非表示化し、エクスプローラー非表示・ドライバー不要・ローカル一時コピーなしを維持。
- **2 端末同時編集・削除競合・リトライ安全境界**：
  - `src/CryptDrive/Vault/DriveVaultStorage.cs`, `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/IVaultStorage.cs`, `src/CryptDrive/Vault/NativeVaultBackend.cs`, `src/CryptDrive/Google/DriveApi.cs`
  - 2 端末同時上書き時に `revisions.list` で直前リビジョンを検出して競合コピーとして退避（サイレント上書き防止）。空フォルダー削除直後の別端末追加を検知した際の `UntrashAsync` 救済、HTTP `429` / `5xx` 再試行直前の `beforeRetry` 版番再検証、および `.c9r` 置換失敗時の `Untrash` 復帰を実装。
- **255 UTF-16 文字境界・サロゲートペア・長パス対応**：
  - `src/CryptDrive/Windows/CloudSyncRules.cs`, `src/CryptDrive/Upload/TransferQueue.cs`, `src/CryptDrive/app.manifest`, `src/CryptDrive/CryptDrive.csproj`
  - 255 UTF-16 コード単位境界での競合コピー・退避サフィックス付与を Unicode スカラー安全（サロゲートペア非分断）にクランプし、`app.manifest` へ `longPathAware` を宣言。
- **Cloud Files API（標準モード）＆ 仮想 USB ドライブ（Dokan v2）堅牢化**：
  - `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/FileHandles.cs`, `src/CryptDrive/Windows/LockedExplorerFolder.cs`, `src/CryptDrive/Windows/ShellSyncRootRegistration.cs`
  - `CfGetPlaceholderInfo`（`CF_PLACEHOLDER_BASIC_INFO`）による実 NTFS `USN` 比較、版番・`ObjectId` 束縛の `FetchDataAsync` ハイドレーション、`0/0` タイムスタンプ変化のみのプレースホルダー `IN_SYNC` 復旧と部分ダーティ状態の厳密分離、外部リンク境界チェックを強化。
  - `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`
  - 遅延 RAM 競合コミット失敗時の `RecordSaveFailureAndNotify` 発火保証、`RamCommitting` メモリ計上とオープンハンドル読み取り可視性の整合、通常・大文字小文字リネーム双方での `boundSourceObjectId` 無条件検証、および RAM 上の合成 `\autorun.inf`＋`\.cryptdrive-volume.ico`（ディスク書き込み 0 バイト・一覧非表示）による Store MSIX 仮想 USB カスタムボリュームアイコンを実装。
- **Windows Update 風インライン更新 UX ＆ UI 応答性改善**：
  - `src/CryptDrive/Windows/StorePackageUpdater.cs`, `src/CryptDrive/Windows/WinRt.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`, `src/CryptDrive/Upload/AppSettings.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Settings.cs`
  - 56px 固定高トップバナー、`StorePackageUpdateStatus`（48 バイト WinRT 構造体）による実ダウンロード進捗表示、`IStoreContext3` サイレント取得・適用、最終確認日時の永続化、更新後初回起動の完了バナーを実装。
  - `src/CryptDrive/Explorer/VaultExplorerWindow.Operations.cs`, `src/CryptDrive/Windows/VaultFilesInUse.cs`, `src/CryptDrive/Windows/TrayApplication.cs`
  - 再起動後も残存する一時展開コピーの使用中検知強化、`StartupRegistration.ReadAsync()` 非同期化による終了確認ダイアログの STA ブロック解消、非ブロッキングなクリップボード再試行を実装。
- **検証基盤の再設計（Verification Overhaul）**：
  - `formal/` を UI 定数・UI フラグの 2 モジュールを除いた **11 の純粋数学・データ安全 Lean 4.37.1 モジュール**（コア仕様 9 モジュール＋`EmitGoldenVectors.lean`＋`VerifyAll.lean`）へ精鋭化し、UI 寸法・視覚契約は実 WPF ウィンドウ描画テストへ完全一本化。
  - Roslyn デュアル構成（`DEFAULT` + `STORE_BUILD`）CFG 支配・`ISymbol`/メンバーパス束縛データフロー静的検証（`await` 分断・ハンドル閉鎖後の TOCTOU 失効検査を含む、**37 変異サボタージュで検証**）、全本番メソッド分割台帳監査、実バイナリ `Kill-9` 強制終了・更新復帰検証を整備。

---

## 1.1.11（2026-12-29）

### 利用者向け要約（Highlights）
- **標準モード（Cloud Files API）の未送信ローカル編集ファイル保護を強化**：保管庫ロックや同期フォルダー整理時に、`CfGetPlaceholderInfo` で部分同期・未同期（ダーティ）プレースホルダーを厳密判定し、未送信のローカル編集ファイルや 0 バイト編集ファイルの誤削除を防止。
- **クラウド削除・置換のベースライン同一性 ＆ 種別検証**：ごみ箱移動・置換直前に同期ベースライン同一性およびファイル／フォルダー種別一致、ならびに厳密な後順（post-order）削除を強制。
- **仮想 USB ハンドルの `ObjectId` 束縛 ＆ F2 リネーム時の誤移動防止**：Dokan ハンドル操作の `ObjectId` 束縛を強化し、専用エクスプローラーで `F2` 名前変更中に `Alt+↑` / `Alt+←` / `Alt+→` が誤爆しないようブロック。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/FileHandles.cs`, `src/CryptDrive/Windows/LockedExplorerFolder.cs`, `src/CryptDrive/Upload/LocalCleanup.cs`：`CfGetPlaceholderInfo` による `0` バイト／部分同期ダーティプレースホルダーの非削除保証を徹底。
- `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/NativeVaultBackend.cs`, `src/CryptDrive/Vault/IVaultBackend.cs`, `src/CryptDrive/Google/DriveApi.cs`：削除・置換前の同期ベースライン一致とファイル／フォルダー種別検証、厳密な後順削除を実装。
- `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`：オープンハンドルごとの `ObjectId` 束縛を徹底し、別ファイル差し替え後の誤書き込み・誤操作を遮断。
- `src/CryptDrive/Explorer/VaultExplorerWindow.cs`, `src/CryptDrive/Explorer/VaultExplorerWindow.Operations.cs`：`F2` インライン改名中のグローバルナビゲーションショートカット（`Alt+↑` / `Alt+←` / `Alt+→`）を遮断。
- `formal/LicenseAndSisterKeyContract.lean`, `formal/VerifyAll.lean`：検証ベクターを更新。

---

## 1.1.10（2026-12-28）

### 利用者向け要約（Highlights）
- **VFS・仮想 USB・Cloud Files のデータ安全ハードニング ＆ 並行ハザード 0 件化**：同期・検索索引・転送キュー・トレイ管理の競合箇所を一掃し、静的解析による並行ハザード 0 件を達成。
- **4 層テスト分類と共有コアの重複排除**：検証テストを 4 階層（`Gate` / `Deep` / `LiveOs` / `Smoke`）へ明確に分類し、テストと本番共有コアの冗長実装を整理。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`, `src/CryptDrive/Vault/NativeVault.Search.cs`, `src/CryptDrive/Upload/TransferQueue.cs`：ロック境界・非同期キャンセル・状態遷移を簡素化し、共有状態の並行競合を解消。
- `src/CryptDrive/Google/DriveApi.cs`, `src/CryptDrive/Google/GoogleAccounts.cs`, `src/CryptDrive/Google/GoogleAuth.cs`, `src/CryptDrive/Windows/TrayApplication.cs`, `src/CryptDrive/Windows/TransferStatusWindow.cs`：マルチアカウント再認証・転送ウィンドウ状態の競合を整理。
- `src/CryptDrive/Explorer/VaultExplorerWindow.cs`, `src/CryptDrive/Upload/CryptDriveWindow.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Vaults.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Documents.cs`, `src/CryptDrive/Program.cs`：共通 UI・ドキュメント表示・起動経路を整理。

---

## 1.1.9（2026-12-28）

### 利用者向け要約（Highlights）
- **初回起動でメイン画面と無料「デモ保管庫」へ直接アクセス**：初回起動時のブロッキングな設定ポップアップを廃止し、左ナビの全タブを常時操作可能に改善。無料体験版起動後すぐデモ保管庫を体験できるようになりました。
- **OAuth 接続設定ウィザード刷新 ＆ 柔軟な購入前確認導線**：ウィザード内で Muse 拡張案内・プロンプトコピー・JSON 選択を常時操作可能に整理。OAuth 設定前後どちらでも購入でき、未設定時は 1 段階の事前確認ダイアログを表示します。
- **Windows Server 2025 / Cloud Files 互換性 ＆ 公開検証キット整備**：`CfSetPinState` 後のオプロックハンドル再取得および `404` 時の USB 保存救済を追加し、公開リポジトリの検証ワークフローを完全 fail-closed 化。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Upload/CryptDriveWindow.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Vaults.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`：メイン画面直行オンボーディング、永続ウィザードフレーム（外側再構築 0 回）、ソフトな購入前 OAuth 確認ダイアログ、12 言語同期を実装。
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/SyncRootManager.cs`, `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`：Windows Server 2025 で `CfSetPinState` がハンドルを無効化する挙動への対応（同一性検証付きオプロック再オープン）と、`404` 応答時の USB 保存救済を実装。
- `formal/` 全モジュール・`golden-vectors.json` を公開リポジトリ検証キットへ同梱し、GitHub Actions（`verify.yml`）の Lean 4.37.1 カーネル監査と非スキップ監査を強制。

---

## 1.1.8（2026-12-23）

### 利用者向け要約（Highlights）
- **姉妹アプリ間 OAuth 接続キー共有（12 言語）**：PlainDrive / CryptDrive 間で登録済みの個人用 Google Cloud OAuth クライアント JSON を 1 クリックで安全に取り込める機能を追加。
- **2 フェーズ Cloud Files 完了 ＆ 仮想 USB 未送信保存ガード**：Cloud Files 同期完了と Dokan 未送信 RAM データの保護（ロック・終了・再認証待機時の確認と自動保護）を根治。
- **ダイアログ下部ボタン統一（RoleFooter UX）＆ 公開検証ガイド `VERIFY.md` 新設**：左キャンセル・右青 OK のボタン配置と等高レイアウトを統一し、第三者追試ガイド `VERIFY.md` と `ZeroGapModelCheckingAndDstTests`（BFS／DST／サボタージュ自己証明）を公開。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`, `src/CryptDrive/Windows/SyncState.cs`, `src/CryptDrive/Windows/ShellSyncRootRegistration.cs`：2 フェーズ CFAPI 完了、Dokan 未送信 RAM 保留キューの世代保全、`SyncState`・`DemoVault` の競合根治、冗長な `bool` フラグ削除を実施。
- `src/CryptDrive/Upload/CryptDriveWindow.Account.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Settings.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Vaults.cs`, `src/CryptDrive/Upload/Dialogs.cs`：姉妹アプリ OAuth 共有導線・RoleFooter ダイアログ統一・12 言語完全同期を実施。
- `VERIFY.md`・`tests/CryptDrive.Tests/ZeroGapModelCheckingAndDstTests.cs`・`tests/CryptDrive.Tests/DocsCodeTruthInvariantTests.cs` を導入。

---

## 1.1.7（2026-12-21）

### 利用者向け要約（Highlights）
- **Cloud Files / Dokan 状態機械の大幅統合（-542 行）**：重複していたファイルシステム状態管理を単一状態機械へ統合し、保守性と安全性を向上。
- **ファイルシンボリックリンク遮断 ＆ 終了時の一時展開コピー優先掃除**：リパースポイント／シンボリックリンク経由の意図しない同期・漏洩を防ぎ、終了時に `%TEMP%\CryptDrive-open` の一時コピーを最優先で片付けるように改善。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`, `src/CryptDrive/Windows/TrayApplication.cs`, `src/CryptDrive/Windows/StartupRegistration.cs`, `src/CryptDrive/Windows/StorePackageUpdater.cs`：状態機械統合、シンボリックリンク拒否、終了シーケンスでの一時ファイル優先クリーンアップを実施。
- `src/CryptDrive/Vault/DriveVaultStorage.cs`, `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Upload/TransferQueue.cs`, `src/CryptDrive/Upload/UploadChecks.cs`, `src/CryptDrive/Explorer/VaultExplorerWindow.Operations.cs`：転送前検証・一時ファイル整理・12 言語同期を更新。

---

## 1.1.6（2026-12-20）

### 利用者向け要約（Highlights）
- **暗号・ストリーミングバッファのゼロ消去を徹底**：ストリーミングパイプおよび AES-SIV 中間バッファの使用後ゼロ消去（`CryptographicOperations.ZeroMemory`）を漏れなく強化。
- **`.c9s` 長い名前 ＆ メタデータフォルダーの削除境界強化**：`.c9s` エントリと内部メタデータフォルダーの誤削除防止およびバッチリカバリを強化。決定論ステートマシンファザー（`DeterministicStateMachineFuzzTests`）を導入。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Crypto/CryptomatorFormat.cs`, `src/CryptDrive/Crypto/CryptomatorVaultCreator.cs`：AES-SIV・ストリーミング暗号化パイプ中間バッファの即座ゼロ消去を徹底。
- `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/NativeVault.Directories.cs`, `src/CryptDrive/Vault/DriveVaultStorage.cs`, `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`：`.c9s` 曖昧エントリ／メタデータフォルダーの削除境界チェックと一括復旧を強化。

---

## 1.1.5（2026-12-20）

### 利用者向け要約（Highlights）
- **仮想 USB ドライブ `Cleanup` 保存失敗時の RAM 救済・自動再送・競合別名保存**：回線断や版競合・親フォルダー消失時でも未確定編集（16 MiB 以下）を最大 64 MiB の RAM 保留キューで保護し、自動再送または競合コピー退避する仕組みを実装。
- **祖先物理ノードのライブ検証付き削除**：削除直前に保管庫ルートから対象親までの全祖先 `dir.c9r` をキャッシュなしで検証し、移動済みアイテムの誤削除を根絶。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`, `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/TrayApplication.cs`：64 MiB 上限 RAM 保留キュー、SHA-256 照合による重複競合コピー防止、親消失時のルート退避、Cloud Files リフレッシュ改善を実装。
- `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/NativeVault.Directories.cs`, `src/CryptDrive/Vault/NativeVault.Reads.cs`, `src/CryptDrive/Vault/DriveVaultStorage.cs`, `src/CryptDrive/Google/DriveApi.cs`：祖先物理ノード検証付き削除、先読みウィンドウ最適化を実装。

---

## 1.1.4（2026-12-19）

### 利用者向け要約（Highlights）
- **アプリ内 Microsoft Store 更新 ＆ 安全な自動再起動**：転送中やファイル使用中を尊重しつつ、アプリ内から Store 更新の確認・適用・安全な再起動を行える機能を追加。
- **プライバシーポリシーとバージョン履歴の拡充**：アンインストール時のローカル残存ファイルと Store 通信先を 12 言語で詳細明記。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/StorePackageUpdater.cs`, `src/CryptDrive/Windows/WinRt.cs`, `src/CryptDrive/Windows/AppUpdater.cs`, `src/CryptDrive/Windows/StoreLicense.cs`, `src/CryptDrive/Windows/TransferShutdownGuard.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`：WinRT `StoreContext` による安全な更新確認・適用・再起動フローを実装。

---

## 1.1.3（2026-12-19）

### 利用者向け要約（Highlights）
- **macOS / iOS との Unicode NFD ファイル名相互運用を改善**：Mac や iPhone の Cryptomator から作成された NFD 濁点・半濁点ファイル名を Windows で正常に認識・操作できるよう改善。
- **異常データ・境界ケース耐性の強化**：1601 年以前のタイムスタンプを持つ一時ファイル掃除、循環参照 `dir.c9r` 検知、破損・切り詰め DPAPI レコードへの耐性を強化。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/NativeVault.Directories.cs`, `src/CryptDrive/Crypto/CryptomatorFormat.cs`, `src/CryptDrive/Explorer/VaultExplorerWindow.Operations.cs`, `src/CryptDrive/Explorer/VaultFileSystem.cs`, `src/CryptDrive/Upload/TransferQueue.cs`：NFD/NFC 相互運用・循環 `dir.c9r` ガード・日時境界および破損 DPAPI 復旧処理を実装。

---

## 1.1.2（2026-12-19）

### 利用者向け要約（Highlights）
- **オンライン Store ライセンス復元 ＆ ウィザード遷移の安定化**：購入復元後の画面遷移およびウィザード状態の引き継ぎを堅牢化。
- **スタートメニューの起動アイコン整合**：アプリ本体と専用エクスプローラーのスタートメニュー表示アイコンを統一。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/StoreLicense.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`, `src/CryptDrive/StorePackage/AppxManifest.xml`：オンライン権利照会後のウィザード状態遷移とパッケージ起動定義を修正。

---

## 1.1.1（2026-12-19）

### 利用者向け要約（Highlights）
- **新規インストール・購入復元時のオンライン Store 権利照会を修正**：別 PC への再導入や「購入を復元」実行時に Microsoft Store へオンラインで最新の `FullLicense` 権利を照会するよう修正。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/StoreLicense.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Store.cs`：`GetAppLicenseAsync` のキャッシュのみ参照による未反映を防ぎ、オンライン購入復元経路を確立。

---

## 1.1.0（2026-12-18）

### 利用者向け要約（Highlights）
- **【大型機能】仮想 USB ドライブ モード（`D:`〜`Z:`・Dokan Library v2 別途導入）を追加**：保管庫ごとに「標準モード（Cloud Files API）」と「仮想 USB ドライブ モード（ローカル SSD 消費 0 バイト・RAM 上 32 KiB チャンク復号・16 MiB 以下直接編集・16 MiB 超順次ストリーミング送信）」を切り替えられるデュアルマウント構成へ進化。
- **アップロード高速化 ＆ 12 言語活用ガイド拡充**：専用エクスプローラーの並列プリフライト・直接暗号化転送を高速化し、12 言語の実践ガイドと Store ショーケースを整備。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Windows/DokanUsbDriveProvider.cs`（新設）：`Environment.SystemDirectory` フルパス固定の `dokan2.dll` ロード、`DokanOptions.RemovableDrive | CurrentSession`、32 KiB チャンク RAM 復号、`System.IO.Pipelines` ストリーミングアップロードを実装。
- `src/CryptDrive/Upload/VaultProfile.cs`, `src/CryptDrive/Upload/CryptDriveWindow.Vaults.cs`, `src/CryptDrive/Program.cs`：保管庫単位のマウント方式切替と安全ドレインを実装。

---

## 1.0.3（2026-12-14）

### 利用者向け要約（Highlights）
- **体験版セットアップ UX・3 択終了ダイアログ・12 言語完全展開**：無料体験版からのデモ保管庫導線を洗練し、アプリ終了・ウィンドウ終了の 3 択確認ダイアログを整備。アプリ UI・公式サイト・デモ保管庫・ガイド・Store 掲載文を 12 言語へ展開。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Upload/CryptDriveWindow.cs`, `src/CryptDrive/Localization/*.json`（12 言語）, `docs/`（12 言語 Web・デモ保管庫・動画・スクリーンショット）：体験版導入導線と 12 言語完全同期を完了（`1.0.1`・`1.0.2` のデモ保管庫事前体験・文言改善を統合）。

---

## 1.0.0 初版公開（2026-12-13）

### 利用者向け要約（Highlights）
- **Microsoft Store 初版リリース（`9PDQ866BBNL0`／買い切り永続アドオン `FullLicense` `9MX7KCVV53L5`）**：Windows 11（64 ビット）向けに、Cryptomator Vault Format 8（`AES-256-GCM`＋`AES-SIV`＋`scrypt`）互換の暗号化保管庫を Google ドライブへ直接マウント・アップロードできるアプリを初版公開。
- **ドライバー不要の標準モード（Cloud Files API `cldapi.dll`）＋ 専用エクスプローラー**：一時コピーなしの直接暗号化アップロード、保管庫内 0 バイト移動・コピー、AES-256-GCM 暗号化ローカル検索索引（`Ctrl+F`）、複数 Google アカウント同時サインイン、1 クリック即時ロック・非表示、設定不要の閲覧専用デモ保管庫、12 言語対応を搭載。

### 変更されたモジュール・技術詳細（Changed Subsystems & Verification Evidence）
- `src/CryptDrive/Crypto/CryptomatorFormat.cs`, `src/CryptDrive/Crypto/CryptomatorVaultCreator.cs`：Cryptomator Vault Format 8（`SIV_GCM`）・RFC 3394・RFC 5297・RFC 7914 自前実装。
- `src/CryptDrive/Vault/NativeVault.cs`, `src/CryptDrive/Vault/DriveVaultStorage.cs`, `src/CryptDrive/Google/DriveApi.cs`, `src/CryptDrive/Google/GoogleAuth.cs`：開発者サーバーなし・BYOK Google Cloud OAuth（`127.0.0.1`＋PKCE `S256`＋DPAPI）と自前 Drive API v3 クライアント。
- `src/CryptDrive/Windows/CloudFilesProvider.cs`, `src/CryptDrive/Windows/SyncRootManager.cs`, `src/CryptDrive/Explorer/VaultExplorerWindow.cs`：WinRT 直接 vtable 呼び出しによる MSIX 対応 Cloud Files 統合と Windows 11 Fluent 2 専用エクスプローラー。
