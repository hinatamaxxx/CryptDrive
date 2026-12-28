using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;

namespace CryptDrive.Vault;

/// <summary>
/// The words of a search and how a name matches them: the query is split at spaces (ASCII and full-width "　"), and a
/// name matches when it contains every word, ignoring case (ordinal: the same on every PC, whatever its language).
/// </summary>
public static class VaultSearch
{
    private static readonly char[] Separators = [' ', '　'];

    /// <summary>The words of a query, in Unicode's composed form (NFC), the form the vault's names are in: a name typed in the other form is found all the same.</summary>
    public static string[] Tokens(string? query) =>
        (query ?? "").Normalize(System.Text.NormalizationForm.FormC).Split(Separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public static bool Matches(ReadOnlySpan<char> name, string[] tokens)
    {
        foreach (var token in tokens)
            if (!name.Contains(token, StringComparison.OrdinalIgnoreCase)) return false;
        return true;
    }

    public static bool Matches(string name, string query) => Matches(name, Tokens(query));

    /// <summary>Whether <paramref name="path"/> is inside <paramref name="folder"/> (at any depth; not the folder itself). Everything is inside the top ("").</summary>
    public static bool IsInside(string path, string folder) =>
        folder.Length == 0 ? path.Length > 0 : path.Length > folder.Length + 1 && path[folder.Length] == '/' && path.StartsWith(folder, StringComparison.Ordinal);
}

/// <summary>
/// Searching a whole vault (or a folder of it, with everything below) by name, as fast as memory allows. The vault keeps
/// an index of its decrypted names while it is unlocked: built once from the storage's tree, which a cloud learns in a
/// handful of bulk listings (<see cref="IVaultStorage.WarmTreeAsync"/>, <see cref="IVaultStorage.ListManyAsync"/>), with
/// the small files of each level (dir.c9r, name.c9s) read side by side. Every change made through a vault of the same
/// location marks the folders it touched, and the next search reads only those again. Entries whose encrypted files
/// did not change are taken over as they were (nothing decrypted or read again).
/// <para>
/// The index is a picture of the vault, made from it and never the other way round: nothing here tells the vault which
/// directory a path names (up to 1.0 a refresh wrote the paths it had read, some of them from before a rename, into the
/// vault's own table of directory ids; see NativeVault.Directories.cs). A refresh reads a folder again only where the
/// folder above it, read first, still lists it under that name and id; what is gone takes everything below it along.
/// </para>
/// <para>
/// Between sessions the index is kept on this PC only encrypted (AES-256-GCM, with a key derived from the vault's key
/// that never leaves memory): "CDSI", a version byte, a random 12-byte nonce, the 16-byte tag, then the encrypted
/// entries. Not a byte of a name, a path or a key is written in the clear. A search after unlocking answers from it at
/// once, and the vault is looked at again behind it. Locking the vault drops the index and wipes the key.
/// </para>
/// </summary>
public sealed partial class NativeVault
{
    /// <summary>
    /// An entry of an encrypted folder as the index keeps it: its encrypted name, what it decrypts to, and the times and
    /// sizes of the encrypted files it was read from (the same again: taken over without reading or decrypting).
    /// </summary>
    private sealed record IndexNode(string CipherName, string Name, bool IsDirectory, long Size, long ModifiedTicks, string? DirectoryId,
        long StampTicks, long StampSize, long NameStampTicks, long NameStampSize, string? RawName = null);

    /// <summary>A cleartext folder of the index: its id and its entries.</summary>
    private sealed record IndexFolder(string Path, string DirectoryId, IndexNode[] Nodes);

    /// <summary>Small files (dir.c9r, name.c9s) read side by side while the index is built.</summary>
    private const int IndexReadsAtOnce = 16;

    private static readonly byte[] IndexMagic = "CDSI"u8.ToArray();
    private const byte IndexFormatVersion = 1;
    private const int IndexHeaderSize = 4 + 1 + 12 + 16;

