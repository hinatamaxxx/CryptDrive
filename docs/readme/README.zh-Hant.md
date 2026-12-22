# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | **繁體中文** | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** 是一款 Windows 11 應用程式，可**將檔案加密並在零本機儲存空間占用下直接上傳至 Google 雲端硬碟**（**相容 Cryptomator 1.7 以上版本的 Vault Format 8 / `SIV_GCM`**）。將檔案拖放或複製／移動至外觀與功能皆貼合 Windows 檔案總管的**「專用檔案總管」**，即可不消耗本機容量直接上傳；**想同時在本機保留檔案時，只要使用整合的「Windows 檔案總管」**，就能一邊確認線上（僅雲端 ☁）／離線（已儲存於電腦 ✓）狀態，一邊照常操作。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-zh-Hant-dark.gif">
    <img src="../assets/gifs/hero-vault-zh-Hant.gif" alt="CryptDrive 運作預覽：專用檔案總管、拖放直接加密上傳、Windows 檔案總管整合與一鍵鎖定" width="880">
  </picture>
</p>

保管庫內的檔名與檔案內容都會先在您的電腦本機以 AES-256 加密後才上傳（受密碼保護的金鑰檔 `masterkey.cryptomator`，以及修改日期、檔案大小、項目數量與保管庫資料夾本身名稱則不加密，直接儲存在 Google 雲端硬碟中）。

- **外觀與功能貼合 Windows 檔案總管、零學習門檻的「專用檔案總管」**：多分頁、網址列、瀏覽窗格、7 種檢視切換、框選、`F2` 重新命名、`Ctrl+F` 快速搜尋（本機加密搜尋索引）與淺色／深色佈景主題一應俱全，與 Windows 檔案總管操作手感完全一致，毫不生疏。
- **拖放或移動／複製到專用檔案總管即可直接加密上傳（零本機容量消耗）**：從 Windows 檔案總管拖放或複製貼上（移動 `Ctrl+X`→`Ctrl+V`／複製 `Ctrl+C`→`Ctrl+V`）到專用檔案總管，即可在記憶體中將檔名與檔案內容同步加密並直接上傳至 Google 雲端硬碟——Google 端無法窺見內容（防範自動掃描誤判與停權風險），即使從外接 HDD / SSD 傳輸大型檔案也不會占用電腦儲存空間（運作記錄、同步紀錄與搜尋索引等少量管理資料會保存在本機）。保管庫內的移動與複製也完全在雲端完成（下載 `0` 位元組）。
- **想同時在本機保留檔案時，直接使用「Windows 檔案總管」即可（線上／離線狀態（☁／✓）確認 & 一鍵隱藏）**：每個保管庫皆獨立整合至 Windows 檔案總管，需要在電腦端保留檔案時直接用平時的 Windows 檔案總管即可。支援過去「Cryptomator＋Google 雲端硬碟電腦版」做不到的線上（僅雲端 ☁）／離線（已儲存於電腦 ✓）狀態檢視與右鍵**「釋放空間」**，平時自動解鎖、離座或分享螢幕時一鍵鎖定並隱藏（通知區域的**「最近的活動」**也會顯示解密後的原始檔名）。
- **依保管庫可選的雙掛載架構（0 位元組本機 SSD 虛擬 USB 磁碟機 `D:`/`Z:` ＋ 免驅動標準模式）與 Cryptomator 相容**：預設**標準模式**直連 Windows 11 原生 Cloud Files API（`cldapi.dll`），無須額外驅動、電腦版 Google 雲端硬碟或管理員權限；另行安裝開源 **`Dokan` Library v2** 還可啟用**虛擬 USB 磁碟機模式（`D:`–`Z:`）**，在檔案總管左側欄「本機」外以 **0 位元組本機 SSD 檔案佔用**掛載（RAM 32 KiB 區塊即時解密流暢播放大影片，支援 <= 16 MiB 直接編輯與 > 16 MiB 新副本串流上傳；> 16 MiB 的局部覆寫請先儲存至本機再複製）。完整支援 **12 種語言**、已上架 Microsoft Store，並與 **Cryptomator 1.7+（Vault Format 8 / `SIV_GCM`）** 雙向相容（不支援舊版 `SIV_CTRMAC`）。

支援作業系統：**Windows 11（64 位元）**｜支援雲端空間：**Google 雲端硬碟**。

> **產品識別（非關聯聲明）**：CryptDrive 為個人開發者 `hinatamaxxx` 製作的獨立 Windows 應用程式，與德國 abylonsoft 公司的「abylon CRYPTDRIVE」、Google LLC（Google 雲端硬碟）及 Skymatic GmbH（Cryptomator）皆無任何關聯。

