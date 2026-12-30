# CryptDrive の内部構造

CryptDrive は、Google ドライブに置いた Cryptomator 形式の暗号化保管庫を、Windows のエクスプローラーと自前のエクスプローラーで扱うアプリです。このノートは、その中身を読むエンジニア向けの技術メモです。コードの識別子は英語のまま書き、本文で触れるファイルは `src/CryptDrive` からの相対パスで示します。

扱う範囲は次の 4 つです。

1. Windows のエクスプローラーとの統合（標準モード：Cloud Files API と sync root ／ 仮想 USB ドライブ モード：Dokan Library v2）
2. Cryptomator Vault Format 8 互換の暗号エンジン
3. 自前の Google Drive API v3 クライアント
4. 鍵の保管（DPAPI と資格情報マネージャー）と、Win32 / DWM まわりの細部（自前のエクスプローラーの設計を含む）

## 全体像

```text
 Windows エクスプローラー         Windows エクスプローラー          CryptDrive のエクスプローラー
 標準モード (cldapi.dll)          仮想 USB ドライブ D:〜Z:          (WPF)
        │ cldapi コールバック            │ System32\dokan2.dll            │
        ▼                                ▼                                ▼
 Windows/CloudFilesProvider.cs   Windows/DokanUsbDriveProvider.cs  Explorer/VaultExplorerWindow.cs
        │                                │                                │
        └────────────────────────┬───────┴────────────────────────────────┘
                                 ▼
                         Vault/IVaultBackend.cs (NativeVaultBackend)
                                 │  平文のパス ("a/b/c.txt")
                                 ▼
                    Vault/NativeVault.cs (+ NativeVault.Reads.cs)
                                 │  暗号化済みのパス ("d/XX/YYYY…/….c9r")
                    Crypto/CryptomatorFormat.cs (名前・中身の暗号)
                                 ▼
                    Vault/IVaultStorage.cs (DriveVaultStorage)
                                 │  Drive のファイル ID
                                 ▼
                    Google/DriveApi.cs ──HTTPS──▶ Google Drive API v3
```

ポイントは、暗号化と通信が同じプロセスの中で直結していることです。アップロード時に復号済み平文や暗号文の一時ファイルをディスクに書いてから送る中間層はありません。仮想 USB ドライブ モードでは読み取り・書き込みともにメモリ上で完結しローカル SSD を 0 バイトしか消費しません（ローカルに平文が置かれる例外は、標準モードの保管庫フォルダーで開いたファイル、「このデバイス上に常に保持する」にしたファイル、「PCへ保存…」で書き出したファイル、およびエクスプローラー用フォルダー未接続の保管庫から開いたときの `%TEMP%\CryptDrive-open` の読み取り専用コピーです）。

---

## 1. Windows のエクスプローラーとの統合

### 1.1 sync root の登録：WinRT を vtable で直接呼ぶ

保管庫のフォルダーは、Windows の「クラウド フォルダー」（sync root）として登録します。登録には WinRT の `Windows.Storage.Provider.StorageProviderSyncRootManager` を使います（`Windows/SyncRootManager.cs`）。

このクラスは、Windows SDK の C# プロジェクション（`Microsoft.Windows.SDK.NET.dll`、コメントによれば 24 MB）を参照しません。代わりに、`combase.dll` の `RoActivateInstance` / `RoGetActivationFactory` で COM オブジェクトを作り、vtable のスロット番号を直接指定して呼びます。

| 呼び出し | 中身 |
| --- | --- |
| `IStorageProviderSyncRootInfo` | `RoActivateInstance("Windows.Storage.Provider.StorageProviderSyncRootInfo")` → `QueryInterface` |
| プロパティの設定 | `PutId = 7`, `PutPath = 11`, `PutDisplayNameResource = 13`, `PutIconResource = 15`, `PutHydrationPolicy = 17`, … `PutVersion = 29`（`IInspectable` の 6 個のあと） |
| `IStorageProviderSyncRootManagerStatics` | `RegisterMethod = 6`, `UnregisterMethod = 7` |
| `Path` に渡す `IStorageFolder` | `SHCreateItemFromParsingName` → `IShellItem::BindToHandler(BHID_StorageItem)` |

インターフェース ID とメソッドの順番は、Windows SDK の `windows.storage.provider.h`（`CloudFilesContract`）に合わせています。

登録時のポリシーは次のとおりです（`ShellSyncRootRegistration.Register` → `SyncRootManager.Register`）。

| ポリシー | 値 | 意味 |
| --- | --- | --- |
| HydrationPolicy | `HydrationFull = 2` | 開いたファイルは全体を取得する |
| HydrationPolicyModifier | `HydrationAutoDehydrationAllowed = 4` | Windows による自動の dehydrate を許す |
| PopulationPolicy | `PopulationFull = 1` | フォルダーの中身は開いたときにプロバイダーが渡す |
| InSyncPolicy | `InSyncFileLastWriteTime = 0x100` | 最終更新日時で同期済みかを判断する |

### 1.2 sync root ID：保管庫ごとに独立したエントリ

sync root の ID は `ShellSyncRootRegistration.GetId` が作ります。

```csharp
var userId = WindowsIdentity.GetCurrent().User?.Value;              // ユーザーの SID
var rootHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(root)))[..16];
return $"CryptDrive!{userId}!{rootHash}";
```

形式は `CryptDrive!<ユーザー SID>!<フォルダーのフルパスの SHA-256 の先頭 16 桁（16 進）>` です。フォルダーごとに ID が違うので、1 つのアプリが複数の保管庫を、それぞれ独立した sync root として登録できます。エクスプローラーのナビゲーション ウィンドウにも、保管庫ごとに別のエントリが出ます。

`RemoveStaleRegistrations` は、`HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager` の下から `CryptDrive!<自分の SID>!` で始まる ID を探し、今の保管庫の一覧にないものを `Unregister` します。フォルダーが消えて Windows が登録を外せなくなった空のキー（`UserSyncRoots` がないもの）は、キーごと削除します。

#### 登録は解錠している間だけ（ロックで登録解除）

sync root は、保管庫を解錠している間だけ登録します。登録は解錠したときに `CloudFilesProvider.Start`（`ShellSyncRootRegistration.Register`）が行い、ロックすると保管庫のブリッジ（`Program.cs` の `RunVaultBridgeAsync`）が次の順で外します（`Windows/LockedExplorerFolder.cs` の `HideWhileLocked`）。

1. プロバイダーを閉じて `CfDisconnectSyncRoot` で接続を切る。
2. `ShellSyncRootRegistration.Unregister` で登録を外す。ナビゲーション ウィンドウのエントリはすぐ消えます。Store 版も同じ `StorageProviderSyncRootManager.Unregister` です。
3. 保管庫フォルダーに残ったクラウド専用のプレースホルダー（`RecallOnDataAccess` または `Offline` のファイル、`RecallOnOpen` の未展開フォルダー、空になったフォルダー）を消します。中身がこの PC にあるファイル（hydrate 済み、ロック中に保存した未送信のファイルなど）とリンクは消しません。何も残らなければフォルダー自体も消します。接続を切る前に消すと `NOTIFY_DELETE` で保管庫からも消えるので、必ず 1 と 2 のあとに行います。

なお、保管庫のロック（個別／すべて）は、実行中の転送および他アプリが使用中のファイル（`Windows/VaultFilesInUse.cs`、動画再生などの読み取りハンドルを含む）が無いことを確認したうえで 1 クリックで即座に行います（自動解錠キーは資格情報マネージャーに残したまま閉じます）。自動解錠キーを削除したいときは、各保管庫カードの「このPCで自動解錠する」をオフにするか、保管庫を一覧から削除します。

起動したときにロック中の保管庫（自動解錠オフ、ライセンス未有効時の保留、異常終了で登録が残ったもの）も、ブリッジが最初に同じ片付けをします。終了するときは、次の起動でロック中になる保管庫だけを片付けます（`TrayApplication.ExitAsync`）。通信エラーなどで接続し直すとき（鍵は有効のまま）は登録を外しません。

もう一度解錠すると、フォルダーを作り直して（`LockedExplorerFolder.PrepareForUnlock`）すぐ登録します。ロックで外したフォルダーには `%LOCALAPPDATA%\CryptDrive\explorer-locked` に印があるので、`Start` は古いピン留めの掃除をせず、残ったフォルダーを最初の見回りで見直して、消した名前のプレースホルダーを作り直します。

### 1.3 ナビゲーション ウィンドウのエントリ

Windows は、sync root を登録すると、そのフォルダー用のシェル名前空間の CLSID を作ります。CryptDrive はこの CLSID を、`HKLM\…\Explorer\SyncRootManager\<sync root ID>` の `NamespaceCLSID` という値から読みます。

Store 版（`MsixPackage.IsStorePackage`）以外のビルドでは、CryptDrive がその CLSID の HKCU 側のキーに次の値を書きます（`ShowWindowsEntry`）。

