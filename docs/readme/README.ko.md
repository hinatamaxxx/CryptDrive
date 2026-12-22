# CryptDrive

[日本語](../../README.md) | [English](./README.en.md) | [简体中文](./README.zh-Hans.md) | [繁體中文](./README.zh-Hant.md) | **한국어** | [Español](./README.es.md) | [Português (Brasil)](./README.pt-BR.md) | [Français](./README.fr.md) | [Deutsch](./README.de.md) | [Bahasa Indonesia](./README.id.md) | [ไทย](./README.th.md) | [Tiếng Việt](./README.vi.md)

**CryptDrive**는 **파일을 암호화해 로컬 스토리지 용량 소비 없이 Google 드라이브로 직접 업로드**할 수 있는 Windows 11 앱입니다(**Cryptomator 1.7 이상 Vault Format 8 / `SIV_GCM` 호환**). 외형과 기능을 Windows 파일 탐색기에 맞춰 만든 **‘전용 탐색기’**로 드래그 앤 드롭하거나 복사·이동하면 로컬 용량 소비 없이 바로 업로드되며, **로컬에도 파일을 보관하고 싶을 때는 통합된 ‘Windows 파일 탐색기’**를 사용해 온라인(클라우드 전용 ☁) / 오프라인(PC에 저장됨 ✓) 상태를 확인하면서 평소처럼 다룰 수 있습니다.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/hero-vault-ko-dark.gif">
    <img src="../assets/gifs/hero-vault-ko.gif" alt="CryptDrive 동작 미리보기: 전용 탐색기, 드래그 앤 드롭 직접 암호화 업로드, Windows 파일 탐색기 통합 및 원클릭 잠금" width="880">
  </picture>
</p>

보관함 안의 파일 이름과 내용 모두 사용자의 PC 내에서 AES-256으로 암호화한 뒤 전송합니다(비밀번호로 보호된 키 파일 `masterkey.cryptomator`와 수정 날짜, 파일 크기, 항목 수, 보관함 폴더 이름 자체는 암호화되지 않은 상태로 Google 드라이브에 저장됩니다).

- **Windows 파일 탐색기에 맞춘 외형과 기능으로 이질감 제로인 ‘전용 탐색기’**: 탭, 주소 표시줄, 탐색 창, 7가지 보기 전환, 범위 선택, `F2` 이름 바꾸기, `Ctrl+F` 빠른 검색(로컬 암호화 검색 색인), 라이트/다크 테마까지 Windows 파일 탐색기와 같은 감각으로 망설임 없이 조작할 수 있습니다.
- **전용 탐색기로 이동·복사 또는 드래그 앤 드롭만으로 직접 암호화 업로드(로컬 용량 소비 없음)**: Windows 파일 탐색기에서 전용 탐색기로 드래그 앤 드롭하거나 복사·붙여넣기(이동 `Ctrl+X`→`Ctrl+V` / 복사 `Ctrl+C`→`Ctrl+V`)하기만 하면 메모리에서 파일 이름과 내용을 모두 암호화하며 Google 드라이브로 직접 업로드합니다. Google 측에서도 내용을 볼 수 없어(자동 스캔 오탐·계정 정지 예방) 외장 HDD/SSD의 대용량 전송 시에도 PC 저장 공간을 소비하지 않습니다(동작 로그, 동기화 기록, 검색 색인 등 소량의 관리 데이터는 로컬에 저장됩니다). 보관함 내 이동과 복사도 클라우드에서 완료됩니다(다운로드 `0`바이트).
- **로컬에도 보관하고 싶을 때는 ‘Windows 파일 탐색기’만 사용하면 끝(온라인 / 오프라인 상태(☁/✓) 확인 & 원클릭 숨기기)**: 보관함별로 Windows 파일 탐색기에 통합되므로 PC에도 파일을 유지하며 사용하고 싶을 때는 평소 쓰던 Windows 파일 탐색기를 쓰면 됩니다. 기존 ‘Cryptomator + 데스크톱용 Google 드라이브’ 조합에서는 불가능했던 온라인(클라우드 전용 ☁) / 오프라인(PC에 저장됨 ✓) 상태 확인과 우클릭 **‘공간 확보’**를 그대로 쓸 수 있고, 평소에는 자동 잠금 해제·자리 비움이나 화면 공유 시에는 원클릭으로 즉시 잠그고 숨길 수 있습니다(알림 영역의 **‘최근 활동’**에도 복호화된 실제 파일 이름이 표시됩니다).
- **보관함별 듀얼 마운트 아키텍처(로컬 SSD 0바이트 가상 USB 드라이브 `D:`/`Z:` + 드라이버 없는 표준 모드) 및 Cryptomator 호환**: 기본 **표준 모드**는 Windows 11 기본 Cloud Files API(`cldapi.dll`)에 직결되어 추가 드라이버·데스크톱용 Google 드라이브·관리자 권한이 필요 없습니다. 오픈소스 **`Dokan` Library v2**를 별도 설치하면 **가상 USB 드라이브 모드(`D:`–`Z:`)**를 선택해 탐색기 ‘내 PC’ 밖에 **로컬 SSD 파일 소비 0바이트**로 마운트할 수 있습니다(RAM 32 KiB 실시간 복호화로 동영상 시크 재생, 16 MiB 이하 직접 편집, 16 MiB 초과 신규 복사본 스트리밍 업로드 지원; 16 MiB 초과 부분 덮어쓰기는 먼저 PC에 저장 후 복사). **12개 언어** 지원, Microsoft Store 정식 배포, **Cryptomator 1.7+(Vault Format 8 / `SIV_GCM`)** 양방향 호환(구형 `SIV_CTRMAC` 미지원).

지원 OS: **Windows 11(64비트)** | 지원 클라우드: **Google 드라이브**.

