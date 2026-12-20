using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The read path for ranges (docs/streaming-format-evaluation.md, 5-1): what is fetched from the storage for what is
/// read. The storage is a vault folder on this PC that counts the requests and bytes, and can be made slow.
/// </summary>
public sealed class ReadPathTests : IDisposable
{
    private const int M = 1024 * 1024;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveReadPathTests", Guid.NewGuid().ToString("N"));
    private readonly string _folder;
    private readonly byte[] _key;
    private readonly Dictionary<string, byte[]> _files = [];

    public ReadPathTests()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        _folder = created.Folder;
        _key = VaultKeys.UnlockWithPassword(_folder, "password");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    /// <summary>A storage that counts what is read from it, and can take a while for each request (as Google does).</summary>
    private sealed class CountingStorage(IVaultStorage inner) : IVaultStorage
    {
        public long Requests, Bytes, Cancelled;
        public TimeSpan Delay;

        public string Location => inner.Location;
        public bool IsRemote => true;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();

        // (read as a cloud file is: one request per range, by id, with a revision of lasting content)
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            TestReadSessions.FolderFile(inner.Location, path, expectedRevision, async (offset, destination, token, now) =>
            {
                Interlocked.Increment(ref Requests);
                try { if (Delay > TimeSpan.Zero) await Task.Delay(Delay, token); }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref Cancelled);
                    throw;
                }
                var read = await now();
                Interlocked.Add(ref Bytes, read);
                return read;
            });

        public void Reset()
        {
            Interlocked.Exchange(ref Requests, 0);
            Interlocked.Exchange(ref Bytes, 0);
            Interlocked.Exchange(ref Cancelled, 0);
        }
    }

    private (NativeVault Vault, CountingStorage Storage) Open()
    {
        var storage = new CountingStorage(new LocalVaultStorage(_folder));
        return (new NativeVault(storage, _key), storage);
    }

    private async Task Put(NativeVault vault, string path, int size, int seed)
    {
        var content = new byte[size];
        new Random(seed).NextBytes(content);
        await vault.WriteAsync(path, new MemoryStream(content));
        _files[path] = content;
    }

    private static long Cipher(int size) => CryptomatorFormat.CiphertextSize(size);

    [Fact]
    public async Task Ranges_ReadBackExactly()
    {
        var (vault, _) = Open();
        using var _ = vault;
        await Put(vault, "a.bin", 5 * M + 12_345, 1);
        await Put(vault, "empty.bin", 0, 2);
        await Put(vault, "one-chunk.bin", 1000, 3);
        var content = _files["a.bin"];
        var random = new Random(4);
        var offsets = new List<(long, int)> { (0, 1), (0, 68), (32 * 1024 - 1, 2), (32 * 1024, 32 * 1024), (content.Length - 1, 10), (content.Length - 100, 100), (content.Length, 10) };
        for (var i = 0; i < 60; i++) offsets.Add((random.NextInt64(content.Length), random.Next(1, 300_000)));
        foreach (var (offset, length) in offsets)
        {
            var expected = content.AsSpan((int)Math.Min(offset, content.Length), (int)Math.Max(0, Math.Min(length, content.Length - offset))).ToArray();
            var back = new byte[length];
            Assert.Equal(expected.Length, await vault.ReadRangeAsync("a.bin", offset, back));
            Assert.Equal(expected, back[..expected.Length]);
        }
        // Read on in odd sizes, through the read-ahead.
        var whole = new MemoryStream();
        var piece = new byte[100_003];
        for (long at = 0; ; )
        {
            var read = await vault.ReadRangeAsync("a.bin", at, piece);
            if (read == 0) break;
            whole.Write(piece, 0, read);
            at += read;
        }
        Assert.Equal(content, whole.ToArray());
        Assert.Equal(0, await vault.ReadRangeAsync("empty.bin", 0, new byte[10]));
        var small = new byte[2000];
        Assert.Equal(1000, await vault.ReadRangeAsync("one-chunk.bin", 0, small));
        Assert.Equal(_files["one-chunk.bin"], small[..1000]);
    }

    /// <summary>
    /// Round 9 measured the shared 4 MiB block cache pushing out what other readers had fetched (24–78 times the file
    /// fetched). Now each byte is fetched once, however many read at the same time. (Many blocks of one file read at
    /// the same time: see the Google Drive test below, where the storage takes time to answer as Google does.)
    /// </summary>
    [Fact]
    public async Task ReadersSideBySide_DoNotPushEachOthersDataOut()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        const int Size = 12 * M;
        for (var i = 0; i < 4; i++) await Put(vault, $"f{i}.bin", Size, 10 + i);
        storage.Reset();
        // Four players reading on, 1 MiB at a time, side by side.
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            var piece = new byte[M];
            for (long at = 0; at < Size; at += M)
            {
                Assert.Equal(M, await vault.ReadRangeAsync($"f{i}.bin", at, piece));
                Assert.Equal(_files[$"f{i}.bin"].AsSpan((int)at, M).ToArray(), piece);
            }
        })));
        Assert.True(storage.Bytes <= 4 * Cipher(Size) * 1.01, $"fetched {storage.Bytes} bytes for {4 * Cipher(Size)} encrypted");
    }

    /// <summary>
    /// A caller reading 1 MiB after 1 MiB (Windows hydrating a file, a video served to Jellyfin) gets its next bytes
    /// fetched ahead in growing requests: round 9's prototype without read-ahead fell from 72 to 20 MB/s here.
    /// </summary>
    [Fact]
    public async Task ReadingOnInOneMiBPieces_IsFetchedAheadInGrowingRequests()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        const int Size = 32 * M;
        await Put(vault, "movie.bin", Size, 20);
        storage.Delay = TimeSpan.FromMilliseconds(20);
        storage.Reset();
        var piece = new byte[M];
        var sawAhead = false;
        for (long at = 0; at < Size; at += M)
        {
            Assert.Equal(M, await vault.ReadRangeAsync("movie.bin", at, piece));
            Assert.Equal(_files["movie.bin"].AsSpan((int)at, M).ToArray(), piece);
            if (at == 8 * M) sawAhead = vault.ReadAheadState().AheadBytes >= 4 * M;
        }
        Assert.True(sawAhead, "nothing was being fetched ahead while reading on");
        // 1, 2, 4, 8, 8, 8... MiB: far fewer requests than reads (32), each byte once.
        Assert.True(storage.Requests <= 10, $"{storage.Requests} requests");
        Assert.True(storage.Bytes <= Cipher(Size) + CryptomatorFormat.HeaderSize, $"fetched {storage.Bytes} bytes for {Cipher(Size)} encrypted");
    }

    /// <summary>
    /// B2 (R3-69): A first seek retains up to 2 idle read-ahead windows on the same file (so header+tail probes do not
    /// discard the active sequential window), and a seek to a 3rd distinct position drops the oldest window's read-ahead.
    /// </summary>
    [Fact]
    public async Task ASeek_CallsOffTheReadAheadOfTheOldPosition()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        await Put(vault, "movie.bin", 32 * M, 30);
        storage.Delay = TimeSpan.FromMilliseconds(300);
        var piece = new byte[M];
        for (long at = 0; at < 3 * M; at += M) await vault.ReadRangeAsync("movie.bin", at, piece);
        Assert.True(vault.ReadAheadState().AheadBytes > 0);
        storage.Reset();

        // 1st seek (2nd window): old position's idle window is retained (up to 2 idle windows per file).
        Assert.Equal(M, await vault.ReadRangeAsync("movie.bin", 20 * M, piece));
        Assert.Equal(_files["movie.bin"].AsSpan(20 * M, M).ToArray(), piece);
        var (streamsAfterFirstSeek, aheadAfterFirstSeek) = vault.ReadAheadState();
        Assert.Equal(2, streamsAfterFirstSeek);
        Assert.True(aheadAfterFirstSeek > 0, "first seek should keep the old window alive as the 2nd slot");

        // 2nd seek (3rd window): the oldest window (0..3 MiB) is now evicted so at most 2 windows remain per file.
        storage.Reset();
        Assert.Equal(M, await vault.ReadRangeAsync("movie.bin", 25 * M, piece));
        Assert.Equal(_files["movie.bin"].AsSpan(25 * M, M).ToArray(), piece);
        var (streamsAfterSecondSeek, aheadAfterSecondSeek) = vault.ReadAheadState();
        Assert.Equal(2, streamsAfterSecondSeek);
        Assert.Equal(0, aheadAfterSecondSeek);
        Assert.True(storage.Bytes <= M + 2 * CryptomatorFormat.SealedChunkSize, $"fetched {storage.Bytes}");
    }

    /// <summary>B1 (R3-71): Periodic <see cref="NativeVault.DropIdleReadAhead"/> releases idle read-ahead buffers past <c>StreamIdle</c>.</summary>
    [Fact]
    public async Task DropIdleReadAhead_ReleasesStreamsPastIdleTimeout()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        await Put(vault, "movie.bin", 16 * M, 31);
        storage.Delay = TimeSpan.FromMilliseconds(10);
        var piece = new byte[M];
        for (long at = 0; at < 3 * M; at += M) await vault.ReadRangeAsync("movie.bin", at, piece);
        Assert.True(vault.ReadAheadState().Streams >= 1);
        Assert.True(vault.ReadAheadState().AheadBytes > 0);

        // Not idle yet -> kept.
        Assert.Equal(0, vault.DropIdleReadAhead(DateTime.UtcNow));
        Assert.True(vault.ReadAheadState().Streams >= 1);

        // Past 20s idle -> dropped and buffers released.
        Assert.True(vault.DropIdleReadAhead(DateTime.UtcNow + TimeSpan.FromSeconds(25)) >= 1);
        Assert.Equal((0, 0L), vault.ReadAheadState());
    }

    /// <summary>
    /// B2 (R3-69): Single-read (<c>ReadOn == false</c>) small files use a separate 32-slot pool and never evict active
    /// sequential (<c>ReadOn == true</c>, 8-slot) read-ahead streams.
    /// </summary>
    [Fact]
    public async Task SingleSmallFileReads_DoNotEvictSequentialReadAheadStream()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        await Put(vault, "movie.bin", 16 * M, 32);
        for (var i = 0; i < 40; i++)
            await Put(vault, $"thumb-{i:D2}.bin", 8192, 100 + i);

        var piece = new byte[M];
        // Build a sequential ReadOn stream on movie.bin (2+ consecutive reads).
        for (long at = 0; at < 3 * M; at += M) await vault.ReadRangeAsync("movie.bin", at, piece);
        var aheadBefore = vault.ReadAheadState().AheadBytes;
        Assert.True(aheadBefore > 0);

        // Open 40 small files with single reads each (> MaxStreams=8 and > MaxSingleReadStreams=32).
        var small = new byte[4096];
        for (var i = 0; i < 40; i++)
            Assert.Equal(small.Length, await vault.ReadRangeAsync($"thumb-{i:D2}.bin", 0, small));

        // movie.bin's sequential read-ahead must STILL be alive (not evicted by the 40 single reads).
        var (streams, aheadAfter) = vault.ReadAheadState();
        Assert.True(aheadAfter >= aheadBefore, $"expected sequential read-ahead >= {aheadBefore}, got {aheadAfter}");
        Assert.True(streams <= 33, $"expected <= 32 single-read + 1 sequential stream, got {streams}");
    }

    /// <summary>
    /// The same through Google Drive's API (a fake one over the vault folder), where round 9 found the shared block
    /// cache: sixteen 1 MiB ranges of one file at a time (the online-only folder's way) and four readers side by side
    /// must not fetch the file again and again.
    /// </summary>
    [Fact]
    public async Task OverGoogleDrive_ParallelAndSideBySideReads_FetchEachByteAboutOnce()
    {
        const int Size = 24 * M;
        {
            var (writer, _) = Open();
            using var _w = writer;
            for (var i = 0; i < 4; i++) await Put(writer, $"f{i}.bin", Size, 80 + i);
        }
        var drive = new FolderDrive(_folder) { FirstByte = TimeSpan.FromMilliseconds(5) };
        using var vault = new NativeVault(new DriveVaultStorage(drive.Api(), FolderDrive.RootId), _key);
        vault.List("");
        drive.ResetCounts();
        await Parallel.ForEachAsync(Enumerable.Range(0, Size / M), new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (block, token) =>
        {
            var piece = new byte[M];
            Assert.Equal(M, await vault.ReadRangeAsync("f0.bin", block * (long)M, piece, token));
            Assert.Equal(_files["f0.bin"].AsSpan(block * M, M).ToArray(), piece);
        });
        // What was fetched ahead and is still on its way counts too.
        await Task.Delay(500);
        var parallel = (double)drive.MediaBytes / Cipher(Size);
        drive.ResetCounts();
        await Task.WhenAll(Enumerable.Range(0, 4).Select(i => Task.Run(async () =>
        {
            var piece = new byte[128 * 1024];
            for (long at = 0; at < Size; at += piece.Length)
            {
                Assert.Equal(piece.Length, await vault.ReadRangeAsync($"f{i}.bin", at, piece));
                Assert.Equal(_files[$"f{i}.bin"].AsSpan((int)at, piece.Length).ToArray(), piece);
            }
        })));
        await Task.Delay(500);
        var sideBySide = (double)drive.MediaBytes / (4 * Cipher(Size));
        Console.WriteLine($"over Google Drive: parallel ranges {parallel:0.000}x, side-by-side readers {sideBySide:0.000}x");
        Assert.True(parallel <= 1.05, $"parallel ranges fetched {parallel:0.00} times the file");
        Assert.True(sideBySide <= 1.05, $"side-by-side readers fetched {sideBySide:0.00} times their files");
    }

    /// <summary>A caller that gives up (a player that closed the connection) takes its read-ahead along.</summary>
    [Fact]
    public async Task ACallerThatGivesUp_TakesItsReadAheadAlong()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        await Put(vault, "movie.bin", 16 * M, 40);
        var piece = new byte[M];
        await vault.ReadRangeAsync("movie.bin", 0, piece);
        storage.Delay = TimeSpan.FromSeconds(5);
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.ReadRangeAsync("movie.bin", M, piece, cancel.Token));
        Assert.Equal((0, 0L), vault.ReadAheadState());
        Assert.True(storage.Cancelled >= 1);
    }

    /// <summary>Round 9: a 4 KiB read fetched 10–20 MiB. Now it fetches its chunk (two when it straddles them).</summary>
    [Fact]
    public async Task RandomSmallReads_FetchOnlyTheirChunks()
    {
        var (vault, storage) = Open();
        using var _ = vault;
        const int Size = 64 * M;
        await Put(vault, "big.bin", Size, 50);
        storage.Reset();
        var random = new Random(51);
        var small = new byte[4096];
        const int Reads = 40;
        for (var i = 0; i < Reads; i++)
        {
            var at = random.NextInt64(Size - small.Length);
            Assert.Equal(small.Length, await vault.ReadRangeAsync("big.bin", at, small));
            Assert.Equal(_files["big.bin"].AsSpan((int)at, small.Length).ToArray(), small);
        }
        Assert.True(storage.Bytes <= Reads * 2L * CryptomatorFormat.SealedChunkSize + CryptomatorFormat.HeaderSize, $"fetched {storage.Bytes} bytes for {Reads} reads of 4 KiB");
        // The header was fetched once, not with every read.
        Assert.True(storage.Requests <= Reads + 1, $"{storage.Requests} requests");
    }

    [Fact]
    public async Task AChangedFile_IsReadWithItsNewHeader()
    {
        var (vault, _) = Open();
        using var _v = vault;
        await Put(vault, "doc.bin", 3 * M, 60);
        var piece = new byte[1000];
        await vault.ReadRangeAsync("doc.bin", 100, piece);
        Assert.Equal(_files["doc.bin"].AsSpan(100, 1000).ToArray(), piece);
        await Put(vault, "doc.bin", 2 * M + 7, 61);
        Assert.Equal(1000, await vault.ReadRangeAsync("doc.bin", 100, piece));
        Assert.Equal(_files["doc.bin"].AsSpan(100, 1000).ToArray(), piece);
        Assert.Equal(1000, await vault.ReadRangeAsync("doc.bin", 2 * M - 993, piece));
        Assert.Equal(_files["doc.bin"].AsSpan(2 * M - 993, 1000).ToArray(), piece);
        // Moved: found at its new place, not at the old.
        vault.Move("doc.bin", "moved.bin");
        Assert.Equal(1000, await vault.ReadRangeAsync("moved.bin", 100, piece));
        await Assert.ThrowsAsync<FileNotFoundException>(() => vault.ReadRangeAsync("doc.bin", 100, piece));
    }

    [Fact]
    public async Task ATamperedChunk_IsNotReadAsIfItWereFine()
    {
        var (vault, _) = Open();
        using var _v = vault;
        await Put(vault, "doc.bin", 300_000, 70);
        var cipher = Path.Combine(_folder, vault.CiphertextFile("doc.bin")!);
        var bytes = await File.ReadAllBytesAsync(cipher);
        bytes[CryptomatorFormat.ChunkStart(2) + 40] ^= 1;
        await File.WriteAllBytesAsync(cipher, bytes);
        File.SetLastWriteTimeUtc(cipher, DateTime.UtcNow.AddMinutes(1));
        var piece = new byte[1000];
        Assert.Equal(1000, await vault.ReadRangeAsync("doc.bin", 0, piece)); // chunk 0 is intact
        await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.ReadRangeAsync("doc.bin", 2 * 32 * 1024 + 5, piece));
        // Reading on into the tampered chunk fails too (through the read-ahead).
        var whole = new byte[300_000];
        await Assert.ThrowsAnyAsync<CryptographicException>(() => vault.ReadAsync("doc.bin", new MemoryStream(whole)));
    }
}
