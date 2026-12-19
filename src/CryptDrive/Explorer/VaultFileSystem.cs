using CryptDrive.Vault;

namespace CryptDrive.Explorer;

/// <summary>
/// A file or folder of a vault as CryptDrive's explorer shows it. <see cref="Path"/> is '/'-separated from the vault's
/// top ("" is the top). <see cref="Version"/> is the version of a file as it was listed (contract B): a change the user
/// chose on what was shown (delete) hits that version or nothing, and a reading of what was chosen reads that version
/// or fails (contract C). <see cref="ObjectId"/> is the storage's object that holds the file (contract E: a receipt of
/// what was sent names the object the vault confirmed).
/// </summary>
public sealed record VaultFsItem(string Path, string Name, bool IsDirectory, long Size, DateTime ModifiedUtc, string? Version = null, string? ObjectId = null);

/// <summary>
/// Which directory a folder of a vault is, whatever its path (contract A): the vault and the folder's id (Format 8's
/// dir.c9r; the vault's top is <see cref="Top"/>). A tab keeps the key of the folder it showed first: another folder
/// that took the path later is not taken for it.
/// </summary>
public readonly record struct DirectoryKey(string FsId, string DirectoryId)
{
    public const string Top = "<top>";
}

/// <summary>
/// One vault as CryptDrive's explorer uses it, straight from its cloud: listing, folders, renaming and moving (on the
/// cloud's side, nothing downloaded), deleting, reading a file as a stream and writing one from a stream. Nothing goes
/// through a folder of this PC: a vault whose Windows Explorer folder is off is used the same, and nothing is downloaded
/// that the user did not open or save. Every operation is asynchronous (the window never waits on the network).
/// <para>
/// <see cref="FsId"/> names the file system (the vault's id): operations started in the explorer keep the
/// (<see cref="FsId"/>, path) they began with, whatever tab is shown when they end. A file system of another cloud or
/// account (v0.22: two panes, transfers between clouds) is another implementation of this interface.
/// </para>
/// </summary>
public interface IVaultFileSystem : IAsyncDisposable
{
    /// <summary>The vault's id (the same as its <see cref="Upload.VaultProfile.Id"/>).</summary>
    string FsId { get; }