    /// <summary>
    /// Where the encrypted indexes are kept (%LOCALAPPDATA%\CryptDrive\vault-index); null keeps them in memory only.
    /// The tests point it at a folder of their own.
    /// </summary>
    internal static string? SearchIndexFolder { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive", "vault-index");

    /// <summary>The vaults (by location) that keep an index now: a change made through any vault of a location marks all of theirs.</summary>
    private static readonly ConcurrentDictionary<string, ConcurrentDictionary<NativeVault, byte>> Indexing = new(StringComparer.Ordinal);
    /// <summary>Locations mutated since their persisted disk index was last saved (ensures a reopened vault's first search reconciles instead of returning a stale copy).</summary>
    private static readonly ConcurrentDictionary<string, long> PendingReconcile = new(StringComparer.Ordinal);

    private readonly object _indexLock = new();
    private byte[] _indexKey = [];
    private Dictionary<string, IndexFolder>? _index;
    private readonly HashSet<string> _indexDirty = new(StringComparer.Ordinal);
    /// <summary>The vault left this PC (<see cref="DeleteSearchIndex"/>): nothing of its index is written here any more.</summary>
    private volatile bool _indexForgotten;
    /// <summary>One writer or deleter of the index files at a time: a copy is never written back after it was deleted with its vault.</summary>
    private static readonly object IndexFiles = new();

    /// <summary>
    /// The index was looked at again behind an answer given from this PC's copy (the first search after unlocking): what
    /// a search finds may be different now, so a search shown is asked again. Raised on a thread of the pool.
    /// </summary>
    public event Action? SearchRefreshed;
    /// <summary>The index came from this PC's copy or saw an unmapped remote change: the vault is looked at again until reconciliation succeeds.</summary>
    private bool _indexReconcile;
    private long _reconcileVersion;
    /// <summary>The one building or refreshing of the index under way (they never run side by side).</summary>
    private Task? _indexRun;
    private readonly CancellationTokenSource _indexCancel = new();

    private void InitializeSearch(byte[] rawKey)
    {
        var derived = HKDF.DeriveKey(HashAlgorithmName.SHA256, rawKey, 32, salt: null, info: "CryptDrive.SearchIndex.v1"u8.ToArray());
        lock (_indexLock) _indexKey = derived;
        // Register at open time so local mutations before the first SearchAsync mark _indexDirty (P1-10d).
        Indexing.GetOrAdd(_storage.Location, _ => new ConcurrentDictionary<NativeVault, byte>()).TryAdd(this, 0);
    }

    /// <summary>The file this vault's encrypted index is kept in (named by a hash of its location), or null.</summary>
    internal string? SearchIndexFile => SearchIndexFileOf(_storage.Location);

    /// <summary>The file the encrypted index of the vault whose storage is at <paramref name="storageLocation"/> is kept in, or null.</summary>
    private static string? SearchIndexFileOf(string storageLocation) => SearchIndexFolder is { Length: > 0 } folder
        ? Path.Combine(folder, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(storageLocation))).ToLowerInvariant() + ".bin")
        : null;

