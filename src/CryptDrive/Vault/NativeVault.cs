using System.Buffers;
using System.Collections.Concurrent;
using System.Text;
using CryptDrive.Crypto;

namespace CryptDrive.Vault;

/// <summary>
/// A Cryptomator vault (format 8) read and written by CryptDrive itself, straight from its encrypted folder (a cloud
/// app's folder on this PC, or a folder in Google Drive through its API, see <see cref="IVaultStorage"/>), without
/// Cryptomator. Paths are cleartext and '/'-separated, "" is the root.
/// Layout: each directory has an id (the root's is ""); its entries are in d/XX/YYYY… (from the id's hash). An entry
/// is "&lt;encrypted name&gt;.c9r" – a file, or a folder holding dir.c9r (the directory's id) – or, for long names,
/// "&lt;hash&gt;.c9s" holding name.c9s (the full encrypted name) and contents.c9r or dir.c9r.
/// </summary>
public sealed partial class NativeVault : IDisposable
{
    /// <summary>
    /// An item of the vault. <see cref="Version"/> is its encrypted file's version as the storage showed it (a file's;
    /// null for a directory), <see cref="ObjectId"/> the storage's object that holds it, and <see cref="Content"/> what
    /// names its encrypted bytes alone (<see cref="StorageEntry.Content"/>: a copy has its original's).
    /// </summary>
    public sealed record Entry(string Name, string Path, bool IsDirectory, long Size, DateTime ModifiedUtc, string? Version = null, string? ObjectId = null, string? Content = null);

    private readonly IVaultStorage _storage;
    private readonly CryptomatorFormat _format;
    /// <summary>Encrypted names (with ".c9r") longer than this are kept shortened in a ".c9s" folder: the vault's own setting (vault.cryptomator), 220 unless it says otherwise.</summary>
    private readonly int _shorteningThreshold = CryptomatorFormat.ShorteningThreshold;

    public NativeVault(string location, byte[] rawKey) : this(VaultStorage.Open(location), rawKey) { }

    public NativeVault(IVaultStorage storage, byte[] rawKey)
    {
        _storage = storage;
        if (ThresholdFor(storage, rawKey) is { } threshold) _shorteningThreshold = threshold;
        _format = new CryptomatorFormat(rawKey);
        try
        {
            _directories = new DirectoryTable(this);
            InitializeSearch(rawKey);
            if (_storage is DriveVaultStorage drive) drive.FoldersChanged += OnDriveFoldersChanged;
        }
        catch
        {
            _format.Dispose();
            throw;
        }
    }

    /// <summary>The vault.cryptomator of the vaults looked at in this run, by location (see <see cref="RememberConfig"/>).</summary>
    private static readonly ConcurrentDictionary<string, string> KnownConfigs = new(StringComparer.Ordinal);

    /// <summary>
    /// The vault's vault.cryptomator as it was read when the vault was looked at (NativeUnlock): the vaults opened at
    /// this location take their shortening threshold from it, once its signature is checked with their key.
    /// </summary>
    internal static void RememberConfig(string location, string jwt)
    {
        if (location.Length > 0 && jwt.Length > 0) KnownConfigs[location] = jwt;
    }

    private static int? ThresholdFor(IVaultStorage storage, byte[] rawKey)
    {
        if (rawKey.Length != 64) return null;
        var location = storage.Location;
        if (KnownConfigs.TryGetValue(location, out var jwt) && CryptomatorVaultCreator.VerifyVaultConfig(jwt, rawKey))
            return CryptomatorVaultCreator.ShorteningThresholdOf(jwt);
        if (location.Length > 0 && VaultKeys.CachedFile(location, VaultKeys.VaultConfigFile) is { } kept)
        {
            jwt = Encoding.UTF8.GetString(kept);
            if (CryptomatorVaultCreator.VerifyVaultConfig(jwt, rawKey))
            {
                RememberConfig(location, jwt);
                return CryptomatorVaultCreator.ShorteningThresholdOf(jwt);
            }
        }
        try
        {
            var bytes = storage.ReadAllBytes(VaultKeys.VaultConfigFile);
            jwt = Encoding.UTF8.GetString(bytes);
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        if (!CryptomatorVaultCreator.VerifyVaultConfig(jwt, rawKey)) return null;
        RememberConfig(location, jwt);
        return CryptomatorVaultCreator.ShorteningThresholdOf(jwt);
    }

    /// <summary>The vault's location (see <see cref="VaultStorage.Open"/>).</summary>
    public string VaultFolder => _storage.Location;

    public IVaultStorage Storage => _storage;

    private int _disposed;

    /// <summary>Whether the vault was closed (locked): its keys are wiped, and every use throws <see cref="ObjectDisposedException"/>.</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed) != 0;

    private void ThrowIfDisposed()
    {
        if (IsDisposed) throw new ObjectDisposedException(nameof(NativeVault), Loc.T("保管庫はロックされました。"));
    }

    /// <summary>
    /// A path as the vault compares paths: '/' between its parts, none at its ends, and in Unicode's composed form (NFC),
    /// the form names are encrypted in. So the same name written in two ways ("ガ", or "カ" and a combining mark) is one
    /// path everywhere: in what is looked up, in "is this inside that" and in what is searched.
    /// </summary>
    public static string Normalize(string path)
    {
        path = path.Replace('\\', '/').Trim('/');
        return path.IsNormalized(NormalizationForm.FormC) ? path : path.Normalize(NormalizationForm.FormC);
    }

    /// <summary>
    /// Whether a decrypted name can be one entry of a folder on this PC, by the same rules as Windows' own names: not
    /// empty, "." or "..", not ending in a dot or a space, not a reserved device name (CON, PRN, AUX, NUL, COM1–COM9,
    /// LPT1–LPT9, also with an extension), and without a separator, ':' (a drive, or an NTFS stream), one of *?"&lt;&gt;|,
    /// a control character, or a bidirectional control character (U+202E and its kind turn "txt.exe" into what looks
    /// like "exe.txt"). A vault made elsewhere, or crafted by someone who has its key, could hold such a name; Explorer's
    /// folder, the mirrors and Jellyfin's folder join the names to folders of this PC, so such an entry is left out (as
    /// Cryptomator leaves out what it cannot read) rather than written outside them or shown disguised.
    /// </summary>
    public static bool IsSafeName(string name)
    {
        if (name.Length is 0 or > 255 || name is "." or ".." || name[^1] is '.' or ' ') return false;
        foreach (var c in name)
            if (c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) || IsBidiControl(c)) return false;
        return !IsReservedDeviceName(name);
    }

    /// <summary>Truncates <paramref name="text"/> to at most <paramref name="maxLength"/> UTF-16 code units without splitting a surrogate pair.</summary>
    internal static string TruncateUtf16(string text, int maxLength, bool trimTrailingDotOrSpace = false)
    {
        if (maxLength <= 0 || text.Length == 0) return "";
        var len = Math.Min(text.Length, maxLength);
        if (len > 0 && len < text.Length && char.IsHighSurrogate(text[len - 1]))
            len--;
        var result = len == text.Length ? text : text[..len];
        if (trimTrailingDotOrSpace)
        {
            result = result.TrimEnd('.', ' ');
            if (result.Length > 0 && char.IsHighSurrogate(result[^1]))
                result = result[..^1];
        }
        return result;
    }

    /// <summary>The bidirectional controls that can disguise a name (embedding, override, isolate and mark characters).</summary>
    internal static bool IsBidiControl(char c) => c is >= '‪' and <= '‮' or >= '⁦' and <= '⁩' or '‎' or '‏' or '؜';

    /// <summary>CON, PRN, AUX, NUL, CONIN$, CONOUT$, COM1–COM9, LPT1–LPT9 (any case), alone or before an extension ("nul.txt").</summary>
    internal static bool IsReservedDeviceName(string name)
    {
        var stem = name.Split('.')[0].TrimEnd(' ');
        if (stem.Length is 3 or 6 or 7) return stem.ToUpperInvariant() is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$";
        return stem.Length == 4 && stem.ToUpperInvariant() is var upper && (upper.StartsWith("COM", StringComparison.Ordinal) || upper.StartsWith("LPT", StringComparison.Ordinal))
               && upper[3] is >= '1' and <= '9' or '¹' or '²' or '³';
    }

    private static (string Parent, string Name) Split(string path)
    {
        path = Normalize(path);
        var slash = path.LastIndexOf('/');
        return slash < 0 ? ("", path) : (path[..slash], path[(slash + 1)..]);
    }

    internal static bool IsInside(string path, string folder) => folder.Length > 0 && path.StartsWith(folder + "/", StringComparison.Ordinal);

    private string CipherDirectory(string directoryId) => _format.DirectoryPath(directoryId);

    /// <summary>Where an entry named <paramref name="name"/> in the directory <paramref name="parentId"/> lives (file or folder).</summary>
    private (string NodePath, string EncryptedName, bool Shortened) Node(string parentId, string name, bool raw = false)
    {
        if (_nodes.TryGetValue((parentId, name, raw), out var known)) return known;
        var encrypted = (raw ? _format.EncryptNameRaw(name, parentId) : _format.EncryptName(name, parentId)) + ".c9r";
        var shortened = encrypted.Length > _shorteningThreshold;
        var node = (CipherDirectory(parentId) + "/" + (shortened ? CryptomatorFormat.ShortenedName(encrypted) : encrypted), encrypted, shortened);
        if (_nodes.Count > 50_000) _nodes.Clear();
        return _nodes[(parentId, name, raw)] = node;
    }

    private enum LiveNodeKind { File, Directory, ShortenedFile }

    private readonly record struct LiveNode(
        (string NodePath, string EncryptedName, bool Shortened) Node,
        StorageEntry Entry,
        LiveNodeKind Kind,
        StorageEntry? Contents = null)
    {
        public bool IsDirectory => Kind == LiveNodeKind.Directory;
        public string MarkerPath => In(Node.NodePath, "dir.c9r");
        public StorageEntry Payload => Contents ?? Entry;
    }

    /// <summary>
    /// Returns the Unicode NFD (decomposed) form of <paramref name="name"/> when it differs from <paramref name="name"/>,
    /// or <c>null</c> when NFD == NFC (ASCII, pure kana/kanji without combining marks). Used only as a lookup fallback
    /// for files and folders encrypted on macOS/iOS Cryptomator clients in NFD.
    /// </summary>
    private static string? AlternateNfdName(string name)
    {
        var nfd = name.Normalize(NormalizationForm.FormD);
        return string.Equals(nfd, name, StringComparison.Ordinal) ? null : nfd;
    }

    /// <summary>
    /// Ranks physical raw names sharing the same NFC form identically to <see cref="FindLiveNodeAsync"/>:
    /// 0 = canonical NFC, 1 = pure FormD NFD, 2 = mixed/compatibility forms.
    /// </summary>
    private static int RawNameRank(string nfcName, string rawName) =>
        string.Equals(rawName, nfcName, StringComparison.Ordinal) ? 0
        : AlternateNfdName(nfcName) is { } nfd && string.Equals(rawName, nfd, StringComparison.Ordinal) ? 1
        : 2;

    private static bool RawNameBeats(string nfcName, string candidateRaw, string currentRaw)
    {
        var candidateRank = RawNameRank(nfcName, candidateRaw);
        var currentRank = RawNameRank(nfcName, currentRaw);
        return candidateRank != currentRank
            ? candidateRank < currentRank
            : StringComparer.Ordinal.Compare(candidateRaw, currentRaw) < 0;
    }

    /// <summary>
    /// Records a decrypted raw filename whose encoding is neither canonical NFC nor full FormD (such as mixed NFC+NFD
    /// or CJK compatibility ideographs) so lookups resolve it with zero extra storage probes.
    /// </summary>
    private void RememberRawName(string parentId, string nfcName, string rawName)
    {
        if (string.Equals(rawName, nfcName, StringComparison.Ordinal)) return;
        if (AlternateNfdName(nfcName) is { } nfd && string.Equals(rawName, nfd, StringComparison.Ordinal)) return;
        if (_rawNames.Count > 50_000) _rawNames.Clear();
        _rawNames[(parentId, nfcName)] = rawName;
    }

    private void ForgetRawName(string parentId, string name, string nodePath)
    {
        if (_rawNames.TryGetValue((parentId, name), out var raw) &&
            string.Equals(Node(parentId, raw, raw: true).NodePath, nodePath, StringComparison.Ordinal))
            _rawNames.TryRemove(new KeyValuePair<(string, string), string>((parentId, name), raw));
    }

    /// <summary>Forgets cached storage entries for the canonical NFC node, its NFD fallback node, and any learned raw-name node.</summary>
    private void ForgetNode(string parentId, string name)
    {
        _storage.Forget(Node(parentId, name).NodePath);
        if (AlternateNfdName(name) is { } nfd) _storage.Forget(Node(parentId, nfd, raw: true).NodePath);
        if (_rawNames.TryGetValue((parentId, name), out var raw)) _storage.Forget(Node(parentId, raw, raw: true).NodePath);
    }

    /// <summary>
    /// Checks whether an already-found <paramref name="found"/> entry at <paramref name="candidate"/> holds a live vault
    /// entry (a file, a directory with <c>dir.c9r</c>, or a shortened <c>.c9s</c> file with <c>contents.c9r</c>).
    /// </summary>
    private async Task<LiveNode?> ProbeFoundNodeAsync(
        (string NodePath, string EncryptedName, bool Shortened) candidate, StorageEntry found, CancellationToken cancellationToken)
    {
        if (!found.IsDirectory) return new LiveNode(candidate, found, LiveNodeKind.File);
        if (await _storage.FileExistsAsync(In(candidate.NodePath, "dir.c9r"), cancellationToken).ConfigureAwait(false))
            return new LiveNode(candidate, found, LiveNodeKind.Directory);
        if (candidate.Shortened && await _storage.FindAsync(ContentsPath(candidate.NodePath), cancellationToken).ConfigureAwait(false) is { IsDirectory: false } contents)
            return new LiveNode(candidate, found, LiveNodeKind.ShortenedFile, contents);
        return null;
    }