---

## 取得方式（Microsoft Store）

官方發行管道為 **Microsoft Store**（主程式免費下載 + 應用程式內一次性買斷附加元件）：https://apps.microsoft.com/detail/9PDQ866BBNL0

- **主程式免費下載 + 一次性買斷（無月費訂閱）**：免費下載後，於首次啟動的設定精靈按下**「免設定試用示範保管庫」**，無需設定 OAuth 連線金鑰也不需登入 Google，即可直接透過網路開啟唯讀示範保管庫體驗操作。若要使用自己的保管庫，請先於購買前完成 OAuth 連線金鑰簡易確認，再購買應用程式內永久買斷附加元件（一次付清、無訂閱制），即可實際登入 Google 並確認 Google 雲端硬碟讀寫，直接使用您自己的 Google 雲端硬碟（免費方案或 `Google AI Plus / Pro / Ultra` 等大容量方案），不限保管庫數、檔案數與容量使用全部功能。
- **無需管理員權限・自動更新**：Microsoft Store 版本無需系統管理員權限即可安裝，並自動接收更新。個人與企業皆可用於業務用途。
- **僅在使用自己的保管庫時需首次設定 Google 雲端硬碟 API**：試用示範保管庫完全不需設定。使用自己的保管庫時，僅需首次於您的 Google Cloud 專案建立免費的桌面應用程式 OAuth 連線金鑰（JSON，約 5–10 分鐘）。除了參考 [Google API 設定指南](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hant)（[Markdown 日文版](../google-api-setup-guide.md)）外，也能將提示詞複製貼上至 Chrome 擴充功能 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) 自動設定。

---

## 運作畫面（GIF 預覽）

### 1. 加密檔案並零本機儲存空間占用直接上傳至 Google 雲端硬碟

於記憶體中即時加密並直接串流傳送至 Google 雲端硬碟，不在本機建立暫存複本。即使從外接 SSD／HDD 傳輸大型檔案，也不會壓縮 C 槽可用空間（運作記錄、同步紀錄與搜尋索引等管理資料仍存於本機）。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-zh-Hant-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-zh-Hant.gif" alt="將檔案拖放至專用檔案總管，不在本機產生暫存複本直接加密上傳的示範" width="840">
  </picture>
</p>

### 2. Windows 檔案總管整合與離座／螢幕分享時的一鍵鎖定隱藏

平時透過自動解鎖像外接硬碟一樣操作，離座或分享螢幕時只要一鍵鎖定，便能立刻從檔案總管隱藏。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-zh-Hant-dark.gif">
    <img src="../assets/gifs/lock-and-tray-zh-Hant.gif" alt="Windows 檔案總管整合與一鍵鎖定隱藏示範" width="840">
  </picture>
</p>

### 3. 檔名（`.c9r`）與內容皆在電腦本機自動 AES-256 加密

上傳前即於本機自動加密檔名（AES-SIV）與檔案內容（每 32 KiB 區塊 AES-256-GCM）。由於相容 Cryptomator Vault Format 8，也能從智慧型手機開啟同一個保管庫。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-zh-Hant-dark.gif">
    <img src="../assets/gifs/cipher-transform-zh-Hant.gif" alt="檔名與內容於本機轉換為 .c9r 密文後存入 Google 雲端硬碟的機制示範" width="840">
  </picture>
</p>

### 4. 淺色／深色外觀佈景主題即時切換（原生支援 12 種語言）

於應用程式設定的**「一般 → 外觀（佈景主題）」**中，可一鍵即時切換所有已開啟視窗與通知區域面板的淺色／深色外觀。

<p align="center">
  <img src="../assets/gifs/theme-dark-light-zh-Hant.gif" alt="於應用程式設定中一鍵切換淺色模式與深色模式的示範" width="840">
</p>

---

## 官方網站與文件

