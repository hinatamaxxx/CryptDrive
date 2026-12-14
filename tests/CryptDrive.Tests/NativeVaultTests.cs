using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

[Collection(LanguageCollection.Name)]
public sealed class NativeVaultTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveNativeVaultTests", Guid.NewGuid().ToString("N"));

    private NativeVault NewVault()
    {
        var vault = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        return new NativeVault(vault.Folder, VaultKeys.UnlockWithPassword(vault.Folder, "password"));
    }

    private static async Task<byte[]> Read(NativeVault vault, string path)
    {
        using var output = new MemoryStream();
        await vault.ReadAsync(path, output);
        return output.ToArray();
    }

    [Fact]
    public async Task FilesAndFoldersRoundTripWithCleartextNames()
    {
        using var vault = NewVault();
        Assert.Empty(vault.List(""));
        vault.CreateDirectory("写真");
        vault.CreateDirectory("写真/2026");
        var data = RandomNumberGenerator.GetBytes(70_000);
        await vault.WriteAsync("写真/2026/海.jpg", new MemoryStream(data));
        await vault.WriteAsync("メモ.txt", new MemoryStream("hello"u8.ToArray()));

        Assert.Equal(["メモ.txt", "写真"], vault.List("").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        var file = Assert.Single(vault.List("写真/2026"));
        Assert.Equal(("海.jpg", false, 70_000L), (file.Name, file.IsDirectory, file.Size));
        Assert.Equal(data, await Read(vault, "写真/2026/海.jpg"));
        var part = new byte[1000];
        Assert.Equal(1000, await vault.ReadRangeAsync("写真/2026/海.jpg", 40_000, part));
        Assert.Equal(data.AsSpan(40_000, 1000).ToArray(), part);

        // Overwriting replaces the content.
        await vault.WriteAsync("メモ.txt", new MemoryStream("bye"u8.ToArray()));
        Assert.Equal("bye"u8.ToArray(), await Read(vault, "メモ.txt"));
    }

    [Fact]
    public async Task TheSearchIndexKeptOnThisPcGoesWhenTheVaultLeavesIt()
    {
        string location, file;
        using (var vault = NewVault())
        {
            await vault.WriteAsync("メモ.txt", new MemoryStream("hello"u8.ToArray()));
            Assert.Single(await vault.SearchAsync("", "メモ"));
            await vault.SearchIndexIdleForTesting();
            location = vault.VaultFolder;
            file = vault.SearchIndexFile!;
        }
        Assert.True(File.Exists(file), file);
        Assert.EndsWith(".bin", file);
        // (taken off the list or deleted: the window asks for it with the location the list keeps)
        NativeVault.DeleteSearchIndex(Path.Combine(_root, "vault"));
        Assert.False(File.Exists(file));
        // (once more, nothing there: no error)
        NativeVault.DeleteSearchIndex(location);
        NativeVault.DeleteSearchIndex("");
    }

    [Fact]
    public async Task AnotherInstanceSeesTheSameTree()
    {
        string folder;
        byte[] key;
        using (var vault = NewVault())
        {
            folder = vault.VaultFolder;
            vault.CreateDirectory("a");
            await vault.WriteAsync("a/b.txt", new MemoryStream([1, 2, 3]));
            key = VaultKeys.UnlockWithPassword(folder, "password");
        }
        using var again = new NativeVault(folder, key);
        Assert.True(again.Find("a")!.IsDirectory);
        Assert.Equal([1, 2, 3], await Read(again, "a/b.txt"));
    }

    [Fact]
    public async Task LongNamesAreShortenedAndMoveBetweenShapes()
    {
        using var vault = NewVault();
        var longName = new string('長', 120) + ".txt";
        await vault.WriteAsync(longName, new MemoryStream([7]));
        Assert.Contains(Directory.EnumerateDirectories(vault.VaultFolder, "*.c9s", SearchOption.AllDirectories), _ => true);
        Assert.Equal(longName, Assert.Single(vault.List("")).Name);

        vault.Move(longName, "short.txt");
        Assert.Equal("short.txt", Assert.Single(vault.List("")).Name);
        Assert.Empty(Directory.EnumerateDirectories(vault.VaultFolder, "*.c9s", SearchOption.AllDirectories));
        vault.Move("short.txt", longName);
        Assert.Equal([7], await Read(vault, longName));

        vault.CreateDirectory(new string('枝', 100));
        await vault.WriteAsync(new string('枝', 100) + "/x", new MemoryStream([9]));
        Assert.Equal([9], await Read(vault, new string('枝', 100) + "/x"));
    }

    [Fact]
    public async Task MovesAndDeletesKeepTheRestIntact()
    {
        using var vault = NewVault();
        vault.CreateDirectory("from");
        vault.CreateDirectory("from/sub");
        vault.CreateDirectory("to");
        await vault.WriteAsync("from/sub/f.bin", new MemoryStream([1]));
        await vault.WriteAsync("keep.bin", new MemoryStream([2]));

        vault.Move("from/sub", "to/moved");
        Assert.Empty(vault.List("from"));
        Assert.Equal([1], await Read(vault, "to/moved/f.bin"));
        Assert.Throws<IOException>(() => vault.Move("keep.bin", "to"));

        vault.Delete("to");
        Assert.Null(vault.Find("to"));
        Assert.Null(vault.Find("to/moved/f.bin"));
        Assert.Equal([2], await Read(vault, "keep.bin"));
        // Only the root, "from" and the kept file remain on disk.
        Assert.Equal(2, Directory.GetDirectories(Path.Combine(vault.VaultFolder, "d"), "*", SearchOption.AllDirectories).Count(path => Path.GetFileName(path).Length == 30));
    }

    [Fact]
    public void TheVaultConfigTellsWhetherAKeyBelongsToTheVault()
    {
        using var vault = NewVault();
        var config = File.ReadAllText(Path.Combine(vault.VaultFolder, "vault.cryptomator"));
        Assert.True(CryptomatorVaultCreator.VerifyVaultConfig(config, VaultKeys.UnlockWithPassword(vault.VaultFolder, "password")));
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig(config, RandomNumberGenerator.GetBytes(64)));
        // The check NativeUnlock runs before a key is used.
        var profile = new CryptDrive.Upload.VaultProfile { EncryptedFolder = vault.VaultFolder };
        Assert.True(CryptDrive.Upload.NativeUnlock.Matches(profile, VaultKeys.UnlockWithPassword(vault.VaultFolder, "password")));
        Assert.False(CryptDrive.Upload.NativeUnlock.Matches(profile, RandomNumberGenerator.GetBytes(64)));
    }

    [Fact]
    public async Task TheExplorerBackendCreatesMissingFoldersAndTracksMoves()
    {
        await using var backend = new NativeVaultBackend(NewVault());
        await backend.PutFileAsync("a/b/c.txt", new MemoryStream([5]));
        Assert.True(backend.Vault.Find("a/b")!.IsDirectory);
        Assert.True(await backend.MoveAsync("a/b", "moved"));
        Assert.False(await backend.MoveAsync("missing", "x"));
        Assert.Equal("moved/c.txt", Assert.Single(await backend.ListChildrenAsync("moved")).Path);
        var part = new byte[1];
        Assert.Equal(1, await backend.ReadRangeAsync("moved/c.txt", 0, part));
        Assert.Equal(5, part[0]);
        await backend.DeleteAsync("moved");
        Assert.Equal("a", Assert.Single(await backend.ListChildrenAsync("")).Path);
        // Paths in the encrypted folder are relative to it.
        Assert.StartsWith("d/", backend.Vault.CiphertextDirectory("a"));
        Assert.True(backend.Vault.Storage.DirectoryExists(backend.Vault.CiphertextDirectory("a")!));
    }

    [Fact]
    public async Task NamesThatWouldLeaveAFolderOfThisPcAreNotListed()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "crafted"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        using var vault = new NativeVault(created.Folder, key);
        await vault.WriteAsync("ok.txt", new MemoryStream([1]));
        // Someone with the vault's key writes entries whose names climb out of the folder they are joined to.
        using var format = new CryptomatorFormat(key);
        var contents = Path.Combine(created.Folder, vault.CiphertextFile("ok.txt")!);
        var folder = Path.GetDirectoryName(contents)!;
        foreach (var name in new[] { "..", ".", @"..\..\evil.srt", "a/b", "C:evil.srt", "line\nbreak.txt" })
            File.Copy(contents, Path.Combine(folder, format.EncryptName(name, "") + ".c9r"));

        Assert.Equal("ok.txt", Assert.Single(vault.List("")).Name);
        Assert.True(NativeVault.IsSafeName("写真 (1).jpg"));
        Assert.True(NativeVault.IsSafeName("..hidden"));
    }

    [Fact]
    public void ARememberedKeyUnlocksWhileTheCloudDriveIsNotReadyAndIsRefusedOnceItProvesWrong()
    {
        using var vault = NewVault();
        var key = VaultKeys.UnlockWithPassword(vault.VaultFolder, "password");
        var missing = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = Path.Combine(_root, "not-mounted-yet") };
        var wrong = missing with { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        try
        {
            VaultKeys.Remember(missing.Id, key);
            Assert.True(CryptDrive.Upload.NativeUnlock.IsNative(missing));
            Assert.Equal(key, CryptDrive.Upload.NativeUnlock.Key(missing));
            Assert.False(CryptDrive.Upload.NativeUnlock.Matches(missing, key));

            VaultKeys.Remember(wrong.Id, RandomNumberGenerator.GetBytes(64));
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(wrong));
        }
        finally
        {
            CryptDrive.Upload.NativeUnlock.Forget(missing);
            CryptDrive.Upload.NativeUnlock.Forget(wrong);
        }
    }

    [Fact]
    public void AVaultWithAPasswordUnlocksOnceAndIsRememberedOnThisPc()
    {
        using var vault = NewVault();
        var profile = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        try
        {
            Assert.True(CryptDrive.Upload.NativeUnlock.IsNative(profile));
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.Throws<CryptographicException>(() => CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "wrong"));
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password");
            Assert.Equal(VaultKeys.UnlockWithPassword(vault.VaultFolder, "password"), CryptDrive.Upload.NativeUnlock.Key(profile));
            // Remembered on this PC: a restart (nothing in memory yet) opens it without the password.
            Assert.True(VaultKeys.IsRemembered(profile.Id));
            Assert.True(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
            // The key handed out is a copy: wiping it does not touch the vault's key.
            var copy = CryptDrive.Upload.NativeUnlock.Key(profile)!;
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(copy);
            Assert.Equal(VaultKeys.UnlockWithPassword(vault.VaultFolder, "password"), CryptDrive.Upload.NativeUnlock.Key(profile));
            // Locking closes it and keeps the key of automatic unlocking (the default): nothing opens it by itself in this
            // session, the switch still says on, and "解錠する" opens it again with one click.
            CryptDrive.Upload.NativeUnlock.Lock(profile);
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.False(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));
            Assert.True(VaultKeys.IsRemembered(profile.Id));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsLockedThisSession(profile));
            Assert.True(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
            Assert.False(CryptDrive.Upload.NativeUnlock.IsLockedThisSession(profile));
            Assert.NotNull(CryptDrive.Upload.NativeUnlock.Key(profile));
            // Locked with "このPCに保存した自動解錠キーも削除する": the key leaves this PC, the password is asked again.
            CryptDrive.Upload.NativeUnlock.Lock(profile, forgetRemembered: true);
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.False(VaultKeys.IsRemembered(profile.Id));
            Assert.False(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.False(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password");
            Assert.NotNull(CryptDrive.Upload.NativeUnlock.Key(profile));
        }
        finally { CryptDrive.Upload.NativeUnlock.Forget(profile); }
        Assert.False(VaultKeys.IsRemembered(profile.Id));
        Assert.False(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
    }

    [Fact]
    public void LockingEveryVaultKeepsTheKeysUnlessAskedToDeleteThem()
    {
        using var vault = NewVault();
        var profile = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        // A vault no longer in the list, whose key file stayed behind.
        var orphan = "test-" + Guid.NewGuid().ToString("N")[..8];
        // Locking everything deletes every key file: in a folder of this test's own, never this PC's real keys.
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        try
        {
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password");
            VaultKeys.Remember(orphan, RandomNumberGenerator.GetBytes(64));
            // Locking everything keeps the keys by default: every vault is closed, each opens again with one click.
            CryptDrive.Upload.NativeUnlock.LockAll([profile]);
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.True(VaultKeys.IsRemembered(profile.Id));
            Assert.True(VaultKeys.IsRemembered(orphan));
            Assert.True(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
            // With "このPCに保存した自動解錠キーも削除する" checked, every key file goes.
            CryptDrive.Upload.NativeUnlock.LockAll([profile], forgetRemembered: true);
            Assert.Null(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.False(VaultKeys.IsRemembered(profile.Id));
            Assert.False(VaultKeys.IsRemembered(orphan));
            Assert.False(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
        }
        finally
        {
            CryptDrive.Upload.NativeUnlock.Forget(profile);
            VaultKeys.Forget(orphan);
        }
    }

    [Fact]
    public void AutomaticUnlockingIsTheUsersChoiceAndOnlyThenIsTheKeyKeptOnThisPc()
    {
        using var vault = NewVault();
        var profile = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        // In a folder of this test's own, never this PC's real keys.
        var keys = Path.Combine(_root, "keys");
        VaultKeys.RememberedFolderForTesting.Value = keys;
        var keyFile = Path.Combine(keys, profile.Id + ".key");
        try
        {
            // Turning it on needs the vault unlocked.
            Assert.Throws<InvalidOperationException>(() => CryptDrive.Upload.NativeUnlock.SetAutoUnlock(profile, true));

            // Unlocked without remembering: open in memory for this session, no key file (and none written by a password change).
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password", remember: false);
            Assert.NotNull(CryptDrive.Upload.NativeUnlock.Key(profile));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));
            Assert.False(File.Exists(keyFile));
            Assert.False(VaultKeys.IsRemembered(profile.Id));
            Assert.False(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(profile));
            CryptDrive.Upload.NativeUnlock.ChangePassword(profile, "password", "password");
            Assert.False(File.Exists(keyFile));

            // Turned on: the key is kept (DPAPI) and is the vault's; the vault stays unlocked.
            CryptDrive.Upload.NativeUnlock.SetAutoUnlock(profile, true);
            Assert.True(File.Exists(keyFile));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.Equal(VaultKeys.UnlockWithPassword(vault.VaultFolder, "password"), VaultKeys.Remembered(profile.Id));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));

            // Turned off: the key file is deleted, the vault stays unlocked until CryptDrive ends (or it is locked).
            CryptDrive.Upload.NativeUnlock.SetAutoUnlock(profile, false);
            Assert.False(File.Exists(keyFile));
            Assert.False(CryptDrive.Upload.NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));
            CryptDrive.Upload.NativeUnlock.SetAutoUnlock(profile, false);

            // Unlocking again without remembering deletes a key kept before.
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password", remember: true);
            Assert.True(File.Exists(keyFile));
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password", remember: false);
            Assert.False(File.Exists(keyFile));
            Assert.True(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));

            // Locked: nothing in memory, nothing kept, so nothing opens by itself.
            CryptDrive.Upload.NativeUnlock.Lock(profile);
            Assert.False(CryptDrive.Upload.NativeUnlock.IsUnlocked(profile));
            Assert.False(CryptDrive.Upload.NativeUnlock.UnlockRemembered(profile));
        }
        finally { CryptDrive.Upload.NativeUnlock.Forget(profile); }
    }

    [Fact]
    public void APasswordIsChangedOnlyWithTheCurrentOneAndTheOldKeyFileIsKept()
    {
        using var vault = NewVault();
        var profile = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        var key = VaultKeys.UnlockWithPassword(vault.VaultFolder, "password");
        var old = File.ReadAllBytes(Path.Combine(vault.VaultFolder, "masterkey.cryptomator"));
        try
        {
            Assert.ThrowsAny<CryptographicException>(() => CryptDrive.Upload.NativeUnlock.ChangePassword(profile, "wrong", "new password"));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(vault.VaultFolder, "masterkey.cryptomator")));
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password");
            CryptDrive.Upload.NativeUnlock.ChangePassword(profile, "password", "new password");
            // The same key, under the new password only (as Cryptomator would open it); unlocking never rewrote the file.
            Assert.Equal(key, VaultKeys.UnlockWithPassword(vault.VaultFolder, "new password"));
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(vault.VaultFolder, "password"));
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(vault.VaultFolder, VaultKeys.BackupName(old))));
            Assert.Equal(key, CryptDrive.Upload.NativeUnlock.Key(profile));
        }
        finally { CryptDrive.Upload.NativeUnlock.Forget(profile); }
    }

    [Fact]
    public void UnlockingDoesNotRewriteTheMasterkeyFile()
    {
        using var vault = NewVault();
        var profile = new CryptDrive.Upload.VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = vault.VaultFolder };
        var path = Path.Combine(vault.VaultFolder, "masterkey.cryptomator");
        var before = File.ReadAllBytes(path);
        try
        {
            CryptDrive.Upload.NativeUnlock.UnlockWithPassword(profile, "password");
            Assert.Equal(before, File.ReadAllBytes(path));
        }
        finally { CryptDrive.Upload.NativeUnlock.Forget(profile); }
    }

    [Fact]
    public void OnlyVaultFormatsCryptDriveReadsAreOpened()
    {
        using var vault = NewVault();
        var config = File.ReadAllText(Path.Combine(vault.VaultFolder, "vault.cryptomator"));
        Assert.True(CryptomatorVaultCreator.IsSupportedVaultConfig(config));
        static string Payload(string json) => Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.False(CryptomatorVaultCreator.IsSupportedVaultConfig($"e30.{Payload("{\"format\":8,\"cipherCombo\":\"SIV_CTRMAC\"}")}.sig"));
        Assert.False(CryptomatorVaultCreator.IsSupportedVaultConfig("not a vault"));
    }

    [Fact]
    public async Task AVaultInRemoteStorageWorksTheSameAndReadsInRanges()
    {
        var storage = new MemoryStorage();
        CryptomatorVaultCreator.Create(storage.Location, "password");
        var key = VaultKeys.UnlockWithPassword(storage.Location, "password");
        var data = RandomNumberGenerator.GetBytes(100_000);
        using (var vault = new NativeVault(storage, key))
        {
            vault.CreateDirectory("写真");
            await vault.WriteAsync("写真/" + new string('長', 120) + ".bin", new MemoryStream(data));
            await vault.WriteAsync("メモ.txt", new MemoryStream("hello"u8.ToArray()));
            vault.Move("メモ.txt", "写真/メモ.txt");
        }
        using var again = new NativeVault(storage, key);
        Assert.Equal(["メモ.txt", new string('長', 120) + ".bin"], again.List("写真").Select(entry => entry.Name).Order(StringComparer.Ordinal));
        Assert.Equal(data, await Read(again, "写真/" + new string('長', 120) + ".bin"));
        var part = new byte[500];
        Assert.Equal(500, await again.ReadRangeAsync("写真/" + new string('長', 120) + ".bin", 70_000, part));
        Assert.Equal(data.AsSpan(70_000, 500).ToArray(), part);
        again.Delete("写真");
        Assert.Empty(again.List(""));
    }

    [Fact]
    public void AFolderWhoseMakingWasCutShortIsTakenOver()
    {
        var storage = new MemoryStorage();
        CryptomatorVaultCreator.Create(storage.Location, "password");
        var key = VaultKeys.UnlockWithPassword(storage.Location, "password");
        using (var vault = new NativeVault(storage, key)) vault.CreateDirectory("a");
        // The entry folder of "a" without its dir.c9r, as a writer cut short leaves it.
        var node = storage.List(storage.List("d").Select(e => "d/" + e.Name).SelectMany(two => storage.List(two).Select(e => two + "/" + e.Name)).First(folder => storage.List(folder).Any(e => e.Name.EndsWith(".c9r") && e.IsDirectory)))
            .Where(e => e.IsDirectory && e.Name.EndsWith(".c9r")).Select(e => e.Name).Single();
        var parentFolder = storage.List("d").Select(e => "d/" + e.Name).SelectMany(two => storage.List(two).Select(e => two + "/" + e.Name)).First(folder => storage.List(folder).Any(e => e.Name == node));
        storage.Delete(parentFolder + "/" + node + "/dir.c9r");
        using var again = new NativeVault(storage, key);
        Assert.Null(again.DirectoryId("a"));
        again.CreateDirectory("a");
        Assert.NotNull(again.DirectoryId("a"));
        Assert.Throws<IOException>(() => again.CreateDirectory("a"));
    }

    /// <summary>A vault folder in memory that answers like a remote one (no symlink checks, ranged reads).</summary>
    private sealed class MemoryStorage : IVaultStorage
    {
        private static int _count;
        private readonly Dictionary<string, byte[]?> _items = new(StringComparer.Ordinal) { [""] = null };

        public MemoryStorage() { Location = "memory:" + Interlocked.Increment(ref _count); VaultStorage.Register(this); }

        public string Location { get; }
        public bool IsRemote => true;

        public StorageEntry? Find(string path) => _items.TryGetValue(path, out var content)
            ? new StorageEntry(VaultStorage.Name(path), content is null, content?.Length ?? 0, DateTime.UnixEpoch) : null;

        public IReadOnlyList<StorageEntry> List(string directory) =>
            _items.Keys.Where(key => key.Length > 0 && VaultStorage.Parent(key) == directory).Select(key => Find(key)!).ToList();

        public byte[] ReadAllBytes(string path) => _items[path] ?? throw new FileNotFoundException(path);

        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken)
        {
            var content = ReadAllBytes(path);
            // (each writing is a new array: its identity is the revision)
            var revision = path + "#" + System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(content);
            if (expectedRevision is not null && expectedRevision != revision) throw new StorageFileChangedException(path);
            return Task.FromResult(TestReadSessions.Bytes(path, revision, content));
        }

        public void WriteAllBytes(string path, byte[] content)
        {
            CreateDirectory(VaultStorage.Parent(path));
            _items[path] = content;
        }

        public async Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken)
        {
            using var buffer = new MemoryStream();
            await write(buffer);
            Assert.Equal(length, buffer.Length);
            WriteAllBytes(path, buffer.ToArray());
        }

        public void CreateDirectory(string path)
        {
            for (var folder = path; folder.Length > 0 && !_items.ContainsKey(folder); folder = VaultStorage.Parent(folder)) _items[folder] = null;
        }

        public void Delete(string path)
        {
            foreach (var key in _items.Keys.Where(key => key == path || key.StartsWith(path + "/", StringComparison.Ordinal)).ToArray()) _items.Remove(key);
        }

        public void Move(string oldPath, string newPath)
        {
            CreateDirectory(VaultStorage.Parent(newPath));
            foreach (var key in _items.Keys.Where(key => key == oldPath || key.StartsWith(oldPath + "/", StringComparison.Ordinal)).ToArray())
            {
                _items[newPath + key[oldPath.Length..]] = _items[key];
                _items.Remove(key);
            }
        }

        public void Dispose() { }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
