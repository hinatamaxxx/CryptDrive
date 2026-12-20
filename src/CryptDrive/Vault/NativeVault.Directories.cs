using System.Collections.Concurrent;
using System.Text;

namespace CryptDrive.Vault;

/// <summary>
/// Which directory a cleartext path names. In a Cryptomator vault a directory's contents live in a folder named after
/// its id (d/XX/YYYY…), and only its name entry (the dir.c9r in its parent's folder) says which path that id has. A
/// rename or a move changes the name entry and nothing else: the folder of the id stays where it was.
/// <para>
/// Up to 1.0 the vault kept a table "path → id" and believed it as long as the id's folder existed. After a rename the
/// old path's id still had its folder, so the old path went on naming the renamed directory: deleting the old name
/// deleted the renamed directory's files, and saving into a new folder of the old name wrote into the renamed one.
/// The search index, which is derived from the vault, even wrote its (older) paths into that table.
/// </para>
/// <para>
/// So the rule is built in here: a path names a directory only when, from the vault's top down, every part of it has
/// a dir.c9r in its parent's folder, read through the storage as it is known now (<see cref="DirectoryTable.ChainAsync"/>).
/// What is remembered of ids is only where to look first; it never answers. And the table is closed: the map is a
/// private field of <see cref="DirectoryTable"/>, which no other part of the vault (its search index, its reads, its
/// listings) can write to. ArchitectureInvariantTests checks that it stays so.
/// </para>
/// </summary>
public sealed partial class NativeVault
{
    /// <summary>The deepest path a vault is followed down (a vault that loops back into itself ends there at the latest).</summary>
    internal const int MaxDepth = 256;

    private readonly DirectoryTable _directories;

    /// <summary>Encrypted names made before (a name's encryption is the same every time), so a look-up does not encrypt its path again.</summary>
    private readonly ConcurrentDictionary<(string ParentId, string Name, bool Raw), (string NodePath, string EncryptedName, bool Shortened)> _nodes = new();

    /// <summary>Non-NFC, non-pure-NFD decrypted raw names (mixed NFC+NFD or CJK compatibility) learned from listings and index loads.</summary>
    private readonly ConcurrentDictionary<(string ParentId, string NfcName), string> _rawNames = new();

    private sealed class DirectoryTable(NativeVault vault)
    {
        /// <summary>Generations of every table so far: a vault opened again (a new table) starts past all of them.</summary>
        private static long s_generations;

        /// <summary>Guards <see cref="_seen"/>, <see cref="_registered"/>, the generation and <see cref="_forgets"/>.</summary>
        private readonly object _gate = new();

        /// <summary>
        /// Ids proven by their name entries the last time each path was resolved: only for
        /// <see cref="PathOfFolder"/> (which path an encrypted folder belongs to, to list it again). Never an answer to
        /// "which directory is this path". Each with the number of its registration (see <see cref="TryForget"/>).
        /// </summary>
        private readonly Dictionary<string, string> _seen = new(StringComparer.Ordinal);
        /// <summary>Reverse lookup: encrypted folder path (d/XX/YYYY…) → cleartext path, for O(1) <see cref="PathOfFolder"/>.</summary>
        private readonly Dictionary<string, string> _byFolder = new(StringComparer.Ordinal);
        private readonly Dictionary<string, long> _registered = new(StringComparer.Ordinal);
        private long _registrations;

        /// <summary>
        /// Goes up with every forgetting (a move, a delete, a change elsewhere, a lock). A resolution takes it when it
        /// starts and registers what it read only when no forgetting since touched its path (contract A).
        /// </summary>
        private long _directoryGeneration = Interlocked.Add(ref s_generations, 1L << 32);

        /// <summary>The recent forgettings (generation, path), so a resolution can tell whether one of them touched its path.</summary>
        private readonly Queue<(long Generation, string Path)> _forgets = new();
        private long _oldestForget = long.MaxValue;
        private const int MaxForgets = 512;