- **官方網站（產品簡介、比較、FAQ）**：https://hinatamaxxx.github.io/CryptDrive/?lang=zh-Hant
- **Google Drive API 設定指南（約 5–10 分鐘・附圖解）**：[網頁版](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hant) / [Markdown（日文）](../google-api-setup-guide.md)
- **活用指南與實務專欄（共 8 篇）**：[活用指南首頁](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=zh-Hant)
  - [在 Windows 11 上將加密 Google 雲端硬碟掛載為 0 位元組本機 SSD 虛擬 USB 磁碟機（D:/Z:）](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=zh-Hant)
  - [用加密保管庫釋放被 AI 輸出圖片與大量影音檔案塞滿的 SSD 空間](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=zh-Hant)
  - [將不想被他人看到的個人資料與私密興趣檔案加密存入 Google 雲端硬碟｜釋放本機空間同時隱藏檔名](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=zh-Hant)
  - [螢幕分享或離席時隱藏私密資料夾的方法｜一鍵鎖定隱藏的保管庫運用](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=zh-Hant)
  - [在 Windows 11 加密 Google 雲端硬碟的方法｜用戶端加密實作步驟](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=zh-Hant)
  - [Google 雲端硬碟的資料夾可以設密碼嗎？官方規格與安全解決方案](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=zh-Hant)
  - [免 WinFsp 與同步應用程式在 Windows 使用 Cryptomator 保管庫｜直連 Windows 原生 Cloud Files API](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=zh-Hant)
  - [Windows 版 Google 雲端硬碟加密軟體比較｜CryptDrive、Cryptomator、VeraCrypt、OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=zh-Hant)
- **支援與問題排解**：https://hinatamaxxx.github.io/CryptDrive/support.html?lang=zh-Hant
- **聯絡與功能建議表單**：https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=zh-Hant
- **隱私權政策**：[隱私權政策（網頁版）](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hant) / [docs/privacy.html](../privacy.html)
- **技術架構詳解**：[docs/architecture.md](../architecture.md)
- **AI 代理程式導入指南**：[AGENTS.md](../../AGENTS.md)

---

## 快速開始（4 個步驟）

1. **準備 Google 連線金鑰（JSON）（僅首次・免費・約 5–10 分鐘）**
   在您的 Google Cloud 專案建立「桌面應用程式」用連線金鑰。可依 [Google API 設定指南](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hant)（[Markdown](../google-api-setup-guide.md)）步驟完成，或將提示詞複製貼上至 Chrome 擴充功能 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) 自動設定。
2. **連線至 Google 雲端硬碟**
   在應用程式內點選**「開啟 Google 雲端硬碟連線指南…」**（或設定視窗的**「帳戶」**）開啟精靈，選擇下載的 JSON（或點選**「直接輸入 ID」**手動輸入用戶端 ID 與密鑰），再按下**「登錄並驗證金鑰」**／**「註冊並登入 Google」**。登入時會顯示多語言 3 步驟導引視窗；若瀏覽器（與 CryptDrive 顯示語言同步）出現「Google 尚未驗證這個應用程式」，請點選**「進階」**→**「前往（應用程式名稱）」**→**勾選 Google 雲端硬碟權限後按「繼續」**。若要加入第 2 組以上的 Google 帳戶，也可在同一畫面點選**「+ 新增 Google 帳戶…」**並同時登入。
3. **準備保管庫**
   - **建立新保管庫**：點擊右上角**「建立新保管庫」**，依序完成 ① 名稱 → ② 儲存位置（預設 `/My Drive/CryptDrive`）→ ③ 密碼（8 字元以上）3 個步驟。建立後隨即顯示的**復原金鑰**請務必妥善記錄。
   - **匯入 Google 雲端硬碟上的保管庫**：點擊**「匯入現有的保管庫」**→**「在 Google 雲端硬碟中尋找保管庫」**，即可直接找到現有的 Cryptomator 保管庫。
   - **移轉電腦上的 Cryptomator 保管庫**：透過**「將此電腦上的保管庫移轉到 Google 雲端硬碟」**直接以加密狀態上傳（原本機保管庫不會刪除）。
   - *建議*：**只建立 1 個保管庫，並在裡面像 D 槽一樣用資料夾分類管理**，只需記住 1 組密碼即可輕鬆使用。
4. **解鎖並開啟**
   點擊保管庫卡片的**「解鎖」**輸入密碼，接著按下**「在 CryptDrive 中開啟」**即可立即使用。

---

