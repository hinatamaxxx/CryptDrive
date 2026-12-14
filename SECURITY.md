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

CryptDrive は開発者サーバーを持たないクライアント側暗号化（Client-Side Encryption）アプリです。保管庫のデータ通信は利用者の PC と Google（`www.googleapis.com` / `accounts.google.com` / `oauth2.googleapis.com`）の間で直接 HTTPS により行われます（これとは別に、ログイン完了ページ `auth-complete.html` と設定ガイド `google-api-setup-guide.html` の到達確認のためのユーザー情報を含まない `GET`/`HEAD` 要求を `hinatamaxxx.github.io` へ送信します。また、Microsoft Store 版はライセンス確認と更新取得で Microsoft Store と通信します）。

- **対象となる主な領域**
  - Cryptomator Vault Format 8（`SIV_GCM`：AES-SIV / AES-256-GCM / scrypt / RFC 3394）の暗号実装および鍵管理
  - Windows DPAPI・Windows 資格情報マネージャーを用いた OAuth トークン・自動解錠キー・ローカル検索索引の保護
  - Windows Cloud Files API 連携やローカルファイル操作におけるパストラバーサル、権限逸脱、意図しない復号データの漏えい・消失
- **脅威モデルと設計上の境界（導入前に知っておくべき制約）**
  - **パスワード強度への依存（オフライン総当たり）：** パスワード自体は PC の外に出ませんが、64 バイトの保管庫マスター鍵はパスワードから `scrypt` で導出した鍵で保護した鍵ファイル（`masterkey.cryptomator`）として Google ドライブ上の保管庫フォルダーに保存されます。したがって、保管庫フォルダーを入手した第三者やクラウド事業者に対してはオフラインでのパスワード総当たり試行が可能であり、機密性はパスワードの強度に直接依存します（ハードウェア鍵やパスキーで守った鍵による暗号化には対応していません）。パスワード変更ではマスター鍵自体は変わらず旧鍵ファイルが `masterkey.cryptomator.*.bkup` として残るため、弱いパスワードで作った保管庫や漏えいの恐れがある保管庫は、新しい保管庫を作成してデータを移してください。
  - **暗号化されないメタデータ：** 暗号化されるのは保管庫内のファイル内容とファイル名です。各ファイルの更新日時（`modifiedTime`）、暗号文サイズから推測できる平文サイズ、ファイル数・フォルダー件数、Google ドライブ上の保管庫フォルダー名、および `masterkey.cryptomator` / `vault.cryptomator` の存在は暗号化されません。
  - **Google ドライブへの書き込み権限を持つ攻撃者（改ざん・巻き戻し・入れ替え）：** Cryptomator Vault Format 8 ではファイル内容の暗号文がファイル名やパスに結び付いていないため、Google ドライブへの書き込み権限を奪った攻撃者によるファイルの削除、旧版への巻き戻し、別ファイルの暗号文との入れ替えは検知できません。
  - **OAuth スコープとローカル更新トークン：** 本アプリは保管庫の検索・保存先選択・変更フィード取得のため `openid` / `email` およびドライブ全体の `https://www.googleapis.com/auth/drive` スコープを使用します。ログイン後の更新トークンは Windows DPAPI で保護して PC に保存されるため、同じ Windows ユーザー権限で動作するマルウェアや他者は Google パスワードや 2 段階認証を経ずにドライブへアクセスできます。
  - **第三者監査の有無：** CryptDrive は外部の人間の専門家・第三者機関によるセキュリティ監査や暗号監査を受けていません。検証は複数の AI モデルによるクロスレビュー・別スレッド検証、RFC テストベクター自動テスト、および開発者本人の実機検証によって行っており、誰でも中身を確認できるようソースコードを公開しています。
- **対象外となる領域**
  - 利用者の PC がすでにマルウェアに感染している状態や、物理的な盗難・ロック解除済み端末への直接アクセスによるメモリ読み取りや、`%USERPROFILE%\CryptDrive` 配下の復号済みローカルファイルへのアクセス（共用 PC では Windows ユーザーアカウントを分け、「このPCで自動解錠する」をオフにし、使い終わったファイルは右クリック「空き領域を増やす」でローカル実体を解放し、離席時は `Win+L` で画面ロックする運用を推奨しています）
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