        /// <summary>
        /// The ids of the directories from the vault's top down to <paramref name="path"/> (the root's "" first), each
        /// read from the dir.c9r its parent's folder holds for its name; null when a part of the path has none (no such
        /// directory), when the path is deeper than <see cref="MaxDepth"/>, or when an id comes twice on the way (a
        /// directory inside itself: a damaged or crafted vault).
        /// <para>
        /// Resolved in one generation (contract A): the generation is taken under the gate before anything is read, the
        /// (path, id) pairs read are kept aside, and only under the gate again, when no forgetting since touched the
        /// path, are they registered and the answer given. Otherwise the path is resolved once more from the top; a
        /// second change meanwhile is <see cref="DirectoryChangingException"/> (the caller tries later). Nothing is
        /// awaited under the gate.
        /// </para>
        /// </summary>
        public async Task<IReadOnlyList<string>?> ChainAsync(string path, CancellationToken cancellationToken) =>
            (await ChainWithLinksAsync(path, cancellationToken).ConfigureAwait(false))?.Chain;

        public async Task<(IReadOnlyList<string> Chain, IReadOnlyList<AncestorLink> Links)?> ChainWithLinksAsync(string path, CancellationToken cancellationToken)
        {
            if (path.Length == 0) return ([""], Array.Empty<AncestorLink>());
            for (var attempt = 0; ; attempt++)
            {
                long generation, registrations;
                lock (_gate) (generation, registrations) = (_directoryGeneration, _registrations);
                var (chain, links, found, missing) = await WalkAsync(path, cancellationToken).ConfigureAwait(false);
                if (vault.BeforeDirectoryRegistration is { } hook) await hook().ConfigureAwait(false);
                lock (_gate)
                {
                    if (!TouchedSince(generation, path))
                    {
                        if (chain is not null)
                            foreach (var (seenPath, id) in found)
                            {
                                if (_seen.TryGetValue(seenPath, out var previousId) && previousId != id)
                                {
                                    var oldFolder = vault.CipherDirectory(previousId);
                                    if (_byFolder.TryGetValue(oldFolder, out var mapped) && mapped == seenPath) _byFolder.Remove(oldFolder);
                                }
                                _seen[seenPath] = id;
                                _byFolder[vault.CipherDirectory(id)] = seenPath;
                                _registered[seenPath] = ++_registrations;
                            }
                        // (what was not there: forgotten, unless a resolution that began later registered it meanwhile)
                        else if (missing is not null) TryForget(missing, registrations);
                        return chain is null ? null : (chain, links);
                    }
                }
                if (attempt >= 1) throw new DirectoryChangingException(path);
            }
        }

        /// <summary>Reads the chain of name entries down to the path; registers nothing.</summary>
        private async Task<(IReadOnlyList<string>? Chain, List<AncestorLink> Links, List<(string Path, string Id)> Found, string? Missing)> WalkAsync(string path, CancellationToken cancellationToken)
        {
            var chain = new List<string> { "" };
            var links = new List<AncestorLink>();
            var found = new List<(string, string)>();
            var parts = path.Split('/');
            if (parts.Length > MaxDepth) return (null, links, found, null);
            var current = "";
            foreach (var part in parts)
            {
                var parentId = chain[^1];
                var parentPath = current;
                current = VaultStorage.Combine(current, part);
                var liveDir = await vault.FindLiveDirectoryNodeAsync(parentId, part, cancellationToken).ConfigureAwait(false);
                if (liveDir is null) return (null, links, found, current);
                var node = liveDir.Value.Node.NodePath;
                var marker = liveDir.Value.MarkerPath;
                if (liveDir.Value.Node.Shortened
                    && await vault._storage.FindAsync(In(node, "contents.c9r"), cancellationToken).ConfigureAwait(false) is not null)
                    return (null, links, found, current);
                // Two PCs made a directory of this name at the same moment: each keeps its own contents, under a name of its own.
                if (vault._storage.Rivals(marker) is { Count: > 0 } rivals) await vault.NameRivalDirectoriesAsync(parentPath, parentId, part, node, rivals, cancellationToken).ConfigureAwait(false);
                var id = Encoding.UTF8.GetString(await vault._storage.ReadSmallAsync(marker, cancellationToken).ConfigureAwait(false)).Trim();
                if (id.Length == 0 || chain.Contains(id)) return (null, links, found, current);
                found.Add((current, id));
                links.Add(new AncestorLink(node, id));
                chain.Add(id);
            }
            return (chain, links, found, null);
        }

