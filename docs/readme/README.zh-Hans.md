# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | **简体中文** | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** 是一款 Windows 11 应用，可**将文件加密后零本地空间占用直接上传至 Google 云端硬盘**（**兼容 Cryptomator 1.7 及以上版本的 Vault Format 8 / `SIV_GCM`**）。将文件拖放或复制/移动到外观与功能均贴合 Windows 文件资源管理器的**“专用资源管理器”**，即可不消耗本地空间直接上传；**需要同时在本地保留文件时，只需使用集成的“Windows 文件资源管理器”**，即可一边查看在线（仅云端 ☁）／离线（已保存到电脑 ✓）状态，一边如常操作。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-zh-Hans-dark.gif">
    <img src="../assets/gifs/hero-vault-zh-Hans.gif" alt="CryptDrive 运行预览：专用资源管理器、拖放直接加密上传、Windows 文件资源管理器集成与一键锁定" width="880">
  </picture>
</p>

保险库中的文件名和文件内容都会先在您的电脑本地完成 AES-256 加密后再上传（受密码保护的密钥文件 `masterkey.cryptomator`，以及修改时间、文件大小、项目数量和保险库文件夹本身的名称不会加密，会直接保存在 Google 云端硬盘上）。

- **外观与功能贴合 Windows 文件资源管理器、零上手门槛的“专用资源管理器”**：标签页、地址栏、导航窗格、7 种视图切换、框选、`F2` 重命名、`Ctrl+F` 快速搜索（本地加密搜索索引）以及浅色／深色主题一应俱全，操作体验与 Windows 文件资源管理器完全一致，无需重新适应。
- **拖放或移动/复制到专用资源管理器即可直接加密上传（零本地存储占用）**：从 Windows 文件资源管理器拖放或复制/粘贴（移动 `Ctrl+X`→`Ctrl+V`／复制 `Ctrl+C`→`Ctrl+V`）到专用资源管理器，即可在内存中将文件名和文件内容同步加密并直接上传至 Google 云端硬盘——Google 端完全看不到内容（防范自动扫描误判与封号风险），即使从外接 HDD / SSD 传输大容量文件也不会占用本机存储空间（运行日志、同步记录、搜索索引等少量管理数据会保存在本地）。保险库内的移动与复制操作也完全在云端完成（下载 `0` 字节）。
- **需要同时在本地保留文件时，直接使用“Windows 文件资源管理器”即可（在线／离线状态（☁／✓）查看 & 一键隐藏）**：每个保险库都直接集成到 Windows 文件资源管理器中，需要在电脑本地保留文件时直接用熟悉的 Windows 文件资源管理器即可。支持以往“Cryptomator + Google 云端硬盘桌面版”无法实现的在线（仅云端 ☁）／离线（已保存到电脑 ✓）状态查看与右键**“释放空间”**，日常自动解锁，离席或共享屏幕时一键锁定并隐藏（通知区域的**“最近活动”**也会显示解密后的原始文件名）。
- **按保险库可选的双挂载架构（0 字节本机 SSD 虚拟 USB 驱动器 `D:`/`Z:` ＋ 免驱动标准模式）与 Cryptomator 兼容**：默认**标准模式**直连 Windows 11 原生 Cloud Files API（`cldapi.dll`），无需额外驱动、Google 云端硬盘桌面版或管理员权限；另行安装开源 **`Dokan` Library v2** 还可启用**虚拟 USB 驱动器模式（`D:`–`Z:`）**，在资源管理器左侧栏“此电脑”外以 **0 字节本机 SSD 文件占用**挂载（内存 32 KiB 块实时解密流畅拖动大视频，支持 <= 16 MiB 直接编辑与 > 16 MiB 新副本流式上传；> 16 MiB 的局部覆盖请先保存至本机再复制）。全面支持 **12 种语言**、已上架 Microsoft Store，并与 **Cryptomator 1.7+（Vault Format 8 / `SIV_GCM`）** 双向互通（不支持旧版 `SIV_CTRMAC`）。

支持系统：**Windows 11（64 位）**｜支持云盘：**Google 云端硬盘**。

> **产品识别（非关联声明）**：CryptDrive 是由独立开发者 `hinatamaxxx` 制作的独立 Windows 应用，与德国 abylonsoft 公司的 “abylon CRYPTDRIVE”、Google LLC（Google 云端硬盘）及 Skymatic GmbH（Cryptomator）均无任何关联。

