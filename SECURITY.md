# セキュリティポリシー / Security Policy

[日本語](#日本語) | [English](#english)

---

## 日本語

CryptDrive のセキュリティ向上にご協力いただきありがとうございます。本リポジトリでは、誰でも暗号化や同期の仕組みを閲覧・監査できるようソースコードを公開しています。

### 脆弱性の報告方法（非公開）

セキュリティ上の脆弱性を発見された場合は、**公開の GitHub Issue・Pull Request・SNS 等には詳細を投稿せず**、GitHub Security Advisories の **非公開報告（Private vulnerability reporting）** をご利用ください。

1. 本リポジトリ上部の **Security** タブを開きます。
2. **Advisories** → **Report a vulnerability** をクリックします（または [こちらから直接報告](https://github.com/hinatamaxxx/CryptDrive/security/advisories/new) できます）。
3. 可能な範囲で以下の情報を添えてお送りください。
   - 該当する CryptDrive のバージョンおよび Windows のバージョン
   - 脆弱性の概要と想定される影響
   - 再現手順（可能であれば最小限の検証手順）

未公開の脆弱性（ゼロデイ）の詳細や悪用手順を公開 Issue に記載すると、修正版が配布される前に他の利用者が危険にさらされる恐れがあります。協調的開示（Coordinated Vulnerability Disclosure）へのご協力をお願いいたします。

### サポート対象バージョン

セキュリティ修正は、Microsoft Store で配信している**最新のリリース版**（および本リポジトリの `main` ブランチ）を対象に提供します。

### 対象範囲とクライアント側暗号化アーキテクチャの前提

CryptDrive は開発者サーバーを持たないクライアント側暗号化（Client-Side Encryption）アプリです。保管庫のデータ通信は利用者の PC と Google（`www.googleapis.com` / `accounts.google.com` / `oauth2.googleapis.com`）の間で直接 HTTPS により行われます（これとは別に、ユーザー情報を含まない読み取り専用の静的ファイル取得・到達確認の `GET`/`HEAD` 要求を `hinatamaxxx.github.io` へ送信します：ログイン完了ページ `auth-complete.html`、設定ガイド `google-api-setup-guide.html`、AI 設定プロンプト `ai-prompts.json`〔内蔵オフラインフォールバック付き〕、および任意の閲覧専用デモ保管庫 `demo-vault/`。また、Microsoft Store 版はライセンス確認と更新取得で Microsoft Store と通信します）。

- **対象となる主な領域**
  - Cryptomator Vault Format 8（`SIV_GCM`：AES-SIV / AES-256-GCM / scrypt / RFC 3394）の暗号実装および鍵管理
  - Windows DPAPI・Windows 資格情報マネージャーを用いた OAuth トークン・自動解錠キー・ロック時の同期済みファイル記録等の保護、および保管庫マスター鍵から HKDF-SHA256（`CryptDrive.SearchIndex.v1`）で導出した鍵によるローカル検索索引の AES-256-GCM 暗号化保護
  - Windows Cloud Files API（`cldapi.dll`）連携、仮想 USB ドライブ モード（`Dokan` Library v2 の `System32\dokan2.dll` 固定パス読み込みおよびローカル SSD 消費 0 バイトの RAM チャンク復号）、ローカルファイル操作におけるパストラバーサル、権限逸脱、意図しない復号データの漏えい・消失
- **脅威モデルと設計上の境界（導入前に知っておくべき制約）**
  - **パスワード強度への依存（オフライン総当たり）：** パスワード自体は PC の外に出ませんが、64 バイトの保管庫マスター鍵はパスワードから `scrypt` で導出した鍵で保護した鍵ファイル（`masterkey.cryptomator`）として Google ドライブ上の保管庫フォルダーに保存されます。したがって、保管庫フォルダーを入手した第三者やクラウド事業者に対してはオフラインでのパスワード総当たり試行が可能であり、機密性はパスワードの強度に直接依存します（ハードウェア鍵やパスキーで守った鍵による暗号化には対応していません）。パスワード変更ではマスター鍵自体は変わらず旧鍵ファイルが `masterkey.cryptomator.*.bkup` として残るため、弱いパスワードで作った保管庫や漏えいの恐れがある保管庫は、新しい保管庫を作成してデータを移してください。
  - **暗号化されないメタデータ：** 暗号化されるのは保管庫内のファイル内容とファイル名です。各ファイルの更新日時（`modifiedTime`）、暗号文サイズから推測できる平文サイズ、ファイル数・フォルダー件数、Google ドライブ上の保管庫フォルダー名、および `masterkey.cryptomator` / `vault.cryptomator` の存在は暗号化されません。
  - **Google ドライブへの書き込み権限を持つ攻撃者（改ざん・巻き戻し・入れ替え）：** Cryptomator Vault Format 8 ではファイル内容の暗号文がファイル名やパスに結び付いていないため、Google ドライブへの書き込み権限を奪った攻撃者によるファイルの削除、旧版への巻き戻し、別ファイルの暗号文との入れ替えは検知できません。
  - **OAuth スコープとローカル更新トークン：** 本アプリは保管庫の検索・保存先選択・変更フィード取得のため `openid` / `email` およびドライブ全体の `https://www.googleapis.com/auth/drive` スコープを使用します。ログイン後の更新トークンは Windows DPAPI で保護して PC に保存されるため、同じ Windows ユーザー権限で動作するマルウェアや他者は Google パスワードや 2 段階認証を経ずにドライブへアクセスできます。
  - **第三者監査の有無と 4 層の検証可能なセキュリティ・配布基盤：** CryptDrive は有償の第三者セキュリティ診断会社による手動コード・暗号監査は未実施ですが、利用者が検証できる以下の 4 層の仕組みと開発者による実機検証・複数 AI モデルによるクロスレビューで透明性と安全性を担保しています。
    1. **Microsoft Store 公式審査 ＆ Microsoft デジタル署名 MSIX のみでの配布：** ストア外の単体 `.exe` 配布は行わず、リリースごとに Microsoft Store の自動マルウェアスキャンおよび公式審査を通過した Microsoft デジタル署名済み MSIX パッケージのみを配信しています。
    2. **GitHub 全ソースコード公開 ＆ 非公開脆弱性報告窓口（Private Vulnerability Reporting）：** 暗号化・同期の全実装を GitHub 上で公開して誰でも検証可能にするとともに、[GitHub Security Advisories](https://github.com/hinatamaxxx/CryptDrive/security/advisories/new) による非公開の脆弱性報告窓口を常設しています。
    3. **GitHub Secret Scanning（Push Protection）＆ Dependabot 脆弱性アラート：** リポジトリ上で秘密情報の混入を push 時に自動遮断するとともに、`DokanNet`・`Vanara` などの依存パッケージに対する既知 CVE を Dependabot で常時監視しています。
    4. **開発者サーバーゼロ設計 ＆ 自動 RFC テストベクター検証：** 保管庫ファイル・パスワード・回復キー・OAuth トークンは一切の開発者サーバーを経由せず、利用者の PC と Google 公式 API の間で直接 HTTPS 通信します。また暗号実装は RFC 3394 / RFC 5297（AES-SIV）の公開テストベクターおよび Cryptomator Vault Format 8 互換テストに対する自動テストで継続検証しています。
- **対象外となる領域**
  - 利用者の PC がすでにマルウェアに感染している状態や、物理的な盗難・ロック解除済み端末への直接アクセスによるメモリ読み取り、または標準モードで開いた・常時保持したファイルが復号状態で残る `%USERPROFILE%\CryptDrive` 配下のローカルファイルへのアクセス（なお、仮想 USB ドライブ モードでは保管庫ファイルはメモリ〔RAM〕上でのみ復号されるため、PC へ明示的に書き出したファイルを除きロック後にローカル SSD へは 0 バイトも残りません。共用 PC では Windows ユーザーアカウントを分け、「このPCで自動解錠する」をオフにし、標準モードで使い終わったファイルは右クリック「空き領域を増やす」でローカル実体を解放し、離席時は `Win+L` で画面ロックする運用を推奨しています）
  - Google ドライブ / Google Cloud / Microsoft Store 側のサービス仕様や障害
  - 利用者ご自身の Google Cloud プロジェクト設定ミスや、管理下の OAuth JSON キーの漏えい
  - 非対応である Cryptomator 旧形式（`SIV_CTRMAC`）の保管庫

### 対応の目安（個人開発・ベストエフォート）

CryptDrive は個人開発者（`hinatamaxxx`）が保守しています。24 時間体制の SLA やバグバウンティ（金銭的報奨金）制度は設けていませんが、ご報告いただいた内容には誠実に向き合います。

- **初回応答の目安**：原則として **3〜7 日以内** の確認・返信を目指します（状況により前後する場合があります）。
- **修正と公開**：再現・影響範囲の確認後、修正版を Microsoft Store へ配信し、リポジトリへ反映したうえで必要に応じて Security Advisory を公開します。

---

## English

Thank you for helping keep CryptDrive secure. This repository publishes the source code so anyone can inspect and audit the encryption and sync implementation.

### Reporting a Vulnerability (Privately)

If you discover a security vulnerability, **please do NOT post details in a public GitHub Issue, Pull Request, or on social media**. Instead, please report it privately via GitHub Security Advisories (**Private vulnerability reporting**):

1. Go to the **Security** tab of this repository.
2. Select **Advisories** → **Report a vulnerability** (or open [the private report form directly](https://github.com/hinatamaxxx/CryptDrive/security/advisories/new)).
3. Whenever possible, please include:
   - The CryptDrive version and Windows version
   - A concise description of the issue and its potential impact
   - Steps to reproduce (minimal proof of concept if applicable)

Publishing unpatched (zero-day) vulnerability details or exploit steps publicly puts users at risk before a fix can be delivered. Thank you for practicing Coordinated Vulnerability Disclosure.

### Supported Versions

Security fixes are provided for the **latest release** distributed via the Microsoft Store (and the `main` branch of this repository).

### Scope & Client-Side Encryption Architecture

CryptDrive is a client-side encryption desktop application with zero developer servers. All vault data traffic flows directly over HTTPS between your PC and Google (`www.googleapis.com`, `accounts.google.com`, `oauth2.googleapis.com`). Separately, the app sends user-data-free read-only `GET`/`HEAD` requests to `hinatamaxxx.github.io` for the sign-in completion page (`auth-complete.html`), setup guide reachability check (`google-api-setup-guide.html`), plain-text AI setup prompts (`ai-prompts.json`, with built-in offline fallback), and optional read-only Demo Vault ciphertext files (`demo-vault/`); Microsoft Store builds communicate with Microsoft Store for license checks and updates.

- **In Scope**
  - Cryptomator Vault Format 8 (`SIV_GCM`: AES-SIV, AES-256-GCM, scrypt, RFC 3394 AES Key Wrap) cryptography and key handling
  - Local protection of OAuth tokens, optional auto-unlock keys, and locked-state sync records (Windows DPAPI / Windows Credential Manager), as well as the local search index encrypted with AES-256-GCM using a key derived via HKDF-SHA256 (`CryptDrive.SearchIndex.v1`) from the vault key
  - Path traversal, privilege/boundary issues, unintended plaintext exposure, or data-loss bugs in Windows Cloud Files API (`cldapi.dll`) integration, Virtual USB Drive Mode (`Dokan` Library v2 fixed-path `System32\dokan2.dll` loading and 0-byte local SSD RAM chunk decryption), or local file handling
- **Threat Model & Security Boundaries**
  - **Password-strength dependency (offline brute-force):** Your password never leaves your PC, but the 64-byte vault master key is wrapped with a key derived from your password (`scrypt`) and stored as `masterkey.cryptomator` inside the vault folder on Google Drive. Anyone holding the vault folder (including Google, someone with a leaked share link, or a compromised Google account) can attempt offline password guessing against `masterkey.cryptomator`, so confidentiality directly depends on password strength (hardware-key or passkey-backed encryption is not supported). Changing a password only re-wraps the existing master key and retains the previous wrapped file as `masterkey.cryptomator.*.bkup`; if a vault used a weak password or may have leaked, create a new vault with a strong long passphrase and move your data.
  - **Unencrypted metadata on Google Drive:** File contents and filenames inside a vault are encrypted, whereas modification timestamps (`modifiedTime`), file sizes (which reveal plaintext length), file/folder counts, the vault folder's own name on Google Drive, and the presence of `masterkey.cryptomator` / `vault.cryptomator` are not encrypted.
  - **Active attacker with Google Drive write access:** In Cryptomator Vault Format 8, file content ciphertexts are not cryptographically bound to their filename or path. An attacker with write access to Google Drive can delete files, roll back older versions, or swap ciphertexts between files without detection.
  - **Full `drive` OAuth scope & local refresh token:** CryptDrive requests `openid`, `email`, and the full `https://www.googleapis.com/auth/drive` scope (to discover vaults, list folders, and read the Drive change feed). Because the refresh token is stored locally on your PC protected by Windows DPAPI, malware or another person running under your Windows user session can access Google Drive without re-entering your Google password or 2FA.
  - **No third-party human security audit & 4 verifiable security and distribution assurance layers:** CryptDrive has not undergone a paid manual penetration test or cryptographic code audit by a third-party security firm. Instead, transparency and integrity are backed by the following 4 verifiable layers alongside multi-AI cross-review and hands-on developer testing:
    1. **Microsoft Store certification & Microsoft digitally signed MSIX-only distribution:** CryptDrive does not distribute standalone `.exe` installers; every release is delivered exclusively as a Microsoft digitally signed MSIX package after automated malware scanning and Microsoft Store certification.
    2. **Full public GitHub source code inspection & GitHub Private Vulnerability Reporting:** The complete encryption and sync source code is published on GitHub for open inspection, paired with a dedicated private vulnerability reporting channel via [GitHub Security Advisories](https://github.com/hinatamaxxx/CryptDrive/security/advisories/new).
    3. **GitHub Secret Scanning (with Push Protection) & Dependabot vulnerability alerts:** Secret Scanning with Push Protection guards the repository against leaked credentials, while Dependabot continuously monitors dependencies (such as `DokanNet` and `Vanara`) for known CVEs.
    4. **Zero-developer-server architecture & automated RFC test-vector suite:** Vault files, passwords, recovery keys, and OAuth tokens never touch any developer server—all vault traffic flows directly over HTTPS between your PC and official Google APIs, and cryptographic primitives are continuously verified against public RFC 3394 / RFC 5297 (AES-SIV) test vectors and Cryptomator Vault Format 8 interoperability tests.
- **Out of Scope**
  - Compromised host machines (active malware, memory inspection) or physical access to an unlocked device, including decrypted files on disk under `%USERPROFILE%\CryptDrive` for files opened or pinned in Standard Mode (by contrast, Virtual USB Drive Mode decrypts vault files only in RAM, leaving 0 bytes on local SSD after lock except for files explicitly exported to your PC; on shared PCs, use separate Windows user accounts, keep auto-unlock disabled, free Standard Mode local copies via right-click "Free up space", and lock Windows with `Win+L` when stepping away)
  - Third-party service outages or platform behavior of Google Drive, Google Cloud, or Microsoft Store
  - Misconfiguration of the user's own Google Cloud project or leakage of the user's own OAuth client JSON
  - Unsupported legacy Cryptomator vaults (`SIV_CTRMAC` created before Cryptomator 1.7)

### Response Expectations (Solo Developer, Best-Effort)

CryptDrive is maintained by an independent solo developer (`hinatamaxxx`). There is no 24/7 SLA or paid bug bounty program, but every legitimate report is taken seriously and handled in good faith.

- **Initial acknowledgement target**: Within **3–7 days** on a best-effort basis.
- **Fix & disclosure**: Once reproduced and assessed, a fix will be released via the Microsoft Store and pushed to this repository, followed by coordinated publication of an advisory if appropriate.
