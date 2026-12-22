# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | **Tiếng Việt**

**CryptDrive** là ứng dụng Windows 11 giúp **mã hóa và tải tệp thẳng lên Google Drive mà không tốn dung lượng bộ nhớ máy** (**tương thích với Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Chỉ cần kéo thả hoặc sao chép/di chuyển tệp vào **trình duyệt tệp chuyên dụng** — được thiết kế giống hệt giao diện và tính năng của Windows File Explorer — để tải lên trực tiếp không tốn dung lượng cục bộ, hoặc dùng **Windows File Explorer** tích hợp khi bạn cũng muốn lưu giữ tệp trên PC và theo dõi trực tiếp trạng thái trực tuyến (chỉ trên đám mây ☁) / ngoại tuyến (đã lưu trên PC ✓).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-vi-dark.gif">
    <img src="../assets/gifs/hero-vault-vi.gif" alt="Xem trước CryptDrive: trình duyệt tệp chuyên dụng, kéo thả tải lên mã hóa trực tiếp, tích hợp Windows File Explorer và khóa trong 1 cú nhấp" width="880">
  </picture>
</p>

Cả tên tệp lẫn nội dung bên trong kho lưu trữ đều được mã hóa AES-256 ngay trên PC của bạn trước khi gửi đi (tệp khóa được bảo vệ bằng mật khẩu `masterkey.cryptomator`, ngày sửa đổi, dung lượng, số lượng mục và tên thư mục của chính kho lưu trữ sẽ được lưu không mã hóa trên Google Drive).

- **Trình duyệt tệp chuyên dụng có giao diện và tính năng giống hệt Windows File Explorer — không cần làm quen lại**: Đầy đủ thẻ tab, thanh địa chỉ, Ngăn điều hướng, 7 chế độ xem, chọn vùng kéo thả, đổi tên `F2`, tìm kiếm tức thì `Ctrl+F` (chỉ mục tìm kiếm cục bộ đã mã hóa) và giao diện Sáng/Tối, thao tác quen thuộc y hệt Windows File Explorer.
- **Kéo thả hoặc sao chép/di chuyển vào trình duyệt chuyên dụng để mã hóa và tải thẳng lên Google Drive mà không tốn bộ nhớ máy**: Kéo thả hoặc sao chép/dán (di chuyển `Ctrl+X`→`Ctrl+V` / sao chép `Ctrl+C`→`Ctrl+V`) từ Windows File Explorer vào trình duyệt chuyên dụng để mã hóa cả tên tệp lẫn nội dung trong bộ nhớ RAM và tải thẳng lên Google Drive — Google không thể nhìn thấy nội dung (hạn chế quét tự động báo nhầm và khóa tài khoản) và không tốn dung lượng lưu trữ cục bộ cho dữ liệu tệp ngay cả khi chuyển lượng lớn dữ liệu từ ổ cứng HDD/SSD gắn ngoài (các dữ liệu quản lý nhỏ như nhật ký hoạt động, bản ghi đồng bộ và chỉ mục tìm kiếm được lưu cục bộ). Di chuyển và sao chép trong cùng kho diễn ra hoàn toàn trên đám mây (`0` byte tải xuống).
- **Khi cũng muốn giữ tệp trên máy, chỉ cần dùng Windows File Explorer (trạng thái trực tuyến / ngoại tuyến (☁/✓) & ẩn trong 1 cú nhấp)**: Tích hợp riêng từng kho lưu trữ vào Windows File Explorer để bạn lưu tệp trên PC bất cứ khi nào cần. Xem trạng thái thực trực tuyến (chỉ trên đám mây ☁) / ngoại tuyến (đã lưu trên PC ✓) và chuột phải **“Giải phóng dung lượng”** — điều mà Cryptomator + Google Drive cho máy tính không làm được — cùng tính năng tự động mở khóa mỗi ngày và khóa kiêm ẩn chỉ trong 1 cú nhấp trước khi rời bàn hay chia sẻ màn hình (bảng **“Hoạt động gần đây”** ở vùng thông báo cũng hiển thị tên tệp thật đã giải mã).
- **Kiến trúc Dual-Mount cho từng kho (Ổ đĩa USB ảo `D:`/`Z:` 0 byte SSD cục bộ + Chế độ Tiêu chuẩn không cần driver) & tương thích Cryptomator**: **Chế độ Tiêu chuẩn** dùng trực tiếp Cloud Files API gốc của Windows 11 (`cldapi.dll`), không cần driver bổ sung, Google Drive cho máy tính hay quyền quản trị. Cài riêng thư viện mã nguồn mở **`Dokan` Library v2** để bật **chế độ Ổ đĩa USB ảo (`D:`–`Z:`)** bên ngoài “This PC” với **0 byte tiêu thụ tệp trên SSD cục bộ** (giải mã RAM 32 KiB cho video lớn, sửa trực tiếp <= 16 MiB, tải lên theo luồng bản sao mới > 16 MiB; với ghi đè một phần > 16 MiB hãy lưu ra PC trước rồi sao chép). Hỗ trợ **12 ngôn ngữ**, phát hành trên Microsoft Store và tương thích hai chiều với **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (không hỗ trợ `SIV_CTRMAC` cũ).

Hệ điều hành hỗ trợ: **Windows 11 (64-bit)** | Đám mây hỗ trợ: **Google Drive**.

> **Nhận diện sản phẩm (tuyên bố không liên kết)**: CryptDrive là ứng dụng Windows độc lập do nhà phát triển độc lập `hinatamaxxx` tạo ra. Ứng dụng không có bất kỳ mối liên hệ nào với “abylon CRYPTDRIVE” của abylonsoft, Google LLC (Google Drive) hay Skymatic GmbH (Cryptomator).

---

## Tải xuống (Microsoft Store)

Kênh phân phối chính thức là **Microsoft Store** (tải ứng dụng miễn phí + tiện ích mua một lần trong ứng dụng): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Tải miễn phí + mua một lần (thanh toán 1 lần, không thuê bao)**: Tải miễn phí và bấm **“Dùng thử Kho Demo không cần thiết lập”** trong trình hướng dẫn lần đầu để mở trực tiếp Kho Demo trực tuyến chỉ đọc mà không cần thiết lập khóa OAuth hay đăng nhập Google. Khi muốn dùng kho của riêng bạn, hãy chạy kiểm tra nhanh khóa OAuth trước khi mua, rồi mua tiện ích vĩnh viễn thanh toán một lần trong ứng dụng (không phí hằng tháng) để đăng nhập Google, xác minh đọc/ghi Google Drive và dùng ngay Google Drive của chính bạn (gói miễn phí hoặc các gói dung lượng lớn như `Google AI Plus / Pro / Ultra`, v.v.) với toàn bộ tính năng được mở khóa, không giới hạn số kho, số tệp hay dung lượng.
- **Không cần quyền quản trị & tự động cập nhật**: Bản Microsoft Store cài đặt không cần quyền quản trị viên và tự động nhận cập nhật. Được phép dùng cho cả cá nhân, doanh nghiệp và công việc.
- **Chỉ cần thiết lập Google Drive API một lần khi dùng kho riêng**: Dùng thử Kho Demo không cần thiết lập gì. Khi dùng kho riêng, bạn chỉ cần tạo một lần khóa kết nối OAuth “Ứng dụng cho máy tính” miễn phí (JSON, ~5–10 phút) trên dự án Google Cloud của chính mình. Xem [Hướng dẫn thiết lập Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=vi) ([Markdown tiếng Nhật](../google-api-setup-guide.md)), hoặc chỉ cần sao chép-dán câu lệnh vào tiện ích Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Xem trước tính năng (GIF)

### 1. Mã hóa & tải tệp thẳng lên Google Drive mà không tốn bộ nhớ máy

Tệp được mã hóa trong bộ nhớ và truyền trực tiếp lên Google Drive mà không tạo bản sao tạm trên bộ nhớ máy. Ngay cả khi truyền tệp lớn từ SSD/HDD gắn ngoài cũng không chiếm dung lượng ổ C: (nhật ký, trạng thái đồng bộ và chỉ mục tìm kiếm được lưu cục bộ).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-vi-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-vi.gif" alt="Kéo thả tệp vào trình duyệt chuyên dụng để tải lên mã hóa trực tiếp mà không tạo bản sao tạm trên bộ nhớ máy" width="840">
  </picture>
</p>

### 2. Tích hợp Windows File Explorer & khóa/ẩn chỉ với 1 cú nhấp

Hằng ngày dùng tự động mở khóa như ổ đĩa gắn ngoài, và khi rời máy hoặc chia sẻ màn hình chỉ cần 1 cú nhấp để khóa và ẩn ngay khỏi File Explorer.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-vi-dark.gif">
    <img src="../assets/gifs/lock-and-tray-vi.gif" alt="Tích hợp Windows File Explorer và minh họa khóa kiêm ẩn chỉ trong 1 cú nhấp" width="840">
  </picture>
</p>

### 3. Tự động mã hóa AES-256 cục bộ cho cả tên tệp (`.c9r`) và nội dung

Trước khi tải lên, CryptDrive tự động mã hóa tên tệp (AES-SIV) và nội dung tệp (AES-256-GCM theo từng khối 32 KiB) ngay trên PC. Nhờ tương thích Cryptomator Vault Format 8, bạn có thể mở chung kho lưu trữ trên điện thoại.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-vi-dark.gif">
    <img src="../assets/gifs/cipher-transform-vi.gif" alt="Cơ chế chuyển đổi tên tệp và nội dung thành bản mã .c9r trên PC trước khi lưu lên Google Drive" width="840">
  </picture>
</p>

### 4. Chuyển đổi giao diện Sáng / Tối tức thì (hỗ trợ gốc 12 ngôn ngữ)

Từ **Chung → Giao diện (chủ đề)**, chuyển đổi tức thì chế độ Sáng/Tối cho toàn bộ cửa sổ đang mở và bảng vùng thông báo chỉ với một cú nhấp.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-vi.gif" alt="Chuyển đổi một nhấp giữa chế độ sáng và chế độ tối trong cài đặt ứng dụng" width="840">
</p>

---

## Trang web chính thức & tài liệu

- **Trang web chính thức (tổng quan, so sánh, FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=vi
- **Hướng dẫn thiết lập Google Drive API (~5–10 phút, có minh họa)**: [Bản web](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=vi) / [Markdown (tiếng Nhật)](../google-api-setup-guide.md)
- **Hướng dẫn thực tế & bài viết (7 bài)**: [Danh mục hướng dẫn](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=vi)
  - [Cách gắn Google Drive mã hóa thành ổ USB ảo (D:/Z:) tốn 0 byte SSD trên Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=vi)
  - [Quy trình kho lưu trữ mã hóa giúp giải phóng ổ SSD đầy ảnh AI, video và bộ sưu tập hình ảnh lớn](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=vi)
  - [Cách lưu trữ dữ liệu cá nhân nhạy cảm và tệp sở thích riêng tư được mã hóa trên Google Drive | Giải phóng bộ nhớ máy và ẩn tên tệp](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=vi)
  - [Cách ẩn thư mục riêng tư trước khi chia sẻ màn hình hoặc rời máy | Kho lưu trữ khóa trong 1 cú nhấp](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=vi)
  - [Cách mã hóa Google Drive trên Windows 11 | Hướng dẫn thực hành mã hóa phía máy khách](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=vi)
  - [Có đặt mật khẩu cho thư mục Google Drive được không? Giới hạn mặc định và giải pháp an toàn](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=vi)
  - [Cách dùng kho Cryptomator trên Windows không cần WinFsp hay ứng dụng đồng bộ | Kết nối trực tiếp Windows Cloud Files API](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=vi)
  - [So sánh phần mềm mã hóa Google Drive cho Windows | CryptDrive, Cryptomator, VeraCrypt và OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=vi)
- **Hỗ trợ & khắc phục sự cố**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=vi
- **Biểu mẫu liên hệ & góp ý**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=vi
- **Chính sách quyền riêng tư**: [Chính sách quyền riêng tư (Web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=vi) / [docs/privacy.html](../privacy.html)
- **Kiến trúc kỹ thuật**: [docs/architecture.md](../architecture.md)
- **Hướng dẫn cài đặt cho AI Agent**: [AGENTS.md](../../AGENTS.md)

---

## Bắt đầu sử dụng (4 bước)

1. **Chuẩn bị khóa kết nối Google (JSON) (chỉ lần đầu, miễn phí, ~5–10 phút)**
   Tạo khóa OAuth loại “Ứng dụng cho máy tính” trong dự án Google Cloud của riêng bạn. Làm theo [Hướng dẫn thiết lập Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=vi) ([Markdown](../google-api-setup-guide.md)) hoặc dán câu lệnh vào tiện ích Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Kết nối với Google Drive**
   Mở trình hướng dẫn từ **“Mở hướng dẫn kết nối Google Drive…”** (hoặc mục **“Tài khoản”** trong Cài đặt), chọn tệp JSON đã tải về (hoặc bấm **“Nhập ID thủ công”** để điền Client ID và Secret), rồi bấm **“Đăng ký và kiểm tra khóa”** / **“Đăng ký và đăng nhập Google”**. Khi đăng nhập, hộp thoại hướng dẫn 3 bước đa ngôn ngữ sẽ hiển thị; nếu trình duyệt (đồng bộ ngôn ngữ với CryptDrive) báo “Google chưa xác minh ứng dụng này”, chọn **Nâng cao** → **Đi tới (tên ứng dụng)** → **đánh dấu quyền truy cập Google Drive rồi bấm Tiếp tục**. Bạn cũng có thể thêm tài khoản Google thứ hai trở đi bằng **“+ Thêm tài khoản Google…”** trên cùng màn hình và đăng nhập nhiều tài khoản song song.
3. **Chuẩn bị kho lưu trữ**
   - **Tạo mới**: Bấm **“Tạo kho lưu trữ mới”** ở góc trên bên phải với 3 bước: (1) Tên → (2) Vị trí lưu (mặc định `/My Drive/CryptDrive`) → (3) Mật khẩu (tối thiểu 8 ký tự). Hãy ghi nhớ và cất giữ cẩn thận **khóa khôi phục** hiển thị ngay sau khi tạo.
   - **Nhập kho sẵn có trên Google Drive**: Bấm **“Nhập kho lưu trữ có sẵn”** → **“Tìm kho lưu trữ trên Google Drive”** để tự động tìm các kho Cryptomator hiện có.
   - **Chuyển kho Cryptomator từ máy tính**: Dùng **“Di chuyển kho lưu trữ trên PC này lên Google Drive”** để tải lên nguyên trạng đã mã hóa (không xóa kho gốc trên máy).
   - *Mẹo*: Nên **tạo duy nhất 1 kho lưu trữ và phân chia thư mục bên trong giống ổ đĩa D:** để chỉ cần quản lý một mật khẩu.
4. **Mở khóa và sử dụng**
   Bấm **“Mở khóa”** trên thẻ kho lưu trữ, nhập mật khẩu rồi bấm **“Mở trong CryptDrive”** để dùng ngay.

---

## Giao diện ứng dụng

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/explorer-dark.webp">
        <img src="../assets/screenshots/vi/explorer.webp" alt="Trình duyệt tệp chuyên dụng">
      </picture>
      <br><strong>Trình duyệt tệp chuyên dụng</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/vaults-dark.webp">
        <img src="../assets/screenshots/vi/vaults.webp" alt="Danh sách kho lưu trữ & tự động mở khóa">
      </picture>
      <br><strong>Danh sách kho lưu trữ & tự động mở khóa</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/transfer-dark.webp">
        <img src="../assets/screenshots/vi/transfer.webp" alt="Biểu đồ tốc độ & tiến trình truyền tệp">
      </picture>
      <br><strong>Biểu đồ tốc độ & tiến trình truyền tệp</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/activity-dark.webp">
        <img src="../assets/screenshots/vi/activity.webp" alt="Hoạt động gần đây & dung lượng ở vùng thông báo">
      </picture>
      <br><strong>Hoạt động gần đây & dung lượng ở vùng thông báo</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/vault-dark.webp">
        <img src="../assets/screenshots/vi/vault.webp" alt="Cài đặt kho lưu trữ & quản lý khóa khôi phục">
      </picture>
      <br><strong>Cài đặt kho lưu trữ & quản lý khóa khôi phục</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/vi/general-dark.webp">
        <img src="../assets/screenshots/vi/general.webp" alt="Giao diện & thiết lập 12 ngôn ngữ">
      </picture>
      <br><strong>Giao diện & thiết lập 12 ngôn ngữ</strong>
    </td>
  </tr>
</table>

### Cửa sổ Cài đặt (thanh điều hướng trái)

- **Kho lưu trữ**
  Nhóm các thẻ kho đã đăng ký theo từng tài khoản Google dạng khung thu gọn theo thứ tự đăng ký. Khi đăng nhập nhiều tài khoản Google cùng lúc, bạn có thể mở khóa và dùng song song các kho thuộc nhiều tài khoản khác nhau mà không cần chuyển tài khoản. Phía trên có **“Khóa tất cả kho lưu trữ”**, **“Nhập kho lưu trữ có sẵn”** và **“Tạo kho lưu trữ mới”**. Mỗi thẻ hiển thị trạng thái, đường dẫn thư mục cục bộ, các nút thao tác (**“Mở khóa”** / **“Khóa”**, **“Mở trong CryptDrive”**, **“Mở trong File Explorer”**, **“Cài đặt”**) và công tắc **“Tự động mở khóa trên PC này”**.
- **Tài khoản**
  Hỗ trợ đăng nhập đồng thời nhiều tài khoản Google, hiển thị email, dung lượng trống và số kho của từng tài khoản. Thêm tài khoản bằng **“+ Thêm tài khoản Google…”** (kèm hộp thoại hướng dẫn OAuth 12 ngôn ngữ × 3 bước), dùng menu **“⋯”** ở góc trên bên phải mỗi thẻ để **“Đăng xuất…”** (chỉ khóa trước các kho đang mở của tài khoản đó) hoặc **“Xóa tài khoản…”** (xóa danh sách kho, khóa tự động mở, chỉ mục tìm kiếm và thư mục cục bộ của tài khoản đó trong khi giữ nguyên dữ liệu mã hóa trên Google Drive), đăng nhập lại hoặc thay khóa JSON Google API dùng chung.
- **Chung**
  Gồm **“Giao diện (chủ đề)”** (Sáng / Tối / Tự động, đổi tức thì), ngôn ngữ hiển thị (12 ngôn ngữ: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), tự khởi động cùng Windows, hành động khi nhấp biểu tượng vùng thông báo, tùy chọn hộp thoại xác nhận xóa trong CryptDrive Explorer và lối tắt tới Windows Credential Manager.
- **Cập nhật**
  Kiểm tra phiên bản hiện tại và trạng thái cập nhật (bản Microsoft Store tự động cập nhật qua Store).
- **Giới thiệu**
  Xem phiên bản, thông tin tương thích, hướng dẫn cài đặt, điều khoản giấy phép CryptDrive và thông báo bản quyền bên thứ ba ngay trong ứng dụng.

### Biểu tượng vùng thông báo & bảng “Hoạt động gần đây”

- **Hành động mặc định**: Nhấp chuột trái hoặc phải mở bảng dọc phong cách OneDrive của Windows 11 ở vùng thông báo; nhấp đúp chuột trái mở CryptDrive Explorer (có thể tùy chỉnh trong **“Chung”**).
- **Hoạt động gần đây**: Hiển thị tác vụ đang truyền và lịch sử gần nhất (tải lên, tải xuống, lưu về PC, di chuyển, sao chép, đổi tên, xóa, lỗi) từ mới nhất. Lịch sử chỉ lưu trên RAM và sẽ xóa khi khóa kho. Phía dưới hiển thị dung lượng trống của từng tài khoản Google đang kết nối.

---

## Sử dụng hằng ngày

### CryptDrive Explorer

Thao tác trực tiếp với kho lưu trữ theo đúng thói quen Windows 11 File Explorer (thẻ tab, thanh địa chỉ, Ngăn điều hướng, 7 chế độ xem, đổi tên `F2`, xóa `Delete`, chọn vùng kéo thả [chọn cộng dồn khi bật hộp kiểm mục], cửa sổ mới `Ctrl+N`, tìm kiếm `Ctrl+F`, xem đường dẫn cục bộ thật `Ctrl+L` và hệ phân cấp tương phản Sáng/Tối Windows 11 Fluent 2).

- **Tải lên**: Kéo thả, **“Thêm tệp…”**, **“Thêm thư mục…”**, hoặc `Ctrl+V` từ Windows File Explorer. Mã hóa và truyền trực tiếp mà không tạo bản sao tạm trên bộ nhớ máy. Cửa sổ truyền tệp kèm biểu đồ tốc độ và thanh tiến trình mượt 60fps cho phép tạm dừng, tiếp tục hoặc hủy, và vẫn tiếp tục truyền kể cả khi bạn đóng cửa sổ trình duyệt tệp. Trong lúc truyền, các API chuẩn của Windows ngăn tự động ngủ, kiểm tra trước dung lượng trống máy và Google Drive, đồng thời cảnh báo trước khi tắt/khởi động lại máy.
- **Di chuyển & sao chép trong kho**: Kéo, `Ctrl+X` → `Ctrl+V` hoặc `Ctrl+C` → `Ctrl+V`. Xử lý hoàn toàn trên đám mây, không tải xuống hay tải lên lại. Bạn cũng có thể dán mục đã sao chép sang Windows File Explorer.
- **Mở tệp**: Mở video, âm thanh và tài liệu bằng ứng dụng mặc định (tệp chỉ trực tuyến được tải về có hiển thị tiến trình và nội dung chỉnh sửa được đồng bộ ngược lên kho).
- **Lưu về PC…**: Giải mã và xuất tệp hoặc thư mục đã chọn sang bất kỳ thư mục nào trên máy (kiểm tra trước dung lượng trống đích đến và không ghi đè tệp trùng tên, tự đặt thành `Tên (2)`).
- **Xóa & đồng bộ đa thiết bị**: Thao tác xóa chạy không lạc quan sau khi xác nhận, chuyển tệp (kể cả nội dung thư mục với tiến trình từng tệp) vào Thùng rác Google Drive (khôi phục được trong 30 ngày, hiển thị tên mã hóa `.c9r`). Thay đổi từ thiết bị khác được kiểm tra mỗi phút và khi chỉnh sửa đồng thời sẽ giữ cả hai bản mà không ghi đè. Tệp tạm như `desktop.ini`, `Thumbs.db`, `.DS_Store`, tệp khóa Office (`~$*`, v.v.), `*.tmp`, `*.crdownload`, `*.part` được tự động loại trừ khỏi đồng bộ đám mây.

### Windows File Explorer gốc (Gợi ý phân chia: Chế độ Chuẩn vs. Ổ USB Ảo)

Kho đang mở khóa dùng trực tiếp trong Windows File Explorer và ẩn ngay khi khóa. Vì chế độ gắn ổ **chọn riêng cho từng kho**, bạn nên phân chia theo loại dữ liệu như sau:

- **Chế độ Chuẩn (Tích hợp Explorer · Mặc định) = “Tệp dùng hằng ngày & chỉnh sửa thường xuyên”**: Tối ưu cho tài liệu hằng ngày (Word / Excel / PowerPoint), ghi chú, chú thích PDF, tệp dự án đang làm, tài liệu cần mở ngoại tuyến khi di chuyển và PC không muốn cài thêm driver (Dokan). Chỉ tệp đã mở mới được lưu đệm cục bộ nên mở lại và lưu nhanh như SSD, đồng thời ghi đè tệp lớn hơn 16 MiB không giới hạn (nhấp chuột phải **“Luôn giữ trên thiết bị này”** hoặc **“Giải phóng dung lượng”** bất cứ lúc nào để chuyển đổi).
- **Chế độ Ổ USB Ảo (`D:`–`Z:`, khi cài riêng Dokan) = “Video, sách điện tử tự scan & kho sao lưu”**: Tối ưu cho thư viện video (phim, bản ghi hình tua mượt), sách điện tử & truyện tranh tự scan/số hóa (mở trực tiếp tệp PDF / ZIP / CBZ dung lượng lớn bằng trình đọc), kho ảnh AI tạo sinh & ảnh chụp, cùng các bản sao lưu lạnh ít chỉnh sửa. Chỉ giải mã theo nhu cầu từng khối 32 KiB trên RAM nên mở hàng chục GB vẫn tốn **0 byte dung lượng tệp SSD cục bộ**, không cần thao tác “Giải phóng dung lượng” và không để lại bộ đệm giải mã sau khi khóa.
- **Gợi ý dùng song song 2 kho & mẹo tải lên hàng loạt**: Mở khóa đồng thời hai kho riêng — ví dụ **“Hằng ngày & Tài liệu” dùng Chế độ Chuẩn** và **“Video, Sách scan & Sao lưu” dùng Ổ USB Ảo (`Z:`)** — để tận hưởng ưu điểm của cả hai (di chuyển giữa hai kho khác nhau phải giải mã rồi mã hóa lại vì mỗi kho có khóa chính riêng, nên hãy phân thư mục trong cùng một kho cho dữ liệu cùng nhóm). Ngoài ra, **khi tải lên hàng loạt hàng trăm tệp, hãy kéo thả (hoặc dán) trực tiếp vào “CryptDrive Explorer” ở trên thay vì sao chép qua `Z:` hay thư mục tích hợp**: ứng dụng kiểm tra song song các thư mục đích hiện có (tối đa 6 cùng lúc), không ghi đúp lên SSD và tránh bị thao tác đọc biểu tượng của Windows Explorer hay quét đọc lại của Windows Defender xen ngang, cho tốc độ tải lên nhanh và ổn định nhất.

---

## Mở khóa & bảo mật

- **Quản lý & độ mạnh mật khẩu**: Mật khẩu không bao giờ được lưu ở bất cứ đâu và không bao giờ rời khỏi PC. Một bản sao cục bộ của tệp khóa (`masterkey.cryptomator`) được bảo vệ bằng Windows DPAPI để đối chiếu nhanh. Kho mới yêu cầu tối thiểu 8 ký tự; để chống tấn công dò mật khẩu ngoại tuyến, hãy ưu tiên **cụm mật khẩu dài gồm nhiều từ hoặc chuỗi ngẫu nhiên từ trình quản lý mật khẩu**.
- **Tự động mở khóa trên PC này (mặc định bật khi tạo/mở khóa/nhập kho)**: Khi bật, lưu khóa mở kho (không phải mật khẩu) vào Windows Credential Manager (bảo vệ bằng DPAPI) dưới tên `CryptDrive: <Tên kho>` (vì ô **“Tự động mở khóa trên PC này vào lần sau”** được đánh dấu mặc định trong các hộp thoại tạo, mở khóa và nhập kho, hãy bỏ chọn hoặc tắt công tắc trên thẻ kho lưu trữ trên máy tính xách tay hay máy dùng chung; việc bật lại từ tắt sang bật trên thẻ kho luôn yêu cầu xác nhận lại mật khẩu).
- **Khóa**: Khóa ngay chỉ với 1 cú nhấp miễn là không có tác vụ đang truyền và không ứng dụng nào đang giữ tệp mở (kể cả tay cầm đọc như phát video). Ghi đè 0 lên các byte khóa trong bộ nhớ, ẩn mục trong Ngăn điều hướng và các tệp giữ chỗ chỉ trực tuyến (chỉ dọn thư mục cục bộ khi không còn tệp nào lưu trên máy). Khóa tự động mở vẫn được giữ trong Credential Manager sau khi khóa (để xóa, hãy tắt **“Tự động mở khóa trên PC này”** trên thẻ hoặc xóa kho/tài khoản). Các tệp đã mở hoặc ghim vẫn giữ ở trạng thái đã giải mã trong `%USERPROFILE%\CryptDrive` sau khi khóa — hãy giải phóng qua chuột phải **“Giải phóng dung lượng”** hoặc khóa Windows bằng `Win+L` khi rời máy.
- **Mô hình mối đe dọa, giới hạn & nền tảng bảo mật 4 lớp có thể kiểm chứng (chi tiết tại [SECURITY.md](../../SECURITY.md))**: Vì `masterkey.cryptomator` nằm trên Google Drive, tính bảo mật phụ thuộc vào độ mạnh mật khẩu (không hỗ trợ mã hóa bằng khóa phần cứng hay passkey). Ngày sửa đổi, dung lượng, số lượng mục và tên thư mục kho không được mã hóa; không thể phát hiện hành vi xóa, quay lui hay tráo bản mã của kẻ tấn công có quyền ghi vào Google Drive. Phạm vi OAuth là toàn bộ Drive (`drive`). Dù chưa thực hiện kiểm toán mã nguồn hay mật mã thủ công có trả phí bởi bên thứ ba, tính minh bạch và an toàn được bảo đảm bằng 4 lớp có thể tự kiểm chứng: ① **Kiểm duyệt chính thức của Microsoft Store & phân phối độc quyền bằng MSIX do Microsoft ký số** (không phát hành tệp `.exe` rời ngoài Store), ② **Công khai toàn bộ mã nguồn trên GitHub & báo cáo lỗ hổng riêng tư qua [SECURITY.md](../../SECURITY.md)**, ③ **Giám sát lỗ hổng liên tục bằng GitHub Secret Scanning (Push Protection) & Dependabot**, và ④ **Không máy chủ nhà phát triển** (kết nối HTTPS trực tiếp PC ⇄ API chính thức của Google cùng kiểm thử tự động bộ vectơ chuẩn RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8).
- **Khóa khôi phục (`XXXX-XXXX-…`)**: Giúp mở khóa và đặt lại mật khẩu nếu bạn quên. Xem bất cứ lúc nào tại **“Cài đặt”** → **“Hiện khóa khôi phục…”** (yêu cầu nhập lại mật khẩu); khi sao chép sẽ không lưu vào lịch sử bảng nhớ tạm hay đồng bộ đám mây của Windows.
- **Đổi mật khẩu & `.bkup`**: Chỉ ghi lại tệp khóa nên hoàn tất tức thì. Đúng theo đặc tả Cryptomator, bản sao lưu tệp khóa cũ (`masterkey.cryptomator.XXXXXXXX.bkup`) vẫn được giữ lại. Nếu nghi ngờ lộ mật khẩu, hãy tạo kho mới và chuyển dữ liệu thay vì chỉ đổi mật khẩu.
- **Gỡ bỏ hoặc xóa kho (xác nhận 2 bước)**: **“Xóa khỏi danh sách…”** xóa mục danh sách, khóa tự động mở, tích hợp File Explorer và thư mục cục bộ trên máy này (gồm cả tệp ngoại tuyến) nhưng giữ nguyên kho trên Google Drive. **“Xóa kho lưu trữ…”** (nút đỏ) yêu cầu xác nhận mật khẩu và gõ tay `delete my data` để chuyển kho vào Thùng rác Google Drive đồng thời dọn dữ liệu cục bộ.

---

## Chuyển đổi & dùng song song với Cryptomator

CryptDrive đọc và ghi trực tiếp Vault Format 8 (`SIV_GCM`) mà không cần chuyển đổi định dạng, vì vậy **không phải di chuyển một chiều**. Bạn có thể dùng chung một kho lưu trữ với CryptDrive trên Windows và Cryptomator trên macOS, Linux và điện thoại.

| Hạng mục | Đặc tả tương thích Cryptomator |
| --- | --- |
| Tên tệp | Mã hóa AES-SIV (`.c9r`); tên dài hơn 220 ký tự được tách sang thư mục `.c9s` |
| Nội dung tệp | AES-256-GCM (từng khối 32 KiB) |
| Cấu trúc thư mục | `dir.c9r` kèm bản dự phòng `dirid.c9r` |
| Tệp khóa chính | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); đổi mật khẩu ở bên nào vẫn mở khóa được lẫn nhau |
| Bản sao lưu khóa | `masterkey.cryptomator.XXXXXXXX.bkup` (4 byte đầu SHA-256); giữ nguyên các bản sao lưu cũ |
| Khóa khôi phục | **Định dạng hiển thị khác nhau** (Cryptomator dùng 44 từ tiếng Anh; CryptDrive dùng mã chữ-số `XXXX-XXXX-…`). Cả hai đại diện cùng một khóa gốc nên khóa 44 từ vẫn tiếp tục dùng được trên Cryptomator |

Các thuật toán mã hóa cơ sở (scrypt, AES-SIV, RFC 3394, v.v.) được kiểm thử tự động khớp với bộ vector thử nghiệm RFC công khai. Xem chi tiết tại [docs/architecture.md](../architecture.md).

---

## Giới hạn của Google Drive

Thông số tính đến tháng 11/2026. Xem mức mới nhất tại [Giới hạn Google Drive API](https://developers.google.com/workspace/drive/api/guides/limits).

| Hạng mục giới hạn | Mức giới hạn | Ảnh hưởng trong CryptDrive |
| --- | --- | --- |
| Hạn mức tải lên | Tối đa 750 GB mỗi ngày / tài khoản | Di chuyển dung lượng lớn chia làm nhiều ngày (tải tiếp sau ~24 giờ) |
| Dung lượng lưu trữ | Bộ nhớ tài khoản Google (dùng chung với Gmail & Ảnh) | Hiển thị dung lượng trống ở **“Tài khoản”** và bảng vùng thông báo |
| Kích thước tệp tối đa | Tối đa 5 TB mỗi tệp | Thực tế không giới hạn |
| Số người dùng (ứng dụng chưa xác minh) | Tối đa 100 người dùng | Dư dả cho cá nhân, gia đình và nhóm nhỏ |
| Thời hạn đăng nhập | 7 ngày nếu trạng thái là “Thử nghiệm” | Chuyển sang **“Đang hoạt động”** theo hướng dẫn để không phải đăng nhập lại |
| Chi phí API | Miễn phí cho nhu cầu thông thường | Không phát sinh phí nếu không liên kết tài khoản thanh toán |

---

## Quyền riêng tư, gỡ cài đặt & khắc phục sự cố

### Quyền riêng tư

Trong tích hợp Google Drive hiện tại, CryptDrive không vận hành máy chủ của nhà phát triển; dữ liệu kho truyền trực tiếp qua HTTPS giữa PC của bạn và Google Drive API (riêng biệt, ứng dụng gửi yêu cầu chỉ đọc `GET`/`HEAD` không chứa thông tin người dùng tới GitHub Pages cho trang hoàn tất đăng nhập, kiểm tra kết nối hướng dẫn, văn bản câu lệnh `ai-prompts.json` và tệp Kho Demo trước khi mua. Với bản Microsoft Store, việc mua và kiểm tra giấy phép chỉ dùng Microsoft Store và API chuẩn `Windows.Services.Store`, không qua máy chủ nhà phát triển). Token OAuth và bản sao khóa được bảo vệ bởi Windows DPAPI, chỉ mục tìm kiếm cục bộ mã hóa AES-256-GCM và hoàn toàn không gửi dữ liệu đo từ xa hay phân tích. *(Lưu ý: Nếu bản cập nhật tương lai bổ sung dịch vụ khác như OneDrive, cơ chế xác thực hoặc truyền thông có thể thay đổi và sẽ được thông báo trong ghi chú phát hành cùng Chính sách quyền riêng tư.)* Xem [Chính sách quyền riêng tư](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=vi) ([docs/privacy.html](../privacy.html)).

### Gỡ cài đặt

Gỡ cài đặt từ **Cài đặt → Ứng dụng → Ứng dụng đã cài đặt** trên Windows. Các kho lưu trữ mã hóa trên Google Drive vẫn được giữ nguyên.

Với bản Microsoft Store, sau khi gỡ cài đặt vẫn còn **khóa tự động mở trong Credential Manager** và **các tệp đã giải mã tại `%USERPROFILE%\CryptDrive`**. Nếu không cần nữa, hãy tắt **“Tự động mở khóa trên PC này”** trên từng thẻ trước khi gỡ (hoặc dùng **“⋯” → “Xóa tài khoản…”** trong trang **“Tài khoản”** để xóa cùng lúc khóa và thư mục cục bộ của tài khoản đó), hoặc xóa thủ công mục `CryptDrive:` trong Windows Credential Manager và `%USERPROFILE%\CryptDrive`.

### Khắc phục sự cố

| Triệu chứng | Nguyên nhân phổ biến & cách xử lý |
| --- | --- |
| `redirect_uri_mismatch` | Loại ứng dụng khách OAuth không phải **“Ứng dụng cho máy tính”** |
| `access_denied` / bị chặn truy cập | Trạng thái phát hành vẫn là “Thử nghiệm” — bấm **“Xuất bản ứng dụng”** trong mục Đối tượng |
| Hết hạn đăng nhập sau ~7 ngày | Trạng thái phát hành vẫn là “Thử nghiệm” |
| Chưa cấp quyền truy cập Google Drive | Đã bỏ chọn ô cấp quyền Google Drive trên màn hình đồng ý |
| Đạt giới hạn tải lên hằng ngày | Giới hạn 750 GB/ngày của Google Drive — thử lại sau ~24 giờ |
| Thông báo “Thư mục/Tệp đang được sử dụng” khi ghi đè lên Ổ đĩa USB ảo | Ghi đè vào thư mục đang mở trong File Explorer (đặc biệt chứa bộ cài `.exe` / `.msi` lớn) có thể tạm thời xung đột với quá trình quét của Windows Defender hoặc đọc biểu tượng. Đợi vài giây (đến vài chục giây với tệp lớn) rồi bấm **Thử lại**, hoặc đóng thư mục đích trước khi sao chép |

Bản Microsoft Store ghi nhật ký hoạt động mỗi ngày một tệp tại `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Lịch sử phiên bản

*Ra mắt sau giai đoạn thử nghiệm và viết lại toàn bộ v0.7–v0.18 (2026/10–11), loại bỏ hoàn toàn công cụ ngoài để xây dựng lõi mã hóa C# thuần và tích hợp gốc Windows 11.*

- **v1.1.7** (2026/12/21): Hợp nhất và tinh gọn quản lý trạng thái nội bộ giữa chế độ Tiêu chuẩn và chế độ Ổ USB Ảo, nâng cao độ chính xác khi phát hiện thay đổi trong quá trình đồng bộ song song; cải thiện bảo vệ loại trừ liên kết tượng trưng (symlink)/junction ngoài ở chế độ Tiêu chuẩn, ưu tiên xóa tệp xem tạm và cải thiện độ phản hồi khi thoát ứng dụng hoặc tắt Windows, đồng thời cải thiện việc xóa khóa trong bộ nhớ khi cầu nối dừng.
- **v1.1.6** (2026/12/20): Tăng cường xóa bộ nhớ (ghi đè bằng số 0) khi ghi phát trực tuyến tệp dung lượng lớn trên Ổ USB Ảo và khi xử lý tên tệp mã hóa; cải thiện khả năng khôi phục khi mở rộng danh sách thư mục gặp lỗi một phần ở chế độ Tiêu chuẩn, xác thực tiêu đề mã hóa khi đồng bộ tệp rỗng và tăng cường bảo vệ khi xóa tên tệp dài (.c9s) hoặc thư mục có tên đặc biệt.
- **v1.1.5** (2026/12/20): Bổ sung tự động gửi lại và lưu bản sao đổi tên khi mất kết nối tạm thời hoặc xảy ra xung đột lúc lưu trên Ổ USB Ảo, gắn chế độ chống ghi cho thư mục chia sẻ chỉ đọc và bảo vệ tệp đã di chuyển trong lúc xóa thư mục; cải thiện độ ổn định đọc trước khi phát video, tốc độ đồng bộ thay đổi ở kho có nhiều thư mục và hạn chế thử lại khi gặp lỗi.
- **v1.1.4** (2026/12/19): Thêm kiểm tra cập nhật Microsoft Store trong ứng dụng và “Cập nhật và khởi động lại” an toàn (bảo vệ tác vụ đang truyền & tệp đang mở, phát hiện cập nhật từ Store bên ngoài và khởi động lại sạch sẽ); mở rộng mục gỡ cài đặt trong Chính sách quyền riêng tư.
- **v1.1.3** (2026/12/19): Cải thiện tương thích tên tệp NFD của Cryptomator trên macOS / iOS, xử lý mốc thời gian trước năm 1601 và tự khôi phục tệp trạng thái cục bộ bị hỏng.
- **v1.1.2** (2026/12/19): Đồng nhất lối tắt Start Menu 1:1: “CryptDrive” mở Cài đặt và “CryptDrive Explorer” mở trình duyệt tệp tích hợp.
- **v1.1.1** (2026/12/19): Cải thiện khôi phục giấy phép Microsoft Store trực tuyến ngay sau khi cài đặt trên PC khác và khi chọn “Khôi phục giao dịch mua”.
- **v1.1.0** (2026/12/18): Thêm chế độ Ổ USB Ảo (Dokan, D:–Z:) tiêu thụ 0 byte SSD cục bộ; thêm nút xóa tìm kiếm (×), tự động phát hiện kho đã xóa/trong thùng rác trên đám mây, đưa cửa sổ lên trước sau khi đăng nhập và tinh chỉnh bố cục Cài đặt 16:9.
- **v1.0.3** (2026/12/14): Phát hành lần đầu trên Microsoft Store (12 ngôn ngữ, Kho Demo chỉ đọc không cần cấu hình, kiểm tra khóa OAuth trước khi mua và prompt thiết lập bằng AI miễn phí).

---

## Dành cho nhà phát triển & giấy phép

### Tự biên dịch từ mã nguồn (cần .NET 10 SDK)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Đóng gói MSIX và hình ảnh cho Microsoft Store
```

Để nhờ AI Agent hỗ trợ cài đặt, xem [AGENTS.md](../../AGENTS.md).

### Giấy phép

Mã nguồn được công khai. Bất kỳ ai cũng có thể xem và kiểm tra, đồng thời **bạn được tự do biên dịch CryptDrive từ mã nguồn để tự sử dụng, dù cho mục đích cá nhân hay công việc** ([LICENSE.txt](../../LICENSE.txt)). Bản Microsoft Store cũng được phép sử dụng cho cá nhân, doanh nghiệp và công việc.

Tuy nhiên, nghiêm cấm phân phối, công khai, chia sẻ hoặc bán các tệp thực thi đã biên dịch, trình cài đặt, gói cài đặt hoặc phiên bản chỉnh sửa cho bên thứ ba. Bản tự biên dịch không có cập nhật tự động; nếu muốn dùng ngay với cập nhật tự động, vui lòng tải từ Microsoft Store.

CryptDrive được cung cấp **“nguyên trạng” (AS IS)** không kèm bảo hành dưới bất kỳ hình thức nào; tuy nhiên, điều khoản miễn trừ này không áp dụng đối với thiệt hại do hành vi cố ý hoặc sơ suất nghiêm trọng của chủ sở hữu bản quyền, cũng như các trường hợp Luật Hợp đồng Người tiêu dùng của Nhật Bản hoặc các luật bảo vệ người tiêu dùng bắt buộc khác không cho phép miễn trừ hoặc giới hạn trách nhiệm. Trường hợp chủ sở hữu bản quyền phải chịu trách nhiệm do sơ suất nhẹ theo Luật Hợp đồng Người tiêu dùng của Nhật Bản hoặc các luật hiện hành khác, mức bồi thường tối đa được giới hạn bằng số tiền người dùng thực tế đã thanh toán cho giấy phép phần mềm này. Bạn tự chịu trách nhiệm luôn lưu giữ bản sao lưu độc lập cho các tệp quan trọng trên phương tiện khác (xem chi tiết tại [LICENSE.txt](../../LICENSE.txt) và [Chính sách quyền riêng tư](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=vi)).

Các thành phần bên thứ ba sử dụng nội bộ (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) tuân theo Giấy phép MIT tương ứng của từng phần mềm ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); các tệp nhị phân runtime gốc của Windows trong gói độc lập được phân phối lại theo giấy phép phân phối lại Microsoft .NET Library / Windows SDK; thư viện tùy chọn `Dokan` Library v2 [`dokan2.dll` / `dokan2.sys`] cho chế độ ổ USB ảo không được đóng gói kèm và do người dùng có nhu cầu tự cài đặt riêng). Công cụ mã hóa, máy khách Google Drive API v3 và CryptDrive Explorer (`src/CryptDrive/Explorer`) được triển khai bằng C# dựa trên đặc tả công khai, giao diện WPF Fluent của .NET 10 (MIT) và các API công khai của Windows (xem [docs/architecture.md](../architecture.md)).