---

## 获取方式（Microsoft Store）

官方发行渠道为 **Microsoft Store**（应用本体免费下载 + 应用内买断制附加组件）：https://apps.microsoft.com/detail/9PDQ866BBNL0

- **免费下载 + 一次性买断（单次付费，无订阅）**：免费下载后，在首次启动的设置向导中点击**“免设置试用演示保险库”**，无需配置 OAuth 连接密钥也无需登录 Google，即可直接联网打开只读演示保险库进行体验。若要使用自己的保险库，先在购买前完成 OAuth 连接密钥简易验证，再购买应用内买断制永久附加组件（一次性付费，无月费订阅），随后即可实际登录 Google 并验证 Google 云端硬盘读写，直接使用您自己的 Google 云端硬盘（免费额度或 `Google AI Plus / Pro / Ultra` 等大容量套餐），不限保险库数量、文件数量与容量畅享全部功能。
- **无需管理员权限、自动更新**：Microsoft Store 版本无需管理员权限即可安装，并自动接收更新。无论个人还是企业，均可用于商业及日常办公。
- **仅在使用自己的保险库时需首次配置 Google 云端硬盘 API**：试用演示保险库无需任何配置。使用自己的保险库时，仅需首次在您自己的 Google Cloud 项目中创建免费的桌面应用 OAuth 连接密钥（JSON，约 5–10 分钟）。除按 [Google API 配置指南](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hans)（[Markdown 日文版](../google-api-setup-guide.md)）操作外，也可将提示词直接复制粘贴到 Chrome 扩展 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) 完成设置。

---

## 功能演示（GIF 预览）

### 1. 加密文件并零本地存储占用直接上传至 Google 云端硬盘

在内存中实时加密并直接流式传输至 Google 云端硬盘，不在本地存储生成临时副本。即使从外接 SSD／HDD 传输大文件，也不会挤占 C 盘可用空间（运行日志、同步记录和搜索索引等管理数据会保存在本地）。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-zh-Hans-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-zh-Hans.gif" alt="拖放文件到专用资源管理器，不在本地存储生成临时副本直接加密上传的演示" width="840">
  </picture>
</p>

### 2. Windows 文件资源管理器集成与离席／共享屏幕时的一键锁定隐藏

平时通过自动解锁像外接硬盘一样顺畅使用，离席或共享屏幕时只需一键锁定，即可立即从文件资源管理器中隐藏。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-zh-Hans-dark.gif">
    <img src="../assets/gifs/lock-and-tray-zh-Hans.gif" alt="Windows 文件资源管理器集成与一键锁定隐藏演示" width="840">
  </picture>
</p>

### 3. 文件名（`.c9r`）与内容均在电脑本地自动 AES-256 加密

上传前在您的电脑本地自动加密文件名（AES-SIV）与文件内容（按 32 KiB 分块的 AES-256-GCM）。由于兼容 Cryptomator Vault Format 8，手机端也能浏览同一个保险库。

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-zh-Hans-dark.gif">
    <img src="../assets/gifs/cipher-transform-zh-Hans.gif" alt="在电脑本地将文件名与内容转换为 .c9r 密文并保存到 Google 云端硬盘的原理演示" width="840">
  </picture>
</p>

### 4. 浅色／深色外观主题即时切换（原生支持 12 种语言）

在应用设置的**“常规 → 外观（主题）”**中，可一键即时切换所有已打开窗口与通知区域面板的浅色／深色外观。

<p align="center">
  <img src="../assets/gifs/theme-dark-light-zh-Hans.gif" alt="在应用设置中一键切换浅色模式与深色模式的演示" width="840">
</p>

---

## 官方网站与文档