| キー（`HKCU\Software\Classes\CLSID\{NamespaceCLSID}`） | 値 |
| --- | --- |
| `System.IsPinnedToNamespaceTree` | `DWORD 1`（ナビゲーション ウィンドウに表示する） |
| （既定値） | 保管庫の表示名 |
| `DefaultIcon\`（既定値） | `"<アイコン ファイル>,0"` |

表示名とアイコンを書き直す理由は、コードのコメントによると、Windows がこれらを最初の登録時に書き、名前を変えて登録し直しても古い値が残ることがあるためです。値は変わったときだけ書きます（`SetValue` が種類と値を比べる）。変更のあとは `SHChangeNotify(0x08000000 /* SHCNE_ASSOCCHANGED */, …)` で、動いているエクスプローラーに知らせます。

この結果、ナビゲーション ウィンドウには、Windows 自身が sync root ごとに作るエントリが、保管庫の名前とアイコンで 1 つずつ出ます。開くと、保管庫のルートが直接表示されます。保管庫フォルダーをまとめている親フォルダー（`%USERPROFILE%\CryptDrive`）は、エントリとしては出しません。

> ナビゲーション ウィンドウのどこに、どの順で出るかは Windows に任せています。CryptDrive が書くのは上の表の 3 つだけで、`SortOrderIndex` や `FolderValueFlags` のような配置の値は書きません。

#### 比較メモ：左ペインの「上段」と「下段」（Cloud Files と仮想ドライブの違い）

Windows 11 の実機で見ると、iCloud Drive と CryptDrive の保管庫は、エクスプローラーの左ペインの下段（「PC」やドライブと同じ並び）に出ます。WinFsp や WebDAV で保管庫を仮想ドライブとしてマウントする Cryptomator（1.14 以降の `ExplorerQuickAccessService`）の保管庫は、上段（ホームやギャラリーの近く）に出ます。違いは、エントリを誰が作るかにあります。

- **Cloud Files API（`StorageProviderSyncRootManager`）**: iCloud Drive と CryptDrive はこちらです。sync root を登録すると、名前空間の CLSID も、その置き場所も Windows が決めます（1.2・1.3）。アプリは配置の値を書かないので、Windows がクラウド プロバイダーの sync root として置く場所に出ます。登録の情報は Windows が書くので、MSIX パッケージの中からでもエクスプローラーに届きます（1.4）。sync root の中身は実在するローカルのフォルダー（プレースホルダー）なので、アプリが異常終了しても、エントリの先が消えることはありません。
- **`HKCU\Software\Classes\CLSID` への直書き**: Cryptomator はこちらです。シェル フォルダーの CLSID を自分で作り、`System.IsPinnedToNamespaceTree` や `SortOrderIndex` などの値と、左ペインに出すための登録（`…\Explorer\Desktop\NameSpace`）を自分で書きます。マウント先は普通のフォルダーではなく仮想ドライブなので、Cloud Files の sync root にはできません。その代わり、配置を自分で決められ、上段に出せます。

この方法には、次の代償があります。

| | Cloud Files（CryptDrive・iCloud Drive） | CLSID の直書き（Cryptomator） |
| --- | --- | --- |
| 左ペインの位置 | Windows が決める（下段） | アプリが決める（上段にも出せる） |
| MSIX（Store 版）から | 使える（Windows が書く） | `HKCU\Software\Classes` への書き込みはパッケージ専用の仮想レジストリに入り、エクスプローラーから見えない。使うには `unvirtualizedResources` などの宣言が要る |
| 異常終了したとき | エントリの先（ローカルのフォルダー）はそのまま残り、開ける（次の起動でロック中なら、ブリッジが登録を外す） | マウントが消えても CLSID が残り、開けない孤立したエントリが左ペインに残る。次の起動か、アンインストールで消す必要がある |
| 状態の表示 | 雲・チェックのアイコン、「常に保持する」「空き領域を増やす」を Windows が出す | 出ない（普通のドライブとして見える） |

CryptDrive は Store 版を出すので、左ペインの位置を自分で決めることより、Store 版でもそのまま動くことと、異常終了しても孤立したエントリを残さないことを選んでいます。

### 1.4 MSIX パッケージとレジストリの仮想化

Microsoft Store 版は MSIX パッケージです（`StorePackage/AppxManifest.xml`）。マニフェストで宣言している制限付き機能は `runFullTrust` だけです。`unvirtualizedResources`、外部の場所、COM サーバー、エクスプローラーの右クリック メニューの拡張は宣言していません。

`runFullTrust` のパッケージ アプリが `HKCU\Software\Classes` に書いた値は、パッケージ専用の仮想化されたレジストリに入り、エクスプローラーからは見えません。そのため、`MsixPackage.IsStorePackage` が真のとき、CryptDrive は sync root 用の `HKCU\Software\Classes\CLSID\{NamespaceCLSID}` と `cryptdrive:` URI プロトコル（`AppxManifest.xml` で宣言済み）については `HKCU\Software\Classes` に何も書きません（`ShellSyncRootRegistration.Register` は `NotifyNavigationPane()` だけを呼んで戻り、`SetVaultFolders` は何もしない）。Windows が作ったエントリがそのまま使われます。仮想 USB ドライブ モードのマウント時（`DokanUsbDriveProvider.cs`）には、非パッケージ版向けにドライブ文字ごとのアイコンメタデータ（`HKCU\Software\Classes\Applications\Explorer.exe\Drives\<letter>` 配下の `CryptDriveManaged = 1` と `DefaultIcon`）を登録・クリーンアップするのに加え、v1.1.12 以降は Store MSIX 版でもカスタムボリュームアイコンを表示できるよう、仮想ドライブのルート直下にディスク書き込み 0 バイト・ワイルドカード一覧非表示の RAM 専用合成ファイル `\autorun.inf`＋`\.cryptdrive-volume.ico` を提供して `HKCU` レジストリ仮想化を回避しています。

一方、sync root の登録そのものは WinRT の `StorageProviderSyncRootManager.Register` で行います。登録の情報は、アプリではなく Windows が書きます。このため、パッケージの中からでもエクスプローラーに届きます。

まとめると次のとおりです。

| | Store 版（MSIX） | それ以外のビルド |
| --- | --- | --- |
| sync root の登録 | `StorageProviderSyncRootManager` | 同じ |
| `HKCU\Software\Classes\CLSID\{NamespaceCLSID}` への書き込み | しない（仮想化されるため） | 表示・表示名・アイコンを書く |
| ナビゲーション ウィンドウのエントリ | Windows が作ったもの | Windows が作ったものに、CryptDrive が表示名とアイコンを書く |

### 1.5 Cloud Files のコールバック（cldapi、Vanara 経由）

接続は `CloudFilesProvider.Start` が行います。`Vanara.PInvoke.CldApi` の `CfConnectSyncRoot` に、次の 4 つのコールバックを渡します。

| コールバック | 処理 |
| --- | --- |
| `CF_CALLBACK_TYPE_FETCH_PLACEHOLDERS` | 保管庫のフォルダーを一覧し、`CF_OPERATION_TYPE_TRANSFER_PLACEHOLDERS` で 1 件ずつプレースホルダーを渡す。最後の 1 件で `…_FLAG_DISABLE_ON_DEMAND_POPULATION` を立てる |
| `CF_CALLBACK_TYPE_FETCH_DATA` | 要求された範囲（`RequiredFileOffset` / `RequiredLength`）を、最大 1 MiB ずつ `NativeVault.ReadRangeAsync` で復号し、`CF_OPERATION_TYPE_TRANSFER_DATA` で渡す |
| `CF_CALLBACK_TYPE_NOTIFY_DELETE` | 保管庫から削除し、`ACK_DELETE` で応える |
| `CF_CALLBACK_TYPE_NOTIFY_RENAME` | 保管庫の中なら `MoveAsync`、保管庫の外（ごみ箱を含む）へ出たなら `DeleteAsync` を呼び、`ACK_RENAME` で応える |

接続のフラグは `CF_CONNECT_FLAG_REQUIRE_FULL_FILE_PATH | CF_CONNECT_FLAG_BLOCK_SELF_IMPLICIT_HYDRATION | CF_CONNECT_FLAG_REQUIRE_PROCESS_INFO` です。

`REQUIRE_PROCESS_INFO` を付けているのは、`Windows/CloudHydrationPolicy.cs` が要求元のプロセスを見るためです。暗黙の hydration（`CF_CALLBACK_FETCH_DATA_FLAG_EXPLICIT_HYDRATION` が立っていない読み取り）のうち、次のプロセスからのものは `STATUS_CLOUD_FILE_ACCESS_DENIED`（`0xC000CF18`）で断ります。

- `SearchIndexer.exe`、`SearchProtocolHost.exe`、`SearchFilterHost.exe`
- `MsMpEng.exe`、`MpCmdRun.exe`
- `prevhost.exe`
- `dllhost.exe` のうち、コマンド ラインにサムネイル キャッシュやプロパティ システムの CLSID を含むもの

これらを通すと、フォルダーを表示しただけで、オンライン専用の保管庫が丸ごとダウンロードされてしまいます。

ローカルのコピー（開いたファイルと「このデバイス上に常に保持する」にしたファイル。復号した状態）は、Windows のアカウントの権限で保護されます（同じ PC のほかのアカウントからは読めません。管理者権限のあるアカウントを除く）。v1.0 は保管庫フォルダーに EFS をかけず、外しもしません（`CloudFilesProvider` は EFS の処理を始めません）。Windows Pro でプレースホルダーに `EncryptFileW` をかけたときの挙動（全件の取得、同期済みの印、暗号化フォルダーの中でのプレースホルダーの作成）がまだ確かめられていないためです。PC の紛失や持ち出しに備えるには、BitLocker（デバイスの暗号化）を有効にしてください。EFS を使う設定は、Windows Pro の実機で確かめてから検討します。

### 1.6 仮想 USB ドライブ モード（Dokan Library v2 / `DokanUsbDriveProvider.cs`）

標準モード（Cloud Files API）に加えて、v1.1 以降は保管庫ごとに **仮想 USB ドライブ モード（`D:`〜`Z:`）** を選べる Dual-Mount 構成を採っています（`Windows/DokanUsbDriveProvider.cs`）。

- **DLL ハイジャック防止と LGPL 分離**：静的コンストラクターで `NativeLibrary.SetDllImportResolver` を `DokanNet` アセンブリに登録し、`dokan2.dll` の読み込み先を `Path.Combine(Environment.SystemDirectory, "dokan2.dll")` に厳格固定します（アプリ配置フォルダーからの DLL 横取りを防止）。アプリ本体に同梱するのは MIT ライセンスのマネージドラッパー `DokanNet` のみで、LGPL のカーネルドライバー本体（`Dokan` Library v2）は同梱せず利用者が別途導入します。`DokanUsbDriveProvider.IsDriverInstalled` が約 2 秒間隔でプローブし、導入後は PC 再起動不要で自動検知します。
- **マウントフラグとセッション分離**：既定のマウントオプションは `DokanOptions.RemovableDrive | DokanOptions.CurrentSession` です。`RemovableDrive` により Windows 11 エクスプローラーで外付け USB ドライブとして扱いやすく表示し、`CurrentSession` により同一ログオンセッションへ露出を限定します。保管庫設定の他セッション許可トグル（`VaultProfile.UsbAllowOtherSessions`）を有効にした場合のみ `DokanOptions.RemovableDrive` 単体でマウントします。共有保管庫などでルートフォルダーの `capabilities(canEdit,canAddChildren)` から書込み不可が確定している場合は `DokanOptions.WriteProtection` を付与して読み取り専用としてマウントし、保存不能な編集の入口を防ぎます。
- **ローカル SSD 消費 0 バイトのストリーミング読み書き**：
  - **読み取り**：仮想 USB ドライブ モードでは `DokanUsbDriveProvider` が参照カウント付き `RefCountedReadHandle`（リビジョン束縛 `VaultReadHandle`：`Vault/NativeVaultBackend.cs` → `Vault/NativeVault.Reads.cs`）を介して 32 KiB の AES-256-GCM チャンクを RAM 上で復号し、ローカルディスクへ一時ファイルや平文キャッシュを書きません（独自エクスプローラーや「PCへ保存…」の読み取りは `Explorer/VaultFileSystem.cs` の `VaultReadStream` を経由します）。読み取りで版不一致（`StorageFileChangedException` / `StorageConflictException`）を検知した場合は親フォルダーのキャッシュを即時無効化します。
  - **書き込み**：`RamBufferThreshold`（16 MiB）以下は RAM バッファーへ集約して直接インプレース編集に対応します（バッファー拡張時は旧配列を `CryptographicOperations.ZeroMemory` でゼロ埋めしてから解放します）。16 MiB 超の順次書き込みは `System.IO.Pipelines`（`Pipe`）経由でそのまま暗号化ストリーミングアップロードします。`SetAllocationSize`（空ファイルでの 16 MiB 超の割り当てヒント `_preallocatedHint` を記録するだけで宣言 EOF は設定しない）と `SetEndOfFile`（宣言 EOF `_declaredEndOfFile` を明示設定する）は厳密に区別されます。`FlushFileBuffers` では、RAM バッファーは順序外チャンク（`_reorderBuffer`）や `SetEndOfFile` による未到達の事前サイズ予約（`HasIncompletePreSizedRam`）がない完全状態であれば同期的にクラウドへ永続コミットしてエラーを返し、未到達時は早期コミットせず成功を返します。ストリーミング書き込み時は `HasReachedDeclaredStreamEnd()`（`SetEndOfFile` で `_declaredEndOfFile` が明示設定され、`_streamedBytes == _declaredEndOfFile` かつ `_reorderBuffer` が空で欠損がない場合）のみ早期コミットし、それ以外の継続中・未宣言 EOF ストリームでは早期コミットせず `Pipe.Writer.FlushAsync` でバッファー排出と進行中アップロード障害の同期伝播のみ実施します。`Cleanup` は完了した RAM バッファーおよびストリームをクラウドへ原子的に確定し、16 MiB 以下の事前サイズ指定 RAM ファイル（`SetEndOfFile` ≦ 16 MiB）についても Win32 `SetEndOfFile` 標準仕様どおり未書き込み領域をゼロ埋めした状態でコミットします。一方、16 MiB 超の未到達な事前サイズ予約および未到達 EOF・順序外欠損チャンクが残る不完全ストリーム書き込みは、ゼロ埋めや切詰めを行わずコミットせずに中断（アボート）します。0 バイトのローカルディスク設計を維持するため、16 MiB 超の既存ファイルに対する部分上書きや後方シーク書き込みは仕様上 `DokanResult.NotImplemented` を返します。
  - **`Cleanup` 保存失敗時のメモリ救済・再送・競合別名保存**：Dokan の `Cleanup` は `void` でアプリへ失敗を返せないため、完全な平文が `WriteSession._ram` に残っている未確定書込み（`_pipe is null && !IsFaulted && IsDirty`、削除予約・未完成事前予約を除く）が版競合・親フォルダー消失（`StorageConflictException` / `StorageFileChangedException` / `StorageItemGoneException` / `DirectoryNotFoundException`）で失敗した場合は、上限付き RAM 保留キュー（既定 64 MiB、ディスク書き出し厳禁）へ投入したうえで直ちに `FlushPendingSavesAsync(..., respectBackoff: false)` を 1 回実行し、親フォルダー消失時は保管庫ルート直下へ退避、版競合時はまず現在のリモート内容と SHA-256 を照合して応答喪失による重複競合コピーを防ぎ、別内容であれば `ConflictNames.Free` で競合別名保存します（送信途中で応答を失った競合コピーも同じ `AssignedConflictPath` の SHA-256 を再照合して `(2)`・`(3)` の増殖を防ぎます）。一時通信エラー（`403 rateLimitExceeded` / `userRateLimitExceeded` を含む）は保留キューへ保持し、15 秒周期（`respectBackoff: true`）およびアンマウント直後（停止トークン取消前、`respectBackoff: false`）の最終フラッシュで再試行します。容量不足（`DriveLimitException`、`storageQuotaExceeded` は `FlushFileBuffers` 等で `DiskFull` 返却）や権限不足（`UnauthorizedAccessException` / 非レート `403` / `401`）でも 64 MiB 上限に収まる限り保留キューで保持して初回失敗時のみ 1 回 `ActivityLog` 記録とトレイ通知を発火します（`DriveLimitException` は `LastAttemptUtc` を記録して定期再試行で `WaitBeforeRetry` 未満の間スキップし、再試行失敗時も通知を連打せず `LastError` と `LastAttemptUtc` のみ更新）。同一パスへ連続保存した場合（`A → B → A` のように内容を戻して保存した場合を含む）は、既存の競合別名専用エントリを上限判定のうえ退役・ゼロ埋めして最新編集を末尾に追加することで最新編集が元のファイル名を取り途中編集のみが競合別名専用となります（ただし旧保留が定期フラッシュで送信中に先に確定した場合は、後続の編集が競合別名になり両方とも保持されます）。また、最初の `WriteFile` 前の書き込みオープンハンドルを含む編集中ハンドルがあるパスの再送は次周期へ見送ります。実データ移動中を表す `IsActivelyMovingData`（`HasActiveWrites`：コミット中／`FlushPendingSavesAsync` 通信中／アクティブ書込み中）と未送信保留を含む `IsTransferring`（`HasActiveWrites || HasPendingSaves`）を分離し、`FindFileInUse` に閉じた保留を含めないため、オフラインや容量満杯のアイドル待機中に PC スリープ（`ES_SYSTEM_REQUIRED`）を妨げず、保管庫ロック時も最終フラッシュを試みたうえで未送信分を記録・通知し全バイトをゼロ埋め解放できます（一覧削除・完全削除・改名・モード切替・OS シャットダウン警告・自動更新待機は `IsTransferring` で未送信保留を保護）。64 MiB 上限超過・パイプ書出し失敗・未完成事前予約などの保持不能エラーは即座に平文をゼロ埋めして `ActivityLog` 記録とトレイ通知を発火します。
- **変更通知とアイドル先読み解放**：15 秒周期の `RefreshLoopAsync` でアイドル先読みの定期解放（`DropIdleReadAhead()`）と保留保存の再試行を実行し、変更フォルダーが 16 件以下のときは個別フォルダー単位、17 件以上のときはルートへ集約して `SHCNE_UPDATEDIR` を通知します。
- **削除時の祖先物理ノード検証（`Vault/NativeVault.cs`）**：計画削除（`DeletePhysicalFileAsync` / `DeletePhysicalEmptyDirectoryAsync`）・再帰削除（`DeleteDirectoryNodeRecursiveAsync`）・単体削除（`DeleteAsync` / `DeleteVersionedAsync`）のすべてで、削除直前に保管庫ルートから対象親までの全祖先物理ノード（`NodePath` と `dir.c9r` のディレクトリ ID）をキャッシュなしでライブ照合します。削除中・一時停止中に外へ移動された項目を移動先ごと誤ってごみ箱へ入れる事故を防ぎつつ、論理パス再解決に頼らないため NFC/NFD 双子フォルダー削除も壊しません。
- **モード切替時の安全なドレイン**：標準モードと仮想 USB ドライブ モードを切り替える際は、`CloudFilesProvider.HasUnsentFiles`（ローカル未送信ファイルの有無）と `VaultFilesInUse`（他アプリが開いているファイルや実行中転送の有無）を検査し、既存プロバイダーの安全な停止・sync root 解除完了を待ってから旧同期フォルダーの遅延クリーンアップと切替を完了します。
- **v1.1.12 のデータ保護・CLI 専用モード・更新 UX 強化**：
  - **保管庫ごとの CLI・自動バックアップ専用モード（`VaultProfile.CliMode`・`Program.cs`）**：既定 OFF（個人保管庫の CLI/AI アクセスを拒否）。ON にした保管庫は `RunVaultBridgeAsync` で Cloud Files / Dokan のどちらもマウントせず（旧 SyncRoot は自動非表示化）、DPAPI 自動解錠鍵で `CryptDrive.exe ls / put / get / mv / rm` を実行し、`finally` で鍵バッファを即ゼロ消去します。
  - **2 端末同時編集・削除競合・255 文字境界・USN 検証**：`DriveVaultStorage.cs` / `NativeVault.cs` / `DriveApi.cs` に `revisions.list` 競合コピー退避・空フォルダー削除後 `UntrashAsync` 救済・HTTP `429`/`5xx` 再試行前 `beforeRetry` 版番再検証を追加。`CloudSyncRules.cs` / `TransferQueue.cs` / `app.manifest` で 255 UTF-16 文字・サロゲートペア安全クランプと `longPathAware` を実装。`CloudFilesProvider.cs` で `CfGetPlaceholderInfo` 実 NTFS `USN` 比較と版番固定 `FetchDataAsync`、`DokanUsbDriveProvider.cs` で `RamCommitting` 計上・`RecordSaveFailureAndNotify`・無条件 `boundSourceObjectId` 検証を実装。
  - **Windows Update 風インライン更新（`StorePackageUpdater.cs` / `WinRt.cs` / `CryptDriveWindow.Store.cs`）**：56px 固定高バナー・48 バイト `StorePackageUpdateStatus` ライブ進捗・`IStoreContext3` サイレント適用を実装。

---

## 2. Cryptomator Vault Format 8 互換のエンジン

`Crypto/` と `Vault/` は、Cryptomator の保管庫形式 8、暗号の組み合わせ（`cipherCombo`）`SIV_GCM` を C# で実装したものです。Cryptomator 本体もそのライブラリも使いません。

### 2.1 保管庫のファイル配置

```text
<保管庫フォルダー>/
├── vault.cryptomator                 JWT (HS256): {"format":8,"shorteningThreshold":220,"jti":…,"cipherCombo":"SIV_GCM"}
├── masterkey.cryptomator             scrypt + AES Key Wrap で包んだ 2 本の 256 ビット鍵
├── masterkey.cryptomator.XXXXXXXX.bkup   パスワード変更前の鍵ファイルの控え
└── d/
    └── XX/                           ディレクトリ ID のハッシュの先頭 2 文字
        └── YYYYYYYYYYYYYYYYYYYYYYYYYYYYYY/   残りの 30 文字（Base32）
            ├── dirid.c9r             このディレクトリの ID（暗号化済み。復旧用）
            ├── <暗号化名>.c9r        ファイル（中身そのもの）
            ├── <暗号化名>.c9r/       サブディレクトリ
            │   └── dir.c9r           サブディレクトリの ID（平文の UUID）
            └── <SHA-1>.c9s/          長い名前のエントリ
                ├── name.c9s          元の暗号化名（.c9r 付き）
                └── contents.c9r | dir.c9r
