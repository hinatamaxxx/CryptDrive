using System.Collections.Concurrent;
using System.Net;
using CryptDrive.Google;

namespace CryptDrive.Vault;

/// <summary>
/// A vault folder in Google Drive, reached through the Drive API (no Google Drive for desktop). Paths are looked up
/// folder by folder and remembered; a folder that was listed answers for its children without asking again, and
/// look-ups of one folder made at the same time share one listing. The remembered state follows Drive's change feed
/// (<see cref="ChangedFoldersAsync"/>).
/// <para>
/// What is remembered is a convenience, never an authority. The rules that keep it from doing harm are built into the
/// shape of this class (specs/CRYPTDRIVE-BACKEND-SPEC.md, "構造上の不変条件"):
/// </para>
/// <list type="bullet">
/// <item>Every change of the Drive (upload, new folder, rename, move, copy, trash) goes through one gate
/// (<see cref="ChangeAsync{T}"/>). A change that failed, or whose answer never came, leaves what was remembered of the
/// paths it touched forgotten: the next look asks Google. Nothing here calls a changing request of
/// <see cref="DriveApi"/> outside the gate.</item>
/// <item>A new item (a folder, a new file, the target of a move or a copy) is made only from <see cref="Asked"/>: the
/// answer of a look that asked Google for the name just now and found it free (<see cref="Presence.Absent"/>). "Not
/// there as far as this PC remembers" (<see cref="Presence.Unknown"/>) makes nothing.</item>
/// <item>A path forgotten on purpose stays forgotten until Google has answered for it: a look that failed leaves it
/// to be asked again.</item>
/// <item>Google Drive lets a folder hold several items of one name (two PCs making the same name at once). Nothing is
/// thrown away, hidden or taken along for its name alone: folders of one name are one folder (their children are
/// listed together); files of one name with the same content (Drive's checksum) are one file; a file of another
/// content is another file, shown under a name of the storage's making (<see cref="StorageEntry.ConflictOf"/>) until
/// the vault gives it a name of its own.</item>
/// <item>A read is one opening of one file (<see cref="OpenReadSessionAsync"/>), bound to the one revision of its content
/// it was opened as (<see cref="DriveItem.HeadRevisionId"/>: every range is read from that revision, whatever is written
/// meanwhile, contract C). Where Drive gives no revision (or refuses revisions with 403 for a shared viewer), ranges
/// stream directly with <c>Content-Range</c> total-size verification and Cryptomator Format 8's AES-256-GCM header
/// nonce + chunk AAD authentication. A revision gone, another size or a file cut short fails the read instead of mixing
/// (<see cref="StorageFileChangedException"/>).</item>
/// <item>Existing files are overwritten via Google Drive API v3's standard <c>PATCH /upload/drive/v3/files/{fileId}</c>
/// (contract B): Drive automatically keeps prior versions in its Revisions history without polluting Drive's trash.
/// Two simultaneous creations of a new name both use <c>POST</c> and both stay. User deletions and identical-content
/// duplicate cleanups move items to Drive's trash (<c>trashed=true</c>, 30-day restorable); <c>files.delete</c> is never
/// called. Targeted mutations verify object id, parent folder, name, and version via <c>files.get</c> before acting.</item>
/// </list>
/// </summary>
public sealed class DriveVaultStorage : IVaultStorage
{
    private readonly DriveApi api;
    private readonly string rootId;

    private readonly ConcurrentDictionary<string, DriveItem?> _items = new(StringComparer.Ordinal);
    /// <summary>
    /// With a path's item, the others that are the same thing: for a folder, the other folders of its name (their
    /// children are the path's too); for a file, copies with the same content (redundant).
    /// </summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<DriveItem>> _copies = new(StringComparer.Ordinal);
    /// <summary>A path → the paths (names of this storage's making) under which other items of its name are shown.</summary>
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _rivals = new(StringComparer.Ordinal);
    /// <summary>A path of this storage's making → the path whose name its item really has.</summary>
    private readonly ConcurrentDictionary<string, string> _conflictOf = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, string> _paths = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, byte> _listed = new(StringComparer.Ordinal);
    /// <summary>Paths to be asked for by name at the next look (each with the stamp of when it was forgotten).</summary>
    private readonly ConcurrentDictionary<string, long> _forgotten = new(StringComparer.Ordinal);
    /// <summary>Folders this PC made itself a moment ago (when): no other PC can have put anything into them yet.</summary>
    private readonly ConcurrentDictionary<string, long> _made = new(StringComparer.Ordinal);
    /// <summary>Listings under way, keyed by folder and its cache epoch so callers after a mutation never piggyback onto a stale listing.</summary>
    private readonly ConcurrentDictionary<(string Directory, long Epoch), Lazy<Task<IReadOnlyList<StorageEntry>>>> _listing = new();
    /// <summary>Folders being made, so callers needing the same new folder at once make it once.</summary>
    private readonly ConcurrentDictionary<string, Lazy<Task<DriveItem>>> _making = new(StringComparer.Ordinal);
    private readonly object _cacheGate = new();
    private readonly Dictionary<string, long> _dirEpoch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _itemEpoch = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _lastListedStamp = new(StringComparer.Ordinal);
    private long _epochCounter;
    private long _globalEpoch;
    private long _lastListedFloor;
    private readonly SemaphoreSlim _changes = new(1, 1);
    private long _stamp;
    private string? _pageToken;

    /// <param name="cursorAccount">
    /// The account whose change feed this storage reads (案A, Fable E-8 / M-8: <see cref="Google.GoogleAccountIdentity.CursorId"/>):
    /// where the feed was read up to is kept for that account and folder together, and a cursor kept for another account
    /// is never read with this one's sign-in. Null: kept for the folder alone, as before (the tests' own Drives).
    /// </param>
    /// <param name="trustRootOnlyCursor">
    /// Whether the cursor earlier versions kept for the folder alone may be taken over (only when the vault recorded this
    /// very account); otherwise the feed is read from now on and every folder looked at once.
    /// </param>
    public DriveVaultStorage(DriveApi api, string rootId, string? location = null, string? cursorAccount = null, bool trustRootOnlyCursor = false)
    {
        this.api = api;
        this.rootId = rootId;
        Location = location ?? VaultStorage.GoogleDriveLocation(rootId);
        CursorAccount = cursorAccount;
        _trustRootOnlyCursor = cursorAccount is not null && trustRootOnlyCursor;
        PageTokenFile = cursorAccount is null ? DefaultPageTokenFile(rootId) : AccountPageTokenFile(cursorAccount, rootId);
    }

    /// <summary>The account the change feed's cursor is kept for (null: the folder alone, see the constructor).</summary>
    internal string? CursorAccount { get; }

    private readonly bool _trustRootOnlyCursor;

    public string Location { get; }
    public bool IsRemote => true;

    /// <summary>How long a folder this PC just made is taken to hold only what this PC put into it.</summary>
    private static readonly TimeSpan JustMadeFor = TimeSpan.FromSeconds(2);

    /// <summary>The most a whole-file read takes into memory (the vault's small files are a few hundred bytes).</summary>
    internal const int MaxWholeFileBytes = 16 * 1024 * 1024;

    /// <summary>Where the change feed was read up to, kept across restarts (so a restart looks only at what changed meanwhile).</summary>
    internal string PageTokenFile { get; init; }

    private static string ChangesFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive", "changes");