- **官方网站（产品介绍、功能对比、FAQ）**：https://hinatamaxxx.github.io/CryptDrive/?lang=zh-Hans
- **Google Drive API 配置指南（约 5–10 分钟，含图解）**：[网页版](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hans) / [Markdown（日文）](../google-api-setup-guide.md)
- **使用指南与实践专栏（共 8 篇）**：[指南首页](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=zh-Hans)
  - [在 Windows 11 上将加密 Google 云端硬盘挂载为 0 字节本机 SSD 虚拟 USB 驱动器（D:/Z:）](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=zh-Hans)
  - [用加密保险库释放被 AI 输出图像与海量影音塞满的 SSD 空间](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=zh-Hans)
  - [将不愿被他人看到的个人数据与私密兴趣文件加密存入 Google 云端硬盘｜释放本地空间同时隐藏文件名](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=zh-Hans)
  - [屏幕共享或离席时隐藏私密文件夹的方法｜一键锁定隐藏的保险库用法](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=zh-Hans)
  - [在 Windows 11 上加密 Google 云端硬盘的方法｜客户端加密实操指南](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=zh-Hans)
  - [Google 云端硬盘的文件夹能设密码吗？官方规格与安全解决方案](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=zh-Hans)
  - [无需 WinFsp 和同步应用在 Windows 上使用 Cryptomator 保险库｜直连 Windows 原生 Cloud Files API](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=zh-Hans)
  - [Windows 平台 Google 云端硬盘加密软件对比｜CryptDrive、Cryptomator、VeraCrypt 与 OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=zh-Hans)
- **支持与故障排查**：https://hinatamaxxx.github.io/CryptDrive/support.html?lang=zh-Hans
- **联系与功能建议表单**：https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=zh-Hans
- **隐私政策**：[隐私政策（网页版）](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hans) / [docs/privacy.html](../privacy.html)
- **技术架构详情**：[docs/architecture.md](../architecture.md)
- **AI 代理安装部署指南**：[AGENTS.md](../../AGENTS.md)

---

## 快速上手（4 个步骤）

1. **准备 Google 连接密钥（JSON）（仅首次，免费，约 5–10 分钟）**
   在您自己的 Google Cloud 项目中创建“桌面应用”类型的 OAuth 连接密钥。可按 [Google API 配置指南](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=zh-Hans)（[Markdown](../google-api-setup-guide.md)）操作，或直接将提示词复制粘贴到 Chrome 扩展 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd) 自动完成。
2. **连接到 Google 云端硬盘**
   在应用中点击**“打开 Google 云端硬盘连接指南…”**（或设置窗口的**“账户”**）打开向导，选择已下载的 JSON（或点击**“直接输入 ID”**手动填写客户端 ID 与密钥），再点击**“注册并验证密钥”**／**“注册并登录 Google”**。登录时会显示多语言 3 步引导弹窗；若浏览器（自动与 CryptDrive 显示语言同步）提示“Google 尚未验证此应用”，请依次点击**“高级”**→**“转至（应用名）”**→**勾选 Google 云端硬盘权限并点击“继续”**。如需添加第 2 个及更多 Google 账户，可在同一页面点击**“+ 添加 Google 账户…”**实现多账户同时登录。
3. **准备保险库**
   - **新建保险库**：点击右上角**“新建保险库”**，按 ① 名称 → ② 保存位置（默认 `/My Drive/CryptDrive`）→ ③ 密码（至少 8 个字符）3 步完成。请务必妥善保存创建后立即显示的**恢复密钥**。
   - **导入 Google 云端硬盘中现有的保险库**：点击**“导入现有保险库”**→**“在 Google 云端硬盘中查找保险库”**，即可直接发现已有的 Cryptomator 保险库。
   - **迁移电脑上的 Cryptomator 保险库**：通过**“将此电脑上的保险库迁移到 Google 云端硬盘”**以加密状态直接上传（不会删除本地原保险库）。
   - *建议*：**只创建 1 个保险库，在其中像 D 盘一样按文件夹分类整理**，只需记住 1 个密码，管理最省心。
4. **解锁并打开**
   在保险库卡片点击**“解锁”**输入密码，再点击**“在 CryptDrive 中打开”**即可立即开始使用。

---