```

| 要素 | 実装 |
| --- | --- |
| ディレクトリ ID | ルートは `""`。それ以外は作成時の `Guid.NewGuid().ToString()` |
| `d/XX/YYYY…` | `Base32(SHA1(AES-SIV(dirId)))`（`CryptomatorVaultCreator.HashDirectoryId`）。32 文字を 2 + 30 に分ける |
| ファイル名 | UTF-8（NFC）の名前を AES-SIV で暗号化。**関連データは親ディレクトリの ID**。Base64URL（パディングあり）+ `.c9r` |
| 長い名前 | `.c9r` を含めて `ShorteningThreshold = 220` 文字を超えたら、`Base64URL(SHA1(暗号化名)) + ".c9s"` のフォルダーにする |
| マスターキー | scrypt（`ScryptCost = 1 << 15`、`ScryptBlockSize = 8`、p = 1）で作った KEK による AES Key Wrap（RFC 3394） |
| `vault.cryptomator` | `encKey‖macKey` を鍵にした HMAC-SHA256 の JWT |

AES-SIV（RFC 5297）は、CMAC（RFC 4493）と CTR を組み合わせて自前で実装しています。CMAC には `macKey`、CTR には `encKey` を使います。scrypt（RFC 7914）と AES Key Wrap（RFC 3394）も自前の実装です。

`tests/CryptDrive.Tests/CryptomatorVaultCreatorTests.cs` は、scrypt、AES Key Wrap、CMAC、AES-SIV、Base32 が、それぞれの RFC のテスト ベクターと一致することを確かめています。

開く側の安全策もあります。

- 鍵ファイルの scrypt パラメーターは、N·r が 2^20·8（約 1 GiB のメモリー）までのものだけを受け付けます（`MaxScryptCost`）。
- 復号した名前が Windows の名前の規則に合わないエントリは無視します（`NativeVault.IsSafeName`）。`/`、`\`、`:`、`*?"<>|`、制御文字を含むもの、`.`、`..`、末尾がドットか空白のもの、予約デバイス名（`CON`、`PRN`、`AUX`、`NUL`、`COM1`〜`COM9`、`LPT1`〜`LPT9`。拡張子付きも）、拡張子の偽装に使われる双方向制御文字（U+202A〜U+202E、U+2066〜U+2069、U+200E、U+200F、U+061C）を含むものです。
- 長い名前の `.c9s` フォルダーは、その名前が中の `name.c9s` の SHA-1 の Base64URL と一致するときだけ読みます。壊れた `name.c9s`（短すぎる、形式が違う）があっても、そのエントリだけを飛ばし、フォルダーの一覧全体は失敗しません。
- 鍵ファイルの鍵のアンラップ（RFC 3394）は、包まれた鍵がちょうど 40 バイト（8 バイトの IV と 32 バイトの鍵）のときだけ受け付けます。
- `CryptomatorFormat` を破棄すると（保管庫のロック、独自エクスプローラーを閉じたとき）、鍵をゼロで消したあとは、鍵を使うすべての操作が `ObjectDisposedException` になります（読み書きロックで、実行中の操作が終わるのを待ってから消します）。消した鍵（すべてゼロ）で暗号化・復号することはありません。独自エクスプローラーからのアップロードと「PCへ保存…」は、それぞれ専用に開いた保管庫（鍵のコピー）を持ち、終わったときに閉じます。窓を閉じても転送は続き、保管庫をロックすると、その保管庫の転送を中止して書き込みが止まってから鍵を消します。