    /// <summary>The vault's name as shown.</summary>
    string DisplayName { get; }

    Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default);

    Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Makes a folder (with its parents when missing).</summary>
    Task CreateFolderAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Deletes a file, or a folder with everything in it (to the cloud's trash).</summary>
    Task DeleteAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>Renames or moves inside the vault, on the cloud's side: no byte of the files is read or sent. The target must not exist.</summary>
    Task MoveAsync(string from, string to, CancellationToken cancellationToken = default);

    /// <summary>
    /// Copies a file or folder inside the vault, on the cloud's side: no byte is decrypted, downloaded or uploaded (the
    /// cloud copies the encrypted contents; <see cref="NativeVault.CopyAsync"/>). The target must not exist.
    /// </summary>
    Task CopyAsync(string from, string to, CancellationToken cancellationToken = default);

    /// <summary>A file's decrypted contents as a read-only, seekable stream (<see cref="VaultReadStream"/>).</summary>
    Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>
    /// Writes (or replaces) the file at <paramref name="path"/> from <paramref name="source"/>, encrypted as it is read and
    /// sent as it is encrypted (no copy is made anywhere). <paramref name="progress"/> is told of the source's bytes read.
    /// </summary>
    Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null);

    /// <summary>A folder's contents changed through this file system (its path): the panes showing it list it again.</summary>
    event Action<string>? Changed;

    /// <summary>
    /// The files and folders inside <paramref name="rootFolder"/> (at any depth, not the folder itself; "" is the whole
    /// vault) whose names contain every word of <paramref name="query"/> (<see cref="VaultSearch"/>). This form lists
    /// folder by folder; a vault opened with its key answers from its index (<see cref="NativeVault.SearchAsync"/>).
    /// </summary>
    async Task<IReadOnlyList<VaultFsItem>> SearchAsync(string rootFolder, string query, CancellationToken cancellationToken = default)
    {
        var tokens = VaultSearch.Tokens(query);
        var found = new List<VaultFsItem>();
        if (tokens.Length == 0) return found;
        var folders = new Queue<string>([NativeVault.Normalize(rootFolder)]);
        while (folders.TryDequeue(out var folder))
            foreach (var item in await ListAsync(folder, cancellationToken))
            {
                if (VaultSearch.Matches(item.Name, tokens)) found.Add(item);
                if (item.IsDirectory) folders.Enqueue(item.Path);
            }
        return found;
    }

    /// <summary>A folder is to be looked at again by the next search ("最新の情報に更新", a change made elsewhere).</summary>
    void InvalidateSearch(string folder) { }

    /// <summary>Learns the vault's encrypted folder tree in bulk so deep folder scans avoid per-folder round-trips.</summary>
    Task WarmTreeAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Which directory the folder at <paramref name="folder"/> is now, read from its name entries (contract A); null when
    /// there is no such folder, or the file system cannot tell (then nothing is compared).
    /// </summary>
    Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default) => Task.FromResult<DirectoryKey?>(null);

    /// <summary>
    /// Lists a folder and says which directory the listing is of (contract A). With <paramref name="expected"/> (the key
    /// a tab holds for the folder) another directory there, or none that can be resolved, is no listing of the tab's
    /// folder: (null, the key found) and nothing is listed. A vault opened with its key lists by the directory's id
    /// (<see cref="NativeVault.ListVerifiedAsync"/>); this form reads the key before and after the listing.
    /// </summary>
    async Task<(IReadOnlyList<VaultFsItem>? Items, DirectoryKey? Key)> ListVerifiedAsync(string folder, DirectoryKey? expected, CancellationToken cancellationToken = default)
    {
        var before = await DirectoryKeyAsync(folder, cancellationToken);
        // (a file system that tells no directory: listed as it is, there is nothing to compare; one held for a tab: not the tab's)
        if (before is null) return expected is null ? (await ListAsync(folder, cancellationToken), null) : (null, null);
        if (expected is { } wanted && before != wanted) return (null, before);
        var items = await ListAsync(folder, cancellationToken);
        var after = await DirectoryKeyAsync(folder, cancellationToken);
        if (after == before) return (items, after);
        return expected is null ? throw new DirectoryChangingException(folder) : (null, after);
    }

    /// <summary>
    /// As <see cref="WriteAsync"/>, into the directory <paramref name="into"/> names only (contract A: the folder the
    /// user saw; another directory at the path now is <see cref="DirectoryReplacedException"/>, nothing written), and says
    /// what the vault holds at the path afterwards: the object and version confirmed (contract E: what a receipt of the
    /// bytes sent is bound to). This form checks the key just before and looks just after.
    /// </summary>
    async Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
    {
        if (into is { } folder && await DirectoryKeyAsync(VaultStorage.Parent(path), cancellationToken) != folder) throw new DirectoryReplacedException(VaultStorage.Parent(path));
        await WriteAsync(path, source, cancellationToken, progress);
        return await FindAsync(path, cancellationToken);
    }

    /// <summary>
    /// As <see cref="WriteConfirmedAsync"/>, but fails with <see cref="StorageConflictException"/> if an entry already
    /// exists at <paramref name="path"/> (never overwrites a file that arrived concurrently: Sol P1-05).
    /// </summary>
    Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null) =>
        WriteConfirmedAsync(path, source, into, cancellationToken, progress);

    /// <summary>
    /// Deletes the folder at <paramref name="path"/> ONLY when its live directory identity matches
    /// <paramref name="expectedKey"/> (when given) and it contains no live children (never recursive delete: Sol P1-02).
    /// Returns false without deleting if non-empty or unsupported.
    /// </summary>
    Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken cancellationToken = default) =>
        Task.FromResult(false);

    /// <summary>
    /// Collects the upfront physical delete plan (files + post-order subdirectories + root) for
    /// <paramref name="rootFolder"/>. <see cref="NativeVaultFileSystem"/> walks by exact cipher directory ID without
    /// NFC deduplication so coexisting NFC/NFD twins are planned upfront while broken/cyclic pointers are marked
    /// unlink-only. Default implementation enumerates via <see cref="ListAsync"/> for non-native file systems.
    /// </summary>
    internal async Task<NativeVault.FolderDeletePlan> CollectFolderDeletePlanAsync(string rootFolder, CancellationToken cancellationToken = default)
    {
        var files = new List<NativeVault.PhysicalDeleteFile>();
        var subfolders = new List<NativeVault.PhysicalDeleteDirectory>();
        var normalizedRoot = NativeVault.Normalize(rootFolder);
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var visitedDirIds = new HashSet<string>(StringComparer.Ordinal);

        async Task WalkAsync(string folder, int depth)
        {
            var normalizedFolder = NativeVault.Normalize(folder);
            if (depth >= NativeVault.MaxDepth || !visited.Add(normalizedFolder)) return;
            if (await DirectoryKeyAsync(folder, cancellationToken).ConfigureAwait(false) is { } key)
            {
                var dirId = key.DirectoryId == DirectoryKey.Top ? "" : key.DirectoryId;
                if (!visitedDirIds.Add(dirId)) return;
            }
            IReadOnlyList<VaultFsItem> children;
            try { children = await ListAsync(folder, cancellationToken).ConfigureAwait(false); }
            catch (DirectoryNotFoundException) { return; }
            var prefix = normalizedFolder.Length == 0 ? "" : normalizedFolder + "/";
            foreach (var child in children)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (prefix.Length > 0 && !NativeVault.Normalize(child.Path).StartsWith(prefix, StringComparison.Ordinal)) continue;
                if (child.IsDirectory)
                {
                    await WalkAsync(child.Path, depth + 1).ConfigureAwait(false);
                    subfolders.Add(new NativeVault.PhysicalDeleteDirectory(child.Path, "", null, null, UnlinkPointerOnly: false));
                }
                else
                {
                    files.Add(new NativeVault.PhysicalDeleteFile(child.Path, child.Name, "", null, child.Version, child.Size, child.ModifiedUtc, child.ObjectId));
                }
            }
        }

        await WalkAsync(normalizedRoot, 0).ConfigureAwait(false);
        var root = new NativeVault.PhysicalDeleteDirectory(normalizedRoot, "", null, null, UnlinkPointerOnly: false);
        return new NativeVault.FolderDeletePlan(files, subfolders, root);
    }

    /// <summary>Deletes a single planned physical file, verifying its planned version on its exact node when backed by <see cref="NativeVault"/>.</summary>
    internal async Task DeletePlannedFileAsync(NativeVault.PhysicalDeleteFile file, CancellationToken cancellationToken = default)
    {
        if (file.Version is null) await DeleteAsync(file.Path, cancellationToken).ConfigureAwait(false);
        else await DeleteAsync(file.Path, file.Version, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Deletes a single planned physical directory only when it matches its planned identity and is empty (or unlinks a broken/cyclic pointer only).</summary>
    internal Task<bool> DeletePlannedDirectoryAsync(NativeVault.PhysicalDeleteDirectory directory, CancellationToken cancellationToken = default) =>
        DeleteEmptyDirectoryAsync(directory.Path, expectedKey: null, cancellationToken);

    /// <summary>
    /// The folder at <paramref name="path"/>, inside the directory <paramref name="parent"/> names (contract A, round 4: the
    /// folder an upload made or the user saw there; another directory at the parent's path now is
    /// <see cref="DirectoryReplacedException"/>, nothing made), found there or made there; the key of that folder, for
    /// what goes into it next to be bound to it in turn (null where the file system cannot tell). Without a parent, the
    /// folder is made with its parents as <see cref="CreateFolderAsync(string, CancellationToken)"/> makes it. This form
    /// checks the parent's key just before and reads the folder's key just after; a vault opened with its key makes the
    /// folder in the parent's directory by its id (<see cref="NativeVault.EnsureDirectoryInAsync"/>).
    /// </summary>
    async Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? parent, CancellationToken cancellationToken)
    {
        if (parent is { } folder && await DirectoryKeyAsync(VaultStorage.Parent(path), cancellationToken) != folder) throw new DirectoryReplacedException(VaultStorage.Parent(path));
        await CreateFolderAsync(path, cancellationToken);
        return await DirectoryKeyAsync(path, cancellationToken);
    }

    /// <summary>As <see cref="MoveAsync(string, string, CancellationToken)"/>, into the directory <paramref name="into"/> names only (contract A).</summary>
    async Task MoveAsync(string from, string to, DirectoryKey? into, CancellationToken cancellationToken)
    {
        if (into is { } folder && await DirectoryKeyAsync(VaultStorage.Parent(to), cancellationToken) != folder) throw new DirectoryReplacedException(VaultStorage.Parent(to));
        await MoveAsync(from, to, cancellationToken);
    }

    /// <summary>As <see cref="CopyAsync(string, string, CancellationToken)"/>, into the directory <paramref name="into"/> names only (contract A).</summary>
    async Task CopyAsync(string from, string to, DirectoryKey? into, CancellationToken cancellationToken)
    {
        if (into is { } folder && await DirectoryKeyAsync(VaultStorage.Parent(to), cancellationToken) != folder) throw new DirectoryReplacedException(VaultStorage.Parent(to));
        await CopyAsync(from, to, cancellationToken);
    }

    /// <summary>
    /// A file's decrypted contents as <see cref="OpenReadAsync(string, CancellationToken)"/> gives them, only while the
    /// file is the version <paramref name="expectedVersion"/> the user chose (as listed; contract C): another version there
    /// now is <see cref="StorageFileChangedException"/>, before a byte is read.
    /// </summary>
    Task<Stream> OpenReadAsync(string path, string? expectedVersion, CancellationToken cancellationToken) => OpenReadAsync(path, cancellationToken);

    /// <summary>
    /// Deletes the file at <paramref name="path"/> only while it is the version <paramref name="expectedVersion"/> the
    /// user chose (contract B); another version there is a conflict (<see cref="StorageConflictException"/>).
    /// </summary>
    Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken) => DeleteAsync(path, cancellationToken);

    /// <summary>
    /// What a search finds may be different now, though nothing changed through this file system: a first search was
    /// answered from what this PC kept of the vault's names, and the vault has been looked at again since. A search
    /// shown is asked again. Raised on any thread.
    /// </summary>
    event Action? SearchRefreshed { add { } remove { } }
}

