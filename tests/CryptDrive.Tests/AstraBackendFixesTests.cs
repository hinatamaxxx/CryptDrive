using System.Net;
using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

public sealed class AstraBackendFixesTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private DriveVaultStorage Storage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "page") };

    [Fact]
    public async Task Short_write_does_not_replace_the_original()
    {
        using var storage = new LocalVaultStorage(_root);
        storage.WriteAllBytes("file", [1]);
        await Assert.ThrowsAsync<IOException>(() => storage.WriteAsync("file", 2, null,
            output => output.WriteAsync(new byte[] { 2 }).AsTask(), CancellationToken.None));
        Assert.Equal(new byte[] { 1 }, storage.ReadAllBytes("file"));
        Assert.Single(Directory.GetFiles(_root));
    }

    [Fact]
    public void Folder_move_preserves_the_pending_copy_after_reload()
    {
        var path = Path.Combine(_root, "sync");
        using (var state = new SyncState(path, "vault"))
        {
            state.SetCopy("old/doc", new KeptCopy("old/local", "abc", 3));
            state.Move("old", "new", flushNow: true);
        }
        using var again = new SyncState(path, "vault");
        Assert.True(again.TryGetCopy("new/doc", out var copy));
        Assert.Equal("new/local", copy.Path);
    }

    [Fact]
    public async Task Stale_upload_and_rename_preserve_both_files()
    {
        using var vault = new NativeVault(_root, RandomNumberGenerator.GetBytes(64));
        await using var backend = new NativeVaultBackend(vault);
        await backend.PutFileAsync("source", new MemoryStream([1]));
        await backend.PutFileAsync("target", new MemoryStream([2]));
        var expected = Assert.IsType<VaultEntry>(await backend.CurrentFileAsync("target"));
        await backend.PutFileAsync("target", new MemoryStream([3, 4]));
        await Assert.ThrowsAsync<StorageConflictException>(() => backend.PutVersionAsync("target", new MemoryStream([5]), expected));
        Assert.False(await backend.ReplaceAsync("source", "target", expected.Revision!));
        Assert.NotNull(await backend.CurrentFileAsync("source"));
        using var read = new MemoryStream();
        await backend.ReadFileAsync("target", read);
        Assert.Equal(new byte[] { 3, 4 }, read.ToArray());
        var now = Assert.IsType<VaultEntry>(await backend.CurrentFileAsync("target"));
        Assert.True(await backend.ReplaceAsync("source", "target", now.Revision!));
        Assert.Null(await backend.CurrentFileAsync("source"));
        Assert.Equal(1, (await backend.CurrentFileAsync("target"))!.PlaintextSize);
    }

    [Fact]
    public async Task Directory_over_the_depth_limit_is_rejected_before_creating_parents()
    {
        using var vault = new NativeVault(_root, RandomNumberGenerator.GetBytes(64));
        var path = string.Join('/', Enumerable.Repeat("a", NativeVault.MaxDepth + 1));
        await Assert.ThrowsAsync<PathTooLongException>(() => vault.EnsureDirectoryAsync(path));
        Assert.Null(await vault.DirectoryIdAsync("a"));
    }

    [Fact]
    public async Task Unconfirmed_upload_is_not_indexed_as_synced()
    {
        using var drive = new MemoryDrive { OmitChecksums = true };
        await using var backend = new NativeVaultBackend(new NativeVault(Storage(drive), RandomNumberGenerator.GetBytes(64)));
        await Assert.ThrowsAsync<IOException>(() => backend.PutFileAsync("doc", new MemoryStream([1])));
        Assert.Empty(backend.Index.Entries);
    }

    [Fact]
    public async Task Unpinned_read_checks_the_version_after_the_range()
    {
        using var drive = new MemoryDrive { OmitRevisions = true };
        var item = drive.Add(MemoryDrive.RootId, "doc", false, [1]);
        using var storage = Storage(drive);
        var expected = (await storage.FindAsync("doc"))!.Version;
        Assert.NotNull(expected);
        await using var session = await storage.OpenReadSessionAsync("doc", expected, CancellationToken.None);
        drive.Overwrite(item.Id, [2]);
        await Assert.ThrowsAsync<StorageFileChangedException>(() => session.ReadAtAsync(0, new byte[1], CancellationToken.None).AsTask());
    }

    [Fact]
    public async Task Unauthorized_overwrite_revalidates_before_replay()
    {
        using var drive = new MemoryDrive();
        var item = drive.Add(MemoryDrive.RootId, "doc", false, [1]);
        var patches = 0;
        drive.Intercept = (request, _, _) => request.Method == HttpMethod.Patch && ++patches == 1
            ? new HttpResponseMessage(HttpStatusCode.Unauthorized) : null;
        var api = new DriveApi(_ => Task.FromResult("token"), drive, _ => { });
        await Assert.ThrowsAsync<StorageConflictException>(() => api.UploadAsync(MemoryDrive.RootId, "doc", 1, null,
            output => output.WriteAsync(new byte[] { 2 }).AsTask(), CancellationToken.None, item.Id, _ => throw new StorageConflictException("doc")));
        Assert.Equal(1, patches);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Duplicate_is_kept_if_upload_is_unconfirmed_or_the_copy_changed(bool unconfirmed)
    {
        using var drive = new MemoryDrive();
        var copy = drive.Add(MemoryDrive.RootId, "doc", false, [1], DateTime.UtcNow.AddDays(-1));
        var primary = drive.Add(MemoryDrive.RootId, "doc", false, [1]);
        using var storage = Storage(drive);
        drive.Intercept = (request, id, _) =>
        {
            if (request.Method == HttpMethod.Patch && id == primary.Id)
            {
                if (unconfirmed) drive.OmitChecksums = true;
                else drive.Overwrite(copy.Id, [3]);
            }
            return null;
        };
        var result = await storage.WriteConfirmedAsync("doc", 1, null,
            output => output.WriteAsync(new byte[] { 2 }).AsTask(), CancellationToken.None);
        Assert.Equal(unconfirmed, result is null);
        Assert.Equal(new byte[] { 2 }, primary.Content);
        Assert.False(copy.Trashed);
    }

    [Fact]
    public async Task Case_collisions_use_the_first_entry_but_exact_paths_still_resolve()
    {
        using var vault = new NativeVault(_root, RandomNumberGenerator.GetBytes(64));
        await using var backend = new NativeVaultBackend(vault);
        await vault.WriteAsync("a", new MemoryStream([1]));
        await vault.WriteAsync("A", new MemoryStream([2, 3]));
        var children = await backend.ListChildrenAsync("");
        Assert.Equal(2, children.Count);
        Assert.Equal(children[0], backend.Index.Entries["a"]);
        Assert.Equal(1, (await backend.CurrentFileAsync("a"))!.PlaintextSize);
        Assert.Equal(2, (await backend.CurrentFileAsync("A"))!.PlaintextSize);
    }

    [Fact]
    public void Concurrent_password_change_survives_failed_verification()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N"));
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "token") };
        var raw = RandomNumberGenerator.GetBytes(64);
        byte[] Wrapped(string password) => System.Text.Encoding.UTF8.GetBytes(
            CryptomatorVaultCreator.MasterkeyFile(password, raw[..32], raw[32..], RandomNumberGenerator.GetBytes(8)));
        var item = drive.Add(MemoryDrive.RootId, VaultKeys.MasterkeyFile, false, Wrapped("old-password"));
        var concurrent = Wrapped("another-password");
        VaultStorage.Register(storage);
        drive.Intercept = (request, id, _) =>
        {
            if (id == item.Id && request.Method == HttpMethod.Get && item.Version == 2)
                drive.Overwrite(id, concurrent);
            return null;
        };
        Assert.Throws<CryptographicException>(() => VaultKeys.ChangePassword(location, raw, "new-password"));
        Assert.Equal(concurrent, item.Content);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Forget_before_or_during_config_read_prevents_both_stages_of_warmup_from_republishing(bool beforeRead)
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N"));
        var vault = new VaultProfile { EncryptedFolder = location };
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location);
        VaultStorage.Register(storage);
        drive.Add(MemoryDrive.RootId, VaultKeys.MasterkeyFile, false, [1]);
        var config = drive.Add(MemoryDrive.RootId, VaultKeys.VaultConfigFile, false, [2]);
        var forgotten = false;
        drive.Intercept = (request, id, _) =>
        {
            if (!forgotten && id == config.Id && request.Method == HttpMethod.Get)
            {
                NativeUnlock.ForgetCachedConfig(location);
                forgotten = true;
            }
            return null;
        };
        try
        {
            Task warmup;
            lock (VaultKeys.CacheGate)
            {
                // The caller can capture the generation, but the worker cannot enter the cache yet.
                warmup = NativeUnlock.WarmUpAsync([vault]);
                if (beforeRead)
                {
                    NativeUnlock.ForgetCachedConfig(location);
                    forgotten = true;
                }
            }
            await warmup;
            Assert.True(forgotten);
            Assert.Null(VaultKeys.CachedFile(location, VaultKeys.MasterkeyFile));
            Assert.Null(VaultKeys.CachedFile(location, VaultKeys.VaultConfigFile));
            Assert.Null(NativeUnlock.CachedNative(vault));
        }
        finally { NativeUnlock.ForgetCachedConfig(location); }
    }

    [Fact]
    public void Warming_another_vault_during_a_read_does_not_cancel_caching()
    {
        using var first = new MemoryDrive();
        using var second = new MemoryDrive();
        var a = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N"));
        var b = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N"));
        using var storageA = new DriveVaultStorage(first.Api(), MemoryDrive.RootId, a);
        using var storageB = new DriveVaultStorage(second.Api(), MemoryDrive.RootId, b);
        VaultStorage.Register(storageA);
        VaultStorage.Register(storageB);
        first.Add(MemoryDrive.RootId, VaultKeys.MasterkeyFile, false, [1]);
        first.Add(MemoryDrive.RootId, VaultKeys.VaultConfigFile, false, [2]);
        var key = second.Add(MemoryDrive.RootId, VaultKeys.MasterkeyFile, false, [3]);
        second.Add(MemoryDrive.RootId, VaultKeys.VaultConfigFile, false, [4]);
        second.Intercept = (request, id, _) =>
        {
            if (id == key.Id && request.Method == HttpMethod.Get) VaultKeys.WarmUpCache(a);
            return null;
        };
        try
        {
            VaultKeys.WarmUpCache(b);
            Assert.Equal(new byte[] { 1 }, VaultKeys.CachedFile(a, VaultKeys.MasterkeyFile));
            Assert.Equal(new byte[] { 2 }, VaultKeys.CachedFile(a, VaultKeys.VaultConfigFile));
            Assert.Equal(new byte[] { 3 }, VaultKeys.CachedFile(b, VaultKeys.MasterkeyFile));
            Assert.Equal(new byte[] { 4 }, VaultKeys.CachedFile(b, VaultKeys.VaultConfigFile));
        }
        finally
        {
            VaultKeys.ForgetCachedFiles(a);
            VaultKeys.ForgetCachedFiles(b);
        }
    }

    [Fact]
    public void Forget_during_warmup_prevents_republishing_cached_keys()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation(Guid.NewGuid().ToString("N"));
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "token") };
        var item = drive.Add(MemoryDrive.RootId, VaultKeys.MasterkeyFile, false, [1]);
        drive.Add(MemoryDrive.RootId, VaultKeys.VaultConfigFile, false, [2]);
        VaultStorage.Register(storage);
        var forgotten = false;
        drive.Intercept = (request, id, _) =>
        {
            if (id == item.Id && request.Method == HttpMethod.Get)
            {
                VaultKeys.ForgetCachedFiles(location);
                forgotten = true;
            }
            return null;
        };
        VaultKeys.WarmUpCache(location);
        Assert.True(forgotten);
        Assert.Null(VaultKeys.CachedFile(location, VaultKeys.MasterkeyFile));
        Assert.Null(VaultKeys.CachedFile(location, VaultKeys.VaultConfigFile));
    }

    [Fact]
    public async Task Failed_second_move_restores_the_parked_target()
    {
        await using var backend = new NativeVaultBackend(new NativeVault(_root, RandomNumberGenerator.GetBytes(64)));
        await backend.AddDirectoryAsync("source");
        await backend.PutFileAsync("target", new MemoryStream([7]));
        var expected = Assert.IsType<VaultEntry>(await backend.CurrentFileAsync("target"));
        Assert.False(await backend.ReplaceAsync("source", "target", expected.Revision!));
        using var read = new MemoryStream();
        await backend.ReadFileAsync("target", read);
        Assert.Equal(new byte[] { 7 }, read.ToArray());
    }

    private sealed class PartialChunk : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var response = new HttpResponseMessage((HttpStatusCode)308);
            response.Headers.TryAddWithoutValidation("Range", "bytes=0-0");
            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task Partial_final_chunk_revalidates_before_resending_the_remainder()
    {
        using var handler = new PartialChunk();
        var api = new DriveApi(_ => Task.FromResult("token"), handler);
        await Assert.ThrowsAsync<StorageConflictException>(() => api.PutChunkAsync(new Uri("https://example.invalid/session"),
            new byte[2], 0, 2, CancellationToken.None, _ => throw new StorageConflictException("doc")));
    }

    private sealed class BrokenLog(Exception failure) : StringWriter
    {
        public override void Write(string? value) => throw failure;
        public override void Flush() => throw failure;
    }

    [Fact]
    public void Log_failures_do_not_escape_the_writer()
    {
        foreach (var error in new Exception[] { new IOException(), new UnauthorizedAccessException(), new ObjectDisposedException("log") })
        {
            using var log = new AppLog.StampedWriter(new BrokenLog(error), "");
            log.Write('x');
            log.Write("line");
            log.WriteLine("line");
            log.Flush();
        }
    }
}