        /// <summary>Whether a forgetting after <paramref name="generation"/> touched <paramref name="path"/> (it, or a directory above it). Under the gate.</summary>
        private bool TouchedSince(long generation, string path)
        {
            if (_directoryGeneration == generation) return false;
            // (older than what is kept of the forgettings: taken as touched)
            if (generation < _oldestForget - 1) return true;
            foreach (var (at, forgotten) in _forgets)
                if (at > generation && (forgotten.Length == 0 || path == forgotten || path.StartsWith(forgotten + "/", StringComparison.Ordinal))) return true;
            return false;
        }

        /// <summary>
        /// A resolution found <paramref name="path"/> missing: what was seen of it and below is dropped, except what a
        /// resolution that began after this one (registration number above <paramref name="registrations"/>) registered:
        /// a late failure never undoes a newer success. Under the gate.
        /// </summary>
        private void TryForget(string path, long registrations)
        {
            foreach (var key in _seen.Keys.Where(key => key == path || key.StartsWith(path + "/", StringComparison.Ordinal)).ToArray())
                if (_registered.GetValueOrDefault(key) <= registrations)
                {
                    if (_seen.Remove(key, out var oldId))
                    {
                        var oldFolder = vault.CipherDirectory(oldId);
                        if (_byFolder.TryGetValue(oldFolder, out var mapped) && mapped == key) _byFolder.Remove(oldFolder);
                    }
                    _registered.Remove(key);
                }
        }

        /// <summary>
        /// What was seen of a path and everything below it no longer counts (it was moved, deleted, or changed elsewhere):
        /// dropped, and the generation goes up, so a resolution under way through the path registers nothing.
        /// </summary>
        public void Forget(string path)
        {
            lock (_gate)
            {
                var generation = ++_directoryGeneration;
                _forgets.Enqueue((generation, path));
                if (_oldestForget == long.MaxValue) _oldestForget = generation;
                while (_forgets.Count > MaxForgets) _oldestForget = _forgets.Dequeue().Generation + 1;
                if (path.Length == 0)
                {
                    _seen.Clear();
                    _byFolder.Clear();
                    _registered.Clear();
                    return;
                }
                foreach (var key in _seen.Keys.Where(key => key == path || key.StartsWith(path + "/", StringComparison.Ordinal)).ToArray())
                {
                    if (_seen.Remove(key, out var oldId))
                    {
                        var oldFolder = vault.CipherDirectory(oldId);
                        if (_byFolder.TryGetValue(oldFolder, out var mapped) && mapped == key) _byFolder.Remove(oldFolder);
                    }
                    _registered.Remove(key);
                }
            }
        }

        /// <summary>The generation now (for the tests: it goes up with every forgetting).</summary>
        public long Generation
        {
            get { lock (_gate) return _directoryGeneration; }
        }

        /// <summary>The path whose directory was last seen to have its entries in <paramref name="cipherDirectory"/> (d/XX/YYYY…), to look at it again; "" for the root's. O(1).</summary>
        public string? PathOfFolder(string cipherDirectory)
        {
            if (vault.CipherDirectory("") == cipherDirectory) return "";
            lock (_gate) return _byFolder.TryGetValue(cipherDirectory, out var path) ? path : null;
        }
    }

    /// <summary>The generation of the vault's directory table (contract A; for the tests).</summary>
    internal long DirectoryGeneration => _directories.Generation;

    /// <summary>For the tests: run between a resolution's reads and its registration (null: nothing).</summary>
    internal Func<Task>? BeforeDirectoryRegistration;

    /// <summary>The cleartext directory whose entries are in the encrypted folder <paramref name="cipherDirectory"/> (d/XX/YYYY…), when known.</summary>
    public string? CleartextDirectory(string cipherDirectory) => _directories.PathOfFolder(cipherDirectory);

    /// <summary>
    /// A directory changed elsewhere (Drive's change feed says so): what was seen of it and of everything below is
    /// dropped. Paths are resolved from their name entries every time, so this only keeps <see cref="CleartextDirectory"/>
    /// from pointing at a path that is no more.
    /// </summary>
    public void InvalidateDirectoryCache(string directoryPath) => _directories.Forget(Normalize(directoryPath));