/// <summary>
/// A vault opened with its key, used straight from its cloud through <see cref="NativeVault"/> (no Windows Explorer folder,
/// no Cloud Files). After a change, the vault's Windows Explorer folder (when it is shown and connected) is told to look
/// at that folder again, so both show the same; that only lists, it downloads nothing.
/// </summary>
public sealed class NativeVaultFileSystem : IVaultFileSystem
{
    private readonly NativeVault _vault;
    private readonly Func<string, Task>? _folderChanged;
    private int _disposed;

    /// <param name="folderChanged">Told of each folder changed here (the vault's Windows Explorer folder looks again).</param>
    public NativeVaultFileSystem(string fsId, string displayName, NativeVault vault, Func<string, Task>? folderChanged = null)
    {
        try
        {
            FsId = fsId ?? throw new ArgumentNullException(nameof(fsId));
            DisplayName = displayName ?? throw new ArgumentNullException(nameof(displayName));
            _vault = vault ?? throw new ArgumentNullException(nameof(vault));
            _folderChanged = folderChanged;
            _vault.SearchRefreshed += OnSearchRefreshed;
            _vault.RemoteDirectoryChanged += OnRemoteDirectoryChanged;
        }
        catch
        {
            if (vault is not null)
            {
                vault.RemoteDirectoryChanged -= OnRemoteDirectoryChanged;
                vault.SearchRefreshed -= OnSearchRefreshed;
                vault.Dispose();
            }
            throw;
        }
    }