### 2.2 中身：AES-GCM の 32 KiB チャンク

`Crypto/CryptomatorFormat.cs` の定数は次のとおりです。

| 定数 | 値 |
| --- | --- |
| `HeaderSize` | 68 バイト（12 バイトの nonce + AES-GCM(8 バイトの予約領域 + 32 バイトのファイル鍵) + 16 バイトのタグ） |
| `ChunkSize` | `32 * 1024`（平文） |
| `ChunkOverhead` | `12 + 16`（チャンクごとの nonce とタグ） |
| `SealedChunkSize` | `ChunkSize + ChunkOverhead` |

ヘッダーはマスターキーの `encKey` で、各チャンクはファイルごとにランダムな 256 ビット鍵で暗号化します。チャンクの関連データは「チャンク番号（8 バイト、ビッグエンディアン）‖ ヘッダーの nonce」です。このため、チャンクの順番を入れ替えたり、別のファイルのチャンクと差し替えたりすると、認証で失敗します。

暗号文のサイズは、平文のサイズから決まります。

```text
ciphertext = 68 + ⌊n / 32768⌋ × 32796 + (n mod 32768 > 0 ? n mod 32768 + 28 : 0)
```

`TryCleartextSize` は、この式で作れないサイズ（ヘッダーより短い、最後のチャンクに中身がない）を「切り詰められたか壊れたファイル」として拒否します。短いファイルとして黙って読むことはしません。一覧に出すときは、Cryptomator と同じく 0 バイトとして表示します（`ListedSize`）。

### 2.3 巨大なフォルダーの移動で、中身が 1 バイトも動かない理由

フォルダーの中身は、そのフォルダーの「パス」ではなく「ディレクトリ ID」の下にあります（`d/<hash(dirId)>`）。エントリの名前は、親の ID を関連データにして暗号化されています。

そのため `NativeVault.MoveAsync` が書き換えるのは、移動するエントリ 1 つだけです。

1. 新しい親の ID で、新しい名前を暗号化する（`Node(newParentId, newName)`）。
2. ストレージ上で、古いエントリ（`<旧暗号化名>.c9r` のフォルダーやファイル）を新しい場所・名前へ移す（`IVaultStorage.MoveAsync`）。
3. 名前の長さが `.c9r` と `.c9s` の境目をまたぐときだけ、`name.c9s` を書く、消す、または `contents.c9r` を移し替える。

```text
移動前  d/AB/CDEF…/<enc("Photos", parentId=P1)>.c9r/dir.c9r  →  "7f3e…" (ID)
移動後  d/GH/IJKL…/<enc("Photos", parentId=P2)>.c9r/dir.c9r  →  "7f3e…" (同じ ID)

d/<hash("7f3e…")>/ 以下（中のファイルとサブフォルダーすべて）は、そのまま
```

Google ドライブでは、手順 2 は `PATCH files/{id}?addParents=…&removeParents=…`（名前を変えるときは本文に `name`）の 1 リクエストです（`DriveApi.UpdateAsync`）。中のファイルが何 GB あっても、読み出しもアップロードも起きません。ファイル 1 つの移動でも同じで、中身の暗号文は名前やパスに縛られていないので、`.c9r` ファイルを付け替えるだけです。

