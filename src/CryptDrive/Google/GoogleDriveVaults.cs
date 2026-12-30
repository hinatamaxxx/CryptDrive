using System.Text.Json.Nodes;
using CryptDrive.Upload;
using CryptDrive.Vault;

namespace CryptDrive.Google;

/// <summary>
/// A vault found in Google Drive: its folder and where it is, whether the account it was found with owns its folder
/// (false for one another account shared, or one in a shared drive: not added as one's own without asking, sec-opus N6),
/// and that account (案A, Fable E-9: the account is carried from the search to the vault added, never read again later).
/// </summary>
public sealed record DriveVault(string FolderId, string Name, string DrivePath, bool OwnedByMe = true, GoogleAccountKey? Account = null, string AccountEmail = "", string? AccountSub = null)
{
    public string Location => VaultStorage.GoogleDriveLocation(FolderId);
}

/// <summary>
/// A folder of My Drive where a new vault can be made: its id and its path ("/My Drive", "/My Drive/CryptDrive"…), and
/// the account whose Drive it is in (案A: a folder of one account is never used with another's sign-in).
/// </summary>
public sealed record DriveFolder(string Id, string Path, GoogleAccountKey? Account = null)
{
    /// <summary>The path of a vault named <paramref name="name"/> made in this folder.</summary>
    public string PathOf(string name) => Path.TrimEnd('/') + "/" + name;
}

/// <summary>
/// Vaults in Google Drive, reached through CryptDrive's own Drive API code (<see cref="DirectDriveVaults"/>), each call
/// with the account it is for, given when the operation starts (案A, Fable M-6 / Sol P1-9): never "the account signed in now".
/// </summary>
public static class GoogleDriveVaults
{
    /// <summary>Whether any Google account is signed in.</summary>
    public static bool IsSignedIn => GoogleAccount.IsSignedIn;

    /// <summary>What is done with <paramref name="account"/>'s Drive as a whole (its own sign-in only).</summary>
    internal static IDriveVaults For(GoogleAccountSession account) =>
        account.IsActive ? new DirectDriveVaults(account) : throw new GoogleSignInRequiredException(account.Key, account.Email);

    /// <summary>The account a vault on the list is in, signed in (else <see cref="GoogleSignInRequiredException"/> naming it).</summary>
    private static IDriveVaults ForVault(VaultProfile vault) => VaultAccounts.Resolve(vault) switch
    {
        VaultAccount.Bound bound => For(bound.Session),
        VaultAccount.Waiting waiting => throw new GoogleSignInRequiredException(waiting.Session.Key, waiting.Session.Email),
        VaultAccount.SignedOut signedOut => throw new GoogleSignInRequiredException(null, signedOut.Identity.Email),
        _ => throw new VaultAccountUnresolvedException()
    };

    /// <summary>The Cryptomator vaults in the account's Drive (folders holding vault.cryptomator).</summary>
    public static Task<IReadOnlyList<DriveVault>> FindAsync(GoogleAccountSession account, CancellationToken token) => For(account).FindAsync(token);

    /// <summary>The folder "/My Drive/CryptDrive/<paramref name="name"/>" of the account, or null when there is none.</summary>
    public static Task<DriveVault?> FindFolderAsync(GoogleAccountSession account, string name, CancellationToken token) => For(account).FindFolderAsync(name, token);

    /// <summary>
    /// A new, empty folder for a vault in <paramref name="parent"/> ("/My Drive/CryptDrive" when null, made when
    /// missing) of the account's Drive; fails when the name is taken there.
    /// </summary>
    public static Task<DriveVault> NewFolderAsync(GoogleAccountSession account, string name, CancellationToken token, DriveFolder? parent = null) =>
        parent?.Account is { } other && other != account.Key
            ? throw new InvalidOperationException("The folder chosen is another account's.")
            : For(account).NewFolderAsync(name, parent, token);

    /// <summary>"/My Drive" itself, where the folder picker starts.</summary>
    public static Task<DriveFolder> MyDriveAsync(GoogleAccountSession account, CancellationToken token) => For(account).MyDriveAsync(token);

    /// <summary>The folders directly in <paramref name="parent"/> (not trashed), by name.</summary>
    public static Task<IReadOnlyList<DriveFolder>> FoldersAsync(GoogleAccountSession account, DriveFolder parent, CancellationToken token) => For(account).FoldersAsync(parent, token);

