using System.Buffers;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using CryptDrive.Crypto;

namespace CryptDrive.Vault;

/// <summary>
/// The one way file contents are read (Explorer's hydration, Jellyfin, the mirrors, whole files): a cleartext range
/// becomes the encrypted bytes of exactly its chunks, asked for in one request, with the header (once per file version)
/// fetched alongside. A caller that reads on gets its own read-ahead window (<see cref="ReadStream"/>) that grows while
/// it reads on and is dropped when it goes elsewhere, so callers do not push each other's data out. The values below
/// are from docs/streaming-format-evaluation.md (5-1).
/// <para>
/// Every read is of one opening of the encrypted file (contract C): <see cref="IVaultStorage.OpenReadSessionAsync"/>
/// fixes the object and its content (<see cref="IStorageReadSession"/>), and the header, the key, the small reads, the
/// bytes fetched ahead and every chunk come through that one opening. Nothing is read by the path once per range. What
/// is kept of a reading (the content key, bytes fetched ahead) belongs to the session's <see cref="FileVersion"/>: a
/// revision that names lasting content (Google Drive's id and checksum) may serve the next opening of the same
/// revision; a revision of one opening only (a folder on this PC) is dropped, its key wiped, when that opening ends. So
/// no reader is ever handed bytes of two revisions as one file, nor a file cut off where an older, shorter revision
/// ended (Cryptomator's format has no word for a file's whole length: that is this code's to keep), nor a key of one
/// opening used for another.
/// </para>
/// </summary>
public sealed partial class NativeVault
{
    /// <summary>The first request of a stream that reads on, and the size a random read never goes above (it asks only for its chunks).</summary>
    private const int MinRequestBytes = 1 << 20;
    /// <summary>Requests grow (doubling) up to this while a caller reads on.</summary>
    private const int MaxRequestBytes = 8 << 20;
    /// <summary>How far ahead of a caller that reads on its next bytes are fetched.</summary>
    private const int MaxAheadBytes = 16 << 20;
    /// <summary>Callers reading on sequentially at the same time that each keep their own read-ahead (<see cref="ReadStream.ReadOn"/>).</summary>
    private const int MaxStreams = 8;
    /// <summary>Single-read (not yet sequential) streams tracked separately so small-file bursts never evict active sequential read-ahead.</summary>
    private const int MaxSingleReadStreams = 32;
    /// <summary>Maximum idle (<c>Busy == 0</c>) read-ahead streams retained per file so short seeks (e.g. MP4/MKV header+tail probes) do not discard the previous window.</summary>
    private const int MaxIdleStreamsPerFile = 2;
    /// <summary>A caller that has not read for this long has stopped: what was fetched ahead for it is dropped.</summary>
    private static readonly TimeSpan StreamIdle = TimeSpan.FromSeconds(20);
    /// <summary>File headers (content keys) kept for files read in ranges.</summary>
    private const int MaxFileKeys = 256;

    /// <summary>
    /// A revision of an encrypted file as one opening fixed it: where it is, its size, and the session's revision
    /// (<see cref="IStorageReadSession.Revision"/>). Keys and bytes fetched ahead are kept per version.
    /// </summary>
    internal sealed record FileVersion(string CipherPath, long CipherSize, string Revision, bool Shareable)
    {
        /// <summary>The cleartext size; a truncated or damaged file (an impossible encrypted size) throws <see cref="CryptographicException"/>.</summary>
        public long PlainSize => CryptomatorFormat.CleartextSize(CipherSize);
    }

    /// <summary>
    /// A storage session held by those reading through it (the opened file, each read-ahead stream): closed when the
    /// last of them lets go, after what was fetched ahead through it has stopped.
    /// </summary>
    internal sealed class SessionLease(IStorageReadSession session)
    {
        private int _holders = 1;
        public IStorageReadSession Session => session;

        public bool TryRetain()
        {
            for (var held = Volatile.Read(ref _holders); held > 0; held = Volatile.Read(ref _holders))
                if (Interlocked.CompareExchange(ref _holders, held + 1, held) == held) return true;
            return false;
        }

        public void Release()
        {
            if (Interlocked.Decrement(ref _holders) == 0) _ = session.DisposeAsync().AsTask();
        }
    }

    /// <summary>
    /// A file opened for reading (<see cref="OpenFileAsync"/>): one opening of its encrypted file, the revision it had
    /// then, and its cleartext length. Reads through it (<see cref="ReadAsync(VaultFile, long, Memory{byte}, CancellationToken)"/>)
    /// are of that revision only. The first read remembers the file's header (every writing of a file makes a new one);
    /// a later read that would be decrypted with another header fails with <see cref="StorageFileChangedException"/>.
    /// Disposing it stops what is fetched ahead for it, then wipes its key (unless the revision names lasting content
    /// another opening may share), then closes the opening.
    /// </summary>
    public sealed class VaultFile : IAsyncDisposable, IDisposable
    {
        private byte[]? _header;
        private readonly NativeVault _vault;
        private int _closed;