## 界面一览

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/explorer-dark.webp">
        <img src="../assets/screenshots/zh-Hans/explorer.webp" alt="专用资源管理器">
      </picture>
      <br><strong>专用资源管理器</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/vaults-dark.webp">
        <img src="../assets/screenshots/zh-Hans/vaults.webp" alt="保险库列表与自动解锁设置">
      </picture>
      <br><strong>保险库列表与自动解锁设置</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/transfer-dark.webp">
        <img src="../assets/screenshots/zh-Hans/transfer.webp" alt="传输速度曲线与进度">
      </picture>
      <br><strong>传输速度曲线与进度</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/activity-dark.webp">
        <img src="../assets/screenshots/zh-Hans/activity.webp" alt="通知区域最近活动与剩余容量">
      </picture>
      <br><strong>通知区域最近活动与剩余容量</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/vault-dark.webp">
        <img src="../assets/screenshots/zh-Hans/vault.webp" alt="保险库设置与恢复密钥管理">
      </picture>
      <br><strong>保险库设置与恢复密钥管理</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/zh-Hans/general-dark.webp">
        <img src="../assets/screenshots/zh-Hans/general.webp" alt="外观主题与 12 种语言显示设置">
      </picture>
      <br><strong>外观主题与 12 种语言显示设置</strong>
    </td>
  </tr>
</table>

### 设置窗口（左侧导航）

- **保险库**
  按 Google 账户折叠分组，并按注册顺序展示各个保险库卡片。同时登录多个 Google 账户时，无需切换账户即可并行解锁并使用不同账户下的保险库。顶部提供**“锁定所有保险库”**、**“导入现有保险库”**、**“新建保险库”**。每张卡片汇总了状态、本地文件夹路径、操作按钮（**“解锁”**／**“锁定”**、**“在 CryptDrive 中打开”**、**“在文件资源管理器中打开”**、**“设置”**）以及**“在此电脑上自动解锁”**开关。
- **账户**
  支持同时登录多个 Google 账户，并一览各已连接账户的邮箱、可用空间与已注册保险库数量。可通过**“+ 添加 Google 账户…”**（附 12 语言×3 步 OAuth 引导弹窗）添加账户；在各账户卡片右上角**“⋯”**菜单中可单独**“退出登录…”**（会先仅锁定该账户下已解锁的保险库）或**“删除账户…”**（一并清除该账户的已注册保险库、自动解锁密钥、搜索索引与本地保险库文件夹，Google 云端硬盘上的加密数据保持不变）；也可对未登录账户重新登录或更换通用的 Google API JSON 密钥。
- **常规**
  提供**“外观（主题）”**（浅色／深色／自动，即时切换）、显示语言（12 种语言：日本語、English、简体中文、繁體中文、한국어、Español、Português (Brasil)、Français、Deutsch、Bahasa Indonesia、ไทย、Tiếng Việt）、登录 Windows 时自动启动、通知区域图标点击操作、CryptDrive 资源管理器删除确认弹窗开关，以及 Windows 凭据管理器快捷入口。
- **更新**
  查看当前版本与更新状态（Microsoft Store 版本由商店自动更新）。
- **关于**
  在应用内查看版本、兼容性信息、配置指南、CryptDrive 许可协议及第三方组件版权声明。

### 通知区域图标与“最近活动”面板

- **默认操作**：左键或右键单击打开 Windows 11 风格的竖长通知区域面板（类似 OneDrive）；左键双击打开 CryptDrive 资源管理器（可在**“常规”**中修改）。
- **最近活动**：按时间倒序展示进行中的传输与近期记录（上传、下载、保存到电脑、移动、复制、重命名、删除、失败）。记录仅保存在内存中，锁定保险库时自动清除。底部显示各个已连接 Google 账户的可用容量。

---

## 日常使用

### CryptDrive 资源管理器

具备与 Windows 11 文件资源管理器一致的操作体验（标签页、地址栏、导航窗格、7 种视图切换、`F2` 重命名、`Delete` 删除、框选〔启用项目复选框时保留已有选中的追加选择〕、`Ctrl+N` 新窗口、`Ctrl+F` 搜索、`Ctrl+L` 显示实际本地路径、Windows 11 Fluent 2 深浅色层次对比），可直接管理保险库。