    /// <summary>
    /// A vault left this PC (taken off the list, or deleted): the encrypted copy of its search index goes too
    /// (vault-index\&lt;SHA-256 of its location&gt;.bin), and nothing of it is remembered in memory. The vault is locked
    /// first, so no index of it is being written meanwhile. A failure is only logged.
    /// </summary>
    public static void DeleteSearchIndex(string location)
    {
        if (location.Length == 0) return;
        // (the location as the list keeps it, and as its storage names itself: a full path, a normalized cloud location)
        var parsed = VaultLocation.Parse(location);
        string normalized;
        try { normalized = parsed.IsLocal ? Path.GetFullPath(location) : parsed.ToString(); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or PathTooLongException) { normalized = location; }
        lock (IndexFiles)
            foreach (var name in new[] { location, normalized }.Distinct(StringComparer.Ordinal))
            {
                // (a vault of the location still open, or still looking at itself, writes no copy from here on)
                PendingReconcile.TryRemove(name, out _);
                if (Indexing.TryRemove(name, out var vaults))
                    foreach (var vault in vaults.Keys) vault._indexForgotten = true;
                if (SearchIndexFileOf(name) is not { } file) continue;
                try { if (File.Exists(file)) File.Delete(file); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"The vault's search index kept on this PC could not be deleted: {CryptDrive.Windows.AppLog.Describe(error)}");
                }
            }
    }

    /// <summary>
    /// The files and folders inside <paramref name="rootFolder"/> (at any depth, not the folder itself; "" is the whole
    /// vault) whose names contain every word of <paramref name="query"/> (<see cref="VaultSearch"/>).
    /// </summary>
    public async Task<IReadOnlyList<Entry>> SearchAsync(string rootFolder, string query, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        var tokens = VaultSearch.Tokens(query);
        if (tokens.Length == 0) return [];
        rootFolder = Normalize(rootFolder);
        var index = await IndexAsync(cancellationToken).ConfigureAwait(false);
        var found = new List<Entry>();
        foreach (var (path, folder) in index)
        {
            if (path != rootFolder && !VaultSearch.IsInside(path, rootFolder)) continue;
            foreach (var node in folder.Nodes)
                if (VaultSearch.Matches(node.Name, tokens))
                    found.Add(new Entry(node.Name, path.Length == 0 ? node.Name : path + "/" + node.Name, node.IsDirectory, node.Size, new DateTime(node.ModifiedTicks, DateTimeKind.Utc)));
        }
        ThrowIfDisposed();
        return found;
    }

    /// <summary>
    /// A folder changed elsewhere (or is to be looked at again, "最新の情報に更新"): the next search reads it again, in every
    /// vault of this location that keeps an index.
    /// </summary>
    public void InvalidateSearch(string folder) => MarkIndexes(Normalize(folder));

    /// <summary>Something at <paramref name="path"/> was made, written, moved or deleted: its folder is read again by the next search.</summary>
    private void IndexChanged(string path) => MarkIndexes(VaultStorage.Parent(Normalize(path)));

    private void MarkIndexes(string folder)
    {
        PendingReconcile.AddOrUpdate(_storage.Location, 1, (_, count) => count + 1);
        if (!Indexing.TryGetValue(_storage.Location, out var vaults)) return;
        foreach (var vault in vaults.Keys)
            lock (vault._indexLock)
                if (!vault.IsDisposed) vault._indexDirty.Add(folder);
    }

    /// <summary>Marks every vault index of this location for full reconciliation (e.g. remote change in an uncached subfolder, P1-10d).</summary>
    private void MarkIndexReconcile()
    {
        PendingReconcile.AddOrUpdate(_storage.Location, 1, (_, count) => count + 1);
        if (!Indexing.TryGetValue(_storage.Location, out var vaults)) return;
        foreach (var vault in vaults.Keys)
            lock (vault._indexLock)
            {
                if (vault.IsDisposed) continue;
                vault._indexReconcile = true;
                vault._reconcileVersion++;
                vault._indexDirty.Add("");
            }
    }

    /// <summary>
    /// The index, up to date with every change made through this location's vaults. The first time it is read from this
    /// PC's encrypted copy when there is one (the vault is then looked at again in the background) or built; after
    /// changes, only the folders they touched are read again. A search never waits for the background look.
    /// </summary>
    private async Task<Dictionary<string, IndexFolder>> IndexAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            Task run;
            lock (_indexLock)
            {
                ThrowIfDisposed();
                var running = _indexRun is { IsCompleted: false };
                if (_index is { } ready && _indexDirty.Count == 0)
                {
                    if (_indexReconcile && !running) _indexRun = Task.Run(RunIndexAsync);
                    return ready;
                }
                if (!running) _indexRun = Task.Run(RunIndexAsync);
                run = _indexRun!;
            }
            await run.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RunIndexAsync()
    {
        var token = _indexCancel.Token;
        Dictionary<string, IndexFolder>? current;
        string[] dirty;
        bool reconcile;
        long reconcileVersion;
        var hasPending = PendingReconcile.TryGetValue(_storage.Location, out var pendingVersion);
        lock (_indexLock)
        {
            if (IsDisposed) return;
            current = _index;
            dirty = [.. _indexDirty];
            _indexDirty.Clear();
            reconcile = current is not null && _indexReconcile;
            reconcileVersion = _reconcileVersion;
        }
        try
        {
            if (current is null)
            {
                if (LoadIndex() is { } loaded)
                {
                    lock (_indexLock)
                    {
                        if (IsDisposed) return;
                        _index = loaded;
                        _indexReconcile = true;
                        _reconcileVersion++;
                        foreach (var folder in dirty) _indexDirty.Add(folder);
                        if (hasPending) _indexDirty.Add("");
                    }
                    return;
                }
                await _storage.WarmTreeAsync(token).ConfigureAwait(false);
                var built = new Dictionary<string, IndexFolder>(StringComparer.Ordinal);
                await RefreshIndexAsync(built, null, [("", "")], full: true, token).ConfigureAwait(false);
                PublishIndex(built, clearReconcile: true, reconcileVersion, hasPending, pendingVersion);
                return;
            }
            var work = new Dictionary<string, IndexFolder>(current, StringComparer.Ordinal);
            if (reconcile)
            {
                await _storage.WarmTreeAsync(token).ConfigureAwait(false);
                await RefreshIndexAsync(work, current, [("", "")], full: true, token).ConfigureAwait(false);
            }
            else
            {
                // Each folder marked, or the nearest folder above it that the index has (a folder new since is found from there).
                var start = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var folder in dirty)
                {
                    var known = folder;
                    while (!work.ContainsKey(known) && known.Length > 0) known = VaultStorage.Parent(known);
                    if (work.TryGetValue(known, out var indexed)) start.TryAdd(known, indexed.DirectoryId);
                }
                // From the top down, one depth at a time: a folder is read again only when the folder above it (read
                // again before it, when it was marked too) still lists it under this name and id. What the index held
                // for a path is no proof that the path is still there: a folder renamed meanwhile keeps its id and its
                // contents, and read under its old path it would bring that path back to life.
                foreach (var depth in start.GroupBy(pair => DepthOf(pair.Key)).OrderBy(group => group.Key))
                {
                    var level = depth.Where(pair => pair.Key.Length == 0 || StillListed(work, pair.Key, pair.Value)).Select(pair => (pair.Key, pair.Value)).ToList();
                    if (level.Count > 0) await RefreshIndexAsync(work, current, level, full: false, token).ConfigureAwait(false);
                }
            }
            PublishIndex(work, clearReconcile: reconcile, reconcileVersion, hasPending, pendingVersion);
            if (reconcile) SearchRefreshed?.Invoke();
        }
        catch (Exception error) when (!IsDisposed)
        {
            lock (_indexLock)
                foreach (var folder in dirty) _indexDirty.Add(folder);
            // (the look behind a copy from this PC: the copy keeps answering; _indexReconcile stays true for the next search)
            if (reconcile && dirty.Length == 0 && error is IOException or HttpRequestException or CryptographicException or UnauthorizedAccessException or OperationCanceledException)
            {
                Console.Error.WriteLine($"Could not look at the vault again for its search index: {CryptDrive.Windows.AppLog.Describe(error)}");
                return;
            }
            throw;
        }
    }

    private static int DepthOf(string path) => path.Length == 0 ? 0 : path.Count(c => c == '/') + 1;

    /// <summary>Whether the index's folder above <paramref name="path"/> lists a directory of that name with that id.</summary>
    private static bool StillListed(Dictionary<string, IndexFolder> work, string path, string id) =>
        work.TryGetValue(VaultStorage.Parent(path), out var parent) &&
        parent.Nodes.Any(node => node.IsDirectory && node.DirectoryId == id && node.Name == VaultStorage.Name(path));

    /// <summary>The index built or refreshed becomes the one searched, and its encrypted copy is kept on this PC.</summary>
    private void PublishIndex(Dictionary<string, IndexFolder> index, bool clearReconcile, long reconcileVersion, bool hasPending, long pendingVersion)
    {
        lock (_indexLock)
        {
            if (IsDisposed) return;
            _index = index;
            if (clearReconcile && _reconcileVersion == reconcileVersion) _indexReconcile = false;
        }
        if (SaveIndex(index) && hasPending)
            PendingReconcile.TryRemove(new KeyValuePair<string, long>(_storage.Location, pendingVersion));
    }

    /// <summary>
    /// Reads the folders of <paramref name="level"/> (path, id) again, and the folders below them that are new (all of
    /// them when <paramref name="full"/>), level by level: each level's encrypted folders in one bulk listing, their
    /// entries resolved side by side. Entries unchanged since <paramref name="previous"/> are taken over as they were.
    /// </summary>
    private async Task RefreshIndexAsync(Dictionary<string, IndexFolder> work, IReadOnlyDictionary<string, IndexFolder>? previous,
        List<(string Path, string Id)> level, bool full, CancellationToken token)
    {
        var reached = new HashSet<string>(StringComparer.Ordinal);
        // Every directory is read once in a walk: a vault whose directories lead back into themselves (damaged, or
        // crafted) ends, and no path is followed deeper than MaxDepth.
        var walked = level.Select(folder => folder.Id).ToHashSet(StringComparer.Ordinal);
        while (level.Count > 0)
        {
            token.ThrowIfCancellationRequested();
            ThrowIfDisposed();
            var cipherFolders = level.Select(folder => CipherDirectory(folder.Id)).ToArray();
            var listings = await _storage.ListManyAsync(cipherFolders, token).ConfigureAwait(false);
            var jobs = new List<(int Folder, StorageEntry Item)>();
            var known = new Dictionary<string, IndexNode>?[level.Count];
            for (var index = 0; index < level.Count; index++)
            {
                foreach (var item in listings.GetValueOrDefault(cipherFolders[index]) ?? []) jobs.Add((index, item));
                // (names are encrypted with their folder's id: only a folder of the same id can lend its entries)
                if (previous?.GetValueOrDefault(level[index].Path) is { } before && before.DirectoryId == level[index].Id)
                    known[index] = before.Nodes.ToDictionary(node => node.CipherName, StringComparer.Ordinal);
            }
            var resolved = new IndexNode?[jobs.Count];
            await Parallel.ForEachAsync(Enumerable.Range(0, jobs.Count), new ParallelOptions { MaxDegreeOfParallelism = IndexReadsAtOnce, CancellationToken = token },
                async (job, cancellation) =>
                {
                    var (folder, item) = jobs[job];
                    resolved[job] = await ResolveNodeAsync(level[folder].Id, cipherFolders[folder], item, known[folder]?.GetValueOrDefault(item.Name), cancellation).ConfigureAwait(false);
                }).ConfigureAwait(false);

            var nodes = new List<IndexNode>[level.Count];
            for (var index = 0; index < level.Count; index++) nodes[index] = [];
            for (var job = 0; job < jobs.Count; job++)
                if (resolved[job] is { } node) nodes[jobs[job].Folder].Add(node);

            var next = new List<(string Path, string Id)>();
            var gone = new List<string>();
            for (var index = 0; index < level.Count; index++)
            {
                var (path, id) = level[index];
                var before = work.GetValueOrDefault(path);
                var folderNodes = DeduplicateIndexNodes(id, nodes[index]);
                work[path] = new IndexFolder(path, id, folderNodes);
                reached.Add(path);
                var folders = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var node in folderNodes.Where(node => node is { IsDirectory: true, DirectoryId: not null }))
                {
                    var child = VaultStorage.Combine(path, node.Name);
                    folders[child] = node.DirectoryId!;
                    var stale = work.TryGetValue(child, out var indexed) && indexed.DirectoryId != node.DirectoryId;
                    if (stale) gone.Add(child);
                    if ((full || stale || indexed is null) && DepthOf(child) <= MaxDepth && walked.Add(node.DirectoryId!)) next.Add((child, node.DirectoryId!));
                }
                if (before is null) continue;
                foreach (var node in before.Nodes.Where(node => node.IsDirectory))
                {
                    var child = VaultStorage.Combine(path, node.Name);
                    if (!folders.ContainsKey(child)) gone.Add(child);
                }
            }
            // (after the whole level: a folder gone takes everything below it along, then is read anew if it is back;
            // nothing below a folder that is gone is carried on to be read under its old path)
            foreach (var folder in gone) RemoveIndexed(work, folder);
            level = gone.Count == 0 ? next : next.Where(item => !gone.Any(folder => VaultSearch.IsInside(item.Path, folder))).ToList();
        }
        if (full)
            foreach (var path in work.Keys.Where(path => !reached.Contains(path)).ToArray()) work.Remove(path);
    }

    /// <summary>
    /// Deduplicates index entries that normalize to the same NFC name using the exact same priority order as
    /// <see cref="FindLiveNodeAsync"/> and <see cref="EntriesAsync"/> (canonical NFC &gt; pure FormD NFD &gt;
    /// mixed/compatibility forms ordered by <see cref="StringComparer.Ordinal"/>) and remembers only the winning raw name.
    /// </summary>
    private IndexNode[] DeduplicateIndexNodes(string folderId, List<IndexNode> list)
    {
        if (list.Count == 0) return [];
        var chosen = new Dictionary<string, IndexNode>(list.Count, StringComparer.Ordinal);
        foreach (var node in list)
        {
            if (!chosen.TryGetValue(node.Name, out var existing) || IndexNodeBeats(folderId, node, existing))
                chosen[node.Name] = node;
        }
        foreach (var winner in chosen.Values)
            if (winner.RawName is { } raw) RememberRawName(folderId, winner.Name, raw);
        return [.. chosen.Values];
    }

    private bool IndexNodeBeats(string folderId, IndexNode candidate, IndexNode current)
    {
        var (candRank, candKey) = IndexNodeOrderKey(folderId, candidate);
        var (currRank, currKey) = IndexNodeOrderKey(folderId, current);
        return candRank != currRank
            ? candRank < currRank
            : StringComparer.Ordinal.Compare(candKey, currKey) < 0;
    }

    private (int Rank, string TieKey) IndexNodeOrderKey(string folderId, IndexNode node)
    {
        if (node.RawName is { } raw)
            return (RawNameRank(node.Name, raw), raw);
        var canonicalCipher = VaultStorage.Name(Node(folderId, node.Name).NodePath);
        if (string.Equals(node.CipherName, canonicalCipher, StringComparison.Ordinal))
            return (0, node.Name);
        if (AlternateNfdName(node.Name) is { } nfd &&
            string.Equals(node.CipherName, VaultStorage.Name(Node(folderId, nfd, raw: true).NodePath), StringComparison.Ordinal))
            return (1, nfd);
        if (node.CipherName.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) && node.CipherName.Length > 4)
        {
            try
            {
                var decrypted = _format.DecryptName(node.CipherName[..^4], folderId);
                return (RawNameRank(node.Name, decrypted), decrypted);
            }
            catch (Exception error) when (IsNotAnEntry(error) || error is ObjectDisposedException) { }
        }
        return (2, node.CipherName);
    }

    private static void RemoveIndexed(Dictionary<string, IndexFolder> work, string folder)
    {
        foreach (var path in work.Keys.Where(path => path == folder || VaultStorage.Parent(path) is var parent && (parent == folder || VaultSearch.IsInside(parent, folder))).ToArray())
            work.Remove(path);
    }

    /// <summary>
    /// One entry of an encrypted folder, as <see cref="EntryOfAsync"/> reads it (and left out where it is left out), with
    /// the id of a directory: taken over from <paramref name="known"/> when its encrypted files have the same times and
    /// sizes as then.
    /// </summary>
    private async Task<IndexNode?> ResolveNodeAsync(string folderId, string cipherFolder, StorageEntry item, IndexNode? known, CancellationToken token)
    {
        try
        {
            // (another file of a name that is taken: it gets a name of its own when its folder is listed; see NameRivalFilesAsync)
            if (item.ConflictOf is not null || item.Name.Equals("dirid.c9r", StringComparison.OrdinalIgnoreCase)) return null;
            string encrypted;
            bool isDirectory;
            long size;
            var modified = item.ModifiedUtc;
            string? directoryId = null;
            long stampTicks, stampSize, nameTicks = 0, nameSize = 0;
            if (item.Name.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase) && item.IsDirectory)
            {
                var node = In(cipherFolder, item.Name);
                if (await _storage.FindAsync(In(node, "name.c9s"), token).ConfigureAwait(false) is not { IsDirectory: false } nameFile) return null;
                var contents = await _storage.FindAsync(In(node, "contents.c9r"), token).ConfigureAwait(false);
                var marker = contents is null ? await _storage.FindAsync(In(node, "dir.c9r"), token).ConfigureAwait(false) : null;
                var payload = contents ?? marker;
                // Neither a file's contents nor a directory's id: a long name whose writing was cut short. No entry.
                if (payload is null) return null;
                (nameTicks, nameSize) = (nameFile.ModifiedUtc.Ticks, nameFile.Size);
                (stampTicks, stampSize) = (payload.ModifiedUtc.Ticks, payload.Size);
                if (known is not null && known.NameStampTicks == nameTicks && known.NameStampSize == nameSize && known.StampTicks == stampTicks && known.StampSize == stampSize
                    && known.IsDirectory == (contents is null)
                    && (known.RawName is not null || Ascii.IsValid(known.Name))) return known;
                encrypted = Encoding.UTF8.GetString(await _storage.ReadSmallAsync(In(node, "name.c9s"), token).ConfigureAwait(false)).Trim();
                if (!encrypted.EndsWith(".c9r", StringComparison.Ordinal) || encrypted.Length <= 4 ||
                    !string.Equals(CryptomatorFormat.ShortenedName(encrypted), item.Name, StringComparison.Ordinal)) return null;
                isDirectory = contents is null;
                size = contents is null ? 0 : CryptomatorFormat.ListedSize(contents.Size);
                if (contents is not null) modified = contents.ModifiedUtc;
                if (marker is { IsDirectory: false }) directoryId = await ReadDirectoryIdAsync(In(node, "dir.c9r"), token).ConfigureAwait(false);
            }
            else if (item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase))
            {
                encrypted = item.Name;
                isDirectory = item.IsDirectory;
                size = isDirectory ? 0 : CryptomatorFormat.ListedSize(item.Size);
                if (isDirectory)
                {
                    var marker = await _storage.FindAsync(In(In(cipherFolder, item.Name), "dir.c9r"), token).ConfigureAwait(false);
                    // (a folder without its dir.c9r is no directory of the vault: skipped locally and remotely, consistent with EntryOfAsync, P1-10c)
                    if (marker is not { IsDirectory: false }) return null;
                    (stampTicks, stampSize) = (marker.ModifiedUtc.Ticks, marker.Size);
                    if (known is not null && known.IsDirectory && known.StampTicks == stampTicks && known.StampSize == stampSize) return known;
                    directoryId = await ReadDirectoryIdAsync(In(In(cipherFolder, item.Name), "dir.c9r"), token).ConfigureAwait(false);
                }
                else
                {
                    (stampTicks, stampSize) = (item.ModifiedUtc.Ticks, item.Size);
                    if (known is not null && !known.IsDirectory && known.StampTicks == stampTicks && known.StampSize == stampSize) return known;
                }
            }
            else return null;
            if (encrypted.Length <= 4) return null;
            var rawName = _format.DecryptName(encrypted[..^4], folderId);
            if (!IsSafeName(rawName)) return null;
            var name = rawName.IsNormalized(NormalizationForm.FormC) ? rawName : rawName.Normalize(NormalizationForm.FormC);
            if (!ReferenceEquals(name, rawName) && !IsSafeName(name)) return null;
            return new IndexNode(item.Name, name, isDirectory, size, modified.Ticks, directoryId, stampTicks, stampSize, nameTicks, nameSize, rawName);
        }
        // (what is no entry is left out; what could not be read just now fails the refresh, which is then run again: see IsNotAnEntry)
        catch (Exception error) when (IsNotAnEntry(error)) { return null; }
    }

    private async Task<string> ReadDirectoryIdAsync(string marker, CancellationToken token) =>
        Encoding.UTF8.GetString(await _storage.ReadSmallAsync(marker, token).ConfigureAwait(false)).Trim();

    // ---------------------------------------------------------------- the encrypted copy on this PC

    /// <summary>Writes the index's encrypted copy (under a temporary name first, then swapped in). A failure is only logged.</summary>
    private bool SaveIndex(Dictionary<string, IndexFolder> index)
    {
        if (SearchIndexFile is not { } file) return true;
        var plain = SerializeIndex(index);
        try
        {
            var sealedIndex = new byte[IndexHeaderSize + plain.Length];
            IndexMagic.CopyTo(sealedIndex, 0);
            sealedIndex[4] = IndexFormatVersion;
            RandomNumberGenerator.Fill(sealedIndex.AsSpan(5, 12));
            lock (_indexLock)
            {
                if (IsDisposed) return false;
                using var gcm = new AesGcm(_indexKey, 16);
                gcm.Encrypt(sealedIndex.AsSpan(5, 12), plain, sealedIndex.AsSpan(IndexHeaderSize), sealedIndex.AsSpan(17, 16), sealedIndex.AsSpan(0, 5));
            }
            lock (IndexFiles)
            {
                // Locked, or taken off this PC, meanwhile: no copy is written (one deleted with its vault never comes back).
                if (IsDisposed || _indexForgotten) return false;
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                var temporary = file + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
                try
                {
                    File.WriteAllBytes(temporary, sealedIndex);
                    File.Move(temporary, file, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Console.Error.WriteLine($"Could not keep the vault's search index on this PC: {CryptDrive.Windows.AppLog.Describe(error)}");
            return false;
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    /// <summary>The index from this PC's encrypted copy; null when there is none, or it does not open with this vault's key.</summary>
    private Dictionary<string, IndexFolder>? LoadIndex()
    {
        if (SearchIndexFile is not { } file || !File.Exists(file)) return null;
        byte[] sealedIndex;
        try { sealedIndex = File.ReadAllBytes(file); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        if (sealedIndex.Length < IndexHeaderSize || !sealedIndex.AsSpan(0, 4).SequenceEqual(IndexMagic) || sealedIndex[4] != IndexFormatVersion) return null;
        var plain = new byte[sealedIndex.Length - IndexHeaderSize];
        try
        {
            lock (_indexLock)
            {
                if (IsDisposed) return null;
                using var gcm = new AesGcm(_indexKey, 16);
                gcm.Decrypt(sealedIndex.AsSpan(5, 12), sealedIndex.AsSpan(IndexHeaderSize), sealedIndex.AsSpan(17, 16), plain, sealedIndex.AsSpan(0, 5));
            }
            return DeserializeIndex(plain);
        }
        // (another vault's copy at this place, or a damaged one: built anew and written over)
        catch (Exception error) when (error is CryptographicException or EndOfStreamException or FormatException or ArgumentException or IOException) { return null; }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    private static byte[] SerializeIndex(Dictionary<string, IndexFolder> index)
    {
        var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            writer.Write(index.Count);
            foreach (var folder in index.Values)
            {
                writer.Write(folder.Path);
                writer.Write(folder.DirectoryId);
                writer.Write(folder.Nodes.Length);
                foreach (var node in folder.Nodes)
                {
                    writer.Write(node.CipherName);
                    writer.Write(node.RawName ?? node.Name);
                    writer.Write((byte)((node.IsDirectory ? 1 : 0) | (node.DirectoryId is null ? 0 : 2)));
                    writer.Write(node.Size);
                    writer.Write(node.ModifiedTicks);
                    if (node.DirectoryId is { } id) writer.Write(id);
                    writer.Write(node.StampTicks);
                    writer.Write(node.StampSize);
                    writer.Write(node.NameStampTicks);
                    writer.Write(node.NameStampSize);
                }
            }
        }
        var plain = stream.ToArray();
        CryptographicOperations.ZeroMemory(stream.GetBuffer());
        return plain;
    }

    private Dictionary<string, IndexFolder> DeserializeIndex(byte[] plain)
    {
        using var reader = new BinaryReader(new MemoryStream(plain, writable: false), Encoding.UTF8);
        var count = reader.ReadInt32();
        if (count < 0) throw new FormatException("A damaged search index.");
        var index = new Dictionary<string, IndexFolder>(count, StringComparer.Ordinal);
        for (var folder = 0; folder < count; folder++)
        {
            var path = reader.ReadString();
            var id = reader.ReadString();
            var nodes = new IndexNode[reader.ReadInt32()];
            for (var at = 0; at < nodes.Length; at++)
            {
                var cipherName = reader.ReadString();
                var rawName = reader.ReadString();
                var name = rawName.IsNormalized(NormalizationForm.FormC) ? rawName : rawName.Normalize(NormalizationForm.FormC);
                string? resolvedRaw = null;
                if (!string.Equals(rawName, name, StringComparison.Ordinal) && IsSafeName(rawName) && IsSafeName(name))
                {
                    resolvedRaw = rawName;
                    RememberRawName(id, name, rawName);
                }
                else if (cipherName.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase) && IsSafeName(rawName))
                {
                    resolvedRaw = rawName;
                }
                else if (!Ascii.IsValid(name) && cipherName.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) && cipherName.Length > 4)
                {
                    try
                    {
                        var decrypted = _format.DecryptName(cipherName[..^4], id);
                        if (IsSafeName(decrypted) && string.Equals(Normalize(decrypted), name, StringComparison.Ordinal))
                        {
                            resolvedRaw = decrypted;
                            RememberRawName(id, name, decrypted);
                        }
                    }
                    catch (Exception error) when (IsNotAnEntry(error) || error is ObjectDisposedException) { }
                }
                var flags = reader.ReadByte();
                var size = reader.ReadInt64();
                var modified = reader.ReadInt64();
                var directoryId = (flags & 2) != 0 ? reader.ReadString() : null;
                nodes[at] = new IndexNode(cipherName, name, (flags & 1) != 0, size, modified, directoryId, reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64(), resolvedRaw);
            }
            index[path] = new IndexFolder(path, id, nodes);
        }
        if (reader.BaseStream.Position != plain.Length) throw new FormatException("A damaged search index.");
        return index;
    }

    /// <summary>Locking: the index is dropped (nothing of it stays in memory) and its key wiped; a building under way stops.</summary>
    private void DisposeSearch()
    {
        lock (_indexLock)
        {
            _index = null;
            _indexDirty.Clear();
            CryptographicOperations.ZeroMemory(_indexKey);
        }
        _indexCancel.Cancel();
        if (Indexing.TryGetValue(_storage.Location, out var vaults)) vaults.TryRemove(this, out _);
    }

    /// <summary>For the tests: the folders the index holds (0 before it is built and after locking), whether its key is wiped, and the run under way.</summary>
    internal int SearchIndexFoldersForTesting { get { lock (_indexLock) return _index?.Count ?? 0; } }
    internal bool SearchIndexKeyWipedForTesting { get { lock (_indexLock) return _indexKey.All(value => value == 0); } }
    internal Task SearchIndexIdleForTesting() { lock (_indexLock) return _indexRun ?? Task.CompletedTask; }
}