### 2.4 ランダム アクセスの復号（`Vault/NativeVault.Reads.cs`）

すべての読み取り（エクスプローラーの hydration、PC への保存）は `ReadRangeAsync(path, offset, destination)` を通ります。

1. `CryptomatorFormat.CiphertextRange` が、平文の範囲 `[offset, offset+count)` を、それを含むチャンクの暗号文の範囲 `[From, To)` に変えます。
2. その範囲を、1 回の Range リクエストで取得します。最初のチャンクを読むときにファイル鍵がまだないなら、範囲を 0 から始めて、68 バイトのヘッダーも同じリクエストで取得します。
3. `CryptomatorFormat.DecryptChunks` がチャンクを認証・復号し、最初のチャンクの途中から必要な分だけを書き出します。GCM のタグはチャンク全体にかかるので、一部だけほしいチャンクも全体を復号してから切り出します。

ファイル鍵（`FileKey`）は、`FileVersion(CipherPath, CipherSize, Revision, Shareable)`（暗号文パス・暗号文サイズ・セッションのリビジョン・共有可否。更新日時はキーに含めない）ごとに `MaxFileKeys = 256` 個までキャッシュします。ヘッダーの復号はファイルの版ごとに 1 回で済みます。`AesGcm` のインスタンスは `System.Threading.Lock` 保護の `Stack<AesGcm>` でスレッドごとに貸し出します。

順番に読み進める呼び出し元には、先読みのウィンドウ（`ReadStream`）を 1 つずつ用意します。

| 定数 | 値 | 役割 |
| --- | --- | --- |
| `MinRequestBytes` | 1 MiB | 最初のリクエストの大きさ。ランダムな読み取りはこれを超えない |
| `MaxRequestBytes` | 8 MiB | 読み進めるあいだ、リクエストは 2 倍ずつ大きくなり、ここで止まる |
| `MaxAheadBytes` | 16 MiB | 先読みする量の上限 |
| `MaxStreams` | 8 | 2 回以上連続で読まれた順読みストリーム（`ReadOn == true`）の保持上限 |
| `MaxSingleReadStreams` | 32 | 単発読みストリーム（`ReadOn == false`）の別枠上限（小ファイルの大量オープンで動画再生等の順読み先読みを追い出さない） |
| `MaxIdleStreamsPerFile` | 2 | 同一ファイルの待機中（`Busy == 0`）ウィンドウの保持上限（ヘッダー＋末尾シーク等で旧位置の先読みを即破棄せず 3 本目以降で古い方から破棄） |
| `StreamIdle` | 20 秒 | 読み取りが止まった呼び出し元の先読みを捨てるまでの時間（`DropIdleReadAhead()` で定期解放） |

2 回以上連続で読まれた順読みストリームと単発読みストリームを別枠で管理し、同一ファイルでも最新 2 本までの待機ウィンドウを保持します。3 本目以降の別位置シークや `StreamIdle` 超過時に古い先読みを取り消して帯域・メモリを空けます。

---

## 3. 自前の Google Drive API v3 クライアント

`Google/DriveApi.cs` は、`HttpClient`（`SocketsHttpHandler`）の上に、CryptDrive が使う Drive API v3 の部分だけを書いたクライアントです。Google の SDK は参照していません（`CryptDrive.csproj` の `PackageReference` は Vanara と DokanNet だけです）。

自前にしたことで、次のことを呼び出し元の形に合わせて書けています。

- `ReadAsync(id, offset, destination)`：`alt=media` と `Range` ヘッダーによる部分取得（2.4 のチャンク単位の読み取り）
- `UploadAsync(…, long length, …, Func<Stream, Task> write, …)`：書き込み側がストリームを受け取る形のアップロード
- `UpdateAsync`：`addParents` / `removeParents` による移動（2.3）
- 再試行とオフラインの判定を、リクエストごとに細かく制御すること

### 3.1 一時ファイルを作らないアップロード

`NativeVault.WriteAsync` は、平文の長さから `CryptomatorFormat.CiphertextSize` で暗号文の長さを先に計算します。そして、暗号化の処理（`EncryptAsync`）を、アップロード先のストリームへ直接書かせます。

```text
平文 Stream ──EncryptAsync──▶ ChunkedUploadStream (16 MiB のバッファー) ──PUT──▶ Google
                               ↑ 長さは CiphertextSize(n) で事前に分かっている
```

| サイズ | 方式 |
| --- | --- |
| `SmallUpload = 5 MiB` 以下 | `uploadType=multipart` の 1 リクエスト（メモリー上で組み立てる） |
| それより大きい | `uploadType=resumable`。開始リクエストで `X-Upload-Content-Length` に暗号文の長さを送る |

resumable アップロードでは `ChunkedUploadStream` が `UploadChunk = 16 * 1024 * 1024` バイトのバッファーを 1 つ持ちます（Google が求める 256 KiB の倍数）。バッファーがいっぱいになるたびに、`Content-Range: bytes a-b/total` 付きの `PUT` で送ります。最後のチャンクは `CompleteAsync` が送るので、最後のリクエストは必ずファイルの終わりを含みます。

`PutChunkAsync` は、次のように応答を扱います。

- **`308`（Resume Incomplete）**：応答の `Range: bytes=0-N` から、Google が受け取った量を読みます。チャンクの一部しか受け取られていなければ、残りを送り直します。これは失敗として数えません。
- **接続が切れた、または混雑の応答**：待ってから、`Content-Range: bytes */total` の空の `PUT`（`ResumeAsync`）で、受け取り済みの位置を問い合わせ、そこから続けます。
- **取り消し**：アップロード セッションに `DELETE` を送り、途中のアップロードを Google 側で破棄します（`CancelUploadAsync`）。

ディスクには平文も暗号文も書きません。resumable アップロードでメモリーに持つのは、主に 16 MiB の送信バッファーと、1 チャンク分（32 KiB）の暗号化の作業領域です。

### 3.2 再試行（指数バックオフ）

混雑とみなす応答（`Busy`）は、`429`、`500`、`502`、`503`、`504`、そして本文に `rateLimitExceeded` を含む `403` です。待ち時間は次の式で決まります。

```csharp
Math.Min(32000, RetryDelay.TotalMilliseconds * Math.Pow(2, attempt)) + Random.Shared.Next((int)RetryDelay.TotalMilliseconds + 1)
// RetryDelay = 500 ms → 0.5 s, 1 s, 2 s, … 上限 32 s、それぞれに 0〜500 ms のジッターを足す
```

`SendAsync` は、混雑の応答なら最大 6 回、接続エラーやタイムアウトなら最大 5 回まで再試行します。`uploadLimitExceeded`、`storageQuotaExceeded`、`dailyLimitExceeded` は待っても解消しないので、再試行せず `DriveLimitException` にします。この例外は、次に試すまでの待ち時間（`WaitBeforeRetry`）を持っています。

### 3.3 オフラインの判定

`NetworkInterface.GetIsNetworkAvailable()` は使いません。コードのコメントによると、Tailscale や WireGuard などの VPN があると、Google に届くのに Windows が「ネットワークなし」と答えることがあるためです。リクエストは毎回、実際に送ります。

その代わりに、短いサーキット ブレーカーを置いています。

1. 接続が実際に失敗し、その原因の `SocketException` が `HostNotFound`、`TryAgain`、`NetworkUnreachable`、`NetworkDown` のどれかだったら、`_offlineUntil = now + 5 秒` にします（`OfflineFor`）。
2. その 5 秒のあいだ、すべてのリクエストは送る前に `IOException`（「インターネットにつながっていないため…」）で失敗します（`ThrowIfRecentlyOffline`）。オフラインでオンライン専用のファイルを開くと、再試行を待たずにすぐエラーになります。
3. `NetworkChange.NetworkAvailabilityChanged` で「利用可能」が届いたら、5 秒を待たずに解除します。

### 3.4 そのほか

- **変更の取得**：`changes/startPageToken` と `changes?pageToken=…` で、ほかの端末での変更を追います。`DriveVaultStorage` は、読み終えた位置のトークンを `%LOCALAPPDATA%\CryptDrive\changes\<sha256_lower(アカウント識別子 + "\n" + rootId)>.txt`（1 行目にアカウント識別子、2 行目にページ トークン。単一ルート時は `SHA256(rootId)` 小文字 16 進、生の `<rootId>.txt` は旧版からの移行入力のみ）に保存します。再起動のあとは、そのあいだの変更だけを見ます。
- **同じ名前の重複**：Google ドライブは、1 つのフォルダーに同じ名前のアイテムを複数置けます。`DriveVaultStorage` は最新のものを保管庫のエントリとして扱い、移動（`MoveCoreAsync`）では同名の重複フォルダーを一緒に移し（コミット時に `SameFolderSet` で集合一致を検証）、検証済みの同内容の冗長ファイルコピーはごみ箱へ送り、内容の異なる競合ファイル（rival）はそのまま触らず残します（別名で表示）。削除・置き換え時は対象と検証済み同内容重複をごみ箱へ送ります。
- **ログイン**：`GoogleAuth` は、`127.0.0.1` の空いているポートで待ち受けるループバックのリダイレクトと PKCE（`code_challenge_method=S256`）を使います。認証完了後は GitHub Pages 上の静的完了ページ（`auth-complete.html`）の到達性をユーザー情報なしの `GET` で確認し、到達可能なら `#` フラグメントで言語・表示用メールアドレスのみを渡してリダイレクトします（到達できない場合はローカル HTML ページを表示）。トークンは DPAPI で暗号化して `%LOCALAPPDATA%\CryptDrive\google-accounts\<キー>.bin` に保存します。