## 畫面構成

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/explorer-dark.webp">
        <img src="../assets/screenshots/zh-Hant/explorer.webp" alt="專用檔案總管">
      </picture>
      <br><strong>專用檔案總管</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/vaults-dark.webp">
        <img src="../assets/screenshots/zh-Hant/vaults.webp" alt="保管庫清單與自動解鎖設定">
      </picture>
      <br><strong>保管庫清單與自動解鎖設定</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/transfer-dark.webp">
        <img src="../assets/screenshots/zh-Hant/transfer.webp" alt="傳輸速度圖表與進度">
      </picture>
      <br><strong>傳輸速度圖表與進度</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/activity-dark.webp">
        <img src="../assets/screenshots/zh-Hant/activity.webp" alt="通知區域最近的活動與容量顯示">
      </picture>
      <br><strong>通知區域最近的活動與容量顯示</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/vault-dark.webp">
        <img src="../assets/screenshots/zh-Hant/vault.webp" alt="保管庫設定與復原金鑰管理">
      </picture>
      <br><strong>保管庫設定與復原金鑰管理</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hant/general-dark.webp">
        <img src="../assets/screenshots/zh-Hant/general.webp" alt="外觀佈景主題與 12 種語言顯示設定">
      </picture>
      <br><strong>外觀佈景主題與 12 種語言顯示設定</strong>
    </td>
  </tr>
</table>

### 設定視窗（左側導覽）

- **保管庫**
  依 Google 帳戶摺疊分組，並依註冊順序排列已登錄的保管庫卡片。同時登入多組 Google 帳戶時，無需切換帳戶即可並行解鎖並使用不同帳戶的保管庫。上方配置**「鎖定所有保管庫」**、**「匯入現有的保管庫」**與**「建立新保管庫」**。卡片中整合了狀態、本機資料夾位置、操作按鈕（**「解鎖」**／**「鎖定」**、**「在 CryptDrive 中開啟」**、**「在檔案總管中開啟」**、**「設定」**）及**「在此電腦上自動解鎖」**開關。
- **帳戶**
  支援同時登入多組 Google 帳戶，一覧各已連線帳戶的電子郵件、可用空間與已註冊保管庫數。可透過**「+ 新增 Google 帳戶…」**（附 12 語言×3 步驟 OAuth 導引視窗）新增帳戶；各帳戶卡片右上角的**「⋯」**選單可單獨**「登出…」**（先僅鎖定該帳戶已解鎖的保管庫）或**「刪除帳戶…」**（一併刪除該帳戶的註冊保管庫、自動解鎖金鑰、搜尋索引與本機保管庫資料夾，Google 雲端硬碟上的加密資料維持不動）；亦可重新登入未登入帳戶或更換共用 Google API JSON 金鑰。
- **一般**
  提供**「外觀（佈景主題）」**（淺色／深色／自動，即時切換）、顯示語言（12 種語言：日本語、English、简体中文、繁體中文、한국어、Español、Português (Brasil)、Français、Deutsch、Bahasa Indonesia、ไทย、Tiếng Việt）、Windows 登入時自動啟動、通知區域圖示點擊動作、CryptDrive 檔案總管刪除確認對話方塊切換，以及 Windows 認證管理員捷徑。
- **更新**
  確認版本與更新狀態（Microsoft Store 版本由 Store 自動更新）。
- **關於**
  可於應用程式內檢視版本、相容性資訊、設定指南、CryptDrive 授權條款與第三方元件著作權聲明。

### 通知區域圖示與「最近的活動」面板

- **預設動作**：左鍵或右鍵單擊開啟 Windows 11 OneDrive 風格的直式通知區域面板，左鍵連點兩下開啟 CryptDrive 檔案總管（可於**「一般」**調整）。
- **最近的活動**：依最新順序顯示進行中的傳輸與近期紀錄（上傳、下載、儲存到電腦、移動、複製、重新命名、刪除、失敗）。紀錄僅保存於記憶體中，鎖定保管庫時自動清除。下方顯示各已連線 Google 帳戶的剩餘空間。

---

## 日常使用方式

### CryptDrive 檔案總管

擁有與 Windows 11 檔案總管一致的操作手感（分頁、網址列、瀏覽窗格、7 種檢視切換、`F2` 重新命名、`Delete` 刪除、框選〔啟用項目核取方塊時保留既有選取的附加選取〕、`Ctrl+N` 新視窗、`Ctrl+F` 搜尋、`Ctrl+L` 顯示實際本機路徑、Windows 11 Fluent 2 深淺色層次對比），可直接操作保管庫。