        internal VaultFile(NativeVault vault, string path, FileVersion version, SessionLease lease)
        {
            _vault = vault;
            Path = path;
            Version = version;
            Lease = lease;
            Length = version.PlainSize;
        }

        public string Path { get; }

        /// <summary>The cleartext length (of the revision opened).</summary>
        public long Length { get; }

        internal FileVersion Version { get; }
        internal SessionLease Lease { get; }

        /// <summary>Binds the file to the header its first read was decrypted with; another header later is another writing of the file.</summary>
        internal void Bind(FileKey key)
        {
            var bound = Interlocked.CompareExchange(ref _header, key.Nonce, null) ?? key.Nonce;
            if (!bound.AsSpan().SequenceEqual(key.Nonce)) throw new StorageFileChangedException(Path);
        }

        internal bool IsBound => Volatile.Read(ref _header) is not null;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _closed, 1) != 0) return;
            _vault.Close(Version, Lease);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private long _bytesReceived;

    /// <summary>Encrypted bytes received from the storage by reads in ranges so far: goes up while a transfer is moving.</summary>
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);

    /// <summary>Raised with the cumulative encrypted bytes received as storage chunks arrive.</summary>
    internal event Action<long>? BytesReceivedChanged;

    private void Received(int bytes)
    {
        var total = Interlocked.Add(ref _bytesReceived, bytes);
        BytesReceivedChanged?.Invoke(total);
    }

    private readonly ConcurrentDictionary<FileVersion, Lazy<Task<FileKey>>> _keys = new();

    /// <summary>For the tests: the content keys kept now (a closed opening of a file of this PC leaves none: contract C).</summary>
    internal int CachedKeysForTesting => _keys.Count;
    private readonly List<ReadStream> _streams = [];

    /// <summary>
    /// What is kept of the encrypted file at <paramref name="cipherPath"/> (its keys, the bytes fetched ahead) is of a
    /// revision that is no more: it was written, moved or deleted. The keys are wiped.
    /// </summary>
    private void ForgetVersions(string cipherPath)
    {
        lock (_streams)
            foreach (var stream in _streams.Where(stream => stream.File.CipherPath == cipherPath).ToArray()) Remove(stream);
        foreach (var version in _keys.Keys.Where(version => version.CipherPath == cipherPath).ToArray())
            if (_keys.TryRemove(version, out var gone)) Retire(gone);
    }

    /// <summary>
    /// An opening ends: the read-ahead of a revision of that opening alone is stopped first, then its key is wiped (a
    /// revision of lasting content keeps its key for the next opening, until the cache lets it go), then the opening is
    /// closed once nothing reads through it any more.
    /// </summary>
    private void Close(FileVersion version, SessionLease lease)
    {
        if (!version.Shareable)
        {
            lock (_streams)
                foreach (var stream in _streams.Where(stream => stream.File == version).ToArray()) Remove(stream);
            if (_keys.TryRemove(version, out var gone)) Retire(gone);
        }
        lease.Release();
    }

    /// <summary>
    /// Opens the file's encrypted file as the storage knows it now (found through the name entries of its path, never
    /// through a path remembered): one session, and the version it fixes.
    /// </summary>
    /// <param name="expectedVersion">
    /// The version the caller chose the file in (as listed, contract C): passed down to the storage, which compares it with
    /// the object it opens. Another version there now is <see cref="StorageFileChangedException"/>, before a byte is read.
    /// </param>
    private async ValueTask<(FileVersion Version, SessionLease Lease)> OpenVersionAsync(string path, CancellationToken cancellationToken, string? expectedVersion = null)
    {
        var contents = await FileContentsAsync(path, cancellationToken).ConfigureAwait(false);
        IStorageReadSession session;
        try { session = await _storage.OpenReadSessionAsync(contents, expectedVersion, cancellationToken).ConfigureAwait(false); }
        catch (StorageFileChangedException) when (expectedVersion is null) { throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), path); }
        return (new FileVersion(contents, session.Length, session.Revision, session.Shareable), new SessionLease(session));
    }

    /// <summary>
    /// The content key of a version, from its header: fetched once (and only its 68 bytes) through the session given.
    /// Never handed out by a vault that was closed (locked), even one closed while the key was being opened: such a key
    /// is wiped, not cached.
    /// </summary>
    private async Task<FileKey> KeyAsync(FileVersion file, SessionLease lease, byte[]? header = null)
    {
        ThrowIfDisposed();
        var key = await CachedKeyAsync(file, lease, header).ConfigureAwait(false);
        if (IsDisposed)
        {
            // Dispose may have swept the cache before this key went in: take it out and wipe it here.
            _keys.TryRemove(file, out _);
            key.Dispose();
            ThrowIfDisposed();
        }
        return key;
    }

    private Task<FileKey> CachedKeyAsync(FileVersion file, SessionLease lease, byte[]? header)
    {
        if (_keys.Count >= MaxFileKeys)
            // Old keys are let go, and wiped as they go (a read that still holds one opens the header again: DecryptAsync).
            foreach (var old in _keys.Keys.Take(_keys.Count / 2).ToArray())
                if (_keys.TryRemove(old, out var gone)) Retire(gone);
        if (_keys.TryGetValue(file, out var known)) return known.Value;
        var made = new Lazy<Task<FileKey>>(() => OpenKeyAsync(lease, header));
        var lazy = _keys.GetOrAdd(file, made);
        var key = lazy.Value;
        // A failed or canceled fetch (or a header that does not open) is asked again next time (P1-9b).
        if (ReferenceEquals(lazy, made))
            _ = key.ContinueWith(_ => _keys.TryRemove(new KeyValuePair<FileVersion, Lazy<Task<FileKey>>>(file, lazy)), CancellationToken.None,
                TaskContinuationOptions.NotOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return key;
    }

    /// <summary>
    /// Opens a version's header. It never throws itself: a header that does not open is a failed task (which leaves the
    /// cache, see above), where an exception thrown inside the <see cref="Lazy{T}"/> would have stayed in it for good.
    /// </summary>
    private Task<FileKey> OpenKeyAsync(SessionLease lease, byte[]? header)
    {
        if (header is not null)
        {
            try { return Task.FromResult(_format.OpenHeader(header)); }
            catch (Exception error) { return Task.FromException<FileKey>(error); }
        }
        if (!lease.TryRetain()) return Task.FromException<FileKey>(new ObjectDisposedException(nameof(VaultFile)));
        return Task.Run(async () =>
        {
            try
            {
                var bytes = new byte[CryptomatorFormat.HeaderSize];
                var read = await lease.Session.ReadAtAsync(0, bytes, CancellationToken.None, Received).ConfigureAwait(false);
                if (read != bytes.Length) throw new CryptographicException("The file header is incomplete.");
                return _format.OpenHeader(bytes);
            }
            finally { lease.Release(); }
        });
    }

    /// <summary>A file key leaves the cache: its key bytes are wiped (now, or as soon as its header has been opened).</summary>
    private static void Retire(Lazy<Task<FileKey>> lazy)
    {
        _ = lazy.Value.ContinueWith(task => task.Result.Dispose(), CancellationToken.None,
            TaskContinuationOptions.OnlyOnRanToCompletion | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    /// <summary>
    /// Decrypts with the file's key. A key that was let go of meanwhile (wiped: the cache was full, or the file was
    /// written) is opened once more from the file's header, through the same opening.
    /// </summary>
    private async Task<(int Written, FileKey Key)> DecryptAsync(FileVersion file, SessionLease lease, Task<FileKey>? opened, Func<FileKey, int> decrypt, CancellationToken cancellationToken)
    {
        var task = opened ?? KeyAsync(file, lease);
        for (var again = false; ; again = true)
        {
            var key = await task.WaitAsync(cancellationToken).ConfigureAwait(false);
            try { return (decrypt(key), key); }
            catch (ObjectDisposedException) when (!again && !IsDisposed) { task = KeyAsync(file, lease); }
        }
    }

    /// <summary>
    /// The exact cleartext size of the file at <paramref name="path"/>, from its encrypted size. Unlike a listing's size
    /// (which shows a damaged file as 0 bytes), a truncated or damaged file throws
    /// <see cref="CryptographicException"/>, so it is never read as an empty file.
    /// </summary>
    public async Task<long> CleartextSizeAsync(string path, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await using var file = await OpenFileAsync(path, cancellationToken).ConfigureAwait(false);
        return file.Length;
    }

    /// <summary>
    /// Opens the file at <paramref name="path"/> for reading as it is now: one opening of its encrypted file, its
    /// revision and exact cleartext length (a truncated or damaged file throws <see cref="CryptographicException"/> here).
    /// See <see cref="VaultFile"/>; the caller disposes it.
    /// </summary>
    public Task<VaultFile> OpenFileAsync(string path, CancellationToken cancellationToken = default) => OpenFileAsync(path, null, cancellationToken);

    /// <summary>
    /// As <see cref="OpenFileAsync(string, CancellationToken)"/>, only while the file is the version
    /// <paramref name="expectedVersion"/> the caller chose (as listed; null: as it is now). Another version there now is
    /// <see cref="StorageFileChangedException"/>: never read as the one chosen (contract C).
    /// </summary>
    public async Task<VaultFile> OpenFileAsync(string path, string? expectedVersion, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        path = Normalize(path);
        var (version, lease) = await OpenVersionAsync(path, cancellationToken, expectedVersion).ConfigureAwait(false);
        try
        {
            _ = version.PlainSize;
            return new VaultFile(this, path, version, lease);
        }
        catch
        {
            lease.Release();
            throw;
        }
    }

    /// <summary>What was remembered of a revision does not fit the bytes that came (another revision is there): all of it is dropped, and the file is asked for again.</summary>
    private void Stale(FileVersion file, bool corrupt = false)
    {
        ForgetVersions(file.CipherPath);
        if (corrupt) _storage.ForgetCorrupt(file.CipherPath);
        else _storage.Forget(file.CipherPath);
    }

    /// <summary>
    /// Reads <paramref name="destination"/>.Length cleartext bytes from <paramref name="offset"/> (fewer at the end of
    /// the file), through one opening of the file made for this read. A caller that reads on gets the next bytes fetched
    /// ahead (where the revision names lasting content, so the next read's opening is of the same bytes); one that jumps
    /// around gets only its chunks. When what was remembered of the file turns out to be of another revision (it was
    /// written over elsewhere; bytes that do not authenticate with the key kept, another whole size), that is dropped
    /// and the range is read once more through a new opening. A file read in several steps that must all be of one
    /// revision is opened instead (<see cref="OpenFileAsync"/>).
    /// </summary>
    public async Task<int> ReadRangeAsync(string path, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        for (var again = false; ; again = true)
        {
            var (version, lease) = await OpenVersionAsync(path, cancellationToken).ConfigureAwait(false);
            try { return await ReadVersionAsync(version, lease, null, offset, destination, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (!again && error is CryptographicException or StorageFileChangedException && !IsDisposed && !cancellationToken.IsCancellationRequested)
            {
                Stale(version, error is CryptographicException);
            }
            finally { Close(version, lease); }
        }
    }

    /// <summary>
    /// Reads from a file opened before: bytes of the revision it was opened as, or a failure
    /// (<see cref="StorageFileChangedException"/> when the file was written over, replaced or deleted since). Never
    /// bytes of another revision, and never fewer than asked for before the length the file was opened with.
    /// </summary>
    public async Task<int> ReadAsync(VaultFile file, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        try { return await ReadVersionAsync(file.Version, file.Lease, file, offset, destination, cancellationToken).ConfigureAwait(false); }
        catch (StorageFileChangedException) when (!IsDisposed)
        {
            Stale(file.Version);
            throw;
        }
        catch (CryptographicException) when (!IsDisposed && !cancellationToken.IsCancellationRequested)
        {
            // The bytes did not open with the key kept for this revision. A key kept from another opening of a revision
            // that names lasting content may be stale (written over in place by another program): dropped, and the
            // header read again through this very opening. Once a read has bound the file to its header, another header
            // is another writing of the file (Bind throws).
            Stale(file.Version, corrupt: true);
            if (!file.Version.Shareable && file.IsBound) throw new StorageFileChangedException(file.Path);
            return await ReadVersionAsync(file.Version, file.Lease, file, offset, destination, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<int> ReadVersionAsync(FileVersion file, SessionLease lease, VaultFile? opened, long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        var size = file.PlainSize;
        if (destination.Length == 0) return 0;
        if (offset >= size)
        {
            // At the end (or an empty file): the header is still authenticated, so a damaged or foreign file is never read as empty.
            var key = await KeyAsync(file, lease).WaitAsync(cancellationToken).ConfigureAwait(false);
            opened?.Bind(key);
            return 0;
        }
        destination = destination[..(int)Math.Min(destination.Length, size - offset)];
        // (a revision of one opening alone is read only through that opening: no read-ahead stream outlives it unless the file holds it)
        if (!file.Shareable && opened is null)
        {
            var (exact, exactKey) = await ReadExactAsync(file, lease, offset, destination, cancellationToken).ConfigureAwait(false);
            if (exact == 0) throw new CryptographicException("The encrypted file ended before its size.");
            return exact;
        }
        var (stream, sequential) = Claim(file, lease, offset, destination.Length);
        try
        {
            var (read, key) = sequential
                ? await stream.ReadAsync(lease, offset, destination, cancellationToken).ConfigureAwait(false)
                : await ReadExactAsync(file, lease, offset, destination, cancellationToken).ConfigureAwait(false);
            opened?.Bind(key);
            // Nothing before the end the file's size promises: it was cut off (or changed) while read; never a silently short file.
            if (read == 0) throw new CryptographicException("The encrypted file ended before its size.");
            return read;
        }
        catch
        {
            // Called off or failed: what this stream fetched ahead is not wanted any more. Unless other reads are on the
            // stream as well: what is on its way for them is not this read's to call off.
            DropUnlessShared(stream, sequential);
            throw;
        }
        finally { stream.Done(); }
    }

    private async Task<(int Read, FileKey Key)> ReadExactAsync(FileVersion file, SessionLease lease, long offset, Memory<byte> destination, CancellationToken cancellationToken)
    {
        var (from, to, firstChunk) = CryptomatorFormat.CiphertextRange(offset, destination.Length, file.CipherSize);
        // The first chunk: header and chunks in one request, unless the key is known already.
        var withHeader = firstChunk == 0 && !_keys.ContainsKey(file);
        if (withHeader) from = 0;
        // What a read-ahead of this very version already fetched, or has on its way, whole: taken from there, never fetched
        // a second time (ranges asked for at once, one of which was taken for a caller reading on before the others came).
        if (!withHeader && file.Shareable && Covering(file, from, to) is { } ahead)
        {
            try
            {
                var (data, got) = await ahead.Data.WaitAsync(cancellationToken).ConfigureAwait(false);
                if (got >= to - ahead.Start)
                    return await DecryptAsync(file, lease, KeyAsync(file, lease), fileKey => CryptomatorFormat.DecryptChunks(fileKey, firstChunk,
                        data.AsSpan((int)(from - ahead.Start), (int)(to - from)), (int)(offset % CryptomatorFormat.ChunkSize), destination.Span), cancellationToken).ConfigureAwait(false);
            }
            // (that piece was called off meanwhile, not this read: its chunks are fetched here instead)
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
        }
        var length = (int)(to - from);
        var buffer = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var key = withHeader ? null : KeyAsync(file, lease);
            var read = await lease.Session.ReadAtAsync(from, buffer.AsMemory(0, length), cancellationToken, Received).ConfigureAwait(false);
            var skip = 0;
            if (withHeader)
            {
                if (read < CryptomatorFormat.HeaderSize) throw new CryptographicException("The file header is incomplete.");
                key = KeyAsync(file, lease, buffer[..CryptomatorFormat.HeaderSize]);
                skip = CryptomatorFormat.HeaderSize;
            }
            return await DecryptAsync(file, lease, key, fileKey => CryptomatorFormat.DecryptChunks(fileKey, firstChunk, buffer.AsSpan(skip, read - skip),
                (int)(offset % CryptomatorFormat.ChunkSize), destination.Span), cancellationToken).ConfigureAwait(false);
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    // ---------------------------------------------------------------- read-ahead, one window per caller that reads on

    /// <summary>
    /// The stream a read belongs to: the one that expects this offset next (a single sequential caller, or parallel
    /// overlapping readers such as Explorer's 16-way 1 MiB reads within the active window), or a new one (a first read,
    /// a seek, a random read). A new stream holds the opening it was made for until it is dropped.
    /// </summary>
    private (ReadStream Stream, bool Sequential) Claim(FileVersion file, SessionLease lease, long offset, int count)
    {
        var now = DateTime.UtcNow;
        lock (_streams)
        {
            foreach (var idle in _streams.Where(stream => stream.Busy == 0 && now - stream.LastUsed > StreamIdle).ToArray()) Remove(idle);
            // The latest matching stream (single sequential requires exact Next == offset; active parallel callers attach within the window).
            var found = _streams.Where(stream => stream.File == file && (
                    stream.Next == offset
                    || (stream.Busy > 0 && Math.Abs(offset - stream.WindowStart) <= MaxAheadBytes)
                    || (stream.Parallel && offset >= stream.WindowStart && offset <= stream.Next + MaxRequestBytes)))
                .MaxBy(stream => stream.LastUsed);
            if (found is not null)
            {
                if (found.Busy > 0 || _streams.Any(other => other != found && other.File == file && other.Busy > 0))
                    found.Parallel = true;
                if (!found.ReadOn)
                {
                    found.ReadOn = true;
                    while (_streams.Count(stream => stream.ReadOn) > MaxStreams
                        && _streams.Where(stream => stream.ReadOn && stream != found && stream.Busy == 0).MinBy(stream => stream.LastUsed) is { } oldestSeq)
                    {
                        Remove(oldestSeq);
                    }
                }
                if (offset < found.WindowStart) found.WindowStart = offset;
                if (offset + count > found.Next) found.Next = offset + count;
                if (found.Next - found.WindowStart > MaxAheadBytes) found.WindowStart = found.Next - MaxAheadBytes;
                found.LastUsed = now;
                found.Busy++;
                return (found, true);
            }
            // B2 (R3-69): Retain up to MaxIdleStreamsPerFile (2) idle windows on the same file so header+tail probes
            // keep their read-ahead alive, evicting from the 3rd distinct position onwards.
            var sameFileIdle = _streams.Where(stream => stream.File == file && stream.Busy == 0).OrderBy(stream => stream.LastUsed).ToList();
            for (var i = 0; i <= sameFileIdle.Count - MaxIdleStreamsPerFile; i++) Remove(sameFileIdle[i]);
            // Keep single-read (ReadOn == false) streams in their own pool so small-file bursts never evict sequential read-ahead.
            while (_streams.Count(stream => !stream.ReadOn) >= MaxSingleReadStreams
                && _streams.Where(stream => !stream.ReadOn && stream.Busy == 0).MinBy(stream => stream.LastUsed) is { } oldestSingle)
            {
                Remove(oldestSingle);
            }
            var held = lease.TryRetain() ? lease : null;
            var created = new ReadStream(this, file, held) { WindowStart = offset, Next = offset + count, LastUsed = now, Busy = 1 };
            // (an opening closed meanwhile: the stream reads nothing ahead, its read goes through the caller's opening)
            if (held is null) created.Cancel();
            else _streams.Add(created);
            return (created, false);
        }
    }

    /// <summary>
    /// Drops all idle read-ahead streams past <see cref="StreamIdle"/> so their buffered pieces and session leases are
    /// released promptly even when no new reads arrive (B1 / R3-71).
    /// </summary>
    public int DropIdleReadAhead() => DropIdleReadAhead(DateTime.UtcNow);

    internal int DropIdleReadAhead(DateTime now)
    {
        lock (_streams)
        {
            var dropped = 0;
            foreach (var idle in _streams.Where(stream => stream.Busy == 0 && now - stream.LastUsed > StreamIdle).ToArray())
            {
                Remove(idle);
                dropped++;
            }
            return dropped;
        }
    }

    /// <summary>A piece some read-ahead of <paramref name="file"/> fetched or has on its way that holds all of [<paramref name="from"/>, <paramref name="to"/>); null when none.</summary>
    private (Task<(byte[] Data, int Read)> Data, long Start)? Covering(FileVersion file, long from, long to)
    {
        lock (_streams)
            foreach (var stream in _streams)
                if (stream.File == file && stream.Covering(from, to) is { } found) return found;
        return null;
    }

    private void Remove(ReadStream stream)
    {
        _streams.Remove(stream);
        stream.Cancel();
    }

    /// <summary>
    /// A read on the stream failed or was called off. The stream goes with it when the read was the sole active reader
    /// (or a single-reader sequential caller); a read that merely shared a parallel stream with others leaves it to them.
    /// </summary>
    private void DropUnlessShared(ReadStream stream, bool sequential)
    {
        lock (_streams)
            if ((!stream.Parallel && sequential) || stream.Busy <= 1) Remove(stream);
    }

    /// <summary>Streams reading now, and the encrypted bytes they hold or have on their way (for the tests).</summary>
    public (int Streams, long AheadBytes) ReadAheadState()
    {
        lock (_streams) return (_streams.Count, _streams.Sum(stream => stream.AheadBytes));
    }

    /// <summary>
    /// One caller (or parallel overlapping callers on one file) reading on through a file: its next encrypted bytes,
    /// fetched ahead in non-overlapping pieces that start on chunk boundaries, through the opening it holds. The pieces
    /// grow from <see cref="MinRequestBytes"/> to <see cref="MaxRequestBytes"/> while it reads on; what is ahead never
    /// goes past <see cref="MaxAheadBytes"/>. Multiple overlapping readers share pieces and await/decrypt in parallel.
    /// </summary>
    private sealed class ReadStream(NativeVault vault, FileVersion file, SessionLease? lease)
    {
        private const int ParallelRetainedBehindPieces = 2;
        private const long MaxStreamHoldBytes = 32L * 1024 * 1024;
        private sealed record Piece(long Start, long End, Task<(byte[] Data, int Read)> Data, CancellationTokenSource Cancel);

        public readonly FileVersion File = file;
        // Guarded by the vault's stream list.
        public long WindowStart;
        public long Next;
        public DateTime LastUsed;
        public int Busy;
        public bool Parallel;
        public bool ReadOn;

        private readonly List<Piece> _pieces = [];
        private readonly List<long> _activeFroms = [];
        private int _requestChunks;
        private bool _cancelled;

        public long AheadBytes
        {
            get { lock (_pieces) return _pieces.Sum(piece => piece.End - piece.Start); }
        }

        public void Done()
        {
            lock (vault._streams)
            {
                Busy--;
                if (Busy <= 0)
                {
                    Busy = 0;
                    Parallel = false;
                }
            }
        }

        public void Cancel()
        {
            List<Piece> pending;
            lock (_pieces)
            {
                if (_cancelled) return;
                _cancelled = true;
                foreach (var piece in _pieces) piece.Cancel.Cancel();
                pending = [.. _pieces];
                _pieces.Clear();
            }
            // (the opening is let go and each piece's CTS disposed once what was on its way through it has stopped)
            var stopped = pending.Select(piece => (Task)piece.Data).ToArray();
            if (stopped.Length == 0)
            {
                foreach (var piece in pending) piece.Cancel.Dispose();
                lease?.Release();
            }
            else
            {
                _ = Task.WhenAll(stopped).ContinueWith(_ =>
                {
                    foreach (var piece in pending) piece.Cancel.Dispose();
                    lease?.Release();
                }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }

        private int ChunksOf(int bytes) => Math.Max(1, bytes / CryptomatorFormat.ChunkSize);

        /// <summary>A piece of this stream, fetched or on its way, that holds all of [<paramref name="from"/>, <paramref name="to"/>); null when none (or the stream was let go).</summary>
        public (Task<(byte[] Data, int Read)> Data, long Start)? Covering(long from, long to)
        {
            lock (_pieces)
            {
                if (_cancelled) return null;
                foreach (var piece in _pieces)
                    if (piece.Start <= from && piece.End >= to && !piece.Data.IsCanceled && !piece.Data.IsFaulted) return (piece.Data, piece.Start);
                return null;
            }
        }

        private Piece Fetch(long start, long end)
        {
            var cancel = new CancellationTokenSource();
            var data = Task.Run(async () =>
            {
                var buffer = new byte[end - start];
                var read = await lease!.Session.ReadAtAsync(start, buffer, cancel.Token, vault.Received).ConfigureAwait(false);
                return (buffer, read);
            }, cancel.Token);
            // Pieces called off before they are awaited must not raise unobserved errors.
            _ = data.ContinueWith(task => _ = task.Exception, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
            return new Piece(start, end, data, cancel);
        }

        private void InsertPieceLocked(Piece piece)
        {
            var index = _pieces.Count;
            while (index > 0 && _pieces[index - 1].Start > piece.Start) index--;
            _pieces.Insert(index, piece);
        }

        private static bool CoversContiguously(List<Piece> candidates, long from, long to)
        {
            if (candidates.Count == 0 || candidates[0].Start > from || candidates[^1].End < to)
                return false;
            for (var i = 1; i < candidates.Count; i++)
            {
                if (candidates[i].Start > candidates[i - 1].End)
                    return false;
            }
            return true;
        }

        private void FillRangeLocked(long start, long limit, long chunkBytes, bool extendPastLimit, long maxHoldBytes)
        {
            var held = _pieces.Sum(piece => piece.End - piece.Start);
            var pos = start;
            while (pos < limit)
            {
                Piece? next = null;
                foreach (var piece in _pieces)
                {
                    if (piece.End > pos) { next = piece; break; }
                }
                if (next is not null && next.Start <= pos)
                {
                    pos = next.End;
                    continue;
                }
                var ceiling = next is not null ? next.Start : File.CipherSize;
                var target = extendPastLimit
                    ? Math.Min(ceiling, Math.Max(limit, pos + chunkBytes))
                    : Math.Min(ceiling, Math.Min(File.CipherSize, pos + chunkBytes));
                if (target <= pos) break;
                var remainingBudget = maxHoldBytes - held;
                if (remainingBudget <= 0) break;
                if (target - pos > remainingBudget)
                {
                    var aligned = (remainingBudget / CryptomatorFormat.SealedChunkSize) * CryptomatorFormat.SealedChunkSize;
                    if (aligned <= 0)
                    {
                        if (ceiling == File.CipherSize && ceiling - pos <= remainingBudget)
                            target = ceiling;
                        else
                            break;
                    }
                    else
                    {
                        target = pos + aligned;
                    }
                }
                InsertPieceLocked(Fetch(pos, target));
                held += target - pos;
                pos = target;
            }
        }

        /// <summary>A read of the caller's (whose opening, <paramref name="caller"/>, is of the same revision): from what is fetched ahead, else its own chunks.</summary>
        public async Task<(int Read, FileKey Key)> ReadAsync(SessionLease caller, long offset, Memory<byte> destination, CancellationToken cancellationToken)
        {
            var (from, to, firstChunk) = CryptomatorFormat.CiphertextRange(offset, destination.Length, File.CipherSize);
            List<Piece> needed;
            var trackedActive = false;
            lock (_pieces)
            {
                // Let go meanwhile (another read of it failed): this read fetches just its own chunks.
                if (_cancelled || lease is null) needed = [];
                else
                {
                    _activeFroms.Add(from);
                    trackedActive = true;
                    // Drop any previously faulted or cancelled pieces so we never stall on dead tasks.
                    for (var i = _pieces.Count - 1; i >= 0; i--)
                    {
                        var piece = _pieces[i];
                        if (piece.Data.IsCanceled || piece.Data.IsFaulted)
                        {
                            _pieces.RemoveAt(i);
                            if (piece.Data.IsCompleted) piece.Cancel.Dispose();
                        }
                    }

                    var isParallel = Parallel || _activeFroms.Count > 1;
                    // Read on: requests grow.
                    _requestChunks = _requestChunks == 0 ? ChunksOf(MinRequestBytes) : Math.Min(_requestChunks * 2, ChunksOf(MaxRequestBytes));
                    var request = _requestChunks * (long)CryptomatorFormat.SealedChunkSize;

                    if (!isParallel)
                    {
                        // Passed by: dropped. A gap before what is ahead (it was called off, or this read is bigger): start again here.
                        foreach (var passed in _pieces.Where(piece => piece.End <= from).ToArray()) Release(passed);
                        if (_pieces.Count > 0 && _pieces[0].Start > from)
                            foreach (var stale in _pieces.ToArray()) Release(stale);
                    }
                    else
                    {
                        var minKeep = from;
                        foreach (var activeFrom in _activeFroms)
                            if (activeFrom < minKeep) minKeep = activeFrom;
                        // Keep a small tail of completed pieces behind minKeep so out-of-order sibling threads still hit them.
                        var behindCompleted = _pieces.Where(piece => piece.End <= minKeep && piece.Data.IsCompleted).ToArray();
                        var dropCount = behindCompleted.Length - ParallelRetainedBehindPieces;
                        for (var i = 0; i < dropCount; i++)
                        {
                            if (_pieces.Remove(behindCompleted[i]))
                                behindCompleted[i].Cancel.Dispose();
                        }
                    }

                    // Fill what this read needs and is not on its way yet, bounded by MaxStreamHoldBytes so a slow low-offset reader cannot grow memory unboundedly.
                    var heldBytes = _pieces.Sum(piece => piece.End - piece.Start);
                    if (heldBytes < MaxStreamHoldBytes && heldBytes + Math.Max(0L, to - from) <= MaxStreamHoldBytes + MaxRequestBytes)
                    {
                        FillRangeLocked(from, to, request, extendPastLimit: true, maxHoldBytes: MaxStreamHoldBytes + MaxRequestBytes);
                    }
                    var heldAfterNeed = _pieces.Sum(piece => piece.End - piece.Start);
                    var aheadBudget = MaxStreamHoldBytes - heldAfterNeed;
                    if (aheadBudget > 0)
                    {
                        var ahead = Math.Min(Math.Min(MaxAheadBytes, 2 * request), aheadBudget);
                        var aheadLimit = Math.Min(File.CipherSize, to + ahead);
                        FillRangeLocked(to, aheadLimit, request, extendPastLimit: false, maxHoldBytes: MaxStreamHoldBytes);
                    }
                    var candidates = _pieces.Where(piece => piece.Start < to && piece.End > from).ToList();
                    needed = CoversContiguously(candidates, from, to) ? candidates : [];
                }
            }
            try
            {
                if (needed.Count == 0) return await vault.ReadExactAsync(File, caller, offset, destination, cancellationToken).ConfigureAwait(false);
                var key = vault.KeyAsync(File, caller);
                var arrived = new List<(Piece Piece, byte[] Data, int Read)>(needed.Count);
                try
                {
                    foreach (var piece in needed)
                    {
                        var (data, read) = await piece.Data.WaitAsync(cancellationToken).ConfigureAwait(false);
                        arrived.Add((piece, data, read));
                        if (read < piece.End - piece.Start) break;
                    }
                }
                // A piece called off by another read of this stream (not by this read's caller): just this read's own chunks.
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    return await vault.ReadExactAsync(File, caller, offset, destination, cancellationToken).ConfigureAwait(false);
                }
                return await vault.DecryptAsync(File, caller, key, fileKey =>
                {
                    var written = 0;
                    foreach (var (piece, data, read) in arrived)
                    {
                        var at = Math.Max(from, piece.Start);
                        var chunk = (at - CryptomatorFormat.HeaderSize) / CryptomatorFormat.SealedChunkSize;
                        var skip = chunk == firstChunk ? (int)(offset % CryptomatorFormat.ChunkSize) : 0;
                        var available = (int)Math.Min(read - (at - piece.Start), Math.Min(piece.End, to) - at);
                        if (available <= 0) break;
                        written += CryptomatorFormat.DecryptChunks(fileKey, chunk, data.AsSpan((int)(at - piece.Start), available), skip, destination.Span[written..]);
                        if (written >= destination.Length) break;
                    }
                    return written;
                }, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                if (trackedActive)
                {
                    lock (_pieces) _activeFroms.Remove(from);
                }
            }
        }

        private void Release(Piece piece)
        {
            _pieces.Remove(piece);
            if (piece.Data.IsCompleted)
            {
                piece.Cancel.Dispose();
            }
            else
            {
                piece.Cancel.Cancel();
                _ = piece.Data.ContinueWith(_ => piece.Cancel.Dispose(), CancellationToken.None,
                    TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