---

## 4. 資格情報と Win32 / DWM の細部

### 4.1 自動解錠の鍵：DPAPI + `CredWriteW`

「このPCで自動解錠する」をオンにすると、保管庫の 64 バイトの鍵を、二重に包んで保管します（`VaultKeys.Remember`）。

1. **DPAPI**：`CryptProtectData` で暗号化します（`Crypto/DataProtection.cs`）。フラグは `0x1`（`CRYPTPROTECT_UI_FORBIDDEN`）、追加のエントロピーは保管庫の ID です。復号できるのは、同じ Windows ユーザーだけです。
2. **資格情報マネージャー**：`CredWriteW`（`Crypto/WindowsCredentials.cs`）で保存します。種類は `CRED_TYPE_GENERIC`、永続性は `CRED_PERSIST_LOCAL_MACHINE` です。コメントによると、このユーザー・この PC だけに保存され、ローミングしません。ターゲット名は `CryptDrive: <保管庫の名前>`（一覧で、どの保管庫の鍵か分かるように）で、ユーザー名の欄にも保管庫の名前が入ります。どの保管庫の鍵かは名前ではなく、保管庫の ID をエントロピーにして復号できるかで見分けます。このため、同じ名前の保管庫が 2 つあっても（2 つ目は `CryptDrive: <名前> (<ID の先頭 6 桁>)`）、保管庫の名前を変えても、鍵を取り違えません。名前を変えたとき（`VaultKeys.Rename`）と、以前の版の `CryptDrive:Vault:<vault id>` を読んだときは、`CryptDrive: <保管庫の名前>` に付け替えます。

`CRED_MAX_CREDENTIAL_BLOB_SIZE`（`5 * 512` バイト）を超える値は、書き込む前に拒否します。P/Invoke に渡したアンマネージドのバッファーは、解放する前にゼロで埋めます。`ForgetAll` は `CredEnumerateW("CryptDrive*")` で見つかったもののうち、`CryptDrive: ` と `CryptDrive:Vault:` で始まるものだけを削除します（ほかの資格情報には触れません）。

「全般」ページの「資格情報マネージャーを開く」ボタンは、コントロール パネルを「Windows 資格情報」のページで直接開きます（鍵はこのPCのすべての保管庫のものなので、保管庫のカードではなく「全般」に置いています）。

```csharp
Process.Start(new ProcessStartInfo("control.exe",
    "/name Microsoft.CredentialManager /page ?SelectedVault=CredmanVault") { UseShellExecute = true });
```

`/page` を付けないと、最初のページ（「Web 資格情報」）が開きます。起動に失敗したときは、`/page` なしで開き直します。

### 4.1b 解錠を速くする：解錠用ファイルのローカル キャッシュ（DPAPI）

Google ドライブの保管庫を解錠するたびに `masterkey.cryptomator` と `vault.cryptomator` を Drive から読むと、パスワードを入れてから開くまでに数秒かかります。そこで `VaultKeys` は、この 2 つのファイルのコピーをこの PC に保存し、解錠ではまずそのコピーで照合します（約 0.1 秒）。

- 場所は `%LOCALAPPDATA%\CryptDrive\vault-meta\<保管庫の場所の SHA-256>.<ファイル名>.bin`。ファイル名に保管庫の名前も ID も出しません。
- 中身は DPAPI（`Crypto/DataProtection.cs`。このユーザーだけ）で暗号化し、エントロピーには保管庫の場所とファイル名を入れます（その保管庫・そのファイルでしか開けません）。保存しているのは鍵ではなく、パスワードがなければ開けない `masterkey.cryptomator` そのものです。
- 別の PC でパスワードを変えたなどで照合に失敗したときは、Drive から本物を読み直して照合し直します。照合に成功したときも、背景で本物と同じかを確かめ、違えば置き換えます。
- 一覧から削除・保管庫の削除では、その保管庫の分を消します（`VaultKeys.ForgetCachedFiles`）。

### 4.2 WPF の Fluent テーマとタイトル バー

- **テーマ**：`Application.ThemeMode = AppTheme.Start(設定)`（`Windows/TrayApplication.cs`）で、WPF の Fluent テーマを使います。「全般」の「外観（テーマ）」が「自動」なら Windows のライト / ダークに合わせ（`ThemeMode.System`）、「ライト」「ダーク」なら固定します。選び直すと `AppTheme.Use` が再起動なしで全部の窓に反映します。
- **OS のタイトル バーを消す**：`ModernChrome.Apply`（`Upload/ModernChrome.cs`）は `WindowChrome` を次のように設定します。
  - `GlassFrameThickness = 0`、`UseAeroCaptionButtons = false`。コメントによると、ガラスを `-1` にすると、DWM が自前のキャプション ボタンの下に OS のボタンも描いてしまうためです。
  - `CaptionHeight` は既定で 36。最大化したときは、隠れた枠の幅（`SM_CXFRAME` + `SM_CXPADDEDBORDER` など）だけ内側に余白を入れます。
- **タイトル バーのタブ**：CryptDrive のエクスプローラー（`Explorer/VaultExplorerWindow.cs`）は、`TabStripHeight = 42` をキャプションの高さにします。タブ、`+`、ウィンドウを動かすための空き領域、キャプション ボタンを 1 行に並べます。クリックを受けるボタンには `WindowChrome.SetIsHitTestVisibleInChrome` を付けています。

### 4.3 単色の背景と角の丸み（Mica は使わない）

`SourceInitialized` で、`DwmSetWindowAttribute` を呼びます（`ModernChrome.UseMica`。名前は呼び出し元の互換のために残していますが、Mica は使いません）。

| 属性 | 値 | 効果 |
| --- | --- | --- |
| `DWMWA_USE_IMMERSIVE_DARK_MODE` (20) | CryptDrive の外観がダークなら 1 | 枠をダークにする |
| `DWMWA_SYSTEMBACKDROP_TYPE` (38) | `DWMSBT_NONE` (1) | 背景の素材なし（Mica を使わない） |
| `DWMWA_WINDOW_CORNER_PREFERENCE` (33) | `DWMWCP_ROUND` / `DWMWCP_ROUNDSMALL` | 角を丸める |

窓の背景は `ModernChrome.UseSolidBackground` で、Fluent の中間色の単色（ダーク `#202020`／ライト `#F3F3F3`）に塗ります。以前は Mica を使っていましたが、壁紙の色（緑・青）が窓やダイアログに透けて見えたので廃止しました。

Windows 10 は枠の属性を無視します。DLL や関数が見つからないとき（`EntryPointNotFoundException` / `DllNotFoundException`）は、何もせずに進みます。

開くときの大きさは、窓がある（開く）モニターの作業領域（タスク バーを除く）に、上下左右 16 DIP（入らなければ 8 DIP まで）の余白を取って収めます（`CryptDriveWindow.FitToScreen`。設定の窓は 980 × 660）。再表示・別のモニターへの移動・DPI や解像度の変更のたびにも、`ModernChrome.KeepOnScreen` が大きさと位置を作業領域の中に収め直します。

### 4.4 独自エクスプローラー（`Explorer/`）：WinUI 3 / Fluent 2 のデザイン仕様と寸法データに基づく設計

CryptDrive のエクスプローラー（`Explorer/VaultExplorerWindow.cs`）は、クラウド上の保管庫を直接一覧・操作する WPF のウィンドウです。見た目と操作は Windows 11 のエクスプローラーに合わせていますが、中身はすべて CryptDrive が C# で書いたものです。

**設計方針と権利面**

- OS のバイナリ、リソース（画像やアイコンの抜き出し）、他社のソースコードは複製・流用していません。Windows の機能は、公開されている API を呼び出して使うだけです。
- 見た目の土台は、Microsoft が `.NET 10` の WPF に公式に含めている **Fluent テーマ**（Fluent Design System に沿ったもの、MIT License）です。`Application.ThemeMode`（4.2）で有効にし、Windows 11 Fluent 2 のダーク／ライト階層コントラストに合わせて `ApplyThemeResources` が 5 ゾーンのフリーズ済みブラシ（Row 0 タブ帯 `#202022`/`#EBEEF3`、Row 1 アクティブタブ＋アドレス帯 `#2B2B2E`/`#FFFFFF`、Row 2 コマンドバー `#232326`/`#F6F8FB`、Row 3 ナビゲーションペイン `#1F1F22`/`#F3F5F9`＋ファイル一覧キャンバス `#191919`/`#FFFFFF`、Row 4 ステータスバー `#212124`/`#F3F5F9`）を動的リソースとして適用します。
- 部品の形と動き（タイトル バーのタブ、コマンド バー、アドレス バー）は、Microsoft が公開している WinUI 3（`microsoft-ui-xaml` の `TabView` / `CommandBar` など）のデザイン仕様と、Windows 11 のエクスプローラーで確かめた寸法・操作をもとに、ゼロから組み立てています。WinUI 3 のコードやテンプレートは取り込んでいません（ボタンのテンプレートなどは、コード内の短い XAML で CryptDrive が書いたものです）。

**寸法と UI の対応**

値はすべて `Explorer/VaultExplorerWindow.cs` の定数・設定値です。

