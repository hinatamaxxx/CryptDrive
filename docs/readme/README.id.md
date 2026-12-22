# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | [한국어](./README.ko.md) | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | **Bahasa Indonesia** | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive** adalah aplikasi Windows 11 yang **mengenkripsi dan mengunggah file langsung ke Google Drive tanpa memakai ruang penyimpanan lokal** (**kompatibel dengan Cryptomator 1.7+ Vault Format 8 / `SIV_GCM`**). Seret & lepas atau salin/pindahkan file ke **Penjelajah Khusus** — yang dirancang menyerupai tampilan dan fitur Windows File Explorer — untuk unggah langsung tanpa memakan ruang lokal, atau gunakan **Windows File Explorer** yang terintegrasi saat Anda ingin menyimpan file di PC juga sambil melihat status online (hanya di cloud ☁) / offline (tersimpan di PC ✓) secara nyata.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-id-dark.gif">
    <img src="../assets/gifs/hero-vault-id.gif" alt="Pratinjau CryptDrive: penjelajah khusus, unggah terenkripsi langsung seret & lepas, integrasi Windows File Explorer, dan kunci 1 klik" width="880">
  </picture>
</p>

Baik nama file maupun isi file di dalam brankas dienkripsi dengan AES-256 di PC Anda sebelum dikirim (file kunci yang dilindungi kata sandi `masterkey.cryptomator`, tanggal ubah, ukuran file, jumlah item, serta nama folder brankas itu sendiri disimpan tanpa enkripsi di Google Drive).

- **Penjelajah Khusus dengan tampilan dan fitur seperti Windows File Explorer — tanpa perlu adaptasi**: Gunakan tab, bilah alamat, Panel navigasi, 7 mode tampilan, pilihan kotak seret, ubah nama `F2`, pencarian instan `Ctrl+F` (indeks pencarian lokal terenkripsi), serta tema Terang/Gelap dengan pengalaman yang sama persis seperti Windows File Explorer.
- **Seret & lepas atau salin/pindahkan ke Penjelajah Khusus untuk enkripsi & unggah langsung ke Google Drive tanpa memakai penyimpanan lokal**: Seret & lepas atau salin/tempel (pindah `Ctrl+X`→`Ctrl+V` / salin `Ctrl+C`→`Ctrl+V`) dari Windows File Explorer ke Penjelajah Khusus agar nama file dan isinya dienkripsi di memori lalu diunggah langsung ke Google Drive — tidak terlihat oleh Google (membantu mencegah salah deteksi pemindaian otomatis maupun pemblokiran akun) dan tidak memakan ruang penyimpanan lokal untuk data file bahkan saat mentransfer file besar dari HDD/SSD eksternal (data pengelolaan kecil seperti log operasi, catatan sinkronisasi, dan indeks pencarian disimpan secara lokal). Pemindahan dan penyalinan di dalam brankas selesai sepenuhnya di cloud (`0` byte diunduh).
- **Saat ingin menyimpan file di lokal juga, cukup gunakan Windows File Explorer (status online / offline (☁/✓) & sembunyikan 1 klik)**: Terintegrasi per brankas ke Windows File Explorer agar Anda bisa tetap menyimpan file di PC kapan pun dibutuhkan. Nikmati status nyata online (hanya di cloud ☁) / offline (tersimpan di PC ✓) dan klik kanan **“Kosongkan ruang”** — yang tidak bisa diberikan kombinasi Cryptomator + Google Drive untuk Desktop — lengkap dengan buka kunci otomatis setiap hari serta kunci & sembunyikan dalam 1 klik saat meninggalkan meja atau berbagi layar (panel **“Aktivitas terbaru”** di area notifikasi juga menampilkan nama file asli yang telah didekripsi).
- **Arsitektur Dual-Mount per Brankas (Drive USB Virtual `D:`/`Z:` 0 Byte SSD Lokal + Mode Standar Tanpa Driver) & Kompatibilitas Cryptomator**: **Mode Standar** terhubung langsung melalui Cloud Files API bawaan Windows 11 (`cldapi.dll`) tanpa driver tambahan, tanpa Google Drive untuk desktop, dan tanpa hak admin. Dengan memasang **`Dokan` Library v2** sumber terbuka secara terpisah, aktifkan **Mode Drive USB Virtual (`D:`–`Z:`)** di luar “This PC” dengan **0 byte konsumsi file SSD lokal** (dekripsi RAM 32 KiB untuk video, edit langsung <= 16 MiB, unggah streaming salinan baru > 16 MiB; untuk timpa sebagian > 16 MiB simpan lokal dulu lalu salin). Mendukung **12 bahasa**, tersedia di Microsoft Store, dan kompatibel penuh dengan **Cryptomator 1.7+ (Vault Format 8 / `SIV_GCM`)** (`SIV_CTRMAC` lama tidak didukung).

OS didukung: **Windows 11 (64-bit)** | Cloud didukung: **Google Drive**.