    public event Action? SearchRefreshed;

    private void OnSearchRefreshed() => SearchRefreshed?.Invoke();

    private void OnRemoteDirectoryChanged(string? folder) => Changed?.Invoke(folder ?? "*");

    /// <summary>For the tests: raises both events as the file system itself does (a change of a folder, a search to ask again).</summary>
    internal void RaiseEventsForTesting(string folder)
    {
        Changed?.Invoke(folder);
        SearchRefreshed?.Invoke();
    }

    /// <summary>How many handlers listen to this file system now (for the tests: a closed window leaves none, Opus 3).</summary>
    internal int Listeners => (Changed?.GetInvocationList().Length ?? 0) + (SearchRefreshed?.GetInvocationList().Length ?? 0);

    public string FsId { get; }
    public string DisplayName { get; }
    public NativeVault Vault => _vault;

    public event Action<string>? Changed;

    private static VaultFsItem ToItem(NativeVault.Entry entry) => new(entry.Path, entry.Name, entry.IsDirectory, entry.Size, entry.ModifiedUtc, entry.Version, entry.ObjectId);

    public async Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default)
    {
        folder = NativeVault.Normalize(folder);
        if (folder.Length == 0) return new DirectoryKey(FsId, DirectoryKey.Top);
        return await _vault.DirectoryIdAsync(folder, cancellationToken) is { } id ? new DirectoryKey(FsId, id) : null;
    }

    /// <summary>The key of the directory with the id <paramref name="id"/> (the vault's top: <see cref="DirectoryKey.Top"/>).</summary>
    private DirectoryKey KeyOf(string folder, string id) => new(FsId, folder.Length == 0 ? DirectoryKey.Top : id);

    /// <summary>
    /// The directory id a key names, for a change bound to it (contract A); a key of another vault names none here (so
    /// no directory matches it: the change is refused).
    /// </summary>
    private string? IdOf(DirectoryKey? key, string folder) => key is not { } known ? null
        : known.FsId != FsId ? "\0another vault"
        : known.DirectoryId == DirectoryKey.Top ? (folder.Length == 0 ? "" : "\0the top")
        : known.DirectoryId;

    /// <summary>The directory id a key names (for a replacing bound to the folder the user saw: contract A).</summary>
    internal string? DirectoryIdOf(DirectoryKey? key, string folder) => IdOf(key, NativeVault.Normalize(folder));

    /// <summary>A folder changed through the vault itself (a replacing): the panes and the Windows Explorer folder look again.</summary>
    internal Task TellChangedAsync(string folder) => TellAsync(folder);

    /// <summary>The folder resolved once, listed by its directory's id, its marker read again after (<see cref="NativeVault.ListVerifiedAsync"/>).</summary>
    public async Task<(IReadOnlyList<VaultFsItem>? Items, DirectoryKey? Key)> ListVerifiedAsync(string folder, DirectoryKey? expected, CancellationToken cancellationToken = default)
    {
        folder = NativeVault.Normalize(folder);
        var (entries, id) = await _vault.ListVerifiedAsync(folder, IdOf(expected, folder), cancellationToken);
        var key = id is null ? (DirectoryKey?)null : KeyOf(folder, id);
        var items = entries?.Select(ToItem).ToList();
        if (FsId == Upload.DemoVault.VaultId && items is not null)
            Upload.DemoVault.RecordDirectoryListing(folder, items, _vault.Storage as HttpDemoVaultStorage);
        return (items, key);
    }

    public Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null) =>
        WriteConfirmedCoreAsync(path, source, into, createOnly: false, cancellationToken, progress);

    public Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null) =>
        WriteConfirmedCoreAsync(path, source, into, createOnly: true, cancellationToken, progress);

    private async Task<VaultFsItem?> WriteConfirmedCoreAsync(string path, ITransferSource source, DirectoryKey? into, bool createOnly, CancellationToken cancellationToken, Action<long>? progress)
    {
        path = NativeVault.Normalize(path);
        var binding = new ChangeBinding(ParentId: IdOf(into, VaultStorage.Parent(path)));
        NativeVault.Entry? written;
        for (var again = false; ; again = true)
        {
            // (into the folder the user saw: never made anew, it is that directory or nothing)
            if (into is null) await EnsureFolderAsync(VaultStorage.Parent(path), cancellationToken);
            await using var input = await source.OpenReadAsync(cancellationToken);
            await using var counting = new CountingStream(input, progress);
            try
            {
                written = await _vault.WriteConfirmedAsync(path, counting, binding, cancellationToken, source.ModifiedUtc, input.CanSeek ? input.Length : source.Length, createOnly);
                break;
            }
            catch (StorageItemGoneException) when (!again && into is null) { }
        }
        await TellAsync(VaultStorage.Parent(path));
        if (written is null)
            throw new IOException(Loc.T("アップロード結果を確認できませんでした。元のファイルを削除せず、保存先を確認してください。"));
        return ToItem(written);
    }

    public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken cancellationToken = default)
    {
        path = NativeVault.Normalize(path);
        if (!await _vault.DeleteEmptyDirectoryAsync(path, IdOf(expectedKey, path), cancellationToken)) return false;
        await TellAsync(VaultStorage.Parent(path));
        return true;
    }

    Task<NativeVault.FolderDeletePlan> IVaultFileSystem.CollectFolderDeletePlanAsync(string rootFolder, CancellationToken cancellationToken) =>
        _vault.CollectFolderDeletePlanAsync(rootFolder, cancellationToken);

    async Task IVaultFileSystem.DeletePlannedFileAsync(NativeVault.PhysicalDeleteFile file, CancellationToken cancellationToken)
    {
        if (file.NodePath is null)
        {
            if (file.Version is null) await DeleteAsync(file.Path, cancellationToken).ConfigureAwait(false);
            else await DeleteAsync(file.Path, file.Version, cancellationToken).ConfigureAwait(false);
            return;
        }
        await _vault.DeletePhysicalFileAsync(file, cancellationToken).ConfigureAwait(false);
        await TellAsync(VaultStorage.Parent(file.Path)).ConfigureAwait(false);
    }

    async Task<bool> IVaultFileSystem.DeletePlannedDirectoryAsync(NativeVault.PhysicalDeleteDirectory directory, CancellationToken cancellationToken)
    {
        if (directory.NodePath is null)
            return await DeleteEmptyDirectoryAsync(directory.Path, expectedKey: null, cancellationToken).ConfigureAwait(false);
        if (!await _vault.DeletePhysicalEmptyDirectoryAsync(directory, cancellationToken).ConfigureAwait(false))
            return false;
        await TellAsync(VaultStorage.Parent(directory.Path)).ConfigureAwait(false);
        return true;
    }

    /// <summary>The folder made or found in the parent's directory by that directory's id (<see cref="NativeVault.EnsureDirectoryInAsync"/>), with its key.</summary>
    public async Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? parent, CancellationToken cancellationToken)
    {
        path = NativeVault.Normalize(path);
        if (path.Length == 0) return new DirectoryKey(FsId, DirectoryKey.Top);
        // (no parent bound: its parents are made as any folder's are, then it is made in the one the path names)
        if (parent is null) await EnsureFolderAsync(VaultStorage.Parent(path), cancellationToken);
        var id = await _vault.EnsureDirectoryInAsync(path, new ChangeBinding(ParentId: IdOf(parent, VaultStorage.Parent(path))), cancellationToken);
        await TellAsync(VaultStorage.Parent(path));
        return KeyOf(path, id);
    }

    public async Task MoveAsync(string from, string to, DirectoryKey? into, CancellationToken cancellationToken)
    {
        if (into is null) { await MoveAsync(from, to, cancellationToken); return; }
        from = NativeVault.Normalize(from);
        to = NativeVault.Normalize(to);
        if (from == to) return;
        if (await _vault.FindNowAsync(from, cancellationToken) is null) throw new FileNotFoundException(Loc.T("保管庫にありません。"), from);
        await _vault.MoveAsync(from, to, new ChangeBinding(ParentId: IdOf(into, VaultStorage.Parent(to))), cancellationToken);
        await TellAsync(VaultStorage.Parent(from));
        if (VaultStorage.Parent(to) != VaultStorage.Parent(from)) await TellAsync(VaultStorage.Parent(to));
    }

    public async Task CopyAsync(string from, string to, DirectoryKey? into, CancellationToken cancellationToken)
    {
        if (into is null) { await CopyAsync(from, to, cancellationToken); return; }
        from = NativeVault.Normalize(from);
        to = NativeVault.Normalize(to);
        if (from == to || to.StartsWith(from + "/", StringComparison.Ordinal)) throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へコピーできません。", VaultStorage.Name(from)));
        if (await _vault.FindNowAsync(from, cancellationToken) is null) throw new FileNotFoundException(Loc.T("保管庫にありません。"), from);
        await _vault.CopyAsync(from, to, new ChangeBinding(ParentId: IdOf(into, VaultStorage.Parent(to))), cancellationToken);
        await TellAsync(VaultStorage.Parent(to));
    }

    public async Task<Stream> OpenReadAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
    {
        if (expectedVersion is null) return await OpenReadAsync(path, cancellationToken);
        path = NativeVault.Normalize(path);
        return new VaultReadStream(_vault, await _vault.OpenFileAsync(path, expectedVersion, cancellationToken));
    }

    public async Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
    {
        path = NativeVault.Normalize(path);
        if (expectedVersion is null && await _vault.FindNowAsync(path, cancellationToken) is null)
            throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
        await _vault.DeleteAsync(path, expectedVersion, cancellationToken);
        await TellAsync(VaultStorage.Parent(path));
    }

    public async Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default)
    {
        var normalized = NativeVault.Normalize(folder);
        var items = (await _vault.ListAsync(normalized, cancellationToken)).Select(ToItem).ToList();
        if (FsId == Upload.DemoVault.VaultId)
            Upload.DemoVault.RecordDirectoryListing(normalized, items, _vault.Storage as HttpDemoVaultStorage);
        return items;
    }

    public async Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
        await _vault.FindAsync(NativeVault.Normalize(path), cancellationToken) is { } entry ? ToItem(entry) : null;

    /// <summary>From the vault's index of its names (<see cref="NativeVault.SearchAsync"/>): the whole vault in memory.</summary>
    public async Task<IReadOnlyList<VaultFsItem>> SearchAsync(string rootFolder, string query, CancellationToken cancellationToken = default) =>
        (await _vault.SearchAsync(NativeVault.Normalize(rootFolder), query, cancellationToken)).Select(ToItem).ToList();

    public void InvalidateSearch(string folder) => _vault.InvalidateSearch(folder);

    public Task WarmTreeAsync(CancellationToken cancellationToken = default) => _vault.WarmTreeAsync(cancellationToken);

    public async Task CreateFolderAsync(string path, CancellationToken cancellationToken = default)
    {
        path = NativeVault.Normalize(path);
        await EnsureFolderAsync(path, cancellationToken);
        await TellAsync(VaultStorage.Parent(path));
    }

    /// <summary>
    /// The folder at <paramref name="path"/>, made with its parents when they are missing; before one is made, the name
    /// is asked for as it is now (<see cref="NativeVault.EnsureDirectoryAsync"/>).
    /// </summary>
    private Task EnsureFolderAsync(string path, CancellationToken cancellationToken) => _vault.EnsureDirectoryAsync(path, cancellationToken);

    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        path = NativeVault.Normalize(path);
        if (await _vault.FindNowAsync(path, cancellationToken) is null) throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
        await _vault.DeleteAsync(path, cancellationToken);
        await TellAsync(VaultStorage.Parent(path));
    }

    public async Task MoveAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        from = NativeVault.Normalize(from);
        to = NativeVault.Normalize(to);
        if (from == to) return;
        // As the cloud has it now: a listing from before another PC's change must not move the wrong item.
        if (await _vault.FindNowAsync(from, cancellationToken) is null) throw new FileNotFoundException(Loc.T("保管庫にありません。"), from);
        await EnsureFolderAsync(VaultStorage.Parent(to), cancellationToken);
        await _vault.MoveAsync(from, to, cancellationToken);
        await TellAsync(VaultStorage.Parent(from));
        if (VaultStorage.Parent(to) != VaultStorage.Parent(from)) await TellAsync(VaultStorage.Parent(to));
    }

    public async Task CopyAsync(string from, string to, CancellationToken cancellationToken = default)
    {
        from = NativeVault.Normalize(from);
        to = NativeVault.Normalize(to);
        if (from == to || to.StartsWith(from + "/", StringComparison.Ordinal)) throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へコピーできません。", VaultStorage.Name(from)));
        // As the cloud has it now: a listing from before another PC's change must not copy the wrong item.
        if (await _vault.FindNowAsync(from, cancellationToken) is null) throw new FileNotFoundException(Loc.T("保管庫にありません。"), from);
        await EnsureFolderAsync(VaultStorage.Parent(to), cancellationToken);
        await _vault.CopyAsync(from, to, cancellationToken);
        await TellAsync(VaultStorage.Parent(to));
    }

    public async Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        path = NativeVault.Normalize(path);
        var entry = await _vault.FindAsync(path, cancellationToken);
        if (entry is not { IsDirectory: false }) throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
        // Opened as it is now: the stream reads this one revision to its end, or fails (never another revision's bytes
        // after the first, never a file cut off where an older one ended). The exact size, not the listing's (0 for a
        // damaged file): a truncated or damaged file throws here instead of being saved or opened as an empty file.
        return new VaultReadStream(_vault, await _vault.OpenFileAsync(path, cancellationToken));
    }

    public async Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null)
    {
        path = NativeVault.Normalize(path);
        for (var again = false; ; again = true)
        {
            await EnsureFolderAsync(VaultStorage.Parent(path), cancellationToken);
            await using var input = await source.OpenReadAsync(cancellationToken);
            await using var counting = new CountingStream(input, progress);
            try
            {
                await _vault.WriteAsync(path, counting, cancellationToken, source.ModifiedUtc, input.CanSeek ? input.Length : source.Length);
                break;
            }
            // The folder was deleted on another PC meanwhile (the file landed in the cloud's trash, and the write says
            // so): written once more from the source's start, into the folder made anew, as into any missing folder.
            catch (StorageItemGoneException) when (!again) { }
        }
        await TellAsync(VaultStorage.Parent(path));
    }

    /// <summary>Folders whose change the Windows Explorer folder is about to be told of (many files written in one go: told once).</summary>
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _telling = new(StringComparer.Ordinal);

    private Task TellAsync(string folder)
    {
        Windows.DokanUsbDriveProvider.InvalidateVaultDirectory(FsId, folder);
        Changed?.Invoke(folder);
        if (_folderChanged is null || !_telling.TryAdd(folder, 0)) return Task.CompletedTask;
        _ = Task.Run(async () =>
        {
            await Task.Delay(TimeSpan.FromSeconds(1));
            _telling.TryRemove(folder, out _);
            try { await _folderChanged(folder); }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or OperationCanceledException or ArgumentException or InvalidOperationException)
            {
                Console.Error.WriteLine($"{DisplayName}: the Windows Explorer folder did not follow a change of {Windows.AppLog.Redacted(folder)}: {Windows.AppLog.Describe(error)}");
            }
        });
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return ValueTask.CompletedTask;
        try
        {
            _vault.RemoteDirectoryChanged -= OnRemoteDirectoryChanged;
            _vault.SearchRefreshed -= OnSearchRefreshed;
        }
        finally
        {
            _vault.Dispose();
        }
        return ValueTask.CompletedTask;
    }

    /// <summary>Tells how much of the wrapped stream has been read (the upload's progress).</summary>
    private sealed class CountingStream(Stream inner, Action<long>? progress) : Stream
    {
        private long _read;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => _read; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => Count(inner.Read(buffer, offset, count));
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => Count(await inner.ReadAsync(buffer, cancellationToken));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        private int Count(int read) { _read += read; progress?.Invoke(_read); return read; }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>
/// A vault file's decrypted contents as a read-only stream that can seek: each read is a range read of the vault
/// (<see cref="NativeVault.ReadRangeAsync"/>, which fetches only the chunks it needs and reads ahead while a caller reads
/// on). For saving a file to this PC, opening it, and later for passing it to another cloud without a copy on disk.
/// <para>
/// The stream is of the file as it was opened (<see cref="NativeVault.VaultFile"/>): its length is that revision's, and
/// every read is of that revision. A file written over, replaced or deleted while it is read fails the read
/// (<see cref="StorageFileChangedException"/>); the stream never goes on with the other file's bytes.
/// </para>
/// </summary>
public sealed class VaultReadStream(NativeVault vault, NativeVault.VaultFile file) : Stream
{
    private readonly long length = file.Length;
    private long _position;

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        if (buffer.Length == 0 || (_position >= length && length > 0)) return 0;
        // (an empty file still goes to the vault once per read, which authenticates its header: a foreign file is not read as empty)
        if (_position >= length) { await vault.ReadAsync(file, 0, buffer[..1], cancellationToken); return 0; }
        var read = await vault.ReadAsync(file, _position, buffer[..(int)Math.Min(buffer.Length, length - _position)], cancellationToken);
        _position += read;
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override int Read(byte[] buffer, int offset, int count) => Task.Run(() => ReadAsync(buffer, offset, count)).GetAwaiter().GetResult();

    public override long Seek(long offset, SeekOrigin origin)
    {
        var target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(_position + offset),
            SeekOrigin.End => checked(length + offset),
            _ => throw new ArgumentException(null, nameof(origin))
        };
        if (target < 0) throw new IOException("An attempt was made to move the position before the beginning of the stream.");
        _position = target;
        return _position;
    }

    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>The file's opening ends with the stream (what was fetched ahead for it stops, its key is let go).</summary>
    protected override void Dispose(bool disposing)
    {
        if (disposing) file.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>
/// Something to upload into a vault: a file or folder of this PC (<see cref="LocalTransferSource"/>), or of another vault
/// (<see cref="VaultTransferSource"/>, for passing files between vaults and clouds without a copy on this PC).
/// </summary>
public interface ITransferSource
{
    string Name { get; }
    bool IsDirectory { get; }
    /// <summary>The file's size (0 for a folder).</summary>
    long Length { get; }
    DateTime? ModifiedUtc { get; }
    /// <summary>The path on this PC, when the source is a file or folder of this PC (for the checks before an upload).</summary>
    string? LocalPath { get; }
    Task<Stream> OpenReadAsync(CancellationToken cancellationToken);
    /// <summary>A folder's files and folders (nothing for a file).</summary>
    Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken);

    /// <summary>
    /// What the last <see cref="OpenReadAsync"/> opened, for a file of this PC (contract E): its folder's id and its own,
    /// read on the very handles its bytes were read through (null for anything else, a link among them: never removed
    /// for having been sent).
    /// </summary>
    OpenedSource? Opened => null;
}

/// <summary>
/// A file of this PC as it was opened to be sent (contract E): where it was, its folder's id (held while the file was
/// opened in it) and its own volume and 128-bit id, read on the handle the bytes were read through. A receipt of the
/// sending (<see cref="Upload.LocalCleanup.Verified.FromSend"/>) is made from this, never from the path afterwards.
/// </summary>
public sealed record OpenedSource(string Path, Windows.FileIdentity Parent, Windows.FileIdentity File, Windows.LocalFileStamp? Stamp = null);

/// <summary>A file or folder of this PC, read as it is uploaded (nothing is copied first).</summary>
public sealed class LocalTransferSource(string path, bool requireReceipt = true) : ITransferSource
{
    private readonly string _path = Path.GetFullPath(path).TrimEnd('\\');
    private readonly bool _requireReceipt = requireReceipt;

    public string Name
    {
        get
        {
            var name = Path.GetFileName(_path);
            return name.IsNormalized(System.Text.NormalizationForm.FormC) ? name : name.Normalize(System.Text.NormalizationForm.FormC);
        }
    }
    public bool IsDirectory => Directory.Exists(_path);
    public long Length => IsDirectory ? 0 : new FileInfo(_path).Length;
    public DateTime? ModifiedUtc => IsDirectory ? null : File.GetLastWriteTimeUtc(_path);
    public string? LocalPath => _path;

    public OpenedSource? Opened { get; private set; }

    /// <summary>For the tests: reads a handle's id in place of Windows (to stand for a volume that has no 128-bit ids).</summary>
    internal static readonly AsyncLocal<Func<Microsoft.Win32.SafeHandles.SafeFileHandle, Windows.FileIdentity>?> IdentityForTesting = new();

    /// <summary>
    /// The handle's volume and 128-bit file id, or null where the volume cannot give one (FAT32 and exFAT USB sticks and
    /// SD cards, Samba shares, other clouds' drives: FileIdInfo fails there). No other id stands in for it: the 64-bit
    /// numbers of GetFileInformationByHandle are made from a FAT file's place in its folder and can come back for
    /// another file after a delete, which would make a receipt (contract E) name a file that was never sent.
    /// </summary>
    private static Windows.FileIdentity? TryIdentity(Microsoft.Win32.SafeHandles.SafeFileHandle handle)
    {
        try { return IdentityForTesting.Value is { } replaced ? replaced(handle) : Windows.FileHandles.Identity(handle); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Opens the file for reading. For ordinary copies (<c>requireReceipt == false</c>), uses standard
    /// <see cref="FileStream"/> directly so every Windows filesystem (NTFS, exFAT, FAT32, ReFS, SMB, WSL, UDF, WebDAV,
    /// virtual drives) works without NTFS-only handle queries. For cuts (<c>requireReceipt == true</c>), captures the
    /// Contract E receipt (<see cref="Opened"/>) when the volume supports it, and falls back to ordinary reading with
    /// <see cref="Opened"/> left null (so the upload still succeeds and the source is safely kept) on volumes that do not.
    /// </summary>
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
    {
        Opened = null;
        if (!_requireReceipt)
            return Task.FromResult<Stream>(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, useAsync: true));

        Microsoft.Win32.SafeHandles.SafeFileHandle? handle = null;
        Microsoft.Win32.SafeHandles.SafeFileHandle? held = null;
        try { held = Windows.FileHandles.Open(Path.GetDirectoryName(_path)!, Windows.FileHandles.ReadAttributes, FileShare.Read | FileShare.Write, directory: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        try
        {
            using (var parent = held)
            {
                var parentId = parent is null ? null : TryIdentity(parent);
                // (opened as it is, not followed: a link or a cloud placeholder is opened again the usual way below)
                handle = Windows.FileHandles.Open(_path, Windows.FileHandles.GenericRead, FileShare.Read);
                var (_, tag) = Windows.FileHandles.AttributeTag(handle);
                if (tag != 0)
                {
                    var first = TryIdentity(handle);
                    handle.Dispose();
                    handle = File.OpenHandle(_path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    // (a placeholder of a cloud is the file itself, read through its provider; a link leads elsewhere: no
                    //  receipt. Both ids, before and after opening it again, are needed and must be the same.)
                    if (Windows.FileHandles.IsCloudTag(tag) && first is { } before && TryIdentity(handle) is { } after && after == before && parentId is { } folder)
                        Opened = new OpenedSource(_path, folder, before, Windows.FileHandles.CaptureStamp(handle));
                }
                else if (parentId is { } folder && TryIdentity(handle) is { } file)
                    Opened = new OpenedSource(_path, folder, file, Windows.FileHandles.CaptureStamp(handle));
            }
            return Task.FromResult<Stream>(new FileStream(handle, FileAccess.Read, 1 << 20, isAsync: false));
        }
        catch (IOException error) when (Windows.FileHandles.IsUnsupportedInfoError(error))
        {
            handle?.Dispose();
            Opened = null;
            return Task.FromResult<Stream>(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 20, useAsync: true));
        }
        catch
        {
            handle?.Dispose();
            Opened = null;
            throw;
        }
    }

    /// <summary>
    /// The folder's files and folders, leaving out junctions and symbolic links (they may loop back into the folder or
    /// lead elsewhere on the PC). OneDrive's and other clouds' online-only files are no links (they have no target) and are kept.
    /// </summary>
    public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken)
    {
        if (!IsDirectory) return Task.FromResult<IReadOnlyList<ITransferSource>>([]);
        var root = new DirectoryInfo(_path);
        if (IsLink(root)) return Task.FromResult<IReadOnlyList<ITransferSource>>([]);
        return Task.FromResult<IReadOnlyList<ITransferSource>>(root.EnumerateFileSystemInfos()
            .Where(child => !IsLink(child))
            .Select(child => (ITransferSource)new LocalTransferSource(child.FullName, _requireReceipt))
            .ToList());
    }

    private static bool IsLink(FileSystemInfo info)
    {
        try { return info.LinkTarget is not null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return true; }
    }
}
