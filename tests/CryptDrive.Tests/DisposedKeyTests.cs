using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The security audit's finding crypto/disposed-format-zero-key-writes: once a vault is closed (locked, or its explorer
/// window closed) its keys are wiped, and nothing may ever be encrypted with the wiped (all-zero) keys. Every use after
/// that throws <see cref="ObjectDisposedException"/>; transfers have their own copy of the vault, are called off when it
/// is locked, and run on to the end when only CryptDrive's explorer was closed.
/// </summary>
public sealed class DisposedKeyTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveDisposedKeyTests", Guid.NewGuid().ToString("N"));

    private (string Folder, byte[] Key) NewVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        return (created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password"));
    }

    private static List<string> StoredFiles(string folder) =>
        Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(file => Path.GetRelativePath(folder, file)).Order(StringComparer.Ordinal).ToList();

    /// <summary>No encrypted file in the vault opens with the all-zero key, and its tree for the root has nothing.</summary>
    private static void NothingSealedWithZeros(string folder)
    {
        using var zero = new CryptomatorFormat(new byte[64]);
        Assert.False(Directory.Exists(Path.Combine(folder, zero.DirectoryPath(""))));
        foreach (var file in Directory.EnumerateFiles(Path.Combine(folder, "d"), "*.c9r", SearchOption.AllDirectories))
        {
            var bytes = File.ReadAllBytes(file);
            if (bytes.Length < CryptomatorFormat.HeaderSize) continue;
            Assert.ThrowsAny<CryptographicException>(() => zero.ReadHeader(bytes));
        }
    }

    [Fact]
    public async Task ADisposedFormatRefusesEveryUseOfItsKeys()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        var format = new CryptomatorFormat(key);
        var name = format.EncryptName("a.txt", "");
        using var sealedFile = new MemoryStream();
        await format.EncryptAsync(new MemoryStream([1, 2, 3]), sealedFile);
        var bytes = sealedFile.ToArray();

        format.Dispose();

        Assert.True(format.IsDisposed);
        Assert.Throws<ObjectDisposedException>(() => format.DirectoryPath(""));
        Assert.Throws<ObjectDisposedException>(() => format.EncryptName("b.txt", ""));
        Assert.Throws<ObjectDisposedException>(() => format.DecryptName(name, ""));
        Assert.Throws<ObjectDisposedException>(() => format.ReadHeader(bytes));
        Assert.Throws<ObjectDisposedException>(() => format.OpenHeader(bytes));
        var output = new MemoryStream();
        await Assert.ThrowsAsync<ObjectDisposedException>(() => format.EncryptAsync(new MemoryStream("secret"u8.ToArray()), output));
        Assert.Equal(0, output.Length);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => format.DecryptAsync(new MemoryStream(bytes), new MemoryStream()));
        // (disposing again is harmless)
        format.Dispose();
    }

    [Fact]
    public async Task KeysWipedWhileAFileIsEncryptedStopItWithoutSealingAnythingWithZeros()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        var format = new CryptomatorFormat(key);
        var output = new MemoryStream();
        // The vault is locked while the file's first bytes are read.
        var source = new CallbackStream(new MemoryStream(RandomNumberGenerator.GetBytes(3 * CryptomatorFormat.ChunkSize)), format.Dispose);

        await Assert.ThrowsAsync<ObjectDisposedException>(() => format.EncryptAsync(source, output));

        // What was written before is sealed with the real key, never with zeros.
        var header = output.ToArray()[..CryptomatorFormat.HeaderSize];
        using (var real = new CryptomatorFormat(key)) real.ReadHeader(header);
        using (var zero = new CryptomatorFormat(new byte[64])) Assert.ThrowsAny<CryptographicException>(() => zero.ReadHeader(header));
        Assert.True(output.Length < CryptomatorFormat.CiphertextSize(3 * CryptomatorFormat.ChunkSize));
    }

    [Fact]
    public async Task ADisposedVaultWritesNothing()
    {
        var (folder, key) = NewVault();
        var vault = new NativeVault(folder, key);
        await vault.WriteAsync("before.txt", new MemoryStream([1]));
        var before = StoredFiles(folder);

        vault.Dispose();

        Assert.True(vault.IsDisposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.WriteAsync("a.txt", new MemoryStream("secret"u8.ToArray())));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.CreateDirectoryAsync("folder"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.ListAsync(""));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.FindAsync("before.txt"));
        var fileSystem = new NativeVaultFileSystem("id", "vault", vault);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fileSystem.CreateFolderAsync("a/b"));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fileSystem.WriteAsync("c.txt", new MemorySource("c.txt", [1, 2])));
        Assert.Equal(before, StoredFiles(folder));
        NothingSealedWithZeros(folder);
    }

    /// <summary>
    /// The read path refuses a closed vault too (run-2's improvement 1): ranges and sizes throw, and closing the vault wipes
    /// the file keys it cached for reads in ranges.
    /// </summary>
    [Fact]
    public async Task ADisposedVaultReadsNothing()
    {
        var (folder, key) = NewVault();
        var vault = new NativeVault(folder, key);
        await vault.WriteAsync("a.txt", new MemoryStream("secret"u8.ToArray()));
        var buffer = new byte[16];
        Assert.Equal(6, await vault.ReadRangeAsync("a.txt", 0, buffer));

        vault.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.ReadRangeAsync("a.txt", 0, buffer));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.CleartextSizeAsync("a.txt"));
    }

    /// <summary>
    /// A truncated or damaged encrypted file (listed as 0 bytes) is never opened as an empty file: "PCへ保存" and opening
    /// it fail instead of writing an empty file as if it were the file (run-2's improvement 4).
    /// </summary>
    [Fact]
    public async Task ADamagedFileIsNeverReadAsAnEmptyFile()
    {
        var (folder, key) = NewVault();
        using var vault = new NativeVault(folder, key);
        await vault.WriteAsync("a.txt", new MemoryStream(RandomNumberGenerator.GetBytes(1000)));
        await vault.WriteAsync("empty.txt", new MemoryStream());
        var fileSystem = new NativeVaultFileSystem("id", "vault", vault);
        // (an intact empty file still reads as empty)
        await using (var empty = await fileSystem.OpenReadAsync("empty.txt"))
            Assert.Equal(0, await empty.ReadAsync(new byte[8]));
        var cipher = Directory.EnumerateFiles(Path.Combine(folder, "d"), "*.c9r", SearchOption.AllDirectories).Single(file => new FileInfo(file).Length > CryptomatorFormat.HeaderSize);
        using (var stream = new FileStream(cipher, FileMode.Open)) stream.SetLength(30);

        Assert.Equal(0, (await vault.FindAsync("a.txt"))!.Size);
        await Assert.ThrowsAsync<CryptographicException>(() => fileSystem.OpenReadAsync("a.txt"));
    }

    [Fact]
    public async Task LockingAVaultDuringAnUploadCallsItOffBeforeTheNextFile()
    {
        var (folder, key) = NewVault();
        var dispatcher = StartDispatcher();
        try
        {
            var queue = dispatcher.Invoke(() => new TransferQueue(dispatcher));
            // CryptDrive's explorer's own copy of the vault, and the one the upload has for itself.
            var window = new NativeVaultFileSystem("vault-1", "vault", new NativeVault(folder, key.ToArray()));
            var own = new NativeVaultFileSystem("vault-1", "vault", new NativeVault(folder, key.ToArray()));
            TransferJob? job = null;
            var second = new MemorySource("2.txt", "second"u8.ToArray(), () =>
            {
                // The vault is locked while the second file is about to be sent: its transfers are called off, and the
                // explorer's copy is closed (its keys wiped).
                _ = queue.CancelVaultAsync("vault-1");
                SpinWait.SpinUntil(() => job!.Token.IsCancellationRequested, TimeSpan.FromSeconds(10));
                window.DisposeAsync().AsTask().GetAwaiter().GetResult();
            });
            ITransferSource[] sources = [new MemorySource("1.txt", "first"u8.ToArray()), second, new MemorySource("3.txt", "third"u8.ToArray())];
            job = dispatcher.Invoke(() =>
                queue.Upload(own, sources, "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false, owned: own));

            await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(TransferState.Canceled, job.State);
            // The upload's own copy was closed (its keys wiped) once it wrote no more.
            Assert.True(own.Vault.IsDisposed);
            using var check = new NativeVault(folder, key.ToArray());
            Assert.Equal(["1.txt"], (await check.ListAsync("")).Select(entry => entry.Name));
            using (var first = new MemoryStream())
            {
                await check.ReadAsync("1.txt", first);
                Assert.Equal("first", Encoding.UTF8.GetString(first.ToArray()));
            }
            NothingSealedWithZeros(folder);
        }
        finally { dispatcher.InvokeShutdown(); }
    }

    [Fact]
    public async Task ClosingTheExplorerLeavesAnUploadToFinishWithTheVaultsOwnKey()
    {
        var (folder, key) = NewVault();
        var dispatcher = StartDispatcher();
        try
        {
            var queue = dispatcher.Invoke(() => new TransferQueue(dispatcher));
            var window = new NativeVaultFileSystem("vault-2", "vault", new NativeVault(folder, key.ToArray()));
            var own = new NativeVaultFileSystem("vault-2", "vault", new NativeVault(folder, key.ToArray()));
            var second = new MemorySource("2.txt", "second"u8.ToArray(),
                // The explorer is closed while the upload goes on (the vault stays unlocked).
                () => window.DisposeAsync().AsTask().GetAwaiter().GetResult());
            ITransferSource[] sources = [new MemorySource("1.txt", "first"u8.ToArray()), second, new MemorySource("3.txt", "third"u8.ToArray())];
            var job = dispatcher.Invoke(() =>
                queue.Upload(own, sources, "写真", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false, owned: own));

            await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(TransferState.Completed, job.State);
            Assert.True(window.Vault.IsDisposed);
            Assert.True(own.Vault.IsDisposed);
            using var check = new NativeVault(folder, key.ToArray());
            Assert.Equal(["1.txt", "2.txt", "3.txt"], (await check.ListAsync("写真")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
            foreach (var (name, text) in new[] { ("1.txt", "first"), ("2.txt", "second"), ("3.txt", "third") })
            {
                using var read = new MemoryStream();
                await check.ReadAsync("写真/" + name, read);
                Assert.Equal(text, Encoding.UTF8.GetString(read.ToArray()));
            }
            NothingSealedWithZeros(folder);
        }
        finally { dispatcher.InvokeShutdown(); }
    }

    [Fact]
    public async Task ATransferCalledOffBeforeItStartsStillClosesWhatItOwns()
    {
        var (folder, key) = NewVault();
        var dispatcher = StartDispatcher();
        try
        {
            var queue = dispatcher.Invoke(() => new TransferQueue(dispatcher));
            var gate = new TaskCompletionSource();
            // A first transfer holds the queue (one runs at a time) until the second has been called off.
            var blocker = dispatcher.Invoke(() => queue.Enqueue(new TransferJob("blocker", "", async (_, token) => await gate.Task.WaitAsync(token), "other")));
            var own = new NativeVaultFileSystem("vault-3", "vault", new NativeVault(folder, key.ToArray()));
            var job = dispatcher.Invoke(() => queue.Upload(own, [new MemorySource("a.txt", [1])], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false, owned: own));

            await queue.CancelVaultAsync("vault-3").WaitAsync(TimeSpan.FromSeconds(30));
            gate.SetResult();
            await blocker.Finished.WaitAsync(TimeSpan.FromSeconds(30));

            Assert.Equal(TransferState.Canceled, job.State);
            Assert.Equal(TransferState.Completed, blocker.State);
            Assert.True(own.Vault.IsDisposed);
        }
        finally { dispatcher.InvokeShutdown(); }
    }

    [Fact]
    public void LockingAVaultTellsItsTransfersFirst()
    {
        var vault = new VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], Name = "locking", EncryptedFolder = Path.Combine(_root, "none") };
        var told = new List<string>();
        Action<string> locking = id => told.Add(id);
        NativeUnlock.Locking += locking;
        try { NativeUnlock.Lock(vault); }
        finally { NativeUnlock.Locking -= locking; }
        Assert.Contains(vault.Id, told);
    }

    private static Dispatcher StartDispatcher()
    {
        Dispatcher? dispatcher = null;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return dispatcher!;
    }

    /// <summary>A file to upload, in memory; <paramref name="opening"/> runs when it is opened to be sent.</summary>
    private sealed class MemorySource(string name, byte[] content, Action? opening = null) : ITransferSource
    {
        public string Name => name;
        public bool IsDirectory => false;
        public long Length => content.Length;
        public DateTime? ModifiedUtc => null;
        public string? LocalPath => null;

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
        {
            opening?.Invoke();
            return Task.FromResult<Stream>(new MemoryStream(content));
        }

        public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ITransferSource>>([]);
    }

    /// <summary>A stream that runs <paramref name="first"/> when it is first read.</summary>
    private sealed class CallbackStream(Stream inner, Action first) : Stream
    {
        private bool _called;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => inner.Length;
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() { }

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (!_called) { _called = true; first(); }
            return inner.Read(buffer, offset, count);
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_called) { _called = true; first(); }
            return inner.ReadAsync(buffer, cancellationToken);
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