    private async Task<LiveNode?> ProbeLiveNodeAsync(
        (string NodePath, string EncryptedName, bool Shortened) candidate, CancellationToken cancellationToken) =>
        await _storage.FindAsync(candidate.NodePath, cancellationToken).ConfigureAwait(false) is { } found
            ? await ProbeFoundNodeAsync(candidate, found, cancellationToken).ConfigureAwait(false)
            : null;

    private async Task<LiveNode?> FindAlternateLiveNodeAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        if (AlternateNfdName(name) is { } nfd &&
            await ProbeLiveNodeAsync(Node(parentId, nfd, raw: true), cancellationToken).ConfigureAwait(false) is { } nfdLive)
            return nfdLive;
        if (_rawNames.TryGetValue((parentId, name), out var rawName) &&
            await ProbeLiveNodeAsync(Node(parentId, rawName, raw: true), cancellationToken).ConfigureAwait(false) is { } rawLive)
            return rawLive;
        return null;
    }

    /// <summary>
    /// Resolves the single winning live vault entry for <paramref name="name"/> in <paramref name="parentId"/> in strict
    /// priority order: canonical NFC first (1 <c>FindAsync</c> call total on normal NFC file hit), then full FormD NFD,
    /// then any learned non-NFC/non-NFD raw name from <see cref="_rawNames"/>.
    /// </summary>
    private async Task<LiveNode?> FindLiveNodeAsync(string parentId, string name, CancellationToken cancellationToken) =>
        await ProbeLiveNodeAsync(Node(parentId, name), cancellationToken).ConfigureAwait(false)
        ?? await FindAlternateLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Directory-only fast path matching <see cref="FindLiveNodeAsync"/> priority order: checks <c>dir.c9r</c> directly
    /// on the canonical NFC node (avoiding extra <c>FindAsync</c> calls on normal directory walks), and only probes for a
    /// shadowing live file when an NFD or learned raw-name fallback exists.
    /// </summary>
    private async Task<((string NodePath, string EncryptedName, bool Shortened) Node, string MarkerPath)?> FindLiveDirectoryNodeAsync(
        string parentId, string name, CancellationToken cancellationToken)
    {
        var primary = Node(parentId, name);
        var primaryMarker = In(primary.NodePath, "dir.c9r");
        if (await _storage.FileExistsAsync(primaryMarker, cancellationToken).ConfigureAwait(false))
            return (primary, primaryMarker);

        var nfd = AlternateNfdName(name);
        var hasRaw = _rawNames.TryGetValue((parentId, name), out var rawName);
        if (nfd is null && !hasRaw) return null;

        // If the canonical NFC node is a live file, it wins immediately — never fall through to an NFD/raw directory twin.
        if (await ProbeLiveNodeAsync(primary, cancellationToken).ConfigureAwait(false) is not null)
            return null;

        if (nfd is not null)
        {
            var nfdNode = Node(parentId, nfd, raw: true);
            var nfdMarker = In(nfdNode.NodePath, "dir.c9r");
            if (await _storage.FileExistsAsync(nfdMarker, cancellationToken).ConfigureAwait(false))
                return (nfdNode, nfdMarker);
            if (hasRaw && await ProbeLiveNodeAsync(nfdNode, cancellationToken).ConfigureAwait(false) is not null)
                return null;
        }

        if (hasRaw)
        {
            var rawNode = Node(parentId, rawName!, raw: true);
            var rawMarker = In(rawNode.NodePath, "dir.c9r");
            if (await _storage.FileExistsAsync(rawMarker, cancellationToken).ConfigureAwait(false))
                return (rawNode, rawMarker);
        }
        return null;
    }

    private static string In(string folder, string name) => folder + "/" + name;

    /// <summary>
    /// Runs the asynchronous form to its end on the thread pool, for the synchronous callers (Windows' Cloud Files
    /// callbacks, the mirrors, Jellyfin). CryptDrive's own windows use the asynchronous forms.
    /// </summary>
    private static T Sync<T>(Func<Task<T>> run) => Task.Run(run).GetAwaiter().GetResult();

    private static void Sync(Func<Task> run) => Task.Run(run).GetAwaiter().GetResult();

    /// <summary>Learns the vault's whole encrypted tree in a few bulk requests (<see cref="IVaultStorage.WarmTreeAsync"/>).</summary>
    public Task WarmTreeAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _storage.WarmTreeAsync(cancellationToken);
    }

    /// <summary>The entries of a directory, with cleartext names and sizes.</summary>
    public IReadOnlyList<Entry> List(string path) => Sync(() => ListAsync(path));

    /// <summary>
    /// The entries of a directory, with cleartext names and sizes. The directory is the one its name entries name now
    /// (never one remembered for the path). A listing that comes back with nothing in it, not even the directory's
    /// dirid.c9r, is not taken for "an empty folder" at once: the directory may have been deleted elsewhere since this
    /// PC looked (its folder then lists empty), so its own entry is asked for again first.
    /// </summary>
    public async Task<IReadOnlyList<Entry>> ListAsync(string path, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var id = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", path));
        var folder = CipherDirectory(id);
        var listed = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
        if (listed.Count == 0 && path.Length > 0)
        {
            await AskDirectoryAgainAsync(path, id, cancellationToken).ConfigureAwait(false);
            id = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", path));
            folder = CipherDirectory(id);
            listed = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
        }
        return (await EntriesAsync(path, id, folder, listed, cancellationToken).ConfigureAwait(false)).ConvertAll(item => item.Entry);
    }

    /// <summary>
    /// The entries of the folder at <paramref name="path"/>, with the id of the directory they are the entries of
    /// (contract A). The path is resolved once; the listing is made from that directory's id (its d/XX/YYYY… folder),
    /// never by resolving the path again, so whatever another window or PC does to the path meanwhile, the entries are
    /// that one directory's. Its marker is read again after: when the path names another directory by then, the
    /// listing is not the folder's as it is now. With <paramref name="expectedId"/> (the directory a tab showed there
    /// first) another directory, or none that can be resolved, is no listing of the tab's folder: (null, the id found)
    /// and nothing is listed or kept. Without one, a path changed twice is <see cref="DirectoryChangingException"/>.
    /// </summary>
    public async Task<(IReadOnlyList<Entry>? Entries, string? DirectoryId)> ListVerifiedAsync(string path, string? expectedId, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        for (var again = false; ; again = true)
        {
            var id = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false);
            // (held for a tab: a path that names no directory now is not the tab's folder, whatever made it so)
            if (id is null) return expectedId is null ? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", path)) : (null, null);
            if (expectedId is not null && id != expectedId) return (null, id);
            var folder = CipherDirectory(id);
            if (BeforeDirectoryListing is { } hook) await hook().ConfigureAwait(false);
            var listed = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
            // (not even its dirid.c9r: deleted elsewhere since this PC looked, perhaps; its entry is asked for again, and the check below sees it)
            if (listed.Count == 0 && path.Length > 0) await AskDirectoryAgainAsync(path, id, cancellationToken).ConfigureAwait(false);
            var entries = (await EntriesAsync(path, id, folder, listed, cancellationToken).ConfigureAwait(false)).ConvertAll(item => item.Entry);
            if (AfterDirectoryListing is { } after) await after().ConfigureAwait(false);
            var now = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false);
            if (now == id) return (entries, id);
            if (expectedId is not null) return (null, now);
            if (again) throw new DirectoryChangingException(path);
        }
    }

    /// <summary>For the tests: awaited between the resolution of a verified listing's path and its listing, and after the listing (another window acts in between).</summary>
    internal Func<Task>? BeforeDirectoryListing, AfterDirectoryListing;

    /// <summary>
    /// The most entries of one listing read side by side (as the search index reads folders): a folder of hundreds of long
    /// names (each a few small reads) sent them all at once, ran into Drive's limits, and Windows Explorer's listing (60
    /// seconds) failed with it (final audit T1-11).
    /// </summary>
    internal const int MaxEntryReads = 16;

    /// <summary>For the tests: awaited inside each entry's read, while it holds its place among <see cref="MaxEntryReads"/>.</summary>
    internal Func<Task>? DuringEntryReadForTesting;

    private readonly record struct ListedEntry(Entry Entry, string RawName, string NodePath, string? DirectoryId);

    private async Task<List<(string Name, string NodePath)>> SplitRivalDirectoriesAsync(
        string parentPath, string parentId, string name, string node, CancellationToken cancellationToken)
    {
        var marker = In(node, "dir.c9r");
        return _storage.Rivals(marker) is { Count: > 0 } rivals
            ? await NameRivalDirectoriesAsync(parentPath, parentId, name, node, rivals, cancellationToken).ConfigureAwait(false)
            : [];
    }

    private async Task<List<ListedEntry>> EntriesAsync(
        string path,
        string id,
        string folder,
        IReadOnlyList<StorageEntry> listed,
        CancellationToken cancellationToken,
        bool deduplicateNfc = true,
        bool readDirectoryIds = false)
    {
        if (listed.Count == 0) return [];
        // Long names (.c9s) each need their own small reads: asked for side by side, at most MaxEntryReads at once.
        using var places = new SemaphoreSlim(MaxEntryReads, MaxEntryReads);
        async Task<ListedEntry?> Read(StorageEntry item)
        {
            await places.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (DuringEntryReadForTesting is { } during) await during().ConfigureAwait(false);
                return await EntryOfAsync(path, id, folder, item, readDirectoryIds, cancellationToken).ConfigureAwait(false);
            }
            finally { places.Release(); }
        }
        var read = (await Task.WhenAll(listed.Where(item => item.ConflictOf is null).Select(Read)).ConfigureAwait(false))
            .OfType<ListedEntry>().ToList();
        List<ListedEntry> entries;
        if (deduplicateNfc && read.Any(item => !string.Equals(item.RawName, item.Entry.Name, StringComparison.Ordinal)))
        {
            // Rank coexisting twins identically to FindLiveNodeAsync (NFC > pure FormD NFD > mixed/compat by Ordinal)
            // and remember only the deterministic winning raw name.
            var winners = new Dictionary<string, ListedEntry>(read.Count, StringComparer.Ordinal);
            foreach (var item in read)
            {
                if (!winners.TryGetValue(item.Entry.Name, out var existing) ||
                    RawNameBeats(item.Entry.Name, item.RawName, existing.RawName))
                    winners[item.Entry.Name] = item;
            }
            entries = new List<ListedEntry>(winners.Count);
            foreach (var winner in winners.Values)
            {
                RememberRawName(id, winner.Entry.Name, winner.RawName);
                entries.Add(winner);
            }
        }
        else
        {
            entries = read;
        }
        var count = entries.Count;
        var takenForRivals = entries.Select(entry => entry.Entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < count; i++)
        {
            var current = entries[i];
            if (current.Entry.IsDirectory)
            {
                foreach (var (fresh, rivalNode) in await SplitRivalDirectoriesAsync(path, id, current.Entry.Name, current.NodePath, cancellationToken).ConfigureAwait(false))
                {
                    takenForRivals.Add(fresh);
                    var rivalDirId = readDirectoryIds ? await ReadDirectoryIdAsync(In(rivalNode, "dir.c9r"), cancellationToken).ConfigureAwait(false) : null;
                    entries.Add(new ListedEntry(new Entry(fresh, VaultStorage.Combine(path, fresh), true, 0, current.Entry.ModifiedUtc), fresh, rivalNode, rivalDirId));
                }
            }
            else if (current.NodePath.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase))
            {
                var contentRivals = _storage.Rivals(In(current.NodePath, "contents.c9r"));
                if (contentRivals.Count > 0)
                    entries.AddRange(await NameShortenedRivalFilesAsync(path, id, current.Entry.Name, current.NodePath, contentRivals, takenForRivals, cancellationToken).ConfigureAwait(false));
            }
        }
        if (listed.Any(item => item.ConflictOf is not null))
            entries.AddRange(await NameRivalFilesAsync(path, id, folder, listed.Where(item => item.ConflictOf is not null).ToList(), entries, cancellationToken).ConfigureAwait(false));
        return entries;
    }

    /// <summary>Surfaces rival <c>contents.c9r</c> copies inside a shortened <c>.c9s</c> folder under unique vault filenames.</summary>
    private async Task<List<ListedEntry>> NameShortenedRivalFilesAsync(
        string path, string id, string baseName, string nodePath, IReadOnlyList<StorageEntry> rivals, HashSet<string> taken, CancellationToken cancellationToken)
    {
        var named = new List<ListedEntry>();
        foreach (var rival in rivals)
        {
            if (rival.IsDirectory) continue;
            string? made = null;
            try
            {
                var fresh = RivalName(baseName, taken.Contains);
                var target = Node(id, fresh);
                if (target.Shortened)
                {
                    made = target.NodePath;
                    await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
                    await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
                }
                var targetContents = ContentsPath(target.NodePath);
                await _storage.MoveAsync(In(nodePath, rival.Name), targetContents, cancellationToken).ConfigureAwait(false);
                var moved = await _storage.FindAsync(targetContents, cancellationToken).ConfigureAwait(false) ?? rival;
                taken.Add(fresh);
                named.Add(new ListedEntry(
                    new Entry(fresh, VaultStorage.Combine(path, fresh), false, CryptomatorFormat.ListedSize(moved.Size), moved.ModifiedUtc, moved.Version, moved.ObjectId, moved.Content),
                    fresh,
                    target.NodePath,
                    null));
                IndexChanged(VaultStorage.Combine(path, fresh));
                Console.Error.WriteLine("Two files of one name were found in the vault: the second was given a name of its own.");
            }
            catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or FormatException or ArgumentException) { }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException)
            {
                if (made is not null) await RemoveUnfinishedAsync(made).ConfigureAwait(false);
                Console.Error.WriteLine($"A second file of one name could not be given a name of its own yet: {error.GetType().Name}");
            }
        }
        return named;
    }

    /// <summary>
    /// Files that have the encrypted name of another file in the folder (two PCs saved the same new name at the same
    /// moment; Google Drive keeps both, and the storage shows the second under a name of its making): each gets a name
    /// of its own in the vault ("name (2).ext"), by renaming its encrypted file to that name's encryption. Both files
    /// stay, with their contents; nothing is thrown away or hidden. A failure is only logged (the next listing tries again).
    /// </summary>
    private async Task<List<ListedEntry>> NameRivalFilesAsync(string path, string id, string folder, List<StorageEntry> rivals, List<ListedEntry> entries, CancellationToken cancellationToken)
    {
        var named = new List<ListedEntry>();
        var taken = entries.Select(entry => entry.Entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rival in rivals)
        {
            if (rival.IsDirectory || !rival.ConflictOf!.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) || rival.ConflictOf.Length <= 4) continue;
            string? made = null;
            try
            {
                var rawName = _format.DecryptName(rival.ConflictOf[..^4], id);
                if (!IsSafeName(rawName)) continue;
                var name = Normalize(rawName);
                if (!IsSafeName(name)) continue;
                var fresh = RivalName(name, taken.Contains);
                var target = Node(id, fresh);
                if (target.Shortened)
                {
                    made = target.NodePath;
                    await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
                    await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
                }
                var targetContents = ContentsPath(target.NodePath);
                await _storage.MoveAsync(In(folder, rival.Name), targetContents, cancellationToken).ConfigureAwait(false);
                var moved = await _storage.FindAsync(targetContents, cancellationToken).ConfigureAwait(false) ?? rival;
                taken.Add(fresh);
                named.Add(new ListedEntry(
                    new Entry(fresh, VaultStorage.Combine(path, fresh), false, CryptomatorFormat.ListedSize(moved.Size), moved.ModifiedUtc, moved.Version, moved.ObjectId, moved.Content),
                    fresh,
                    target.NodePath,
                    null));
                IndexChanged(VaultStorage.Combine(path, fresh));
                Console.Error.WriteLine("Two files of one name were found in the vault: the second was given a name of its own.");
            }
            catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or FormatException or ArgumentException) { }
            catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException)
            {
                if (made is not null) await RemoveUnfinishedAsync(made).ConfigureAwait(false);
                Console.Error.WriteLine($"A second file of one name could not be given a name of its own yet: {error.GetType().Name}");
            }
        }
        return named;
    }

    /// <summary>
    /// Whether an error reading an entry means "this is not an entry of the vault" (a leftover, a damaged name: skipped,
    /// as Cryptomator skips it) rather than "it could not be read just now" (no connection, Google answered with an
    /// error). The second is never skipped: a listing that silently leaves out what it could not read is taken for the
    /// whole folder, and copies, saves and the Windows Explorer folder then drop what is missing from it.
    /// </summary>
    private static bool IsNotAnEntry(Exception error) =>
        error is System.Security.Cryptography.CryptographicException or FormatException or ArgumentException or FileNotFoundException or DirectoryNotFoundException;

    private async Task<ListedEntry?> EntryOfAsync(string path, string id, string folder, StorageEntry item, bool readDirectoryId, CancellationToken cancellationToken)
    {
        try
        {
            if (item.Name.Equals("dirid.c9r", StringComparison.OrdinalIgnoreCase)) return null;
            var node = In(folder, item.Name);
            string encrypted;
            bool isDirectory;
            string? directoryId = null;
            long size;
            var modified = item.ModifiedUtc;
            var version = item.IsDirectory ? null : item.Version;
            var (objectId, content) = item.IsDirectory ? (null, null) : (item.ObjectId, item.Content);
            if (item.Name.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase) && item.IsDirectory)
            {
                // (a .c9s folder without its name.c9s is the rest of a write that was cut short: no entry)
                if (!await _storage.FileExistsAsync(In(node, "name.c9s"), cancellationToken).ConfigureAwait(false)) return null;
                encrypted = Encoding.UTF8.GetString(await _storage.ReadSmallAsync(In(node, "name.c9s"), cancellationToken).ConfigureAwait(false)).Trim();
                // The folder is named after the hash of the full name it holds: one that is not (a damaged or swapped
                // name.c9s) is left out, as Cryptomator does.
                if (!encrypted.EndsWith(".c9r", StringComparison.Ordinal) || encrypted.Length <= 4 ||
                    !string.Equals(CryptomatorFormat.ShortenedName(encrypted), item.Name, StringComparison.Ordinal)) return null;
                var contents = await _storage.FindAsync(In(node, "contents.c9r"), cancellationToken).ConfigureAwait(false);
                // Neither a file's contents nor a directory's id: a long name whose writing was cut short. Not a folder.
                isDirectory = contents is null;
                if (isDirectory)
                {
                    var marker = In(node, "dir.c9r");
                    if (!await _storage.FileExistsAsync(marker, cancellationToken).ConfigureAwait(false)) return null;
                    if (readDirectoryId) directoryId = await ReadDirectoryIdAsync(marker, cancellationToken).ConfigureAwait(false);
                }
                size = contents is null ? 0 : CryptomatorFormat.ListedSize(contents.Size);
                if (contents is not null) (modified, version, objectId, content) = (contents.ModifiedUtc, contents.Version, contents.ObjectId, contents.Content);
            }
            else if (item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase))
            {
                encrypted = item.Name;
                isDirectory = item.IsDirectory;
                // A folder without dir.c9r (a symlink or an interrupted folder creation) is skipped like Cryptomator does,
                // both locally and remotely (consistent with FindAsync and DirectoryIdAsync, P1-10c).
                if (isDirectory)
                {
                    var marker = In(node, "dir.c9r");
                    if (!await _storage.FileExistsAsync(marker, cancellationToken).ConfigureAwait(false)) return null;
                    if (readDirectoryId) directoryId = await ReadDirectoryIdAsync(marker, cancellationToken).ConfigureAwait(false);
                }
                size = isDirectory ? 0 : CryptomatorFormat.ListedSize(item.Size);
            }
            else return null;
            if (encrypted.Length <= 4) return null;
            var rawName = _format.DecryptName(encrypted[..^4], id);
            if (!IsSafeName(rawName)) return null;
            var wasNonNfc = !rawName.IsNormalized(NormalizationForm.FormC);
            var name = wasNonNfc ? rawName.Normalize(NormalizationForm.FormC) : rawName;
            if (wasNonNfc && !IsSafeName(name)) return null;
            var entry = isDirectory ? new Entry(name, path.Length == 0 ? name : path + "/" + name, true, size, modified)
                : new Entry(name, path.Length == 0 ? name : path + "/" + name, false, size, modified, version, objectId, content);
            return new ListedEntry(entry, rawName, node, directoryId);
        }
        // Leftovers that are not ours (conflict copies, other tools' files, a damaged name.c9s) are skipped like
        // Cryptomator does: one such entry never fails the listing of the whole folder. What could not be read for
        // want of a connection is no leftover: it fails the listing (IsNotAnEntry).
        catch (Exception error) when (IsNotAnEntry(error)) { return null; }
    }

    public Entry? Find(string path) => Sync(() => FindAsync(path));

    public async Task<Entry?> FindAsync(string path, CancellationToken cancellationToken = default)
    {
        path = Normalize(path);
        if (path.Length == 0) return new Entry("", "", true, 0, (await _storage.FindAsync(CipherDirectory(""), cancellationToken).ConfigureAwait(false))?.ModifiedUtc ?? DateTime.MinValue);
        var (parent, name) = Split(path);
        var parentId = await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false);
        if (parentId is null) return null;
        var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
        if (live is null) return null;
        if (live.Value.IsDirectory) return new Entry(name, path, true, 0, live.Value.Entry.ModifiedUtc);
        var contents = live.Value.Payload;
        return new Entry(name, path, false, CryptomatorFormat.ListedSize(contents.Size), contents.ModifiedUtc, contents.Version, contents.ObjectId, contents.Content);
    }

    public bool Exists(string path) => Find(path) is not null;

    /// <summary>The entry as the storage has it now (in Google Drive: asked again, not remembered).</summary>
    public async Task<Entry?> FindNowAsync(string path, CancellationToken cancellationToken = default)
    {
        var (parent, name) = Split(path);
        if (name.Length > 0 && await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false) is { } parentId)
            ForgetNode(parentId, name);
        return await FindAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The encrypted file (a path in the vault's folder) holding a file's contents, or null.</summary>
    public string? CiphertextFile(string path)
    {
        var (parent, name) = Split(path);
        if (name.Length == 0 || DirectoryId(parent) is not { } parentId) return null;
        var nfcNode = Node(parentId, name).NodePath;
        if (_storage.FileExists(In(nfcNode, "dir.c9r"))) return null;
        var contents = ContentsPath(nfcNode);
        if (_storage.FileExists(contents)) return contents;
        if (AlternateNfdName(name) is { } nfd)
        {
            var nfdNode = Node(parentId, nfd, raw: true).NodePath;
            if (_storage.FileExists(In(nfdNode, "dir.c9r"))) return null;
            var nfdContents = ContentsPath(nfdNode);
            if (_storage.FileExists(nfdContents)) return nfdContents;
        }
        if (_rawNames.TryGetValue((parentId, name), out var raw))
        {
            var rawNode = Node(parentId, raw, raw: true).NodePath;
            if (_storage.FileExists(In(rawNode, "dir.c9r"))) return null;
            var rawContents = ContentsPath(rawNode);
            if (_storage.FileExists(rawContents)) return rawContents;
        }
        return null;
    }

    /// <summary>True when this vault is backed by <see cref="HttpDemoVaultStorage"/> and the file's ciphertext payload is cached locally.</summary>
    internal bool IsPayloadCachedLocally(string virtualPath) =>
        _storage is HttpDemoVaultStorage httpDemo && CiphertextFile(virtualPath) is { } cipher && httpDemo.IsCachedLocally(cipher);

    /// <summary>The encrypted folder (d/XX/YYYY…, a path in the vault's folder) holding a directory's entries, or null.</summary>
    public string? CiphertextDirectory(string path) =>
        DirectoryId(path) is { } id && _storage.DirectoryExists(CipherDirectory(id)) ? CipherDirectory(id) : null;

    private static string ContentsPath(string node) => node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase) ? In(node, "contents.c9r") : node;

    private async Task<string> FileContentsAsync(string path, CancellationToken cancellationToken)
    {
        var (parent, name) = Split(path);
        var parentId = await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
        var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
        if (live is { IsDirectory: false }) return ContentsPath(live.Value.Node.NodePath);
        throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
    }

    /// <summary>
    /// Reads a whole file into <paramref name="destination"/> (mirrors, Jellyfin's subtitles, saving to this PC): the
    /// same path as reads in ranges, 1 MiB at a time, so the next bytes are fetched ahead while these are written (see
    /// NativeVault.Reads.cs). The file is opened once (<see cref="OpenFileAsync"/>): every byte written is of the one
    /// revision that was there when the read began, or the read fails. <paramref name="progress"/> is told of the
    /// cleartext bytes written so far.
    /// </summary>
    /// <param name="expectedVersion">
    /// The version the caller chose the file in (<see cref="Entry.Version"/>, as listed): another one there now fails the
    /// read with <see cref="StorageFileChangedException"/> before a byte is written to <paramref name="destination"/> (contract C).
    /// </param>
    public async Task ReadAsync(string path, Stream destination, CancellationToken cancellationToken = default, Action<long>? progress = null, string? expectedVersion = null)
    {
        const int Piece = 1 << 20;
        await using var file = await OpenFileAsync(path, expectedVersion, cancellationToken).ConfigureAwait(false);
        var buffer = ArrayPool<byte>.Shared.Rent(Piece);
        try
        {
            long offset = 0;
            int read;
            while ((read = await ReadAsync(file, offset, buffer.AsMemory(0, Piece), cancellationToken).ConfigureAwait(false)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                offset += read;
                progress?.Invoke(offset);
            }
            if (offset != file.Length) throw new System.Security.Cryptography.CryptographicException("The encrypted file ended before its size.");
        }
        finally
        {
            // (decrypted bytes of the vault: not left in a buffer other code is handed next)
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(buffer.AsSpan(0, Piece));
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }

    /// <summary>
    /// Writes (or replaces) a file from the rest of <paramref name="source"/>, which must know its length (or be given
    /// it: <paramref name="length"/>, for a stream that cannot seek). It is encrypted as it is written, straight into
    /// the vault (in the cloud, as it is uploaded); a failed write leaves the old file. <paramref name="modifiedUtc"/>
    /// becomes the encrypted file's time.
    /// </summary>
    public async Task WriteAsync(string path, Stream source, CancellationToken cancellationToken = default, DateTime? modifiedUtc = null, long? length = null)
    {
        // (the search index reads the folder again once the file is there, or the write failed: never before)
        IndexChanged(path);
        try { await WriteCoreAsync(path, source, ChangeBinding.None, confirm: false, cancellationToken, modifiedUtc, length).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// As <see cref="WriteAsync"/>, bound to <paramref name="binding"/> (contract A: written into the directory whose id
    /// it names, or not at all: another directory at the path now is <see cref="DirectoryReplacedException"/>), and says
    /// which object of the storage holds the file now and in which version (contract E: what a receipt is bound to).
    /// </summary>
    public async Task<Entry?> WriteConfirmedAsync(string path, Stream source, ChangeBinding binding, CancellationToken cancellationToken = default, DateTime? modifiedUtc = null, long? length = null, bool createOnly = false)
    {
        IndexChanged(path);
        try { return await WriteCoreAsync(path, source, binding, confirm: true, cancellationToken, modifiedUtc, length, createOnly).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// Updates the last-modified timestamp (UTC) of an existing file without re-uploading its contents (contract B).
    /// Returns the updated entry, or null when the underlying storage does not support metadata-only timestamp updates.
    /// </summary>
    public async Task<Entry?> SetModifiedTimeAsync(string path, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default, string? expectedObjectId = null)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var (_, name) = Split(path);
        var contents = await FileContentsAsync(path, cancellationToken).ConfigureAwait(false);
        var found = await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false)
                    ?? throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
        if (found.IsDirectory) throw new IOException(Loc.F("「{0}」はフォルダーです。", name));
        if (!string.IsNullOrEmpty(expectedObjectId) && found.ObjectId is not null && !string.Equals(found.ObjectId, expectedObjectId, StringComparison.Ordinal))
            throw new StorageConflictException(path, "another item");
        var target = new StorageTarget(contents, !string.IsNullOrEmpty(expectedObjectId) ? expectedObjectId : found.ObjectId, found.ParentId, VaultStorage.Name(contents), expectedVersion);
        var result = await _storage.MutateAsync(target, new StorageMutation.SetModifiedTime(modifiedUtc.ToUniversalTime()), cancellationToken).ConfigureAwait(false);
        if (result.Outcome == MutationOutcome.Unsupported) return null;
        var applied = result.Required(path);
        var updated = applied.Entry ?? await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false);
        if (updated is null) return null;
        IndexChanged(path);
        return new Entry(name, path, false, CryptomatorFormat.ListedSize(updated.Size), updated.ModifiedUtc, updated.Version, updated.ObjectId, updated.Content);
    }

    private async Task<Entry?> WriteCoreAsync(string path, Stream source, ChangeBinding binding, bool confirm, CancellationToken cancellationToken, DateTime? modifiedUtc, long? length, bool createOnly = false)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var (parent, name) = Split(path);
        VaultFileNames.Validate(name);
        var parentId = await DirectoryForChangeAsync(parent, cancellationToken).ConfigureAwait(false);
        // (the folder the user saw is no longer the one at the path: nothing is written, contract A)
        binding.RequireParent(parent, parentId);
        var (node, encrypted, shortened) = Node(parentId, name);
        if (shortened || binding.ExpectedVersion is not null || binding.ExpectedObjectId is not null)
            ForgetNode(parentId, name);
        if (await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false) is { } existing)
        {
            if (existing.IsDirectory) throw new IOException(Loc.F("同じ名前のフォルダー「{0}」があります。", name));
            if (createOnly) throw new StorageConflictException(path, "already exists");
            (node, encrypted, shortened) = existing.Node;
        }
        if (shortened && await _storage.FileExistsAsync(In(node, "dir.c9r"), cancellationToken).ConfigureAwait(false))
            throw new IOException(Loc.F("同じ名前のフォルダー「{0}」があります。", name));
        var contents = ContentsPath(node);
        // Whatever was kept of the file's old contents (its key, bytes fetched ahead) is of another revision from here on.
        ForgetVersions(contents);
        try
        {
            if (shortened && !await _storage.FileExistsAsync(In(node, "name.c9s"), cancellationToken).ConfigureAwait(false))
                await _storage.WriteAllBytesAsync(In(node, "name.c9s"), Encoding.UTF8.GetBytes(encrypted), cancellationToken).ConfigureAwait(false);
            var plainLength = length ?? (source.CanSeek ? source.Length - source.Position : -1L);
            var cipherLength = plainLength < 0 ? -1L : CryptomatorFormat.CiphertextSize(plainLength);
            if (!confirm)
            {
                await _storage.WriteAsync(contents, cipherLength, modifiedUtc, output => _format.EncryptAsync(source, output, cancellationToken), cancellationToken).ConfigureAwait(false);
                return null;
            }
            if (createOnly || binding.ExpectedVersion is not null || binding.ExpectedObjectId is not null)
            {
                var target = new StorageTarget(contents, binding.ExpectedObjectId, null, VaultStorage.Name(contents), binding.ExpectedVersion);
                var mutated = await _storage.MutateAsync(target, new StorageMutation.Write(cipherLength, modifiedUtc, output => _format.EncryptAsync(source, output, cancellationToken)), cancellationToken).ConfigureAwait(false);
                if (mutated.Outcome != MutationOutcome.Unsupported)
                {
                    var applied = mutated.Required(path);
                    var created = applied.ContentUnconfirmed ? null : applied.Entry;
                    return created is null ? null : new Entry(name, path, false, CryptomatorFormat.ListedSize(created.Size), created.ModifiedUtc, created.Version, created.ObjectId, created.Content);
                }
                if (!createOnly) throw new NotSupportedException();
                if (await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) is not null)
                    throw new StorageConflictException(path, "already exists");
            }
            var stored = await _storage.WriteConfirmedAsync(contents, cipherLength, modifiedUtc, output => _format.EncryptAsync(source, output, cancellationToken), cancellationToken).ConfigureAwait(false);
            return stored is null ? null : new Entry(name, path, false, CryptomatorFormat.ListedSize(stored.Size), stored.ModifiedUtc, stored.Version, stored.ObjectId, stored.Content);
        }
        catch (Exception error)
        {
            // The directory was deleted elsewhere meanwhile (what was written landed in the cloud's trash): its own
            // entry is asked for again, so the next write finds it gone instead of writing into nowhere once more.
            if (error is StorageItemGoneException) await AskAgainQuietlyAsync(parent, parentId).ConfigureAwait(false);
            // (a long name's folder made above, left without contents, is the rest of this write: taken away again)
            if (shortened) await RemoveUnfinishedAsync(node).ConfigureAwait(false);
            throw;
        }
        finally { ForgetVersions(contents); }
    }

    private async Task AskAgainQuietlyAsync(string directory, string id)
    {
        try { await AskDirectoryAgainAsync(directory, id, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) when (error is IOException or HttpRequestException or OperationCanceledException or ObjectDisposedException) { _directories.Forget(directory); }
    }

    /// <summary>
    /// Takes away a long name's folder (.c9s) that holds neither a file's contents nor a directory's id: what a write,
    /// a move or a copy that was cut short left behind. As the storage has it now; a folder that holds either is left
    /// alone. A failure is only logged (such a folder is no entry of the vault: listings leave it out).
    /// </summary>
    private async Task RemoveUnfinishedAsync(string node)
    {
        try
        {
            if (await _storage.DeleteEmptyDirectoryAsync(node, "name.c9s").ConfigureAwait(false))
                return;
            if (_storage is DriveVaultStorage or LocalVaultStorage) return;
            if (await _storage.FindAsync(node, CancellationToken.None).ConfigureAwait(false) is not { IsDirectory: true })
                return;
            var remaining = await _storage.ListAsync(node, CancellationToken.None).ConfigureAwait(false);
            if (remaining.Any(entry => entry.IsDirectory || !string.Equals(entry.Name, "name.c9s", StringComparison.Ordinal)))
                return;
            await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
        {
            Console.Error.WriteLine($"Could not remove what an unfinished write left in the vault: {error.GetType().Name}");
        }
    }

    /// <summary>Creates a directory with a new id; like Cryptomator, its id is also kept encrypted in dirid.c9r inside it.</summary>
    public void CreateDirectory(string path) => Sync(() => CreateDirectoryAsync(path));

    /// <summary>Creates a directory with a new id; like Cryptomator, its id is also kept encrypted in dirid.c9r inside it.</summary>
    public async Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        try { await CreateDirectoryCoreAsync(path, ChangeBinding.None, cancellationToken).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// The directory at <paramref name="path"/>, inside the directory <paramref name="binding"/> names (contract A, round 4):
    /// its parent is the directory the caller made or saw there, or nothing is made (another directory at the parent's
    /// path now is <see cref="DirectoryReplacedException"/>). Found by the parent's own name entry for it (read from the
    /// parent's folder by the parent's id, never by the path again), or made there; the id of that directory is returned,
    /// for what goes into it next to be bound to it in turn. A file of the name is in the way (<see cref="IOException"/>).
    /// Without a parent in the binding, the parent is the one the path names now (it must exist).
    /// </summary>
    public async Task<string> EnsureDirectoryInAsync(string path, ChangeBinding binding, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        if (path.Length == 0)
        {
            binding.RequireParent("", "");
            return "";
        }
        try
        {
            return await CreateDirectoryCoreAsync(path, binding, cancellationToken, reuseExisting: true).ConfigureAwait(false);
        }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// The id of the directory named <paramref name="name"/> in the directory <paramref name="parentId"/>, read from that
    /// directory's own entry for it as the storage has it now; null when there is none. A file of the name throws.
    /// </summary>
    private async Task<string?> ChildDirectoryIdAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        ForgetNode(parentId, name);
        var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
        if (live is null) return null;
        if (live.Value.IsDirectory)
        {
            var id = await ReadDirectoryIdAsync(live.Value.MarkerPath, cancellationToken).ConfigureAwait(false);
            if (id.Length > 0) return id;
            throw new IOException(Loc.F("「{0}」はすでにあります。", name));
        }
        throw new IOException(Loc.F("「{0}」はファイルです。", name));
    }

    /// <summary>Makes the directory (see <see cref="CreateDirectoryAsync"/>), inside the directory <paramref name="binding"/> names when it names one; its new id.</summary>
    private static void CheckDirectoryDepth(string path)
    {
        if (DepthOf(path) > MaxDepth) throw new PathTooLongException();
    }

    private async Task<string> CreateDirectoryCoreAsync(string path, ChangeBinding binding, CancellationToken cancellationToken,
        bool reuseExisting = false)
    {
        ThrowIfDisposed();
        CheckDirectoryDepth(Normalize(path));
        var (parent, name) = Split(path);
        VaultFileNames.Validate(name);
        var parentId = await DirectoryForChangeAsync(parent, cancellationToken).ConfigureAwait(false);
        // (the directory the caller made or saw at the parent's path: another one there now gets nothing, contract A)
        binding.RequireParent(parent, parentId);
        var primary = Node(parentId, name);
        var (node, encrypted, shortened) = primary;
        // As it is now (asked again, not remembered): another PC may have made the name since this PC last looked. An
        // empty entry folder (a directory whose making was cut short, by another writer or a dropped connection) is
        // taken over; anything else of that name (including a Cryptomator symlink.c9r folder) is in the way.
        ForgetNode(parentId, name);
        var primaryRaw = await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false);
        LiveNode? existing = primaryRaw is null ? null : await ProbeFoundNodeAsync(primary, primaryRaw, cancellationToken).ConfigureAwait(false);
        if (existing is null)
        {
            if (primaryRaw is not null &&
                !(primaryRaw.IsDirectory && (await _storage.ListAsync(node, cancellationToken).ConfigureAwait(false))
                    .All(item => !item.IsDirectory && string.Equals(item.Name, "name.c9s", StringComparison.Ordinal))))
                throw new IOException(Loc.F("「{0}」はすでにあります。", name));
            existing = await FindAlternateLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
        }
        if (existing is { } found)
        {
            if (reuseExisting)
            {
                if (!found.IsDirectory) throw new IOException(Loc.F("「{0}」はファイルです。", name));
                var existingId = await ReadDirectoryIdAsync(found.MarkerPath, cancellationToken).ConfigureAwait(false);
                if (existingId.Length > 0) return existingId;
            }
            throw new IOException(Loc.F("「{0}」はすでにあります。", name));
        }
        var id = Guid.NewGuid().ToString();
        var folder = CipherDirectory(id);
        // (encrypted before anything is written: a vault locked meanwhile leaves nothing behind)
        byte[] backup;
        using (var sealedId = new MemoryStream())
        {
            await _format.EncryptAsync(new MemoryStream(Encoding.UTF8.GetBytes(id)), sealedId, cancellationToken).ConfigureAwait(false);
            backup = sealedId.ToArray();
        }
        await _storage.CreateDirectoryAsync(folder, cancellationToken).ConfigureAwait(false);
        await _storage.WriteAllBytesAsync(In(folder, "dirid.c9r"), backup, cancellationToken).ConfigureAwait(false);
        ThrowIfDisposed();
        await _storage.CreateDirectoryAsync(node, cancellationToken).ConfigureAwait(false);
        if (shortened && !await _storage.FileExistsAsync(In(node, "name.c9s"), cancellationToken).ConfigureAwait(false))
            await _storage.WriteAllBytesAsync(In(node, "name.c9s"), Encoding.UTF8.GetBytes(encrypted), cancellationToken).ConfigureAwait(false);
        // Create dir.c9r only when absent (P-01): a delayed creator must never PATCH over an active dir.c9r made elsewhere.
        var marker = In(node, "dir.c9r");
        var idBytes = Encoding.UTF8.GetBytes(id);
        var target = new StorageTarget(marker, ObjectId: null, ParentId: null, ExpectedName: "dir.c9r", Version: null);
        var result = await _storage.MutateAsync(target, new StorageMutation.Write(idBytes.Length, null, s => s.WriteAsync(idBytes, cancellationToken).AsTask()), cancellationToken).ConfigureAwait(false);
        if (result.Outcome == MutationOutcome.Unsupported)
        {
            await _storage.WriteAllBytesAsync(marker, idBytes, cancellationToken).ConfigureAwait(false);
        }
        else if (result.Outcome == MutationOutcome.Conflict)
        {
            try { await _storage.DeleteAsync(folder, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException) { }
            if (!reuseExisting) throw new IOException(Loc.F("「{0}」はすでにあります。", name));
            _storage.Forget(marker);
            if (await ChildDirectoryIdAsync(parentId, name, cancellationToken).ConfigureAwait(false) is { } winner) return winner;
            throw new IOException(Loc.F("「{0}」はすでにあります。", name));
        }
        else result.Required(marker);
        return id;
    }

    /// <summary>Whether the underlying storage allows writes (returns false only when read-only is confirmed).</summary>
    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        return _storage.CanWriteAsync(cancellationToken);
    }

    /// <summary>Deletes a file, or a directory with everything in it.</summary>
    public void Delete(string path) => Sync(() => DeleteAsync(path));

    /// <summary>Deletes a file, or a directory with everything in it (in a cloud: to its trash).</summary>
    public async Task DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        IndexChanged(path);
        try { await DeleteCoreAsync(path, requireDirectory: false, cancellationToken).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// Deletes a directory with everything in it ONLY when the live resolved node at <paramref name="path"/> is still
    /// a directory. Returns <see langword="false"/> without deleting when a regular file now occupies <paramref name="path"/>.
    /// </summary>
    internal async Task<bool> DeleteDirectoryAsync(string path, CancellationToken cancellationToken = default)
    {
        IndexChanged(path);
        try { return await DeleteCoreAsync(path, requireDirectory: true, cancellationToken).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// Deletes the file at <paramref name="path"/> only while its encrypted file is the version
    /// <paramref name="expectedVersion"/> (what the user chose, as listed: contract B): the storage compares it with the
    /// object it changes, and anything else there now is a conflict (<see cref="StorageConflictException"/>), nothing
    /// deleted. Without a version (a folder, a caller that chose none) as <see cref="DeleteAsync(string, CancellationToken)"/>.
    /// </summary>
    public async Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken) =>
        await DeleteAsync(path, expectedVersion, expectedObjectId: null, cancellationToken).ConfigureAwait(false);

    public async Task DeleteAsync(string path, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken)
    {
        if (expectedVersion is null) { await DeleteAsync(path, cancellationToken).ConfigureAwait(false); return; }
        await DeleteVersionedAsync(path, expectedVersion, expectedObjectId, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteVersionedAsync(string path, string expectedVersion, string? expectedObjectId, CancellationToken cancellationToken)
    {
        IndexChanged(path);
        try
        {
            ThrowIfDisposed();
            path = Normalize(path);
            var (parent, name) = Split(path);
            var resolved = await _directories.ChainWithLinksAsync(parent, cancellationToken).ConfigureAwait(false)
                ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", parent));
            var parentId = resolved.Chain[^1];
            var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
            if (await IsAmbiguousShortenedNodeAsync(live.Node.NodePath, cancellationToken).ConfigureAwait(false))
                throw new StorageConflictException(path, "ambiguous node");
            if (live.IsDirectory) throw new IOException(Loc.F("「{0}」はフォルダーです。", name));
            await DeleteVersionedNodeAsync(live.Node.NodePath, parentId, name, path, live.Payload, expectedVersion, expectedObjectId, resolved.Links, cancellationToken).ConfigureAwait(false);
        }
        finally { IndexChanged(path); }
    }

    private async Task DeleteVersionedNodeAsync(
        string node,
        string parentId,
        string name,
        string logicalPath,
        StorageEntry found,
        string expectedVersion,
        string? expectedObjectId,
        IReadOnlyList<AncestorLink>? ancestors,
        CancellationToken cancellationToken)
    {
        if (!await AreAncestorsIntactAsync(ancestors, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(logicalPath, "ancestor moved");
        var shortened = node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase);
        if (shortened)
        {
            var marker = In(node, "dir.c9r");
            _storage.Forget(node);
            _storage.Forget(marker);
            if (await _storage.FindAsync(marker, cancellationToken).ConfigureAwait(false) is not null)
                throw new StorageConflictException(logicalPath, "ambiguous node");
        }
        var contents = ContentsPath(node);
        ForgetVersions(contents);
        var result = await _storage.MutateAsync(
            new StorageTarget(contents, expectedObjectId ?? found.ObjectId, found.ParentId, VaultStorage.Name(contents), expectedVersion),
            new StorageMutation.Delete(),
            cancellationToken).ConfigureAwait(false);
        if (result.Outcome == MutationOutcome.Conflict && result.Detail == "gone")
        {
            _storage.Forget(contents);
            if (await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) is null)
                throw new FileNotFoundException(Loc.T("保管庫にありません。"), logicalPath);
        }
        result.Required(logicalPath);
        ForgetRawName(parentId, name, node);
        // (a long name's folder, left without its contents: no entry any more, taken away)
        if (shortened) await RemoveUnfinishedAsync(node).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes an unversioned shortened (<c>.c9s</c>) file without ever calling recursive/container-level
    /// <see cref="IVaultStorage.DeleteAsync"/> on the <c>.c9s</c> folder itself: refuses ambiguous nodes carrying
    /// <c>dir.c9r</c>, deletes only the validated <c>contents.c9r</c> file (version-bound when available; deferred on
    /// production storage if version metadata is missing), and then removes the container solely via
    /// <see cref="RemoveUnfinishedAsync"/> (<c>DeleteEmptyDirectoryAsync(node, "name.c9s")</c>).
    /// </summary>
    private async Task DeleteUnversionedShortenedFileAsync(
        string node,
        string parentId,
        string name,
        string logicalPath,
        IReadOnlyList<AncestorLink>? ancestors,
        CancellationToken cancellationToken)
    {
        if (!await AreAncestorsIntactAsync(ancestors, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(logicalPath, "ancestor moved");
        var contents = ContentsPath(node);
        var marker = In(node, "dir.c9r");
        _storage.Forget(node);
        _storage.Forget(marker);
        ForgetVersions(contents);
        cancellationToken.ThrowIfCancellationRequested();
        if (await _storage.FindAsync(marker, cancellationToken).ConfigureAwait(false) is not null)
            throw new StorageConflictException(logicalPath, "ambiguous node");
        var found = await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), logicalPath);
        if (found.IsDirectory)
            throw new IOException(Loc.F("「{0}」はフォルダーです。", name));
        if (found.Version is { } version)
        {
            if (_storage is DriveVaultStorage or LocalVaultStorage)
            {
                await DeleteVersionedNodeAsync(node, parentId, name, logicalPath, found, version, expectedObjectId: found.ObjectId, ancestors, cancellationToken).ConfigureAwait(false);
                return;
            }
            var mutated = await _storage.MutateAsync(
                new StorageTarget(contents, found.ObjectId, found.ParentId, VaultStorage.Name(contents), version),
                new StorageMutation.Delete(),
                cancellationToken).ConfigureAwait(false);
            if (mutated.Outcome != MutationOutcome.Unsupported)
            {
                if (mutated.Outcome == MutationOutcome.Conflict && mutated.Detail == "gone")
                {
                    _storage.Forget(contents);
                    if (await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) is null)
                        throw new FileNotFoundException(Loc.T("保管庫にありません。"), logicalPath);
                }
                mutated.Required(logicalPath);
                ForgetRawName(parentId, name, node);
                await RemoveUnfinishedAsync(node).ConfigureAwait(false);
                return;
            }
        }
        else if (_storage is DriveVaultStorage or LocalVaultStorage)
        {
            throw new StorageConflictException(logicalPath, "unversioned shortened file");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await _storage.DeleteAsync(contents, CancellationToken.None).ConfigureAwait(false);
        ForgetRawName(parentId, name, node);
        await RemoveUnfinishedAsync(node).ConfigureAwait(false);
    }

    /// <summary>
    /// A single physical directory link along an ancestor chain from the vault root down to a target's parent:
    /// its exact encrypted directory marker folder (<see cref="NodePath"/>) and the expected UUID in its <c>dir.c9r</c>.
    /// Verified live without caching before every deletion (A8 / R3-64, 65, 87, 88) so items moved out of a folder
    /// being deleted or paused are never trashed at their new location, while keeping NFC/NFD twins distinct.
    /// </summary>
    internal sealed record AncestorLink(string NodePath, string ExpectedDirectoryId);

    private async Task<bool> AreAncestorsIntactAsync(IReadOnlyList<AncestorLink>? ancestors, CancellationToken cancellationToken)
    {
        if (ancestors is null || ancestors.Count == 0) return true;
        foreach (var ancestor in ancestors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var marker = In(ancestor.NodePath, "dir.c9r");
            _storage.Forget(ancestor.NodePath);
            _storage.Forget(marker);
            if (await _storage.FindAsync(ancestor.NodePath, cancellationToken).ConfigureAwait(false) is not { IsDirectory: true })
                return false;
            if (await _storage.FindAsync(marker, cancellationToken).ConfigureAwait(false) is not { IsDirectory: false })
                return false;
            if (ancestor.NodePath.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase))
            {
                var contents = In(ancestor.NodePath, "contents.c9r");
                _storage.Forget(contents);
                if (await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) is not null)
                    return false;
            }
            string liveId;
            try
            {
                liveId = await ReadDirectoryIdAsync(marker, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException or StorageItemGoneException)
            {
                return false;
            }
            if (!string.Equals(liveId, ancestor.ExpectedDirectoryId, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    internal sealed record PhysicalDeleteFile(
        string Path,
        string Name,
        string ParentId,
        string? NodePath,
        string? Version,
        long Size,
        DateTime ModifiedUtc,
        string? ObjectId = null,
        IReadOnlyList<AncestorLink>? Ancestors = null);

    internal sealed record PhysicalDeleteDirectory(
        string Path,
        string ParentId,
        string? NodePath,
        string? ExpectedDirectoryId,
        bool UnlinkPointerOnly,
        IReadOnlyList<AncestorLink>? Ancestors = null);

    internal sealed record FolderDeletePlan(
        List<PhysicalDeleteFile> Files,
        List<PhysicalDeleteDirectory> SubfoldersPostOrder,
        PhysicalDeleteDirectory? Root);

    /// <summary>
    /// Collects the upfront physical delete plan for <paramref name="rootPath"/> by walking live physical entries
    /// (without NFC deduplication) so coexisting NFC/NFD twins and nested shadowed NFD directories are planned with
    /// exact node paths, versions, object IDs, directory IDs, and physical ancestor chains while empty/cyclic pointers
    /// are marked unlink-only (Sol P1-02, A8).
    /// </summary>
    internal async Task<FolderDeletePlan> CollectFolderDeletePlanAsync(string rootPath, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        rootPath = Normalize(rootPath);
        var (parent, name) = Split(rootPath);
        if (name.Length == 0 || DepthOf(rootPath) > MaxDepth) return new FolderDeletePlan([], [], null);
        var resolvedParent = await _directories.ChainWithLinksAsync(parent, cancellationToken).ConfigureAwait(false);
        if (resolvedParent is null) return new FolderDeletePlan([], [], null);
        var parentChain = resolvedParent.Value.Chain;
        var parentLinks = resolvedParent.Value.Links;
        var parentId = parentChain[^1];
        ForgetNode(parentId, name);
        var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
        if (live is not { IsDirectory: true }) return new FolderDeletePlan([], [], null);
        if (await IsAmbiguousShortenedNodeAsync(live.Value.Node.NodePath, cancellationToken).ConfigureAwait(false))
            return new FolderDeletePlan([], [], null);
        await SplitRivalDirectoriesAsync(parent, parentId, name, live.Value.Node.NodePath, cancellationToken).ConfigureAwait(false);
        var rawId = await ReadDirectoryIdAsync(live.Value.MarkerPath, cancellationToken).ConfigureAwait(false);
        var visitedDirIds = new HashSet<string>(parentChain, StringComparer.Ordinal);
        var rootUnlinkOnly = rawId.Length == 0 || !visitedDirIds.Add(rawId);
        var rootDir = new PhysicalDeleteDirectory(rootPath, parentId, live.Value.Node.NodePath, rawId, rootUnlinkOnly, parentLinks);
        if (rootUnlinkOnly) return new FolderDeletePlan([], [], rootDir);

        var files = new List<PhysicalDeleteFile>();
        var subfolders = new List<PhysicalDeleteDirectory>();
        var rootAncestors = new List<AncestorLink>(parentLinks.Count + 1);
        rootAncestors.AddRange(parentLinks);
        rootAncestors.Add(new AncestorLink(live.Value.Node.NodePath, rawId));

        async Task WalkAsync(string logicalDir, string dirId, int depth, IReadOnlyList<AncestorLink> currentAncestors)
        {
            if (depth >= MaxDepth) return;
            var folder = CipherDirectory(dirId);
            var listed = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
            var entries = await EntriesAsync(logicalDir, dirId, folder, listed, cancellationToken, deduplicateNfc: false, readDirectoryIds: true).ConfigureAwait(false);
            foreach (var item in entries)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (item.Entry.IsDirectory)
                {
                    var childId = item.DirectoryId ?? "";
                    var ambiguous = await IsAmbiguousShortenedNodeAsync(item.NodePath, cancellationToken).ConfigureAwait(false);
                    var childUnlinkOnly = ambiguous || childId.Length == 0 || !visitedDirIds.Add(childId);
                    if (!childUnlinkOnly)
                    {
                        var childAncestors = new List<AncestorLink>(currentAncestors.Count + 1);
                        childAncestors.AddRange(currentAncestors);
                        childAncestors.Add(new AncestorLink(item.NodePath, childId));
                        await WalkAsync(item.Entry.Path, childId, depth + 1, childAncestors).ConfigureAwait(false);
                    }
                    subfolders.Add(new PhysicalDeleteDirectory(item.Entry.Path, dirId, item.NodePath, childId, childUnlinkOnly, currentAncestors));
                }
                else
                {
                    files.Add(new PhysicalDeleteFile(item.Entry.Path, item.Entry.Name, dirId, item.NodePath, item.Entry.Version, item.Entry.Size, item.Entry.ModifiedUtc, item.Entry.ObjectId, currentAncestors));
                }
            }
        }

        await WalkAsync(rootPath, rawId, 0, rootAncestors).ConfigureAwait(false);
        return new FolderDeletePlan(files, subfolders, rootDir);
    }

    /// <summary>Deletes a single planned physical file, live-verifying its full physical ancestor chain, version, and object ID on its exact storage node.</summary>
    internal async Task DeletePhysicalFileAsync(PhysicalDeleteFile file, CancellationToken cancellationToken = default)
    {
        IndexChanged(file.Path);
        try
        {
            ThrowIfDisposed();
            var node = file.NodePath ?? throw new InvalidOperationException("Physical node path is required.");
            var contents = ContentsPath(node);
            if (file.Version is null)
            {
                if (node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase))
                {
                    await DeleteUnversionedShortenedFileAsync(node, file.ParentId, file.Name, file.Path, file.Ancestors, cancellationToken).ConfigureAwait(false);
                    return;
                }
                if (!await AreAncestorsIntactAsync(file.Ancestors, cancellationToken).ConfigureAwait(false))
                    throw new StorageConflictException(file.Path, "ancestor moved");
                ForgetVersions(contents);
                cancellationToken.ThrowIfCancellationRequested();
                if (!await _storage.FileExistsAsync(contents, cancellationToken).ConfigureAwait(false))
                    throw new FileNotFoundException(Loc.T("保管庫にありません。"), file.Path);
                await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
                ForgetRawName(file.ParentId, file.Name, node);
                return;
            }
            var found = await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false)
                ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), file.Path);
            if (found.IsDirectory) throw new IOException(Loc.F("「{0}」はフォルダーです。", file.Name));
            await DeleteVersionedNodeAsync(node, file.ParentId, file.Name, file.Path, found, file.Version, expectedObjectId: file.ObjectId, file.Ancestors, cancellationToken).ConfigureAwait(false);
        }
        finally { IndexChanged(file.Path); }
    }

    /// <summary>
    /// Removes a planned physical directory node only when its full physical ancestor chain is intact, its live
    /// <c>dir.c9r</c> matches its planned <see cref="PhysicalDeleteDirectory.ExpectedDirectoryId"/>, and its cipher
    /// directory is empty (or unlinks the pointer node alone when <see cref="PhysicalDeleteDirectory.UnlinkPointerOnly"/>
    /// is set). Never deletes children.
    /// </summary>
    internal async Task<bool> DeletePhysicalEmptyDirectoryAsync(PhysicalDeleteDirectory directory, CancellationToken cancellationToken = default)
    {
        IndexChanged(directory.Path);
        try
        {
            ThrowIfDisposed();
            var node = directory.NodePath ?? throw new InvalidOperationException("Physical node path is required.");
            if (!await AreAncestorsIntactAsync(directory.Ancestors, cancellationToken).ConfigureAwait(false))
                return false;
            var marker = In(node, "dir.c9r");
            _storage.Forget(node);
            _storage.Forget(marker);
            if (!await _storage.FileExistsAsync(marker, cancellationToken).ConfigureAwait(false)) return false;
            if (await IsAmbiguousShortenedNodeAsync(node, cancellationToken).ConfigureAwait(false)) return false;
            var (parentPath, name) = Split(directory.Path);
            await SplitRivalDirectoriesAsync(parentPath, directory.ParentId, name, node, cancellationToken).ConfigureAwait(false);
            var rawId = await ReadDirectoryIdAsync(marker, cancellationToken).ConfigureAwait(false);
            if (directory.ExpectedDirectoryId is not null && rawId != directory.ExpectedDirectoryId) return false;
            if (!await AreAncestorsIntactAsync(directory.Ancestors, cancellationToken).ConfigureAwait(false))
                return false;
            return await DeleteEmptyDirectoryNodeCoreAsync(
                directory.Path, directory.ParentId, name, node, rawId,
                directory.UnlinkPointerOnly || rawId.Length == 0, cancellationToken).ConfigureAwait(false);
        }
        finally { IndexChanged(directory.Path); }
    }

    /// <summary>
    /// Removes the directory at <paramref name="path"/> ONLY when its full physical ancestor chain is intact, its live
    /// directory ID matches <paramref name="expectedDirectoryId"/> (when given), and its cipher directory contains no
    /// children besides <c>dirid.c9r</c>. Empty or cyclic <c>dir.c9r</c> pointers unlink ONLY the pointer node (O(depth),
    /// 0 extra requests). Never deletes children recursively (Sol P1-02, A8).
    /// </summary>
    public async Task<bool> DeleteEmptyDirectoryAsync(string path, string? expectedDirectoryId = null, CancellationToken cancellationToken = default)
    {
        IndexChanged(path);
        try
        {
            ThrowIfDisposed();
            path = Normalize(path);
            var (parent, name) = Split(path);
            if (name.Length == 0 || DepthOf(path) > MaxDepth) return false;
            var resolvedParent = await _directories.ChainWithLinksAsync(parent, cancellationToken).ConfigureAwait(false);
            if (resolvedParent is null) return false;
            var parentChain = resolvedParent.Value.Chain;
            var parentLinks = resolvedParent.Value.Links;
            var parentId = parentChain[^1];
            ForgetNode(parentId, name);
            var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false);
            if (live is not { IsDirectory: true }) return false;
            if (await IsAmbiguousShortenedNodeAsync(live.Value.Node.NodePath, cancellationToken).ConfigureAwait(false)) return false;
            await SplitRivalDirectoriesAsync(parent, parentId, name, live.Value.Node.NodePath, cancellationToken).ConfigureAwait(false);
            var rawId = await ReadDirectoryIdAsync(live.Value.MarkerPath, cancellationToken).ConfigureAwait(false);
            if (expectedDirectoryId is not null && rawId != expectedDirectoryId) return false;
            if (!await AreAncestorsIntactAsync(parentLinks, cancellationToken).ConfigureAwait(false))
                return false;
            return await DeleteEmptyDirectoryNodeCoreAsync(
                path, parentId, name, live.Value.Node.NodePath, rawId,
                unlinkPointerOnly: rawId.Length == 0 || parentChain.Contains(rawId), cancellationToken).ConfigureAwait(false);
        }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// Unlinks a directory marker node (<c>.c9r</c> or <c>.c9s</c>) only when its refreshed storage state still
    /// points to <paramref name="expectedRawId"/> with no late-arriving rival directories: deletes the exact validated
    /// <c>dir.c9r</c> object/version via <see cref="IVaultStorage.MutateAsync"/> first, then removes the empty marker
    /// folder (<c>allowedFile: null</c> for <c>.c9r</c>, <c>"name.c9s"</c> for <c>.c9s</c>), so neither a late Drive
    /// rival folder nor a swapped local directory or file can ever be deleted.
    /// </summary>
    private async Task<bool> DeleteDirectoryMarkerNodeAsync(string node, string expectedRawId)
    {
        var isShortened = node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase);
        var marker = In(node, "dir.c9r");
        _storage.Forget(node);
        _storage.Forget(marker);
        if (await _storage.FindAsync(node, CancellationToken.None).ConfigureAwait(false) is not { IsDirectory: true })
            return false;
        if (await _storage.FindAsync(marker, CancellationToken.None).ConfigureAwait(false) is not { IsDirectory: false } markerFound)
            return false;
        if (_storage.Rivals(marker).Count > 0)
            return false;
        if (!string.Equals(await ReadDirectoryIdAsync(marker, CancellationToken.None).ConfigureAwait(false), expectedRawId, StringComparison.Ordinal))
            return false;
        if (isShortened && await _storage.FindAsync(In(node, "contents.c9r"), CancellationToken.None).ConfigureAwait(false) is not null)
            return false;

        var mutated = await _storage.MutateAsync(
            new StorageTarget(marker, markerFound.ObjectId, markerFound.ParentId, "dir.c9r", markerFound.Version),
            new StorageMutation.Delete(),
            CancellationToken.None).ConfigureAwait(false);
        if (mutated.Outcome == MutationOutcome.Unsupported)
            await _storage.DeleteAsync(marker, CancellationToken.None).ConfigureAwait(false);
        else if (mutated.Outcome != MutationOutcome.Applied)
            return false;

        var allowedFile = isShortened ? "name.c9s" : null;
        if (await _storage.DeleteEmptyDirectoryAsync(node, allowedFile, CancellationToken.None).ConfigureAwait(false))
            return true;
        if (_storage is DriveVaultStorage or LocalVaultStorage) return false;
        if (await _storage.FindAsync(node, CancellationToken.None).ConfigureAwait(false) is not { IsDirectory: true })
            return false;
        var remaining = await _storage.ListAsync(node, CancellationToken.None).ConfigureAwait(false);
        if (remaining.Any(entry => entry.IsDirectory || allowedFile is null || !string.Equals(entry.Name, allowedFile, StringComparison.Ordinal)))
            return false;
        await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
        return true;
    }

    /// <summary>
    /// Returns <c>true</c> when a shortened (<c>.c9s</c>) container holds both <c>dir.c9r</c> and <c>contents.c9r</c>.
    /// Ambiguous <c>.c9s</c> nodes must be refused before entering any directory deletion branch so the referenced
    /// cipher folder and its children are never touched.
    /// </summary>
    private async Task<bool> IsAmbiguousShortenedNodeAsync(string node, CancellationToken cancellationToken)
    {
        if (!node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase)) return false;
        var marker = In(node, "dir.c9r");
        var contents = In(node, "contents.c9r");
        _storage.Forget(node);
        _storage.Forget(marker);
        _storage.Forget(contents);
        return await _storage.FindAsync(marker, cancellationToken).ConfigureAwait(false) is not null
            && await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) is not null;
    }

    private async Task<bool> DeleteEmptyDirectoryNodeCoreAsync(
        string logicalPath,
        string parentId,
        string name,
        string node,
        string rawId,
        bool unlinkPointerOnly,
        CancellationToken cancellationToken)
    {
        if (await IsAmbiguousShortenedNodeAsync(node, cancellationToken).ConfigureAwait(false))
            return false;
        if (unlinkPointerOnly || rawId.Length == 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var removed = await DeleteDirectoryMarkerNodeAsync(node, rawId).ConfigureAwait(false);
            ForgetRawName(parentId, name, node);
            _directories.Forget(logicalPath);
            return removed;
        }

        var folder = CipherDirectory(rawId);
        _storage.Forget(folder);
        if (!await _storage.DirectoryExistsAsync(folder, CancellationToken.None).ConfigureAwait(false))
        {
            // Cipher directory already gone from an earlier interrupted delete: clean up the dangling marker.
            cancellationToken.ThrowIfCancellationRequested();
            var removed = await DeleteDirectoryMarkerNodeAsync(node, rawId).ConfigureAwait(false);
            ForgetRawName(parentId, name, node);
            _directories.Forget(logicalPath);
            return removed;
        }
        var entries = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
        if (entries.Any(entry => entry.IsDirectory || !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal))) return false;
        cancellationToken.ThrowIfCancellationRequested();
        if (!await _storage.DeleteEmptyDirectoryAsync(folder, "dirid.c9r", CancellationToken.None).ConfigureAwait(false)) return false;
        var markerRemoved = await DeleteDirectoryMarkerNodeAsync(node, rawId).ConfigureAwait(false);
        ForgetRawName(parentId, name, node);
        _directories.Forget(logicalPath);
        return markerRemoved;
    }

    private async Task<bool> DeleteCoreAsync(string path, bool requireDirectory, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var (parent, name) = Split(path);
        if (name.Length == 0) throw new IOException(Loc.T("保管庫にありません。"));
        var resolvedParent = await _directories.ChainWithLinksAsync(parent, cancellationToken).ConfigureAwait(false)
            ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", parent));
        var parentChain = resolvedParent.Chain;
        var parentLinks = resolvedParent.Links;
        var parentId = parentChain[^1];
        var live = await FindLiveNodeAsync(parentId, name, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
        if (requireDirectory && !live.IsDirectory) return false;
        var node = live.Node.NodePath;
        ForgetVersions(ContentsPath(node));
        if (await IsAmbiguousShortenedNodeAsync(node, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(path, "ambiguous node");
        // Determine directory vs file strictly from this single resolved entry's own dir.c9r, never a separate path lookup.
        if (live.IsDirectory)
        {
            await SplitRivalDirectoriesAsync(parent, parentId, name, node, cancellationToken).ConfigureAwait(false);
            var rawId = await ReadDirectoryIdAsync(live.MarkerPath, cancellationToken).ConfigureAwait(false);
            var visitedDirIds = new HashSet<string>(parentChain, StringComparer.Ordinal);
            await DeleteDirectoryNodeRecursiveAsync(path, parentId, name, node, rawId, 0, visitedDirIds, parentLinks, cancellationToken).ConfigureAwait(false);
        }
        else if (node.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase))
        {
            await DeleteUnversionedShortenedFileAsync(node, parentId, name, path, parentLinks, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await DeleteUnversionedRegularFileAsync(node, parentId, name, path, live.Payload, parentLinks, cancellationToken).ConfigureAwait(false);
        }
        return true;
    }

    private async Task DeleteUnversionedRegularFileAsync(
        string node,
        string parentId,
        string name,
        string logicalPath,
        StorageEntry? found,
        IReadOnlyList<AncestorLink>? ancestors,
        CancellationToken cancellationToken)
    {
        if (!await AreAncestorsIntactAsync(ancestors, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(logicalPath, "ancestor moved");
        ForgetVersions(node);
        cancellationToken.ThrowIfCancellationRequested();
        var live = found ?? await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), logicalPath);
        if (live.IsDirectory) throw new IOException(Loc.F("「{0}」はフォルダーです。", name));
        if (live.Version is { } version)
        {
            var mutated = await _storage.MutateAsync(
                new StorageTarget(node, live.ObjectId, live.ParentId, VaultStorage.Name(node), version),
                new StorageMutation.Delete(),
                cancellationToken).ConfigureAwait(false);
            if (mutated.Outcome != MutationOutcome.Unsupported)
            {
                if (mutated.Outcome == MutationOutcome.Conflict && mutated.Detail == "gone")
                {
                    _storage.Forget(node);
                    if (await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false) is null)
                        throw new FileNotFoundException(Loc.T("保管庫にありません。"), logicalPath);
                }
                mutated.Required(logicalPath);
                ForgetRawName(parentId, name, node);
                return;
            }
        }
        else if (_storage is DriveVaultStorage or LocalVaultStorage)
        {
            throw new StorageConflictException(logicalPath, "unversioned file");
        }
        cancellationToken.ThrowIfCancellationRequested();
        await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
        ForgetRawName(parentId, name, node);
    }

    private async Task DeleteDirectoryNodeRecursiveAsync(
        string logicalPath,
        string parentId,
        string name,
        string node,
        string rawId,
        int depth,
        HashSet<string> visitedDirIds,
        IReadOnlyList<AncestorLink> parentAncestors,
        CancellationToken cancellationToken)
    {
        if (await IsAmbiguousShortenedNodeAsync(node, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(logicalPath, "ambiguous node");
        if (rawId.Length == 0 || !visitedDirIds.Add(rawId))
        {
            await SplitRivalDirectoriesAsync(VaultStorage.Parent(logicalPath), parentId, name, node, cancellationToken).ConfigureAwait(false);
            if (!await AreAncestorsIntactAsync(parentAncestors, cancellationToken).ConfigureAwait(false))
                throw new StorageConflictException(logicalPath, "ancestor moved");
            cancellationToken.ThrowIfCancellationRequested();
            var unlinked = await DeleteDirectoryMarkerNodeAsync(node, rawId).ConfigureAwait(false);
            ForgetRawName(parentId, name, node);
            _directories.Forget(logicalPath);
            if (!unlinked && await _storage.FindAsync(node, CancellationToken.None).ConfigureAwait(false) is not null)
                throw new StorageConflictException(logicalPath, "changed");
            return;
        }
        if (depth >= MaxDepth) throw new IOException(Loc.F("保管庫にフォルダー「{0}」がありません。", logicalPath));

        var childAncestors = new List<AncestorLink>(parentAncestors.Count + 1);
        childAncestors.AddRange(parentAncestors);
        childAncestors.Add(new AncestorLink(node, rawId));

        var folder = CipherDirectory(rawId);
        var listed = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
        var children = await EntriesAsync(logicalPath, rawId, folder, listed, cancellationToken, deduplicateNfc: false, readDirectoryIds: true).ConfigureAwait(false);
        foreach (var child in children)
        {
            cancellationToken.ThrowIfCancellationRequested();
            IndexChanged(child.Entry.Path);
            try
            {
                if (child.Entry.IsDirectory)
                {
                    await DeleteDirectoryNodeRecursiveAsync(child.Entry.Path, rawId, child.Entry.Name, child.NodePath, child.DirectoryId ?? "", depth + 1, visitedDirIds, childAncestors, cancellationToken).ConfigureAwait(false);
                }
                else if (child.NodePath.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase))
                {
                    await DeleteUnversionedShortenedFileAsync(child.NodePath, rawId, child.Entry.Name, child.Entry.Path, childAncestors, cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    if (!await AreAncestorsIntactAsync(childAncestors, cancellationToken).ConfigureAwait(false))
                        throw new StorageConflictException(child.Entry.Path, "ancestor moved");
                    ForgetVersions(ContentsPath(child.NodePath));
                    cancellationToken.ThrowIfCancellationRequested();
                    await _storage.DeleteAsync(child.NodePath, CancellationToken.None).ConfigureAwait(false);
                    ForgetRawName(rawId, child.Entry.Name, child.NodePath);
                }
            }
            finally { IndexChanged(child.Entry.Path); }
        }

        if (!await AreAncestorsIntactAsync(childAncestors, cancellationToken).ConfigureAwait(false))
            throw new StorageConflictException(logicalPath, "ancestor moved");
        cancellationToken.ThrowIfCancellationRequested();
        _storage.Forget(folder);
        if (await _storage.DirectoryExistsAsync(folder, CancellationToken.None).ConfigureAwait(false))
        {
            var remaining = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
            if (remaining.Any(entry => entry.IsDirectory || !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal)))
            {
                _directories.Forget(logicalPath);
                throw new StorageConflictException(logicalPath, "not empty");
            }
            if (!await _storage.DeleteEmptyDirectoryAsync(folder, "dirid.c9r", CancellationToken.None).ConfigureAwait(false))
            {
                if (_storage is DriveVaultStorage or LocalVaultStorage ||
                    (await _storage.ListAsync(folder, CancellationToken.None).ConfigureAwait(false)).Any(entry => entry.IsDirectory || !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal)))
                {
                    _directories.Forget(logicalPath);
                    throw new StorageConflictException(logicalPath, "not empty");
                }
                await _storage.DeleteAsync(folder, CancellationToken.None).ConfigureAwait(false);
            }
        }
        var removed = await DeleteDirectoryMarkerNodeAsync(node, rawId).ConfigureAwait(false);
        ForgetRawName(parentId, name, node);
        _directories.Forget(logicalPath);
        if (!removed && await _storage.FindAsync(node, CancellationToken.None).ConfigureAwait(false) is not null)
            throw new StorageConflictException(logicalPath, "changed");
    }

    /// <summary>Renames or moves a file or directory. Only its name entry changes; contents and sub-directories stay where they are.</summary>
    public void Move(string oldPath, string newPath) => Sync(() => MoveAsync(oldPath, newPath));

    /// <summary>
    /// Renames or moves a file or directory inside the vault. Only its name entry changes, on the cloud's side: no file
    /// contents are read or sent (a folder of any size moves at once).
    /// </summary>
    public Task MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => MoveAsync(oldPath, newPath, ChangeBinding.None, cancellationToken);

    /// <summary>
    /// As <see cref="MoveAsync(string, string, CancellationToken)"/>, bound to <paramref name="binding"/>: into the
    /// directory it names only (contract A), the file only while it is the version it names (contract B: another one is
    /// <see cref="StorageConflictException"/>, nothing moved), and as a step of the replacing it names (contract F).
    /// </summary>
    public async Task MoveAsync(string oldPath, string newPath, ChangeBinding binding, CancellationToken cancellationToken = default) =>
        _ = await MoveReturningEntryAsync(oldPath, newPath, binding, returnEntry: false, cancellationToken).ConfigureAwait(false);

    private async Task<StorageEntry?> MoveReturningEntryAsync(string oldPath, string newPath, ChangeBinding binding, bool returnEntry, CancellationToken cancellationToken, bool canonicalDestinationOnly = false)
    {
        IndexChanged(oldPath);
        IndexChanged(newPath);
        try { return await MoveCoreAsync(oldPath, newPath, binding, returnEntry, cancellationToken, canonicalDestinationOnly).ConfigureAwait(false); }
        finally
        {
            // (both places: a resolution under way through either registers nothing it read before the move, contract A)
            _directories.Forget(Normalize(oldPath));
            _directories.Forget(Normalize(newPath));
            IndexChanged(oldPath);
            IndexChanged(newPath);
        }
    }

    private async Task CheckMovedDepthAsync(string source, int depth, CancellationToken cancellationToken)
    {
        if (depth > MaxDepth) throw new PathTooLongException();
        foreach (var child in await ListAsync(source, cancellationToken).ConfigureAwait(false))
            if (child.IsDirectory) await CheckMovedDepthAsync(child.Path, depth + 1, cancellationToken).ConfigureAwait(false);
    }

    private async Task<StorageEntry?> MoveCoreAsync(string oldPath, string newPath, ChangeBinding binding, bool returnEntry, CancellationToken cancellationToken, bool canonicalDestinationOnly = false)
    {
        ThrowIfDisposed();
        oldPath = Normalize(oldPath);
        newPath = Normalize(newPath);
        var (oldParent, oldName) = Split(oldPath);
        var (newParent, newName) = Split(newPath);
        VaultFileNames.Validate(newName);
        if (oldPath.Length == 0 || IsInside(newPath, oldPath))
            throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へ移動できません。", oldName));
        var oldParentId = await DirectoryIdAsync(oldParent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", oldParent));
        var newChain = await _directories.ChainAsync(newParent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", newParent));
        var newParentId = await DirectoryForChangeAsync(newParent, cancellationToken).ConfigureAwait(false);
        binding.RequireParent(newParent, newParentId);
        var target = Node(newParentId, newName);
        var destinationOccupied = canonicalDestinationOnly
            ? await ProbeLiveNodeAsync(target, cancellationToken).ConfigureAwait(false) is not null
            : await FindLiveNodeAsync(newParentId, newName, cancellationToken).ConfigureAwait(false) is not null;
        if (destinationOccupied) throw new IOException(Loc.F("「{0}」はすでにあります。", newName));
        var live = await FindLiveNodeAsync(oldParentId, oldName, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath);
        var source = live.Node;
        var found = live.Entry;
        // A file kept under its full name is a plain .c9r file; long names and directories are folders.
        var isDirectory = live.IsDirectory;
        if (isDirectory && binding.FilesOnly) throw new StorageConflictException(oldPath, "directory");
        // Into itself by what the directories are, whatever the paths look like: the target's parents must not include it.
        if (isDirectory)
        {
            var movedId = await ReadDirectoryIdAsync(live.MarkerPath, cancellationToken).ConfigureAwait(false);
            if (binding.ExpectedObjectId is { Length: > 0 } expectedDirId && !string.Equals(movedId, expectedDirId, StringComparison.Ordinal))
                throw new StorageConflictException(oldPath, "directory replaced");
            if (movedId.Length > 0 && newChain.Contains(movedId))
                throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へ移動できません。", oldName));
        }
        if (isDirectory && DepthOf(newPath) > DepthOf(oldPath))
            await CheckMovedDepthAsync(oldPath, DepthOf(newPath), cancellationToken).ConfigureAwait(false);
        ForgetVersions(ContentsPath(source.NodePath));
        ForgetVersions(ContentsPath(target.NodePath));
        if (!source.Shortened && !target.Shortened)
        {
            if (!isDirectory
                && binding.ExpectedObjectId is { Length: > 0 } expectedObjId
                && !string.Equals(found.ObjectId, expectedObjId, StringComparison.Ordinal))
                throw new StorageConflictException(oldPath, "another item");
            // One name entry, renamed or moved in one step (bound to the version chosen and to its replacing, when given).
            var moved = await MoveStoredAsync(source.NodePath, target.NodePath, isDirectory ? binding with { ExpectedVersion = null, ExpectedObjectId = null } : binding, found, oldPath, returnEntry, cancellationToken).ConfigureAwait(false);
            ForgetRawName(oldParentId, oldName, source.NodePath);
            return moved;
        }
        // A long name is on one side (a .c9s folder holding name.c9s and the entry's one file). The new entry is made
        // complete before the old one loses anything: first its folder and name, then the one file that makes it an
        // entry (the file's contents, or a directory's dir.c9r) goes over in one step, and only then the old folder
        // goes. Cut short at any point, the vault lists the old entry or the new one, whole; what is left over holds
        // neither contents nor an id, and no listing shows it.
        var payload = isDirectory ? In(source.NodePath, "dir.c9r") : ContentsPath(source.NodePath);
        if (!isDirectory && !await _storage.FileExistsAsync(payload, cancellationToken).ConfigureAwait(false)) throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath);
        var targetPayload = isDirectory ? In(target.NodePath, "dir.c9r") : ContentsPath(target.NodePath);
        var targetIsFolder = target.Shortened || isDirectory;
        StorageEntry? movedEntry;
        try
        {
            var moving = (binding.Bound || (!isDirectory && binding.ExpectedObjectId is { Length: > 0 }))
                ? await _storage.FindAsync(payload, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath)
                : found;
            if (!isDirectory
                && binding.ExpectedObjectId is { Length: > 0 } expectedShortenedObjId
                && !string.Equals(moving.ObjectId, expectedShortenedObjId, StringComparison.Ordinal))
                throw new StorageConflictException(oldPath, "another item");
            if (targetIsFolder) await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
            if (target.Shortened) await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
            movedEntry = await MoveStoredAsync(payload, targetPayload, isDirectory ? binding with { ExpectedVersion = null, ExpectedObjectId = null } : binding, moving, oldPath, returnEntry, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (targetIsFolder) await RemoveUnfinishedAsync(target.NodePath).ConfigureAwait(false);
            throw;
        }
        ForgetRawName(oldParentId, oldName, source.NodePath);
        // (the old folder: removed only while it holds neither contents.c9r nor dir.c9r, P-07)
        if (source.Shortened || isDirectory)
            await RemoveUnfinishedAsync(source.NodePath).ConfigureAwait(false);
        return movedEntry;
    }

    /// <summary>
    /// Moves one stored file or folder: as it is (<see cref="IVaultStorage.MoveAsync"/>), or, bound to a version,
    /// as a change of that very object in that version (<see cref="IVaultStorage.MutateAsync"/>: another
    /// version there is a conflict and nothing moves; a store that cannot bind it moves nothing either).
    /// </summary>
    private async Task<StorageEntry?> MoveStoredAsync(string from, string to, ChangeBinding binding, StorageEntry found, string path, bool returnEntry, CancellationToken cancellationToken)
    {
        if (binding.ExpectedVersion is null && string.IsNullOrEmpty(binding.ExpectedObjectId))
        {
            await _storage.MoveAsync(from, to, cancellationToken).ConfigureAwait(false);
            if (!returnEntry) return null;
            try { return await _storage.FindAsync(to, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { return null; }
        }
        var targetObjectId = !string.IsNullOrEmpty(binding.ExpectedObjectId) ? binding.ExpectedObjectId : found.ObjectId;
        var mutated = await _storage.MutateAsync(new StorageTarget(from, targetObjectId, found.ParentId, VaultStorage.Name(from), binding.ExpectedVersion),
            new StorageMutation.Move(to), cancellationToken).ConfigureAwait(false);
        if (mutated.Outcome == MutationOutcome.Unsupported && binding.ExpectedVersion is null)
        {
            await _storage.MoveAsync(from, to, cancellationToken).ConfigureAwait(false);
            if (!returnEntry) return null;
            try { return await _storage.FindAsync(to, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { return null; }
        }
        var result = mutated.Required(path);
        if (!returnEntry || result.Entry is not null) return result.Entry;
        try { return await _storage.FindAsync(to, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { return null; }
    }

    internal const string AsideMark = ".cryptdrive-replaced-";

    /// <summary>Temporary aside name used during 3-step zero-WAL <see cref="ReplaceAsync"/>.</summary>
    internal static string MakeAsideName(string name, DateTime utcNow)
    {
        var suffix = $"{AsideMark}{utcNow:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid().ToString("N")[..8]}";
        var maxPrefix = 255 - suffix.Length;
        if (name.Length <= maxPrefix) return name + suffix;
        var (stem, extension) = (Path.GetFileNameWithoutExtension(name), Path.GetExtension(name));
        if (stem.Length == 0) (stem, extension) = (name, "");
        string prefix;
        if (extension.Length > 0 && extension.Length < maxPrefix)
        {
            var clippedStem = TruncateUtf16(stem, maxPrefix - extension.Length);
            prefix = clippedStem.Length > 0 ? clippedStem + extension : TruncateUtf16(name, maxPrefix);
        }
        else
        {
            prefix = TruncateUtf16(name, maxPrefix);
        }
        if (prefix.Length == 0) prefix = "_";
        return prefix + suffix;
    }

    /// <summary>
    /// Overwrites an existing file at <paramref name="existingPath"/> (or <paramref name="destination"/>) by moving or
    /// copying <paramref name="source"/> to <paramref name="destination"/> in 3 zero-data-loss steps without any local WAL:
    /// 1) Rename existing destination aside (".cryptdrive-replaced-...") with expected version/parent check.
    /// 2) Server-side Move or Copy source → destination (0 bytes transferred; on failure, roll back step 1 best-effort).
    /// 3) Delete the aside copy (→ Google Drive Trash, 30-day restorable).
    /// </summary>
    public async Task ReplaceAsync(
        string source,
        string destination,
        bool move,
        string? expectedVersion = null,
        string? targetParentId = null,
        CancellationToken cancellationToken = default,
        string? existingPath = null,
        bool filesOnly = true,
        string? expectedSourceObjectId = null,
        string? expectedSourceVersion = null)
    {
        ThrowIfDisposed();
        source = Normalize(source);
        destination = Normalize(destination);
        var toSetAside = Normalize(existingPath ?? destination);
        if (string.Equals(source, toSetAside, StringComparison.Ordinal))
        {
            if (string.Equals(source, destination, StringComparison.Ordinal)) return;
            if (move)
            {
                var directBinding = new ChangeBinding(targetParentId, expectedSourceVersion ?? expectedVersion, FilesOnly: filesOnly, ExpectedObjectId: expectedSourceObjectId);
                _ = await MoveReturningEntryAsync(source, destination, directBinding, returnEntry: false, cancellationToken).ConfigureAwait(false);
                return;
            }
            throw new IOException(Loc.F("「{0}」はすでにあります。", Split(destination).Name));
        }
        var (asideParent, existingName) = Split(toSetAside);
        var aside = VaultStorage.Combine(asideParent, MakeAsideName(existingName, DateTime.UtcNow));

        // Step 1: Set existing file aside in its own folder (verifying expected parent, version & file-only type before touching anything).
        var asideEntry = await MoveReturningEntryAsync(toSetAside, aside, new ChangeBinding(targetParentId, expectedVersion, FilesOnly: filesOnly), returnEntry: true, cancellationToken).ConfigureAwait(false);

        try
        {
            // Step 2: Server-side Move or Copy source -> destination (0 bytes transferred; rejects directory if filesOnly).
            // Check only the canonical NFC destination node when Step 1 just vacated it so a shadowed NFD twin never blocks Step 2.
            var step2Binding = new ChangeBinding(targetParentId, expectedSourceVersion, FilesOnly: filesOnly, ExpectedObjectId: expectedSourceObjectId);
            var canonicalOnly = string.Equals(toSetAside, destination, StringComparison.Ordinal);
            if (move)
                _ = await MoveReturningEntryAsync(source, destination, step2Binding, returnEntry: false, cancellationToken, canonicalDestinationOnly: canonicalOnly).ConfigureAwait(false);
            else
                await CopyAsync(source, destination, step2Binding, 0, cancellationToken, canonicalDestinationOnly: canonicalOnly).ConfigureAwait(false);
        }
        catch
        {
            // Roll back Step 1 best-effort so the original file returns to its place (even if a shadowed NFD twin exists).
            try { _ = await MoveReturningEntryAsync(aside, toSetAside, ChangeBinding.None, returnEntry: false, CancellationToken.None, canonicalDestinationOnly: true).ConfigureAwait(false); }
            catch (Exception rollbackError) when (rollbackError is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
            {
                Console.Error.WriteLine($"Could not restore set-aside file after failed replace: {rollbackError.GetType().Name}");
            }
            throw;
        }

        // Step 3: Conditionally delete the aside copy on its Step 1 ObjectId & Version (Sol P1-04: retain if edited mid-swap).
        try
        {
            if (asideEntry is { Version: { } asideVersion })
                await DeleteVersionedAsync(aside, asideVersion, asideEntry.ObjectId, CancellationToken.None).ConfigureAwait(false);
            else
                await DeleteAsync(aside, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException or HttpRequestException or OperationCanceledException)
        {
            // Step 2 already succeeded; leaving the old (or concurrently edited) version under the aside name loses no data.
            Console.Error.WriteLine($"Could not delete set-aside file after replace: {deleteError.GetType().Name}");
        }
    }

    /// <summary>Copies a file or directory inside the vault, on the cloud's side (see <see cref="CopyAsync(string, string, CancellationToken)"/>).</summary>
    public void Copy(string sourcePath, string destinationPath) => Sync(() => CopyAsync(sourcePath, destinationPath));

    /// <summary>
    /// Copies a file or directory inside the vault without decrypting, downloading or uploading a byte of its contents.
    /// In Cryptomator's vault format 8 (SIV_GCM) a file's contents (its .c9r file, or contents.c9r of a .c9s folder) do
    /// not depend on its name or folder: the header holds the file's own content key (sealed with the vault's key) and
    /// each chunk is bound to the header's nonce and its own number only. So a copy is the same contents file, copied by
    /// the cloud itself (<see cref="IVaultStorage.CopyFileAsync"/>, Google Drive's files.copy), under the name encrypted
    /// for the destination (<c>EncryptName(name, destination's directory id) + ".c9r"</c>); a name longer than the
    /// vault's shortening threshold gets a .c9s folder with name.c9s and the copied contents.c9r,
    /// and a .c9s source copied to a short name becomes a plain .c9r file. A directory is made anew at the destination
    /// (a new id, dir.c9r and dirid.c9r, as <see cref="CreateDirectoryAsync"/>) and its items are copied into it one by
    /// one, the same way. The destination must not exist; a directory is never copied into itself or below itself.
    /// </summary>
    public Task CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => CopyAsync(sourcePath, destinationPath, ChangeBinding.None, 0, cancellationToken);

    /// <summary>As <see cref="CopyAsync(string, string, CancellationToken)"/>, into the directory <paramref name="binding"/> names only (contract A).</summary>
    public Task CopyAsync(string sourcePath, string destinationPath, ChangeBinding binding, CancellationToken cancellationToken = default) => CopyAsync(sourcePath, destinationPath, binding, 0, cancellationToken);

    private async Task CopyAsync(string sourcePath, string destinationPath, ChangeBinding binding, int depth, CancellationToken cancellationToken, bool canonicalDestinationOnly = false)
    {
        try { await CopyCoreAsync(sourcePath, destinationPath, binding, depth, cancellationToken, canonicalDestinationOnly).ConfigureAwait(false); }
        finally { IndexChanged(destinationPath); }
    }

    private async Task CopyCoreAsync(string sourcePath, string destinationPath, ChangeBinding binding, int depth, CancellationToken cancellationToken, bool canonicalDestinationOnly = false)
    {
        ThrowIfDisposed();
        sourcePath = Normalize(sourcePath);
        destinationPath = Normalize(destinationPath);
        var (sourceParent, sourceName) = Split(sourcePath);
        var (destinationParent, destinationName) = Split(destinationPath);
        VaultFileNames.Validate(destinationName);
        if (sourcePath.Length == 0 || destinationPath == sourcePath || IsInside(destinationPath, sourcePath) || depth >= MaxDepth)
            throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へコピーできません。", sourceName));
        var sourceParentId = await DirectoryIdAsync(sourceParent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", sourceParent));
        var destinationChain = await _directories.ChainAsync(destinationParent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", destinationParent));
        var destinationParentId = await DirectoryForChangeAsync(destinationParent, cancellationToken).ConfigureAwait(false);
        binding.RequireParent(destinationParent, destinationParentId);
        var target = Node(destinationParentId, destinationName);
        var destinationOccupied = canonicalDestinationOnly
            ? await ProbeLiveNodeAsync(target, cancellationToken).ConfigureAwait(false) is not null
            : await FindLiveNodeAsync(destinationParentId, destinationName, cancellationToken).ConfigureAwait(false) is not null;
        if (destinationOccupied) throw new IOException(Loc.F("「{0}」はすでにあります。", destinationName));
        if (binding.ExpectedObjectId is { Length: > 0 } || binding.ExpectedVersion is { Length: > 0 })
            ForgetNode(sourceParentId, sourceName);
        var live = await FindLiveNodeAsync(sourceParentId, sourceName, cancellationToken).ConfigureAwait(false)
            ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), sourcePath);
        var source = live.Node;
        if (live.IsDirectory)
        {
            if (binding.FilesOnly) throw new StorageConflictException(sourcePath, "directory");
            var copiedId = await ReadDirectoryIdAsync(live.MarkerPath, cancellationToken).ConfigureAwait(false);
            if (binding.ExpectedObjectId is { Length: > 0 } expectedDirId && !string.Equals(copiedId, expectedDirId, StringComparison.Ordinal))
                throw new StorageConflictException(sourcePath, "directory replaced");
            if (copiedId.Length > 0 && destinationChain.Contains(copiedId))
                throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へコピーできません。", sourceName));
            // (listed before the copy is made: the new directory is never among what is copied. A listing that could
            // not read one of its entries fails here: the copy is never made without it.)
            var children = await ListAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            var createdId = await CreateDirectoryCoreAsync(destinationPath, new ChangeBinding(ParentId: destinationParentId), cancellationToken).ConfigureAwait(false);
            IndexChanged(destinationPath);
            var childBinding = new ChangeBinding(ParentId: createdId);
            foreach (var child in children) await CopyAsync(child.Path, destinationPath + "/" + child.Name, childBinding, depth + 1, cancellationToken).ConfigureAwait(false);
            return;
        }
        var payload = live.Payload;
        if (binding.ExpectedObjectId is { Length: > 0 } expectedFileObjId && !string.Equals(payload.ObjectId, expectedFileObjId, StringComparison.Ordinal))
            throw new StorageConflictException(sourcePath, "another item");
        if (binding.ExpectedVersion is { Length: > 0 } expectedFileVer && !string.Equals(payload.Version, expectedFileVer, StringComparison.Ordinal))
            throw new StorageConflictException(sourcePath, "changed");
        var contents = ContentsPath(source.NodePath);
        if (!await _storage.FileExistsAsync(contents, cancellationToken).ConfigureAwait(false)) throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), sourcePath);
        ForgetVersions(ContentsPath(target.NodePath));
        try
        {
            if (target.Shortened)
            {
                await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
                await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
            }
            await _storage.CopyFileAsync(contents, ContentsPath(target.NodePath), cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // (a long name's folder made above, left without its contents, would list as a broken entry)
            if (target.Shortened) await RemoveUnfinishedAsync(target.NodePath).ConfigureAwait(false);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        if (_storage is DriveVaultStorage drive) drive.FoldersChanged -= OnDriveFoldersChanged;
        lock (_streams)
            foreach (var stream in _streams.ToArray()) Remove(stream);
        // The search index (its decrypted names) goes and its key is wiped, before the vault's own keys.
        DisposeSearch();
        // The vault's keys first: a file key being opened now fails instead of joining the cache after it was swept.
        _format.Dispose();
        // Every file key is wiped (those let go of earlier were wiped then; see Retire).
        foreach (var key in _keys.Values) Retire(key);
        _keys.Clear();
        _nodes.Clear();
        _rawNames.Clear();
        _directories.Forget("");
        _storage.Dispose();
    }
}

/// <summary>
/// What a change of a vault is bound to (contracts A and B): <see cref="ParentId"/>, the id of the directory the
/// change goes into as the user saw it (another directory at the path now refuses it with
/// <see cref="DirectoryReplacedException"/>, nothing written); <see cref="ExpectedVersion"/>, the version of the file a
/// move takes (another version there is a conflict, nothing moved).
/// </summary>
public sealed record ChangeBinding(string? ParentId = null, string? ExpectedVersion = null, bool FilesOnly = false, string? ExpectedObjectId = null)
{
    public static readonly ChangeBinding None = new();

    /// <summary>Whether a version binds the change (else it is made as any change is).</summary>
    public bool Bound => ExpectedVersion is not null;

    /// <summary>Throws <see cref="DirectoryReplacedException"/> when <paramref name="id"/> (the directory at <paramref name="path"/> now) is not the one expected.</summary>
    public void RequireParent(string path, string id)
    {
        if (ParentId is { } expected && expected != id) throw new DirectoryReplacedException(path);
    }
}

/// <summary>
/// The folder a change was to go into is no longer the directory the user saw there (renamed or deleted, and another made
/// under its name, here or elsewhere): nothing was written (contract A).
/// </summary>
public sealed class DirectoryReplacedException(string path)
    : IOException(Loc.F("フォルダー「{0}」は別のフォルダーに置き換わりました。最新の情報に更新してからもう一度お試しください。", VaultStorage.Name(path)))
{
    public string Path { get; } = path;
}

/// <summary>Names Windows and Cryptomator both accept.</summary>
public static class VaultFileNames
{
    /// <summary>
    /// Throws for a name the vault's listing would leave out (<see cref="NativeVault.IsSafeName"/>: reserved device names
    /// such as CON or NUL, a trailing dot or space, bidirectional controls), so what is uploaded or renamed never goes
    /// into the vault only to be hidden from it.
    /// </summary>
    public static void Validate(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || !NativeVault.IsSafeName(name) || name.IndexOfAny(System.IO.Path.GetInvalidFileNameChars()) >= 0)
            throw new ArgumentException(Loc.F("「{0}」は名前に使えません。", name));
    }
}