- **上传**：拖放、**“添加文件…”**、**“添加文件夹…”**，或从 Windows 文件资源管理器 `Ctrl+V` 粘贴。不在本地存储创建临时副本即可直接加密上传。配备带速度曲线与 60fps 流畅进度条的传输窗口，支持暂停、继续、取消，关闭资源管理器窗口后传输仍会继续。传输期间调用 Windows 原生 API 防止自动休眠、预先校验本地与 Google 云端硬盘剩余空间，并在系统关机／重启时给出提示。
- **保险库内移动与复制**：拖动、`Ctrl+X` → `Ctrl+V` 或 `Ctrl+C` → `Ctrl+V`。完全在云端执行，不产生下载与重新上传。也可将复制的项目直接粘贴到 Windows 文件资源管理器中。
- **打开文件**：可直接用默认应用打开视频、音频和文档（仅在云端的文件会带进度提示按需拉取，修改后自动同步回保险库）。
- **保存到电脑…**：将选中的文件或文件夹解密导出到电脑任意目录（预先检查目标剩余空间，同名文件不会覆盖，会自动命名为 `名称 (2)`）。
- **删除与多设备同步**：删除会在确认后非乐观执行，删除文件夹时也会逐个子文件显示进度并移入 Google 云端硬盘回收站（30 天内可在 Google 云端硬盘中恢复，但回收站中会以 `.c9r` 等加密文件名显示）。每分钟检查其他设备的更改，并发编辑时保留双方版本不覆盖。`desktop.ini`、`Thumbs.db`、`.DS_Store`、Office 锁文件（`~$*` 等）、`*.tmp`、`*.crdownload`、`*.part` 等临时文件会自动排除在云同步之外。

### Windows 原生文件资源管理器（标准模式与虚拟 USB 驱动器的推荐用法）

已解锁的保险库可直接在 Windows 文件资源管理器中操作，锁定后即刻隐藏。由于挂载方式**支持按保险库分别切换**，建议按用途区分使用：

- **标准模式（资源管理器集成・默认）＝「日常办公・频繁编辑的文件」**：最适合日常文档（Word / Excel / PowerPoint）、笔记、PDF 批注、制作中的项目文件、外出需离线打开的资料，以及不想安装额外驱动（Dokan）的电脑。仅将打开过的文件缓存到本机，二次读写速度媲美本地 SSD，且覆盖保存超过 16 MiB 的大文件没有任何限制（随时可通过右键**“始终保留在此设备上”**或**“释放空间”**切换离线／仅联机状态）。
- **虚拟 USB 驱动器模式（`D:`〜`Z:`，另行安装 Dokan 后可用）＝「视频・自扫电子书・归档备份保险库」**：最适合电影与录屏视频库（支持顺畅拖动进度条播放）、自扫电子书／漫画（直接在阅读器中打开大容量 PDF / ZIP / CBZ）、生成式 AI 图片与照片归档，以及平时不常改动的大容量冷备份。仅按需在内存中即时解密 32 KiB 数据块，即使浏览数十 GB 内容，文件本体对本机 SSD 的占用也始终为 0 字节，无需手动“释放空间”，锁定后也不会残留明文缓存。
- **推荐双保险库并用与批量上传技巧**：将“日常文档用＝标准模式”与“视频・自扫电子书・备份用＝虚拟 USB（`Z:`）”分为两个保险库同时解锁，可兼得两者优势（不同保险库各自独立生成主密钥，跨保险库移动会触发解密再重新加密传输，因此同类数据建议放在同一保险库内分文件夹管理）。此外，**批量上传（迁移）大量文件时，直接拖放（或粘贴）到上方的「CryptDrive 资源管理器」比经由 `Z:` 或集成文件夹复制更快更稳**——可最大 6 并发检查目标现有文件夹、避免本机 SSD 二次写入，也不会被 Windows 资源管理器的图标读取或 Windows Defender 回读扫描打断。

---

## 解锁与安全