| 部分 | 実装 |
| --- | --- |
| タイトル バーのタブ帯 | 行の高さ `TabStripHeight = 42`。この値を `ModernChrome.Apply(…, captionHeight: TabStripHeight)` に渡し、タブ帯全体をキャプション（ウィンドウを動かせる領域）にします。並びは左から、タブ、`+`（新しいタブ、32 × 32）、空き領域、キャプション ボタン |
| タブ | 高さ `34`、上の角だけ丸める（`CornerRadius(8, 8, 0, 0)`）、間隔 `2`。幅は `+`・ドラッグ領域・キャプション ボタンを除いた幅をタブの数で等分し、`100`〜`240` に収める（`MinTabWidth`・`MaxTabWidth`）。`100` でも入らなければ横スクロール（両端の「前のタブを表示」「次のタブを表示」とホイール）。選ばれたタブは下のアドレス帯（`CryptDriveAddressLayerBrush`）と同じ色でつながり、ほかのタブはポインターを乗せたときだけ薄く色が付きます。閉じるボタンは 24 × 24 |
| タブの操作 | 中クリックで閉じる。右クリックで「新しいタブ」「タブを複製」「タブを閉じる」「他のタブを閉じる」。一覧のフォルダーの右クリックに「新しいタブで開く」。`Ctrl+T`（新しいタブ）、`Ctrl+W`（閉じる）、`Ctrl+Tab` / `Ctrl+Shift+Tab`（次 / 前のタブ）。タブへのドロップは、そのタブが表示しているフォルダーへ入れます。タブのボタン類には `WindowChrome.SetIsHitTestVisibleInChrome` を付け、キャプションの中でもクリックを受けます |
| アドレス バー | 高さ `32`、角の丸み `4`、枠 `1`。表示は「[アイコン] › 保管庫の名前 › フォルダー › …」のパンくず（区切りの `›` は Segoe Fluent Icons のグリフ）。各階層は高さ 26 のボタンで、クリックでその階層へ移動し、ドラッグしたファイルやフォルダーをそこへドロップできます。パンくず以外の空いた部分をクリックするか、`Ctrl+L` / `Alt+D` で、パスを直接入力する欄に切り替わります（`Esc` で戻る）。入力欄には Windows での実際の場所（保管庫のエクスプローラー用フォルダー `%USERPROFILE%\CryptDrive\<保管庫>\…`。`WindowsPathOf`）を出すので、コピーしてほかのアプリに貼れます。入力は実際の場所と「保管庫名\フォルダー」の両方を受け付けます（`ResolveTypedPath`） |
| 検索ボックス | 幅 `240` で固定（フォルダー名が長くても広がらない。案内の「（場所）の検索」は `…` で省略）、高さ `32`、右端は窓の端から `10`（⚙ とそろう）。右端に虫眼鏡。`Ctrl+F`。いま開いているフォルダーとその中のすべてのフォルダーを名前で検索します（入力が `120` ms 止まってから UI の外で、保管庫の名前の索引を引く。結果の右クリックに「ファイルの場所を開く」） |
| コマンド バー | 左から「新規作成 ▾」（`+` はアクセント色）、切り取り・コピー・貼り付け・名前の変更・削除（アイコンのみ、名前はツールチップと読み上げ用の名前に入れる）、「PCへ保存…」、「並べ替え ▾」、「表示 ▾」。グループの間は幅 `1`・高さ `24` の区切り線。各ボタンは高さ `34`、最小幅 `38`、角の丸み `4`、ふだんは背景なしでポインターを乗せたときだけ色が付きます。右端に「エクスプローラーで開く」（アイコンと文字。いま開いているフォルダーを、途中の階層のプレースホルダーを上から順に用意してから Windows のエクスプローラーで開く。ロック中は押せない）と ⚙（ログイン中で保管庫を表示していれば「この保管庫の設定を開く」＝設定ウィンドウの「保管庫」ページにその保管庫の設定を重ねる。それ以外は「アプリの設定を開く」、Google にログインしていなければ「アカウント」ページ）。バー全体の上下に `1px` の線（`BorderThickness(0, 1, 0, 1)`） |
| 表示 ▾ | Windows 11 と同じ 7 つの表示（特大アイコン・大アイコン・中アイコン・小アイコン・一覧・詳細・並べて表示、`Ctrl+Shift+1`〜`7`。使用中の前に小さな点 `•`）と、「表示 ›」の ナビゲーション ウィンドウ・コンパクト ビュー・項目チェック ボックス・ファイル名拡張子・隠しファイル。選ぶとすぐ `settings.json`（`ExplorerViewMode`・`ExplorerNavigationPane`・`ExplorerCompactView`・`ExplorerItemCheckBoxes`・`ExplorerFileExtensions`・`ExplorerHiddenItems`）に保存します。一覧の上の `Ctrl`＋ホイールで表示を1段ずつ切り替えます。「並べ替え ▾」も使用中の項目に `•`。ステータス バーの右端にも「詳細」「大アイコン」の切り替えボタン（表示中の方が点灯） |
| 一覧の列 | 詳細表示は 名前／状態／更新日時／種類／サイズ。各列に Windows と同じ最小幅があり、列の並べ替えのドラッグはしません。「状態」は Windows 11 と同じアイコン（青い雲の輪郭＝オンラインのみ、緑の丸にチェック＝このデバイス上で利用可能、緑の円に白いチェック＝常に保持、同期の矢印＝アップロード中）で、エクスプローラー用フォルダーのファイル属性だけを背景で読みます（ダウンロードはしません） |
| 左右のペイン・範囲選択 | 左のフォルダー ツリーは幅 `230`（最小 `150`・窓の半分まで）。Windows 11 のナビゲーション ウィンドウと同じく自動では展開せず、利用者が「›」かダブルクリックで開いたノードだけを開きます。行は専用のテンプレート（`TreeItemStyle`）で、光るのは選んだ行（アクセント色系の面と左の 3×16 のアクセント色の印）とマウスの下の行だけ。「›」は 20×20 の固定の場所にあり、サブフォルダーが無いときだけ隠します。横スクロールはせず、長い名前は `…` で切ります。右クリックは「新しいタブで開く」「新しいウィンドウで開く」だけ（保管庫ルートでは「名前を変更する…」も表示）。一覧で選んだ項目は角丸 4 の面＋薄い枠で、左の青い縦線は出しません。見たフォルダーの一覧は覚えておき、戻ったときはすぐ描いてから裏で読み直します。一覧との間には 3 列（左 3 DIP `NavPaneBrush`・中央 1 DIP `PaneDividerBrush`・右 3 DIP `ContentBrush`）の背景 `_treeDivider` を引き、その上に幅 7 の透明な `GridSplitter` を重ねて、境目がピクセル単位でぴったり揃うようにしています。一覧の列見出しの高さは `32`。また、`ExplorerItemCheckBoxes` がオン（または `Ctrl` 押下中）のラバーバンド範囲選択（`BeginBandState` / `SelectInBand` / `FinishBandSelection`）は、ドラッグ開始前の選択を保持しつつ追加選択し、ドラッグ中に矩形が縮んだ項目は選択解除します（ドラッグせず空白をクリックした場合は `Ctrl` 非押下なら全解除） |

**アイコンと種類名**

- 画像ファイルとして同梱しているのは CryptDrive 自身のアプリ アイコン（`Assets/*.ico`）だけです。ボタンや区切りなどの UI のグリフは、Windows に入っているフォント `Segoe Fluent Icons`（無い環境では `Segoe MDL2 Assets`）の文字で描きます（`CryptDriveWindow.IconFont`）。
- ファイルとフォルダーのアイコンと種類名（「テキスト ドキュメント」など）は、`Explorer/ShellIcons.cs` が `shell32.dll` の `SHGetFileInfo` で Windows から受け取ります。フラグは `SHGFI_ICON | SHGFI_SMALLICON | SHGFI_TYPENAME | SHGFI_USEFILEATTRIBUTES` です。`SHGFI_USEFILEATTRIBUTES` を付けると、実際のファイルを開かずに拡張子だけで調べるので、ディスクにもクラウドにもアクセスしません。結果は拡張子ごと（大文字と小文字を区別しない）に `ConcurrentDictionary` にキャッシュし、1 つの拡張子につき 1 回だけ問い合わせます。受け取った `HICON` は `BitmapSource` に変換して `Freeze` し、すぐに `DestroyIcon` で解放します。

**タスク バーの分離**

- **タスク バーのボタンを分ける**：設定ウィンドウとエクスプローラーは同じプロセスで動くため、何もしないと Windows は 1 つのタスク バー ボタンにまとめます。`Upload/WindowIdentity.cs` は、`SHGetPropertyStoreForWindow` で得たウィンドウのプロパティ ストアに `PKEY_AppUserModel_ID` を書き込み、エクスプローラー（`hinatamaxxx.CryptDrive.Explorer`、転送ウィンドウも同じ）と設定（`hinatamaxxx.CryptDrive.Settings`）を別々のボタンにします。

**転送進捗ウィンドウ（`Windows/TransferStatusWindow.cs`）と OS 標準の転送保護**

独自エクスプローラーで始めたアップロード・「PCへ保存…」・オンラインファイルのダウンロード・保管庫の中の移動・コピー・削除の進み具合は、CryptDrive 自身の WPF の窓 `TransferStatusWindow` に、Windows 11 のエクスプローラーの転送ウィンドウと同じ構成で出します（`NativeTransferProgress.Show` が UI スレッドで開きます）。