- **上傳**：拖放、**「新增檔案…」**、**「新增資料夾…」**，或從 Windows 檔案總管 `Ctrl+V` 貼上。不在本機建立暫存複本直接加密上傳。配備速度圖表與 60fps 流暢進度列的傳輸視窗可暫停、繼續、取消，關閉檔案總管視窗後傳輸仍會持續。傳輸期間透過 Windows 原生 API 防止自動休眠、事前確認本機與 Google 雲端硬碟可用空間，並於關機／重新啟動時發出警告。
- **保管庫內移動與複製**：拖曳、`Ctrl+X` → `Ctrl+V` 或 `Ctrl+C` → `Ctrl+V`。完全在雲端完成，不產生下載或重新上傳。也能將複製的項目直接貼上至 Windows 檔案總管。
- **開啟檔案**：包含影片與音訊在內皆可以預設應用程式開啟（僅限線上檔案會顯示進度即時取得，編輯後自動同步回保管庫）。
- **儲存到電腦…**：將選取的檔案或資料夾解密匯出至任意本機資料夾（事前檢查目的端可用空間，同名檔案不覆蓋，會命名為 `名稱 (2)`）。
- **刪除與跨裝置同步**：刪除經確認後非樂觀執行，刪除資料夾時亦逐檔顯示進度並移至 Google 雲端硬碟垃圾桶（30 天內可從 Google 雲端硬碟還原，但垃圾桶內會顯示為 `.c9r` 加密檔名）。每分鐘檢查其他裝置的變更，同時編輯時保留雙方檔案不覆蓋。`desktop.ini`、`Thumbs.db`、`.DS_Store`、Office 鎖定檔（`~$*` 等）、`*.tmp`、`*.crdownload`、`*.part` 等暫存檔會自動排除於雲端同步之外。

### Windows 原生檔案總管（標準模式與虛擬 USB 磁碟機的建議用法）

已解鎖的保管庫可直接在 Windows 檔案總管中操作，鎖定後立即隱藏。由於掛載方式**可依個別保管庫切換**，建議依照用途搭配使用：

- **標準模式（檔案總管整合・預設）＝「日常使用・經常編輯的檔案」**：最適合日常文件（Word / Excel / PowerPoint）、筆記、PDF 註記、製作中的專案檔、外出需離線查閱的資料，以及不想安裝額外驅動（Dokan）的電腦。只會將開啟過的檔案快取在本機，第二次起的讀寫速度媲美本機 SSD，且覆寫儲存超過 16 MiB 的大型檔案毫無限制（隨時可透過右鍵**「永遠保留在此裝置上」**或**「釋放空間」**切換線上／離線狀態）。
- **虛擬 USB 磁碟機模式（`D:`〜`Z:`，另行安裝 Dokan 時）＝「影片・自炊／掃描電子書・備份保管庫」**：最適合電影與錄影等影片庫（順暢拖曳跳轉播放）、自炊／掃描電子書與漫畫（以檢視器直接開啟大容量 PDF / ZIP / CBZ）、生成式 AI 圖片與照片歸檔，以及平時極少變動的大容量備份。僅在記憶體（RAM）中即時解密所需的 32 KiB 區塊，即使開啟數十 GB 檔案，檔案本體對本機 SSD 的消耗始終為 0 位元組，不需額外「釋放空間」，鎖定後也不會留下解密快取。
- **推薦雙保管庫並用與大量上傳秘訣**：建立兩個保管庫同時解鎖，例如「日常・文件用＝標準模式」搭配「影片・自炊電子書・備份用＝虛擬 USB（`Z:`）」，即可一次享有兩種優勢（因每個保管庫擁有獨立主金鑰，跨保管庫移動會觸發解密並重新加密傳輸，同類資料建議放在同一保管庫內以資料夾分類）。此外，**一次大量上傳（搬遷）數百個檔案時，直接拖放（或貼上）到上方的「CryptDrive 檔案總管」會比透過 `Z:` 或整合資料夾複製更快更穩定**——不僅能以最多 6 並行檢查目標現有資料夾、避免本機 SSD 重複寫入，也不會被 Windows 檔案總管的圖示讀取或 Windows Defender 的掃描回讀干擾。

---

## 解鎖與安全性

