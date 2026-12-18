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
        if (name.Length == 0 || name is "." or ".." || name[^1] is '.' or ' ') return false;
        foreach (var c in name)
            if (c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) || IsBidiControl(c)) return false;
        return !IsReservedDeviceName(name);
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
    private (string NodePath, string EncryptedName, bool Shortened) Node(string parentId, string name)
    {
        if (_nodes.TryGetValue((parentId, name), out var known)) return known;
        var encrypted = _format.EncryptName(name, parentId) + ".c9r";
        var shortened = encrypted.Length > _shorteningThreshold;
        var node = (CipherDirectory(parentId) + "/" + (shortened ? CryptomatorFormat.ShortenedName(encrypted) : encrypted), encrypted, shortened);
        if (_nodes.Count > 50_000) _nodes.Clear();
        return _nodes[(parentId, name)] = node;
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
        return await EntriesAsync(path, id, folder, listed, cancellationToken).ConfigureAwait(false);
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
            var entries = await EntriesAsync(path, id, folder, listed, cancellationToken).ConfigureAwait(false);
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

    private async Task<IReadOnlyList<Entry>> EntriesAsync(string path, string id, string folder, IReadOnlyList<StorageEntry> listed, CancellationToken cancellationToken)
    {
        // Long names (.c9s) each need their own small reads: asked for side by side, at most MaxEntryReads at once.
        using var places = new SemaphoreSlim(MaxEntryReads, MaxEntryReads);
        async Task<Entry?> Read(StorageEntry item)
        {
            await places.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (DuringEntryReadForTesting is { } during) await during().ConfigureAwait(false);
                return await EntryOfAsync(path, id, folder, item, cancellationToken).ConfigureAwait(false);
            }
            finally { places.Release(); }
        }
        var entries = (await Task.WhenAll(listed.Where(item => item.ConflictOf is null).Select(Read)).ConfigureAwait(false))
            .OfType<Entry>().ToList();
        if (listed.Any(item => item.ConflictOf is not null))
            entries.AddRange(await NameRivalFilesAsync(path, id, folder, listed.Where(item => item.ConflictOf is not null).ToList(), entries, cancellationToken).ConfigureAwait(false));
        return entries;
    }

    /// <summary>
    /// Files that have the encrypted name of another file in the folder (two PCs saved the same new name at the same
    /// moment; Google Drive keeps both, and the storage shows the second under a name of its making): each gets a name
    /// of its own in the vault ("name (2).ext"), by renaming its encrypted file to that name's encryption. Both files
    /// stay, with their contents; nothing is thrown away or hidden. A failure is only logged (the next listing tries again).
    /// </summary>
    private async Task<List<Entry>> NameRivalFilesAsync(string path, string id, string folder, List<StorageEntry> rivals, List<Entry> entries, CancellationToken cancellationToken)
    {
        var named = new List<Entry>();
        var taken = entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var rival in rivals)
        {
            if (rival.IsDirectory || !rival.ConflictOf!.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) || rival.ConflictOf.Length <= 4) continue;
            string? made = null;
            try
            {
                var name = _format.DecryptName(rival.ConflictOf[..^4], id);
                if (!IsSafeName(name)) continue;
                var fresh = RivalName(name, taken.Contains);
                var target = Node(id, fresh);
                if (target.Shortened)
                {
                    made = target.NodePath;
                    await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
                    await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
                }
                await _storage.MoveAsync(In(folder, rival.Name), ContentsPath(target.NodePath), cancellationToken).ConfigureAwait(false);
                taken.Add(fresh);
                named.Add(new Entry(fresh, VaultStorage.Combine(path, fresh), false, CryptomatorFormat.ListedSize(rival.Size), rival.ModifiedUtc));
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

    private async Task<Entry?> EntryOfAsync(string path, string id, string folder, StorageEntry item, CancellationToken cancellationToken)
    {
        try
        {
            if (item.Name.Equals("dirid.c9r", StringComparison.OrdinalIgnoreCase)) return null;
            string encrypted;
            bool isDirectory;
            long size;
            var modified = item.ModifiedUtc;
            var version = item.IsDirectory ? null : item.Version;
            var (objectId, content) = item.IsDirectory ? (null, null) : (item.ObjectId, item.Content);
            if (item.Name.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase) && item.IsDirectory)
            {
                var node = In(folder, item.Name);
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
                if (isDirectory && !await _storage.FileExistsAsync(In(node, "dir.c9r"), cancellationToken).ConfigureAwait(false)) return null;
                size = contents is null ? 0 : CryptomatorFormat.ListedSize(contents.Size);
                if (contents is not null) (modified, version, objectId, content) = (contents.ModifiedUtc, contents.Version, contents.ObjectId, contents.Content);
            }
            else if (item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase))
            {
                encrypted = item.Name;
                isDirectory = item.IsDirectory;
                // A folder without dir.c9r (a symlink or an interrupted folder creation) is skipped like Cryptomator does,
                // both locally and remotely (consistent with FindAsync and DirectoryIdAsync, P1-10c).
                if (isDirectory && !await _storage.FileExistsAsync(In(In(folder, item.Name), "dir.c9r"), cancellationToken).ConfigureAwait(false)) return null;
                size = isDirectory ? 0 : CryptomatorFormat.ListedSize(item.Size);
            }
            else return null;
            if (encrypted.Length <= 4) return null;
            var name = _format.DecryptName(encrypted[..^4], id);
            if (!IsSafeName(name)) return null;
            return isDirectory ? new Entry(name, path.Length == 0 ? name : path + "/" + name, true, size, modified)
                : new Entry(name, path.Length == 0 ? name : path + "/" + name, false, size, modified, version, objectId, content);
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
        var node = Node(parentId, name).NodePath;
        if (await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false) is not { } found) return null;
        if (found.IsDirectory && await _storage.FileExistsAsync(In(node, "dir.c9r"), cancellationToken).ConfigureAwait(false)) return new Entry(name, path, true, 0, found.ModifiedUtc);
        var contents = found.IsDirectory ? await _storage.FindAsync(ContentsPath(node), cancellationToken).ConfigureAwait(false) : found;
        return contents is { IsDirectory: false } ? new Entry(name, path, false, CryptomatorFormat.ListedSize(contents.Size), contents.ModifiedUtc, contents.Version, contents.ObjectId, contents.Content) : null;
    }

    public bool Exists(string path) => Find(path) is not null;

    public async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default) => await FindAsync(path, cancellationToken).ConfigureAwait(false) is not null;

    /// <summary>The entry as the storage has it now (in Google Drive: asked again, not remembered).</summary>
    public Entry? FindNow(string path) => Sync(() => FindNowAsync(path));

    /// <summary>The entry as the storage has it now (in Google Drive: asked again, not remembered).</summary>
    public async Task<Entry?> FindNowAsync(string path, CancellationToken cancellationToken = default)
    {
        var (parent, name) = Split(path);
        if (name.Length > 0 && await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false) is { } parentId)
        {
            var node = Node(parentId, name).NodePath;
            _storage.Forget(node);
        }
        return await FindAsync(path, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The encrypted file (a path in the vault's folder) holding a file's contents, or null.</summary>
    public string? CiphertextFile(string path)
    {
        var (parent, name) = Split(path);
        if (name.Length == 0 || DirectoryId(parent) is not { } parentId) return null;
        var contents = ContentsPath(Node(parentId, name).NodePath);
        return _storage.FileExists(contents) ? contents : null;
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
        var contents = ContentsPath(Node(parentId, name).NodePath);
        return await _storage.FileExistsAsync(contents, cancellationToken).ConfigureAwait(false) ? contents : throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path);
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
        if (await _storage.FileExistsAsync(In(node, "dir.c9r"), cancellationToken).ConfigureAwait(false)) throw new IOException(Loc.F("同じ名前のフォルダー「{0}」があります。", name));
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
            await _storage.DeleteEmptyDirectoryAsync(node, "name.c9s").ConfigureAwait(false);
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
            var (parent, name) = Split(path);
            VaultFileNames.Validate(name);
            var parentId = await DirectoryForChangeAsync(parent, cancellationToken).ConfigureAwait(false);
            binding.RequireParent(parent, parentId);
            if (await ChildDirectoryIdAsync(parentId, name, cancellationToken).ConfigureAwait(false) is { } existing) return existing;
            return await CreateDirectoryCoreAsync(path, binding with { ParentId = parentId }, cancellationToken, reuseExisting: true, skipInitialNodeCheck: true).ConfigureAwait(false);
        }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// The id of the directory named <paramref name="name"/> in the directory <paramref name="parentId"/>, read from that
    /// directory's own entry for it as the storage has it now; null when there is none. A file of the name throws.
    /// </summary>
    private async Task<string?> ChildDirectoryIdAsync(string parentId, string name, CancellationToken cancellationToken)
    {
        var node = Node(parentId, name).NodePath;
        _storage.Forget(node);
        if (await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false) is not { } found) return null;
        var marker = In(node, "dir.c9r");
        if (found.IsDirectory && await _storage.FileExistsAsync(marker, cancellationToken).ConfigureAwait(false))
        {
            var id = Encoding.UTF8.GetString(await _storage.ReadSmallAsync(marker, cancellationToken).ConfigureAwait(false)).Trim();
            if (id.Length > 0) return id;
        }
        // (an entry folder whose making was cut short: taken over by the making; anything else of the name is in the way)
        if (found.IsDirectory && (await _storage.ListAsync(node, cancellationToken).ConfigureAwait(false)).All(item => item.Name == "name.c9s")) return null;
        throw new IOException(Loc.F("「{0}」はファイルです。", name));
    }

    /// <summary>Makes the directory (see <see cref="CreateDirectoryAsync"/>), inside the directory <paramref name="binding"/> names when it names one; its new id.</summary>
    private static void CheckDirectoryDepth(string path)
    {
        if (DepthOf(path) > MaxDepth) throw new PathTooLongException();
    }

    private async Task<string> CreateDirectoryCoreAsync(string path, ChangeBinding binding, CancellationToken cancellationToken,
        bool reuseExisting = false, bool skipInitialNodeCheck = false)
    {
        ThrowIfDisposed();
        CheckDirectoryDepth(Normalize(path));
        var (parent, name) = Split(path);
        VaultFileNames.Validate(name);
        var parentId = await DirectoryForChangeAsync(parent, cancellationToken).ConfigureAwait(false);
        // (the directory the caller made or saw at the parent's path: another one there now gets nothing, contract A)
        binding.RequireParent(parent, parentId);
        var (node, encrypted, shortened) = Node(parentId, name);
        // As it is now (asked again, not remembered): another PC may have made the name since this PC last looked. An
        // empty entry folder (a directory whose making was cut short, by another writer or a dropped connection) is
        // taken over; anything else of that name is in the way.
        if (!skipInitialNodeCheck)
        {
            _storage.Forget(node);
            if (await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false) is { } existing &&
                !(existing.IsDirectory && (await _storage.ListAsync(node, cancellationToken).ConfigureAwait(false)).All(item => item.Name == "name.c9s")))
            {
                if (reuseExisting && existing.IsDirectory &&
                    await ChildDirectoryIdAsync(parentId, name, cancellationToken).ConfigureAwait(false) is { } winner)
                    return winner;
                throw new IOException(Loc.F("「{0}」はすでにあります。", name));
            }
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

    /// <summary>Deletes a file, or a directory with everything in it.</summary>
    public void Delete(string path) => Sync(() => DeleteAsync(path));

    /// <summary>Deletes a file, or a directory with everything in it (in a cloud: to its trash).</summary>
    public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => DeleteAsync(path, 0, cancellationToken);

    /// <summary>
    /// Deletes the file at <paramref name="path"/> only while its encrypted file is the version
    /// <paramref name="expectedVersion"/> (what the user chose, as listed: contract B): the storage compares it with the
    /// object it changes, and anything else there now is a conflict (<see cref="StorageConflictException"/>), nothing
    /// deleted. Without a version (a folder, a caller that chose none) as <see cref="DeleteAsync(string, CancellationToken)"/>.
    /// </summary>
    public async Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
    {
        if (expectedVersion is null) { await DeleteAsync(path, 0, cancellationToken).ConfigureAwait(false); return; }
        await DeleteVersionedAsync(path, expectedVersion, expectedObjectId: null, cancellationToken).ConfigureAwait(false);
    }

    private async Task DeleteVersionedAsync(string path, string expectedVersion, string? expectedObjectId, CancellationToken cancellationToken)
    {
        IndexChanged(path);
        try
        {
            ThrowIfDisposed();
            path = Normalize(path);
            var (parent, name) = Split(path);
            var parentId = await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", parent));
            var (node, _, shortened) = Node(parentId, name);
            var contents = ContentsPath(node);
            ForgetVersions(contents);
            var found = await _storage.FindAsync(contents, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
            if (found.IsDirectory) throw new IOException(Loc.F("「{0}」はフォルダーです。", name));
            var result = await _storage.MutateAsync(new StorageTarget(contents, expectedObjectId ?? found.ObjectId, found.ParentId, VaultStorage.Name(contents), expectedVersion),
                new StorageMutation.Delete(), cancellationToken).ConfigureAwait(false);
            if (result.Outcome == MutationOutcome.Conflict && result.Detail == "gone" &&
                await FindNowAsync(path, cancellationToken).ConfigureAwait(false) is null)
                throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
            result.Required(path);
            // (a long name's folder, left without its contents: no entry any more, taken away)
            if (shortened) await RemoveUnfinishedAsync(node).ConfigureAwait(false);
        }
        finally { IndexChanged(path); }
    }

    /// <summary>
    /// Removes the directory at <paramref name="path"/> ONLY when its live directory ID matches
    /// <paramref name="expectedDirectoryId"/> (when given) and its cipher directory contains no children besides
    /// <c>dirid.c9r</c>. Never deletes children recursively (Sol P1-02).
    /// </summary>
    public async Task<bool> DeleteEmptyDirectoryAsync(string path, string? expectedDirectoryId = null, CancellationToken cancellationToken = default)
    {
        IndexChanged(path);
        try
        {
            ThrowIfDisposed();
            path = Normalize(path);
            var (parent, name) = Split(path);
            if (name.Length == 0) return false;
            var parentId = await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false);
            if (parentId is null) return false;
            var node = Node(parentId, name).NodePath;
            _storage.Forget(node);
            var id = await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false);
            if (id is null || (expectedDirectoryId is not null && id != expectedDirectoryId)) return false;
            var folder = CipherDirectory(id);
            _storage.Forget(folder);
            if (!await _storage.DirectoryExistsAsync(folder, cancellationToken).ConfigureAwait(false)) return false;
            var entries = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
            if (entries.Any(entry => !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal))) return false;
            if (!await _storage.DeleteEmptyDirectoryAsync(folder, "dirid.c9r", cancellationToken).ConfigureAwait(false)) return false;
            await _storage.DeleteAsync(node, cancellationToken).ConfigureAwait(false);
            _directories.Forget(path);
            return true;
        }
        finally { IndexChanged(path); }
    }

    private async Task DeleteAsync(string path, int depth, CancellationToken cancellationToken)
    {
        IndexChanged(path);
        try { await DeleteCoreAsync(path, depth, cancellationToken).ConfigureAwait(false); }
        finally { IndexChanged(path); }
    }

    private async Task DeleteCoreAsync(string path, int depth, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var (parent, name) = Split(path);
        if (name.Length == 0) throw new IOException(Loc.T("保管庫にありません。"));
        var parentId = await DirectoryIdAsync(parent, cancellationToken).ConfigureAwait(false) ?? throw new DirectoryNotFoundException(Loc.F("保管庫にフォルダー「{0}」がありません。", parent));
        var node = Node(parentId, name).NodePath;
        ForgetVersions(ContentsPath(node));
        // A directory only by what this very entry says (its dir.c9r, read now): never by an id remembered for the path.
        if (await DirectoryIdAsync(path, cancellationToken).ConfigureAwait(false) is { } id)
        {
            if (depth >= MaxDepth) throw new IOException(Loc.F("保管庫にフォルダー「{0}」がありません。", path));
            foreach (var child in await ListAsync(path, cancellationToken).ConfigureAwait(false)) await DeleteAsync(child.Path, depth + 1, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var folder = CipherDirectory(id);
            _storage.Forget(folder);
            if (await _storage.DirectoryExistsAsync(folder, CancellationToken.None).ConfigureAwait(false))
            {
                var remaining = await _storage.ListAsync(folder, cancellationToken).ConfigureAwait(false);
                if (remaining.Any(entry => !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal)))
                {
                    _directories.Forget(path);
                    throw new StorageConflictException(path, "not empty");
                }
                if (!await _storage.DeleteEmptyDirectoryAsync(folder, "dirid.c9r", CancellationToken.None).ConfigureAwait(false))
                {
                    if (_storage is DriveVaultStorage or LocalVaultStorage ||
                        (await _storage.ListAsync(folder, CancellationToken.None).ConfigureAwait(false)).Any(entry => !string.Equals(entry.Name, "dirid.c9r", StringComparison.Ordinal)))
                    {
                        _directories.Forget(path);
                        throw new StorageConflictException(path, "not empty");
                    }
                    await _storage.DeleteAsync(folder, CancellationToken.None).ConfigureAwait(false);
                }
            }
            await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
            _directories.Forget(path);
        }
        else if (await _storage.FindAsync(node, cancellationToken).ConfigureAwait(false) is not null)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _storage.DeleteAsync(node, CancellationToken.None).ConfigureAwait(false);
        }
        else throw new FileNotFoundException(Loc.T("保管庫にありません。"), path);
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

    private async Task<StorageEntry?> MoveReturningEntryAsync(string oldPath, string newPath, ChangeBinding binding, bool returnEntry, CancellationToken cancellationToken)
    {
        IndexChanged(oldPath);
        IndexChanged(newPath);
        try { return await MoveCoreAsync(oldPath, newPath, binding, returnEntry, cancellationToken).ConfigureAwait(false); }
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

    private async Task<StorageEntry?> MoveCoreAsync(string oldPath, string newPath, ChangeBinding binding, bool returnEntry, CancellationToken cancellationToken)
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
        var source = Node(oldParentId, oldName);
        var target = Node(newParentId, newName);
        if (await _storage.FindAsync(target.NodePath, cancellationToken).ConfigureAwait(false) is not null) throw new IOException(Loc.F("「{0}」はすでにあります。", newName));
        var found = await _storage.FindAsync(source.NodePath, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath);
        // A file kept under its full name is a plain .c9r file; long names and directories are folders.
        var isDirectory = found.IsDirectory && await _storage.FileExistsAsync(In(source.NodePath, "dir.c9r"), cancellationToken).ConfigureAwait(false);
        if (isDirectory && binding.FilesOnly) throw new StorageConflictException(oldPath, "directory");
        // Into itself by what the directories are, whatever the paths look like: the target's parents must not include it.
        if (isDirectory && await DirectoryIdAsync(oldPath, cancellationToken).ConfigureAwait(false) is { } movedId && newChain.Contains(movedId))
            throw new IOException(Loc.F("「{0}」をそのフォルダー自身の中へ移動できません。", oldName));
        if (isDirectory && DepthOf(newPath) > DepthOf(oldPath))
            await CheckMovedDepthAsync(oldPath, DepthOf(newPath), cancellationToken).ConfigureAwait(false);
        ForgetVersions(ContentsPath(source.NodePath));
        ForgetVersions(ContentsPath(target.NodePath));
        if (!source.Shortened && !target.Shortened)
        {
            // One name entry, renamed or moved in one step (bound to the version chosen and to its replacing, when given).
            return await MoveStoredAsync(source.NodePath, target.NodePath, isDirectory ? binding with { ExpectedVersion = null } : binding, found, oldPath, returnEntry, cancellationToken).ConfigureAwait(false);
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
            if (targetIsFolder) await _storage.CreateDirectoryAsync(target.NodePath, cancellationToken).ConfigureAwait(false);
            if (target.Shortened) await _storage.WriteAllBytesAsync(In(target.NodePath, "name.c9s"), Encoding.UTF8.GetBytes(target.EncryptedName), cancellationToken).ConfigureAwait(false);
            var moving = binding.Bound ? await _storage.FindAsync(payload, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), oldPath) : found;
            movedEntry = await MoveStoredAsync(payload, targetPayload, isDirectory ? binding with { ExpectedVersion = null } : binding, moving, oldPath, returnEntry, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            if (targetIsFolder) await RemoveUnfinishedAsync(target.NodePath).ConfigureAwait(false);
            throw;
        }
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
        if (binding.ExpectedVersion is null)
        {
            await _storage.MoveAsync(from, to, cancellationToken).ConfigureAwait(false);
            if (!returnEntry) return null;
            try { return await _storage.FindAsync(to, cancellationToken).ConfigureAwait(false); }
            catch (Exception ex) when (ex is IOException or HttpRequestException) { return null; }
        }
        var result = (await _storage.MutateAsync(new StorageTarget(from, found.ObjectId, found.ParentId, VaultStorage.Name(from), binding.ExpectedVersion),
            new StorageMutation.Move(to), cancellationToken).ConfigureAwait(false)).Required(path);
        if (!returnEntry || result.Entry is not null) return result.Entry;
        try { return await _storage.FindAsync(to, cancellationToken).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or HttpRequestException) { return null; }
    }

    internal const string AsideMark = ".cryptdrive-replaced-";

    /// <summary>Temporary aside name used during 3-step zero-WAL <see cref="ReplaceAsync"/>.</summary>
    internal static string MakeAsideName(string name, DateTime utcNow)
    {
        var aside = $"{name}{AsideMark}{utcNow:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid().ToString("N")[..8]}";
        return aside.Length <= 255 ? aside : $"{AsideMark}{Guid.NewGuid():N}";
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
        bool filesOnly = true)
    {
        ThrowIfDisposed();
        source = Normalize(source);
        destination = Normalize(destination);
        var toSetAside = Normalize(existingPath ?? destination);
        var (asideParent, existingName) = Split(toSetAside);
        var aside = VaultStorage.Combine(asideParent, MakeAsideName(existingName, DateTime.UtcNow));

        // Step 1: Set existing file aside in its own folder (verifying expected parent, version & file-only type before touching anything).
        var asideEntry = await MoveReturningEntryAsync(toSetAside, aside, new ChangeBinding(targetParentId, expectedVersion, FilesOnly: filesOnly), returnEntry: true, cancellationToken).ConfigureAwait(false);

        try
        {
            // Step 2: Server-side Move or Copy source -> destination (0 bytes transferred; rejects directory if filesOnly).
            var step2Binding = new ChangeBinding(targetParentId, FilesOnly: filesOnly);
            if (move)
                await MoveAsync(source, destination, step2Binding, cancellationToken).ConfigureAwait(false);
            else
                await CopyAsync(source, destination, step2Binding, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            // Roll back Step 1 best-effort so the original file returns to its place.
            try { await MoveAsync(aside, toSetAside, CancellationToken.None).ConfigureAwait(false); }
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

    private async Task CopyAsync(string sourcePath, string destinationPath, ChangeBinding binding, int depth, CancellationToken cancellationToken)
    {
        try { await CopyCoreAsync(sourcePath, destinationPath, binding, depth, cancellationToken).ConfigureAwait(false); }
        finally { IndexChanged(destinationPath); }
    }

    private async Task CopyCoreAsync(string sourcePath, string destinationPath, ChangeBinding binding, int depth, CancellationToken cancellationToken)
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
        var source = Node(sourceParentId, sourceName);
        var target = Node(destinationParentId, destinationName);
        if (await _storage.FindAsync(target.NodePath, cancellationToken).ConfigureAwait(false) is not null) throw new IOException(Loc.F("「{0}」はすでにあります。", destinationName));
        var found = await _storage.FindAsync(source.NodePath, cancellationToken).ConfigureAwait(false) ?? throw new FileNotFoundException(Loc.T("保管庫にありません。"), sourcePath);
        if (found.IsDirectory && await _storage.FileExistsAsync(In(source.NodePath, "dir.c9r"), cancellationToken).ConfigureAwait(false))
        {
            if (binding.FilesOnly) throw new StorageConflictException(sourcePath, "directory");
            if (await DirectoryIdAsync(sourcePath, cancellationToken).ConfigureAwait(false) is { } copiedId && destinationChain.Contains(copiedId))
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