- タイトルは「42% 完了」（数えている間は「コピーの準備中…」／「移動の準備中…」／「削除の準備中…」、一時停止中は「一時停止中 - 42% 完了」、複数なら「2 件の操作を実行中 - 42% 完了」）。転送ごとの欄に「n 個の項目をコピー中: 元 から 先」（移動は「…を移動中…」。フォルダー名はアクセント色）、⏸／▶（一時停止／再開）、✕（中止）、直近 1 分の速度グラフ（P95 基準の縦軸スケーリング、一時停止・スキップ時のスパイク防止）、60fps 滑らかプログレスバー、名前・残り時間・残りの項目。左下の「詳細情報の非表示」で細いバーだけにできます。
- 保管庫の中の移動・コピー・削除は `TransferKind.Move`／`Copy`／`Delete` のジョブで、アップロードの順番待ちに並ばず進みます（Google ドライブ上の付け替え・`files.copy`・ごみ箱移動なので 0 バイト）。削除は非楽観的に実行し、フォルダー削除は子ファイル・サブフォルダーを事前に列挙して 1 件ずつクラウド削除が完了するごとに進捗を報告して UI から除去し、子項目間のキャンセルを受け付けつつ、空フォルダー本体の削除は原子的（`CancellationToken.None`）に完了します。
- 一時停止は、次のチャンクを読む前に止まり、再開でその続きから送ります（止まっている間も中止とロックはすぐ効きます）。
- 同時に動いている転送は 1 つの窓にまとめ、最後の転送が終わると窓は自分で閉じます。所有者のない窓なので、独自エクスプローラーを閉じても閉じず、転送も止まりません。
- アイコンとタスク バーのボタンは独自エクスプローラーと同じ（`WindowIdentity.Explorer`）で、ボタンに全体の進捗（一時停止中は黄）を出します。
- Windows の `CLSID_ProgressDialog`（`IOperationsProgressDialog`）は使いません。explorer.exe 以外のプロセスが作ると、Windows 11 でも Windows 7 風の古い見た目（速度グラフ・一時停止・ダーク モードなし）になり、タスク バーにも余分なボタンが増えるためです。
- **OS 標準の転送安全保護（3 種のガード）**:
  - **スリープ抑止（`Windows/TransferPowerGuard.cs`）**: 非一時停止のアクティブな転送、標準モードの実データ送受信（`CloudFilesProvider.IsActivelyMovingData`。なお `CloudFilesProvider.IsTransferring` には再試行待ちキュー `_retryUploads` とバックグラウンド保持照合 `_keptQueued` / `_keptChecking` も含まれるが、スリープ抑止には含めない）、または仮想 USB ドライブの書き込み・コミット中（`DokanUsbDriveProvider.AnyActivelyMovingData`）の間だけ、UI スレッドで Win32 `SetThreadExecutionState(ES_CONTINUOUS | ES_SYSTEM_REQUIRED)` を維持して PC の自動スリープを防ぎます（`ES_DISPLAY_REQUIRED` は立てないため画面の消灯は妨げません）。全件完了・中止・一時停止・終了時に即座に `ES_CONTINUOUS` へ戻します。
  - **空き容量の事前チェック（`Upload/FreeSpaceChecks.cs`）**: 「PCへ保存…」やオンラインファイルを開く前に標準 `System.IO.DriveInfo.AvailableFreeSpace` で保存先／`%TEMP%` の空き容量を確認し、Google ドライブへのアップロード前にはキャッシュ済みまたは最大 3 秒取得の `DriveSpace` と Cryptomator Format 8 の暗号文サイズ（`CryptomatorFormat.CiphertextSize`）を比較して容量不足を事前に通知します（UNC パス・取得失敗・容量無制限の Workspace アカウントでは誤ブロックしません）。
  - **OS シャットダウン／再起動警告（`Windows/TransferShutdownGuard.cs`）**: 未完了の転送（一時停止中を含むアクティブジョブ、`CloudFilesProvider.IsActivelyMovingData`、および `DokanUsbDriveProvider.AnyTransferring`）がある間、標準 Win32 `ShutdownBlockReasonCreate` を登録し、通常の `WM_QUERYENDSESSION`／`Application.SessionEnding` でシャットダウンをブロックして Windows 標準の警告画面に理由を表示します（`ENDSESSION_CRITICAL` 時はブロックせず即座に `EndSession()` を実行して通します）。ユーザーが「キャンセル」すれば転送は途切れず続行し、「強制的にシャットダウン」を選んだ場合（`WM_ENDSESSION` の `wParam != 0`）のみ `EndSession()` で安全に後始末を行います。

**ファイルを開く・一時ファイルの同期除外**

- ファイルは動画・音声も含めて、保管庫のエクスプローラー用フォルダーにあるプレースホルダーを既定のアプリで開きます（まだ無ければその場で作ります）。すでにこの PC 上にあるファイルはそのまま既定のアプリで開き、オンライン専用（未取得）のファイルは `CloudFilesProvider.HydrateWithProgressAsync`（`cldflt.sys` の約 60 秒コールバック制限を回避するため、一時停止が 30 秒に達した時点で `MarkAbortedForPause()` と `STATUS_CLOUD_FILE_REQUEST_CANCELED` で安全中断し、再開時は完了オフセットから再開）と `TransferStatusWindow`（「ダウンロード完了後に既定のアプリで開く」チェック付き）で進捗を示してから開きます。変更は保管庫へ戻ります。エクスプローラー用フォルダーに接続していない保管庫だけは、復号した読み取り専用のコピーを `%TEMP%\CryptDrive-open\<ランダム>\` に進捗付きで展開して開き（展開元の保管庫相対パスを記録）、独自エクスプローラーを閉じると（使用中なら次の起動で）削除します。
- どのアプリかが保管庫内のファイルを開いている間（動画再生などの読み取りハンドルを含む）は、`Windows/VaultFilesInUse.cs`（`FileHandles.Open(..., GenericRead, FileShare.None)` と共有違反時の `150 ms × 2` 再試行、Windows Restart Manager `rstrtmgr.dll` によるアプリ名特定、`OpenedFiles` の相対パス／フォルダー前方一致照合）がロック・一覧から削除・保管庫削除・削除・名前変更・上書きアップロード・ログアウト・終了を安全にブロックします。OS シェルメタデータ（`desktop.ini` / `Thumbs.db` / `ehthumbs.db` / `.DS_Store`）は使用中チェックから除外します。
- `Windows/TransientSyncFiles.cs` により、OS シェルメタデータ・Office／LibreOffice ロックファイル（`~$*`, `.~lock.*#`）・一時拡張子（`.tmp`, `.temp`, `.crdownload`, `.part`, `.partial`）のファイルはクラウド同期・アップロードから除外し、通常名へ改名されたタイミングで自動的にアップロードします。

---

## ソースの地図

| 分野 | ファイル |
| --- | --- |
| sync root の登録（WinRT を直接呼ぶ） | `Windows/SyncRootManager.cs` |
| sync root ID、ナビゲーション ウィンドウ、古い登録の掃除 | `Windows/ShellSyncRootRegistration.cs` |
| cldapi のコールバック、hydration、ピン留め、一時ファイル除外 | `Windows/CloudFilesProvider.cs`, `Windows/CloudHydrationPolicy.cs`, `Windows/TransientSyncFiles.cs` |
| 仮想 USB ドライブ（Dokan Library v2、`System32\dokan2.dll` 固定読み込み、0 バイト RAM ストリーミング） | `Windows/DokanUsbDriveProvider.cs` |
| パッケージの判定 | `Windows/MsixPackage.cs`, `StorePackage/AppxManifest.xml` |
| 名前と中身の暗号、サイズの計算 | `Crypto/CryptomatorFormat.cs` |
| scrypt、AES Key Wrap、AES-SIV、CMAC、Base32、vault.cryptomator | `Crypto/CryptomatorVaultCreator.cs` |
| パスワードの変更、回復キー、自動解錠、解錠用ファイルのローカル キャッシュ | `Crypto/VaultKeys.cs`, `Crypto/RecoveryKey.cs` |
| DPAPI と資格情報マネージャー | `Crypto/DataProtection.cs`, `Crypto/WindowsCredentials.cs` |
| 保管庫の操作（一覧、書き込み、移動、削除） | `Vault/NativeVault.cs` |
| 範囲指定の読み取りと先読み | `Vault/NativeVault.Reads.cs` |
| Drive 上のパスと ID の対応、変更の取得 | `Vault/DriveVaultStorage.cs` |
| Drive API v3 クライアント、resumable アップロード | `Google/DriveApi.cs` |
| OAuth（ループバック + PKCE） | `Google/GoogleAuth.cs` |
| タイトル バー、単色の背景と角の丸み、画面に収める | `Upload/ModernChrome.cs` |
| CryptDrive のエクスプローラー（タブ、アドレス バー、コマンド バー、表示、一覧、Fluent 2 5 ゾーン配色、追加範囲選択） | `Explorer/VaultExplorerWindow.cs`, `Explorer/VaultExplorerWindow.Operations.cs`, `Explorer/ExplorerPane.cs` |
| 転送進捗ウィンドウ | `Windows/TransferStatusWindow.cs`, `Windows/NativeTransferProgress.cs` |
| OS 標準の転送保護（スリープ抑止・シャットダウン警告・空き容量チェック）・使用中ファイル検出 | `Windows/TransferPowerGuard.cs`, `Windows/TransferShutdownGuard.cs`, `Upload/FreeSpaceChecks.cs`, `Windows/VaultFilesInUse.cs` |
| 保管庫の名前の検索（索引は AES-256-GCM で暗号化して `%LOCALAPPDATA%\CryptDrive\vault-index` に保存） | `Vault/NativeVault.Search.cs` |
| ファイルのアイコンと種類名（`SHGetFileInfo`） | `Explorer/ShellIcons.cs` |
| タスク バーのボタンの分離 | `Upload/WindowIdentity.cs` |