- **密碼管理與強度**：密碼本身不儲存於任何地方，也不會離開您的電腦。應用程式以 Windows DPAPI 在本機保護 `masterkey.cryptomator` 副本以快速驗證。新建保管庫需至少 8 字元，為防範離線暴力破解，強烈建議使用**多組詞彙構成的長密碼短語或密碼管理員產生的隨機字串**。
- **在此電腦上自動解鎖（新建／解鎖／匯入時預設開啟）**：開啟後，不會儲存密碼，而是將解鎖金鑰存入受 DPAPI 保護的 Windows 認證管理員（名稱為 `CryptDrive: 保管庫名稱`）（新建、解鎖與匯入對話方塊中的**「下次在此電腦上自動解鎖」**預設為勾選狀態，外出攜帶或共用電腦請取消勾選或於保管庫卡片關閉開關；從保管庫卡片由關閉重新開啟時必須重新確認密碼）。
- **鎖定**：只要無進行中傳輸且無其他應用程式佔用檔案（包含影片播放等讀取控制代碼），即可一鍵即時鎖定。鎖定時會將記憶體中的保管庫金鑰位元組清零，並隱藏瀏覽窗格項目及僅存於雲端的預留位置（僅在本機無資料時清理資料夾本身）。自動解鎖金鑰在鎖定後仍保留於認證管理員（若要移除，請關閉卡片上的**「在此電腦上自動解鎖」**，或移除該保管庫／帳戶）。曾開啟或設為永遠保留的檔案在鎖定後仍以解密狀態留於 `%USERPROFILE%\CryptDrive`，請透過右鍵**「釋放空間」**清理，離座時並以 `Win+L` 鎖定畫面。
- **威脅模型與邊界 · 4 層可驗證安全保障架構（詳見 [SECURITY.md](../../SECURITY.md)）**：因 `masterkey.cryptomator` 位於 Google 雲端硬碟，機密性取決於密碼強度（不支援硬體金鑰或通行金鑰加密）。修改時間、檔案大小、項目數與保管庫資料夾本身名稱未加密；若攻擊者取得 Google 雲端硬碟寫入權限，無法偵測其刪除、回溯或抽換密文。OAuth 範圍為整個雲端硬碟（`drive`）。儘管尚未委託付費第三方資安機構進行人工程式碼或密碼學稽核，但透過以下 4 層可自行驗證的機制確保透明與安全：① **僅透過 Microsoft Store 官方審查與微軟數位簽章 MSIX 發佈**（商店外無獨立 `.exe` 檔案），② **GitHub 全量公開原始碼及官方私密漏洞回報管道（[SECURITY.md](../../SECURITY.md)）**，③ **GitHub Secret Scanning（推送保護）與 Dependabot 持續漏洞監控**，④ **零開發者伺服器設計**（電腦 ⇄ Google 官方 API 直連 HTTPS 通訊，以及自動化 RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8 測試向量驗證）。
- **復原金鑰（`XXXX-XXXX-…`）**：忘記密碼時可用來解鎖與重設密碼。隨時可於**「設定」**→**「顯示復原金鑰…」**檢視（需再次驗證密碼），複製時不會留存於 Windows 剪貼簿歷程或雲端同步。
- **變更密碼與 `.bkup` 規格**：僅改寫金鑰檔，瞬間完成。比照 Cryptomator 規格保留變更前的金鑰備份（`masterkey.cryptomator.XXXXXXXX.bkup`）。若懷疑密碼外洩，請勿只改密碼，而應建立新保管庫並轉移資料。
- **保管庫移除與刪除（兩階段確認）**：**「從清單中移除…」**會移除清單、自動解鎖金鑰、檔案總管顯示以及本機保管庫資料夾（含離線檔案），Google 雲端硬碟上的保管庫會保留。**「刪除保管庫…」**（紅色按鈕）需確認密碼並手動輸入 `delete my data`，將保管庫移入 Google 雲端硬碟垃圾桶並清理本機資料。

---

## 從 Cryptomator 移轉與併用

CryptDrive 直接讀寫 Vault Format 8（`SIV_GCM`）而不進行格式轉換，因此**並非單向移轉**。您可在 Windows 使用 CryptDrive，同時於 Mac、Linux 與手機使用 Cryptomator 共用同一個保管庫。

| 項目 | 與 Cryptomator 的相容規格 |
| --- | --- |
| 檔名 | AES-SIV 加密（`.c9r`）；超過 220 字元拆存於 `.c9s` 資料夾 |
| 檔案內容 | AES-256-GCM（每 32 KiB 區塊） |
| 資料夾結構 | `dir.c9r` 與備份 `dirid.c9r` |
| 主金鑰檔 | `masterkey.cryptomator`（scrypt + RFC 3394 AES Key Wrap）；任一方變更密碼皆可互相解鎖 |
| 金鑰檔備份 | `masterkey.cryptomator.XXXXXXXX.bkup`（SHA-256 前 4 位元組）；保留既有備份不刪除 |
| 復原金鑰 | **顯示格式不同**（Cryptomator 為 44 個英文單字，CryptDrive 為英數字 `XXXX-XXXX-…`）。但底層主金鑰相同，原有 44 字復原金鑰在 Cryptomator 端依然有效 |

各加密原語（scrypt、AES-SIV、RFC 3394 等）皆經自動化測試驗證與公開 RFC 測試向量一致。詳情請參閱 [docs/architecture.md](../architecture.md)。