    /// <summary>Raised when the shared Drive storage reports changed cleartext directories (null = change feed reset; reload all).</summary>
    internal event Action<string?>? RemoteDirectoryChanged;

    private readonly AsyncLocal<HashSet<string>?> _collectingChanges = new();

    private void OnDriveFoldersChanged(IReadOnlyCollection<string>? folders)
    {
        if (IsDisposed) return;
        if (folders is null)
        {
            _directories.Forget("");
            MarkIndexReconcile();
            RemoteDirectoryChanged?.Invoke(null);
            return;
        }
        var directories = ApplyChangedFolders(folders);
        if (_collectingChanges.Value is { } collected)
            foreach (var directory in directories) collected.Add(directory);
        foreach (var directory in directories)
            RemoteDirectoryChanged?.Invoke(directory);
    }

    private HashSet<string> ApplyChangedFolders(IReadOnlyCollection<string> folders)
    {
        // A change in d/XX/YYYY… (or in an entry's folder below it) is a change of the directory stored there.
        var directories = new HashSet<string>(StringComparer.Ordinal);
        var unmapped = false;
        foreach (var folder in folders)
        {
            var parts = folder.Split('/');
            if (parts.Length >= 3 && parts[0] == "d" && _directories.PathOfFolder(string.Join('/', parts[..3])) is { } directory) directories.Add(directory);
            else unmapped = true;
        }
        // (a folder renamed elsewhere changes its parent's entries: what was seen below is from before the change)
        foreach (var directory in directories)
        {
            _directories.Forget(directory);
            InvalidateSearch(directory);
        }
        // Even if a remotely changed subfolder was not cached in _directories._byFolder, schedule search reconciliation (P1-10d).
        if (unmapped && folders.Count > 0) MarkIndexReconcile();
        return directories;
    }