> **제품 식별(비제휴 명시)**: CryptDrive는 개인 개발자 `hinatamaxxx`가 제작한 독립 Windows 앱입니다. 독일 abylonsoft사의 ‘abylon CRYPTDRIVE’, Google LLC(Google 드라이브), Skymatic GmbH(Cryptomator)와는 일절 관련이 없습니다.

---

## 다운로드(Microsoft Store)

공식 배포처는 **Microsoft Store**(본체 무료 다운로드 + 앱 내 일회성 구매 추가 기능)입니다: https://apps.microsoft.com/detail/9PDQ866BBNL0

- **본체 무료 다운로드 + 일회성 구매(구독 없음)**: 무료로 다운로드한 뒤 최초 설정 마법사에서 **‘설정 없이 데모 보관함 체험하기’**를 누르면 OAuth 연결 키 설정이나 Google 로그인 없이 온라인 읽기 전용 데모 보관함을 바로 열어 체험할 수 있습니다. 본인 보관함을 사용하려면 구매 전에 OAuth 연결 키 간단 확인을 진행한 뒤, 앱 내 영구 추가 기능(1회 결제·월 구독 없음)을 구매하면 실제 Google 로그인과 Google 드라이브 읽기/쓰기 확인 후 본인 Google 드라이브(무료 용량 또는 `Google AI Plus / Pro / Ultra` 등 대용량 요금제)를 그대로 사용해 보관함 수·파일 수·용량 제한 없이 모든 기능을 이용할 수 있습니다.
- **관리자 권한 불필요·자동 업데이트**: Microsoft Store 버전은 관리자 권한 없이 설치되며 업데이트도 자동 배포됩니다. 개인 및 법인·업무 용도로 모두 사용할 수 있습니다.
- **본인 보관함 사용 시 최초 1회만 Google 드라이브 API 설정 필요**: 데모 보관함 체험에는 설정이 필요 없습니다. 본인 보관함을 사용할 때만 최초 1회 본인 Google Cloud에서 데스크톱 앱용 OAuth 연결 키(JSON, 무료, 약 5~10분)를 생성합니다. [Google API 설정 가이드](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=ko)([Markdown 일본어판](../google-api-setup-guide.md))를 따라 하거나 Chrome 확장 프로그램 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd)에 프롬프트를 복사·붙여넣기하면 간편하게 설정할 수 있습니다.

---

## 동작 미리보기(GIF)

### 1. 파일을 암호화해 로컬 스토리지 소비 없이 Google 드라이브로 직접 업로드

로컬 스토리지에 임시 복사본을 만들지 않고 메모리에서 암호화하며 Google 드라이브로 직접 스트리밍 업로드합니다. 외장 SSD/HDD의 대용량 파일 전송 시에도 C 드라이브 여유 공간을 압박하지 않습니다(동작 로그·동기화 기록·검색 색인 등 관리 데이터는 로컬에 저장됩니다).

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/drag-drop-direct-ko-dark.gif">
    <img src="../assets/gifs/drag-drop-direct-ko.gif" alt="전용 탐색기로 드래그 앤 드롭하여 로컬 임시 복사본 없이 직접 암호화 업로드하는 모습" width="840">
  </picture>
</p>

### 2. Windows 파일 탐색기 통합 및 자리 비움·화면 공유 시 원클릭 잠금·숨기기

평소에는 자동 잠금 해제로 외장 드라이브처럼 다루고, 자리를 비우거나 화면 공유를 할 때만 원클릭으로 잠가 파일 탐색기에서 즉시 숨길 수 있습니다.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/lock-and-tray-ko-dark.gif">
    <img src="../assets/gifs/lock-and-tray-ko.gif" alt="Windows 파일 탐색기 통합 및 원클릭 잠금·숨기기 데모" width="840">
  </picture>
</p>

### 3. 파일 이름(`.c9r`)과 내용 모두 PC 내에서 AES-256 자동 암호화

업로드 전 PC 내에서 파일 이름(AES-SIV)과 파일 내용(32 KiB 청크 단위 AES-256-GCM)을 자동 암호화합니다. Cryptomator Vault Format 8 호환으로 스마트폰에서도 같은 보관함을 열 수 있습니다.

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="../assets/gifs/cipher-transform-ko-dark.gif">
    <img src="../assets/gifs/cipher-transform-ko.gif" alt="PC 내에서 파일 이름과 내용이 .c9r 암호문으로 변환되어 Google 드라이브에 저장되는 구조" width="840">
  </picture>
</p>

### 4. 라이트/다크 테마 즉시 전환(12개 언어 네이티브 지원)

앱 설정의 **‘일반 → 모양(테마)’**에서 열려 있는 모든 창과 알림 영역 패널의 라이트/다크 테마를 원클릭으로 즉시 전환할 수 있습니다.

<p align="center">
  <img src="../assets/gifs/theme-dark-light-ko.gif" alt="앱 설정에서 라이트 모드와 다크 모드를 원클릭으로 전환하는 모습" width="840">
</p>

---

## 공식 웹사이트 및 문서