---

## Google 雲端硬碟限制

此為 2026 年 11 月時點之規格，最新數值請查閱 [Drive API 限制](https://developers.google.com/workspace/drive/api/guides/limits)。

| 限制項目 | 數值 | 在 CryptDrive 的影響 |
| --- | --- | --- |
| 上傳上限 | 單一帳戶每日最高 750 GB | 大容量移轉需分日進行（達上限約 24 小時後可續傳） |
| 儲存空間 | Google 帳戶容量（與 Gmail、相簿共用） | 於**「帳戶」**與通知區域面板顯示可用空間 |
| 單檔大小上限 | 單檔最高 5 TB | 實務上無上限 |
| 未驗證應用程式上限 | 合計最多 100 名使用者 | 個人、家庭或小團隊使用毫無問題 |
| 登入有效期限 | 發布狀態為「測試中」僅 7 天 | 依指南切為**「正式環境」**即可免重新登入 |
| API 費用 | 一般使用免費 | 未連結帳單帳戶即不會收費 |

---

## 隱私權・解除安裝・問題排解

### 隱私權

於目前的 Google 雲端硬碟整合中，CryptDrive 不設開發者伺服器，保管庫資料僅於您的電腦與 Google Drive API 之間直接透過 HTTPS 通訊（另會向 GitHub Pages 傳送不含使用者資訊的唯讀 `GET`/`HEAD` 請求，用於登入完成頁、設定指南連線檢查、`ai-prompts.json` 提示詞與購前示範保管庫檔案。Microsoft Store 版本的購買與授權驗證僅使用 Microsoft Store 與 Windows 原生 `Windows.Services.Store` API，絕不經由開發者伺服器）。OAuth 權杖與金鑰副本以 Windows DPAPI 保護，本機搜尋索引以 AES-256-GCM 加密，不傳送任何遙測或分析資訊。（*註：未來更新若新增 OneDrive 等其他雲端整合，驗證或通訊機制可能變更，屆時將於更新說明與隱私權政策中公告。*）詳情請參閱 [隱私權政策](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hant)（[docs/privacy.html](../privacy.html)）。

### 解除安裝

請從 Windows 的**「設定」→「應用程式」→「已安裝的應用程式」**解除安裝。Google 雲端硬碟上的加密保管庫將維持原狀。

Microsoft Store 版本解除安裝後，**認證管理員內的自動解鎖金鑰**與 **`%USERPROFILE%\CryptDrive` 內已解密的本機檔案**仍會保留。若不再需要，請於解除安裝前關閉各保管庫卡片的**「在此電腦上自動解鎖」**（或於**「帳戶」**頁面各卡片右上角**「⋯」→「刪除帳戶…」**一次刪除該帳戶的自動解鎖金鑰與本機保管庫資料夾），或於解除安裝後手動刪除 Windows 認證管理員的 `CryptDrive:` 項目與 `%USERPROFILE%\CryptDrive`。

### 問題排解

| 現象 | 常見原因與處理方式 |
| --- | --- |
| `redirect_uri_mismatch` | OAuth 用戶端類型不是**「桌面應用程式」** |
| `access_denied` / 無法使用應用程式 | 發布狀態仍為**「測試中」**，請於「目標對象」按下**「發布應用程式」** |
| 約 7 天後登入失效 | 發布狀態仍為**「測試中」** |
| 未授予 Google 雲端硬碟存取權限 | 在同意畫面取消勾選了 Google 雲端硬碟權限 |
| 達到每日上傳上限 | Google 雲端硬碟每日 750 GB 上限，約 24 小時後重試 |
| 向虛擬 USB 磁碟機覆寫複製時顯示「使用中的資料夾／檔案」 | 在檔案總管中開啟著資料夾（特別是包含大型 `.exe` / `.msi` 安裝程式等）直接覆寫時，可能與 Windows Defender 掃描或圖示讀取重疊而暫時顯示使用中。等待數秒至數十秒後按下 **「重試」**，或先關閉目標資料夾再複製 |

Microsoft Store 版本的運作記錄每日輸出至 `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`。

---

## 更新歷程

*歷經 v0.7–v0.18（2026/10–11）試作與全面重構（徹底移除外部工具相依，改以純 C# 加密引擎與 Windows 11 原生整合）後正式推出。*

- **v1.1.7**（2026/12/21）：整合並輕量化標準模式與虛擬 USB 磁碟機模式的內部狀態管理，提升平行同步時的變更偵測精準度；改善標準模式下對外部符號連結與連接點（Junction）的排除保護、應用程式結束及 Windows 關機時的暫存檢視檔案優先清除與結束回應性，以及橋接停止時的金鑰記憶體清零。
- **v1.1.6**（2026/12/20）：強化大型檔案於虛擬 USB 磁碟機串流寫入及加密檔名處理時的記憶體清零；改善標準模式下展開資料夾清單部分失敗時的復原機制、空檔案同步時的加密標頭驗證，以及刪除長檔名（.c9s）與特殊名稱資料夾時的保護。
- **v1.1.5**（2026/12/20）：於虛擬 USB 磁碟機儲存時新增因應暫時斷線或衝突的自動重傳與另存保護、唯讀共用資料夾的防寫掛載，以及資料夾刪除期間對已移出檔案的保護；改善影片播放預讀穩定性、大量資料夾環境的變更同步速度與發生錯誤時的重試抑制。
- **v1.1.4**（2026/12/19）：新增應用程式內 Microsoft Store 更新檢查與安全的「更新並重新啟動」（保護傳輸中與開啟中的檔案、即時偵測外部 Store 更新並自動重啟）；擴充隱私權政策解除安裝說明。
- **v1.1.3**（2026/12/19）：改善 macOS / iOS 版 Cryptomator 的 NFD 分解檔名相容性、1601 年前檔案時間戳記處理及毀損本機狀態檔的自動復原。
- **v1.1.2**（2026/12/19）：統一開始功能表圖示啟動行為：「CryptDrive」開啟設定視窗，「CryptDrive Explorer」開啟內建檔案總管。
- **v1.1.1**（2026/12/19）：改善於其他電腦全新安裝後及「還原購買」時的 Microsoft Store 線上授權查詢。
- **v1.1.0**（2026/12/18）：推出本機 SSD 0 位元組佔用的「虛擬 USB 磁碟機模式（Dokan，D:–Z:）」；新增搜尋清除（×）按鈕、雲端刪除／垃圾桶狀態自動偵測、登入後視窗回到最前景及 16:9 設定畫面最佳化。
- **v1.0.3**（2026/12/14）：Microsoft Store 首次上架（支援 12 種語言、免設定唯讀示範保管庫、購前 OAuth 連線檢查保護與免費 AI 設定提示詞）。

---

## 開發者資訊與授權條款

### 自行從原始碼建置（需 .NET 10 SDK）

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # 建置 Microsoft Store 提交用 MSIX 與商店圖片素材
```

若要交由 AI 代理程式協助導入，請參閱 [AGENTS.md](../../AGENTS.md)。

### 授權條款

本專案公開原始碼，任何人皆可檢視與稽核，**不論個人或業務用途，皆可自由從原始碼自行建置供自己使用**（[LICENSE.txt](../../LICENSE.txt)）。Microsoft Store 版本同樣允許個人與企業用於業務用途。

但禁止向第三方散布、公開、分享或販售自行建置的執行檔、安裝程式、封裝套件或修改版本。自建版本不會自動更新；若希望免建置並即時取得自動更新，請由 Microsoft Store 下載。

本軟體係依**「現狀」（AS IS）**無擔保提供；惟因著作權人之故意或重大過失所致之損害，以及依日本《消費者契約法》或其他法令不得免責或限制責任者，不在此限。依日本《消費者契約法》或其他適用法令著作權人須就輕過失負損害賠償責任時，賠償責任以使用者就本軟體授權實際支付之對價金額為上限。重要檔案請務必由使用者自行負責另行備份至其他媒體（詳見 [LICENSE.txt](../../LICENSE.txt) 與 [隱私權政策](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hant)）。

內部使用之第三方元件（.NET Runtime / WPF、Vanara、GitHub Octicons、DokanNet、LTRData.Extensions）分別適用其 MIT License（[THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt)；獨立式套件中之 Windows 原生執行階段二進位檔係依 Microsoft .NET Library / Windows SDK 再散布授權條款進行再散布；用於虛擬 USB 磁碟機模式之選用元件 `Dokan` Library v2〔`dokan2.dll` / `dokan2.sys`〕未隨附於套件中，係由有需求之使用者另行安裝）。加密引擎、Google Drive API v3 用戶端與 CryptDrive 檔案總管（`src/CryptDrive/Explorer`）皆依據公開規格、.NET 10 WPF Fluent 佈景主題（MIT）與 Windows 公開 API 以 C# 獨立實作（詳見 [docs/architecture.md](../architecture.md)）。