- **密码管理与强度**：密码本身不会保存在任何地方，也不会离开您的电脑。应用使用 Windows DPAPI 在本地保护一份密钥文件（`masterkey.cryptomator`）副本用于快速校验。新建保险库要求至少 8 个字符，为防范离线暴力破解，强烈建议使用**由多个词组成的长密码短语或密码管理器生成的随机字符串**。
- **在此电脑上自动解锁（新建／解锁／导入时默认开启）**：开启后，应用会将解锁密钥（而非密码本身）以 `CryptDrive: 保险库名` 的形式存入受 DPAPI 保护的 Windows 凭据管理器（新建、解锁与导入对话框中的**“下次在此电脑上自动解锁”**默认勾选，外出携带或共享电脑请取消勾选或在保险库卡片上关闭开关；在保险库卡片上由关重新打开时必须再次验证密码）。
- **锁定**：只要当前没有进行中的传输且没有其他程序占用文件（包括视频播放等只读句柄），即可一键立即锁定。锁定会将内存中的保险库密钥字节清零，并隐藏导航窗格入口与仅在云端的占位项（仅当本地无残留文件时才会清理文件夹本身）。锁定后自动解锁密钥仍保留在凭据管理器中（如需删除，请关闭卡片上的**“在此电脑上自动解锁”**，或从列表中移除该保险库／账户）。已打开或常驻本地的文件在锁定后仍以解密状态保留在 `%USERPROFILE%\CryptDrive`，可通过右键**“释放空间”**清理，离席时请使用 `Win+L` 锁定屏幕。
- **威胁模型与边界 · 4 层可验证安全保障体系（详见 [SECURITY.md](../../SECURITY.md)）**：由于 `masterkey.cryptomator` 存放在 Google 云端硬盘上，机密性取决于密码强度（不支持硬件密钥或通行密钥加密）。修改时间、文件大小、项目数量与保险库文件夹名本身不加密；若攻击者获取了 Google 云端硬盘写入权限，其删除、回滚或替换密文的行为无法被检测。OAuth 权限范围为完整云端硬盘权限（`drive`）。尽管尚未委托收费第三方安全机构进行人工代码或密码学审计，但通过以下 4 层可自行验证的机制保障透明与安全：① **仅通过 Microsoft Store 官方审核及微软数字签名 MSIX 分发**（商店外不提供独立 `.exe`），② **GitHub 全量公开源代码及官方私密漏洞报告渠道（[SECURITY.md](../../SECURITY.md)）**，③ **GitHub Secret Scanning（推送保护）与 Dependabot 持续漏洞监控**，④ **零开发者服务器架构**（电脑 ⇄ Google 官方 API 直连 HTTPS 通信，以及自动化 RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8 测试向量验证）。
- **恢复密钥（`XXXX-XXXX-…`）**：忘记密码时可用于解锁并重设密码。可随时在**“设置”**→**“显示恢复密钥…”**查看（需再次确认密码），复制时不会写入 Windows 剪贴板历史记录或云同步。
- **修改密码与 `.bkup` 规范**：仅重写密钥文件，瞬间完成。与 Cryptomator 规范一致，会保留修改前的密钥备份文件（`masterkey.cryptomator.XXXXXXXX.bkup`）。如怀疑密码已泄露，请勿仅修改密码，而应新建保险库并迁移数据。
- **移除与删除保险库（双重确认）**：**“从列表中移除…”**会移除列表条目、自动解锁密钥、资源管理器集成以及本机保险库文件夹（含离线副本），但保留 Google 云端硬盘上的保险库。**“删除保险库…”**（红色按钮）需确认密码并手动输入 `delete my data`，将保险库移入 Google 云端硬盘回收站并清理本地文件。

---

## 从 Cryptomator 迁移与并用

CryptDrive 直接读写 Vault Format 8（`SIV_GCM`），无需任何格式转换，因此**不是单向迁移**。您可以在 Windows 上使用 CryptDrive，同时在 Mac、Linux 与智能手机上用 Cryptomator 共用同一个保险库。

| 项目 | 与 Cryptomator 的兼容规范 |
| --- | --- |
| 文件名 | AES-SIV 加密（`.c9r`）；超过 220 字符时拆分存入 `.c9s` 文件夹 |
| 文件内容 | AES-256-GCM（按 32 KiB 分块） |
| 文件夹结构 | `dir.c9r` 与备份文件 `dirid.c9r` |
| 主密钥文件 | `masterkey.cryptomator`（scrypt + RFC 3394 AES Key Wrap）；在任一端修改密码后双方仍可互相解锁 |
| 密钥备份文件 | `masterkey.cryptomator.XXXXXXXX.bkup`（SHA-256 前 4 字节）；保留已有备份不删除 |
| 恢复密钥 | **显示格式不同**（Cryptomator 为 44 个英文单词，CryptDrive 为字母数字 `XXXX-XXXX-…`）。两者对应同一底层主密钥，因此原有的 44 词恢复密钥在 Cryptomator 端仍继续有效 |

各密码学原语（scrypt、AES-SIV、RFC 3394 等）均已通过自动化测试验证与公开 RFC 测试向量一致。详见 [docs/architecture.md](../architecture.md)。

---