- **공식 웹사이트(제품 개요·비교·FAQ)**: https://hinatamaxxx.github.io/CryptDrive/?lang=ko
- **Google Drive API 설정 가이드(약 5~10분·도해 포함)**: [웹 버전](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=ko) / [Markdown(일본어)](../google-api-setup-guide.md)
- **활용 가이드·실전 칼럼 목록(총 8편)**: [활용 가이드 홈](https://hinatamaxxx.github.io/CryptDrive/guides/?lang=ko)
  - [Windows 11에서 암호화된 Google 드라이브를 로컬 SSD 0바이트 가상 USB 드라이브(D:/Z:)로 마운트하는 방법](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-virtual-usb-drive-zero-ssd.html?lang=ko)
  - [생성형 AI 출력 이미지와 대용량 동영상·이미지로 가득 찬 SSD를 비우는 암호화 보관함 워크플로](https://hinatamaxxx.github.io/CryptDrive/guides/private-vault-for-creators-and-ai.html?lang=ko)
  - [남에게 보이고 싶지 않은 개인 데이터와 프라이빗 취미 파일을 Google 드라이브에 암호화 보관하는 방법 | 로컬 용량을 비우면서 파일명까지 비공개](https://hinatamaxxx.github.io/CryptDrive/guides/private-backup-for-sensitive-files.html?lang=ko)
  - [화면 공유나 자리 비움 시 개인 폴더를 숨기는 방법｜1클릭 잠금으로 감추는 보관함 활용](https://hinatamaxxx.github.io/CryptDrive/guides/hide-private-folders-screen-share-shared-pc.html?lang=ko)
  - [Windows 11에서 Google 드라이브를 암호화하는 방법｜클라이언트 측 암호화 실전 절차](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-encryption-windows.html?lang=ko)
  - [Google 드라이브 폴더에 비밀번호를 걸 수 있나요? 기본 사양과 안전한 해결책](https://hinatamaxxx.github.io/CryptDrive/guides/google-drive-password-folder.html?lang=ko)
  - [WinFsp·동기화 앱 없이 Windows에서 Cryptomator 보관함 사용하는 방법 | Windows 표준 Cloud Files API 직결](https://hinatamaxxx.github.io/CryptDrive/guides/cryptomator-windows-without-winfsp.html?lang=ko)
  - [Windows용 Google 드라이브 암호화 소프트웨어 비교 | CryptDrive·Cryptomator·VeraCrypt·OneDrive Vault](https://hinatamaxxx.github.io/CryptDrive/guides/cloud-encryption-software-comparison.html?lang=ko)
- **지원 및 문제 해결**: https://hinatamaxxx.github.io/CryptDrive/support.html?lang=ko
- **문의 및 요청 양식**: https://hinatamaxxx.github.io/CryptDrive/contact.html?lang=ko
- **개인정보 처리방침**: [개인정보 처리방침(웹)](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=ko) / [docs/privacy.html](../privacy.html)
- **기술 아키텍처 상세**: [docs/architecture.md](../architecture.md)
- **AI 에이전트용 도입 가이드**: [AGENTS.md](../../AGENTS.md)

---

## 시작하기(4단계)

1. **Google 연결 키(JSON) 준비(최초 1회·무료·약 5~10분)**
   본인의 Google Cloud 프로젝트에서 ‘데스크톱 앱’용 연결 키를 발급합니다. [Google API 설정 가이드](https://hinatamaxxx.github.io/CryptDrive/google-api-setup-guide.html?lang=ko)([Markdown](../google-api-setup-guide.md))를 참고하거나, Chrome 확장 프로그램 [Muse](https://chromewebstore.google.com/detail/muse-from-meta/jnakhhjmpmoohbjgfccbccfoifnmbdjd)에 프롬프트를 복사·붙여넣기하면 간편하게 설정할 수 있습니다.
2. **Google 드라이브에 연결하기**
   앱 내 **‘Google 드라이브 연결 가이드 열기…’**(또는 설정 창의 **‘계정’**)에서 마법사를 열고, 다운로드한 JSON을 선택(또는 **‘ID 직접 입력’**으로 클라이언트 ID·시크릿 직접 입력)한 뒤 **‘등록하고 키 확인’** / **‘등록하고 Google에 로그인’**을 누릅니다. 로그인 시 다국어 3단계 안내 모달이 표시되며, 브라우저(CryptDrive 표시 언어와 동기화)에 ‘Google에서 확인하지 않은 앱’이 나타나면 **고급** → **(앱 이름)(으)로 이동** → **Google 드라이브 권한 체크 후 계속**을 누릅니다. 두 번째 이후 Google 계정도 같은 화면의 **‘+ Google 계정 추가…’**로 추가해 동시 로그인할 수 있습니다.
3. **보관함 준비하기**
   - **새로 만들기**: 오른쪽 상단의 **‘새 보관함 만들기’**에서 ① 이름 → ② 저장 위치(기본 `/My Drive/CryptDrive`) → ③ 비밀번호(8자 이상) 3단계로 완료합니다. 생성 직후 표시되는 **복구 키**는 반드시 안전하게 기록해 두세요.
   - **Google 드라이브의 기존 보관함 가져오기**: **‘기존 보관함 가져오기’** → **‘Google 드라이브에서 보관함 찾기’**로 기존 Cryptomator 보관함도 바로 찾을 수 있습니다.
   - **PC의 Cryptomator 보관함 옮기기**: **‘이 PC의 보관함을 Google 드라이브로 옮기기’**로 암호화된 상태 그대로 업로드할 수 있습니다(원본 보관함은 삭제되지 않습니다).
   - *추천*: **보관함을 1개만 만들고 그 안을 D 드라이브처럼 폴더로 정리하는 방식**을 추천합니다. 비밀번호 1개로 간편하게 관리할 수 있습니다.
4. **잠금 해제 후 열기**
   보관함 카드의 **‘잠금 해제’**에서 비밀번호를 입력하고 **‘CryptDrive에서 열기’**를 누르면 바로 사용할 수 있습니다.

---

## 화면 구성

<table>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/explorer-dark.webp">
        <img src="../assets/screenshots/ko/explorer.webp" alt="전용 탐색기">
      </picture>
      <br><strong>전용 탐색기</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/vaults-dark.webp">
        <img src="../assets/screenshots/ko/vaults.webp" alt="보관함 목록과 자동 잠금 해제 설정">
      </picture>
      <br><strong>보관함 목록과 자동 잠금 해제 설정</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/transfer-dark.webp">
        <img src="../assets/screenshots/ko/transfer.webp" alt="전송 속도 그래프와 진행 상황">
      </picture>
      <br><strong>전송 속도 그래프와 진행 상황</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/activity-dark.webp">
        <img src="../assets/screenshots/ko/activity.webp" alt="알림 영역의 최근 활동과 용량 표시">
      </picture>
      <br><strong>알림 영역의 최근 활동과 용량 표시</strong>
    </td>
  </tr>
  <tr>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/vault-dark.webp">
        <img src="../assets/screenshots/ko/vault.webp" alt="보관함 설정과 복구 키 관리">
      </picture>
      <br><strong>보관함 설정과 복구 키 관리</strong>
    </td>
    <td align="center" width="50%">
      <picture>
        <source media="(prefers-color-scheme: dark)" srcset="../assets/screenshots/ko/general-dark.webp">
        <img src="../assets/screenshots/ko/general.webp" alt="테마와 12개 언어 표시 설정">
      </picture>
      <br><strong>테마와 12개 언어 표시 설정</strong>
    </td>
  </tr>
</table>

### 설정 창(왼쪽 탐색)

- **보관함**
  Google 계정별 접기/펼치기 섹션에 등록된 보관함 카드가 등록순으로 표시됩니다. 여러 Google 계정에 동시 로그인한 경우 계정을 전환하지 않고도 서로 다른 계정의 보관함을 동시에 잠금 해제해 사용할 수 있습니다. 상단에 **‘모든 보관함 잠그기’**, **‘기존 보관함 가져오기’**, **‘새 보관함 만들기’**가 배치되어 있으며, 각 카드에 상태, 로컬 폴더 경로, 작업 버튼(**‘잠금 해제’** / **‘잠그기’**, **‘CryptDrive에서 열기’**, **‘파일 탐색기에서 열기’**, **‘설정’**) 및 **‘이 PC에서 자동으로 잠금 해제’** 스위치가 모여 있습니다.
- **계정**
  여러 Google 계정의 동시 로그인을 지원하며, 연결된 각 계정의 이메일, 남은 용량, 등록된 보관함 수를 한눈에 확인할 수 있습니다. **‘+ Google 계정 추가…’**(12개 언어 × 3단계 OAuth 안내 모달 포함)로 계정을 추가하고, 각 계정 카드 오른쪽 상단 **‘⋯’** 메뉴에서 개별 **‘로그아웃…’**(해당 계정의 잠금 해제된 보관함만 먼저 잠금) 및 **‘계정 삭제…’**(등록된 보관함·자동 잠금 해제 키·검색 색인·로컬 보관함 폴더를 일괄 삭제하되 Google 드라이브의 암호화 데이터는 유지), 미로그인 계정 재로그인, 공통 Google API JSON 키 교체를 수행할 수 있습니다.
- **일반**
  **‘모양(테마)’**(라이트/다크/자동, 즉시 전환), 표시 언어(12개 언어: 日本語·English·简体中文·繁體中文·한국어·Español·Português (Brasil)·Français·Deutsch·Bahasa Indonesia·ไทย·Tiếng Việt), Windows 로그인 시 자동 실행, 알림 영역 아이콘 클릭 동작, CryptDrive 탐색기 삭제 확인 대화상자 토글, Windows 자격 증명 관리자 바로 가기를 제공합니다.
- **업데이트**
  버전과 업데이트 상태를 확인할 수 있습니다(Microsoft Store 버전은 Store가 자동 업데이트).
- **정보**
  버전, 호환성 정보, 설정 가이드, CryptDrive 이용약관 및 타사 구성 요소 저작권 고지를 앱 내에서 확인할 수 있습니다.

### 알림 영역 아이콘과 ‘최근 활동’ 패널

- **기본 동작**: 왼쪽 클릭·오른쪽 클릭으로 Windows 11 OneDrive 스타일의 세로 알림 영역 패널을 열고, 왼쪽 더블클릭으로 CryptDrive 탐색기를 엽니다(동작은 **‘일반’**에서 변경 가능).
- **최근 활동**: 진행 중인 전송과 최근 기록(업로드, 다운로드, PC에 저장, 이동, 복사, 이름 바꾸기, 삭제, 실패)을 최신순으로 표시합니다. 기록은 메모리에만 보관되며 보관함을 잠그면 삭제됩니다. 하단에 연결된 Google 계정별 남은 용량을 표시합니다.

---

## 일상적인 사용 방법

### CryptDrive 탐색기

Windows 11 파일 탐색기와 같은 조작감(탭, 주소 표시줄, 탐색 창, 7가지 보기 전환, `F2` 이름 바꾸기, `Delete` 삭제, 범위 선택〔항목 확인란 사용 시 기존 선택을 유지하는 추가 선택〕, `Ctrl+N` 새 창, `Ctrl+F` 검색, `Ctrl+L` 실제 로컬 경로 표시, Windows 11 Fluent 2 다크/라이트 대비 계층)으로 보관함을 직접 다룰 수 있습니다.

- **업로드**: 드래그 앤 드롭, **‘파일 추가…’**, **‘폴더 추가…’**, 또는 Windows 파일 탐색기에서 `Ctrl+V`. 로컬 스토리지에 임시 복사본을 만들지 않고 암호화 스트리밍 전송합니다. 속도 그래프와 60fps 부드러운 진행률 표시줄이 있는 전송 창에서 일시 중지·재개·취소가 가능하며, 탐색기를 닫아도 전송은 계속됩니다. 전송 중에는 Windows 기본 API로 자동 절전 방지, 로컬 및 Google 드라이브 여유 공간 사전 확인, 시스템 종료/다시 시작 경고를 제공합니다.
- **보관함 내 이동·복사**: 드래그, `Ctrl+X` → `Ctrl+V`, `Ctrl+C` → `Ctrl+V`. 클라우드에서 직접 처리되므로 다운로드나 재업로드가 발생하지 않습니다. 복사한 항목을 Windows 파일 탐색기에 붙여넣을 수도 있습니다.
- **파일 열기**: 동영상·오디오를 포함해 기본 앱으로 열 수 있습니다(온라인 전용 파일은 진행 표시와 함께 내려받으며, 편집 내용은 보관함에 반영됩니다).
- **PC에 저장…**: 선택한 파일이나 폴더를 복호화해 원하는 PC 폴더로 내보냅니다(저장 위치 여유 공간을 미리 확인하며, 같은 이름의 파일은 덮어쓰지 않고 `이름 (2)`로 저장합니다).
- **삭제와 다른 기기 동기화**: 삭제는 확인 후 비낙관적으로 실행되며, 폴더 삭제도 하위 파일 1건씩 진행률을 표시하며 Google 드라이브 휴지통으로 이동합니다(30일 이내 Google 드라이브에서 복원 가능하며, 휴지통에서는 `.c9r` 암호화 파일명으로 표시됩니다). 다른 기기의 변경 사항은 1분마다 확인하며 동시 편집 시 덮어쓰지 않고 양쪽을 모두 보존합니다. `desktop.ini`, `Thumbs.db`, `.DS_Store`, Office 잠금 파일(`~$*` 등), `*.tmp`, `*.crdownload`, `*.part` 같은 임시 파일은 클라우드 동기화에서 자동 제외됩니다.

### 기본 Windows 파일 탐색기(표준 모드와 가상 USB 드라이브 권장 활용법)

잠금 해제된 보관함은 Windows 파일 탐색기에서 바로 사용할 수 있으며, 잠그면 즉시 숨겨집니다. 마운트 방식은 **보관함별로 따로 선택**할 수 있으므로 용도에 맞게 구분해 사용하는 것이 좋습니다.

- **표준 모드(파일 탐색기 통합·기본값) = ‘일상 업무·편집하는 파일’용**: 평소 자주 수정하는 문서(Word / Excel / PowerPoint), 메모, PDF 주석, 작업 중인 프로젝트 파일, 외출 시 오프라인으로 열어야 하는 자료, 추가 드라이버(Dokan)를 설치하고 싶지 않은 PC에 최적입니다. 열어 본 파일만 PC에 캐시되므로 두 번째부터는 로컬 SSD처럼 빠르게 읽고 저장할 수 있으며, 16 MiB가 넘는 대용량 파일도 제한 없이 덮어쓰기 저장할 수 있습니다(우클릭 **‘이 장치에 항상 유지’**·**‘공간 확보’**로 언제든 온라인/오프라인을 전환할 수 있습니다).
- **가상 USB 드라이브 모드(`D:`~`Z:`, Dokan 별도 설치 시) = ‘동영상·직접 스캔한 전자책·백업 보관함’용**: 영화·녹화 영상 라이브러리(쾌적한 시크 재생), 직접 스캔한 전자책·만화(대용량 PDF / ZIP / CBZ를 뷰어로 바로 열람), 생성형 AI 이미지·사진 아카이브, 평소 수정하지 않는 대용량 백업에 최적입니다. 필요한 32 KiB 청크만 RAM에서 즉시 복호화하므로 수십 GB를 열어도 파일 본체의 로컬 SSD 사용량이 항상 0바이트로 유지되며, ‘공간 확보’ 정리나 잠금 후 복호화 캐시 잔류 걱정도 없습니다.
- **추천 병행 운영과 대량 업로드 팁**: ‘일상·문서용 = 표준 모드’, ‘동영상·스캔 전자책·백업용 = 가상 USB(`Z:`)’처럼 용도별로 보관함을 2개 만들어 동시에 잠금 해제하면 두 모드의 장점을 모두 누릴 수 있습니다(서로 다른 보관함 간 이동은 각 보관함의 독립된 마스터 키 때문에 복호화 후 재암호화 전송이 발생하므로, 같은 용도의 자료는 하나의 보관함 안에서 폴더로 정리하는 편이 좋습니다). 또한 **수백 개의 파일을 한꺼번에 대량 업로드(백업)할 때는 `Z:`나 통합 폴더로 복사하기보다 위의 ‘CryptDrive 탐색기’로 직접 드래그 앤 드롭(또는 붙여넣기)하는 편이** 대상 기존 폴더를 최대 6개 병렬로 확인하고 로컬 SSD 이중 쓰기를 없애며, Windows 파일 탐색기의 아이콘 읽기나 Windows Defender의 검사 재읽기 간섭도 없어 가장 빠르고 안정적입니다.

---

## 잠금 해제와 보안

- **비밀번호 관리와 강도**: 비밀번호 자체는 어디에도 저장하지 않으며 PC 밖으로 전송하지 않습니다. Google 드라이브 보관함의 키 파일(`masterkey.cryptomator`) 사본을 Windows DPAPI로 로컬 보호해 대조하므로 빠르게 잠금 해제됩니다. 새로 만들 때 8자 이상이 필수이지만, 오프라인 무차별 대입 공격에 대비해 **여러 단어를 조합한 긴 암호 구문이나 비밀번호 관리자의 무작위 문자열**을 강력히 권장합니다.
- **이 PC에서 자동으로 잠금 해제(새로 만들기·잠금 해제·가져오기 시 기본 켜짐)**: 켜면 비밀번호 대신 잠금 해제 키를 Windows 자격 증명 관리자(DPAPI 보호)에 `CryptDrive: 보관함 이름`으로 저장합니다(새로 만들기·잠금 해제·가져오기 대화 상자의 **‘다음부터 이 PC에서 자동으로 잠금 해제’**가 기본으로 체크되어 있으므로, 휴대용·공용 PC에서는 체크를 해제하거나 보관함 카드의 스위치를 꺼 주세요. 보관함 카드에서 끔→켬으로 다시 활성화할 때는 반드시 비밀번호를 재확인합니다).
- **잠그기**: 전송 중이거나 다른 앱이 파일을 사용 중(동영상 재생 등 읽기 핸들 포함)이 아니면 원클릭으로 즉시 잠급니다. 메모리의 보관함 키 바이트를 0으로 지우고, 탐색 창 항목과 이 PC에 내용이 없는 온라인 전용 자리 표시자를 숨깁니다(이 PC에 데이터가 없을 때만 폴더 자체도 정리합니다). 자동 잠금 해제 키는 잠금 후에도 자격 증명 관리자에 유지됩니다(키를 지우려면 각 보관함 카드의 **‘이 PC에서 자동으로 잠금 해제’**를 끄거나 보관함/계정을 목록에서 제거하세요). 열었거나 항상 유지로 설정한 파일은 잠금 후에도 복호화 상태로 `%USERPROFILE%\CryptDrive`에 남으므로 우클릭 **‘공간 확보’**로 정리하거나 자리를 비울 때 `Win+L`로 화면을 잠그세요.
- **위협 모델과 경계 · 4단계 검증 가능한 보안 기반(상세: [SECURITY.md](../../SECURITY.md))**: `masterkey.cryptomator`가 Google 드라이브에 저장되므로 기밀성은 비밀번호 강도에 의존합니다(하드웨어 키나 패스키 기반 암호화는 미지원). 수정 날짜, 파일 크기, 항목 수, 보관함 폴더 이름 자체는 암호화되지 않으며, Google 드라이브 쓰기 권한을 탈취한 공격자의 삭제·롤백·암호문 교체는 감지할 수 없습니다. OAuth 범위는 드라이브 전체(`drive`)이며, 유료 제3자 보안 진단 업체의 수동 코드·암호 감사는 미실시 상태이지만 ① **Microsoft Store 공식 심사 및 Microsoft 디지털 서명 MSIX 전용 배포**(스토어 외 단독 `.exe` 배포 없음), ② **GitHub 전체 소스 코드 공개 및 공식 비공개 취약점 제보 창구([SECURITY.md](../../SECURITY.md))**, ③ **GitHub Secret Scanning(Push Protection) 및 Dependabot 취약점 상시 모니터링**, ④ **개발자 서버 제로 설계**(PC ⇄ Google 공식 API 직접 HTTPS 통신 및 자동 RFC 3394 / RFC 5297 AES-SIV + Cryptomator VF8 테스트 벡터 검증)의 4단계로 투명성과 안전성을 담보합니다.
- **복구 키(`XXXX-XXXX-…`)**: 비밀번호를 잊었을 때 잠금 해제 및 비밀번호 재설정에 사용하는 키입니다. **‘설정’** → **‘복구 키 표시…’**에서 언제든 확인할 수 있으며(비밀번호 재확인 필요), 복사 시 Windows 클립보드 기록이나 클라우드 동기화에 남지 않도록 처리합니다.
- **비밀번호 변경과 `.bkup` 사양**: 키 파일만 다시 쓰므로 즉시 완료됩니다. Cryptomator와 동일하게 변경 전 키 파일 백업(`masterkey.cryptomator.XXXXXXXX.bkup`)을 남깁니다. 비밀번호 유출이 우려된다면 비밀번호 변경 대신 새 보관함을 만들어 데이터를 옮기세요.
- **보관함 제거 및 삭제(2단계 확인)**: **‘목록에서 제거…’**는 목록·자동 잠금 해제 키·탐색기 표시와 함께 이 PC의 보관함 폴더(오프라인 데이터 포함)를 삭제합니다(Google 드라이브의 보관함은 유지). **‘보관함 삭제…’**(빨간 버튼)는 비밀번호 확인 후 `delete my data`를 직접 입력해 Google 드라이브 휴지통으로 이동하고 PC 측도 정리합니다.

---

## Cryptomator에서의 마이그레이션 및 병행 사용

CryptDrive는 Vault Format 8(`SIV_GCM`)을 변환 없이 그대로 읽고 쓰므로 **단방향 마이그레이션이 아닙니다**. 같은 보관함을 Windows에서는 CryptDrive로, Mac·Linux·스마트폰에서는 Cryptomator로 함께 사용할 수 있습니다.

| 항목 | Cryptomator 호환 사양 |
| --- | --- |
| 파일 이름 | AES-SIV 암호화(`.c9r`). 220자 초과는 `.c9s` 폴더로 분할 저장 |
| 파일 내용 | AES-256-GCM(32 KiB 청크 단위) |
| 폴더 구조 | `dir.c9r` 및 백업 `dirid.c9r` |
| 마스터 키 파일 | `masterkey.cryptomator`(scrypt + RFC 3394 AES Key Wrap). 어느 쪽에서 비밀번호를 변경해도 상호 잠금 해제 가능 |
| 키 파일 백업 | `masterkey.cryptomator.XXXXXXXX.bkup`(SHA-256 앞 4바이트). 기존 백업 유지 |
| 복구 키 | **표시 형식이 다릅니다**(Cryptomator는 44개 영단어, CryptDrive는 영숫자 `XXXX-XXXX-…`). 단 보관함 마스터 키 자체는 공통이므로 기존 44단어 복구 키도 Cryptomator에서 계속 유효합니다 |

각 암호화 프리미티브(scrypt, AES-SIV, RFC 3394 등)는 공개 RFC 테스트 벡터와의 일치를 자동 테스트로 검증하고 있습니다. 자세한 내용은 [docs/architecture.md](../architecture.md)를 참고하세요.

---

## Google 드라이브 제한

2026년 11월 기준 사양입니다. 최신 수치는 [Drive API 제한](https://developers.google.com/workspace/drive/api/guides/limits)을 확인하세요.

| 제한 항목 | 값 | CryptDrive에서의 영향 |
| --- | --- | --- |
| 업로드 용량 | 계정당 1일 최대 750 GB | 대용량 마이그레이션은 여러 날에 걸쳐 진행(상한 도달 약 24시간 후 이어서 전송 가능) |
| 저장 용량 | Google 계정 용량(Gmail·포토와 공유) | **‘계정’** 및 알림 영역 패널에 남은 용량 표시 |
| 최대 파일 크기 | 파일당 최대 5 TB | 실용상 제한 없음 |
| 미검증 앱 사용자 상한 | 총 100명까지 | 개인·가족·소규모 사용에 충분 |
| 로그인 유효 기간 | 게시 상태가 ‘테스트’이면 7일 | 가이드대로 **‘프로덕션’**으로 게시하면 재로그인 불필요 |
| API 이용료 | 일반 사용 무료 | 결제 계정을 연결하지 않으면 과금 없음 |

---

## 개인정보·제거·문제 해결

### 개인정보 보호

현재 Google 드라이브 연동에서 CryptDrive는 개발자 서버를 두지 않으며, 보관함 데이터는 사용자의 PC와 Google Drive API 사이에서 HTTPS로 직접 통신합니다(이와 별도로 로그인 완료 페이지, 설정 가이드 연결 확인, 설정 프롬프트 `ai-prompts.json` 수신, 구매 전 데모 보관함 파일 수신을 위해 사용자 정보를 포함하지 않는 읽기 전용 `GET`/`HEAD` 요청을 GitHub Pages로 보냅니다. Microsoft Store 버전의 구매 및 라이선스 확인에는 Microsoft Store와 Windows 기본 `Windows.Services.Store` API만 사용하며 개발자 서버를 거치지 않습니다). OAuth 토큰과 키 사본은 Windows DPAPI, 로컬 검색 색인은 AES-256-GCM으로 보호하며 원격 분석이나 텔레메트리를 일절 전송하지 않습니다(*향후 업데이트에서 OneDrive 연동 등을 추가할 경우 인증이나 통신 방식이 변경될 수 있으며, 변경 시 업데이트 내용과 개인정보 처리방침을 통해 안내합니다*). 자세한 내용은 [개인정보 처리방침](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=ko)([docs/privacy.html](../privacy.html))을 확인하세요.

### 제거

Windows의 **설정 → 앱 → 설치된 앱**에서 제거합니다. Google 드라이브의 암호화 보관함은 그대로 남습니다.

Microsoft Store 버전은 제거 후에도 **자격 증명 관리자의 자동 잠금 해제 키**와 **`%USERPROFILE%\CryptDrive`의 복호화된 로컬 파일**이 남습니다. 필요하지 않다면 제거 전에 각 보관함 카드의 **‘이 PC에서 자동으로 잠금 해제’**를 끄거나(**‘계정’** 페이지 각 카드 오른쪽 상단 **‘⋯’ → ‘계정 삭제…’**로 해당 계정의 자동 잠금 해제 키와 로컬 보관함 폴더를 일괄 삭제), 제거 후 Windows 자격 증명 관리자의 `CryptDrive:` 항목과 `%USERPROFILE%\CryptDrive`를 삭제해 주세요.

### 문제가 발생할 때

| 증상 | 흔한 원인과 해결 방법 |
| --- | --- |
| `redirect_uri_mismatch` | OAuth 클라이언트 유형이 **‘데스크톱 앱’**이 아님 |
| `access_denied` / 앱 사용 불가 | 게시 상태가 ‘테스트’로 남아 있음 → ‘대상’에서 **‘앱 게시’** 클릭 |
| 약 7일 만에 로그인 만료 | 게시 상태가 ‘테스트’로 남아 있음 |
| Google 드라이브 액세스 권한이 허용되지 않음 | 동의 화면에서 Google 드라이브 권한 체크를 해제하고 허용함 |
| 1일 업로드 한도 도달 | Google 드라이브의 1일 750 GB 상한 → 약 24시간 후 재시도 |
| 가상 USB 드라이브에 덮어쓰기 복사 시 ‘사용 중인 폴더/파일’ 표시 | 폴더(특히 대용량 `.exe` / `.msi` 설치 파일 등이 포함된 폴더)를 열어 둔 채 덮어쓰면 Windows Defender 검사나 아이콘 읽기와 겹쳐 일시적으로 사용 중이 될 수 있습니다. 몇 초~수십 초 기다린 뒤 **‘다시 시도’**를 클릭하거나 대상 폴더를 닫고 복사하세요 |

Microsoft Store 버전의 동작 로그는 `%LOCALAPPDATA%\Packages\hinatamaxxx.CryptDrive_5ge8cg72y6bre\LocalCache\Local\CryptDrive\logs`에 하루 1파일씩 저장됩니다.

---

## 업데이트 내역

*v0.7–v0.18(2026/10–11) 프로토타입 및 전면 재설계(외부 도구 의존성 제거, 순수 C# 암호화 엔진 및 Windows 11 네이티브 통합)를 거쳐 정식 출시되었습니다.*

- **v1.1.7**(2026/12/21): 표준 모드와 가상 USB 드라이브 모드의 내부 상태 관리를 통합·경량화하여 병렬 동기화 시 변경 감지 정확도를 향상. 표준 모드에서의 외부 심볼릭 링크/정션 제외 보호, 앱 종료 및 Windows 종료 시 임시 열람 파일 우선 삭제와 종료 응답성, 브리지 종료 시 키 메모리 소거를 개선.
- **v1.1.6**(2026/12/20): 대용량 파일의 가상 USB 스트리밍 쓰기 및 암호화 파일명 처리 시 메모리 소거(제로 클리어) 강화; 표준 모드에서 목록 펼침 부분 실패 시 복구, 빈 파일 동기화 시 암호화 헤더 검증, 긴 파일명(.c9s) 및 특수 이름 폴더 삭제 시 보호 기능 개선.
- **v1.1.5**(2026/12/20): 가상 USB 드라이브 저장 중 일시적인 통신 끊김이나 충돌 시 자동 재전송 및 별도 이름 보호, 읽기 전용 공유 폴더의 쓰기 보호 마운트, 폴더 삭제 중 이동된 파일 보호 추가; 동영상 재생 시 미리 읽기 안정화, 폴더가 많은 환경의 변경 반영 속도 및 오류 재시도 억제 개선.
- **v1.1.4**(2026/12/19): 앱 내 Microsoft Store 업데이트 확인 및 안전한 '업데이트 후 다시 시작'(진행 중인 전송·열린 파일 보호, 외부 Store 업데이트 즉시 감지 및 자동 재시작) 추가, 개인정보 처리방침 제거 안내 보강.
- **v1.1.3**(2026/12/19): macOS / iOS Cryptomator의 NFD(자소 분리) 파일명 호환성, 1601년 이전 타임스탬프 처리 및 손상된 로컬 상태 파일 자동 복구 개선.
- **v1.1.2**(2026/12/19): 시작 메뉴 'CryptDrive(설정)'와 'CryptDrive Explorer(전용 탐색기)' 실행 동작을 1:1로 통일.
- **v1.1.1**(2026/12/19): 다른 PC에 설치한 직후 및 '구매 복원' 시 Microsoft Store 온라인 소유권 조회 개선.
- **v1.1.0**(2026/12/18): 로컬 SSD 0바이트 소비 '가상 USB 드라이브 모드(Dokan, D:~Z:)' 추가, 검색 지우기(×) 버튼, 클라우드 삭제/휴지통 상태 자동 감지, 브라우저 로그인 후 창 최전면 복귀 및 16:9 설정 레이아웃 개선.
- **v1.0.3**(2026/12/14): Microsoft Store 첫 출시(12개 언어 지원, 설정 없는 읽기 전용 데모 보관함, 구매 전 OAuth 키 확인 가드 및 무료 AI 설정 프롬프트 탑재).

---

## 개발자 안내 및 라이선스

### 직접 빌드하기(.NET 10 SDK 필요)

```powershell
dotnet build CryptDrive.slnx -c Release
dotnet test CryptDrive.slnx -c Release
.\Pack-StoreMsix.ps1      # Microsoft Store 제출용 MSIX 및 스토어 이미지 생성
```

AI 에이전트에 도입을 맡기려면 [AGENTS.md](../../AGENTS.md)를 참고하세요.

### 라이선스

소스 코드는 공개되어 있습니다. 누구나 열람·감사할 수 있으며, **본인이 사용하기 위해 소스 코드에서 직접 빌드하는 것은 개인·업무 용도를 불문하고 자유입니다**([LICENSE.txt](../../LICENSE.txt)). Microsoft Store 버전도 개인·법인·업무용으로 사용할 수 있습니다.

단, 빌드한 실행 파일·설치 프로그램·패키지·수정본을 제3자에게 배포·공개·공유·판매하는 것은 금지됩니다. 직접 빌드한 버전은 자동 업데이트되지 않으므로, 즉시 자동 업데이트와 함께 이용하려면 Microsoft Store에서 다운로드해 주세요.

또한 CryptDrive는 **‘있는 그대로’(AS IS)** 무보증으로 제공됩니다(단, 저작권자의 고의 또는 중대한 과실로 인한 손해 및 일본 소비자계약법 기타 강행 법령에 따라 면책이나 책임 제한이 인정되지 않는 경우는 제외합니다. 일본 소비자계약법 기타 적용 법령에 따라 저작권자가 경과실에 따른 손해배상 책임을 지는 경우, 배상 책임은 이용자가 본 소프트웨어 라이선스에 대해 실제로 지급한 대가 금액을 상한으로 합니다). 중요한 파일은 이용자 본인의 책임하에 다른 매체에도 독립적인 백업을 보관해 주십시오(자세한 내용은 [LICENSE.txt](../../LICENSE.txt) 및 [개인정보 처리방침](https://hinatamaxxx.github.io/CryptDrive/privacy.html?lang=ko) 참조).

내부적으로 사용하는 외부 구성 요소(.NET Runtime / WPF, Vanara, GitHub Octicons, DokanNet, LTRData.Extensions)에는 각 소프트웨어의 MIT License가 적용됩니다([THIRD-PARTY-NOTICES.txt](../../THIRD-PARTY-NOTICES.txt). 자체 포함 패키지의 Windows 네이티브 런타임 바이너리는 Microsoft .NET Library / Windows SDK 재배포 라이선스에 따라 재배포됩니다. 가상 USB 드라이브 모드용 선택 구성 요소인 `Dokan` Library v2[`dokan2.dll` / `dokan2.sys`]는 번들되어 있지 않으며, 사용을 원하는 이용자가 별도로 설치합니다). 암호화 엔진, Google Drive API v3 클라이언트 및 CryptDrive 탐색기(`src/CryptDrive/Explorer`)는 공개 사양, .NET 10 WPF Fluent 테마(MIT) 및 Windows 공개 API를 기반으로 C#으로 독자 구현했습니다(자세한 내용은 [docs/architecture.md](../architecture.md) 참조).