> **Identifikasi Produk (Pernyataan Non-Afiliasi)**: CryptDrive adalah aplikasi Windows independen yang dibuat oleh pengembang independen `hinatamaxxx`. Aplikasi ini tidak berafiliasi dengan “abylon CRYPTDRIVE” dari abylonsoft, Google LLC (Google Drive), maupun Skymatic GmbH (Cryptomator).

---

## Unduh (Microsoft Store)

Distribusi resmi tersedia melalui **Microsoft Store** (unduh aplikasi gratis + add-on beli sekali di dalam aplikasi): https://apps.microsoft.com/detail/9PDQ866BBNL0

- **Unduh gratis + beli sekali (pembayaran tunggal, tanpa langganan)**: Unduh gratis lalu klik **“Coba demo tanpa setelan”** pada panduan awal untuk langsung membuka Brankas Demo online baca-saja tanpa menyiapkan kunci OAuth maupun login Google. Untuk menggunakan brankas sendiri, lakukan pemeriksaan singkat kunci OAuth sebelum membeli, lalu beli add-on permanen satu kali bayar di dalam aplikasi (tanpa biaya bulanan) guna login Google, memverifikasi baca/tulis Google Drive, dan memakai Google Drive milik Anda sendiri apa adanya (paket gratis maupun paket berkapasitas besar seperti `Google AI Plus / Pro / Ultra`, dll.) dengan seluruh fitur terbuka tanpa batas jumlah brankas, file, maupun kapasitas.
- **Tanpa hak administrator & pembaruan otomatis**: Versi Microsoft Store terpasang tanpa hak admin dan otomatis mendapat pembaruan. Diizinkan untuk penggunaan pribadi, perusahaan, dan bisnis.
- **Penyiapan Google Drive API satu kali hanya jika memakai brankas sendiri**: Mencoba Brankas Demo tidak memerlukan penyiapan apa pun. Untuk brankas sendiri, cukup buat satu kali kunci koneksi OAuth “Aplikasi desktop” gratis (JSON, ~5–10 menit) di proyek Google Cloud Anda sendiri. Ikuti [Panduan Penyiapan Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=id) ([Markdown bahasa Jepang](../google-api-setup-guide.md)) atau cukup salin-tempel prompt ke ekstensi Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).

---

## Pratinjau Fitur (GIF)

### 1. Enkripsi & Unggah File Langsung ke Google Drive Tanpa Memakai Penyimpanan Lokal

File dienkripsi di memori dan dialirkan langsung ke Google Drive tanpa membuat salinan sementara di penyimpanan lokal. Bahkan transfer file besar dari SSD/HDD eksternal tidak akan memenuhi drive C: (log, catatan sinkronisasi, dan indeks pencarian disimpan secara lokal).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-id-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-id.gif" alt="Seret dan lepas file ke penjelajah khusus untuk unggah terenkripsi langsung tanpa salinan sementara di penyimpanan lokal" width="840">
  </picture>
</p>

### 2. Integrasi Windows File Explorer & Kunci/Sembunyikan 1 Klik

Gunakan buka kunci otomatis sehari-hari seperti drive eksternal, dan kunci dengan 1 klik sebelum meninggalkan meja atau berbagi layar agar brankas langsung tersembunyi dari File Explorer.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-id-dark.gif">
    <img src="../assets/gifs/lock-and-tray-id.gif" alt="Integrasi Windows File Explorer dan demo kunci serta sembunyikan dalam 1 klik" width="840">
  </picture>
</p>

### 3. Enkripsi AES-256 Lokal Otomatis untuk Nama File (`.c9r`) dan Isi

Sebelum diunggah, CryptDrive otomatis mengenkripsi nama file (AES-SIV) dan isi file (AES-256-GCM per blok 32 KiB) di PC Anda. Karena kompatibel dengan Cryptomator Vault Format 8, brankas yang sama juga dapat dibuka di ponsel.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-id-dark.gif">
    <img src="../assets/gifs/cipher-transform-id.gif" alt="Cara nama file dan isi diubah menjadi teks sandi .c9r di PC sebelum disimpan ke Google Drive" width="840">
  </picture>
</p>

### 4. Pergantian Tema Terang / Gelap Instan (UI Asli 12 Bahasa)

Dari **Umum → Tampilan (Tema)**, ubah tema Terang/Gelap pada seluruh jendela terbuka dan panel area notifikasi secara instan dengan satu klik.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-id.gif" alt="Beralih satu klik antara mode terang dan mode gelap di pengaturan aplikasi" width="840">
</p>

---

## Situs Web Resmi & Dokumentasi