    /// <summary>
    /// The file's name is a hash of the folder's id (as the search index's is of its location): an id is Google's text,
    /// and never becomes part of a path of this PC.
    /// </summary>
    internal static string DefaultPageTokenFile(string rootId) => Path.Combine(ChangesFolder,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(rootId))).ToLowerInvariant() + ".txt");

    /// <summary>The cursor's file of an account and a folder: a hash of both (an account is never part of a path of this PC).</summary>
    internal static string AccountPageTokenFile(string account, string rootId) => Path.Combine(ChangesFolder,
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(account + "\n" + rootId))).ToLowerInvariant() + ".txt");

    /// <summary>Where versions before 1.0 kept it (named by the id itself): read once and deleted, when the id is a plain file name.</summary>
    private string? LegacyPageTokenFile =>
        (CursorAccount is null ? PageTokenFile == DefaultPageTokenFile(rootId) : _trustRootOnlyCursor) && rootId.Length is > 0 and < 128 && rootId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')
            ? Path.Combine(ChangesFolder, rootId + ".txt") : null;

    /// <summary>
    /// Runs a request to its end on the thread pool, for the synchronous callers (Cloud Files callbacks, the mirrors).
    /// Waiting on it right where it was started could deadlock on a window's thread (its continuations would wait for
    /// that very thread); CryptDrive's windows use the asynchronous forms. No await in this class goes back to the
    /// thread it began on (ConfigureAwait(false) throughout, and shared work starts on the thread pool), so a request a
    /// window began never needs that window's thread to finish for another caller.
    /// </summary>
    private static T Wait<T>(Func<Task<T>> request) => Task.Run(request).GetAwaiter().GetResult();

    private static void Wait(Func<Task> request) => Task.Run(request).GetAwaiter().GetResult();

    // ---------------------------------------------------------------- what is remembered

    private long DirEpoch(string directory)
    {
        lock (_cacheGate) return DirEpochLocked(directory);
    }

    internal long DirEpochForTesting(string directory) => DirEpoch(directory);

    internal int DirEpochCountForTesting { get { lock (_cacheGate) return _dirEpoch.Count; } }

    private long DirEpochLocked(string directory) =>
        _dirEpoch.TryGetValue(directory, out var epoch) && epoch > _globalEpoch ? epoch : _globalEpoch;

    private void TouchDirectoryEpochLocked(string directory)
    {
        if (_dirEpoch.Count >= MaxDirEpochEntries && !_dirEpoch.ContainsKey(directory))
        {
            TouchGlobalEpochLocked();
            return;
        }
        _dirEpoch[directory] = ++_epochCounter;
    }

    private void TouchGlobalEpochLocked()
    {
        _globalEpoch = ++_epochCounter;
        _lastListedFloor = _globalEpoch;
        _dirEpoch.Clear();
        _lastListedStamp.Clear();
    }

    private long LastListedStampLocked(string directory) =>
        Math.Max(_lastListedStamp.GetValueOrDefault(directory), _lastListedFloor);

    private void RecordListedStampLocked(string directory, bool deferPrune = false)
    {
        _lastListedStamp[directory] = ++_epochCounter;
        if (!deferPrune && _lastListedStamp.Count > MaxListedStampEntries)
            PruneListedStampsLocked();
    }

    private void PruneListedStampsLocked()
    {
        if (_lastListedStamp.Count <= MaxListedStampEntries) return;
        var removeCount = _lastListedStamp.Count - (MaxListedStampEntries / 2);
        foreach (var pair in _lastListedStamp.OrderBy(p => p.Value).Take(removeCount).ToArray())
        {
            if (pair.Value > _lastListedFloor) _lastListedFloor = pair.Value;
            _lastListedStamp.Remove(pair.Key);
        }
    }

    private bool ParentMatchesForCommitLocked(string path, string expectedParentId)
    {
        var parentPath = VaultStorage.Parent(path);
        return !_forgotten.ContainsKey(parentPath)
            && _items.TryGetValue(parentPath, out var currentParent)
            && currentParent is { IsFolder: true }
            && (currentParent.Id == expectedParentId || FoldersOf(parentPath, currentParent).Any(f => f.Id == expectedParentId));
    }

    private bool RememberCommittedIfParentLive(string path, DriveItem item, string expectedParentId, bool markNewEmptyFolder = false)
    {
        lock (_cacheGate)
        {
            if (!ParentMatchesForCommitLocked(path, expectedParentId))
            {
                var parentPath = VaultStorage.Parent(path);
                DropLocked(path, bumpSelfAndBelow: true, bumpParent: true);
                MarkForgottenLocked(path);
                _listed.TryRemove(parentPath, out _);
                return false;
            }
            _forgotten.TryRemove(path, out _);
            RememberLocked(path, item, null, bumpParentEpoch: true);
            if (markNewEmptyFolder)
            {
                _listed[path] = 0;
                _made[path] = Environment.TickCount64;
            }
            return true;
        }
    }

    private static bool SameFolderCopyIds(IReadOnlyList<DriveItem>? prevCopies, string? winnerId, IReadOnlyList<DriveItem>? nextCopies)
    {
        HashSet<string>? prevIds = null;
        if (prevCopies is not null)
        {
            foreach (var copy in prevCopies)
                if (copy.IsFolder && copy.Id != winnerId)
                    (prevIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(copy.Id);
        }
        HashSet<string>? nextIds = null;
        if (nextCopies is not null)
        {
            foreach (var copy in nextCopies)
                if (copy.IsFolder && copy.Id != winnerId)
                    (nextIds ??= new HashSet<string>(StringComparer.Ordinal)).Add(copy.Id);
        }
        if (prevIds is null) return nextIds is null;
        return nextIds is not null && prevIds.SetEquals(nextIds);
    }

    private static bool SameFolderSet(IEnumerable<DriveItem> currentFolders, IReadOnlyList<string> expectedIds)
    {
        var currentIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var folder in currentFolders) currentIds.Add(folder.Id);
        return currentIds.SetEquals(expectedIds);
    }

    private void RememberLocked(string path, DriveItem? item, IReadOnlyList<DriveItem>? copies, bool bumpParentEpoch)
    {
        var beforeCopies = _copies.TryRemove(path, out var before) ? before : null;
        if (beforeCopies is not null)
            foreach (var copy in beforeCopies) _paths.TryRemove(new KeyValuePair<string, string>(copy.Id, path));
        if (_items.TryGetValue(path, out var old) && old is not null)
        {
            if (old.Id != item?.Id)
            {
                // The id that was here no longer is (unless it went to another path meanwhile: a move), and what was
                // remembered below it was that item's.
                _paths.TryRemove(new KeyValuePair<string, string>(old.Id, path));
                if (old.IsFolder)
                {
                    DropBelowLocked(path, bumpEpoch: true);
                    _listed.TryRemove(path, out _);
                    _made.TryRemove(path, out _);
                    if (path.Length == 0) TouchGlobalEpochLocked();
                    else TouchDirectoryEpochLocked(path);
                }
            }
            else if (old.IsFolder && item is { IsFolder: true } && !SameFolderCopyIds(beforeCopies, item.Id, copies))
            {
                DropBelowLocked(path, bumpEpoch: true);
                _listed.TryRemove(path, out _);
                _made.TryRemove(path, out _);
                if (path.Length == 0) TouchGlobalEpochLocked();
                else TouchDirectoryEpochLocked(path);
            }
        }
        if (bumpParentEpoch && path.Length > 0) TouchDirectoryEpochLocked(VaultStorage.Parent(path));
        _items[path] = item;
        if (bumpParentEpoch) _itemEpoch[path] = ++_epochCounter;
        else if (!_itemEpoch.ContainsKey(path)) _itemEpoch[path] = _epochCounter;
        _opened.TryRemove(path, out _);
        if (item is null) return;
        _paths[item.Id] = path;
        RememberChecked(item.Id);
        if (copies is not { Count: > 0 }) return;
        _copies[path] = copies;
        foreach (var copy in copies) _paths[copy.Id] = path;
    }

    private const int MaxSmallEntries = 2_048;
    private const int MaxSmallFileBytes = 16 * 1024;
    private const int MaxCheckedAtEntries = 20_000;
    private const int MaxOpenedEntries = 4_096;
    private const int MaxDirEpochEntries = 4_096;
    private const int MaxForgottenEntries = 4_096;
    private const int MaxListedStampEntries = 16_384;
    private const int MaxListEpochRetries = 3;
    private const long TrashConsistencyMs = 60_000;
    private const long MoveConsistencyMs = 30_000;

    /// <summary>When each item (by id) was last seen as Google has it (a listing, a look by name or by id, a change's answer).</summary>
    private readonly ConcurrentDictionary<string, long> _checkedAt = new(StringComparer.Ordinal);
    /// <summary>Items this PC just sent to Drive's trash (by id → Version, TickCount64): filters stale files.list index hits.</summary>
    private readonly ConcurrentDictionary<string, (long? Version, long At)> _trashedAt = new(StringComparer.Ordinal);
    /// <summary>Items this PC just renamed or moved (by id → target parent, name, Version, TickCount64): corrects stale files.list hits.</summary>
    private readonly ConcurrentDictionary<string, (string ParentId, string Name, long? Version, long At)> _movedAt = new(StringComparer.Ordinal);

    private void MarkTrashed(string id, long? version)
    {
        var now = Environment.TickCount64;
        if (_trashedAt.Count > 1024)
            foreach (var entry in _trashedAt)
                if (now - entry.Value.At >= TrashConsistencyMs) _trashedAt.TryRemove(entry.Key, out _);
        _trashedAt[id] = (version, now);
        _movedAt.TryRemove(id, out _);
    }

    private bool IsRecentlyTrashed(DriveItem item)
    {
        if (!_trashedAt.TryGetValue(item.Id, out var trashed)) return false;
        if (Environment.TickCount64 - trashed.At >= TrashConsistencyMs)
        {
            _trashedAt.TryRemove(new KeyValuePair<string, (long? Version, long At)>(item.Id, trashed));
            return false;
        }
        // Strictly newer version means the item was restored or modified after we trashed it (P1-7b).
        if (item.Version is { } listedVersion && trashed.Version is { } trashedVersion && listedVersion > trashedVersion)
        {
            _trashedAt.TryRemove(new KeyValuePair<string, (long? Version, long At)>(item.Id, trashed));
            return false;
        }
        return true;
    }

    private void MarkMoved(string id, string parentId, string name, long? version)
    {
        var now = Environment.TickCount64;
        if (_movedAt.Count > 1024)
            foreach (var entry in _movedAt)
                if (now - entry.Value.At >= MoveConsistencyMs) _movedAt.TryRemove(entry.Key, out _);
        _movedAt[id] = (parentId, name, version, now);
    }

    /// <summary>Filters out stale pre-trash / pre-move hits from Drive's eventually-consistent files.list index.</summary>
    private IReadOnlyList<DriveItem> FilterConsistent(IReadOnlyList<DriveItem> items, string? expectedParentId = null, string? expectedName = null)
    {
        if (items.Count == 0 || (_trashedAt.IsEmpty && _movedAt.IsEmpty)) return items;
        var now = Environment.TickCount64;
        List<DriveItem>? filtered = null;
        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];
            var keep = !IsRecentlyTrashed(item);
            var current = item;
            if (keep && _movedAt.TryGetValue(item.Id, out var moved))
            {
                if (now - moved.At >= MoveConsistencyMs)
                {
                    _movedAt.TryRemove(new KeyValuePair<string, (string ParentId, string Name, long? Version, long At)>(item.Id, moved));
                }
                else if (item.Version is { } listedVersion && moved.Version is { } movedVersion && listedVersion > movedVersion)
                {
                    // Strictly newer version means another change happened after our move: honor Drive's listing (P1-7b).
                    _movedAt.TryRemove(new KeyValuePair<string, (string ParentId, string Name, long? Version, long At)>(item.Id, moved));
                }
                else
                {
                    if ((expectedParentId ?? item.ParentId) is { } pid && pid != moved.ParentId) keep = false;
                    else if (item.Name != moved.Name) current = item with { Name = moved.Name, ParentId = moved.ParentId };
                }
            }
            if (keep && expectedName is not null && current.Name != expectedName) keep = false;
            if (filtered is not null)
            {
                if (keep) filtered.Add(current);
            }
            else if (!keep || !ReferenceEquals(current, item))
            {
                filtered = new List<DriveItem>(items.Count);
                for (var j = 0; j < i; j++) filtered.Add(items[j]);
                if (keep) filtered.Add(current);
            }
        }
        return filtered ?? items;
    }

    private void RememberChecked(string id)
    {
        if (_checkedAt.Count >= MaxCheckedAtEntries) _checkedAt.Clear();
        _checkedAt[id] = Environment.TickCount64;
    }

    /// <summary>
    /// The item at a path as Google has it now: the one remembered, when a look by its id just now (or within
    /// <paramref name="recent"/>) shows it unchanged; else the path is asked for again by name.
    /// </summary>
    private async Task<DriveItem?> CurrentAsync(string path, CancellationToken cancellationToken, TimeSpan? recent = null)
    {
        var item = await ItemAsync(path, cancellationToken).ConfigureAwait(false);
        if (item is null) return null;
        if (recent is { } window && _checkedAt.TryGetValue(item.Id, out var at) && Environment.TickCount64 - at < window.TotalMilliseconds) return item;
        var now = await api.GetAsync(item.Id, cancellationToken).ConfigureAwait(false);
        if (now is not null && StillAsLooked(now, item))
        {
            RememberChecked(item.Id);
            return item;
        }
        lock (_cacheGate)
        {
            MarkForgottenLocked(path);
            if (item.IsFolder) TouchDirectoryEpochLocked(path);
            if (path.Length > 0)
            {
                _listed.TryRemove(VaultStorage.Parent(path), out _);
                TouchDirectoryEpochLocked(VaultStorage.Parent(path));
            }
        }
        return await ItemAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The last look at a path made to open it for reading, while it counts as "now" (<see cref="OpenedCountsFor"/>):
    /// openings of one file side by side (a player's ranges, Explorer's 16) share one look, and one that follows within
    /// moments takes its answer. Anything this storage learns of the path (a write, a listing, a forgetting) ends it.
    /// </summary>
    private readonly ConcurrentDictionary<string, (long At, Lazy<Task<DriveItem?>> Look)> _opened = new(StringComparer.Ordinal);

    /// <summary>How long a look made to open a file counts as "now" for the next opening of it.</summary>
    private const long OpenedCountsFor = 2000;

    private async Task<DriveItem?> OpenableAsync(string path, CancellationToken cancellationToken)
    {
        var now = Environment.TickCount64;
        if (_opened.Count >= MaxOpenedEntries) _opened.Clear();
        Lazy<Task<DriveItem?>> Fresh() => new(() => Task.Run(() => CurrentAsync(path, CancellationToken.None)));
        var (_, look) = _opened.AddOrUpdate(path, _ => (now, Fresh()),
            (_, old) => now - old.At < OpenedCountsFor && !(old.Look.IsValueCreated && old.Look.Value.IsFaulted) ? old : (now, Fresh()));
        try { return await look.Value.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch
        {
            _opened.TryRemove(new KeyValuePair<string, (long, Lazy<Task<DriveItem?>>)>(path, (now, look)));
            throw;
        }
    }

    /// <summary>Forgets a path and everything under it: the next look-up asks Google for it by name.</summary>
    public void Forget(string path)
    {
        lock (_cacheGate)
        {
            var conflictPrimary = _conflictOf.GetValueOrDefault(path);
            var rivalPaths = _rivals.GetValueOrDefault(path)?.ToArray();
            DropLocked(path, bumpSelfAndBelow: true, bumpParent: true);
            if (rivalPaths is { Length: > 0 })
            {
                foreach (var rivalPath in rivalPaths)
                    DropLocked(rivalPath, bumpSelfAndBelow: true, bumpParent: false);
            }
            if (conflictPrimary is not null)
            {
                if (_rivals.TryGetValue(conflictPrimary, out var list))
                {
                    var remaining = list.Where(r => !string.Equals(r, path, StringComparison.Ordinal)).ToList();
                    if (remaining.Count == 0) _rivals.TryRemove(conflictPrimary, out _);
                    else _rivals[conflictPrimary] = remaining;
                }
                MarkForgottenLocked(conflictPrimary);
            }
            MarkForgottenLocked(path);
            if (path.Length > 0) _listed.TryRemove(VaultStorage.Parent(path), out _);
            for (var ancestor = VaultStorage.Parent(path); ancestor.Length > 0; ancestor = VaultStorage.Parent(ancestor))
            {
                if (_items.TryGetValue(ancestor, out var existing) && existing is { IsFolder: true }) break;
                MarkForgottenLocked(ancestor);
                _listed.TryRemove(VaultStorage.Parent(ancestor), out _);
                TouchDirectoryEpochLocked(ancestor);
                TouchDirectoryEpochLocked(VaultStorage.Parent(ancestor));
            }
        }
    }

    private void MarkForgottenLocked(string path)
    {
        if (_forgotten.Count >= MaxForgottenEntries && !_forgotten.ContainsKey(path))
        {
            foreach (var stale in _forgotten.Keys.Where(k => !_items.ContainsKey(k)).ToArray())
                _forgotten.TryRemove(stale, out _);
            if (_forgotten.Count >= MaxForgottenEntries)
            {
                var evictCount = _forgotten.Count - (MaxForgottenEntries / 2);
                foreach (var pair in _forgotten.OrderBy(p => p.Value).Take(evictCount).ToArray())
                {
                    _forgotten.TryRemove(pair.Key, out _);
                    if (_items.TryRemove(pair.Key, out var oldItem))
                    {
                        _itemEpoch.Remove(pair.Key);
                        if (oldItem is not null) _paths.TryRemove(new KeyValuePair<string, string>(oldItem.Id, pair.Key));
                    }
                    if (pair.Key.Length > 0) _listed.TryRemove(VaultStorage.Parent(pair.Key), out _);
                }
                TouchGlobalEpochLocked();
            }
        }
        _forgotten[path] = Interlocked.Increment(ref _stamp);
        _opened.TryRemove(path, out _);
    }

    /// <summary>Records a confirmed live mismatch: forgets <paramref name="path"/> and invalidates its parent listing epoch.</summary>
    private void InvalidateMismatchedItem(string path)
    {
        lock (_cacheGate)
        {
            MarkForgottenLocked(path);
            if (path.Length > 0)
            {
                _listed.TryRemove(VaultStorage.Parent(path), out _);
                TouchDirectoryEpochLocked(VaultStorage.Parent(path));
            }
            if (_items.TryGetValue(path, out var existing) && existing is { IsFolder: true })
                TouchDirectoryEpochLocked(path);
        }
    }

    private static bool AtOrUnder(string key, string path) =>
        path.Length == 0 || key == path || key.StartsWith(path + "/", StringComparison.Ordinal);

    private static bool Under(string key, string path) =>
        path.Length == 0 ? key.Length > 0 : key.Length > path.Length && key[path.Length] == '/' && key.StartsWith(path, StringComparison.Ordinal);

    /// <summary>Drops what is remembered about a path and everything under it.</summary>
    private void DropLocked(string path, bool bumpSelfAndBelow, bool bumpParent)
    {
        var isKnownFile = path.Length > 0
            && _items.TryGetValue(path, out var existing) && existing is { IsFolder: false }
            && !_listed.ContainsKey(path) && !_made.ContainsKey(path);
        DropWhereLocked(key => AtOrUnder(key, path), path, bumpSelfAndBelow, bumpParent);
        if (path.Length == 0)
        {
            if (bumpSelfAndBelow) TouchGlobalEpochLocked();
            return;
        }
        if (bumpSelfAndBelow && !isKnownFile) TouchDirectoryEpochLocked(path);
        if (bumpParent) TouchDirectoryEpochLocked(VaultStorage.Parent(path));
    }

    private void DropBelowLocked(string path, bool bumpEpoch)
    {
        DropWhereLocked(key => Under(key, path), path, bumpSelfAndBelow: bumpEpoch, bumpParent: false);
        if (!bumpEpoch) return;
        if (path.Length == 0) TouchGlobalEpochLocked();
        else TouchDirectoryEpochLocked(path);
    }

    private void DropWhereLocked(Func<string, bool> gone, string rootPath, bool bumpSelfAndBelow, bool bumpParent)
    {
        void TouchFolder(string key)
        {
            if (!bumpSelfAndBelow) return;
            if (key.Length == 0) TouchGlobalEpochLocked();
            else TouchDirectoryEpochLocked(key);
        }
        void TouchParentOf(string key)
        {
            if (key.Length == 0) return;
            if (key == rootPath)
            {
                if (bumpParent) TouchDirectoryEpochLocked(VaultStorage.Parent(key));
            }
            else if (bumpSelfAndBelow)
            {
                TouchDirectoryEpochLocked(VaultStorage.Parent(key));
            }
        }
        foreach (var key in _forgotten.Keys.Where(gone).ToArray())
            _forgotten.TryRemove(key, out _);
        foreach (var key in _opened.Keys.Where(gone).ToArray())
            if (_opened.TryRemove(key, out _)) TouchParentOf(key);
        foreach (var key in _items.Keys.Where(gone).ToArray())
            if (_items.TryRemove(key, out var item))
            {
                _itemEpoch.Remove(key);
                if (item is not null) _paths.TryRemove(new KeyValuePair<string, string>(item.Id, key));
                if (item is { IsFolder: true } || key.Length == 0) TouchFolder(key);
                TouchParentOf(key);
            }
        foreach (var key in _copies.Keys.Where(gone).ToArray())
            if (_copies.TryRemove(key, out var copies))
            {
                foreach (var copy in copies) _paths.TryRemove(new KeyValuePair<string, string>(copy.Id, key));
                if (copies.Any(copy => copy.IsFolder)) TouchFolder(key);
                TouchParentOf(key);
            }
        foreach (var key in _rivals.Keys.Where(gone).ToArray())
            if (_rivals.TryRemove(key, out var removedRivals))
            {
                TouchParentOf(key);
                foreach (var rivalPath in removedRivals)
                {
                    if (gone(rivalPath)) continue;
                    _conflictOf.TryRemove(rivalPath, out _);
                    if (_items.TryRemove(rivalPath, out var rivalItem))
                    {
                        _itemEpoch.Remove(rivalPath);
                        if (rivalItem is not null) _paths.TryRemove(new KeyValuePair<string, string>(rivalItem.Id, rivalPath));
                    }
                    _opened.TryRemove(rivalPath, out _);
                }
            }
        foreach (var key in _conflictOf.Keys.Where(gone).ToArray())
            if (_conflictOf.TryRemove(key, out var primaryPath))
            {
                TouchParentOf(key);
                if (!gone(primaryPath) && _rivals.TryGetValue(primaryPath, out var primaryRivals))
                {
                    var remaining = primaryRivals.Where(r => !string.Equals(r, key, StringComparison.Ordinal)).ToList();
                    if (remaining.Count == 0) _rivals.TryRemove(primaryPath, out _);
                    else _rivals[primaryPath] = remaining;
                }
            }
        foreach (var key in _listed.Keys.Where(gone).ToArray())
            if (_listed.TryRemove(key, out _)) { TouchFolder(key); TouchParentOf(key); }
        foreach (var key in _made.Keys.Where(gone).ToArray())
            if (_made.TryRemove(key, out _)) { TouchFolder(key); TouchParentOf(key); }
    }

    // ---------------------------------------------------------------- several items of one name

    /// <summary>What the items of one name in a folder are: the entry, what is the same thing as it, and the others.</summary>
    private sealed record Named(DriveItem Entry, IReadOnlyList<DriveItem> Copies, IReadOnlyList<DriveItem> Rivals);

    /// <summary>
    /// What tells a file's content and its version apart (contract B): Drive's checksum with the size where Drive gives
    /// one (a rename or a move does not change it), else Drive's version (any change does). Null for a folder.
    /// </summary>
    internal static string? VersionToken(DriveItem item) =>
        item.IsFolder ? null : item.Md5Checksum is { } md5 ? $"md5:{md5}:{item.Size}" : $"v:{item.Version}:{item.Size}";

    /// <summary>Whether <paramref name="now"/> (looked up by id just now) is still the item as it was looked at: its place, its name, its content.</summary>
    private static bool StillAsLooked(DriveItem now, DriveItem looked) =>
        now.Id == looked.Id && !now.Trashed && now.Name == looked.Name && (looked.ParentId is null || now.ParentId == looked.ParentId) &&
        (looked.IsFolder || VersionToken(now) == VersionToken(looked));

    /// <summary>Whether <paramref name="item"/> is the object <paramref name="expected"/> names, in the version it names.</summary>
    private static bool IsTarget(DriveItem item, StorageTarget expected) =>
        (expected.ObjectId is null || expected.ObjectId == item.Id) &&
        (expected.ParentId is null || item.ParentId is null || expected.ParentId == item.ParentId) &&
        (expected.Version is null || expected.Version == VersionToken(item));

    /// <summary>Two files hold the same bytes, as far as Drive tells (its checksum of both, and the size). Unknown is not "the same".</summary>
    private static bool SameContent(DriveItem one, DriveItem other) =>
        !one.IsFolder && !other.IsFolder && one.Md5Checksum is not null && one.Md5Checksum == other.Md5Checksum && one.Size == other.Size;

    /// <summary>
    /// Sorts out the items of one name (at least one). Folders of one name are one folder: the newest stands for them,
    /// the others are listed with it. Among files the newest is the entry; a file with the same content (identical MD5
    /// and size) is a redundant copy of it; any other is another file (a rival: kept, shown under a name of its own).
    /// </summary>
    private static Named? Resolve(IReadOnlyList<DriveItem> items)
    {
        if (items.Count == 0) return null;
        var ordered = items.OrderByDescending(item => item.ModifiedUtc).ThenBy(item => item.Id, StringComparer.Ordinal).ToList();
        var folders = ordered.Where(item => item.IsFolder).ToList();
        if (folders.Count > 0) return new Named(folders[0], folders.Skip(1).ToList(), ordered.Where(item => !item.IsFolder).ToList());
        var entry = ordered[0];
        var others = ordered.Skip(1).ToList();
        return new Named(entry, others.Where(item => SameContent(item, entry)).ToList(), others.Where(item => !SameContent(item, entry)).ToList());
    }

    /// <summary>The name a rival is shown under: its own name with its id, before the extension ("abc (conflict 1AbC).c9r").</summary>
    internal static string RivalName(DriveItem item)
    {
        var dot = item.Name.LastIndexOf('.');
        return dot > 0 ? $"{item.Name[..dot]} (conflict {item.Id}){item.Name[dot..]}" : $"{item.Name} (conflict {item.Id})";
    }

    private static bool SameCachedItem(DriveItem current, DriveItem previous) =>
        current.Id == previous.Id && current.Name == previous.Name && current.ParentId == previous.ParentId &&
        current.ModifiedUtc == previous.ModifiedUtc && StillAsLooked(current, previous);

    private bool HasRememberedChangeLocked(string path, Named? resolved)
    {
        var hadItem = _items.TryGetValue(path, out var prev);
        if (resolved is null)
            return (hadItem && prev is not null) || (!hadItem && !_listed.ContainsKey(VaultStorage.Parent(path))) || _rivals.ContainsKey(path) || _copies.ContainsKey(path);
        if (!hadItem || prev is null || !SameCachedItem(resolved.Entry, prev))
            return true;
        var prevCopies = _copies.GetValueOrDefault(path);
        if ((prevCopies?.Count ?? 0) != resolved.Copies.Count) return true;
        if (prevCopies is { Count: > 0 })
        {
            for (var i = 0; i < prevCopies.Count; i++)
                if (!SameCachedItem(resolved.Copies[i], prevCopies[i]))
                    return true;
        }
        var prevRivals = _rivals.GetValueOrDefault(path);
        if ((prevRivals?.Count ?? 0) != resolved.Rivals.Count) return true;
        if (prevRivals is { Count: > 0 })
        {
            var directory = VaultStorage.Parent(path);
            for (var i = 0; i < prevRivals.Count; i++)
            {
                var expectedRivalPath = VaultStorage.Combine(directory, RivalName(resolved.Rivals[i]));
                if (prevRivals[i] != expectedRivalPath) return true;
                if (!_items.TryGetValue(expectedRivalPath, out var prevRival) || prevRival is null || !SameCachedItem(resolved.Rivals[i], prevRival))
                    return true;
            }
        }
        return false;
    }

    private void RememberNamedLocked(string path, Named? named, bool bumpParentEpoch)
    {
        var before = _rivals.TryRemove(path, out var old) ? old : [];
        var now = new List<string>();
        if (named is null) RememberLocked(path, null, null, bumpParentEpoch);
        else
        {
            RememberLocked(path, named.Entry, named.Copies, bumpParentEpoch);
            var directory = VaultStorage.Parent(path);
            foreach (var rival in named.Rivals)
            {
                var rivalPath = VaultStorage.Combine(directory, RivalName(rival));
                RememberLocked(rivalPath, rival, null, bumpParentEpoch);
                _conflictOf[rivalPath] = path;
                now.Add(rivalPath);
            }
        }
        foreach (var gone in before.Except(now, StringComparer.Ordinal)) DropLocked(gone, bumpSelfAndBelow: true, bumpParent: bumpParentEpoch);
        if (now.Count > 0) _rivals[path] = now;
    }

    public IReadOnlyList<StorageEntry> Rivals(string path) =>
        (_rivals.GetValueOrDefault(path) ?? []).Select(rival => _items.TryGetValue(rival, out var item) && item is not null ? ToEntry(rival, item) : null).OfType<StorageEntry>().ToList();

    private static string? RevisionOf(DriveItem item) => item.IsFolder ? null : item.Id + ":" + item.Md5Checksum;

    private StorageEntry ToEntry(string path, DriveItem item) => new(VaultStorage.Name(path), item.IsFolder, item.Size, item.ModifiedUtc, RevisionOf(item),
        _conflictOf.TryGetValue(path, out var of) ? VaultStorage.Name(of) : null, item.Id, item.ParentId, VersionToken(item),
        item.IsFolder || item.Md5Checksum is null ? null : $"md5:{item.Md5Checksum}:{item.Size}");

    // ---------------------------------------------------------------- looking

    /// <summary>What is known of a name before something is made under it or written over it.</summary>
    private enum Presence
    {
        /// <summary>One item has the name.</summary>
        Found,
        /// <summary>Google was asked just now: nothing has the name. The only state a new item is made from.</summary>
        Absent,
        /// <summary>Google was asked just now: several different items have the name. Each is kept and shown; none is thrown away for its name.</summary>
        Ambiguous,
        /// <summary>Not asked now: what this PC remembers ("nothing there" too) may be from before another PC's change. Nothing is made from it.</summary>
        Unknown
    }

    private (DriveItem? Item, DriveItem? Parent, IReadOnlyList<DriveItem> Copies, Presence Presence) SnapshotResolvedLocked(string path, DriveItem? item, DriveItem? parent)
    {
        if (item is null) return (null, parent, [], Presence.Absent);
        var copies = (_copies.GetValueOrDefault(path) ?? [])
            .Where(c => c.Id == item.Id || (item.IsFolder ? c.IsFolder : SameContent(c, item)))
            .ToArray();
        var presence = _rivals.ContainsKey(path) ? Presence.Ambiguous : Presence.Found;
        return (item, parent, copies, presence);
    }

    private async Task<(DriveItem? Item, DriveItem? Parent, IReadOnlyList<DriveItem> Copies, Presence Presence)> ResolveForgottenWithParentAsync(
        string path, DriveItem? initialParent, long stamp, CancellationToken token, bool throwOnIndeterminateParent)
    {
        if (path.Length == 0)
        {
            var root = await ItemAsync("", token).ConfigureAwait(false);
            lock (_cacheGate) return SnapshotResolvedLocked("", root, root);
        }
        var parentPath = VaultStorage.Parent(path);
        for (var attempt = 0; ; attempt++)
        {
            DriveItem? parent = null;
            if (attempt == 0 && initialParent is { IsFolder: true })
            {
                lock (_cacheGate)
                {
                    if (_items.TryGetValue(parentPath, out var cachedParent)
                        && cachedParent is { IsFolder: true }
                        && cachedParent.Id == initialParent.Id
                        && !_forgotten.ContainsKey(parentPath))
                    {
                        parent = cachedParent;
                    }
                }
            }
            if (parent is null)
            {
                if (await ItemAsync(parentPath, token).ConfigureAwait(false) is not { IsFolder: true } refreshedParent)
                {
                    if (throwOnIndeterminateParent)
                        throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", parentPath));
                    return (null, null, [], Presence.Absent);
                }
                parent = refreshedParent;
            }

            DriveItem[] usedParents;
            string named;
            lock (_cacheGate)
            {
                named = _conflictOf.GetValueOrDefault(path) ?? path;
                if (_items.TryGetValue(parentPath, out var liveBefore)
                    && liveBefore is { IsFolder: true }
                    && liveBefore.Id == parent.Id
                    && !_forgotten.ContainsKey(parentPath))
                {
                    usedParents = FoldersOf(parentPath, liveBefore).ToArray();
                }
                else if (attempt == 0)
                {
                    if (!_forgotten.TryGetValue(path, out stamp))
                    {
                        MarkForgottenLocked(path);
                        stamp = _forgotten[path];
                    }
                    continue;
                }
                else
                {
                    throw new DirectoryChangingException(parentPath);
                }
            }

            var usedParentIds = usedParents.Select(folder => folder.Id).ToArray();
            var found = await NamedNowAsync(usedParents, VaultStorage.Name(named), token).ConfigureAwait(false);
            var resolved = found.Count == 0 ? null : Resolve(found);

            lock (_cacheGate)
            {
                var parentStillLive = _items.TryGetValue(parentPath, out var liveParent)
                    && liveParent is { IsFolder: true }
                    && liveParent.Id == parent.Id
                    && !_forgotten.ContainsKey(parentPath)
                    && SameFolderSet(FoldersOf(parentPath, liveParent), usedParentIds);
                if (!parentStillLive)
                {
                    if (attempt == 0)
                    {
                        if (!_forgotten.TryGetValue(path, out stamp))
                        {
                            MarkForgottenLocked(path);
                            stamp = _forgotten[path];
                        }
                        continue;
                    }
                    throw new DirectoryChangingException(parentPath);
                }

                if (!_forgotten.TryGetValue(path, out var currentStamp))
                {
                    if (_items.TryGetValue(path, out var cachedItem))
                        return SnapshotResolvedLocked(path, cachedItem, liveParent!);
                    if (attempt == 0)
                    {
                        MarkForgottenLocked(path);
                        stamp = _forgotten[path];
                        continue;
                    }
                    throw new DirectoryChangingException(path);
                }
                if (currentStamp == stamp)
                {
                    _forgotten.TryRemove(new KeyValuePair<string, long>(path, stamp));
                    var changed = HasRememberedChangeLocked(named, resolved);
                    RememberNamedLocked(named, resolved, bumpParentEpoch: changed);
                    return SnapshotResolvedLocked(path, _items.GetValueOrDefault(path), liveParent!);
                }
                if (attempt == 0)
                {
                    stamp = currentStamp;
                    continue;
                }
                throw new DirectoryChangingException(path);
            }
        }
    }

    private async Task<DriveItem?> ItemAsync(string path, CancellationToken token)
    {
        var forgotten = _forgotten.TryGetValue(path, out var stamp);
        if (!forgotten && _items.TryGetValue(path, out var known)) return known;
        if (path.Length == 0)
        {
            var root = await api.GetAsync(rootId, token).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.T("Google ドライブに保管庫のフォルダーがありません（削除されたか、ごみ箱にあります）。"));
            lock (_cacheGate)
            {
                if (!forgotten)
                {
                    if (!_forgotten.ContainsKey(""))
                    {
                        if (_items.TryGetValue("", out var cachedRoot) && cachedRoot is not null) return cachedRoot;
                        RememberLocked("", root, null, bumpParentEpoch: false);
                    }
                }
                else if (_forgotten.TryGetValue("", out var currentRootStamp) && currentRootStamp == stamp)
                {
                    _forgotten.TryRemove(new KeyValuePair<string, long>("", stamp));
                    RememberLocked("", root, null, bumpParentEpoch: false);
                }
                else if (!_forgotten.ContainsKey("") && _items.TryGetValue("", out var cachedRoot) && cachedRoot is not null)
                {
                    return cachedRoot;
                }
            }
            return root;
        }
        var parentPath = VaultStorage.Parent(path);
        if (await ItemAsync(parentPath, token).ConfigureAwait(false) is not { IsFolder: true } parent) return null;
        if (forgotten)
        {
            // Forgotten on purpose (to see it as it is now): asked for by name. Only once Google has answered is it no
            // longer forgotten: a look that fails (no connection) leaves it to be asked again, never "not there".
            var (item, _, _, _) = await ResolveForgottenWithParentAsync(path, parent, stamp, token, throwOnIndeterminateParent: false).ConfigureAwait(false);
            return item;
        }
        if (_listed.ContainsKey(parentPath)) return _items.GetValueOrDefault(path);
        // The whole folder in one request, rather than one per name asked for (writing many files asks for many).
        try { await ListAsync(parentPath, token).ConfigureAwait(false); }
        catch (DirectoryChangingException) { }
        if (_items.TryGetValue(path, out var afterList) && !_forgotten.ContainsKey(path)) return afterList;
        if (_listed.ContainsKey(parentPath) && !_forgotten.ContainsKey(path)) return null;
        // A concurrent mutation invalidated the listing before it committed to cache: retry once, then ask by name.
        try { await ListAsync(parentPath, token).ConfigureAwait(false); }
        catch (DirectoryChangingException) { }
        if (_items.TryGetValue(path, out afterList) && !_forgotten.ContainsKey(path)) return afterList;
        if (_listed.ContainsKey(parentPath) && !_forgotten.ContainsKey(path)) return null;
        long fallbackStamp;
        lock (_cacheGate)
        {
            if (_items.TryGetValue(path, out var lateKnown) && !_forgotten.ContainsKey(path)) return lateKnown;
            if (!_forgotten.TryGetValue(path, out fallbackStamp))
            {
                MarkForgottenLocked(path);
                fallbackStamp = _forgotten[path];
            }
        }
        var (resolvedItem, _, _, _) = await ResolveForgottenWithParentAsync(path, parent, fallbackStamp, token, throwOnIndeterminateParent: false).ConfigureAwait(false);
        return resolvedItem;
    }

    /// <summary>The folders that together are the folder at <paramref name="path"/> (the one remembered, and the others of its name).</summary>
    private IEnumerable<DriveItem> FoldersOf(string path, DriveItem folder) =>
        (_copies.GetValueOrDefault(path) ?? []).Where(copy => copy.IsFolder && copy.Id != folder.Id).Prepend(folder);

    /// <summary>Every item that has <paramref name="name"/> in the folder now, asked of Google (in each folder that is the parent).</summary>
    private async Task<IReadOnlyList<DriveItem>> NamedNowAsync(IReadOnlyList<DriveItem> parentFolders, string name, CancellationToken token)
    {
        var found = new List<DriveItem>();
        foreach (var folder in parentFolders)
            found.AddRange(FilterConsistent(await api.ListAsync(folder.Id, token, name).ConfigureAwait(false), folder.Id, name));
        return found;
    }

    /// <summary>
    /// The answer of a look that asked Google for a name just now. A new item is made only from one that says
    /// <see cref="Presence.Absent"/> (<see cref="CreateAsync"/>), and it is made here only: by asking. So nothing is ever
    /// made because this PC remembered the name as free.
    /// </summary>
    private sealed class Asked
    {
        public string Path { get; }
        public string Name => VaultStorage.Name(Path);
        /// <summary>The folder a new item of the name goes into.</summary>
        public DriveItem Parent { get; }
        /// <summary>What has the name now (none: null).</summary>
        public DriveItem? Item { get; }
        /// <summary>What is the same thing as <see cref="Item"/> (see <see cref="Named.Copies"/>).</summary>
        public IReadOnlyList<DriveItem> Copies { get; }
        public Presence Presence { get; }

        private Asked(string path, DriveItem parent, DriveItem? item, IReadOnlyList<DriveItem> copies, Presence presence) =>
            (Path, Parent, Item, Copies, Presence) = (path, parent, item, copies, presence);

        public static async Task<Asked> NowAsync(DriveVaultStorage storage, string path, DriveItem parent, CancellationToken token)
        {
            // In a folder this PC made a moment ago: no other PC can have listed its parent, found it and put this name
            // into it yet, so what this PC knows of it is all there is.
            var parentPath = VaultStorage.Parent(path);
            long stamp;
            lock (storage._cacheGate)
            {
                if (storage.JustMade(parentPath)
                    && !storage._forgotten.ContainsKey(path)
                    && !storage._rivals.ContainsKey(path)
                    && storage._items.TryGetValue(parentPath, out var liveJustMade)
                    && liveJustMade is { IsFolder: true }
                    && liveJustMade.Id == parent.Id)
                {
                    var (remembered, liveParent, justMadeCopies, justMadePresence) = storage.SnapshotResolvedLocked(path, storage._items.GetValueOrDefault(path), liveJustMade);
                    return new Asked(path, liveParent!, remembered, justMadeCopies, justMadePresence);
                }
                storage.MarkForgottenLocked(path);
                stamp = storage._forgotten[path];
            }
            var (item, verifiedParent, copies, presence) = await storage.ResolveForgottenWithParentAsync(path, parent, stamp, token, throwOnIndeterminateParent: true).ConfigureAwait(false);
            return new Asked(path, verifiedParent!, item, copies, presence);
        }
    }

    private bool JustMade(string folder) =>
        _made.TryGetValue(folder, out var at) && Environment.TickCount64 - at < JustMadeFor.TotalMilliseconds && _listed.ContainsKey(folder);

    public async Task<StorageEntry?> FindAsync(string path, CancellationToken cancellationToken = default) =>
        await ItemAsync(path, cancellationToken).ConfigureAwait(false) is { } item ? ToEntry(path, item) : null;

    public StorageEntry? Find(string path) => Wait(() => FindAsync(path));

    public IReadOnlyList<StorageEntry> List(string directory) => Wait(() => ListAsync(directory));

    public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken cancellationToken = default)
    {
        var key = (directory, DirEpoch(directory));
        // (started on the thread pool: the one listing is shared, and must not need its first caller's thread to go on)
        var lazy = _listing.GetOrAdd(key, _ => new Lazy<Task<IReadOnlyList<StorageEntry>>>(() => Task.Run(() => ListNowAsync(directory))));
        var task = lazy.Value;
        _ = task.ContinueWith(_ => _listing.TryRemove(new KeyValuePair<(string Directory, long Epoch), Lazy<Task<IReadOnlyList<StorageEntry>>>>(key, lazy)),
            CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        // (a caller that gives up stops waiting; the shared listing goes on for the others)
        return task.WaitAsync(cancellationToken);
    }

    private bool TrySnapshotListingFolder(string directory, DriveItem resolved, out long expectedEpoch, out long snapshotStamp, out DriveItem[] folders)
    {
        lock (_cacheGate)
        {
            if (!_items.TryGetValue(directory, out var current) || current is not { IsFolder: true } || current.Id != resolved.Id || _forgotten.ContainsKey(directory))
            {
                expectedEpoch = 0;
                snapshotStamp = 0;
                folders = [];
                return false;
            }
            expectedEpoch = DirEpochLocked(directory);
            snapshotStamp = _epochCounter;
            folders = FoldersOf(directory, current).ToArray();
            return true;
        }
    }

    private async Task<IReadOnlyList<StorageEntry>> ListNowAsync(string directory)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (await ItemAsync(directory, CancellationToken.None).ConfigureAwait(false) is not { IsFolder: true } folder) return [];
            if (!TrySnapshotListingFolder(directory, folder, out var expectedEpoch, out var snapshotStamp, out var folders))
            {
                if (attempt < MaxListEpochRetries) continue;
                throw new DirectoryChangingException(directory);
            }
            var folderIds = folders.Select(item => item.Id).ToArray();
            IReadOnlyList<DriveItem> children;
            if (folders.Length == 1)
            {
                children = FilterConsistent(await api.ListAsync(folder.Id, CancellationToken.None).ConfigureAwait(false), folder.Id);
            }
            else
            {
                // Several folders of this name: they are one folder, and their children are listed together.
                var listedParents = await api.ListParentsAsync(folderIds, CancellationToken.None).ConfigureAwait(false);
                children = listedParents.SelectMany(pair => FilterConsistent(pair.Value, pair.Key)).ToList();
            }
            var groups = GroupChildren(directory, children);
            lock (_cacheGate)
            {
                var sameLiveFolder = _items.TryGetValue(directory, out var liveFolder)
                    && liveFolder is { IsFolder: true }
                    && liveFolder.Id == folder.Id
                    && SameFolderSet(FoldersOf(directory, liveFolder), folderIds);
                var supersededByExactDirList = _lastListedStamp.TryGetValue(directory, out var dirStamp) && dirStamp > snapshotStamp && _globalEpoch <= snapshotStamp;
                var supersededByNewerList = LastListedStampLocked(directory) > snapshotStamp || _globalEpoch > snapshotStamp;
                if (sameLiveFolder && !_forgotten.ContainsKey(directory))
                {
                    if (!supersededByNewerList && DirEpochLocked(directory) == expectedEpoch)
                        return ListedGroupsLocked(directory, groups, known: null, expectedEpoch: null);
                    if (supersededByExactDirList && _listed.ContainsKey(directory))
                        return KnownChildren([directory])[directory]
                            .Select(k => _items.TryGetValue(k, out var it) && it is not null ? ToEntry(k, it) : null)
                            .OfType<StorageEntry>()
                            .ToList();
                    if (attempt >= MaxListEpochRetries)
                    {
                        if (supersededByNewerList)
                            throw new DirectoryChangingException(directory);
                        return BuildTransientEntriesLocked(directory, groups, snapshotStamp);
                    }
                }
                else if (attempt >= MaxListEpochRetries)
                {
                    throw new DirectoryChangingException(directory);
                }
            }
        }
    }

    /// <summary>Whether <paramref name="key"/> is a child of <paramref name="directory"/> (not deeper).</summary>
    private static bool IsChild(string key, string directory) =>
        directory.Length == 0
            ? key.Length > 0 && key.IndexOf('/') < 0
            : key.Length > directory.Length + 1 && key[directory.Length] == '/' && key.StartsWith(directory, StringComparison.Ordinal) && key.IndexOf('/', directory.Length + 1) < 0;

    private static List<(string Path, Named Named)> GroupChildren(string directory, IReadOnlyList<DriveItem> children) =>
        children.Where(child => child.Name.Length > 0 && !child.Name.Contains('/'))
            .GroupBy(child => child.Name, StringComparer.Ordinal)
            .Select(group => (Path: VaultStorage.Combine(directory, group.Key), Named: Resolve(group.ToList())))
            .Where(group => group.Named is not null).Select(group => (group.Path, Named: group.Named!)).ToList();

    /// <summary>
    /// Takes in a folder's children as Drive just listed them (<see cref="Resolve"/> sorts out those of one name), what
    /// is no longer there is forgotten, and the folder counts as listed. <paramref name="known"/> (the paths remembered
    /// in the folder) spares a look over everything remembered. When <paramref name="expectedEpoch"/> no longer matches
    /// the folder's cache epoch (a concurrent mutation or invalidation ran while the listing was in flight), shared cache
    /// state is left untouched and transient projections merged with live cached entries are returned instead.
    /// </summary>
    private List<StorageEntry> ListedGroupsLocked(string directory, List<(string Path, Named Named)> groups, IEnumerable<string>? known, long? expectedEpoch, long snapshotStamp = 0, bool deferStampPrune = false)
    {
        if (expectedEpoch is { } expected && DirEpochLocked(directory) != expected)
            return BuildTransientEntriesLocked(directory, groups, snapshotStamp);
        var present = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, named) in groups)
        {
            present.Add(path);
            foreach (var rival in named.Rivals) present.Add(VaultStorage.Combine(directory, RivalName(rival)));
        }
        foreach (var key in (known ?? _items.Keys.Where(key => IsChild(key, directory))).Where(key => !present.Contains(key)).ToArray())
            DropLocked(key, bumpSelfAndBelow: true, bumpParent: false);
        foreach (var (path, named) in groups) RememberNamedLocked(path, named, bumpParentEpoch: false);
        _listed[directory] = 0;
        RecordListedStampLocked(directory, deferPrune: deferStampPrune);
        return present.Select(path => _items.TryGetValue(path, out var item) && item is not null ? ToEntry(path, item) : null).OfType<StorageEntry>().ToList();
    }

    private List<StorageEntry> BuildTransientEntriesLocked(string directory, List<(string Path, Named Named)> groups, long snapshotStamp)
    {
        var entries = new List<StorageEntry>(groups.Count);
        var seenPaths = new HashSet<string>(StringComparer.Ordinal);
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        void AddIfLive(string path, DriveItem item, string? conflictOf)
        {
            if (_items.TryGetValue(path, out var current))
            {
                var updatedAfterSnapshot = _itemEpoch.GetValueOrDefault(path) > snapshotStamp;
                if (current is null)
                {
                    if (updatedAfterSnapshot) return;
                }
                else if (updatedAfterSnapshot
                    || (current.Id == item.Id && current.Version is { } cv && item.Version is { } iv && cv > iv))
                {
                    if (seenIds.Contains(current.Id) || !seenPaths.Add(path)) return;
                    seenIds.Add(current.Id);
                    entries.Add(ToEntry(path, current));
                    return;
                }
            }
            if (seenIds.Contains(item.Id) || !seenPaths.Add(path)) return;
            seenIds.Add(item.Id);
            entries.Add(ToTransientEntry(path, item, conflictOf));
        }
        foreach (var (path, named) in groups)
        {
            AddIfLive(path, named.Entry, conflictOf: null);
            var conflictOfName = VaultStorage.Name(path);
            foreach (var rival in named.Rivals)
                AddIfLive(VaultStorage.Combine(directory, RivalName(rival)), rival, conflictOf: conflictOfName);
        }
        foreach (var pair in _items)
        {
            if (pair.Value is not { } live || !IsChild(pair.Key, directory)) continue;
            if (_itemEpoch.GetValueOrDefault(pair.Key) <= snapshotStamp) continue;
            if (seenPaths.Contains(pair.Key) || seenIds.Contains(live.Id)) continue;
            seenPaths.Add(pair.Key);
            seenIds.Add(live.Id);
            entries.Add(ToEntry(pair.Key, live));
        }
        return entries;
    }

    private static StorageEntry ToTransientEntry(string path, DriveItem item, string? conflictOf) => new(
        VaultStorage.Name(path), item.IsFolder, item.Size, item.ModifiedUtc, RevisionOf(item),
        conflictOf, item.Id, item.ParentId, VersionToken(item),
        item.IsFolder || item.Md5Checksum is null ? null : $"md5:{item.Md5Checksum}:{item.Size}");

    /// <summary>The paths remembered (as there or as missing) directly in each of <paramref name="directories"/>, in one look over everything remembered.</summary>
    private Dictionary<string, List<string>> KnownChildren(IEnumerable<string> directories)
    {
        var known = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var directory in directories) known.TryAdd(directory, []);
        foreach (var key in _items.Keys)
            if (key.Length > 0 && known.TryGetValue(VaultStorage.Parent(key), out var list)) list.Add(key);
        return known;
    }

    /// <summary>
    /// Lists the folders not listed yet among <paramref name="directories"/> together, in a few requests
    /// (<see cref="DriveApi.ListParentsAsync"/>), as one listing of each would.
    /// </summary>
    private async Task ListTogetherAsync(IEnumerable<string> directories, CancellationToken token)
    {
        var folders = new Dictionary<string, string>(StringComparer.Ordinal); // folder id → path
        var expectedSnapshots = new Dictionary<string, (long ExpectedEpoch, long SnapshotStamp)>(StringComparer.Ordinal);
        var expectedFolderIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var expectedFolderSets = new Dictionary<string, string[]>(StringComparer.Ordinal);
        foreach (var directory in directories)
        {
            if (_listed.ContainsKey(directory)) continue;
            if (await ItemAsync(directory, token).ConfigureAwait(false) is not { IsFolder: true } folder) continue;
            lock (_cacheGate)
            {
                if (_listed.ContainsKey(directory)) continue;
                if (!TrySnapshotListingFolder(directory, folder, out var expectedEpoch, out var snapshotStamp, out var dirFolders)) continue;
                if (!expectedSnapshots.TryAdd(directory, (expectedEpoch, snapshotStamp))) continue;
                expectedFolderIds[directory] = folder.Id;
                expectedFolderSets[directory] = dirFolders.Select(one => one.Id).ToArray();
                foreach (var one in dirFolders) folders.TryAdd(one.Id, directory);
            }
        }
        if (folders.Count == 0) return;
        var children = await api.ListParentsAsync(folders.Keys.ToList(), token).ConfigureAwait(false);
        var grouped = folders.GroupBy(pair => pair.Value, pair => pair.Key, StringComparer.Ordinal)
            .Select(group => (
                Directory: group.Key,
                Groups: GroupChildren(group.Key, group.SelectMany(id => FilterConsistent(children.GetValueOrDefault(id) ?? [], id)).ToList()),
                ExpectedEpoch: expectedSnapshots[group.Key].ExpectedEpoch,
                SnapshotStamp: expectedSnapshots[group.Key].SnapshotStamp,
                ExpectedFolderId: expectedFolderIds[group.Key],
                ExpectedFolderSet: expectedFolderSets[group.Key]))
            .ToList();
        lock (_cacheGate)
        {
            var known = KnownChildren(grouped.Select(entry => entry.Directory));
            foreach (var (directory, groups, expectedEpoch, snapshotStamp, expectedFolderId, expectedFolderSet) in grouped)
            {
                if (!_items.TryGetValue(directory, out var liveDir)
                    || liveDir is not { IsFolder: true }
                    || liveDir.Id != expectedFolderId
                    || _forgotten.ContainsKey(directory)
                    || !SameFolderSet(FoldersOf(directory, liveDir), expectedFolderSet)
                    || DirEpochLocked(directory) != expectedEpoch
                    || LastListedStampLocked(directory) > snapshotStamp
                    || _globalEpoch > snapshotStamp)
                    continue;
                ListedGroupsLocked(directory, groups, known[directory], expectedEpoch, snapshotStamp, deferStampPrune: true);
            }
            PruneListedStampsLocked();
        }
    }

    /// <summary>The folders remembered directly in each of <paramref name="directories"/> (from memory), those whose name passes <paramref name="where"/>.</summary>
    private List<string> ChildFolders(IEnumerable<string> directories, Func<string, bool>? where = null)
    {
        lock (_cacheGate)
        {
            return KnownChildren(directories).Values.SelectMany(keys => keys)
                .Where(key => _items.TryGetValue(key, out var item) && item is { IsFolder: true } && (where is null || where(VaultStorage.Name(key))))
                .ToList();
        }
    }

    private readonly object _warmLock = new();
    private Task? _warming;

    /// <summary>
    /// Learns the vault's whole encrypted tree in a handful of requests: "d" (its 2-character folders), all their
    /// d/XX/YYYY… folders, all the entries in those, and the insides of the entries that are folders (dir.c9r, name.c9s,
    /// contents.c9r), each level asked <see cref="DriveApi.ParentsPerQuery"/> folders at a time. Afterwards every look-up
    /// in the tree is answered from memory. Folders already listed are not asked again; callers at the same time share
    /// one warming (a caller that gives up stops waiting, the warming goes on for the others).
    /// </summary>
    public Task WarmTreeAsync(CancellationToken cancellationToken = default)
    {
        Task warming;
        lock (_warmLock)
        {
            if (_warming is null || _warming.IsCompleted) _warming = Task.Run(() => WarmNowAsync(CancellationToken.None));
            warming = _warming;
        }
        return warming.WaitAsync(cancellationToken);
    }

    private async Task WarmNowAsync(CancellationToken token)
    {
        if (await ItemAsync("d", token).ConfigureAwait(false) is not { IsFolder: true }) return;
        await ListTogetherAsync(["d"], token).ConfigureAwait(false);
        // d/XX → d/XX/YYYY… → their entries → the insides of the entries that are folders (directories, long names).
        IReadOnlyCollection<string> level = ChildFolders(["d"]);
        for (var depth = 0; depth < 3 && level.Count > 0; depth++)
        {
            await ListTogetherAsync(level, token).ConfigureAwait(false);
            level = depth switch
            {
                0 => ChildFolders(level),
                1 => ChildFolders(level, name => name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase)),
                _ => []
            };
        }
    }

    /// <summary>The entries of many folders: those listed before from memory, the others listed together in a few requests.</summary>
    public async Task<IReadOnlyDictionary<string, IReadOnlyList<StorageEntry>>> ListManyAsync(IReadOnlyList<string> directories, CancellationToken cancellationToken = default)
    {
        var wanted = directories.Distinct(StringComparer.Ordinal).ToList();
        await ListTogetherAsync(wanted, cancellationToken).ConfigureAwait(false);
        var listed = new Dictionary<string, IReadOnlyList<StorageEntry>>(StringComparer.Ordinal);
        List<string> missing;
        lock (_cacheGate)
        {
            var known = KnownChildren(wanted);
            missing = new List<string>();
            foreach (var directory in wanted)
            {
                if (_listed.ContainsKey(directory))
                    listed[directory] = known[directory]
                        .Select(key => _items.TryGetValue(key, out var item) && item is not null ? ToEntry(key, item) : null)
                        .OfType<StorageEntry>()
                        .ToList();
                else
                    missing.Add(directory);
            }
        }
        foreach (var directory in missing)
            listed[directory] = await ListAsync(directory, cancellationToken).ConfigureAwait(false);
        return listed;
    }

    private async Task<DriveItem> FileAsync(string path, CancellationToken token) =>
        await ItemAsync(path, token).ConfigureAwait(false) is { IsFolder: false } item ? item : throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);

    // ---------------------------------------------------------------- reading

    /// <summary>Small files read before (dir.c9r, name.c9s), by id, each with the revision it was read as: asked again when the file is another revision.</summary>
    private readonly ConcurrentDictionary<string, (string Revision, byte[] Content)> _small = new(StringComparer.Ordinal);

    /// <summary>What tells one content of a file from another, as far as its look-up shows: Drive's checksum, with its size and time.</summary>
    private static string SmallRevision(DriveItem item) => $"{item.Md5Checksum}|{item.Size}|{item.ModifiedUtc.Ticks}";

    public byte[] ReadAllBytes(string path) => Wait(() => ReadAllBytesAsync(path));

    /// <summary>The whole file as Google has it now: asked every time, whatever size or content was remembered for it.</summary>
    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        var item = await CurrentAsync(path, cancellationToken).ConfigureAwait(false) is { IsFolder: false } current ? current
            : throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
        var content = await api.ReadAllAsync(item.Id, MaxWholeFileBytes, cancellationToken).ConfigureAwait(false);
        Keep(path, item, content);
        return content;
    }

    /// <summary>From the copy read before, while the file's look-up shows the revision it was read as (see <see cref="IVaultStorage.ReadSmallAsync"/>).</summary>
    public async Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellationToken = default)
    {
        var item = await FileAsync(path, cancellationToken).ConfigureAwait(false);
        if (_small.TryGetValue(item.Id, out var known) && known.Revision == SmallRevision(item)) return known.Content.ToArray();
        var content = await api.ReadAllAsync(item.Id, MaxWholeFileBytes, cancellationToken).ConfigureAwait(false);
        Keep(path, item, content);
        return content;
    }

    private void Keep(string path, DriveItem item, byte[] content)
    {
        // Another size than was remembered: the file changed elsewhere since this PC looked. What came is what is
        // there now (handed out), but nothing is kept under a revision it is not, and the next look asks again.
        if (content.Length != item.Size)
        {
            _small.TryRemove(item.Id, out _);
            InvalidateMismatchedItem(path);
        }
        else if (content.Length <= MaxSmallFileBytes)
        {
            if (_small.Count >= MaxSmallEntries) _small.Clear();
            _small[item.Id] = (SmallRevision(item), content.ToArray());
        }
    }

    /// <summary>
    /// One opening of the file at <paramref name="path"/> (contract C): its id, revision and size as Google has them now.
    /// <paramref name="expectedVersion"/>, when given, is the version the caller chose the file in; another one fails the opening.
    /// Every range is read from <see cref="DriveItem.HeadRevisionId"/> when available (Google Drive creates a new revision on
    /// every <c>PATCH</c> overwrite, so concurrent edits never disturb an in-progress read). If Drive omits revisions or refuses
    /// them (HTTP 403 for a shared viewer), ranges stream directly with <c>Content-Range</c> size verification and Cryptomator
    /// Format 8 AES-256-GCM authentication.
    /// </summary>
    public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
    {
        var file = await OpenableAsync(path, cancellationToken).ConfigureAwait(false) is { IsFolder: false } current ? current
            : throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
        if (expectedVersion is not null && expectedVersion != VersionToken(file))
        {
            InvalidateMismatchedItem(path);
            throw new StorageFileChangedException(path);
        }
        return new DriveReadSession(this, path, file, expectedVersion);
    }

    /// <summary>A refusal of a read bound to a revision that is no limit (403 "forbidden", "insufficientFilePermissions"…: final audit T1-9).</summary>
    internal static bool RefusesRevision(DriveApiException error) =>
        error is not DriveLimitException && error.StatusCode == HttpStatusCode.Forbidden &&
        !(error.Reason ?? "").Contains("RateLimit", StringComparison.OrdinalIgnoreCase) && !(error.Reason ?? "").Contains("quota", StringComparison.OrdinalIgnoreCase);

    private sealed class DriveReadSession(DriveVaultStorage storage, string path, DriveItem file, string? expectedVersion) : IStorageReadSession
    {
        private readonly string _opening = Guid.NewGuid().ToString("N");
        private volatile bool _revisionsRefused;

        public string ObjectId => file.Id;
        public string Revision => file.HeadRevisionId is { } head ? $"{file.Id}:{head}" : file.Md5Checksum is not null ? RevisionOf(file)! : $"{file.Id}:opening:{_opening}";
        public bool Shareable => file.HeadRevisionId is not null || file.Md5Checksum is not null;
        public long Length => file.Size;

        /// <summary>Verifies live metadata still matches the opened revision before/after direct-stream 403 fallback (P1-7c).</summary>
        private async Task EnsureSameRevisionAsync(CancellationToken cancellationToken)
        {
            var live = await storage.api.GetAsync(file.Id, cancellationToken).ConfigureAwait(false);
            if (live is null || live.Trashed || live.Size != file.Size ||
                (expectedVersion is not null && VersionToken(live) != expectedVersion) ||
                VersionToken(live) != VersionToken(file) ||
                (file.HeadRevisionId is not null && live.HeadRevisionId is not null && live.HeadRevisionId != file.HeadRevisionId) ||
                (file.Version is not null && live.Version is not null && live.Version != file.Version &&
                 (file.Md5Checksum is null || live.Md5Checksum is null || !string.Equals(live.Md5Checksum, file.Md5Checksum, StringComparison.OrdinalIgnoreCase))))
            {
                storage._small.TryRemove(file.Id, out _);
                storage.InvalidateMismatchedItem(path);
                throw new StorageFileChangedException(path);
            }
        }

        public async ValueTask<int> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken, Action<int>? received = null)
        {
            if (offset >= file.Size || destination.Length == 0) return 0;
            destination = destination[..(int)Math.Min(destination.Length, file.Size - offset)];
            int read;
            try
            {
                if (file.HeadRevisionId is { Length: > 0 } revision && !_revisionsRefused)
                {
                    try { read = await storage.api.ReadAsync(file.Id, offset, destination, cancellationToken, received, file.Size, revision).ConfigureAwait(false); }
                    catch (DriveApiException refused) when (RefusesRevision(refused))
                    {
                        _revisionsRefused = true;
                        Console.Error.WriteLine("Drive refused reading a file's revision (a vault shared as a viewer?): streaming directly with expected size.");
                        await EnsureSameRevisionAsync(cancellationToken).ConfigureAwait(false);
                        read = await storage.api.ReadAsync(file.Id, offset, destination, cancellationToken, received, file.Size, revisionId: null).ConfigureAwait(false);
                        await EnsureSameRevisionAsync(cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    read = await storage.api.ReadAsync(file.Id, offset, destination, cancellationToken, received, file.Size, revisionId: null).ConfigureAwait(false);
                    if (_revisionsRefused || expectedVersion is not null) await EnsureSameRevisionAsync(cancellationToken).ConfigureAwait(false);
                }
            }
            catch (Exception error) when (error is DriveItemChangedException or DriveApiException { StatusCode: HttpStatusCode.NotFound })
            {
                storage._small.TryRemove(file.Id, out _);
                storage.InvalidateMismatchedItem(path);
                throw new StorageFileChangedException(path, error);
            }
            if (read < destination.Length)
            {
                storage.InvalidateMismatchedItem(path);
                throw new StorageFileChangedException(path);
            }
            return read;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ---------------------------------------------------------------- the gate every change goes through

    /// <summary>
    /// The one way anything is changed in the Drive. When the change fails, or its answer never comes (Google may have
    /// carried it out all the same), what this PC remembered of the paths it touched is no longer true or no longer
    /// known: it is forgotten, with the "listed" of their folders, so the next look asks Google instead of going on
    /// from a memory that says the opposite of the Drive (a save into a file that is in the trash, over a file that was
    /// renamed, a second folder of the same name).
    /// </summary>
    private async Task<T> ChangeAsync<T>(IReadOnlyList<string> touched, Func<Task<T>> change)
    {
        try { return await change().ConfigureAwait(false); }
        catch
        {
            foreach (var path in touched)
            {
                Forget(path);
            }
            throw;
        }
    }

    /// <summary>
    /// Makes a new item under a name: only from the answer of a look that asked Google now and found the name free.
    /// </summary>
    private Task<DriveItem> CreateAsync(Asked free, IReadOnlyList<string> touched, Func<Asked, Task<DriveItem>> make) =>
        free.Presence == Presence.Absent
            ? ChangeAsync(touched, () => make(free))
            : throw new InvalidOperationException("A new item is made only where Google was just asked and nothing has the name.");

    /// <summary>
    /// What a change made is where the vault shows it: not in Drive's trash (the item, or a folder above it, was
    /// deleted elsewhere meanwhile), and under the name it was made for. Else the change is a failure, and what was
    /// remembered of the place is dropped.
    /// </summary>
    private DriveItem Landed(string path, DriveItem made)
    {
        if (!made.Trashed && made.Name == VaultStorage.Name(_conflictOf.GetValueOrDefault(path) ?? path)) return made;
        var parent = VaultStorage.Parent(path);
        Forget(path);
        if (parent.Length > 0) Forget(parent);
        throw new StorageItemGoneException(path);
    }

    /// <summary>The item at a path as Google has it now, asked by id (never from memory); null when it is in the trash or gone.</summary>
    private async Task<DriveItem?> NowAsync(DriveItem looked, CancellationToken cancellationToken) =>
        await api.GetAsync(looked.Id, cancellationToken).ConfigureAwait(false);

    // ---------------------------------------------------------------- writing

    public void WriteAllBytes(string path, byte[] content) => Wait(() => WriteAllBytesAsync(path, content));

    public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default) =>
        WriteAsync(path, content.Length, null, stream => stream.WriteAsync(content, cancellationToken).AsTask(), cancellationToken);

    public async Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
        (await WriteCoreAsync(path, null, length, modifiedUtc, write, cancellationToken).ConfigureAwait(false)).Required(path);

    /// <summary>
    /// As <see cref="WriteAsync"/>, with the file Drive holds for the content (its id and version: contract E). Null when
    /// the content that landed could not be confirmed as the bytes sent (<see cref="MutationResult.ContentUnconfirmed"/>,
    /// GPT IO-01): the write stands, but no receipt is made on it (a file cut here stays where it was).
    /// </summary>
    public async Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
        (await WriteCoreAsync(path, null, length, modifiedUtc, write, cancellationToken).ConfigureAwait(false)).Required(path) is { ContentUnconfirmed: false } confirmed ? confirmed.Entry : null;

    /// <summary>
    /// Writes a file via Google Drive API v3: <c>POST</c> when absent, or <c>PATCH /upload/drive/v3/files/{id}</c> when
    /// overwriting an existing file (keeping Drive's trash clean and preserving prior versions in Drive Revisions).
    /// <paramref name="expected"/>, when given, verifies absence or matching object/version before uploading.
    /// </summary>
    private async Task<MutationResult> WriteCoreAsync(string path, StorageTarget? expected, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken)
    {
        var parent = await FolderAsync(VaultStorage.Parent(path), cancellationToken).ConfigureAwait(false);
        var asked = await Asked.NowAsync(this, path, parent, cancellationToken).ConfigureAwait(false);
        if (asked.Item is { IsFolder: true }) throw new IOException(Loc.F("同じ名前のフォルダー「{0}」があります。", VaultStorage.Name(path)));

        if (expected is not null)
        {
            if (expected.ObjectId is null && expected.Version is null)
            {
                if (asked.Item is not null) return new MutationResult(MutationOutcome.Conflict, Detail: "already exists");
            }
            else if (asked.Item is not { } there || !IsTarget(there, expected))
            {
                return new MutationResult(MutationOutcome.Conflict, Detail: "changed");
            }
        }

        string? sentMd5 = null;
        var sentLength = 0L;
        var sentParent = asked.Item?.ParentId ?? asked.Parent.Id;
        HashSet<string>? preUploadRevisionIds = null;
        DriveItem made;
        if (asked.Item is not { } existing)
        {
            made = Landed(path, await CreateAsync(asked, [path], free => api.UploadAsync(sentParent = free.Parent.Id, free.Name, length, modifiedUtc, async stream =>
            {
                await using var hashing = new Md5WriteStream(stream);
                await write(hashing).ConfigureAwait(false);
                sentMd5 = hashing.Md5;
                sentLength = hashing.BytesWritten;
            }, cancellationToken)).ConfigureAwait(false));
        }
        else
        {
            void VerifyExisting(DriveItem? now)
            {
                if (now is null || now.Trashed || !StillAsLooked(now, existing) || (expected is not null && !IsTarget(now, expected)))
                    throw new StorageConflictException(path, "changed");
            }
            try
            {
                made = Landed(path, await ChangeAsync([path], () => api.UploadAsync(sentParent, existing.Name, length, modifiedUtc, async stream =>
                {
                    await using var hashing = new Md5WriteStream(stream);
                    await write(hashing).ConfigureAwait(false);
                    sentMd5 = hashing.Md5;
                    sentLength = hashing.BytesWritten;
                }, cancellationToken, existingFileId: existing.Id, verifyBeforeRetry: VerifyExisting,
                    beforeFinalChunk: async () =>
                    {
                        if (expected?.Version is not null && preUploadRevisionIds is null)
                        {
                            try
                            {
                                var preRevs = await api.ListRevisionsAsync(existing.Id, cancellationToken).ConfigureAwait(false);
                                preUploadRevisionIds = preRevs.Select(r => r.Id).Where(id => !string.IsNullOrEmpty(id)).ToHashSet(StringComparer.Ordinal);
                            }
                            catch (Exception ex) when (ex is IOException or HttpRequestException)
                            {
                                preUploadRevisionIds = null;
                            }
                        }
                        VerifyExisting(await NowAsync(existing, cancellationToken).ConfigureAwait(false));
                    })).ConfigureAwait(false));
            }
            catch (StorageConflictException) when (expected is not null)
            {
                return new MutationResult(MutationOutcome.Conflict, Detail: "changed");
            }
        }

        _small.TryRemove(made.Id, out _);
        var resolvedParentId = made.ParentId ?? sentParent;
        var movedAway = made.ParentId is { } madeParent && madeParent != sentParent;
        var parentCommitted = false;
        if (movedAway) Forget(path);
        else parentCommitted = RememberCommittedIfParentLive(path, made with { ParentId = resolvedParentId }, sentParent);
        var expectedLength = length >= 0 ? length : sentLength;
        var unconfirmed = made.Size != expectedLength || sentMd5 is null || made.Md5Checksum is not { } madeMd5 ||
                          !string.Equals(madeMd5, sentMd5, StringComparison.OrdinalIgnoreCase) || made.ParentId != sentParent;
        if (!unconfirmed && expected?.Version is not null && asked.Item is { } overwritten && preUploadRevisionIds is not null && made.Md5Checksum is { Length: > 0 } confirmedMd5)
        {
            await TryRescueConcurrentOverwriteAsync(path, sentParent, overwritten.Name, made, preUploadRevisionIds, confirmedMd5).ConfigureAwait(false);
        }
        if (!unconfirmed && parentCommitted && asked.Item is not null)
        {
            foreach (var copy in asked.Copies)
            {
                if (copy.IsFolder || copy.Id == made.Id) continue;
                try
                {
                    if (await NowAsync(copy, CancellationToken.None).ConfigureAwait(false) is not { Trashed: false } live || !StillAsLooked(live, copy)) continue;
                    long? retryCopyVersion = null;
                    var trashedVersion = await api.TrashAsync(copy.Id, CancellationToken.None, async ct =>
                    {
                        var recheck = await api.GetIncludingTrashAsync(copy.Id, ct).ConfigureAwait(false);
                        if (recheck is null || recheck.Trashed) { retryCopyVersion = recheck?.Version; return false; }
                        if (!StillAsLooked(recheck, copy)) throw new StorageConflictException(path, "changed");
                        return true;
                    }).ConfigureAwait(false);
                    MarkTrashed(copy.Id, trashedVersion ?? retryCopyVersion);
                }
                catch (Exception error) when (error is IOException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None))
                {
                    Console.Error.WriteLine($"Could not move a redundant copy to Drive's trash: {CryptDrive.Windows.AppLog.Describe(error)}");
                }
            }
        }
        if (unconfirmed) Console.Error.WriteLine("An uploaded file's content could not be confirmed as the bytes sent (no receipt is made on it).");
        return new MutationResult(MutationOutcome.Applied, ToEntry(path, made)) { ContentUnconfirmed = unconfirmed };
    }

    /// <summary>
    /// Detects concurrent mid-upload overwrites by other devices via exact revision-ID set subtraction
    /// <c>R_post \ (R_pre U {r_own})</c> on Google Drive's <c>revisions.list</c>. Because Drive sorts
    /// <c>revisions.list</c> by client-supplied <c>modifiedTime</c> ascending rather than server commit order,
    /// index/timestamp heuristics fail whenever any device uploads an older <c>modifiedTime</c>; set subtraction
    /// is completely order-independent and guarantees zero false positives on sequential saves.
    /// </summary>
    private async Task TryRescueConcurrentOverwriteAsync(string path, string parentId, string fileName, DriveItem made, IReadOnlySet<string> preUploadRevisionIds, string newMd5)
    {
        try
        {
            var revisions = await api.ListRevisionsAsync(made.Id, CancellationToken.None).ConfigureAwait(false);
            if (revisions.Count < 2) return;

            string? ownRevisionId = null;
            if (made.HeadRevisionId is { Length: > 0 } headId
                && revisions.Any(r => string.Equals(r.Id, headId, StringComparison.Ordinal)))
            {
                ownRevisionId = headId;
            }
            else
            {
                for (var i = revisions.Count - 1; i >= 0; i--)
                {
                    var rev = revisions[i];
                    if (!preUploadRevisionIds.Contains(rev.Id)
                        && string.Equals(rev.Md5Checksum, newMd5, StringComparison.OrdinalIgnoreCase))
                    {
                        ownRevisionId = rev.Id;
                        break;
                    }
                }
            }

            var rivals = new List<DriveRevision>();
            var seenIds = new HashSet<string>(StringComparer.Ordinal);
            var seenMd5s = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var rev in revisions)
            {
                if (preUploadRevisionIds.Contains(rev.Id)) continue;
                if (ownRevisionId is not null && string.Equals(rev.Id, ownRevisionId, StringComparison.Ordinal)) continue;
                if (rev.Md5Checksum is not { Length: > 0 } md5) continue;
                if (string.Equals(md5, newMd5, StringComparison.OrdinalIgnoreCase)) continue;
                if (!seenIds.Add(rev.Id) || !seenMd5s.Add(md5)) continue;
                rivals.Add(rev);
            }
            if (rivals.Count == 0) return;

            foreach (var rival in rivals)
            {
                var rescuedModified = rival.ModifiedUtc != DateTime.MinValue && rival.ModifiedUtc < made.ModifiedUtc
                    ? rival.ModifiedUtc
                    : made.ModifiedUtc.AddSeconds(-1);
                if (rival.Size <= 4 * 1024 * 1024)
                {
                    using var buffer = new MemoryStream(rival.Size > 0 ? (int)rival.Size : 0);
                    await api.DownloadRevisionAsync(made.Id, rival.Id, buffer, CancellationToken.None).ConfigureAwait(false);
                    var len = buffer.Length;
                    await api.UploadAsync(parentId, fileName, len, rescuedModified, async output =>
                    {
                        buffer.Position = 0;
                        await buffer.CopyToAsync(output, CancellationToken.None).ConfigureAwait(false);
                    }, CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    var tempFile = Path.Combine(Path.GetTempPath(), $"cryptdrive-rev-{Guid.NewGuid():N}.tmp");
                    try
                    {
                        long len;
                        await using (var fs = new FileStream(tempFile, FileMode.CreateNew, FileAccess.Write, FileShare.None, 64 * 1024, useAsync: true))
                        {
                            await api.DownloadRevisionAsync(made.Id, rival.Id, fs, CancellationToken.None).ConfigureAwait(false);
                            len = fs.Length;
                        }
                        await api.UploadAsync(parentId, fileName, len, rescuedModified, async output =>
                        {
                            await using var input = new FileStream(tempFile, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, useAsync: true);
                            await input.CopyToAsync(output, CancellationToken.None).ConfigureAwait(false);
                        }, CancellationToken.None).ConfigureAwait(false);
                    }
                    finally
                    {
                        try { if (File.Exists(tempFile)) File.Delete(tempFile); }
                        catch (Exception cleanupError) when (cleanupError is IOException or UnauthorizedAccessException) { }
                    }
                }
            }
            Forget(path);
            Console.Error.WriteLine("Detected a concurrent overwrite on Drive and preserved the previous revision as a conflict copy.");
        }
        catch (DriveApiException error) when (error.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.NotFound)
        {
            // Drive omitted or refused revision history (e.g. shared viewer/editor restrictions): keep the completed upload.
        }
        catch (Exception error) when (error is IOException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None))
        {
            Console.Error.WriteLine($"Could not inspect Drive revisions after overwrite: {CryptDrive.Windows.AppLog.Describe(error)}");
        }
    }

    /// <summary>A stream that passes what is written on and keeps the MD5 of it (Drive's checksum of a file, compared with the bytes sent).</summary>
    private sealed class Md5WriteStream(Stream inner) : Stream
    {
        private readonly System.Security.Cryptography.IncrementalHash _md5 = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.MD5);
        private string? _done;

        /// <summary>The MD5 of everything written (lowercase hex, as Drive gives it), once writing is over.</summary>
        public string Md5 => _done ??= Convert.ToHexString(_md5.GetHashAndReset()).ToLowerInvariant();
        public long BytesWritten { get; private set; }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count)
        {
            _md5.AppendData(buffer, offset, count);
            BytesWritten += count;
            inner.Write(buffer, offset, count);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _md5.AppendData(buffer.Span);
            BytesWritten += buffer.Length;
            return inner.WriteAsync(buffer, cancellationToken);
        }

        protected override void Dispose(bool disposing)
        {
            // (the stream written into is the upload's own: it is not closed here)
            if (disposing) _md5.Dispose();
            base.Dispose(disposing);
        }

        public override ValueTask DisposeAsync()
        {
            Dispose(true);
            GC.SuppressFinalize(this);
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A change of the object <paramref name="expected"/> names, in the version it names (contract B); see <see cref="IVaultStorage.MutateAsync"/>.</summary>
    public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken) => change switch
    {
        StorageMutation.Write write => await WriteCoreAsync(expected.Path, expected, write.Length, write.ModifiedUtc, write.Produce, cancellationToken).ConfigureAwait(false),
        StorageMutation.Delete => await DeleteCoreAsync(expected.Path, expected, cancellationToken).ConfigureAwait(false),
        StorageMutation.Move move => await MoveCoreAsync(expected.Path, move.NewPath, expected, cancellationToken).ConfigureAwait(false),
        StorageMutation.SetModifiedTime touch => await SetModifiedTimeCoreAsync(expected.Path, expected, touch.ModifiedUtc, cancellationToken).ConfigureAwait(false),
        _ => MutationResult.Unsupported
    };

    private async Task<MutationResult> SetModifiedTimeCoreAsync(string path, StorageTarget expected, DateTime modifiedUtc, CancellationToken cancellationToken)
    {
        var item = await ItemAsync(path, cancellationToken).ConfigureAwait(false);
        if (item is not { IsFolder: false } || !IsTarget(item, expected))
        {
            InvalidateMismatchedItem(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: item is null ? "gone" : "changed");
        }
        var recentlyVerified = expected.ObjectId is not null
            && expected.Version is not null
            && item.Md5Checksum is not null
            && _checkedAt.TryGetValue(item.Id, out var checkedAt)
            && Environment.TickCount64 - checkedAt < OpenedCountsFor;
        DriveItem targetItem = item;
        if (!recentlyVerified)
        {
            var now = await api.GetAsync(item.Id, cancellationToken).ConfigureAwait(false);
            if (now is null || now.Trashed || now.IsFolder || !StillAsLooked(now, item) || !IsTarget(now, expected))
            {
                InvalidateMismatchedItem(path);
                return new MutationResult(MutationOutcome.Conflict, Detail: now is null || now.Trashed ? "gone" : "changed");
            }
            RememberChecked(now.Id);
            targetItem = now with { ParentId = now.ParentId ?? item.ParentId };
        }
        DriveItem updated;
        try
        {
            updated = Landed(path, await ChangeAsync([path], () => api.SetModifiedTimeAsync(targetItem.Id, modifiedUtc, cancellationToken)).ConfigureAwait(false));
        }
        catch (DriveApiException error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            InvalidateMismatchedItem(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: "gone");
        }
        catch (StorageItemGoneException)
        {
            InvalidateMismatchedItem(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: "gone");
        }
        var resolvedParentId = updated.ParentId ?? targetItem.ParentId ?? (await ItemAsync(VaultStorage.Parent(path), cancellationToken).ConfigureAwait(false))?.Id;
        var resolved = resolvedParentId is not null ? updated with { ParentId = resolvedParentId } : updated;
        var versionStableAcrossPatch = expected.Version is null || !expected.Version.StartsWith("v:", StringComparison.Ordinal);
        var postPatchMatches = versionStableAcrossPatch
            ? IsTarget(resolved, expected)
            : (expected.ObjectId is null || expected.ObjectId == resolved.Id)
              && (expected.ParentId is null || resolved.ParentId is null || expected.ParentId == resolved.ParentId)
              && resolved.Size == targetItem.Size;
        if (!postPatchMatches)
        {
            InvalidateMismatchedItem(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: "changed");
        }
        if (resolvedParentId is not null)
            RememberCommittedIfParentLive(path, resolved, resolvedParentId);
        return new MutationResult(MutationOutcome.Applied, ToEntry(path, resolved));
    }

    /// <summary>The folder at <paramref name="path"/>, made (with its parents) when missing.</summary>
    private async Task<DriveItem> FolderAsync(string path, CancellationToken token)
    {
        if (await ItemAsync(path, token).ConfigureAwait(false) is { } item)
            return item.IsFolder ? item : throw new IOException(Loc.F("「{0}」はファイルです。", VaultStorage.Name(path)));
        // Not there as far as this PC remembers (Presence.Unknown): made through the one making of this path under way,
        // which asks Google first. Callers needing the same new folder at once (files written side by side into a new
        // d/XX) share it, so it is made once.
        var lazy = _making.GetOrAdd(path, key => new Lazy<Task<DriveItem>>(() => Task.Run(() => MakeFolderAsync(key))));
        return await lazy.Value.WaitAsync(token).ConfigureAwait(false);
    }

    private async Task<DriveItem> MakeFolderAsync(string path)
    {
        try
        {
            var parentPath = VaultStorage.Parent(path);
            var parent = await FolderAsync(parentPath, CancellationToken.None).ConfigureAwait(false);
            var asked = await Asked.NowAsync(this, path, parent, CancellationToken.None).ConfigureAwait(false);
            if (asked.Item is { } now) return now.IsFolder ? now : throw new IOException(Loc.F("「{0}」はファイルです。", VaultStorage.Name(path)));
            var created = Landed(path, await CreateAsync(asked, [path], free => api.CreateFolderAsync(free.Parent.Id, free.Name, CancellationToken.None)).ConfigureAwait(false));
            var resolvedParentId = created.ParentId ?? asked.Parent.Id;
            RememberCommittedIfParentLive(path, created with { ParentId = resolvedParentId }, asked.Parent.Id, markNewEmptyFolder: true);
            return created;
        }
        finally { _making.TryRemove(path, out _); }
    }

    public void CreateDirectory(string path) => Wait(() => CreateDirectoryAsync(path));

    public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => FolderAsync(path, cancellationToken);

    // ---------------------------------------------------------------- deleting and moving

    public void Delete(string path) => Wait(() => DeleteAsync(path));

    /// <summary>
    /// Sends the path to Drive's trash (restorable there for 30 days), with what is the same thing as it: the other
    /// folders of its name (their children were shown as its own) and copies of the file with the same content. A file
    /// of the name with another content is another file: it stays, and is the path's from now on.
    /// </summary>
    public async Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default)
    {
        Forget(path);
        var item = await CurrentAsync(path, cancellationToken).ConfigureAwait(false);
        if (item is not { IsFolder: true }) return false;
        DriveItem[] verifiedFolderCopies;
        lock (_cacheGate)
        {
            if (_rivals.TryGetValue(path, out var rivals) && rivals.Count > 0) return false;
            verifiedFolderCopies = _items.TryGetValue(path, out var cached) && cached is { IsFolder: true } && cached.Id == item.Id
                ? (_copies.GetValueOrDefault(path) ?? []).Where(c => c.IsFolder && c.Id != item.Id).ToArray()
                : [];
        }
        if (await HasLiveChildAsync(item.Id, allowedFile, cancellationToken).ConfigureAwait(false)) return false;
        var verifiedCopyIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var copy in verifiedFolderCopies)
        {
            if (await HasLiveChildAsync(copy.Id, allowedFile, cancellationToken).ConfigureAwait(false)) return false;
            verifiedCopyIds.Add(copy.Id);
        }
        var result = await DeleteCoreAsync(
            path,
            new StorageTarget(path, item.Id, item.ParentId, item.Name, null),
            cancellationToken,
            verifiedEmptyFolderCopyIds: verifiedCopyIds,
            recheckEmptyAllowedFile: allowedFile,
            recheckEmptyAfterTrash: true).ConfigureAwait(false);
        return result.Outcome == MutationOutcome.Applied;
    }

    /// <summary>Checks live children of <paramref name="folderId"/>, verifying any consistency-suppressed hits via strongly-consistent files.get (P1-7b).</summary>
    private async Task<bool> HasLiveChildAsync(string folderId, string? allowedFile, CancellationToken cancellationToken)
    {
        var raw = await api.ListAsync(folderId, cancellationToken).ConfigureAwait(false);
        var filtered = FilterConsistent(raw, folderId);
        if (filtered.Any(child => !child.Trashed && (child.IsFolder || allowedFile is null || !string.Equals(child.Name, allowedFile, StringComparison.Ordinal))))
            return true;
        if (filtered.Count < raw.Count)
        {
            var kept = filtered.Select(child => child.Id).ToHashSet(StringComparer.Ordinal);
            foreach (var suppressed in raw)
            {
                if (kept.Contains(suppressed.Id) || suppressed.Trashed) continue;
                if (!suppressed.IsFolder && allowedFile is not null && string.Equals(suppressed.Name, allowedFile, StringComparison.Ordinal)) continue;
                var live = await api.GetAsync(suppressed.Id, cancellationToken).ConfigureAwait(false);
                if (live is not null && !live.Trashed && live.ParentId == folderId)
                {
                    _movedAt.TryRemove(suppressed.Id, out _);
                    _trashedAt.TryRemove(suppressed.Id, out _);
                    return true;
                }
            }
        }
        return false;
    }

    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default) =>
        (await DeleteCoreAsync(path, null, cancellationToken).ConfigureAwait(false)).Required(path);

    /// <summary>
    /// Moves the item at <paramref name="path"/> to Drive's trash (<c>trashed=true</c>, 30-day restorable; never
    /// <c>files.delete</c>). When <paramref name="expected"/> is given, verifies object id, parent folder, name, and
    /// version via <c>files.get</c> before trashing; any mismatch returns <see cref="MutationOutcome.Conflict"/>.
    /// </summary>
    private async Task<MutationResult> DeleteCoreAsync(
        string path,
        StorageTarget? expected,
        CancellationToken cancellationToken,
        IReadOnlySet<string>? verifiedEmptyFolderCopyIds = null,
        string? recheckEmptyAllowedFile = null,
        bool recheckEmptyAfterTrash = false)
    {
        var item = expected is null
            ? await CurrentAsync(path, cancellationToken).ConfigureAwait(false)
            : await ItemAsync(path, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            if (expected is not null) return new MutationResult(MutationOutcome.Conflict, Detail: "gone");
            throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
        }
        if (expected is not null)
        {
            if (expected.ObjectId is { } id && id != item.Id)
            {
                InvalidateMismatchedItem(path);
                return new MutationResult(MutationOutcome.Conflict, Detail: "another item");
            }
            var now = await api.GetAsync(item.Id, cancellationToken).ConfigureAwait(false);
            if (now is null || now.Trashed || now.Name != item.Name ||
                item.ParentId is not null && now.ParentId != item.ParentId ||
                !IsTarget(now, expected))
            {
                InvalidateMismatchedItem(path);
                return new MutationResult(MutationOutcome.Conflict, Detail: now is null || now.Trashed ? "gone" : "changed");
            }
            item = now;
        }
        DriveItem[] copies;
        lock (_cacheGate)
        {
            copies = _items.TryGetValue(path, out var cached) && cached is not null && cached.Id == item.Id
                ? (_copies.GetValueOrDefault(path) ?? [])
                    .Where(c => c.Id != item.Id
                        && (item.IsFolder
                            ? c.IsFolder && (verifiedEmptyFolderCopyIds is null || verifiedEmptyFolderCopyIds.Contains(c.Id))
                            : !c.IsFolder && SameContent(c, item)))
                    .ToArray()
                : [];
        }
        long? retryTrashedVersion = null;
        long? trashedVersion;
        try
        {
            trashedVersion = await ChangeAsync([path], () => api.TrashAsync(item.Id, cancellationToken, async ct =>
            {
                var current = await api.GetIncludingTrashAsync(item.Id, ct).ConfigureAwait(false);
                if (current is null || current.Trashed)
                {
                    retryTrashedVersion = current?.Version;
                    return false;
                }
                if (!StillAsLooked(current, item) || (expected is not null && !IsTarget(current, expected)))
                    throw new StorageConflictException(path, "changed");
                return true;
            })).ConfigureAwait(false);
        }
        catch (StorageConflictException) when (expected is not null)
        {
            InvalidateMismatchedItem(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: "changed");
        }
        MarkTrashed(item.Id, trashedVersion ?? retryTrashedVersion);
        if (recheckEmptyAfterTrash && item.IsFolder && await HasLiveChildAsync(item.Id, recheckEmptyAllowedFile, CancellationToken.None).ConfigureAwait(false))
        {
            try { await api.UntrashAsync(item.Id, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None))
            {
                Console.Error.WriteLine($"Could not restore non-empty folder from Drive's trash: {CryptDrive.Windows.AppLog.Describe(error)}");
            }
            _trashedAt.TryRemove(item.Id, out _);
            Forget(path);
            return new MutationResult(MutationOutcome.Conflict, Detail: "not empty");
        }
        foreach (var copy in copies)
        {
            if (copy.Id == item.Id) continue;
            try
            {
                if (await NowAsync(copy, CancellationToken.None).ConfigureAwait(false) is { } current && StillAsLooked(current, copy))
                {
                    long? retryCopyVersion = null;
                    var copyTrashedVersion = await api.TrashAsync(copy.Id, CancellationToken.None, async ct =>
                    {
                        var recheck = await api.GetIncludingTrashAsync(copy.Id, ct).ConfigureAwait(false);
                        if (recheck is null || recheck.Trashed) { retryCopyVersion = recheck?.Version; return false; }
                        if (!StillAsLooked(recheck, copy)) throw new StorageConflictException(path, "changed");
                        return true;
                    }).ConfigureAwait(false);
                    MarkTrashed(copy.Id, copyTrashedVersion ?? retryCopyVersion);
                    if (recheckEmptyAfterTrash && copy.IsFolder && await HasLiveChildAsync(copy.Id, recheckEmptyAllowedFile, CancellationToken.None).ConfigureAwait(false))
                    {
                        try { await api.UntrashAsync(copy.Id, CancellationToken.None).ConfigureAwait(false); }
                        catch (Exception restoreErr) when (restoreErr is IOException or HttpRequestException || Cancellation.IsTimeout(restoreErr, CancellationToken.None)) { }
                        _trashedAt.TryRemove(copy.Id, out _);
                    }
                }
            }
            catch (Exception error) when (error is IOException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None))
            {
                Console.Error.WriteLine($"Could not move a copy to Drive's trash: {CryptDrive.Windows.AppLog.Describe(error)}");
            }
        }
        _small.TryRemove(item.Id, out _);
        Gone(path);
        return new MutationResult(MutationOutcome.Applied);
    }

    /// <summary>
    /// The path's item left it (deleted, moved away): nothing is there. Where other items of its name were shown beside
    /// it, one of them has the name now: Google is asked at the next look, never guessed.
    /// </summary>
    private void Gone(string path)
    {
        lock (_cacheGate) GoneLocked(path);
    }

    private void GoneLocked(string path)
    {
        var named = _conflictOf.GetValueOrDefault(path);
        var hadRivals = _rivals.TryGetValue(path, out var rivals);
        DropLocked(path, bumpSelfAndBelow: true, bumpParent: true);
        // A path of this storage's making: simply gone, and the name its item had is sorted out again.
        if (named is not null) { MarkForgottenLocked(named); return; }
        if (!hadRivals) { RememberLocked(path, null, null, bumpParentEpoch: true); return; }
        // (kept, so the answer drops those that are no rivals any more)
        _rivals[path] = rivals!;
        MarkForgottenLocked(path);
    }

    /// <summary>
    /// Copies a file inside Google Drive (files.copy): Google makes the copy, so nothing is downloaded or uploaded. An
    /// item of that name there already is refused (asked of Google now, not remembered).
    /// </summary>
    public async Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        var item = await ItemAsync(sourcePath, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), sourcePath);
        if (item.IsFolder) throw new IOException(Loc.F("「{0}」はフォルダーです。", VaultStorage.Name(sourcePath)));
        var parent = await FolderAsync(VaultStorage.Parent(destinationPath), cancellationToken).ConfigureAwait(false);
        var asked = await Asked.NowAsync(this, destinationPath, parent, cancellationToken).ConfigureAwait(false);
        if (asked.Presence != Presence.Absent) throw new IOException(Loc.F("「{0}」はすでにあります。", VaultStorage.Name(destinationPath)));
        var copied = Landed(destinationPath, await CreateAsync(asked, [destinationPath],
            free => api.CopyFileAsync(item.Id, free.Parent.Id, free.Name, item.ModifiedUtc, cancellationToken, item)).ConfigureAwait(false));
        var resolvedParentId = copied.ParentId ?? asked.Parent.Id;
        RememberCommittedIfParentLive(destinationPath, copied with { ParentId = resolvedParentId }, asked.Parent.Id);
    }

    public void Move(string oldPath, string newPath) => Wait(() => MoveAsync(oldPath, newPath));

    public async Task MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) =>
        (await MoveCoreAsync(oldPath, newPath, null, cancellationToken).ConfigureAwait(false)).Required(oldPath);

    /// <summary>
    /// Renames or moves the item at <paramref name="oldPath"/>: only while it is still as it was looked at (asked for by
    /// its id just before), and with <paramref name="expected"/> only the object and version it names. A move to another
    /// folder names the folder it leaves (Drive refuses it when the item is in another one by then).
    /// </summary>
    private async Task<MutationResult> MoveCoreAsync(string oldPath, string newPath, StorageTarget? expected, CancellationToken cancellationToken)
    {
        bool canReuseRecentFileCheck = false;
        if (expected is null || expected.Version is null)
        {
            lock (_cacheGate)
            {
                canReuseRecentFileCheck = !_forgotten.ContainsKey(oldPath)
                    && _items.TryGetValue(oldPath, out var cachedItem)
                    && cachedItem is { IsFolder: false, Md5Checksum: not null }
                    && (expected?.ObjectId is null || cachedItem.Id == expected.ObjectId)
                    && (!_copies.TryGetValue(oldPath, out var existingCopies) || existingCopies.Count == 0);
            }
        }
        var item = expected is null
            ? await CurrentAsync(oldPath, cancellationToken, canReuseRecentFileCheck ? TimeSpan.FromMilliseconds(OpenedCountsFor) : null).ConfigureAwait(false)
            : await ItemAsync(oldPath, cancellationToken).ConfigureAwait(false);
        if (item is null)
        {
            if (expected is not null) return new MutationResult(MutationOutcome.Conflict, Detail: "gone");
            throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath);
        }
        if (expected?.ObjectId is { } id && id != item.Id)
        {
            InvalidateMismatchedItem(oldPath);
            return new MutationResult(MutationOutcome.Conflict, Detail: "another item");
        }
        var now = expected is null
            ? item
            : (canReuseRecentFileCheck && _checkedAt.TryGetValue(item.Id, out var recentCheckAt) && Environment.TickCount64 - recentCheckAt < OpenedCountsFor)
                ? item
                : await NowAsync(item, cancellationToken).ConfigureAwait(false);
        if (now is null || now.Trashed || now.Name != item.Name ||
            item.ParentId is not null && now.ParentId != item.ParentId ||
            expected is not null && !IsTarget(now, expected))
        {
            Forget(oldPath);
            return new MutationResult(MutationOutcome.Conflict, Detail: now is null || now.Trashed ? "gone" : "changed");
        }
        item = now with { ParentId = now.ParentId ?? item.ParentId };
        var from = item.ParentId ?? (await ItemAsync(VaultStorage.Parent(oldPath), cancellationToken).ConfigureAwait(false))?.Id
                   ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", VaultStorage.Parent(oldPath)));
        var oldParentPath = VaultStorage.Parent(oldPath);
        IReadOnlyList<(DriveItem Copy, string ExpectedParentId)> copies;
        bool copiesSnapshotted;
        lock (_cacheGate)
        {
            if (_items.TryGetValue(oldPath, out var cachedSource)
                && cachedSource is not null
                && cachedSource.Id == item.Id
                && ParentMatchesForCommitLocked(oldPath, from)
                && _items.TryGetValue(oldParentPath, out var liveOldParent)
                && liveOldParent is { IsFolder: true })
            {
                var validFromIds = FoldersOf(oldParentPath, liveOldParent).Select(f => f.Id).ToHashSet(StringComparer.Ordinal);
                copies = (_copies.GetValueOrDefault(oldPath) ?? [])
                    .Where(c => c.Id != item.Id
                        && (c.ParentId is null || validFromIds.Contains(c.ParentId))
                        && (item.IsFolder ? c.IsFolder : !c.IsFolder && SameContent(c, item)))
                    .Select(c => (c, c.ParentId ?? from))
                    .ToArray();
                copiesSnapshotted = true;
            }
            else
            {
                copies = [];
                copiesSnapshotted = false;
            }
        }
        var to = await FolderAsync(VaultStorage.Parent(newPath), cancellationToken).ConfigureAwait(false);
        var asked = await Asked.NowAsync(this, newPath, to, cancellationToken).ConfigureAwait(false);
        to = asked.Parent;
        if (asked.Presence != Presence.Absent) throw new IOException(Loc.F("「{0}」はすでにあります。", VaultStorage.Name(newPath)));
        var name = asked.Name;
        DriveItem moved;
        try
        {
            moved = Landed(newPath, await CreateAsync(asked, [oldPath, newPath],
                free => api.UpdateAsync(item.Id, name == item.Name ? null : name, from, free.Parent.Id, cancellationToken)).ConfigureAwait(false));
            MarkMoved(moved.Id, to.Id, moved.Name, moved.Version);
        }
        catch (StorageItemGoneException)
        {
            Forget(oldPath);
            throw;
        }
        // Other folders of the same name are one logical folder: move them along. Redundant identical-content file copies go to Drive's trash.
        var movedCopies = new List<DriveItem>();
        var trashedFileCopyIds = new HashSet<string>(StringComparer.Ordinal);
        var expectedFolderCopyCount = copies.Count(entry => entry.Copy.IsFolder);
        foreach (var (copy, expectedCopyParent) in copies)
        {
            try
            {
                if (await NowAsync(copy, CancellationToken.None).ConfigureAwait(false) is not { } current || !StillAsLooked(current, copy)) continue;
                if (current.ParentId is { } cp && cp != expectedCopyParent) continue;
                bool copyParentStillLive;
                lock (_cacheGate) copyParentStillLive = ParentMatchesForCommitLocked(oldPath, expectedCopyParent);
                if (!copyParentStillLive) continue;
                if (!copy.IsFolder)
                {
                    long? retryCopyVersion = null;
                    var trashedVersion = await api.TrashAsync(copy.Id, CancellationToken.None, async ct =>
                    {
                        var recheck = await api.GetIncludingTrashAsync(copy.Id, ct).ConfigureAwait(false);
                        if (recheck is null || recheck.Trashed) { retryCopyVersion = recheck?.Version; return false; }
                        if (!StillAsLooked(recheck, copy)) throw new StorageConflictException(oldPath, "changed");
                        return true;
                    }).ConfigureAwait(false);
                    MarkTrashed(copy.Id, trashedVersion ?? retryCopyVersion);
                    trashedFileCopyIds.Add(copy.Id);
                    continue;
                }
                var movedCopy = await ChangeAsync([oldPath, newPath],
                    () => api.UpdateAsync(copy.Id, name == copy.Name ? null : name, expectedCopyParent, to.Id, CancellationToken.None)).ConfigureAwait(false);
                MarkMoved(movedCopy.Id, to.Id, movedCopy.Name, movedCopy.Version);
                movedCopies.Add(movedCopy);
            }
            catch (Exception error) when (error is IOException or HttpRequestException || Cancellation.IsTimeout(error, CancellationToken.None))
            {
                Console.Error.WriteLine($"Could not move or tidy another item of the same name: {CryptDrive.Windows.AppLog.Describe(error)}");
            }
        }

        // What was known under the old path is now under the new one (the ids stay the same: their paths change).
        lock (_cacheGate)
        {
            if (oldPath.Length == 0)
            {
                TouchGlobalEpochLocked();
            }
            else
            {
                if (item.IsFolder) TouchDirectoryEpochLocked(oldPath);
                TouchDirectoryEpochLocked(VaultStorage.Parent(oldPath));
            }
            foreach (var key in _items.Keys.Where(key => Under(key, oldPath)).ToArray())
                if (_items.TryGetValue(key, out var child) && child is { IsFolder: true })
                    TouchDirectoryEpochLocked(key);
            foreach (var key in _listed.Keys.Where(key => Under(key, oldPath)).ToArray())
                TouchDirectoryEpochLocked(key);
            foreach (var key in _made.Keys.Where(key => Under(key, oldPath)).ToArray())
                TouchDirectoryEpochLocked(key);

            var sourceParentLive = ParentMatchesForCommitLocked(oldPath, from);
            var destinationParentLive = ParentMatchesForCommitLocked(newPath, to.Id);
            DriveItem? liveSourceAtCommit = null;
            var liveSourceMatchesWinner = copiesSnapshotted
                && !_forgotten.ContainsKey(oldPath)
                && _items.TryGetValue(oldPath, out liveSourceAtCommit)
                && liveSourceAtCommit is not null
                && liveSourceAtCommit.Id == item.Id
                && liveSourceAtCommit.IsFolder == item.IsFolder;
            var allFolderCopiesMoved = !item.IsFolder
                ? liveSourceMatchesWinner
                    && (_copies.GetValueOrDefault(oldPath) ?? []).All(c => c.Id == item.Id || (!c.IsFolder && trashedFileCopyIds.Contains(c.Id)))
                : liveSourceMatchesWinner
                    && movedCopies.Count == expectedFolderCopyCount
                    && SameFolderSet(FoldersOf(oldPath, liveSourceAtCommit!), movedCopies.Select(c => c.Id).Append(item.Id).ToArray());
            if (destinationParentLive)
            {
                if (sourceParentLive && allFolderCopiesMoved)
                {
                    foreach (var key in _items.Keys.Where(key => Under(key, oldPath)).ToArray())
                    {
                        if (!_items.TryRemove(key, out var child)) continue;
                        _itemEpoch.Remove(key);
                        var target = newPath + key[oldPath.Length..];
                        _items[target] = child;
                        if (child is not null) _paths[child.Id] = target;
                        if (child is { IsFolder: true }) TouchDirectoryEpochLocked(target);
                        if (target.Length > 0) TouchDirectoryEpochLocked(VaultStorage.Parent(target));
                        _itemEpoch[target] = ++_epochCounter;
                    }
                    Rekey(_copies, oldPath, newPath, (target, list) =>
                    {
                        foreach (var copy in list) _paths[copy.Id] = target;
                        if (list.Any(copy => copy.IsFolder)) TouchDirectoryEpochLocked(target);
                    });
                    Rekey(_listed, oldPath, newPath, (target, _) => TouchDirectoryEpochLocked(target));
                    Rekey(_made, oldPath, newPath, (target, _) => TouchDirectoryEpochLocked(target));
                    foreach (var key in _rivals.Keys.Where(key => Under(key, oldPath)).ToArray())
                        if (_rivals.TryRemove(key, out var list)) _rivals[newPath + key[oldPath.Length..]] = list.Select(rival => newPath + rival[oldPath.Length..]).ToList();
                    foreach (var key in _conflictOf.Keys.Where(key => Under(key, oldPath)).ToArray())
                        if (_conflictOf.TryRemove(key, out var named)) _conflictOf[newPath + key[oldPath.Length..]] = newPath + named[oldPath.Length..];
                }
                foreach (var key in _forgotten.Keys.Where(k => AtOrUnder(k, oldPath) || AtOrUnder(k, newPath)).ToArray())
                    _forgotten.TryRemove(key, out _);
                if (sourceParentLive && allFolderCopiesMoved)
                {
                    GoneLocked(oldPath);
                }
                else
                {
                    DropLocked(oldPath, bumpSelfAndBelow: true, bumpParent: true);
                    MarkForgottenLocked(oldPath);
                    _listed.TryRemove(VaultStorage.Parent(oldPath), out _);
                }
                RememberLocked(newPath, moved with { ParentId = to.Id }, movedCopies, bumpParentEpoch: true);
                if (moved.IsFolder)
                {
                    if (!allFolderCopiesMoved)
                    {
                        DropBelowLocked(newPath, bumpEpoch: true);
                        _listed.TryRemove(newPath, out _);
                        _made.TryRemove(newPath, out _);
                    }
                    TouchDirectoryEpochLocked(newPath);
                }
            }
            else
            {
                foreach (var key in _forgotten.Keys.Where(k => AtOrUnder(k, oldPath) || AtOrUnder(k, newPath)).ToArray())
                    _forgotten.TryRemove(key, out _);
                if (sourceParentLive && allFolderCopiesMoved)
                {
                    GoneLocked(oldPath);
                }
                else
                {
                    DropLocked(oldPath, bumpSelfAndBelow: true, bumpParent: true);
                    MarkForgottenLocked(oldPath);
                    _listed.TryRemove(VaultStorage.Parent(oldPath), out _);
                }
                DropLocked(newPath, bumpSelfAndBelow: true, bumpParent: true);
                MarkForgottenLocked(newPath);
                _listed.TryRemove(VaultStorage.Parent(newPath), out _);
            }
            foreach (var key in _lastListedStamp.Keys.Where(k => AtOrUnder(k, oldPath)).ToArray())
            {
                var stamp = ++_epochCounter;
                _lastListedStamp[key] = stamp;
                if (destinationParentLive && sourceParentLive && allFolderCopiesMoved)
                    _lastListedStamp[key == oldPath ? newPath : newPath + key[oldPath.Length..]] = stamp;
            }
            PruneListedStampsLocked();
        }
        return new MutationResult(MutationOutcome.Applied, ToEntry(newPath, moved with { ParentId = to.Id }));
    }

    /// <summary>Moves what a dictionary keyed by path holds below <paramref name="oldPath"/> to the same places below <paramref name="newPath"/>.</summary>
    private static void Rekey<T>(ConcurrentDictionary<string, T> map, string oldPath, string newPath, Action<string, T>? moved = null)
    {
        foreach (var key in map.Keys.Where(key => Under(key, oldPath)).ToArray())
        {
            if (!map.TryRemove(key, out var value)) continue;
            var target = newPath + key[oldPath.Length..];
            map[target] = value;
            moved?.Invoke(target, value);
        }
    }

    // ---------------------------------------------------------------- what changed elsewhere

    /// <summary>Raised when Drive's change feed invalidates folders (null = feed restarted; invalidate all).</summary>
    internal event Action<IReadOnlyCollection<string>?>? FoldersChanged;

    public async Task<IReadOnlyCollection<string>?> ChangedFoldersAsync(CancellationToken cancellationToken)
    {
        await _changes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _pageToken ??= await ReadPageTokenAsync(cancellationToken).ConfigureAwait(false);
            // Never read before: from now on; this time every folder is looked at (null).
            if (string.IsNullOrEmpty(_pageToken)) return await StartOverAsync(cancellationToken).ConfigureAwait(false);
            IReadOnlyList<DriveChange> changes;
            string next;
            try { (changes, next) = await api.ChangesAsync(_pageToken, cancellationToken).ConfigureAwait(false); }
            catch (DriveApiException error) when (error.StatusCode is HttpStatusCode.Gone or HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                // Where the feed was read up to is too old (or not this account's): from now on, everything looked at again.
                Console.Error.WriteLine($"Drive's change feed starts over ({(int)error.StatusCode}): {CryptDrive.Windows.AppLog.Describe(error)}");
                return await StartOverAsync(cancellationToken).ConfigureAwait(false);
            }
            var folders = new HashSet<string>(StringComparer.Ordinal);
            foreach (var change in changes)
            {
                if (_movedAt.TryGetValue(change.FileId, out var moved)
                    && (change.Removed || change.Item is null || change.Item.Trashed
                        || change.Item.Name != moved.Name || (change.Item.ParentId is { } cp && cp != moved.ParentId)))
                    _movedAt.TryRemove(new KeyValuePair<string, (string ParentId, string Name, long? Version, long At)>(change.FileId, moved));
                if (!change.Removed && change.Item is { Trashed: false }) _trashedAt.TryRemove(change.FileId, out _);
                // (whatever was read of it before is of another revision now)
                _small.TryRemove(change.FileId, out _);
                if (_paths.TryGetValue(change.FileId, out var known) && known.Length > 0)
                {
                    // Where it was: gone from there, renamed, or changed. Its folder is no longer "listed" (what it
                    // holds is asked again), and the path itself is asked for by name.
                    var parent = VaultStorage.Parent(known);
                    folders.Add(parent);
                    Forget(known);
                }
                if (change.Item?.ParentId is { } parentId && _paths.TryGetValue(parentId, out var parentPath))
                {
                    folders.Add(parentPath);
                    lock (_cacheGate)
                    {
                        _listed.TryRemove(parentPath, out _);
                        TouchDirectoryEpochLocked(parentPath);
                    }
                    Forget(VaultStorage.Combine(parentPath, change.Item.Name));
                }
            }
            if (folders.Count > 0) FoldersChanged?.Invoke(folders);
            _pageToken = next;
            SavePageToken();
            return folders;
        }
        finally { _changes.Release(); }
    }

    private async Task<string?> ReadPageTokenAsync(CancellationToken cancellationToken)
    {
        if (File.Exists(PageTokenFile))
        {
            var text = (await File.ReadAllTextAsync(PageTokenFile, cancellationToken).ConfigureAwait(false)).Trim();
            if (CursorAccount is null) return text;
            // Kept with its account (two lines): another account's cursor is never sent with this one's sign-in (E-8).
            var lines = text.Split('\n', 2);
            return lines.Length == 2 && lines[0].Trim() == CursorAccount ? lines[1].Trim() : null;
        }
        // The cursor earlier versions kept for the folder alone: only for the account the vault recorded (Fable E-8).
        if (_trustRootOnlyCursor && DefaultPageTokenFile(rootId) is var rootOnly && File.Exists(rootOnly))
            return (await File.ReadAllTextAsync(rootOnly, cancellationToken).ConfigureAwait(false)).Trim();
        if (LegacyPageTokenFile is not { } legacy || !File.Exists(legacy)) return null;
        var token = (await File.ReadAllTextAsync(legacy, cancellationToken).ConfigureAwait(false)).Trim();
        try { File.Delete(legacy); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine(CryptDrive.Windows.AppLog.Describe(error)); }
        return token;
    }

    /// <summary>The feed read from now on; what was remembered is looked at again (null: every folder).</summary>
    private async Task<IReadOnlyCollection<string>?> StartOverAsync(CancellationToken cancellationToken)
    {
        _pageToken = null;
        // (the cursor kept is written over only once a new one was given and caches are cleared: a failure meanwhile keeps it, Sol P1-8)
        var next = await api.StartPageTokenAsync(cancellationToken).ConfigureAwait(false);
        lock (_cacheGate)
        {
            // Keep _paths (itemId -> known path, including rootId -> "") so subsequent change feed events
            // still map known Drive file/folder IDs to their folders while _items/_listed/_forgotten reset cleanly.
            ClearCachesLocked(clearPaths: false);
        }
        _small.Clear();
        FoldersChanged?.Invoke(null);
        _pageToken = next;
        SavePageToken();
        return null;
    }

    private void ClearCachesLocked(bool clearPaths)
    {
        _items.Clear();
        _copies.Clear();
        _rivals.Clear();
        _conflictOf.Clear();
        if (clearPaths) _paths.Clear();
        else _paths[rootId] = "";
        _listed.Clear();
        _forgotten.Clear();
        _opened.Clear();
        _made.Clear();
        _itemEpoch.Clear();
        TouchGlobalEpochLocked();
    }

    /// <summary>Drops all in-memory path/folder/forgotten caches (called on vault lock or feed restart).</summary>
    internal void ClearCaches()
    {
        lock (_cacheGate) ClearCachesLocked(clearPaths: true);
        _small.Clear();
    }

    /// <summary>Keeps where the feed was read up to; written under a temporary name and swapped in, so it is never half written.</summary>
    private void SavePageToken()
    {
        try { GoogleAuth.WriteAtomically(PageTokenFile, System.Text.Encoding.UTF8.GetBytes(CursorAccount is null ? _pageToken ?? "" : CursorAccount + "\n" + (_pageToken ?? ""))); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Console.Error.WriteLine($"Could not keep where Drive's changes were read up to: {CryptDrive.Windows.AppLog.Describe(error)}"); }
    }

    public async Task<bool> CanWriteAsync(CancellationToken cancellationToken = default)
    {
        try { return await api.CanEditFolderAsync(rootId, cancellationToken).ConfigureAwait(false); }
        catch (Exception error) when (!Cancellation.IsRequested(error, cancellationToken)) { return true; }
    }

    public void Dispose() => ClearCaches();
}