    /// <summary>A new folder named <paramref name="name"/> in <paramref name="parent"/> (the folder picker's "新しいフォルダー").</summary>
    public static Task<DriveFolder> CreateFolderAsync(GoogleAccountSession account, DriveFolder parent, string name, CancellationToken token) => For(account).CreateFolderAsync(parent, name, token);

    /// <summary>The path of the default parent of new vaults, "/My Drive/CryptDrive".</summary>
    public static string DefaultParentPath => $"/My Drive/{VaultCatalog.CloudFolderName}";

    /// <summary>Moves a vault's folder into "/My Drive/CryptDrive" (a move inside Drive: nothing is sent again), with the vault's own account.</summary>
    public static Task<string> MoveIntoCloudFolderAsync(VaultProfile vault, CancellationToken token) => ForVault(vault).MoveIntoCloudFolderAsync(vault, token);

    /// <summary>
    /// Renames the vault's own folder in Google Drive (one request: only the folder's name changes, not a byte of what is
    /// in it, and its id stays, so the vault keeps working); its new path in Drive. With the vault's own account.
    /// </summary>
    public static Task<string> RenameVaultFolderAsync(VaultProfile vault, string newName, CancellationToken token) => ForVault(vault).RenameVaultFolderAsync(vault, newName, token);

    /// <summary>Moves the vault's own folder to Google Drive's trash (restorable from there for 30 days), with the vault's own account.</summary>
    public static Task TrashVaultFolderAsync(VaultProfile vault, CancellationToken token) => ForVault(vault).TrashVaultFolderAsync(vault, token);

    /// <summary>The vault's path in Drive with its last part (the vault folder's name) replaced by <paramref name="newName"/>.</summary>
    public static string RenamedPath(string drivePath, string newName)
    {
        var slash = drivePath.LastIndexOf('/');
        return slash < 0 ? newName : drivePath[..(slash + 1)] + newName;
    }

    /// <summary>The account's storage limit (null when unlimited) and use.</summary>
    public static Task<(long? Limit, long Usage)> QuotaAsync(GoogleAccountSession account, CancellationToken token) => For(account).QuotaAsync(token);
}

/// <summary>What is done with Google Drive as a whole (not inside a vault): one implementation per cloud (Google Drive's for now).</summary>
internal interface IDriveVaults
{
    Task<IReadOnlyList<DriveVault>> FindAsync(CancellationToken token);
    Task<DriveVault?> FindFolderAsync(string name, CancellationToken token);
    Task<DriveVault> NewFolderAsync(string name, DriveFolder? parent, CancellationToken token);
    Task<DriveFolder> MyDriveAsync(CancellationToken token);
    Task<IReadOnlyList<DriveFolder>> FoldersAsync(DriveFolder parent, CancellationToken token);
    Task<DriveFolder> CreateFolderAsync(DriveFolder parent, string name, CancellationToken token);
    Task<string> MoveIntoCloudFolderAsync(VaultProfile vault, CancellationToken token);
    Task<string> RenameVaultFolderAsync(VaultProfile vault, string newName, CancellationToken token);
    Task TrashVaultFolderAsync(VaultProfile vault, CancellationToken token);
    Task<(long? Limit, long Usage)> QuotaAsync(CancellationToken token);
}

/// <summary>Through the Drive API, with one account's own sign-in (its <see cref="GoogleAccountSession.Api"/>).</summary>
internal sealed class DirectDriveVaults(GoogleAccountSession account) : IDriveVaults
{
    private DriveApi Api => account.Api;

    private DriveVault Found(string folderId, string name, string drivePath, bool ownedByMe = true) =>
        new(folderId, name, drivePath, ownedByMe, account.Key, account.Email, account.Identity.Sub);

