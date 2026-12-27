# CryptDrive

[日本語](../../README.md) | **English** | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** is a Windows 11 app that **encrypts and uploads files straight to Google Drive with zero local storage used** (**compatible with Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Drag & drop or copy/move files into the **built-in Explorer**—modeled after Windows File Explorer's look and features—for zero-local-storage direct upload, or use the integrated **Windows File Explorer** when you want to keep files locally too while seeing real online (cloud-only ☁) / offline (saved on PC ✓) status.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-en-dark.gif">
    <img src="../assets/gifs/hero-vault-en.gif" alt="CryptDrive preview: built-in explorer, drag-and-drop direct encrypted uploads, Windows File Explorer integration, and 1-click lock" width="880">
  </picture>
</p>

Both filenames and file contents inside a vault are encrypted with AES-256 on your PC before upload (the password-protected key file `masterkey.cryptomator`, modification timestamps, file sizes, item counts, and the vault folder name itself are stored unencrypted on Google Drive).

- **Built-in Explorer modeled after Windows File Explorer's look and features—zero learning curve**: Use tabs, address bar, Navigation pane, 7 view modes, marquee selection, `F2` rename, instant `Ctrl+F` search (via an encrypted local search index), and Light/Dark themes with the exact same familiar feel as Windows File Explorer.
- **Drag & drop or copy/move into the built-in Explorer to encrypt and upload straight to Google Drive with zero local storage used**: Drag & drop or copy/move (`Ctrl+X`→`Ctrl+V` / `Ctrl+C`→`Ctrl+V`) from Windows File Explorer into the built-in Explorer to encrypt both filenames and file contents in memory and stream them straight to Google Drive—invisible to Google (helping protect against automated scan false-positives and account bans) and consuming zero local storage for file payloads even on huge external HDD/SSD transfers (small management data such as operation logs, sync records, and the search index are stored locally). Moving and copying items inside a vault runs entirely in the cloud (`0` bytes downloaded).
- **When you want to keep files locally too, just use Windows File Explorer (online / offline status (☁/✓) & 1-click hide)**: Integrated per vault into Windows File Explorer so you can keep files on your PC whenever needed. Get real online (cloud-only ☁) / offline (saved on PC ✓) status icons and right-click **"Free up space"**—features that Cryptomator + Google Drive for Desktop could not provide—along with everyday auto-unlock and 1-click lock & hide before stepping away or sharing your screen (the notification area's **"Recent activity"** panel also shows real decrypted filenames).
- **Dual-Mount Architecture per Vault (0-Byte Local SSD Virtual USB Drive `D:`/`Z:` + Driver-Free Standard Mode) & Cryptomator Compatibility**: Default **Standard Mode** connects directly via Windows 11 native Cloud Files API (`cldapi.dll`) with zero external drivers, no Google Drive for Desktop, and no administrator privileges. Optionally install open-source **`Dokan` Library v2** separately to enable **Virtual USB Drive Mode (`D:`–`Z:`)**, mounting vaults outside "This PC" in File Explorer's sidebar with **0 bytes of local SSD file consumption** (real-time 32 KiB RAM chunk decryption for smooth video seeking, direct editing for files <= 16 MiB, streaming upload for new copies > 16 MiB; export locally first for > 16 MiB partial overwrites). Supports **12 languages**, live on Microsoft Store, and is **fully interoperable with Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** on iPhone/Android (legacy `SIV_CTRMAC` unsupported).

Supported OS: **Windows 11 (64-bit)** | Supported cloud: **Google Drive**.

> **Product Identification (Non-Affiliation Notice)**: CryptDrive is an independent Windows app created by independent developer `hinatamaxxx`. It is not affiliated with "abylon CRYPTDRIVE" by abylonsoft, Google LLC (Google Drive), or Skymatic GmbH (Cryptomator).

---

## Download (Microsoft Store)

Official distribution is through the **Microsoft Store** (free app download + one-time in-app add-on): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Free app download + one-time purchase (single payment, no subscription)**: Download for free and launch straight into the main window—just click **"Open in CryptDrive"** on the Demo Vault card to open the online-fetched read-only Demo Vault right away with zero OAuth setup or Google sign-in. To use your own vaults, you can verify your free OAuth connection key before purchase (if OAuth is not configured yet, a pre-purchase confirmation notice is shown), then purchase the one-time durable in-app add-on (single payment, no monthly subscription) to sign in with Google, verify Google Drive read/write access, and use your own Google Drive (free tier or spacious plans such as `Google AI Plus / Pro / Ultra`, etc.) as-is with all features unlocked and no limits on vaults, files, or capacity.
- **No administrator privileges & automatic updates**: The Microsoft Store version installs without admin rights and receives updates automatically. Permitted for both personal and business/commercial use.
- **One-time Google Drive API setup required only when using your own vaults**: No setup is needed to try the Demo Vault. When using your own vaults, create a free personal Desktop OAuth connection key (JSON, ~5–10 minutes) in your own Google Cloud project once. Follow the [Google API Setup Guide](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=en) ([Markdown](../google-api-setup-guide.md)), or simply copy-paste the prompt into the Chrome extension [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Feature Previews (GIFs)

### 1. Encrypt & Upload Files Straight to Google Drive with Zero Local Storage Used

Files are encrypted in memory and streamed directly to Google Drive without creating temporary copies on local storage. Even large transfers from an external SSD or HDD will not fill up your C: drive (operation logs, sync state, and the search index are stored locally).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-en-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-en.gif" alt="Dragging and dropping files into the built-in explorer for direct encrypted upload without temporary copies on local storage" width="840">
  </picture>
</p>

### 2. Windows File Explorer Integration & 1-Click Lock and Hide for Screen Sharing

Use auto-unlock for everyday external-drive-like access, and lock in 1 click before stepping away or sharing your screen to hide the vault immediately from File Explorer.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-en-dark.gif">
    <img src="../assets/gifs/lock-and-tray-en.gif" alt="Windows File Explorer integration and 1-click lock and hide demo" width="840">
  </picture>
</p>

### 3. Automatic Local AES-256 Encryption of Filenames (`.c9r`) and Contents

Before upload, CryptDrive automatically encrypts filenames (AES-SIV) and file contents (AES-256-GCM in 32 KiB chunks) on your PC. Because it is compatible with Cryptomator Vault Format 8, you can also open the same vault on your smartphone.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-en-dark.gif">
    <img src="../assets/gifs/cipher-transform-en.gif" alt="How filenames and file contents are converted to .c9r ciphertext on your PC before saving to Google Drive" width="840">
  </picture>
</p>

### 4. Instant Light / Dark Theme Switching (Native 12-Language UI)

Switch between Light and Dark themes instantly across all open windows and the notification area panel from **General → Appearance (theme)**.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-en.gif" alt="One-click switching between Light mode and Dark mode in app settings" width="840">
</p>

---

## Official Website & Documentation

- **Official Website (Overview, Comparison, FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=en
- **Google Drive API Setup Guide (~5–10 min, illustrated)**: [Web Guide](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=en) / [Markdown (Japanese)](../google-api-setup-guide.md)
- **Practical Guides & Articles (7 Articles)**: [Guides Index](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=en)
  - [How to Mount Encrypted Google Drive as a 0-Byte Local SSD Virtual USB Drive (D:/Z:) on Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=en)
  - [Encrypted Vault Workflow to Free Up an SSD Filled with AI Outputs and Large Video or Image Libraries](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=en)
  - [How to Store Sensitive Personal Data and Private Hobby Files Encrypted on Google Drive | Free Local Storage While Hiding Filenames](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=en)
  - [How to Hide Private Folders Before Screen Sharing or Stepping Away | 1-Click Lock Vault Workflow](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=en)
  - [How to Encrypt Google Drive on Windows 11 | Practical Client-Side Encryption Guide](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=en)
  - [Can You Password-Protect a Google Drive Folder? Official Limits and Safe Solutions](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=en)
  - [How to Use Cryptomator Vaults on Windows Without WinFsp or Sync Apps | Direct Windows Cloud Files API](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=en)
  - [Google Drive Encryption Software Comparison for Windows | CryptDrive, Cryptomator, VeraCrypt & OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=en)
- **Support & Troubleshooting**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=en
- **Contact & Feature Request Form**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=en
- **Privacy Policy**: [Privacy Policy (Web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=en) / [docs/privacy.html](../privacy.html)
- **Technical Architecture**: [docs/architecture.md](../architecture.md)
- **AI Agent Setup Guide**: [AGENTS.md](../../AGENTS.md)

---

## Getting Started (4 Steps)

1. **Prepare your Google connection key (JSON) (one-time, free, ~5–10 min)**
   Create a "Desktop app" OAuth key in your own Google Cloud project. Follow the [Google API Setup Guide](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=en) ([Markdown](../google-api-setup-guide.md)), or paste the setup prompt into the Chrome extension [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Connect to Google Drive**
   Open the wizard from **"Open Google Drive setup guide…"** (or **"Account"** in Settings), select your downloaded JSON (or click **"Enter ID manually"** to enter Client ID and Client Secret), and click **"Register and check key"** / **"Register and sign in to Google"**. During sign-in, a 3-step multilingual guide modal appears; when the browser (synced to CryptDrive's display language) shows "Google hasn't verified this app", select **Advanced** → **Go to (app name)** → **check the Google Drive permission box and click Continue**. You can also add additional Google accounts from **"+ Add Google account…"** on the same screen and stay signed in to multiple accounts simultaneously.
3. **Set up a vault**
   - **Create a new vault**: Click **"Create new vault"** at top right and complete 3 steps: (1) Name → (2) Location (default `/My Drive/CryptDrive`) → (3) Password (8+ characters). Be sure to save the **recovery key** shown immediately after creation.
   - **Import an existing vault on Google Drive**: Click **"Import existing vault"** → **"Find vaults in Google Drive"** to discover existing Cryptomator vaults directly.
   - **Migrate a local Cryptomator vault**: Use **"Move a vault on this PC to Google Drive"** to upload it as ciphertext (your original local vault is not deleted).
   - *Tip*: We recommend **creating a single vault and organizing subfolders inside it like a D: drive** so you only need to manage one password.
4. **Unlock and open**
   Click **"Unlock"** on the vault card, enter your password, and click **"Open in CryptDrive"** to start using it right away.

---

## App Interface

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/explorer-dark.webp">
        <img src="../assets/screenshots/en/explorer.webp" alt="Built-in Explorer">
      </picture>
      <br><strong>Built-in Explorer</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/vaults-dark.webp">
        <img src="../assets/screenshots/en/vaults.webp" alt="Vault List & Auto-Unlock Settings">
      </picture>
      <br><strong>Vault List & Auto-Unlock Settings</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/transfer-dark.webp">
        <img src="../assets/screenshots/en/transfer.webp" alt="Transfer Speed Graph & Progress">
      </picture>
      <br><strong>Transfer Speed Graph & Progress</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/activity-dark.webp">
        <img src="../assets/screenshots/en/activity.webp" alt="Notification Area Recent Activity & Storage">
      </picture>
      <br><strong>Notification Area Recent Activity & Storage</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/vault-dark.webp">
        <img src="../assets/screenshots/en/vault.webp" alt="Vault Settings & Recovery Key Management">
      </picture>
      <br><strong>Vault Settings & Recovery Key Management</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/en/general-dark.webp">
        <img src="../assets/screenshots/en/general.webp" alt="Theme & 12-Language Display Settings">
      </picture>
      <br><strong>Theme & 12-Language Display Settings</strong>
    </td>
  </tr>
</table>

### Settings Window (Left Navigation)

- **Vaults**
  Registered vault cards are grouped in collapsible sections by Google account in registration order. When signed in to multiple Google accounts at once, you can unlock and use vaults from different accounts in parallel without switching accounts. The top bar provides **"Lock all vaults"**, **"Import existing vault"**, and **"Create new vault"**. Each card displays vault status, local folder location, action buttons (**"Unlock"** / **"Lock"**, **"Open in CryptDrive"**, **"Open in File Explorer"**, **"Settings"**), and the **"Unlock automatically on this PC"** switch.
- **Account**
  Supports simultaneous sign-in to multiple Google accounts, showing each connected account's email address, free storage, and registered vault count. Add accounts via **"+ Add Google account…"** (with a 12-language, 3-step OAuth guide modal), use the top-right **"⋯"** menu on each card for **"Sign out…"** (locks only that account's unlocked vaults first) or **"Remove account…"** (removes that account's registered vaults, auto-unlock keys, search indexes, and local vault folders while leaving encrypted data on Google Drive untouched), sign back in to signed-out accounts, or switch the shared Google API JSON key.
- **General**
  Includes **"Appearance (theme)"** (Light / Dark / Automatic with instant switching), display language (12 languages: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), auto-start at Windows sign-in, notification area icon click behavior, delete confirmation dialog toggle for CryptDrive Explorer, and a shortcut to Windows Credential Manager.
- **Updates**
  Check your current version and update status (the Microsoft Store version updates automatically through the Store).
- **About**
  View the app version, compatibility details, setup guide, CryptDrive license terms, and third-party notices directly inside the app.

### Notification Area Icon & "Recent activity" Panel

- **Default behavior**: Left-click or right-click opens the vertical Windows 11 OneDrive-style panel in the notification area; left double-click opens CryptDrive Explorer (customizable in **"General"**).
- **Recent activity**: Displays active transfers and recent history (uploads, downloads, saves to PC, moves, copies, renames, deletions, and errors) newest first. History is kept only in memory and cleared when a vault is locked. Free storage for each connected Google account is displayed at the bottom.

---

## Everyday Usage

### CryptDrive Explorer

Manage vaults directly with the familiar feel of Windows 11 File Explorer: tabs, address bar, Navigation pane, 7 view modes, `F2` rename, `Delete`, marquee selection (additive when item checkboxes are enabled), `Ctrl+N` new window, `Ctrl+F` search, `Ctrl+L` to view the actual local path, and Windows 11 Fluent 2 Light/Dark contrast hierarchy.

- **Uploads**: Drag and drop, **"Add files…"**, **"Add folder…"**, or `Ctrl+V` from Windows File Explorer. Uploads are encrypted and streamed without creating temporary copies on local storage. A transfer window with a speed graph and smooth 60fps progress bar lets you pause, resume, or cancel, and transfers continue even if you close the explorer window. During transfers, native Windows APIs prevent automatic sleep, verify local and Google Drive free space in advance, and warn before OS shutdown/restart.
- **Move & copy inside a vault**: Drag, `Ctrl+X` → `Ctrl+V`, or `Ctrl+C` → `Ctrl+V`. Runs entirely in the cloud with zero downloading or re-uploading. You can also paste copied items into Windows File Explorer.
- **Open files**: Open videos, audio, and documents in your default apps (online-only files download with a progress indicator, and edits sync back to the vault).
- **Save to PC…**: Decrypt and export selected files or folders to any folder on your PC (checks destination free space first and avoids overwriting duplicates by naming them `Name (2)`).
- **Deletion & multi-device sync**: Deletions run non-optimistically after confirmation, moving files (including folder contents with per-file progress) to Google Drive Trash (recoverable from Google Drive within 30 days, though shown by their encrypted `.c9r` names in Trash). Changes from other devices are checked every minute, and concurrent edits keep both versions without overwriting. Temporary files such as `desktop.ini`, `Thumbs.db`, `.DS_Store`, Office lock files (`~$*`, etc.), `*.tmp`, `*.crdownload`, and `*.part` are automatically excluded from cloud sync.

### Native Windows File Explorer (Recommended Split: Standard Mode vs. Virtual USB Drive)

Unlocked vaults work directly inside Windows File Explorer and disappear immediately when locked. Because the mount mode can be **chosen per vault**, we recommend picking the mode that fits each workload:

- **Standard Mode (Explorer Integration, Default) = Everyday Editable Files**: Best for daily Office documents (Word / Excel / PowerPoint), notes, PDF annotations, active work/project files, offline access on the go, and PCs where you prefer not to install extra drivers (Dokan). Only opened files are cached locally on your PC, so reopening and saving match local SSD speed with zero size restriction on overwriting files over 16 MiB (right-click **"Always keep on this device"** or **"Free up space"** anytime to switch between offline and online-only).
- **Virtual USB Drive Mode (`D:`–`Z:`, with separately installed Dokan) = Videos, Scanned/Digitized E-Books & Backup Vaults**: Best for video libraries (movies, recordings, and OBS captures with smooth seeking), scanned/digitized e-books & comics (opening large PDF / ZIP / CBZ archives directly in a viewer), generative AI image & photo archives, and cold backups you rarely modify. Because only the required 32 KiB chunks are decrypted on the fly in RAM, even opening tens of GB consumes **0 bytes of local SSD file space**, with no "Free up space" cleanup and no decrypted file cache left behind after locking.
- **Recommended Dual-Vault Setup & Bulk Upload Tip**: Unlock two separate vaults side by side—for example, **"Daily & Documents" in Standard Mode** and **"Videos, Digitized E-Books & Backups" in Virtual USB Mode (`Z:`)**—to get the best of both worlds (moving files between two separate vaults requires decrypt-and-re-encrypt transfer since each vault has its own master key, so keep related items in folders inside one vault). Also, **when bulk-uploading hundreds of files, drag & drop (or paste) directly into "CryptDrive Explorer" above rather than copying through `Z:` or an integrated folder**: it checks existing destination folders in parallel (up to 6 at a time) without local SSD double-writes, and avoids Windows Explorer icon/thumbnail reads and Windows Defender read-back scans mid-upload for the fastest, steadiest transfers.

---

## Unlocking & Security

- **Password handling & strength**: Your password is never stored anywhere and never leaves your PC. A local copy of the vault key file (`masterkey.cryptomator`) is protected with Windows DPAPI for fast verification. New vaults require at least 8 characters, and we strongly recommend a **long multi-word passphrase or random string from a password manager** to protect against offline brute-force attempts.
- **Unlock automatically on this PC (on by default when creating/unlocking/importing)**: When enabled, the vault unlock key (not your password) is saved to Windows Credential Manager (DPAPI-protected) as `CryptDrive: <Vault Name>` (because **"Unlock automatically on this PC next time"** is checked by default in the create, unlock, and import dialogs, untick it or turn off the switch on the vault card on portable or shared PCs; re-enabling it from off to on on the vault card always requires re-entering your password).
- **Lock**: Locks immediately in 1 click as long as no transfer is running and no other app holds a file open (including read handles such as media playback). Zeroes the in-memory vault key bytes and hides the Navigation pane entry and online-only placeholders (removing the local folder only when no local files remain). Auto-unlock keys remain in Credential Manager across locks (to delete the key, turn off **"Unlock automatically on this PC"** on the vault card, or remove the vault/account). Opened or pinned files remain decrypted in `%USERPROFILE%\CryptDrive` even after locking—reclaim them via right-click **"Free up space"** or lock Windows with `Win+L` when stepping away.
- **Threat model, boundaries & 4-layer verifiable security assurance (see [SECURITY.md](../../SECURITY.md))**: Because `masterkey.cryptomator` resides on Google Drive, confidentiality depends on password strength (hardware-key or passkey-backed encryption is not supported). Modification timestamps, file sizes, item counts, and the vault folder name are unencrypted, and deletion, rollback, or ciphertext swapping by an attacker with write access to Google Drive cannot be detected. The OAuth scope is full Drive access (`drive`). While no paid third-party manual code or cryptography audit has been conducted, transparency and safety are backed by 4 verifiable layers: ① **Microsoft Store official review & Microsoft-signed MSIX-only distribution** (no standalone `.exe` distributed outside the Store), ② **Full public source code on GitHub & private vulnerability reporting via [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) & Dependabot continuous vulnerability monitoring**, and ④ **Zero developer servers** (direct PC ⇄ official Google API HTTPS communication and automated RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8 test-vector verification).
- **Recovery key (`XXXX-XXXX-…`)**: Allows unlocking and resetting your password if forgotten. View it anytime from **"Settings"** → **"Show recovery key…"** (requires password confirmation); copying keeps it out of Windows clipboard history and cloud sync.
- **Password change & `.bkup` behavior**: Only the key file is rewritten, so password changes finish instantly. Matching Cryptomator's specification, the previous key file backup (`masterkey.cryptomator.XXXXXXXX.bkup`) is retained. If you suspect password compromise, create a new vault and move your data rather than only changing the password.
- **Vault removal (2-step confirmation)**: **"Remove from list…"** removes the vault entry, auto-unlock key, File Explorer integration, and local vault folder (including offline copies) on this PC while leaving the Google Drive vault intact. **"Delete vault…"** (red button) requires password confirmation and typing `delete my data` to move the vault to Google Drive Trash and clean up local files.

---

## Migrating From or Coexisting With Cryptomator

CryptDrive reads and writes Vault Format 8 (`SIV_GCM`) directly without conversion, so it is **not a one-way migration**. You can use CryptDrive on Windows and Cryptomator on macOS, Linux, and smartphones with the exact same vault.

| Item | Cryptomator Compatibility Specification |
| --- | --- |
| Filenames | AES-SIV encrypted (`.c9r`); names over 220 characters are split into `.c9s` folders |
| File contents | AES-256-GCM (32 KiB chunks) |
| Folder structure | `dir.c9r` with backup `dirid.c9r` |
| Master key file | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); password changes in either app remain mutually unlockable |
| Key file backups | `masterkey.cryptomator.XXXXXXXX.bkup` (first 4 bytes of SHA-256); existing backups are preserved |
| Recovery key | **Different display format** (Cryptomator uses 44 English words; CryptDrive uses alphanumeric `XXXX-XXXX-…`). Both represent the same underlying vault key, so existing 44-word recovery keys remain valid in Cryptomator |

Cryptographic primitives (scrypt, AES-SIV, RFC 3394, etc.) are verified against published RFC test vectors in automated tests. See [docs/architecture.md](../architecture.md) for details.

---

## Google Drive Limits

Specifications as of November 2026. Check [Google Drive API usage limits](https://developers.google.com/workspace/drive/api/guides/limits) for current values.

| Limit | Value | Impact in CryptDrive |
| --- | --- | --- |
| Upload quota | Up to 750 GB per day per account | Large migrations span multiple days (uploads can resume after ~24 hours) |
| Storage capacity | Google account storage (shared with Gmail & Photos) | Free space is shown in **"Account"** and the notification area panel |
| Max file size | Up to 5 TB per file | No practical limit |
| Unverified app user cap | Up to 100 total users | Ample for personal, family, or small-group use |
| Sign-in expiration | 7 days if Publishing status is "Testing" | Follow the guide to set **"In production"** so re-login is not needed |
| API cost | Free for normal usage | No charges as long as no billing account is linked |

---

## Privacy, Uninstallation & Troubleshooting

### Privacy

In the current Google Drive integration, CryptDrive operates no developer servers; all vault data travels directly over HTTPS between your PC and Google Drive API (separately, read-only `GET`/`HEAD` requests containing no user data are sent to GitHub Pages for the sign-in completion page, setup guide reachability check, `ai-prompts.json` prompt text, and pre-purchase Demo Vault files. In the Microsoft Store version, purchase and license verification uses only Microsoft Store and the native Windows `Windows.Services.Store` API, with no developer server involved). OAuth tokens and cached key copies are protected with Windows DPAPI, local search indexes are encrypted with AES-256-GCM, and zero telemetry or analytics are sent. *(Note: If future updates add integrations such as OneDrive, authentication or network communication mechanisms may change and will be disclosed in release notes and the Privacy Policy.)* See the [Privacy Policy](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=en) ([docs/privacy.html](../privacy.html)) for details.

### Uninstallation

Uninstall CryptDrive from Windows **Settings → Apps → Installed apps**. Your encrypted vaults on Google Drive remain untouched.

With the Microsoft Store version, **auto-unlock keys in Credential Manager** and **decrypted local files in `%USERPROFILE%\CryptDrive`** remain after uninstallation. If you no longer need them, either turn off **"Unlock automatically on this PC"** on each vault card (or use **"⋯" → "Remove account…"** on each card in **"Account"** to remove that account's auto-unlock keys and local vault folders together) before uninstalling, or manually delete `CryptDrive:` entries in Windows Credential Manager and `%USERPROFILE%\CryptDrive` afterward.

### Troubleshooting

| Symptom | Common Cause & Fix |
| --- | --- |
| `redirect_uri_mismatch` | OAuth client type is not **"Desktop app"** |
| `access_denied` / app blocked | Publishing status is still **"Testing"** — click **"Publish app"** under Audience |
| Sign-in expires after ~7 days | Publishing status is still **"Testing"** |
| Google Drive access was not granted | The Google Drive permission checkbox was unchecked on the consent screen |
| Daily upload limit reached | Google Drive's 750 GB/day cap — retry after ~24 hours |
| "Folder/File in Use" when overwriting on Virtual USB Drive | Overwriting into a folder (especially with large `.exe` / `.msi` installers) while it is open in File Explorer can briefly conflict with Windows Defender scanning or Explorer icon extraction. Wait a few seconds (up to a few dozen seconds for large installers) and click **Try Again**, or close the destination folder before copying |

For the Microsoft Store version, daily operation logs are written to `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Version History

*Built after the v0.7–v0.18 (2026/10–11) prototyping and full rewrite era, eliminating all external tool dependencies in favor of a pure C# encryption engine and native Windows 11 integration.*

- **v1.1.7** (2026/12/21): Consolidated and streamlined internal state management across Standard mode and Virtual USB Drive mode, improving change-detection accuracy during concurrent sync; strengthened external symlink and junction exclusion safeguards in Standard mode, prioritized cleanup of temporary viewing files and shutdown responsiveness on app exit and Windows shutdown, and improved encryption key memory zeroing when vault bridges stop.
- **v1.1.6** (2026/12/20): Strengthened in-memory zeroing (wipe) during large-file Virtual USB Drive streaming writes and encrypted filename operations; improved partial-failure recovery for folder expansion in Standard mode, cryptographic header authentication when syncing empty files, and deletion safeguards for long filenames (.c9s) and specially named folders.
- **v1.1.5** (2026/12/20): Added automatic retry and conflict-copy preservation for transient network drops or edit conflicts when saving on Virtual USB Drives, write-protected mounting for read-only shared folders, and protection for files moved out during folder deletion; improved video playback read-ahead stability, change sync responsiveness in vaults with many folders, and retry backoff on errors.
- **v1.1.4** (2026/12/19): Added in-app Microsoft Store update check and safe "Update & restart" (protects active transfers & open vault files, catches external Store updates, and restarts cleanly); expanded Privacy Policy uninstall notes.
- **v1.1.3** (2026/12/19): Improved macOS / iOS Cryptomator NFD (decomposed) filename compatibility, pre-1601 file timestamp handling, and automatic recovery of corrupted local state files.
- **v1.1.2** (2026/12/19): Aligned Start Menu shortcuts 1:1 so "CryptDrive" always opens Settings and "CryptDrive Explorer" always opens the built-in Explorer.
- **v1.1.1** (2026/12/19): Improved online Microsoft Store license restoration right after installing on another PC and when clicking "Restore purchase".
- **v1.1.0** (2026/12/18): Added Virtual USB Drive mode (Dokan, D:–Z:) with 0 bytes of local SSD usage; added search clear (×) button, automatic trashed/deleted cloud vault detection, browser sign-in foreground return, and 16:9 Settings layout polish.
- **v1.0.3** (2026/12/14): Initial Microsoft Store release (12 languages, zero-setup read-only Demo Vault, pre-purchase OAuth key check guard, and free AI setup prompt).

---

## Developers & License

### Building From Source (.NET 10 SDK required)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Microsoft Store MSIX package and Store visual assets
```

To let an AI agent assist with setup, see [AGENTS.md](../../AGENTS.md).

### License

The source code is public. Anyone may view and audit it, and **you are free to build CryptDrive from source for your own use, whether personal or business** ([LICENSE.txt](../../LICENSE.txt)). The Microsoft Store version is also permitted for both personal and business/corporate use.

However, distributing, publishing, sharing, or selling compiled executables, installers, packages, or modified versions to third parties is prohibited. Self-built binaries do not auto-update; if you want ready-to-use installation with automatic updates, please obtain CryptDrive from the Microsoft Store.

CryptDrive is provided **"AS IS"** without warranty of any kind; however, this exclusion does not apply to damages caused by the copyright holder's willful misconduct or gross negligence, or where exclusion or limitation of liability is not permitted under the Consumer Contract Act of Japan or other applicable mandatory consumer protection laws. Where the copyright holder is liable for slight negligence under the Consumer Contract Act of Japan or other applicable laws, liability is capped at the amount actually paid by you for the software license. You are solely responsible for maintaining independent backups of important files on separate media (see [LICENSE.txt](../../LICENSE.txt) and the [Privacy Policy](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=en) for details).

Third-party components used internally (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) are licensed under their respective MIT Licenses ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); self-contained Windows native runtime binaries under Microsoft .NET Library / Windows SDK redistribution licenses; the optional `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] for Virtual USB Drive mode is not bundled and is installed separately by users who choose to use it). The encryption engine, Google Drive API v3 client, and CryptDrive Explorer (`src/CryptDrive/Explorer`) are implemented in C# based on public specifications, the .NET 10 WPF Fluent theme (MIT), and public Windows APIs (see [docs/architecture.md](../architecture.md)).