    /// <summary>
    /// The cleartext directories changed elsewhere since the last call (another PC, the cloud's website), when the
    /// storage can tell (Google Drive's change feed); null when it cannot, and every known directory is to be looked at
    /// again. What was seen of the changed directories is dropped, and the search index reads them again.
    /// </summary>
    public async Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        HashSet<string>? collected = null;
        if (_storage is DriveVaultStorage) _collectingChanges.Value = collected = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            if (await _storage.ChangedFoldersAsync(cancellationToken).ConfigureAwait(false) is not { } folders)
            {
                if (collected is null) { _directories.Forget(""); MarkIndexReconcile(); }
                return null;
            }
            return collected ?? ApplyChangedFolders(folders);
        }
        finally { if (collected is not null) _collectingChanges.Value = null; }
    }

    /// <summary>The id of a cleartext directory, or null when it does not exist.</summary>
    public string? DirectoryId(string path) => Sync(() => DirectoryIdAsync(path));

    /// <summary>
    /// The id of a cleartext directory, or null when it does not exist: proven by the name entries from the vault's top
    /// down (see <see cref="DirectoryTable"/>), never taken from memory.
    /// </summary>
    public async Task<string?> DirectoryIdAsync(string path, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return (await _directories.ChainAsync(Normalize(path), cancellationToken).ConfigureAwait(false))?[^1];
    }

    /// <summary>
    /// The directory's own entry is asked for again at the next look (in Google Drive: by name, not from memory), and so
    /// is its encrypted folder: it may have been deleted or renamed elsewhere since this PC looked.
    /// </summary>
    private async Task AskDirectoryAgainAsync(string path, string? id, CancellationToken cancellationToken)
    {
        if (id is not null) _storage.Forget(CipherDirectory(id));
        _directories.Forget(path);
        if (path.Length == 0) return;
        var (parent, name) = Split(path);
        if ((await _directories.ChainAsync(parent, cancellationToken).ConfigureAwait(false))?[^1] is { } parentId) ForgetNode(parentId, name);
    }

    /// <summary>
    /// What is remembered of a directory (its own entry, its encrypted folder) is asked for again at the next look: a
    /// listing of it that came back empty is not believed until the vault was asked as it is now.
    /// </summary>
    public async Task AskAgainAsync(string path, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        await AskDirectoryAgainAsync(path, (await _directories.ChainAsync(path, cancellationToken).ConfigureAwait(false))?[^1], cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The id of the directory a change is about to write into. Besides its name entries, its encrypted folder must be
    /// there: where that is missing as far as is remembered, the directory is asked for again from Google before
    /// anything is written (a directory deleted on another PC has lost its folder; writing would make a new folder of
    /// that name that no directory points to).
    /// </summary>
    private async Task<string> DirectoryForChangeAsync(string path, CancellationToken cancellationToken)
    {
        var id = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", path));
        if (path.Length == 0 || await _storage.DirectoryExistsAsync(CipherDirectory(id), cancellationToken).ConfigureAwait(false)) return id;
        await AskDirectoryAgainAsync(path, id, cancellationToken).ConfigureAwait(false);
        return await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", path));
    }

    /// <summary>
    /// The directory at <paramref name="path"/>, made with its parents when they are missing. Before one is made, the
    /// name is asked for as it is now (<see cref="FindNowAsync"/>): another PC may have made it since this PC looked,
    /// and a second directory of the name would hide the first one's files.
    /// </summary>
    public async Task EnsureDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        path = Normalize(path);
        CheckDirectoryDepth(path);
        if (path.Length == 0 || await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) is not null) return;
        await EnsureDirectoryAsync(VaultStorage.Parent(path), cancellationToken).ConfigureAwait(false);
        if (await FindNowAsync(path, cancellationToken).ConfigureAwait(false) is { } now)
        {
            if (!now.IsDirectory) throw new IOException(Loc.F("「{0}」はファイルです。", VaultStorage.Name(path)));
            return;
        }
        await CreateDirectoryAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The name of another item of the name <paramref name="name"/>: "name (2).ext", "name (3).ext"…</summary>
    internal static string Numbered(string name, int number)
    {
        var dot = name.LastIndexOf('.');
        return dot > 0 ? $"{name[..dot]} ({number}){name[dot..]}" : $"{name} ({number})";
    }

    /// <summary>The first such name that <paramref name="taken"/> does not have.</summary>
    internal static string RivalName(string name, Func<string, bool> taken)
    {
        for (var number = 2; ; number++)
            if (Numbered(name, number) is var candidate && !taken(candidate)) return candidate;
    }

    /// <summary>
    /// Two directories of one name in one folder (two PCs made the name at the same moment; Google Drive keeps both):
    /// the one whose entry the storage shows keeps the name, and each other gets a name of its own ("name (2)"), so
    /// both directories and everything in them stay reachable. Nothing is thrown away. A failure is only logged (the
    /// next look tries again).
    /// </summary>
    private async Task<List<(string Name, string NodePath)>> NameRivalDirectoriesAsync(string parentPath, string parentId, string name, string node, IReadOnlyList<StorageEntry> rivals, CancellationToken cancellationToken)
    {
        var named = new List<(string Name, string NodePath)>();
        foreach (var rival in rivals.Where(rival => !rival.IsDirectory))
        {
            var target = Node(parentId, name);
            try
            {
                var fresh = name;
                var free = false;
                for (var number = 2; number < 52 && !free; number++)
                {
                    fresh = Numbered(name, number);
                    target = Node(parentId, fresh);
                    ForgetNode(parentId, fresh);
                    free = await FindLiveNodeAsync(parentId, fresh, cancellationToken).ConfigureAwait(false) is null;
                }
                if (!free) continue;
                await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
                if (target.Shortened) await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
                await _storage.MoveAsync(In(node, rival.Name), In(target.NodePath, "dir.c9r"), cancellationToken).ConfigureAwait(false);
                IndexChanged(VaultStorage.Combine(parentPath, fresh));
                named.Add((fresh, target.NodePath));
                Console.Error.WriteLine("Two directories of one name were found in the vault: the second was given a name of its own.");
            }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"A second directory of one name could not be given a name of its own yet: {error.GetType().Name}");
            }
        }
        return named;
    }
}

/// <summary>
/// A folder's path changed twice while it was being resolved (renamed, moved or deleted here or elsewhere): nothing was
/// registered for it, and the caller tries again later (contract A).
/// </summary>
public sealed class DirectoryChangingException(string path)
    : IOException(Loc.F("フォルダー「{0}」は変更中です。少し待ってからもう一度お試しください。", path))
{
    public string Path { get; } = path;
}