    public async Task<IReadOnlyList<DriveVault>> FindAsync(CancellationToken token) =>
        await Api.InOperationAsync(async ct =>
        {
            var configsTask = Api.SearchAsync("name = 'vault.cryptomator'", ct);
            var rootTask = Api.GetAsync("root", ct);
            await Task.WhenAll(configsTask, rootTask).ConfigureAwait(false);
            var configs = configsTask.Result;
            var root = rootTask.Result;

            var parentIds = configs.Select(config => config.ParentId)
                .OfType<string>()
                .Where(id => id.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (parentIds.Count == 0) return (IReadOnlyList<DriveVault>)[];

            var itemCache = new System.Collections.Concurrent.ConcurrentDictionary<string, Lazy<Task<DriveItem?>>>(StringComparer.Ordinal);
            var rootEntry = new Lazy<Task<DriveItem?>>(() => Task.FromResult(root));
            itemCache["root"] = rootEntry;
            if (root is not null) itemCache[root.Id] = rootEntry;

            Task<DriveItem?> GetItemAsync(string id) =>
                itemCache.GetOrAdd(id, key => new Lazy<Task<DriveItem?>>(() => Api.GetAsync(key, ct), LazyThreadSafetyMode.ExecutionAndPublication)).Value;

            var bag = new System.Collections.Concurrent.ConcurrentBag<DriveVault>();
            await Parallel.ForEachAsync(parentIds, new ParallelOptions { MaxDegreeOfParallelism = 6, CancellationToken = ct }, async (parentId, innerCt) =>
            {
                innerCt.ThrowIfCancellationRequested();
                if (await GetItemAsync(parentId).ConfigureAwait(false) is not { IsFolder: true } folder) return;
                string? path = null;
                if (root is not null && folder.Id == root.Id)
                {
                    path = "/My Drive";
                }
                else
                {
                    var names = new List<string> { folder.Name };
                    for (var curParent = folder.ParentId; curParent is not null; )
                    {
                        if (root is not null && curParent == root.Id)
                        {
                            path = "/" + string.Join('/', names.Append("My Drive").Reverse());
                            break;
                        }
                        var ancestor = await GetItemAsync(curParent).ConfigureAwait(false);
                        if (ancestor is null) break;
                        if (root is not null && ancestor.Id == root.Id)
                        {
                            path = "/" + string.Join('/', names.Append("My Drive").Reverse());
                            break;
                        }
                        names.Add(ancestor.Name);
                        if (names.Count > 64) break;
                        curParent = ancestor.ParentId;
                    }
                }
                bag.Add(Found(folder.Id, folder.Name, path ?? folder.Name, folder.OwnedByMe == true));
            }).ConfigureAwait(false);

            return (IReadOnlyList<DriveVault>)bag.OrderBy(vault => vault.DrivePath, StringComparer.CurrentCulture).ToList();
        }, token).ConfigureAwait(false);

    /// <summary>"/My Drive/CryptDrive", where new vaults go (made when missing).</summary>
    private async Task<DriveItem> CloudFolderAsync(CancellationToken token)
    {
        var root = await Api.GetAsync("root", token) ?? throw new IOException(Loc.T("Google ドライブを開けませんでした。"));
        return (await Api.ListAsync(root.Id, token, VaultCatalog.CloudFolderName)).FirstOrDefault(item => item.IsFolder)
               ?? await Api.CreateFolderAsync(root.Id, VaultCatalog.CloudFolderName, token);
    }

    public async Task<DriveVault?> FindFolderAsync(string name, CancellationToken token)
    {
        var parent = await CloudFolderAsync(token);
        return (await Api.ListAsync(parent.Id, token, name)).FirstOrDefault(item => item.IsFolder) is { } folder
            ? Found(folder.Id, name, $"/My Drive/{VaultCatalog.CloudFolderName}/{name}") : null;
    }

    public async Task<DriveVault> NewFolderAsync(string name, DriveFolder? parent, CancellationToken token)
    {
        var place = parent ?? new DriveFolder((await CloudFolderAsync(token)).Id, GoogleDriveVaults.DefaultParentPath, account.Key);
        // (checked in the folder chosen: another item of that name there would make two vaults look the same in Drive)
        if ((await Api.ListAsync(place.Id, token, name)).Count > 0)
            throw new IOException(Loc.F("Google ドライブの「{0}」に「{1}」がすでにあります。", place.Path, name));
        var folder = await Api.CreateFolderAsync(place.Id, name, token);
        return Found(folder.Id, name, place.PathOf(name));
    }

    public async Task<DriveFolder> MyDriveAsync(CancellationToken token)
    {
        var root = await Api.GetAsync("root", token) ?? throw new IOException(Loc.T("Google ドライブを開けませんでした。"));
        return new DriveFolder(root.Id, "/My Drive", account.Key);
    }

    public async Task<IReadOnlyList<DriveFolder>> FoldersAsync(DriveFolder parent, CancellationToken token) =>
        (await Api.ListAsync(parent.Id, token)).Where(item => item.IsFolder)
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(item => new DriveFolder(item.Id, parent.PathOf(item.Name), account.Key)).ToList();

    public async Task<DriveFolder> CreateFolderAsync(DriveFolder parent, string name, CancellationToken token)
    {
        if ((await Api.ListAsync(parent.Id, token, name)).Count > 0)
            throw new IOException(Loc.F("Google ドライブの「{0}」に「{1}」がすでにあります。", parent.Path, name));
        var folder = await Api.CreateFolderAsync(parent.Id, name, token);
        return new DriveFolder(folder.Id, parent.PathOf(name), account.Key);
    }

    public async Task<string> MoveIntoCloudFolderAsync(VaultProfile vault, CancellationToken token)
    {
        var id = VaultStorage.GoogleDriveFolderId(vault.EncryptedFolder);
        var folder = await Api.GetAsync(id, token) ?? throw new IOException(Loc.T("Google ドライブに保管庫のフォルダーがありません。"));
        var target = await CloudFolderAsync(token);
        if ((await Api.ListAsync(target.Id, token, folder.Name)).Any(item => item.Id != folder.Id))
            throw new IOException(Loc.F("「{0}」フォルダーに「{1}」がすでにあります。", VaultCatalog.CloudFolderName, folder.Name));
        await Api.UpdateAsync(folder.Id, null, folder.ParentId, target.Id, token);
        return $"/My Drive/{VaultCatalog.CloudFolderName}/{folder.Name}";
    }

    public async Task<string> RenameVaultFolderAsync(VaultProfile vault, string newName, CancellationToken token)
    {
        var folder = await VaultFolderAsync(vault, token);
        if (folder.Name == newName) return GoogleDriveVaults.RenamedPath(vault.DrivePath, newName);
        // (another item of that name beside it would make two vaults look the same in Drive)
        if (folder.ParentId is { } parent && (await Api.ListAsync(parent, token, newName)).Any(item => item.Id != folder.Id))
            throw new IOException(Loc.F("Google ドライブの同じ場所に「{0}」がすでにあります。別の名前にしてください。", newName));
        await Api.UpdateAsync(folder.Id, newName, null, null, token);
        return GoogleDriveVaults.RenamedPath(vault.DrivePath.Length > 0 ? vault.DrivePath : folder.Name, newName);
    }

    public async Task TrashVaultFolderAsync(VaultProfile vault, CancellationToken token)
    {
        var folder = await VaultFolderAsync(vault, token);
        await Api.TrashAsync(folder.Id, token);
    }

    /// <summary>The vault's own folder in Drive (the one holding vault.cryptomator), checked to be a vault's.</summary>
    private async Task<DriveItem> VaultFolderAsync(VaultProfile vault, CancellationToken token)
    {
        if (!VaultStorage.IsGoogleDrive(vault.EncryptedFolder)) throw new IOException(Loc.T("Google ドライブに保管庫のフォルダーがありません。"));
        var id = VaultStorage.GoogleDriveFolderId(vault.EncryptedFolder);
        var folderTask = Api.GetAsync(id, token);
        var rootTask = Api.GetAsync("root", token);
        await Task.WhenAll(folderTask, rootTask).ConfigureAwait(false);
        var folder = folderTask.Result;
        var root = rootTask.Result;
        if (folder is not { IsFolder: true } || id == "root" || (root is not null && folder.Id == root.Id) || folder.ParentId is null)
            throw new IOException(Loc.T("Google ドライブに保管庫のフォルダーがありません。"));
        // Only a vault's folder is ever renamed or trashed (never My Drive, or a folder that only holds vaults).
        if ((await Api.ListAsync(folder.Id, token, "vault.cryptomator")).Count == 0)
            throw new IOException(Loc.T("このフォルダーには保管庫の設定ファイル（vault.cryptomator）がないため、操作を取りやめました。"));
        return folder;
    }

    public async Task<(long? Limit, long Usage)> QuotaAsync(CancellationToken token)
    {
        var (_, limit, usage) = await Api.AboutAsync(token);
        return (limit, usage);
    }
}