CryptDrive is a client-side encryption desktop application with zero developer servers. All vault data traffic flows directly over HTTPS between your PC and Google (`www.googleapis.com`, `accounts.google.com`, `oauth2.googleapis.com`). Separately, the app sends user-data-free reachability checks (`GET`/`HEAD`) to `hinatamaxxx.github.io` for the sign-in completion page (`auth-complete.html`) and setup guide (`google-api-setup-guide.html`); Microsoft Store builds communicate with Microsoft Store for license checks and updates.

- **In Scope**
  - Cryptomator Vault Format 8 (`SIV_GCM`: AES-SIV, AES-256-GCM, scrypt, RFC 3394 AES Key Wrap) cryptography and key handling
  - Local protection of OAuth tokens, optional auto-unlock keys (Windows DPAPI / Windows Credential Manager), and the encrypted local search index
  - Path traversal, privilege/boundary issues, unintended plaintext exposure, or data-loss bugs in Windows Cloud Files API integration or local file handling
- **Threat Model & Security Boundaries**
  - **Password-strength dependency (offline brute-force):** Your password never leaves your PC, but the 64-byte vault master key is wrapped with a key derived from your password (`scrypt`) and stored as `masterkey.cryptomator` inside the vault folder on Google Drive. Anyone holding the vault folder (including Google, someone with a leaked share link, or a compromised Google account) can attempt offline password guessing against `masterkey.cryptomator`, so confidentiality directly depends on password strength (hardware-key or passkey-backed encryption is not supported). Changing a password only re-wraps the existing master key and retains the previous wrapped file as `masterkey.cryptomator.*.bkup`; if a vault used a weak password or may have leaked, create a new vault with a strong long passphrase and move your data.
  - **Unencrypted metadata on Google Drive:** File contents and filenames inside a vault are encrypted, whereas modification timestamps (`modifiedTime`), file sizes (which reveal plaintext length), file/folder counts, the vault folder's own name on Google Drive, and the presence of `masterkey.cryptomator` / `vault.cryptomator` are not encrypted.
  - **Active attacker with Google Drive write access:** In Cryptomator Vault Format 8, file content ciphertexts are not cryptographically bound to their filename or path. An attacker with write access to Google Drive can delete files, roll back older versions, or swap ciphertexts between files without detection.
  - **Full `drive` OAuth scope & local refresh token:** CryptDrive requests `openid`, `email`, and the full `https://www.googleapis.com/auth/drive` scope (to discover vaults, list folders, and read the Drive change feed). Because the refresh token is stored locally on your PC protected by Windows DPAPI, malware or another person running under your Windows user session can access Google Drive without re-entering your Google password or 2FA.
  - **No third-party human security audit:** CryptDrive has not undergone a third-party human security or cryptographic audit. Verification relies on multi-AI cross-review and fresh-session checks, automated RFC test-vector verification, and daily hands-on testing by the developer. The source code is published on GitHub so anyone can inspect it.
- **Out of Scope**
  - Compromised host machines (active malware, memory inspection) or physical access to an unlocked device, including decrypted files on disk under `%USERPROFILE%\CryptDrive` (on shared PCs, use separate Windows user accounts, keep auto-unlock disabled, free local copies via right-click "Free up space", and lock Windows with `Win+L` when stepping away)
  - Third-party service outages or platform behavior of Google Drive, Google Cloud, or Microsoft Store
  - Misconfiguration of the user's own Google Cloud project or leakage of the user's own OAuth client JSON
  - Unsupported legacy Cryptomator vaults (`SIV_CTRMAC` created before Cryptomator 1.7)

### Response Expectations (Solo Developer, Best-Effort)

CryptDrive is maintained by an independent solo developer (`hinatamaxxx`). There is no 24/7 SLA or paid bug bounty program, but every legitimate report is taken seriously and handled in good faith.

- **Initial acknowledgement target**: Within **3–7 days** on a best-effort basis.
- **Fix & disclosure**: Once reproduced and assessed, a fix will be released via the Microsoft Store and pushed to this repository, followed by coordinated publication of an advisory if appropriate.