- **Situs Web Resmi (Ringkasan, Perbandingan, FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=id
- **Panduan Penyiapan Google Drive API (~5–10 menit, bergambar)**: [Versi Web](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=id) / [Markdown (Jepang)](../google-api-setup-guide.md)
- **Panduan Praktis & Artikel (7 Artikel)**: [Daftar Panduan](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=id)
  - [Cara Mount Google Drive Terenkripsi sebagai Drive USB Virtual (D:/Z:) 0 Byte SSD di Windows 11](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=id)
  - [Alur Kerja Brankas Terenkripsi untuk Mengosongkan SSD yang Penuh Gambar AI, Video, dan Foto](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=id)
  - [Cara Menyimpan Data Pribadi Sensitif dan File Hobi Pribadi Terenkripsi di Google Drive | Hemat Ruang Lokal Sambil Menyembunyikan Nama File](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=id)
  - [Cara Menyembunyikan Folder Pribadi Sebelum Berbagi Layar atau Meninggalkan Meja | Brankas Kunci 1 Klik](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=id)
  - [Cara Mengenkripsi Google Drive di Windows 11 | Panduan Praktis Enkripsi Sisi Klien](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=id)
  - [Bisakah Folder Google Drive Diberi Kata Sandi? Batasan Resmi dan Solusi Aman](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=id)
  - [Cara Menggunakan Brankas Cryptomator di Windows Tanpa WinFsp atau Aplikasi Sinkronisasi | Windows Cloud Files API Langsung](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=id)
  - [Perbandingan Software Enkripsi Google Drive untuk Windows | CryptDrive, Cryptomator, VeraCrypt & OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=id)
- **Dukungan & Pemecahan Masalah**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=id
- **Formulir Kontak & Saran Fitur**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=id
- **Kebijakan Privasi**: [Kebijakan Privasi (Web)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=id) / [docs/privacy.html](../privacy.html)
- **Arsitektur Teknis**: [docs/architecture.md](../architecture.md)
- **Panduan Penyiapan Agen AI**: [AGENTS.md](../../AGENTS.md)

---

## Cara Memulai (4 Langkah)

1. **Siapkan kunci koneksi Google (JSON) (hanya pertama kali, gratis, ~5–10 menit)**
   Buat kunci OAuth bertipe “Aplikasi desktop” di proyek Google Cloud Anda. Ikuti [Panduan Penyiapan Google API](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=id) ([Markdown](../google-api-setup-guide.md)), atau tempelkan prompt ke ekstensi Chrome [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd).
2. **Hubungkan ke Google Drive**
   Buka panduan dari **“Buka panduan koneksi Google Drive…”** (atau halaman **“Akun”** di Pengaturan), pilih JSON yang telah diunduh (atau klik **“Masukkan ID secara manual”** untuk memasukkan ID & rahasia klien), lalu klik **“Daftarkan dan periksa kunci”** / **“Daftar & login ke Google”**. Saat login, modal panduan 3 langkah multibahasa akan tampil; ketika browser (sinkron dengan bahasa CryptDrive) menampilkan “Google belum memverifikasi aplikasi ini”, pilih **Lanjutan** → **Buka (nama aplikasi)** → **centang izin Google Drive lalu klik Lanjutkan**. Anda juga dapat menambahkan akun Google tambahan melalui **“+ Tambah akun Google…”** di layar yang sama dan tetap login di beberapa akun sekaligus.
3. **Siapkan brankas**
   - **Buat baru**: Klik **“Buat brankas baru”** di kanan atas dan selesaikan 3 langkah: (1) Nama → (2) Lokasi (default `/My Drive/CryptDrive`) → (3) Kata sandi (minimal 8 karakter). Pastikan mencatat **kunci pemulihan** yang muncul tepat setelah pembuatan.
   - **Impor brankas yang sudah ada di Google Drive**: Klik **“Impor brankas yang ada”** → **“Cari brankas di Google Drive”** untuk menemukan brankas Cryptomator yang sudah ada.
   - **Pindahkan brankas Cryptomator lokal**: Gunakan **“Migrasi brankas di PC ini ke Google Drive”** untuk mengunggahnya dalam bentuk terenkripsi (brankas lokal asli tidak dihapus).
   - *Tips*: Kami menyarankan **membuat satu brankas saja lalu mengelompokkan folder di dalamnya seperti drive D:** agar cukup mengelola satu kata sandi.
4. **Buka kunci dan mulai**
   Klik **“Buka kunci”** pada kartu brankas, masukkan kata sandi, lalu klik **“Buka di CryptDrive”**.

---

## Tampilan Aplikasi

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/explorer-dark.webp">
        <img src="../assets/screenshots/id/explorer.webp" alt="Penjelajah Khusus">
      </picture>
      <br><strong>Penjelajah Khusus</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/vaults-dark.webp">
        <img src="../assets/screenshots/id/vaults.webp" alt="Daftar Brankas & Buka Kunci Otomatis">
      </picture>
      <br><strong>Daftar Brankas & Buka Kunci Otomatis</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/transfer-dark.webp">
        <img src="../assets/screenshots/id/transfer.webp" alt="Grafik Kecepatan & Progres Transfer">
      </picture>
      <br><strong>Grafik Kecepatan & Progres Transfer</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/activity-dark.webp">
        <img src="../assets/screenshots/id/activity.webp" alt="Aktivitas Terbaru & Kapasitas di Area Notifikasi">
      </picture>
      <br><strong>Aktivitas Terbaru & Kapasitas di Area Notifikasi</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/vault-dark.webp">
        <img src="../assets/screenshots/id/vault.webp" alt="Pengaturan Brankas & Kunci Pemulihan">
      </picture>
      <br><strong>Pengaturan Brankas & Kunci Pemulihan</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/id/general-dark.webp">
        <img src="../assets/screenshots/id/general.webp" alt="Tema Tampilan & 12 Bahasa">
      </picture>
      <br><strong>Tema Tampilan & 12 Bahasa</strong>
    </td>
  </tr>
</table>

### Jendela Pengaturan (Navigasi Kiri)

- **Brankas**
  Kartu brankas terdaftar dikelompokkan per akun Google yang dapat dilipat sesuai urutan pendaftaran. Saat login ke beberapa akun Google sekaligus, Anda bisa membuka kunci dan memakai brankas lintas akun secara paralel tanpa berpindah akun. Di bagian atas tersedia **“Kunci semua brankas”**, **“Impor brankas yang ada”**, dan **“Buat brankas baru”**. Tiap kartu memuat status, lokasi folder lokal, tombol aksi (**“Buka kunci”** / **“Kunci”**, **“Buka di CryptDrive”**, **“Buka di File Explorer”**, **“Pengaturan”**), dan sakelar **“Buka kunci otomatis di PC ini”**.
- **Akun**
  Mendukung login serentak ke beberapa akun Google serta menampilkan alamat email, ruang kosong, dan jumlah brankas tiap akun. Tambah akun lewat **“+ Tambah akun Google…”** (dengan modal panduan OAuth 12 bahasa × 3 langkah), gunakan menu **“⋯”** di kanan atas kartu untuk **“Logout…”** (mengunci terlebih dahulu brankas yang terbuka milik akun tersebut) atau **“Hapus akun…”** (menghapus daftar brankas, kunci buka otomatis, indeks pencarian, dan folder lokal akun tersebut sambil membiarkan data terenkripsi di Google Drive tetap utuh), login ulang, atau ganti kunci JSON Google API bersama.
- **Umum**
  Menyediakan **“Tampilan (Tema)”** (Terang / Gelap / Otomatis, pergantian instan), bahasa tampilan (12 bahasa: 日本語, English, 简体中文, 繁體中文, 한국어, Español, Português (Brasil), Français, Deutsch, Bahasa Indonesia, ไทย, Tiếng Việt), mulai otomatis saat masuk Windows, tindakan klik ikon area notifikasi, sakelar dialog konfirmasi hapus di CryptDrive Explorer, serta pintasan ke Windows Credential Manager.
- **Pembaruan**
  Memeriksa versi saat ini dan status pembaruan (versi Microsoft Store otomatis diperbarui lewat Store).
- **Tentang**
  Lihat versi, info kompatibilitas, panduan penyiapan, lisensi CryptDrive, dan pemberitahuan pihak ketiga langsung di aplikasi.

### Ikon Area Notifikasi & Panel “Aktivitas terbaru”

- **Perilaku default**: Klik kiri atau kanan membuka panel vertikal bergaya OneDrive Windows 11 di area notifikasi; klik ganda kiri membuka CryptDrive Explorer (dapat diubah di **“Umum”**).
- **Aktivitas terbaru**: Menampilkan transfer berjalan dan riwayat terbaru (unggah, unduh, simpan ke PC, pindah, salin, ubah nama, hapus, gagal) dari yang paling baru. Riwayat hanya disimpan di memori dan terhapus saat brankas dikunci. Bagian bawah menampilkan sisa ruang tiap akun Google yang terhubung.

---

## Penggunaan Sehari-hari

### CryptDrive Explorer

Kelola brankas dengan nuansa Windows 11 File Explorer (tab, bilah alamat, Panel navigasi, 7 mode tampilan, `F2` ubah nama, `Delete` hapus, pilih kotak seret [aditif saat kotak centang item aktif], `Ctrl+N` jendela baru, `Ctrl+F` cari, `Ctrl+L` melihat jalur lokal asli, serta kontras Terang/Gelap Windows 11 Fluent 2).

- **Unggah**: Seret & lepas, **“Tambah file…”**, **“Tambah folder…”**, atau `Ctrl+V` dari Windows File Explorer. Mengenkripsi dan mengalirkan langsung tanpa membuat salinan sementara di penyimpanan lokal. Jendela transfer dengan grafik kecepatan dan bilah progres halus 60fps mendukung jeda, lanjutkan, dan batalkan, serta tetap berjalan meski jendela penjelajah ditutup. Selama transfer, API bawaan Windows mencegah tidur otomatis, memeriksa ruang kosong lokal dan Google Drive sebelumnya, serta memperingatkan sebelum matikan/mulai ulang PC.
- **Pindah & salin di dalam brankas**: Seret, `Ctrl+X` → `Ctrl+V`, atau `Ctrl+C` → `Ctrl+V`. Selesai di cloud tanpa unduh atau unggah ulang. Item yang disalin juga dapat ditempelkan ke Windows File Explorer.
- **Buka file**: Buka video, audio, dan dokumen dengan aplikasi default Anda (file khusus online diunduh dengan progres dan hasil suntingan disinkronkan kembali ke brankas).
- **Simpan ke PC…**: Mendekripsi dan mengekspor file atau folder pilihan ke folder mana pun di PC (mengecek ruang kosong tujuan terlebih dahulu dan tidak menimpa nama ganda, memakai `Nama (2)`).
- **Penghapusan & sinkronisasi antarperangkat**: Penghapusan berjalan non-optimistis setelah konfirmasi, memindahkan file (termasuk isi folder dengan progres per file) ke Sampah Google Drive (dapat dipulihkan dalam 30 hari, tampil dengan nama terenkripsi `.c9r`). Perubahan dari perangkat lain dicek setiap menit dan suntingan bersamaan mempertahankan kedua versi tanpa menimpa. File sementara seperti `desktop.ini`, `Thumbs.db`, `.DS_Store`, file kunci Office (`~$*`, dll.), `*.tmp`, `*.crdownload`, dan `*.part` dikecualikan otomatis.

### Windows File Explorer Bawaan (Rekomendasi Pembagian: Mode Standar vs. Drive USB Virtual)

Brankas yang terbuka dapat digunakan langsung dari Windows File Explorer dan langsung disembunyikan saat dikunci. Karena mode pemasangan **bisa dipilih terpisah untuk tiap brankas**, kami menyarankan pembagian berikut sesuai kebutuhan:

- **Mode Standar (Integrasi Explorer · Bawaan) = “Pemakaian Harian & File yang Diedit”**: Paling pas untuk dokumen sehari-hari (Word / Excel / PowerPoint), catatan, anotasi PDF, file proyek aktif, akses offline saat bepergian, serta PC yang tidak ingin dipasangi driver tambahan (Dokan). Hanya file yang dibuka yang disimpan ke cache lokal sehingga buka-ulang dan simpan secepat SSD lokal, dan menimpa file besar di atas 16 MiB bebas batasan (klik kanan **“Selalu simpan di perangkat ini”** atau **“Kosongkan ruang”** kapan saja untuk beralih status).
- **Mode Drive USB Virtual (`D:`–`Z:`, dengan Dokan terpasang terpisah) = “Video, E-book Hasil Pindai & Brankas Cadangan”**: Paling pas untuk koleksi video (film dan rekaman dengan lompat/seek mulus), e-book & komik hasil pindai/digitalisasi (membuka PDF / ZIP / CBZ berukuran besar langsung di aplikasi pembaca), arsip gambar AI generatif & foto, serta cadangan dingin yang jarang diubah. Karena hanya potongan 32 KiB yang diperlukan yang didekripsi langsung di RAM, membuka puluhan GB pun tetap memakai **0 byte ruang file SSD lokal**, tanpa perlu “Kosongkan ruang” dan tanpa sisa cache terdekripsi setelah dikunci.
- **Kombinasi Dua Brankas & Tips Unggah Massal**: Buka dua brankas terpisah secara bersamaan — misalnya **“Harian & Dokumen” di Mode Standar** dan **“Video, E-book Pindai & Cadangan” di Mode USB Virtual (`Z:`)** — untuk mendapatkan keunggulan keduanya (memindahkan file antar brankas berbeda memerlukan dekripsi lalu enkripsi ulang karena kunci utama tiap brankas terpisah, jadi kelompokkan file terkait ke folder dalam satu brankas). Selain itu, **saat mengunggah ratusan file sekaligus, seret & lepas (atau tempel) langsung ke “CryptDrive Explorer” di atas ketimbang menyalin lewat `Z:` atau folder terintegrasi**: folder tujuan yang sudah ada diperiksa secara paralel (hingga 6 sekaligus) tanpa penulisan ganda di SSD dan bebas gangguan pembacaan ikon Windows Explorer maupun pemindaian ulang Windows Defender, sehingga transfer paling cepat dan stabil.

---

## Pembukaan Kunci & Keamanan

- **Pengelolaan & kekuatan kata sandi**: Kata sandi tidak pernah disimpan di mana pun dan tidak pernah meninggalkan PC Anda. Salinan lokal `masterkey.cryptomator` dilindungi Windows DPAPI untuk verifikasi cepat. Brankas baru mewajibkan minimal 8 karakter; demi melindungi dari serangan brute-force offline, kami sangat menyarankan **frasa sandi panjang dari beberapa kata atau string acak dari pengelola kata sandi**.
- **Buka kunci otomatis di PC ini (aktif secara default saat membuat/membuka/mengimpor)**: Menyimpan kunci buka (bukan kata sandi) ke Windows Credential Manager (dilindungi DPAPI) sebagai `CryptDrive: <Nama Brankas>` (karena kotak centang **“Buka kunci otomatis di PC ini lain kali”** tercentang secara default di dialog pembuatan, pembukaan kunci, dan impor, hapus centangnya atau matikan sakelar di kartu brankas pada PC portabel atau bersama; mengaktifkannya kembali dari mati ke nyala di kartu brankas selalu meminta konfirmasi kata sandi).
- **Kunci**: Langsung terkunci dengan 1 klik selama tidak ada transfer berjalan dan tidak ada aplikasi lain yang membuka file (termasuk handel baca seperti pemutaran video). Menghapus byte kunci di memori dengan nol serta menyembunyikan entri Panel navigasi dan placeholder khusus cloud (folder lokal hanya dibersihkan jika tidak ada file lokal tersisa). Kunci buka otomatis tetap tersimpan di Credential Manager saat dikunci (untuk menghapusnya, matikan **“Buka kunci otomatis di PC ini”** pada kartu atau hapus brankas/akun). File yang pernah dibuka atau disematkan tetap dalam bentuk terdekripsi di `%USERPROFILE%\CryptDrive` setelah dikunci — kosongkan dengan klik kanan **“Kosongkan ruang”** atau kunci Windows dengan `Win+L` saat beranjak pergi.
- **Model ancaman, batasan & jaminan keamanan 4 lapis yang dapat diverifikasi (detail di [SECURITY.md](../../SECURITY.md))**: Karena `masterkey.cryptomator` tersimpan di Google Drive, kerahasiaan bergantung pada kekuatan kata sandi (enkripsi berbasis kunci perangkat keras atau passkey tidak didukung). Tanggal ubah, ukuran file, jumlah item, dan nama folder brankas tidak dienkripsi, dan penghapusan, pengembalian versi, atau penukaran teks sandi oleh penyerang yang memiliki akses tulis Google Drive tidak dapat terdeteksi. Cakupan OAuth adalah akses penuh Drive (`drive`). Meskipun belum dilakukan audit kode atau kriptografi manual berbayar oleh pihak ketiga, transparansi dan keamanan dijamin melalui 4 lapisan yang dapat diverifikasi: ① **Tinjauan resmi Microsoft Store & distribusi khusus MSIX bertanda tangan Microsoft** (tanpa `.exe` terpisah di luar Store), ② **Kode sumber penuh di GitHub & pelaporan kerentanan privat melalui [SECURITY.md](../../SECURITY.md)**, ③ **GitHub Secret Scanning (Push Protection) & pemantauan kerentanan berkelanjutan Dependabot**, serta ④ **Nol server pengembang** (komunikasi HTTPS langsung PC ⇄ API resmi Google dan verifikasi otomatis vektor uji RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8).
- **Kunci pemulihan (`XXXX-XXXX-…`)**: Memungkinkan membuka kunci dan menyetel ulang kata sandi jika lupa. Lihat kapan saja lewat **“Pengaturan”** → **“Tampilkan kunci pemulihan…”** (perlu konfirmasi kata sandi); penyalinan tidak masuk ke riwayat atau sinkronisasi cloud papan klip Windows.
- **Ubah kata sandi & `.bkup`**: Hanya menulis ulang file kunci sehingga selesai seketika. Mengikuti spesifikasi Cryptomator, cadangan file kunci sebelumnya (`masterkey.cryptomator.XXXXXXXX.bkup`) dipertahankan. Jika mencurigai kebocoran kata sandi, buat brankas baru dan pindahkan data alih-alih sekadar mengganti kata sandi.
- **Hapus brankas (konfirmasi 2 tahap)**: **“Hapus dari daftar…”** menghapus entri daftar, kunci buka otomatis, tampilan File Explorer, serta folder brankas lokal (termasuk salinan offline) di PC ini tanpa menyentuh brankas di Google Drive. **“Hapus brankas…”** (tombol merah) meminta konfirmasi kata sandi dan mengetik manual `delete my data` untuk memindahkannya ke Sampah Google Drive sekaligus membersihkan file lokal.

---

## Migrasi & Penggunaan Bersama Cryptomator

CryptDrive membaca dan menulis Vault Format 8 (`SIV_GCM`) secara langsung tanpa konversi, sehingga **bukan migrasi satu arah**. Anda dapat memakai brankas yang sama dengan CryptDrive di Windows dan Cryptomator di macOS, Linux, serta ponsel.

| Item | Spesifikasi Kompatibel Cryptomator |
| --- | --- |
| Nama file | Enkripsi AES-SIV (`.c9r`); nama > 220 karakter dipecah ke folder `.c9s` |
| Isi file | AES-256-GCM (blok 32 KiB) |
| Struktur folder | `dir.c9r` beserta cadangan `dirid.c9r` |
| File kunci utama | `masterkey.cryptomator` (scrypt + RFC 3394 AES Key Wrap); ganti kata sandi di salah satu aplikasi tetap saling kompatibel |
| Cadangan file kunci | `masterkey.cryptomator.XXXXXXXX.bkup` (4 byte awal SHA-256); cadangan lama tetap dijaga |
| Kunci pemulihan | **Format tampilan berbeda** (Cryptomator memakai 44 kata bahasa Inggris; CryptDrive memakai alfanumerik `XXXX-XXXX-…`). Kunci dasarnya sama, sehingga kunci 44 kata tetap berlaku di Cryptomator |

Primitif kriptografi (scrypt, AES-SIV, RFC 3394, dll.) diverifikasi terhadap vektor uji RFC publik lewat pengujian otomatis. Lihat [docs/architecture.md](../architecture.md).

---

## Batasan Google Drive

Spesifikasi per November 2026. Periksa [Batasan Google Drive API](https://developers.google.com/workspace/drive/api/guides/limits) untuk angka terbaru.

| Batasan | Nilai | Dampak di CryptDrive |
| --- | --- | --- |
| Kuota unggah | Hingga 750 GB per hari per akun | Migrasi besar dibagi beberapa hari (dapat dilanjutkan setelah ~24 jam) |
| Kapasitas penyimpanan | Kuota akun Google (berbagi dengan Gmail & Foto) | Ruang kosong ditampilkan di **“Akun”** dan panel area notifikasi |
| Ukuran maksimum file | Hingga 5 TB per file | Praktis tanpa batas |
| Batas pengguna aplikasi tak terverifikasi | Maksimal 100 pengguna total | Cukup untuk pribadi, keluarga, atau kelompok kecil |
| Masa berlaku login | 7 hari bila status publikasi “Pengujian” | Ubah ke **“Dalam produksi”** sesuai panduan agar tak perlu login ulang |
| Biaya API | Gratis untuk pemakaian normal | Tanpa tagihan selama tidak menautkan akun penagihan |

---

## Privasi, Pencopotan & Pemecahan Masalah

### Privasi

Dalam integrasi Google Drive saat ini, CryptDrive tidak memiliki server pengembang; data brankas dikirim langsung melalui HTTPS antara PC Anda dan Google Drive API (secara terpisah, permintaan baca-saja `GET`/`HEAD` tanpa data pengguna dikirim ke GitHub Pages untuk halaman selesai login, cek akses panduan, teks prompt `ai-prompts.json`, serta file Brankas Demo sebelum pembelian. Pada versi Microsoft Store, pembelian dan verifikasi lisensi hanya memakai Microsoft Store dan API bawaan Windows `Windows.Services.Store`, tanpa server pengembang). Token OAuth dan salinan kunci dilindungi Windows DPAPI, indeks pencarian lokal dienkripsi AES-256-GCM, serta tidak ada telemetri atau analitik apa pun yang dikirim. *(Catatan: Jika pembaruan mendatang menambahkan integrasi seperti OneDrive, mekanisme autentikasi atau komunikasi dapat berubah dan akan diumumkan di catatan rilis dan Kebijakan Privasi.)* Lihat [Kebijakan Privasi](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=id) ([docs/privacy.html](../privacy.html)).

### Pencopotan

Copot pemasangan lewat **Pengaturan → Aplikasi → Aplikasi terinstal** di Windows. Brankas terenkripsi Anda di Google Drive tetap aman.

Pada versi Microsoft Store, **kunci buka otomatis di Credential Manager** dan **file terdekripsi di `%USERPROFILE%\CryptDrive`** tetap ada setelah pencopotan. Jika tidak diperlukan lagi, nonaktifkan **“Buka kunci otomatis di PC ini”** pada setiap kartu sebelum mencopot (atau gunakan **“⋯” → “Hapus akun…”** di halaman **“Akun”** untuk menghapus kunci dan folder lokal akun tersebut sekaligus), atau hapus manual entri `CryptDrive:` di Windows Credential Manager dan `%USERPROFILE%\CryptDrive`.

### Pemecahan Masalah

| Gejala | Penyebab Umum & Solusi |
| --- | --- |
| `redirect_uri_mismatch` | Jenis klien OAuth bukan **“Aplikasi desktop”** |
| `access_denied` / aplikasi diblokir | Status publikasi masih “Pengujian” — klik **“Publikasikan aplikasi”** di Audiens |
| Login kedaluwarsa setelah ~7 hari | Status publikasi masih “Pengujian” |
| Akses Google Drive tidak diizinkan | Kotak centang izin Google Drive tidak dicentang di layar persetujuan |
| Batas unggah harian tercapai | Batas 750 GB/hari Google Drive — coba lagi setelah ~24 jam |
| Pesan “Folder/File sedang digunakan” saat menimpa di Drive USB Virtual | Menimpa ke folder yang terbuka di File Explorer (terutama berisi penginstal besar `.exe` / `.msi`) dapat berbenturan sementara dengan pemindaian Windows Defender atau pembacaan ikon. Tunggu beberapa detik (hingga beberapa puluh detik untuk file besar) lalu klik **Coba lagi**, atau tutup folder tujuan sebelum menyalin |

Pada versi Microsoft Store, log operasi harian ditulis di `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`.

---

## Riwayat Versi

*Dirilis setelah fase prototipe dan perombakan total v0.7–v0.18 (2026/10–11) yang menghapus semua ketergantungan alat eksternal menjadi mesin enkripsi C# murni dan integrasi asli Windows 11.*

- **v1.1.7** (2026/12/21): Penyatuan dan perampingan pengelolaan status internal pada mode Standar dan mode Drive USB Virtual untuk meningkatkan akurasi deteksi perubahan saat sinkronisasi paralel; peningkatan perlindungan pengecualian symlink/junction eksternal di mode Standar, penghapusan prioritas file tampilan sementara dan respons penutupan saat keluar dari aplikasi maupun saat Windows dimatikan, serta penghapusan memori kunci saat bridge berhenti.
- **v1.1.6** (2026/12/20): Penguatan penghapusan memori (pengisian nol) saat penulisan streaming file besar di Drive USB Virtual dan pemrosesan nama file terenkripsi; peningkatan pemulihan kegagalan sebagian saat membuka daftar folder di mode Standar, verifikasi header kriptografi saat menyinkronkan file kosong, serta perlindungan penghapusan untuk nama file panjang (.c9s) dan folder bernama khusus.
- **v1.1.5** (2026/12/20): Penambahan kirim ulang otomatis dan penyimpanan salinan konflik saat terjadi putus koneksi sementara atau konflik ketika menyimpan di Drive USB Virtual, pemasangan baca-saja terlindungi untuk folder bersama tanpa izin tulis, serta perlindungan file yang dipindahkan saat penghapusan folder; peningkatan stabilitas baca-awal pemutaran video, kecepatan pembaruan perubahan pada brankas dengan banyak folder, dan pembatasan percobaan ulang saat galat.
- **v1.1.4** (2026/12/19): Pemeriksaan pembaruan Microsoft Store dalam aplikasi dan “Perbarui & mulai ulang” yang aman (melindungi transfer aktif serta file yang terbuka, mendeteksi pembaruan Store eksternal, dan memulai ulang otomatis); catatan pencopotan di Kebijakan Privasi diperluas.
- **v1.1.3** (2026/12/19): Peningkatan kompatibilitas nama file NFD Cryptomator macOS / iOS, penanganan stempel waktu sebelum 1601, dan pemulihan otomatis file status lokal yang rusak.
- **v1.1.2** (2026/12/19): Penyelarasan pintasan Menu Mulai 1:1: “CryptDrive” selalu membuka Pengaturan dan “CryptDrive Explorer” membuka explorer bawaan.
- **v1.1.1** (2026/12/19): Peningkatan pemulihan lisensi Microsoft Store online segera setelah pemasangan di PC lain dan saat memilih “Pulihkan pembelian”.
- **v1.1.0** (2026/12/18): Mode Drive USB Virtual (Dokan, D:–Z:) dengan pemakaian SSD lokal 0 byte; tombol hapus pencarian (×), deteksi otomatis brankas terhapus/sampah di cloud, fokus kembali ke depan setelah login Google, dan tata letak Pengaturan 16:9.
- **v1.0.3** (2026/12/14): Rilis perdana Microsoft Store (12 bahasa, Brankas Demo baca-saja tanpa pengaturan, verifikasi kunci OAuth pra-pembelian, dan prompt pengaturan AI gratis).

---

## Pengembang & Lisensi

### Build dari Kode Sumber (Memerlukan .NET 10 SDK)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Paket MSIX Microsoft Store dan aset gambar Store
```

Untuk penyiapan dibantu agen AI, lihat [AGENTS.md](../../AGENTS.md).

### Lisensi

Kode sumber terbuka untuk umum. Siapa pun dapat melihat dan mengauditnya, serta **bebas melakukan build CryptDrive dari kode sumber untuk dipakai sendiri, baik keperluan pribadi maupun bisnis** ([LICENSE.txt](../../LICENSE.txt)). Versi Microsoft Store juga diizinkan untuk penggunaan pribadi dan perusahaan.

Namun, mendistribusikan, memublikasikan, membagikan, atau menjual file eksekusi hasil build, penginstal, paket, atau versi modifikasi kepada pihak ketiga adalah dilarang. Build mandiri tidak mendapat pembaruan otomatis; untuk pemakaian langsung dengan pembaruan otomatis, silakan unduh melalui Microsoft Store.

CryptDrive disediakan **“SEBAGAIMANA ADANYA” (AS IS)** tanpa jaminan apa pun; namun, ketentuan ini tidak berlaku atas kerugian yang disebabkan oleh kesengajaan atau kelalaian berat pemegang hak cipta, atau apabila penafian maupun pembatasan tanggung jawab tidak diperbolehkan oleh Undang-Undang Kontrak Konsumen Jepang atau peraturan perundang-undangan perlindungan konsumen wajib lainnya. Apabila pemegang hak cipta bertanggung jawab atas kelalaian ringan berdasarkan Undang-Undang Kontrak Konsumen Jepang atau hukum lain yang berlaku, tanggung jawab ganti rugi dibatasi paling banyak sebesar jumlah yang benar-benar Anda bayarkan untuk lisensi perangkat lunak ini. Anda bertanggung jawab penuh untuk selalu menyimpan cadangan terpisah bagi file penting di media lain (lihat [LICENSE.txt](../../LICENSE.txt) dan [Kebijakan Privasi](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=id)).

Komponen pihak ketiga yang digunakan di dalam aplikasi (.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions) tunduk pada MIT License masing-masing ([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt); biner runtime native Windows pada paket mandiri tunduk pada lisensi redistribusi Microsoft .NET Library / Windows SDK; `Dokan` Library v2 opsional [`dokan2.dll` / `dokan2.sys`] untuk mode drive USB virtual tidak disertakan dan dipasang terpisah oleh pengguna yang ingin memakainya). Mesin enkripsi, klien Google Drive API v3, dan CryptDrive Explorer (`src/CryptDrive/Explorer`) diimplementasikan dalam C# berdasarkan spesifikasi publik, tema WPF Fluent .NET 10 (MIT), dan API publik Windows (lihat [docs/architecture.md](../architecture.md)).