## Google 云端硬盘限制

截至 2026 年 11 月的官方规格，最新数值请参考 [Google Drive API 限制文档](https://developers.google.com/workspace/drive/api/guides/limits)。

| 限制项目 | 数值 | 在 CryptDrive 中的影响 |
| --- | --- | --- |
| 上传限额 | 单账户每日最多 750 GB | 大容量迁移需分多日完成（达到上限后约 24 小时可续传） |
| 存储容量 | Google 账户总容量（与 Gmail、相册共享） | 在**“账户”**与通知区域面板中显示剩余空间 |
| 单个文件上限 | 单文件最大 5 TB | 实际使用几乎无上限 |
| 未验证应用用户上限 | 合计最多 100 位用户 | 个人、家庭或小团队使用完全足够 |
| 登录有效期 | 发布状态为“测试中”时仅 7 天 | 按指南切换为**“生产环境”**即可无需反复重登 |
| API 费用 | 常规使用免费 | 只要不绑定结算账号就不会产生费用 |

---

## 隐私、卸载与故障排查

### 隐私

在当前的 Google 云端硬盘集成中，CryptDrive 不设开发者服务器，保险库数据直接在您的电脑与 Google Drive API 之间通过 HTTPS 传输（此外，应用会向 GitHub Pages 发送不含用户信息的只读 `GET`/`HEAD` 请求，用于登录完成页、设置指南连通性检测、获取 `ai-prompts.json` 提示词及购前演示保险库文件。Microsoft Store 版本的购买与许可校验仅通过 Microsoft Store 与 Windows 原生 `Windows.Services.Store` API 完成，不经过任何开发者服务器）。OAuth 令牌与密钥副本受 Windows DPAPI 保护，本地搜索索引使用 AES-256-GCM 加密，不发送任何遥测或统计信息。（*注：若未来更新新增 OneDrive 等其他云盘集成，认证或通信机制可能会调整，届时将在更新说明与隐私政策中告知。*）详情请参阅 [隐私政策](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hans)（[docs/privacy.html](../privacy.html)）。

### 卸载

在 Windows 的**“设置”→“应用”→“安装的应用”**中卸载即可。Google 云端硬盘上的加密保险库会完整保留。

Microsoft Store 版本卸载后，**凭据管理器中的自动解锁密钥**与 **`%USERPROFILE%\CryptDrive` 中已解密的本地文件**仍会保留。如不再需要，请在卸载前关闭各保险库卡片上的**“在此电脑上自动解锁”**（或在**“账户”**页面各卡片右上角**“⋯”→“删除账户…”**一并清除该账户的自动解锁密钥与本地保险库文件夹），或在卸载后手动删除 Windows 凭据管理器中的 `CryptDrive:` 条目与 `%USERPROFILE%\CryptDrive`。

### 常见问题排查

| 现象 | 常见原因与解决方法 |
| --- | --- |
| `redirect_uri_mismatch` | OAuth 客户端类型不是**“桌面应用”** |
| `access_denied` / 无法使用应用 | 发布状态仍为**“测试中”**，请在“目标对象”中点击**“发布应用”** |
| 约 7 天后登录失效 | 发布状态仍为**“测试中”** |
| 未授予 Google 云端硬盘访问权限 | 在授权同意页面取消勾选了 Google 云端硬盘权限 |
| 达到每日上传上限 | 触发 Google 云端硬盘每日 750 GB 限额，约 24 小时后重试 |
| 向虚拟 USB 驱动器覆盖复制时提示“文件夹/文件正在使用” | 在文件资源管理器中打开着文件夹（尤其是包含大型 `.exe` / `.msi` 安装包等）直接覆盖时，可能与 Windows Defender 扫描或图标读取重叠而暂时显示正在使用。等待数秒至数十秒后点击 **“重试”**，或先关闭目标文件夹再复制 |

Microsoft Store 版本的运行日志按天输出至 `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`。

---

## 更新日志

*历经 v0.7–v0.18（2026/10–11）原型试作与全面重构（彻底移除外部工具依赖，改为纯 C# 加密引擎与 Windows 11 原生集成）后正式发布。*

- **v1.1.7**（2026/12/21）：整合与轻量化标准模式及虚拟 USB 驱动器模式的内部状态管理，提升并行同步时的变更检测精度；改进标准模式下对外部符号链接与联接点（Junction）的排除保护、应用退出及 Windows 关机时的临时浏览文件优先清除与退出响应性，以及桥接停止时的密钥内存清零。
- **v1.1.6**（2026/12/20）：加强大文件在虚拟 USB 驱动器流式写入及加密文件名处理时的内存清零；改进标准模式下展开目录列表部分失败时的恢复机制、空文件同步时的加密文件头校验，以及删除长文件名（.c9s）和特殊名称文件夹时的保护。
- **v1.1.5**（2026/12/20）：在虚拟 USB 驱动器保存时新增应对临时断连或冲突的自动重传与另存保护、只读共享文件夹的写保护挂载，以及文件夹删除过程中对已移出文件的保护；优化视频播放预读稳定性、多文件夹环境下的变更同步速度与出错时的重试抑制。
- **v1.1.4**（2026/12/19）：新增应用内 Microsoft Store 更新检查与安全的“更新并重启”（保护进行中的传输与打开中的文件、即时捕获外部 Store 更新并自动重启）；完善隐私政策卸载说明。
- **v1.1.3**（2026/12/19）：改善 macOS / iOS 版 Cryptomator 的 NFD 分解文件名兼容性、1601 年前时间戳处理及损坏本地状态文件的自动恢复。
- **v1.1.2**（2026/12/19）：统一开始菜单图标启动行为：“CryptDrive”打开设置窗口，“CryptDrive Explorer”打开内置资源管理器。
- **v1.1.1**（2026/12/19）：改进在其他电脑新装后及“恢复购买”时的 Microsoft Store 在线授权校验。
- **v1.1.0**（2026/12/18）：新增本地 SSD 0 字节占用的“虚拟 USB 驱动器模式（Dokan，D:–Z:）”；新增搜索清空（×）按钮、云端删除/回收站状态自动检测、登录后窗口切回最前端及 16:9 设置布局优化。
- **v1.0.3**（2026/12/14）：Microsoft Store 首次发布（支持 12 种语言、免配置只读演示保险库、购买前 OAuth 校验保护与免费 AI 配置提示词）。

---

## 开发者与许可协议

### 从源码自行构建（需要 .NET 10 SDK）

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # 生成 Microsoft Store 提交用 MSIX 及商店素材
```

如需由 AI 代理协助部署，请参阅 [AGENTS.md](../../AGENTS.md)。

### 许可协议

本项目公开源代码，任何人均可查阅与审计，**无论个人还是商业用途，均可自由从源代码自行构建供自己使用**（[LICENSE.txt](../../LICENSE.txt)）。Microsoft Store 版本同样允许个人、企业及商业用途。

但禁止向第三方分发、公开、共享或出售自行构建的可执行文件、安装程序、软件包或修改版本。自行构建的版本不支持自动更新；如需即装即用并享受自动更新，请通过 Microsoft Store 获取。

本软件按**“现状”（AS IS）**无担保提供；但是，因著作权人的故意或重大过失导致的损害，以及依据日本《消费者契约法》或其他相关法律法规不允许免责或限制责任的情形，不在此限。依据日本《消费者契约法》或其他适用法律法规著作权人须就轻过失承担损害赔偿责任时，赔偿责任以用户就本软件许可实际支付的对价金额为上限。重要文件请务必由用户自行负责在独立介质上保留备份（详见 [LICENSE.txt](../../LICENSE.txt) 与 [隐私政策](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=zh-Hans)）。

内部使用的第三方组件（.NET Runtime / WPF、Vanara、GitHub Octicons、DokanNet、LTRData.Extensions）分别适用各自的 MIT License（[THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt)；自包含安装包中的 Windows 原生运行时二进制文件依据 Microsoft .NET Library / Windows SDK 再分发许可协议进行再分发；用于虚拟 USB 驱动器模式的可选组件 `Dokan` Library v2〔`dokan2.dll` / `dokan2.sys`〕未随应用捆绑，由有需要的用户自行另行安装）。加密引擎、Google Drive API v3 客户端与 CryptDrive 资源管理器（`src/CryptDrive/Explorer`）均基于公开规范、.NET 10 WPF Fluent 主题（MIT）及 Windows 公开 API 以 C# 独立实现（详见 [docs/architecture.md](../architecture.md)）。
