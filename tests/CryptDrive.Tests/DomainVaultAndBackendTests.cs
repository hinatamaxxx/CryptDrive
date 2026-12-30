#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)

// ============================================================================
// Consolidated from: NativeVaultTests.cs (17 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using Xunit;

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
}

// ============================================================================
// Consolidated from: DriveVaultStorageTests.cs (8 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Text;
using CryptDrive.Google;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// A vault folder in Google Drive through the Drive API (<see cref="DriveVaultStorage"/>), over a Drive in memory: items of
/// one name (Drive allows them) are sorted out by what they are (copies of one file are one file; a file of another
/// content is another file, kept and shown; folders of one name are one folder), moves keep what is remembered right,
/// the change feed starts over by itself when its place is too old, and moving inside a vault sends no file bytes.
/// </summary>
public sealed class DriveVaultStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "drive-storage-" + Guid.NewGuid().ToString("N"));

    public DriveVaultStorageTests() => Directory.CreateDirectory(_root);

    private DriveVaultStorage Storage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt") };

    [Fact]
    public async Task Copies_of_one_file_show_once_and_all_go_when_it_is_deleted()
    {
        var drive = new MemoryDrive();
        // The same bytes twice (an upload sent again): Drive's checksum says they are one file.
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var storage = Storage(drive);
        var listed = await storage.ListAsync("");
        Assert.Single(listed);
        Assert.Null(listed[0].ConflictOf);

        await storage.DeleteAsync("a.c9r");
        // Asked again from scratch: the copy does not come back.
        var fresh = Storage(drive);
        Assert.Empty(await fresh.ListAsync(""));
        Assert.All(drive.Items.Values.Where(item => item.Name == "a.c9r"), item => Assert.True(item.Trashed));
    }

    /// <summary>
    /// Two files of one name with different contents are two files (two PCs saved the name at the same moment): both are
    /// listed, the older under a name of the storage's making, and neither is thrown away because of its name. A write
    /// updates the chosen file via standard PATCH (keeping its previous content in Drive Revisions and leaving Drive's
    /// trash empty), and the other rival stays untouched.
    /// </summary>
    [Fact]
    public async Task Different_files_of_one_name_are_both_shown_and_none_goes_for_its_name()
    {
        var drive = new MemoryDrive();
        var older = drive.Add(MemoryDrive.RootId, "a.c9r", false, "old"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        var newer = drive.Add(MemoryDrive.RootId, "a.c9r", false, "new"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var previousHead = newer.Head!;
        var storage = Storage(drive);
        var listed = await storage.ListAsync("");
        Assert.Equal(2, listed.Count);
        Assert.Equal("new", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
        var rival = Assert.Single(listed, entry => entry.ConflictOf == "a.c9r");
        Assert.Equal("old", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync(rival.Name)));
        Assert.Equal(rival.Name, Assert.Single(storage.Rivals("a.c9r")).Name);

        // Overwrite updates newer in place via standard PATCH: old content stays in Drive Revisions, trash stays empty, older rival stays untouched.
        var content = "written"u8.ToArray();
        await storage.WriteAsync("a.c9r", content.Length, DateTime.UtcNow.AddDays(-30), stream => stream.WriteAsync(content).AsTask(), CancellationToken.None);
        Assert.Equal("written", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
        Assert.Equal("written", Encoding.UTF8.GetString(newer.Content));
        Assert.Equal("new", Encoding.UTF8.GetString(newer.Revisions[previousHead]));
        Assert.False(newer.Trashed);
        Assert.Equal("old", Encoding.UTF8.GetString(older.Content));
        Assert.False(older.Trashed);
        Assert.Equal(1, drive.PatchUploads);
        Assert.Empty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
        Assert.Equal(["old", "written"], (await Task.WhenAll((await Storage(drive).ListAsync("")).Select(entry => Storage(drive).ReadAllBytesAsync(entry.Name))))
            .Select(Encoding.UTF8.GetString).Order());

        // Deleting the name trashes the file that has it; the other one becomes the name's from then on.
        await storage.DeleteAsync("a.c9r");
        Assert.True(newer.Trashed);
        Assert.False(older.Trashed);
        var left = Assert.Single(await Storage(drive).ListAsync(""));
        Assert.Equal(("a.c9r", null), (left.Name, left.ConflictOf));
        Assert.Equal("old", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
    }

    /// <summary>
    /// A write over a file with legacy identical-content duplicate copies updates the primary file via PATCH and moves
    /// only the redundant identical-content copy to Drive's trash.
    /// </summary>
    [Fact]
    public async Task Replacing_a_file_leaves_none_of_its_identical_copies_shown()
    {
        var drive = new MemoryDrive();
        var copy = drive.Add(MemoryDrive.RootId, "b.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddMinutes(-5));
        var primary = drive.Add(MemoryDrive.RootId, "b.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddMinutes(-1));
        var storage = Storage(drive);
        _ = await storage.ListAsync("");
        // Written with an older time than the copy: without cleaning up the redundant copy, the copy would win by time.
        var content = "written"u8.ToArray();
        await storage.WriteAsync("b.c9r", content.Length, DateTime.UtcNow.AddDays(-30), stream => stream.WriteAsync(content).AsTask(), CancellationToken.None);
        Assert.False(primary.Trashed);
        Assert.True(copy.Trashed);
        Assert.Equal(1, drive.PatchUploads);
        Assert.Empty(drive.PermanentDeletes);
        var fresh = Storage(drive);
        Assert.Single(await fresh.ListAsync(""));
        Assert.Single(drive.Children(MemoryDrive.RootId));
        Assert.Equal("written", Encoding.UTF8.GetString(await fresh.ReadAllBytesAsync("b.c9r")));
    }

    /// <summary>Folders of one name are one folder: their children are listed together, and a child of either is reached by its path.</summary>
    [Fact]
    public async Task Folders_of_one_name_are_one_folder_with_the_children_of_both()
    {
        var drive = new MemoryDrive();
        var first = drive.Add(MemoryDrive.RootId, "AB", true, modified: DateTime.UtcNow.AddHours(-2));
        var second = drive.Add(MemoryDrive.RootId, "AB", true, modified: DateTime.UtcNow.AddHours(-1));
        drive.Add(first.Id, "one.c9r", false, "1"u8.ToArray());
        drive.Add(second.Id, "two.c9r", false, "2"u8.ToArray());
        var storage = Storage(drive);
        Assert.Single(await storage.ListAsync(""));
        Assert.Equal(["one.c9r", "two.c9r"], (await storage.ListAsync("AB")).Select(entry => entry.Name).Order());
        Assert.Equal("1", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("AB/one.c9r")));
        Assert.Equal("2", Encoding.UTF8.GetString(await Storage(drive).ReadAllBytesAsync("AB/two.c9r")));
        // Moved: both go along (they are the one folder), and nothing is left or lost.
        await storage.MoveAsync("AB", "CD");
        Assert.Equal(["one.c9r", "two.c9r"], (await Storage(drive).ListAsync("CD")).Select(entry => entry.Name).Order());
        Assert.Null(await Storage(drive).FindAsync("AB"));
        Assert.DoesNotContain(drive.Items.Values, item => item.Trashed);
    }

    /// <summary>
    /// A move of a file with a redundant identical-content copy leaves nothing at the old place: the redundant copy goes to
    /// Drive's trash and the moved file lands cleanly at the destination.
    /// </summary>
    [Fact]
    public async Task A_move_keeps_what_is_remembered_right_and_leaves_no_copy_behind()
    {
        var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "d", true);
        var copy = drive.Add(folder.Id, "x.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddHours(-2));
        var moved = drive.Add(folder.Id, "x.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddHours(-1));
        var target = drive.Add(MemoryDrive.RootId, "e", true);
        // A storage that has looked at nothing yet: the move finds the parent itself.
        var storage = Storage(drive);
        await storage.MoveAsync("d/x.c9r", "e/y.c9r");
        Assert.Null(await storage.FindAsync("d/x.c9r"));
        Assert.Equal("same", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("e/y.c9r")));
        // Nothing comes back at the old place: the redundant copy went to Drive's trash.
        var fresh = Storage(drive);
        Assert.Empty(await fresh.ListAsync("d"));
        Assert.Single(await fresh.ListAsync("e"));
        Assert.True(copy.Trashed);
        Assert.Single(drive.Children(target.Id));

        // The moved item's id belongs to its new place: a change to it is a change of "e".
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None)); // (the feed starts here)
        drive.Changes.Add(moved.Id);
        Assert.Contains("e", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
    }

    [Fact]
    public async Task A_change_feed_too_old_starts_over_by_itself()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        _ = await storage.ListAsync("");
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));
        drive.Add(MemoryDrive.RootId, "new.c9r", false);
        Assert.Contains("", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
        // Drive no longer knows where the feed was read up to (410): every folder is looked at again (null), and it goes on.
        drive.ExpiredToken = File.ReadAllText(storage.PageTokenFile).Trim();
        drive.Add(MemoryDrive.RootId, "meanwhile.c9r", false);
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));
        Assert.NotEqual(drive.ExpiredToken, File.ReadAllText(storage.PageTokenFile).Trim());
        drive.Add(MemoryDrive.RootId, "later.c9r", false);
        Assert.Contains("", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Listings_asked_at_the_same_time_share_one_request()
    {
        var drive = new MemoryDrive();
        for (var index = 0; index < 20; index++) drive.Add(MemoryDrive.RootId, $"f{index}.c9r", false);
        var storage = Storage(drive);
        _ = await storage.FindAsync(""); // the root itself
        var before = drive.Requests;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(index => storage.FindAsync($"f{index}.c9r")));
        Assert.Equal(1, drive.Requests - before);
    }

    [Fact]
    public async Task Moving_inside_a_vault_in_the_cloud_sends_no_file_bytes()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        var key = Convert.FromHexString(new string('7', 128));
        // A vault in the Drive in memory: its files made the way CryptDrive makes them.
        await storage.WriteAllBytesAsync("vault.cryptomator", "x"u8.ToArray());
        await storage.CreateDirectoryAsync("d/" + CryptomatorVaultCreator.RootDirectory(key[..32], key[32..]).Insert(2, "/"));
        await using var fileSystem = new NativeVaultFileSystem("v", "Vault", new NativeVault(storage, key));
        await fileSystem.CreateFolderAsync("写真/2026");
        var data = new byte[3 * 1024 * 1024 + 17];
        Random.Shared.NextBytes(data);
        var file = Path.Combine(_root, "big.bin");
        await File.WriteAllBytesAsync(file, data);
        await fileSystem.WriteAsync("big.bin", new LocalTransferSource(file));
        var sent = drive.ContentBytesSent;
        var read = drive.ContentBytesRead;
        Assert.True(sent > data.Length);

        await fileSystem.MoveAsync("big.bin", "写真/2026/big.bin");
        await fileSystem.MoveAsync("写真", "Photos");
        // Nothing sent, and nothing of the file read: at most a folder's id (dir.c9r, a few dozen bytes).
        Assert.Equal(sent, drive.ContentBytesSent);
        Assert.True(drive.ContentBytesRead - read < 1024, $"{drive.ContentBytesRead - read} bytes read by the moves");
        Assert.Equal(["2026"], (await fileSystem.ListAsync("Photos")).Select(item => item.Name));
        Assert.Equal(data.Length, (await fileSystem.FindAsync("Photos/2026/big.bin"))!.Size);

        // Read back (decrypted) as a stream that seeks.
        await using var stream = await fileSystem.OpenReadAsync("Photos/2026/big.bin");
        stream.Position = data.Length - 100;
        var tail = new byte[100];
        Assert.Equal(100, await stream.ReadAsync(tail));
        Assert.Equal(data[^100..], tail);
    }

    [Fact]
    public void V1112_Ce01_Ce03_NameBounds_SurrogateSafety_And_AsidePreservation()
    {
        Assert.True(NativeVault.IsSafeName(new string('a', 255)));
        Assert.False(NativeVault.IsSafeName(new string('a', 256)));
        Assert.False(Windows.CloudFilesProvider.IsShowableName(new string('a', 256)));

        static void AssertValidUtf16(string s)
        {
            Assert.True(s.Length is > 0 and <= 255, $"len={s.Length}");
            for (var i = 0; i < s.Length; i++)
            {
                if (char.IsHighSurrogate(s[i]))
                {
                    Assert.True(i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]), "split high surrogate");
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(s[i]), "unpaired low surrogate");
                }
            }
        }

        var emojiName = string.Concat(Enumerable.Repeat("😀", 125)) + ".txt"; // 254 chars
        var mark = " (conflict)";
        var first = Windows.ConflictNames.Free(emojiName, mark, _ => false);
        AssertValidUtf16(first);
        Assert.Contains(mark, first);
        Assert.EndsWith(".txt", first);
        var second = Windows.ConflictNames.Free(emojiName, mark, n => n == first);
        AssertValidUtf16(second);
        Assert.Contains($"{mark} (2)", second);

        var dotFile = "." + new string('x', 254);
        var dotConflict = Windows.ConflictNames.Free(dotFile, mark, _ => false);
        AssertValidUtf16(dotConflict);
        Assert.StartsWith(".", dotConflict);
        Assert.EndsWith(mark, dotConflict);

        var longExt = "a." + new string('e', 252);
        var extConflict = Windows.ConflictNames.Free(longExt, mark, _ => false);
        AssertValidUtf16(extConflict);
        Assert.EndsWith(mark, extConflict);

        var uniq = Upload.TransferQueue.UniqueName(emojiName, isDirectory: false, n => n == emojiName);
        AssertValidUtf16(uniq);
        Assert.EndsWith(" (2).txt", uniq);

        var longWithTrailingDot = new string('b', 254) + "...txt";
        var local = Upload.TransferQueue.FreeLocalName(_root, longWithTrailingDot, isDirectory: false);
        var leaf = Path.GetFileName(local);
        AssertValidUtf16(leaf);
        Assert.NotEqual('.', leaf[^1]);
        Assert.NotEqual(' ', leaf[^1]);

        var aside = NativeVault.MakeAsideName(emojiName, new DateTime(2026, 12, 30, 1, 2, 3, DateTimeKind.Utc));
        AssertValidUtf16(aside);
        var parsed = Explorer.VaultExplorerWindow.ParseAside(aside);
        Assert.NotNull(parsed);
        Assert.EndsWith(".txt", parsed!.Value.Name);
    }

    [Fact]
    public async Task V1112_Ce04_TrashRetry_RevalidatesVersion_And_AbortsWhenModifiedOrAlreadyTrashed()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        await storage.WriteAllBytesAsync("f.c9r", "v1"u8.ToArray());
        var targetEntry = (await storage.FindAsync("f.c9r"))!;
        var item = drive.Items.Values.Single(x => x.Name == "f.c9r");

        // Case 1: First trash PATCH returns 503 while Device B concurrently overwrites v1 -> v2; retry must abort with Conflict.
        var trashCalls = 0;
        drive.Intercept = (req, id, body) =>
        {
            if (req.Method == HttpMethod.Patch && id == item.Id && body is not null && body.Contains("\"trashed\":true", StringComparison.Ordinal))
            {
                if (++trashCalls == 1)
                {
                    drive.Overwrite(item.Id, "v2-from-device-b"u8.ToArray());
                    return MemoryDrive.ServerError();
                }
            }
            return null;
        };

        var result = await storage.MutateAsync(StorageTarget.Of("f.c9r", targetEntry), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, result.Outcome);
        Assert.Equal(1, trashCalls);
        Assert.False(item.Trashed);
        Assert.Equal("v2-from-device-b", Encoding.UTF8.GetString(item.Content));

        // Case 2: First trash PATCH actually trashed the item on Drive before connection dropped; retry sees Trashed==true and skips sending a second PATCH.
        drive.Intercept = null;
        var entry2 = (await storage.FindAsync("f.c9r"))!;
        var trashCalls2 = 0;
        drive.Intercept = (req, id, body) =>
        {
            if (req.Method == HttpMethod.Patch && id == item.Id && body is not null && body.Contains("\"trashed\":true", StringComparison.Ordinal))
            {
                if (++trashCalls2 == 1)
                {
                    item.Trashed = true;
                    item.Version++;
                    return MemoryDrive.Dropped();
                }
            }
            return null;
        };
        var result2 = await storage.MutateAsync(StorageTarget.Of("f.c9r", entry2), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Applied, result2.Outcome);
        Assert.Equal(1, trashCalls2);
        Assert.True(item.Trashed);
    }

    [Fact]
    public async Task V1112_Ce05_LocalVaultStorage_RejectsUnreadableQuestionMarkVersion_And_DirectoryVersionConflict()
    {
        var dir = Path.Combine(_root, "ce05-local");
        Directory.CreateDirectory(dir);
        var local = new LocalVaultStorage(dir);
        local.WriteAllBytes("a.c9r", "hello"u8.ToArray());
        local.CreateDirectory("sub");

        await Assert.ThrowsAsync<StorageFileChangedException>(() => local.OpenReadSessionAsync("a.c9r", "?", CancellationToken.None));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => local.OpenReadSessionAsync("a.c9r", "noid:5:123:?", CancellationToken.None));

        var delQuestion = await local.MutateAsync(new StorageTarget("a.c9r", null, null, "a.c9r", "?"), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, delQuestion.Outcome);
        var delColonQ = await local.MutateAsync(new StorageTarget("a.c9r", null, null, "a.c9r", "noid:5:123:?"), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, delColonQ.Outcome);
        Assert.True(local.FileExists("a.c9r"));

        var dirWithVer = await local.MutateAsync(new StorageTarget("sub", null, null, "sub", "v1"), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, dirWithVer.Outcome);
        Assert.True(local.DirectoryExists("sub"));
    }

    [Fact]
    public async Task V1112_ConcurrentOverwriteRescue_EmptyFolderTrashRace_And_GroupChildrenSlashFilter()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        await storage.WriteAllBytesAsync("note.c9r", "v1-base"u8.ToArray());
        var baseEntry = (await storage.FindAsync("note.c9r"))!;
        var fileItem = drive.Items.Values.Single(x => x.Name == "note.c9r");

        // 1. Simulate Device B overwriting right as Device A's version-bound PATCH lands -> revisions.list rescues Device B's edit!
        var injected = false;
        drive.Intercept = (req, id, _) =>
        {
            if (!injected && req.Method == HttpMethod.Patch && id == fileItem.Id && req.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal))
            {
                injected = true;
                drive.Overwrite(fileItem.Id, "v2-device-b"u8.ToArray());
            }
            return null;
        };
        var writeResult = await storage.MutateAsync(
            StorageTarget.Of("note.c9r", baseEntry),
            new StorageMutation.Write(9, null, s => s.WriteAsync("v2-dev-a!"u8.ToArray()).AsTask()),
            CancellationToken.None);
        drive.Intercept = null;
        Assert.Equal(MutationOutcome.Applied, writeResult.Outcome);
        Assert.Equal("v2-dev-a!", Encoding.UTF8.GetString(fileItem.Content));
        var siblings = drive.Children(MemoryDrive.RootId).Where(c => c.Name == "note.c9r").ToList();
        Assert.Equal(2, siblings.Count);
        Assert.Contains(siblings, s => Encoding.UTF8.GetString(s.Content) == "v2-device-b");

        // 1b. LIVE-GDRIVE-01: Google Drive v3 orders revisions.list by modifiedTime ascending, NOT upload commit order.
        // Verify headIndex == 0 ([r_A, r_base, r_B]) and headIndex == 1 ([r_base, r_A, r_B]) both rescue Device B's edit,
        // while a normal sequential 3-revision history (v1 -> v2 -> v3) creates ZERO spurious conflict copies.
        var tBase = new DateTime(2026, 6, 1, 10, 0, 0, DateTimeKind.Utc);
        foreach (var (fileName, modA, modB) in new[]
        {
            ("live-head0.c9r", tBase.AddMinutes(-10), tBase.AddMinutes(5)), // headIndex == 0 out of 3
            ("live-head1.c9r", tBase.AddMinutes(2), tBase.AddMinutes(5)),   // headIndex == 1 out of 3
        })
        {
            var created = drive.Add(MemoryDrive.RootId, fileName, folder: false, "v1-base"u8.ToArray(), tBase);
            storage.Forget(fileName);
            var entry = (await storage.FindAsync(fileName))!;
            var fired = false;
            drive.Intercept = (req, id, _) =>
            {
                if (!fired && req.Method == HttpMethod.Patch && id == created.Id && req.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal))
                {
                    fired = true;
                    drive.Overwrite(created.Id, "v2-device-b-newer-mtime"u8.ToArray(), modB);
                }
                return null;
            };
            var res = await storage.MutateAsync(
                StorageTarget.Of(fileName, entry),
                new StorageMutation.Write(17, modA, s => s.WriteAsync("v2-device-a-older"u8.ToArray()).AsTask()),
                CancellationToken.None);
            drive.Intercept = null;
            Assert.Equal(MutationOutcome.Applied, res.Outcome);
            Assert.Equal("v2-device-a-older", Encoding.UTF8.GetString(created.Content));
            var copies = drive.Children(MemoryDrive.RootId).Where(c => c.Name == fileName).ToList();
            Assert.Equal(2, copies.Count);
            Assert.Contains(copies, s => Encoding.UTF8.GetString(s.Content) == "v2-device-b-newer-mtime");
        }

        // Negative control: normal sequential 3-revision history (v1 -> v2 -> v3) without concurrent overwrite creates zero siblings.
        var seq = drive.Add(MemoryDrive.RootId, "seq-three.c9r", folder: false, "seq-v1"u8.ToArray(), tBase);
        drive.Overwrite(seq.Id, "seq-v2"u8.ToArray(), tBase.AddMinutes(1));
        storage.Forget("seq-three.c9r");
        var seqEntry = (await storage.FindAsync("seq-three.c9r"))!;
        var seqRes = await storage.MutateAsync(
            StorageTarget.Of("seq-three.c9r", seqEntry),
            new StorageMutation.Write(6, tBase.AddMinutes(2), s => s.WriteAsync("seq-v3"u8.ToArray()).AsTask()),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Applied, seqRes.Outcome);
        Assert.Single(drive.Children(MemoryDrive.RootId), c => c.Name == "seq-three.c9r");

        // 1c. Revision-set-subtraction regressions (Stage 5E):
        // (i) base -> B -> A where B.ModifiedUtc < base.ModifiedUtc (ascending order [B, base, A]): B must be rescued 100%.
        {
            var f = drive.Add(MemoryDrive.RootId, "revset-b-older.c9r", folder: false, "v1-base"u8.ToArray(), tBase);
            storage.Forget("revset-b-older.c9r");
            var entry = (await storage.FindAsync("revset-b-older.c9r"))!;
            var fired = false;
            drive.Intercept = (req, id, _) =>
            {
                if (!fired && req.Method == HttpMethod.Patch && id == f.Id && req.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal))
                {
                    fired = true;
                    drive.Overwrite(f.Id, "v2-device-b-older-than-base"u8.ToArray(), tBase.AddMinutes(-10));
                }
                return null;
            };
            var res = await storage.MutateAsync(
                StorageTarget.Of("revset-b-older.c9r", entry),
                new StorageMutation.Write(10, tBase.AddMinutes(5), s => s.WriteAsync("v3-dev-a!!"u8.ToArray()).AsTask()),
                CancellationToken.None);
            drive.Intercept = null;
            Assert.True(fired);
            Assert.Equal(MutationOutcome.Applied, res.Outcome);
            var copies = drive.Children(MemoryDrive.RootId).Where(c => c.Name == "revset-b-older.c9r").ToList();
            Assert.Equal(2, copies.Count);
            Assert.Contains(copies, s => Encoding.UTF8.GetString(s.Content) == "v2-device-b-older-than-base");
            Assert.Contains(copies, s => Encoding.UTF8.GetString(s.Content) == "v3-dev-a!!");
        }

        // (ii) old -> base -> B -> A with ascending order [old, A, base, B]: B must be rescued 100% and old must NOT be rescued.
        {
            var f = drive.Add(MemoryDrive.RootId, "revset-old-a-base-b.c9r", folder: false, "v0-old-history"u8.ToArray(), tBase.AddMinutes(-30));
            drive.Overwrite(f.Id, "v1-base"u8.ToArray(), tBase);
            storage.Forget("revset-old-a-base-b.c9r");
            var entry = (await storage.FindAsync("revset-old-a-base-b.c9r"))!;
            var fired = false;
            drive.Intercept = (req, id, _) =>
            {
                if (!fired && req.Method == HttpMethod.Patch && id == f.Id && req.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal))
                {
                    fired = true;
                    drive.Overwrite(f.Id, "v2-device-b-newest"u8.ToArray(), tBase.AddMinutes(10));
                }
                return null;
            };
            var res = await storage.MutateAsync(
                StorageTarget.Of("revset-old-a-base-b.c9r", entry),
                new StorageMutation.Write(13, tBase.AddMinutes(-10), s => s.WriteAsync("v3-device-a!!"u8.ToArray()).AsTask()),
                CancellationToken.None);
            drive.Intercept = null;
            Assert.True(fired);
            Assert.Equal(MutationOutcome.Applied, res.Outcome);
            var copies = drive.Children(MemoryDrive.RootId).Where(c => c.Name == "revset-old-a-base-b.c9r").ToList();
            Assert.Equal(2, copies.Count);
            Assert.Contains(copies, s => Encoding.UTF8.GetString(s.Content) == "v2-device-b-newest");
            Assert.Contains(copies, s => Encoding.UTF8.GetString(s.Content) == "v3-device-a!!");
            Assert.DoesNotContain(copies, s => Encoding.UTF8.GetString(s.Content) == "v0-old-history");
        }

        // (iii) Sequential r1 -> r2 -> r3 where r3.ModifiedUtc < r1.ModifiedUtc: ZERO sibling copies!
        {
            var f = drive.Add(MemoryDrive.RootId, "revset-seq-older-r3.c9r", folder: false, "seq-r1"u8.ToArray(), tBase);
            drive.Overwrite(f.Id, "seq-r2"u8.ToArray(), tBase.AddMinutes(5));
            storage.Forget("revset-seq-older-r3.c9r");
            var entry = (await storage.FindAsync("revset-seq-older-r3.c9r"))!;
            var res = await storage.MutateAsync(
                StorageTarget.Of("revset-seq-older-r3.c9r", entry),
                new StorageMutation.Write(6, tBase.AddMinutes(-20), s => s.WriteAsync("seq-r3"u8.ToArray()).AsTask()),
                CancellationToken.None);
            Assert.Equal(MutationOutcome.Applied, res.Outcome);
            var copies = drive.Children(MemoryDrive.RootId).Where(c => c.Name == "revset-seq-older-r3.c9r").ToList();
            Assert.Single(copies);
            Assert.Equal("seq-r3", Encoding.UTF8.GetString(copies[0].Content));
        }

        // 2. Empty-folder trash race: child arrives right after TrashAsync -> UntrashAsync rescues folder and returns false!
        await storage.CreateDirectoryAsync("empty-race");
        var folderItem = drive.Items.Values.Single(x => x.Name == "empty-race");
        var raceTriggered = false;
        drive.Intercept = (req, id, body) =>
        {
            if (!raceTriggered && req.Method == HttpMethod.Patch && id == folderItem.Id && body is not null && body.Contains("\"trashed\":true", StringComparison.Ordinal))
            {
                raceTriggered = true;
                drive.Add(folderItem.Id, "late-child.c9r", folder: false, "child"u8.ToArray());
            }
            return null;
        };
        Assert.False(await storage.DeleteEmptyDirectoryAsync("empty-race"));
        drive.Intercept = null;
        Assert.False(folderItem.Trashed);

        // 3. GroupChildren filters names containing '/' while HasLiveChildAsync refuses deleting a folder holding one.
        await storage.CreateDirectoryAsync("slash-dir");
        var slashDir = drive.Items.Values.Single(x => x.Name == "slash-dir");
        drive.Add(slashDir.Id, "bad/name.c9r", folder: false, "x"u8.ToArray());
        storage.Forget("slash-dir");
        Assert.Empty(await storage.ListAsync("slash-dir"));
        Assert.False(await storage.DeleteEmptyDirectoryAsync("slash-dir"));
        Assert.False(slashDir.Trashed);

        // 4. NativeVault.ReplaceAsync case-only move (source == existingPath) moves directly without set-aside/delete.
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        var localVaultDir = Path.Combine(_root, "case-replace");
        Directory.CreateDirectory(localVaultDir);
        var localStorage = new LocalVaultStorage(localVaultDir);
        using (var fmt = new CryptomatorFormat(key.ToArray())) localStorage.CreateDirectory(fmt.DirectoryPath(""));
        using var vault = new NativeVault(localStorage, key);
        await vault.WriteAsync("foo.txt", new MemoryStream("payload"u8.ToArray()));
        var existing = (await vault.FindAsync("foo.txt"))!;
        await vault.ReplaceAsync("foo.txt", "FOO.txt", move: true, expectedVersion: existing.Version, existingPath: "foo.txt");
        Assert.Null(await vault.FindAsync("foo.txt"));
        Assert.NotNull(await vault.FindAsync("FOO.txt"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: DriveApiTests.cs (9 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Google;
using Xunit;

public sealed class DriveApiTests
{
    /// <summary>
    /// Google's resumable upload, faked: it keeps what each chunk sends, and can drop a connection, keep only part of
    /// a chunk, or answer "busy", as a real network and Google sometimes do.
    /// </summary>
    private sealed class FakeDrive : HttpMessageHandler
    {
        public MemoryStream Received { get; } = new();
        public long Total;
        public int Puts;
        /// <summary>Called for each chunk with its number; returns what to do with it.</summary>
        public Func<int, string> Behaviour = _ => "ok";
        public int BusyAnswers;
        public int Requests;

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private HttpResponseMessage Partial()
        {
            var answer = new HttpResponseMessage((HttpStatusCode)308);
            if (Received.Length > 0) answer.Headers.TryAddWithoutValidation("Range", $"bytes=0-{Received.Length - 1}");
            return answer;
        }

        private HttpResponseMessage Done() => Json($$"""{"id":"file1","name":"x.c9r","mimeType":"application/octet-stream","size":"{{Received.Length}}","modifiedTime":"2026-10-27T00:00:00.000Z","parents":["folder"]}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (BusyAnswers > 0) { BusyAnswers--; return Json("""{"error":{"message":"Rate Limit Exceeded"}}""", HttpStatusCode.TooManyRequests); }
            var url = request.RequestUri!.ToString();
            if (url.Contains("uploadType=multipart"))
            {
                // The metadata part, then the file's bytes.
                var parts = (MultipartContent)request.Content!;
                Received.Write(await parts.Last().ReadAsByteArrayAsync(cancellationToken));
                return Done();
            }
            if (url.Contains("uploadType=resumable"))
            {
                Total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").Single());
                var start = new HttpResponseMessage(HttpStatusCode.OK);
                start.Headers.Location = new Uri("https://fake.example/session");
                return start;
            }
            if (url.StartsWith("https://fake.example/session", StringComparison.Ordinal))
            {
                var range = request.Content!.Headers.ContentRange!;
                var body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                if (range.From is null) return Received.Length == Total ? Done() : Partial(); // "how much do you have?"
                if (range.From != Received.Length) throw new InvalidOperationException($"sent from {range.From}, but {Received.Length} were received");
                var behaviour = Behaviour(Puts++);
                if (behaviour == "drop-half") { Received.Write(body, 0, body.Length / 2); throw new HttpRequestException("connection dropped"); }
                if (behaviour == "keep-third") { Received.Write(body, 0, body.Length / 3); return Partial(); }
                Received.Write(body);
                if (behaviour == "drop-after") throw new HttpRequestException("connection dropped after the data");
                return Received.Length == Total ? Done() : Partial();
            }
            if (url.Contains("/files?q="))
                return Json("""{"files":[{"id":"a","name":"one","mimeType":"application/vnd.google-apps.folder","parents":["p"]}]}""");
            throw new InvalidOperationException("Unexpected request " + url);
        }
    }

    private static DriveApi Api(FakeDrive fake) => new(_ => Task.FromResult("token"), fake) { RetryDelay = TimeSpan.FromMilliseconds(1), ChunkSize = 8 * 1024 * 1024 };

    private static async Task<byte[]> Upload(FakeDrive fake, int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var item = await Api(fake).UploadAsync("folder", "x.c9r", data.Length, null, async stream =>
        {
            // Written in odd pieces, as the encryption writes.
            for (var offset = 0; offset < data.Length; offset += 100_003)
                await stream.WriteAsync(data.AsMemory(offset, Math.Min(100_003, data.Length - offset)));
        }, CancellationToken.None);
        Assert.Equal(data.Length, item.Size);
        return data;
    }

    [Theory]
    [InlineData("drop-half")]   // the connection drops halfway through a chunk
    [InlineData("keep-third")]  // Google keeps only part of a chunk
    [InlineData("drop-after")]  // the connection drops after the data arrived
    public async Task AnInterruptedChunkIsSentOnFromWhereGoogleGot(string trouble)
    {
        var fake = new FakeDrive { Behaviour = chunk => chunk == 1 ? trouble : "ok" };
        var data = await Upload(fake, 20 * 1024 * 1024 + 12345);
        Assert.Equal(data, fake.Received.ToArray());
    }

    [Fact]
    public async Task TheLastChunkDroppedAfterItArrivedEndsTheUpload()
    {
        var fake = new FakeDrive { Behaviour = chunk => chunk == 2 ? "drop-after" : "ok" };
        var data = await Upload(fake, 17 * 1024 * 1024);
        Assert.Equal(data, fake.Received.ToArray());
    }

    [Fact]
    public async Task ASmallFileGoesUpInOneRequest()
    {
        var fake = new FakeDrive();
        var data = await Upload(fake, 300_000);
        Assert.Equal(data, fake.Received.ToArray());
        Assert.Equal(1, fake.Requests);
    }

    [Fact]
    public async Task BusyAnswersAreTriedAgain()
    {
        var fake = new FakeDrive { BusyAnswers = 3 };
        var items = await Api(fake).ListAsync("p", CancellationToken.None);
        Assert.Equal("one", Assert.Single(items).Name);
        Assert.Equal(4, fake.Requests);
    }

    /// <summary>Answers every request with the same error.</summary>
    private sealed class Refusing(HttpStatusCode status, string reason) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent($$$"""{"error":{"code":{{{(int)status}}},"message":"Limit","errors":[{"reason":"{{{reason}}}"}]}}""", Encoding.UTF8, "application/json")
            });
        }
    }

    [Theory]
    [InlineData("uploadLimitExceeded", "アップロード上限")]
    [InlineData("storageQuotaExceeded", "容量がいっぱい")]
    public async Task DrivesLimitsAreSaidInJapaneseAndNotTriedAgain(string reason, string said)
    {
        var refusing = new Refusing(HttpStatusCode.Forbidden, reason);
        var api = new DriveApi(_ => Task.FromResult("token"), refusing) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var error = await Assert.ThrowsAsync<DriveLimitException>(() => api.ListAsync("p", CancellationToken.None));
        Assert.Contains(said, error.Message);
        Assert.Equal(1, refusing.Requests);
    }

    [Fact]
    public async Task AnUploadOfAnotherSizeThanAnnouncedFails()
    {
        var fake = new FakeDrive();
        await Assert.ThrowsAsync<IOException>(() => Api(fake).UploadAsync("folder", "x.c9r", 1000, null,
            stream => stream.WriteAsync(new byte[999]).AsTask(), CancellationToken.None));
    }

    [Fact]
    public async Task UploadAsync_with_existingFileId_sends_small_PATCH_without_parents()
    {
        var drive = new MemoryDrive();
        var original = drive.Add(MemoryDrive.RootId, "doc.c9r", false, "before"u8.ToArray());
        var firstHead = original.Head;
        string? seenMeta = null;
        HttpMethod? seenMethod = null;
        var dropFirstResponse = true;
        drive.Intercept = (request, id, body) =>
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal)) return null;
            seenMethod = request.Method;
            seenMeta = body;
            Assert.Equal(original.Id, id);
            if (!dropFirstResponse) return null;
            dropFirstResponse = false;
            // Simulate response lost AFTER Drive already applied the PATCH: next lookup finds it landed.
            drive.Overwrite(original.Id, "after!"u8.ToArray());
            return MemoryDrive.Dropped();
        };

        var api = drive.Api();
        var updated = await api.UploadAsync(MemoryDrive.RootId, "doc.c9r", 6, DateTime.UtcNow,
            stream => stream.WriteAsync("after!"u8.ToArray()).AsTask(), CancellationToken.None, existingFileId: original.Id);

        Assert.Equal(HttpMethod.Patch, seenMethod);
        Assert.NotNull(seenMeta);
        Assert.DoesNotContain("\"parents\"", seenMeta, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\"", seenMeta, StringComparison.Ordinal);
        Assert.Equal(original.Id, updated.Id);
        Assert.NotEqual(firstHead, updated.HeadRevisionId);
        Assert.Single(drive.Children(MemoryDrive.RootId));
        Assert.True(original.Revisions.Count >= 2);
    }

    [Fact]
    public async Task UploadAsync_with_existingFileId_resumable_PATCH_cancel_leaves_existing_intact()
    {
        var drive = new MemoryDrive();
        var before = RandomNumberGenerator.GetBytes(256);
        var original = drive.Add(MemoryDrive.RootId, "movie.c9r", false, before);
        var originalHead = original.Head;
        var api = drive.Api();
        var bigLength = DriveApi.SmallUpload + 64 * 1024L;
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.UploadAsync(MemoryDrive.RootId, "movie.c9r", bigLength, null, async stream =>
        {
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
            cts.Cancel();
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
        }, cts.Token, existingFileId: original.Id));

        // Cancelled resumable PATCH must leave existing file content and head revision completely untouched.
        Assert.Equal(before, original.Content);
        Assert.Equal(originalHead, original.Head);
        Assert.Equal(1, drive.CancelledUploads);
        Assert.Empty(drive.PermanentDeletes);

        // Completing a resumable PATCH updates content and advances headRevisionId while keeping prior revision.
        var replacement = RandomNumberGenerator.GetBytes((int)bigLength);
        var done = await api.UploadAsync(MemoryDrive.RootId, "movie.c9r", replacement.Length, null,
            stream => stream.WriteAsync(replacement).AsTask(), CancellationToken.None, existingFileId: original.Id);

        Assert.Equal(original.Id, done.Id);
        Assert.Equal(replacement, original.Content);
        Assert.NotEqual(originalHead, done.HeadRevisionId);
        Assert.Equal(2, original.Revisions.Count);
        Assert.Equal(before, original.Revisions[originalHead!]);
    }

    [Fact]
    public async Task DriveApi_sets_HTTP2_on_explicit_requests_uses_16MiB_chunks_and_updates_modifiedTime()
    {
        Assert.Equal(16 * 1024 * 1024, DriveApi.UploadChunk);

        var drive = new MemoryDrive();
        var item = drive.Add(MemoryDrive.RootId, "meta.c9r", false, "hello"u8.ToArray());
        var seenVersions = new List<(HttpMethod Method, Version Version, HttpVersionPolicy Policy)>();
        drive.Intercept = (request, _, _) =>
        {
            seenVersions.Add((request.Method, request.Version, request.VersionPolicy));
            return null;
        };

        var api = drive.Api();
        var fetched = await api.GetAsync(item.Id, CancellationToken.None);
        Assert.NotNull(fetched);

        var targetUtc = new DateTime(2024, 5, 15, 12, 34, 56, 789, DateTimeKind.Utc);
        var updated = await api.SetModifiedTimeAsync(item.Id, targetUtc, CancellationToken.None);
        Assert.Equal(targetUtc, updated.ModifiedUtc);
        Assert.Equal(targetUtc, item.Modified);

        Assert.True(seenVersions.Count >= 2);
        Assert.All(seenVersions, v =>
        {
            Assert.Equal(HttpVersion.Version20, v.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, v.Policy);
        });
    }
}
}

// ============================================================================
// Consolidated from: ReadPathTests.cs (11 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using Xunit;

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
        public TaskCompletionSource? RequestEntered;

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
                RequestEntered?.TrySetResult();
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
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        storage.Delay = TimeSpan.FromSeconds(5);
        storage.RequestEntered = entered;
        using var cancel = new CancellationTokenSource();
        var readTask = vault.ReadRangeAsync("movie.bin", M, piece, cancel.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        cancel.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => readTask);
        Assert.Equal((0, 0L), vault.ReadAheadState());
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (Volatile.Read(ref storage.Cancelled) < 1 && DateTime.UtcNow < deadline) await Task.Delay(10);
        Assert.True(Volatile.Read(ref storage.Cancelled) >= 1);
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
}

// ============================================================================
// Consolidated from: VaultCatalogTests.cs (5 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Upload;
using Xunit;

public sealed class VaultCatalogTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveCatalogTests", Guid.NewGuid().ToString("N"));

    public VaultCatalogTests() => Directory.CreateDirectory(_root);

    /// <summary>
    /// Each vault shown in Explorer is a cloud folder of its own (an entry of its own in the navigation pane, opening the
    /// vault's root, as a drive): two vaults get two sync root ids, both CryptDrive's and this user's, and a folder always
    /// gets the same one.
    /// </summary>
    [Fact]
    public void EachVaultFolderIsRegisteredWithASyncRootIdOfItsOwn()
    {
        var first = Path.Combine(_root, "CryptDrive", "Work");
        var second = Path.Combine(_root, "CryptDrive", "Photos");
        var ids = new[] { first, second }.Select(CryptDrive.Windows.ShellSyncRootRegistration.SyncRootId).ToList();
        Assert.NotEqual(ids[0], ids[1]);
        var user = System.Security.Principal.WindowsIdentity.GetCurrent().User!.Value;
        Assert.All(ids, id => Assert.Matches($"^CryptDrive!{System.Text.RegularExpressions.Regex.Escape(user)}![0-9A-F]{{16}}$", id));
        Assert.Equal(ids[0], CryptDrive.Windows.ShellSyncRootRegistration.SyncRootId(Path.Combine(_root, "CryptDrive", ".", "Work")));
    }

    [Fact]
    public void NewExplorerFoldersGoNextToTheExistingOneWithUniqueSafeNames()
    {
        var existing = new[] { new VaultProfile { Name = "仕事", SyncFolder = Path.Combine(_root, "仕事") } };
        Assert.Equal(Path.Combine(_root, "写真_動画"), VaultCatalog.DefaultSyncFolder("写真/動画", existing));
        Assert.Equal(Path.Combine(_root, "仕事 (2)"), VaultCatalog.DefaultSyncFolder("仕事", existing));

        // A folder already holding something is never reused.
        Directory.CreateDirectory(Path.Combine(_root, "家族"));
        File.WriteAllText(Path.Combine(_root, "家族", "memo.txt"), "x");
        Assert.Equal(Path.Combine(_root, "家族 (2)"), VaultCatalog.DefaultSyncFolder("家族", existing));
    }

    /// <summary>
    /// The folders left in Explorer's "CryptDrive" by vaults no longer shown go when they hold nothing; a folder with
    /// even one file in it, one a vault uses, or a link, is never touched.
    /// </summary>
    [Fact]
    public void EmptyFoldersNoVaultUsesAreTidiedAndNothingElse()
    {
        var parent = Path.Combine(_root, "CryptDrive");
        string Folder(params string[] parts)
        {
            var folder = Path.Combine([parent, .. parts]);
            Directory.CreateDirectory(folder);
            return folder;
        }
        var oldEmpty = Folder("Claude");
        var oldNested = Folder("Cryptomator", "d", "AB");
        Folder("Cryptomator", "empty");
        var withFile = Folder("Old vault", "inner");
        File.WriteAllText(Path.Combine(withFile, "note.txt"), "keep me");
        var withHidden = Folder("Hidden");
        var hidden = Path.Combine(withHidden, "desktop.ini");
        File.WriteAllText(hidden, "");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        var inUse = Folder("仕事");
        var aroundUse = Folder("Group");
        var nestedUse = Folder("Group", "Vault");
        var vaults = new[]
        {
            new VaultProfile { Name = "仕事", SyncFolder = inUse },
            new VaultProfile { Name = "入れ子", SyncFolder = nestedUse }
        };
        var linked = Path.Combine(parent, "Link");
        var target = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(target, "data.txt"), "not ours");
        var hasLink = false;
        try { Directory.CreateSymbolicLink(linked, target); hasLink = true; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        var removed = VaultCatalog.RemoveEmptyLeftoverFolders(parent, vaults);

        Assert.Equal([oldEmpty, Path.Combine(parent, "Cryptomator")], removed.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.False(Directory.Exists(oldEmpty));
        Assert.False(Directory.Exists(oldNested));
        // A file anywhere inside (also a hidden system file), a vault's folder (or one holding it): kept.
        Assert.True(File.Exists(Path.Combine(withFile, "note.txt")));
        Assert.True(File.Exists(hidden));
        Assert.True(Directory.Exists(inUse));
        Assert.True(Directory.Exists(aroundUse) && Directory.Exists(nestedUse));
        // A link is never followed nor removed, and what it points at stays.
        if (hasLink) Assert.True(Directory.Exists(linked));
        Assert.True(File.Exists(Path.Combine(target, "data.txt")));
        // Nothing there: nothing done.
        Assert.Empty(VaultCatalog.RemoveEmptyLeftoverFolders(Path.Combine(_root, "missing"), vaults));
    }

    [Fact]
    public void OnlyFoldersWithAVaultFileAndDataFolderAreVaults()
    {
        Assert.False(VaultCatalog.IsVaultFolder(_root));
        File.WriteAllText(Path.Combine(_root, "vault.cryptomator"), "jwt");
        Assert.False(VaultCatalog.IsVaultFolder(_root));
        Directory.CreateDirectory(Path.Combine(_root, "d"));
        Assert.True(VaultCatalog.IsVaultFolder(_root));
    }

    /// <summary>
    /// Every vault in Google Drive is in Windows Explorer while unlocked (there is no switch for it): a settings file of an
    /// earlier version with it off, or without the vault's Explorer folder, is read with it on and a folder given, and the
    /// folder chosen is kept (saved at once, so the next read does not choose another). Other vaults are left as they are.
    /// </summary>
    [Fact]
    public void EveryVaultInGoogleDriveIsShownInExplorerEvenFromAnOldSettingsFile()
    {
        var path = Path.Combine(_root, "settings.json");
        var shown = new VaultProfile { Name = "Shown", EncryptedFolder = "googledrive:aaa", ExplorerSync = true, SyncFolder = Path.Combine(_root, "CryptDrive", "Shown") };
        var off = new VaultProfile { Name = "Off", EncryptedFolder = "googledrive:bbb", ExplorerSync = false, SyncFolder = Path.Combine(_root, "CryptDrive", "Off") };
        var noFolder = new VaultProfile { Name = "仕事", EncryptedFolder = "googledrive:ccc", ExplorerSync = false };
        var elsewhere = new VaultProfile { Name = "Local", EncryptedFolder = Path.Combine(_root, "local-vault") };
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(new AppSettings { Vaults = [shown, off, noFolder, elsewhere] }));
        AppSettings.PathForTesting.Value = path;
        try
        {
            var read = AppSettings.Load().Vaults;
            Assert.Equal(shown, read[0]);
            Assert.True(read[1].ExplorerSync);
            Assert.Equal(off.SyncFolder, read[1].SyncFolder);
            Assert.True(read[2].ExplorerSync);
            Assert.Equal(Path.Combine(_root, "CryptDrive", "仕事"), read[2].SyncFolder);
            Assert.Equal(elsewhere, read[3]);
            // Kept: the file says so now, and saving settings without a folder gives the same one.
            Assert.Equal(read[2].SyncFolder, System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path))!.Vaults[2].SyncFolder);
            Directory.CreateDirectory(read[2].SyncFolder);
            File.WriteAllText(Path.Combine(read[2].SyncFolder, "placeholder.txt"), "x");
            Assert.Equal(read[2].SyncFolder, AppSettings.Load().Vaults[2].SyncFolder);
            // Saved by whatever code with it off, it is written on.
            (AppSettings.Load() with { Vaults = [off] }).Save();
            Assert.DoesNotContain("\"ExplorerSync\": false", File.ReadAllText(path));
            Assert.True(AppSettings.Load().Vaults.Single().ExplorerSync);
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: VaultImprovementsTests.cs (10 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Text;
using System.Windows;
using System.Windows.Controls;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The v1.0 owner's improvements: copying inside a vault on the cloud's side (nothing decrypted, downloaded or
/// uploaded), the Drive API's files.copy, the names of copies, opening a vault's folder under its own navigation-pane
/// entry, the default name of a new vault, the recovery key of an unlocked vault, and the new pages.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class VaultImprovementsTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "improvements", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A local storage that counts the bytes read and written through it, and the copies it made itself.</summary>
    private sealed class CountingStorage(IVaultStorage inner) : IVaultStorage
    {
        public long BytesRead, BytesWritten;
        public int Copies;
        public string Location => inner.Location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            TestReadSessions.Counted(await inner.OpenReadSessionAsync(path, expectedRevision, cancellationToken), read => Interlocked.Add(ref BytesRead, read));
        public void WriteAllBytes(string path, byte[] content) { BytesWritten += content.Length; inner.WriteAllBytes(path, content); }
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken)
        {
            BytesWritten += length;
            return inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        }
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
        {
            Copies++;
            return inner.CopyFileAsync(sourcePath, destinationPath, cancellationToken);
        }
        public void Dispose() => inner.Dispose();
    }

    private (NativeVault Vault, CountingStorage Storage) NewVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..6]), "password");
        var storage = new CountingStorage(new LocalVaultStorage(created.Folder));
        return (new NativeVault(storage, VaultKeys.UnlockWithPassword(created.Folder, "password")), storage);
    }

    private static async Task<string> Text(NativeVault vault, string path)
    {
        using var output = new MemoryStream();
        await vault.ReadAsync(path, output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    // ---------------------------------------------------------------- copying inside a vault

    [Fact]
    public async Task AFileIsCopiedByItsEncryptedContentsAloneWithANameForItsNewFolder()
    {
        var (vault, storage) = NewVault();
        using (vault)
        {
            await vault.WriteAsync("a.txt", new MemoryStream("hello vault"u8.ToArray()));
            await vault.CreateDirectoryAsync("docs");
            var (read, written) = (storage.BytesRead, storage.BytesWritten);
            await vault.CopyAsync("a.txt", "docs/b.txt");
            // Not a byte of the contents was read or written: the storage copied the encrypted file itself.
            Assert.Equal(read, storage.BytesRead);
            Assert.Equal(written, storage.BytesWritten);
            Assert.Equal(1, storage.Copies);
            Assert.Equal("hello vault", await Text(vault, "docs/b.txt"));
            Assert.Equal("hello vault", await Text(vault, "a.txt"));
            Assert.Equal(["b.txt"], (await vault.ListAsync("docs")).Select(entry => entry.Name));
            // The destination must not exist; a copy into the same folder under another name works too.
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("a.txt", "docs/b.txt"));
            await vault.CopyAsync("a.txt", "a - コピー.txt");
            Assert.Equal("hello vault", await Text(vault, "a - コピー.txt"));
        }
    }

    [Fact]
    public async Task LongNamesAreCopiedIntoAndOutOfTheirShortenedFolders()
    {
        var (vault, _) = NewVault();
        using (vault)
        {
            var longName = new string('長', 150) + ".txt";
            await vault.WriteAsync("short.txt", new MemoryStream("short"u8.ToArray()));
            // short (.c9r) → long (.c9s with name.c9s and contents.c9r)
            await vault.CopyAsync("short.txt", longName);
            Assert.Equal("short", await Text(vault, longName));
            // long (.c9s) → short (.c9r)
            await vault.CopyAsync(longName, "back.txt");
            Assert.Equal("short", await Text(vault, "back.txt"));
            Assert.Contains(longName, (await vault.ListAsync("")).Select(entry => entry.Name));
        }
    }

    [Fact]
    public async Task AFolderIsCopiedWithEverythingInItButNeverIntoItself()
    {
        var (vault, storage) = NewVault();
        using (vault)
        {
            await vault.CreateDirectoryAsync("photos");
            await vault.CreateDirectoryAsync("photos/2026");
            await vault.WriteAsync("photos/a.jpg", new MemoryStream([1, 2, 3]));
            await vault.WriteAsync("photos/2026/b.jpg", new MemoryStream([4, 5]));
            var read = storage.BytesRead;
            await vault.CopyAsync("photos", "archive/photos copy".Split('/')[1]);
            Assert.Equal(read, storage.BytesRead);
            Assert.Equal(2, storage.Copies);
            Assert.Equal(["2026", "a.jpg"], (await vault.ListAsync("photos copy")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["b.jpg"], (await vault.ListAsync("photos copy/2026")).Select(entry => entry.Name));
            // A new directory id: changing the copy leaves the original as it was.
            await vault.DeleteAsync("photos copy/a.jpg");
            Assert.Contains("a.jpg", (await vault.ListAsync("photos")).Select(entry => entry.Name));
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("photos", "photos/2026/inside"));
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("photos", "photos"));
        }
    }

    [Fact]
    public async Task TheExplorersFileSystemCopiesAndSaysWhichFolderChanged()
    {
        var (vault, _) = NewVault();
        var fileSystem = new NativeVaultFileSystem("fs", "test", vault);
        await using (fileSystem)
        {
            await vault.WriteAsync("a.txt", new MemoryStream("x"u8.ToArray()));
            var changed = new List<string>();
            fileSystem.Changed += changed.Add;
            await fileSystem.CopyAsync("a.txt", "new/a.txt");
            Assert.Contains("new", changed);
            Assert.NotNull(await fileSystem.FindAsync("new/a.txt"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => fileSystem.CopyAsync("missing.txt", "b.txt"));
        }
    }

    [Fact]
    public async Task GoogleDriveCopiesTheFileOnItsSideWithNoByteSentOrRead()
    {
        var drive = new MemoryDrive();
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "encrypted"u8.ToArray(), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "token.txt") };
        await storage.CopyFileAsync("a.c9r", "d/XY/b.c9r");
        Assert.Equal(1, drive.Copies);
        Assert.Equal(0, drive.ContentBytesSent);
        Assert.Equal(0, drive.ContentBytesRead);
        var copy = drive.Items.Values.Single(item => item.Name == "b.c9r");
        Assert.Equal("encrypted", Encoding.UTF8.GetString(copy.Content));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), copy.Modified);
        Assert.Equal("XY", drive.Items[copy.Parent!].Name);
        await Assert.ThrowsAsync<IOException>(() => storage.CopyFileAsync("a.c9r", "d/XY/b.c9r"));
    }

    [Fact]
    public void ACopyInTheSameFolderIsNamedAsWindowsExplorerNamesIt()
    {
        Loc.SetForTesting(Loc.Source);
        Assert.Equal("report - コピー.pdf", VaultExplorerWindow.CopyName(["report.pdf"], "report.pdf", isDirectory: false));
        Assert.Equal("report - コピー (2).pdf", VaultExplorerWindow.CopyName(["report.pdf", "report - コピー.pdf"], "report.pdf", isDirectory: false));
        Assert.Equal("写真 - コピー", VaultExplorerWindow.CopyName(["写真"], "写真", isDirectory: true));
        Assert.Equal(".env - コピー", VaultExplorerWindow.CopyName([".env"], ".env", isDirectory: false));
        Loc.SetForTesting("en");
        Assert.Equal("report - Copy.pdf", VaultExplorerWindow.CopyName(["report.pdf"], "report.pdf", isDirectory: false));
    }

    // ---------------------------------------------------------------- Windows Explorer under the vault's own entry

    [Fact]
    public void AFolderIsOpenedUnderTheSyncRootItIsIn()
    {
        var root = Path.Combine(_root, "CryptDrive", "保管庫");
        string? Clsid(string folder) => string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ? "{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}" : null;
        Assert.Equal(("{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}", ""), AppIcon.ShellLocation(root, Clsid));
        Assert.Equal(("{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}", @"写真\2026"), AppIcon.ShellLocation(Path.Combine(root, "写真", "2026"), Clsid));
        Assert.Null(AppIcon.ShellLocation(Path.Combine(_root, "elsewhere"), Clsid));
        Assert.Equal("", AppIcon.RelativeInside(root, root + "\\"));
        Assert.Equal(@"a\b", AppIcon.RelativeInside(root, Path.Combine(root, "a", "b")));
    }

    // ---------------------------------------------------------------- a new vault's name, the recovery key

    [Fact]
    public void ANewVaultIsCalledVaultInEachLanguageNumberedWhenTaken()
    {
        Loc.SetForTesting(Loc.Source);
        Assert.Equal("保管庫", CryptDriveWindow.DefaultVaultName([]));
        Assert.Equal("保管庫 2", CryptDriveWindow.DefaultVaultName(["保管庫"]));
        Assert.Equal("保管庫 3", CryptDriveWindow.DefaultVaultName(["保管庫", "保管庫 2", "CryptDrive"]));
        foreach (var (language, name) in new[] { ("en", "Vault"), ("de", "Tresor"), ("ko", "보관함"), ("zh-Hans", "保险库"), ("zh-Hant", "保管庫") })
        {
            Loc.SetForTesting(language);
            Assert.Equal(name, CryptDriveWindow.DefaultVaultName([]));
            Assert.Equal($"{name} 2", CryptDriveWindow.DefaultVaultName([name]));
        }
        // The new vault's default place in Google Drive stays "/My Drive/CryptDrive".
        Assert.Equal("/My Drive/CryptDrive", GoogleDriveVaults.DefaultParentPath);
        Assert.Equal("/My Drive/CryptDrive/保管庫", new DriveFolder("x", GoogleDriveVaults.DefaultParentPath).PathOf("保管庫"));
        Assert.Equal("/My Drive/保管庫", new DriveFolder("root", "/My Drive").PathOf("保管庫"));
    }

    /// <summary>
    /// The default name left as it is follows another language chosen while "新しい保管庫を作成" is open (it stayed
    /// "保管庫" on the German page: found on screen, live E2E); a name typed stays as typed.
    /// </summary>
    [Fact]
    public void AnUntouchedDefaultNameFollowsTheLanguage()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings().Save();
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                var window = new CryptDriveWindow(_ => null, () => []);
                try
                {
                    TextBox Name(StackPanel page) => All<TextBox>(page).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "VaultName");
                    Loc.SetForTesting(Loc.Source);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("保管庫", Name(page).Text);
                    // (a step on and back, as the steps keep what is typed)
                    Name(page).Text = "保管庫";
                    Loc.SetForTesting("de");
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("Tresor", Name(page).Text);
                    Name(page).Text = "Familienfotos";
                    Loc.SetForTesting("en");
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("Familienfotos", Name(page).Text);
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
        }
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    [Fact]
    public void TheRecoveryKeyIsShownOnlyAfterThePasswordEvenWhileTheVaultIsUnlocked()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "rk"), "password");
        var profile = new VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = created.Folder };
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var expected = VaultKeys.RecoveryKey(key);
        WindowPagesTests.OnSta(() =>
        {
            var window = new CryptDriveWindow(_ => null, () => []);
            try
            {
                // Unlocked (its key in memory, as with automatic unlocking): the password is still asked first.
                NativeUnlock.UnlockWithPassword(profile, "password", remember: false);
                Assert.True(NativeUnlock.HasKeyInMemory(profile));
                var asked = 0;
                string? shown = null;
                // Canceled: nothing is shown.
                Assert.False(window.ShowRecoveryKey(profile, () => { asked++; return null; }, key => shown = key));
                Assert.Equal(1, asked);
                Assert.Null(shown);
                // A wrong password shows nothing either.
                Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => window.ShowRecoveryKey(profile, () => { asked++; return "wrong"; }, key => shown = key));
                Assert.Equal(2, asked);
                Assert.Null(shown);
                // The right one shows it.
                Assert.True(window.ShowRecoveryKey(profile, () => { asked++; return "password"; }, key => shown = key));
                Assert.Equal(3, asked);
                Assert.Equal(expected, shown);
                // Locked: the same.
                NativeUnlock.Lock(profile);
                shown = null;
                Assert.True(window.ShowRecoveryKey(profile, () => { asked++; return "password"; }, key => shown = key));
                Assert.Equal(4, asked);
                Assert.Equal(expected, shown);
            }
            finally
            {
                NativeUnlock.Forget(profile);
                window.AllowClose = true;
                window.Close();
            }
        });
        Loc.SetForTesting(Loc.Source);
        var points = Dialogs.RecoveryKeyPoints.Split('\n');
        Assert.Equal(3, points.Length);
        Assert.All(points, point => Assert.StartsWith("・", point));
        Assert.Equal("・パスワードを変更しても回復キーは変わりません。あとから「設定」でパスワードを入力すればいつでも確認できます。", points[1]);
        Assert.DoesNotContain(points, point => point.Contains("解錠していれば"));
    }
}
}

// ============================================================================
// Consolidated from: VaultRemovalTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Diagnostics;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Taking a vault off this PC ("一覧から削除") and deleting it: the vault's folder on this PC goes with the vault's files
/// in it (files kept or opened here too, each still as it was found in sync with the vault), never what a link inside it
/// points at, never a folder that is not the vault's own, and never a file not in Google Drive yet (LocalCleanup).
/// </summary>
public sealed class VaultRemovalTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "removal", Guid.NewGuid().ToString("N"));

    public VaultRemovalTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A junction (no privilege needed, unlike a symbolic link), made without a window; false when it could not be made.</summary>
    private static bool Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        mklink.WaitForExit(10_000);
        return Directory.Exists(link);
    }

    [Fact]
    public void AVaultsFolderGoesWithTheVaultsFilesButNeverWhatALinkPointsAt()
    {
        var folder = Path.Combine(_root, "CryptDrive", "保管庫");
        Directory.CreateDirectory(Path.Combine(folder, "Docs", "Deep"));
        Directory.CreateDirectory(Path.Combine(folder, "Empty", "Inside"));
        // The vault's files kept or opened here (their data on this PC), a read-only one (git's objects), a hidden one.
        File.WriteAllText(Path.Combine(folder, "kept.txt"), "kept on this PC");
        File.WriteAllText(Path.Combine(folder, "Docs", "Deep", "opened.pdf"), "opened");
        var readOnly = Path.Combine(folder, "Docs", "object");
        File.WriteAllText(readOnly, "git object");
        File.SetAttributes(readOnly, FileAttributes.ReadOnly);
        var hidden = Path.Combine(folder, "desktop.ini");
        File.WriteAllText(hidden, "[.ShellClassInfo]");
        File.SetAttributes(hidden, FileAttributes.Hidden | FileAttributes.System);
        var verified = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).Select(path => LocalCleanup.Verified.InSync(path)).OfType<LocalCleanup.Verified>().ToList();
        Assert.Equal(4, verified.Count);

        Assert.True(VaultCatalog.DeleteVaultFolder(folder, [], verified, []));
        Assert.False(Directory.Exists(folder));
        Assert.True(Directory.Exists(Path.Combine(_root, "CryptDrive")));
        // A folder already gone is fine too.
        Assert.True(VaultCatalog.DeleteVaultFolder(folder, [], [], []));
    }

    [Fact]
    public void WhatIsNotOnTheListStaysWithItsFolders()
    {
        var folder = Path.Combine(_root, "CryptDrive", "保管庫");
        Directory.CreateDirectory(Path.Combine(folder, "Docs"));
        Directory.CreateDirectory(Path.Combine(folder, ".venv", "Lib"));
        var sent = Path.Combine(folder, "Docs", "sent.txt");
        File.WriteAllText(sent, "in the vault");
        var changed = Path.Combine(folder, "Docs", "changed.txt");
        File.WriteAllText(changed, "in the vault");
        var verified = new[] { sent, changed }.Select(path => LocalCleanup.Verified.InSync(path)).OfType<LocalCleanup.Verified>().ToList();
        // Changed after it was found in the vault, made here a moment ago, kept on this PC only on purpose: never the vault's.
        File.WriteAllText(changed, "changed here since");
        File.SetLastWriteTimeUtc(changed, DateTime.UtcNow.AddMinutes(5));
        var madeSince = Path.Combine(folder, "made-since.txt");
        File.WriteAllText(madeSince, "made after the check");
        // Links inside it point at folders that are not the vault's: they stay, with what is in them.
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        var outsideFile = Path.Combine(outside, "mine.txt");
        File.WriteAllText(outsideFile, "not the vault's");
        var hasJunction = Junction(Path.Combine(folder, "Docs", "Junction"), outside);
        // A list that names a file outside the folder is not followed out of it.
        var elsewhere = Path.Combine(_root, "elsewhere.txt");
        File.WriteAllText(elsewhere, "not in the folder");

        Assert.False(VaultCatalog.DeleteVaultFolder(folder, [], [.. verified, LocalCleanup.Verified.InSync(elsewhere)!], [".venv"]));

        Assert.False(File.Exists(sent));
        Assert.Equal("changed here since", File.ReadAllText(changed));
        Assert.Equal("made after the check", File.ReadAllText(madeSince));
        Assert.True(Directory.Exists(Path.Combine(folder, ".venv", "Lib")));
        Assert.Equal("not the vault's", File.ReadAllText(outsideFile));
        Assert.True(File.Exists(elsewhere));
        Assert.True(hasJunction, "the junction of the test could not be made");
        Assert.True(Directory.Exists(Path.Combine(folder, "Docs", "Junction")));
    }

    [Fact]
    public void AFolderThatIsNotTheVaultsOwnIsNeverDeleted()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var other = new VaultProfile { Id = "other", SyncFolder = Path.Combine(_root, "CryptDrive", "Other") };
        foreach (var refused in new[]
                 {
                     "", "relative\\folder", Path.GetPathRoot(_root)!, Path.Combine(Path.GetPathRoot(_root)!, "OnlyOneLevel"),
                     profile, VaultCatalog.DefaultSyncParent, Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                     Path.Combine(_root, "CryptDrive"), other.SyncFolder, Path.Combine(other.SyncFolder, "Inside")
                 })
        {
            Assert.NotNull(VaultCatalog.VaultFolderDeletionProblem(refused, [other]));
            if (refused.Length > 0 && Path.IsPathFullyQualified(refused) && Directory.Exists(refused))
                Assert.False(VaultCatalog.DeleteVaultFolder(refused, [other], [], []));
        }
        Assert.True(Directory.Exists(profile));
        Assert.Null(VaultCatalog.VaultFolderDeletionProblem(Path.Combine(_root, "CryptDrive", "Mine"), [other]));
        Assert.Null(VaultCatalog.VaultFolderDeletionProblem(Path.Combine(VaultCatalog.DefaultSyncParent, "保管庫"), [other]));
    }

    [Fact]
    public void FilesNotSentYetAreFoundWithoutOpeningThem()
    {
        var folder = Path.Combine(_root, "Vault");
        Assert.False(CloudFilesProvider.HasUnsentFiles(folder, []));
        Directory.CreateDirectory(Path.Combine(folder, "Empty", "Inside"));
        Assert.False(CloudFilesProvider.HasUnsentFiles(folder, []));
        // A file of a folder kept on this PC only on purpose (.venv) is not waiting to be sent.
        Directory.CreateDirectory(Path.Combine(folder, ".venv"));
        File.WriteAllText(Path.Combine(folder, ".venv", "pyvenv.cfg"), "home");
        Assert.False(CloudFilesProvider.HasUnsentFiles(folder, [".venv"]));
        // A file made here that is no placeholder (never sent) is.
        File.WriteAllText(Path.Combine(folder, "Empty", "new.txt"), "made here");
        Assert.True(CloudFilesProvider.HasUnsentFiles(folder, [".venv"]));
        // A link is not followed: what it points at is not the vault's.
        File.Delete(Path.Combine(folder, "Empty", "new.txt"));
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "mine.txt"), "x");
        if (Junction(Path.Combine(folder, "Junction"), outside)) Assert.False(CloudFilesProvider.HasUnsentFiles(folder, [".venv"]));
    }
}
}

// ============================================================================
// Consolidated from: VaultSearchBenchmarkTests.cs (3 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// A vault of 5,000 encrypted files in 120 folders, in a Google Drive in memory behind the real Drive API code
/// (<see cref="MemoryDrive"/>, <see cref="DriveApi"/>, <see cref="DriveVaultStorage"/>, <see cref="NativeVault"/>), made
/// once for the tests of this class: Japanese titles, deep folders, names long enough for .c9s, and a hidden folder.
/// </summary>
public sealed class SearchBenchmarkVault : IAsyncLifetime
{
    public const int FileCount = 5000;
    public const int FolderCount = 120;
    public const string Oniichan = "お兄ちゃんはおしまい！ (2023)";
    public const string ReZero = "Re：ゼロから始める異世界生活 (2016)";
    public const string ReZeroExtra = "Re：ゼロから始める異世界生活 S02E26 ノンクレジットED.mkv";
    /// <summary>A name whose encrypted form is longer than 220 characters (kept as a .c9s folder).</summary>
    public static readonly string LongFolder = "とても長い名前のフォルダー" + string.Concat(Enumerable.Repeat("長いフォルダー名前", 7));
    public static readonly string LongFile = "とても長い名前のファイル" + string.Concat(Enumerable.Repeat("長いファイルの名前", 7)) + " S02E26.txt";

    internal readonly MemoryDrive Drive = new();
    public readonly byte[] Key = Convert.FromHexString(new string('5', 64) + new string('a', 64));
    public readonly string Location = VaultStorage.GoogleDrivePrefix + "bench-" + Guid.NewGuid().ToString("N");
    public readonly string Root = Path.Combine(TestIsolation.Root, "search-bench-" + Guid.NewGuid().ToString("N"));
    public TimeSpan PopulateTime { get; private set; }
    public int Folders { get; private set; }
    public int Files { get; private set; }

    /// <summary>A storage of the vault that knows nothing yet (as after starting CryptDrive).</summary>
    public DriveVaultStorage NewStorage() =>
        new(Drive.Api(), MemoryDrive.RootId, Location) { PageTokenFile = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".txt") };

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Root);
        var watch = Stopwatch.StartNew();
        var storage = NewStorage();
        await storage.WriteAllBytesAsync("vault.cryptomator", Encoding.ASCII.GetBytes(CryptomatorVaultCreator.VaultConfig(Key[..32], Key[32..], Guid.NewGuid().ToString())));
        await storage.CreateDirectoryAsync("d/" + CryptomatorVaultCreator.RootDirectory(Key[..32], Key[32..]).Insert(2, "/"));
        var vault = new NativeVault(storage, Key);
        var folders = new List<string>
        {
            Oniichan, Oniichan + "/Season 01",
            ReZero, ReZero + "/Season 01", ReZero + "/Season 02", ReZero + "/Extras",
            ".hidden", LongFolder, "Deep", "Deep/Level1", "Deep/Level1/Level2", "Deep/Level1/Level2/Level3"
        };
        for (var show = 1; folders.Count < FolderCount; show++)
        {
            folders.Add($"Show {show:000}");
            folders.Add($"Show {show:000}/Season 01");
            folders.Add($"Show {show:000}/Season 02");
        }
        folders = folders.Take(FolderCount).ToList();
        foreach (var folder in folders) await vault.CreateDirectoryAsync(folder);

        var files = new List<string>();
        for (var episode = 1; episode <= 12; episode++) files.Add($"{Oniichan}/Season 01/第{episode:00}話.mkv");
        for (var episode = 1; episode <= 25; episode++) files.Add($"{ReZero}/Season 01/S01E{episode:00}.mp4");
        for (var episode = 1; episode <= 26; episode++) files.Add($"{ReZero}/Season 02/S02E{episode:00}.mp4");
        files.Add($"{ReZero}/Extras/{ReZeroExtra}");
        files.Add(".hidden/secret S02E26.mkv");
        files.Add($"{LongFolder}/{LongFile}");
        files.Add("Deep/Level1/Level2/Level3/deep S02E26 note.txt");
        var generic = folders.Where(folder => folder.StartsWith("Show ", StringComparison.Ordinal) && folder.Contains('/')).ToList();
        for (var index = 0; files.Count < FileCount; index++)
            files.Add($"{generic[index % generic.Count]}/Episode {index / generic.Count + 1:000}.mkv");

        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (file, token) =>
            await vault.WriteAsync(file, new MemoryStream(Encoding.UTF8.GetBytes(file.Length.ToString())), token));
        Folders = folders.Count;
        Files = files.Count;
        PopulateTime = watch.Elapsed;
        vault.Dispose();
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        return Task.CompletedTask;
    }
}

/// <summary>
/// The search of a whole vault: a cold search lists the vault's encrypted tree in a handful of bulk requests, a warm one
/// answers from memory within milliseconds, the index kept on this PC is encrypted (not a byte of a name in it) and
/// serves the next unlock without a download, changes made through the vault show at once, and the explorer searches
/// off its thread and opens a result's folder with it selected.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class VaultSearchBenchmarkTests(SearchBenchmarkVault bench, ITestOutputHelper output) : IClassFixture<SearchBenchmarkVault>
{
    private static readonly string S02E26 = SearchBenchmarkVault.ReZero + "/Season 02/S02E26.mp4";

    [Fact]
    public async Task Listing_many_folders_at_once_asks_fifty_per_request_and_reads_every_page()
    {
        var drive = new MemoryDrive { PageSize = 7 };
        var parents = Enumerable.Range(0, 60).Select(index => drive.Add(MemoryDrive.RootId, $"p{index}", true)).ToList();
        for (var index = 0; index < 60; index++)
            for (var child = 0; child < index % 4; child++) drive.Add(parents[index].Id, $"c{child}", false);
        var before = drive.ListRequests;
        var listed = await drive.Api().ListParentsAsync([.. parents.Select(parent => parent.Id), parents[0].Id], CancellationToken.None);
        Assert.Equal(60, listed.Count);
        for (var index = 0; index < 60; index++) Assert.Equal(index % 4, listed[parents[index].Id].Count);
        // The first 50 folders hold 73 children (11 pages of 7), the other 10 hold 17 (3 pages).
        Assert.Equal(11 + 3, drive.ListRequests - before);
        Assert.Empty(await drive.Api().ListParentsAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task A_vault_of_5000_files_is_searched_in_a_few_bulk_requests_then_from_memory_and_from_its_encrypted_copy()
    {
        output.WriteLine($"vault: {bench.Files} files in {bench.Folders} folders, uploaded (encrypted) in {bench.PopulateTime.TotalSeconds:0.0} s");
        Assert.Equal(SearchBenchmarkVault.FileCount, bench.Files);
        Assert.Equal(SearchBenchmarkVault.FolderCount, bench.Folders);
        var drive = bench.Drive;

        // ---- cold: a storage that knows nothing, no copy on this PC
        var vault = new NativeVault(bench.NewStorage(), bench.Key);
        var fileSystem = new NativeVaultFileSystem("bench", "Bench", vault);
        if (vault.SearchIndexFile is { } stale && File.Exists(stale)) File.Delete(stale);
        var (lists, media) = (drive.ListRequests, drive.MediaRequests);
        var watch = Stopwatch.StartNew();
        var found = await fileSystem.SearchAsync("", "S02E26");
        var cold = watch.Elapsed;
        var coldLists = drive.ListRequests - lists;
        var coldMedia = drive.MediaRequests - media;
        output.WriteLine($"cold search: {cold.TotalMilliseconds:0} ms, {coldLists} files.list requests, {coldMedia} small files read (dir.c9r, name.c9s), {vault.SearchIndexFoldersForTesting} folders indexed");
        // (one folder at a time would be over 120 listings of the encrypted folders, and as many of their entries)
        Assert.True(coldLists <= 25, $"{coldLists} files.list requests");
        Assert.Equal(bench.Folders + 1, vault.SearchIndexFoldersForTesting);
        string[] expected = [".hidden/secret S02E26.mkv", "Deep/Level1/Level2/Level3/deep S02E26 note.txt", $"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}", S02E26,
            $"{SearchBenchmarkVault.LongFolder}/{SearchBenchmarkVault.LongFile}"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Select(item => item.Path).Order(StringComparer.Ordinal));
        Assert.All(found, item => Assert.False(item.IsDirectory));

        // The folder and below it only; every word; any case; hidden items left out by the explorer's pane.
        var inside = await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "話");
        Assert.Equal(12, inside.Count);
        Assert.All(inside, item => Assert.StartsWith(SearchBenchmarkVault.Oniichan + "/Season 01/第", item.Path));
        Assert.Equal([SearchBenchmarkVault.Oniichan + "/Season 01"], (await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "season")).Select(item => item.Path));
        Assert.Empty(await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "お兄ちゃん"));
        Assert.Single(await fileSystem.SearchAsync("", "お兄ちゃん"));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}"], (await fileSystem.SearchAsync("", "ゼロ S02E26")).Select(item => item.Path));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}"], (await fileSystem.SearchAsync("", "s02e26　ノンクレジット")).Select(item => item.Path));
        Assert.Equal(found.Count, (await fileSystem.SearchAsync("", "s02e26")).Count);
        Assert.Single(await fileSystem.SearchAsync("", "長いファイルの名前"));
        Assert.Equal([SearchBenchmarkVault.LongFolder], (await fileSystem.SearchAsync("", "長いフォルダー名前")).Select(item => item.Path));
        var pane = new ExplorerPane(new ExplorerLocation("bench", "")) { ShowHidden = false };
        Assert.DoesNotContain(pane.Sorted(found, alreadyFiltered: true), item => item.Path.StartsWith(".hidden/", StringComparison.Ordinal));
        Assert.Equal(found.Count - 1, pane.Sorted(found, alreadyFiltered: true).Count());

        // ---- warm: 10 searches of all 5,000 files, from memory
        lists = drive.ListRequests;
        string[] queries = ["S02E26", "第05話", "episode 042", "season", "ゼロ", "mkv", "Show 017", "長い", "deep note", "zzz nothing"];
        watch.Restart();
        foreach (var query in queries) _ = await fileSystem.SearchAsync("", query);
        var warm = watch.Elapsed.TotalMilliseconds / queries.Length;
        output.WriteLine($"warm search (in memory): {warm:0.00} ms on average over {queries.Length} searches of {bench.Files} files");
        Assert.True(warm < 20, $"{warm} ms");
        Assert.Equal(lists, drive.ListRequests);

        // ---- locked: nothing of the index stays, and its copy on this PC holds no name in the clear
        var file = vault.SearchIndexFile!;
        await fileSystem.DisposeAsync();
        Assert.Equal(0, vault.SearchIndexFoldersForTesting);
        Assert.True(vault.SearchIndexKeyWipedForTesting);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.SearchAsync("", "S02E26"));
        var sealedIndex = await File.ReadAllBytesAsync(file);
        output.WriteLine($"encrypted index on this PC: {sealedIndex.Length:N0} bytes ({Path.GetFileName(file)})");
        Assert.Equal("CDSI"u8.ToArray(), sealedIndex[..4]);
        foreach (var plain in new[] { "お兄ちゃん", "S02E26", "Season", "Episode", "ゼロ", "secret", "Deep", "とても長い名前" })
        {
            Assert.Equal(-1, sealedIndex.AsSpan().IndexOf(Encoding.UTF8.GetBytes(plain)));
            Assert.Equal(-1, sealedIndex.AsSpan().IndexOf(Encoding.Unicode.GetBytes(plain)));
        }
        Assert.DoesNotContain("S02E26", Path.GetFileName(file));

        // ---- unlocked again (a fresh start: a storage that knows nothing): answered from the encrypted copy
        var again = new NativeVault(bench.NewStorage(), bench.Key);
        await using var reopened = new NativeVaultFileSystem("bench", "Bench", again);
        (lists, media) = (drive.ListRequests, drive.MediaRequests);
        watch.Restart();
        var fromCopy = await reopened.SearchAsync("", "S02E26");
        var copyTime = watch.Elapsed.TotalMilliseconds;
        output.WriteLine($"search from the encrypted copy after unlocking: {copyTime:0.0} ms, {drive.MediaRequests - media} downloads");
        Assert.Equal(found.Select(item => item.Path).Order(), fromCopy.Select(item => item.Path).Order());
        Assert.True(copyTime < 100, $"{copyTime} ms");
        // (no dir.c9r nor anything else downloaded; the look behind the copy below has begun meanwhile, and lists only)
        Assert.Equal(media, drive.MediaRequests);
        // The vault is looked at again behind it: in bulk, and no folder's id downloaded again (unchanged: taken over).
        await again.SearchIndexIdleForTesting();
        output.WriteLine($"look behind the copy: {drive.ListRequests - lists} files.list requests, {drive.MediaRequests - media} downloads");
        Assert.True(drive.ListRequests - lists <= 25);
        Assert.Equal(media, drive.MediaRequests);

        // ---- changes made through the vault show in the next search at once
        var upload = Path.Combine(bench.Root, "新作.mp4");
        await File.WriteAllTextAsync(upload, "new");
        await reopened.WriteAsync($"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4", new LocalTransferSource(upload));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4"], (await reopened.SearchAsync("", "S02E27")).Select(item => item.Path));

        await reopened.MoveAsync("Show 001/Season 01/Episode 001.mkv", "Deep/Level1/Moved ZZZ.mkv");
        Assert.Equal(["Deep/Level1/Moved ZZZ.mkv"], (await reopened.SearchAsync("", "ZZZ")).Select(item => item.Path));
        Assert.Empty(await reopened.SearchAsync("Show 001/Season 01", "Episode 001"));
        await reopened.MoveAsync("Deep/Level1", "Level1 moved");
        Assert.Equal(["Level1 moved/Moved ZZZ.mkv"], (await reopened.SearchAsync("", "ZZZ")).Select(item => item.Path));
        Assert.Equal(["Level1 moved/Level2/Level3/deep S02E26 note.txt"], (await reopened.SearchAsync("", "deep note")).Select(item => item.Path));

        await reopened.CopyAsync($"{SearchBenchmarkVault.Oniichan}/Season 01/第01話.mkv", "Deep/第01話 コピー.mkv");
        Assert.Equal(["Deep/第01話 コピー.mkv", $"{SearchBenchmarkVault.Oniichan}/Season 01/第01話.mkv"], (await reopened.SearchAsync("", "第01話")).Select(item => item.Path).Order(StringComparer.Ordinal));

        await reopened.DeleteAsync($"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}");
        Assert.Empty(await reopened.SearchAsync("", "ノンクレジット"));
        await reopened.DeleteAsync("Level1 moved");
        Assert.Empty(await reopened.SearchAsync("", "ZZZ"));

        // (the changes are back where they were for the other tests of the vault)
        await reopened.CopyAsync("Deep/第01話 コピー.mkv", $"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}");
        await reopened.DeleteAsync("Deep/第01話 コピー.mkv");
        await reopened.DeleteAsync($"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4");
    }

    // ---------------------------------------------------------------- the explorer

    private static void Pump(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(50);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(2);
        }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void The_explorer_searches_the_5000_files_off_its_thread_and_opens_a_results_folder_with_it_selected()
    {
        var storage = bench.NewStorage();
        VaultStorage.Register(storage);
        var vault = new VaultProfile { Name = "Anime", EncryptedFolder = bench.Location, DrivePath = "/My Drive/CryptDrive/Anime" };
        AppSettings.PathForTesting.Value = Path.Combine(bench.Root, "settings-" + Guid.NewGuid().ToString("N") + ".json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, bench.Key.ToArray(), remember: false);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
            try
            {
                Wait(window.LoadForTesting());
                var watch = Stopwatch.StartNew();
                Wait(window.SearchForTesting("S02E26"));
                output.WriteLine($"explorer: \"S02E26\" typed to results drawn {watch.Elapsed.TotalMilliseconds:0} ms (of which {VaultExplorerWindow.SearchDelay.TotalMilliseconds:0} ms waiting for typing to pause; vault search to rows drawn {window.LastSearchMillisecondsForTesting:0.0} ms)");
                var paths = window.RowsForTesting.Select(row => row.Path).ToList();
                Assert.Contains(S02E26, paths);
                // (hidden items are off: the one in ".hidden" is not shown)
                Assert.DoesNotContain(paths, path => path.StartsWith(".hidden/", StringComparison.Ordinal));
                Assert.Equal(4, paths.Count);
                var row = window.RowsForTesting.Single(shown => shown.Path == S02E26);
                Assert.EndsWith(@"Season 02", row.FolderTip);
                Assert.Equal(Loc.F("{0} 個の項目", 4), window.NoticeForTesting.Status);

                // Typed again: the second search is warm.
                watch.Restart();
                Wait(window.SearchForTesting("Episode 0"));
                output.WriteLine($"explorer: \"Episode 0\" ({window.RowsForTesting.Count} results) vault search to rows drawn {window.LastSearchMillisecondsForTesting:0.0} ms");
                Assert.True(window.RowsForTesting.Count > 1000);
                Wait(window.SearchForTesting("S02E26"));

                // "ファイルの場所を開く": its folder, with it selected.
                var menu = window.ListMenuForTesting(window.RowsForTesting.Single(shown => shown.Path == S02E26));
                var open = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => item.Header as string == "ファイルの場所を開く");
                // (right under "開く", below the tiles and their line)
                Assert.Equal(3, menu.Items.IndexOf(open));
                open.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Wait(window.MenuActionForTesting);
                Assert.Equal(new ExplorerLocation(vault.Id, SearchBenchmarkVault.ReZero + "/Season 02"), window.LocationForTesting);
                Assert.Equal("S02E26.mp4", Assert.IsType<ExplorerRow>(window.ListForTesting.SelectedItem).Name);
                Assert.Equal(26, window.RowsForTesting.Count);
                Assert.Null(window.RowsForTesting[0].FolderTip);
                // (no such item on the menu outside search results)
                Assert.DoesNotContain(window.ListMenuForTesting(window.RowsForTesting[0]).Items.OfType<System.Windows.Controls.MenuItem>(), item => item.Header as string == "ファイルの場所を開く");

                // Nothing found; the box emptied shows the folder again at once.
                Wait(window.SearchForTesting("zzz-nothing"));
                Assert.Empty(window.RowsForTesting);
                Assert.Contains(Loc.T("条件に一致する項目はありません。"), window.NoticeForTesting.Notice);
                Wait(window.SearchForTesting(""));
                Assert.Equal(26, window.RowsForTesting.Count);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}
}

// ============================================================================
// Consolidated from: AstraBackendFixesTests.cs (16 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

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
}

// ============================================================================
// Consolidated from: AstraDeepAudit6FixesTests.cs (16 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using CryptDrive.Windows;
using DokanNet;
using Vanara.PInvoke;
using Xunit;
using static Vanara.PInvoke.CldApi;
using DokanFileAccess = DokanNet.FileAccess;

/// <summary>
/// Deterministic regression tests for the 6 curated CryptDrive fixes (C2-2, X-1, X-2, X-3, X-4, X-5).
/// </summary>
public sealed class AstraDeepAudit6FixesTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, "astra-6fixes-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private DriveVaultStorage CreateDriveStorage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".page") };

    private static string LongName(string prefix) => prefix + "-" + new string('a', 190) + ".txt";

    // ---------------------------------------------------------------- C2-2: FetchPlaceholders partial batch + _failedDirectories clear race

    [Fact]
    public async Task C2_2_fetch_placeholders_records_failed_directory_on_per_entry_and_overall_batch_failures()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "c2-2-fetch")).FullName;
        var entries = Enumerable.Range(0, 70)
            .Select(i => new VaultEntry($"dir/file-{i:D3}.txt", false, 10, DateTime.UtcNow, ObjectId: $"obj-{i}", Revision: $"rev-{i}"))
            .ToList();

        // Case 1: CfExecute returns S_OK overall, but entry #5 inside the 64-entry batch has individual Result = E_FAIL.
        await using var backend1 = new ListingOnlyBackend(entries);
        var fakePlaceholders1 = new FakeMadePlaceholderSystem();
        using var provider1 = new CloudFilesProvider(syncRoot, backend1)
        {
            VaultId = "v-c2-2-1",
            BaselineFile = Path.Combine(_root, "c2-2-1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders1,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                var tp = opParams.TransferPlaceholders;
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    var failedEntry = tp.EntriesProcessed == 0 && i == 5;
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)(failedEntry ? HRESULT.E_FAIL : HRESULT.S_OK));
                    Marshal.WriteInt64(ptr, (int)usnOffset, failedEntry ? 0L : 100L + i);
                }
                return HRESULT.S_OK;
            }
        };

        await provider1.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));

        Assert.Contains("dir", provider1.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-000.txt", out var b0) && b0 is not null);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-005.txt", out var b5) && b5 is null);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-069.txt", out var b69) && b69 is not null);

        // Case 2: Non-last batch fails overall (HRESULT.E_FAIL): only CreateUsn != 0 entries record baselines; last batch also fails overall.
        await using var backend2 = new ListingOnlyBackend(entries);
        var fakePlaceholders2 = new FakeMadePlaceholderSystem();
        var calls = 0;
        using var provider2 = new CloudFilesProvider(syncRoot, backend2)
        {
            VaultId = "v-c2-2-2",
            BaselineFile = Path.Combine(_root, "c2-2-2.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders2,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                calls++;
                var tp = opParams.TransferPlaceholders;
                if (tp.PlaceholderCount == 0) return HRESULT.S_OK; // catch fallback completion
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    // On batch 1: entry 0 succeeded with CreateUsn != 0; entry 1 has S_OK but CreateUsn == 0 (must NOT get baseline).
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)(i <= 1 ? HRESULT.S_OK : HRESULT.E_FAIL));
                    Marshal.WriteInt64(ptr, (int)usnOffset, (tp.EntriesProcessed == 0 && i == 0) ? 777L : 0L);
                }
                return HRESULT.E_FAIL;
            }
        };

        await provider2.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));

        Assert.Equal(3, calls); // batch 1 + batch 2 (throws on isLast) + catch error completion
        Assert.Contains("dir", provider2.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-000.txt", out var b20) && b20 is not null);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-001.txt", out var b21) && b21 is null);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-064.txt", out var b264) && b264 is null);

        // Case 3 (D8): Error 363 (0x8007016B) only on batch & per-entry results must NOT be enqueued for every-minute retry.
        await using var backend3 = new ListingOnlyBackend(entries.Take(5).ToList());
        var fakePlaceholders3 = new FakeMadePlaceholderSystem();
        var error363 = new HRESULT(unchecked((int)0x8007016B));
        using var provider3 = new CloudFilesProvider(syncRoot, backend3)
        {
            VaultId = "v-c2-2-3",
            BaselineFile = Path.Combine(_root, "c2-2-3.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders3,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                var tp = opParams.TransferPlaceholders;
                if (tp.PlaceholderCount == 0) return HRESULT.S_OK;
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)error363);
                    Marshal.WriteInt64(ptr, (int)usnOffset, 0L);
                }
                return error363;
            }
        };

        await provider3.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));
        Assert.DoesNotContain("dir", provider3.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task C2_2_refresh_round_removes_only_snapshotted_failed_directories_preserving_concurrent_additions()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "c2-2-refresh")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "stale-dir"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "concurrent-dir"));

        var visited = new List<string>();
        await using var backend = new ListingOnlyBackend([], onList: dir => visited.Add(dir));

        CloudFilesProvider? provider = null;
        var feedCall = 0;
        provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-c2-2-race",
            BaselineFile = Path.Combine(_root, "c2-2-race.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ =>
            {
                var n = Interlocked.Increment(ref feedCall);
                return Task.FromResult<IReadOnlyCollection<string>?>(n == 1 ? null : []);
            },
            AfterFailedDirectoriesSnapshotForTesting = () =>
            {
                if (feedCall == 2)
                    provider!.MarkFailedDirectoryForTesting("concurrent-dir");
            }
        };
        using (provider)
        {
            // Round 1: full look sets _lastFullLookUtc.
            Assert.True(await provider.FirstRefreshAsync());
            visited.Clear();

            // Seed "stale-dir" as failed before Round 2; "concurrent-dir" arrives AFTER snapshot and BEFORE drain.
            provider.MarkFailedDirectoryForTesting("stale-dir");
            Assert.True(await provider.RefreshRoundAsync());

            Assert.Contains("stale-dir", visited, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("stale-dir", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("concurrent-dir", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

            // Round 3: "concurrent-dir" MUST be reconciled because Round 2 did not wipe it with Clear().
            visited.Clear();
            Assert.True(await provider.RefreshRoundAsync());
            Assert.Contains("concurrent-dir", visited, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(provider.FailedDirectoriesForTesting);
        }
    }

    // ---------------------------------------------------------------- X-1: 0-byte corrupted header authentication

    [Fact]
    public async Task X1_corrupted_zero_byte_file_header_is_never_marked_in_sync_by_refresh_round()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x1-vault")).FullName;
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "x1-sync")).FullName;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using var vault = new NativeVault(vaultDir, key);
        await using var backend = new NativeVaultBackend(vault);

        // Create both a valid 0-byte file and a 0-byte file whose 68-byte header MAC is corrupted.
        await backend.PutFileAsync("good-empty.txt", new MemoryStream([]));
        await backend.PutFileAsync("corrupt-empty.txt", new MemoryStream([]));

        var corruptCipherRel = vault.CiphertextFile("corrupt-empty.txt");
        Assert.NotNull(corruptCipherRel);
        var corruptCipherFull = Path.Combine(vaultDir, corruptCipherRel.Replace('/', Path.DirectorySeparatorChar));
        var cipherBytes = await File.ReadAllBytesAsync(corruptCipherFull);
        Assert.Equal(CryptomatorFormat.HeaderSize, cipherBytes.Length);
        cipherBytes[^1] ^= 0xFF; // Corrupt the AES-GCM header tag while keeping 68-byte length (PlaintextSize == 0).
        await File.WriteAllBytesAsync(corruptCipherFull, cipherBytes);

        // Place matching 0-byte plain local files with no baseline so ReconcileDirectoryAsync runs RemotePlainSha256Async.
        await File.WriteAllBytesAsync(Path.Combine(syncRoot, "good-empty.txt"), []);
        await File.WriteAllBytesAsync(Path.Combine(syncRoot, "corrupt-empty.txt"), []);

        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-x1",
            BaselineFile = Path.Combine(_root, "x1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ => Task.FromResult<IReadOnlyCollection<string>?>(null)
        };

        Assert.True(await provider.FirstRefreshAsync());

        // Valid 0-byte file authenticates its header and records a baseline.
        Assert.True(provider.SyncState.TryGetKnownBaseline("good-empty.txt", out var goodBaseline));
        Assert.NotNull(goodBaseline);
        Assert.Equal(0, goodBaseline.Length);

        // Corrupted 0-byte file MUST fail header authentication (RemotePlainSha256Async -> null) and NEVER record a baseline.
        Assert.True(provider.SyncState.TryGetKnownBaseline("corrupt-empty.txt", out var corruptBaseline));
        Assert.Null(corruptBaseline);
    }

    // ---------------------------------------------------------------- X-2: dirid.c9r / name.c9s real folder protection

    [Fact]
    public async Task X2_drive_storage_does_not_delete_folder_containing_subfolder_named_dirid_c9r()
    {
        using var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "target-dir", true);
        var fakeDirIdFolder = drive.Add(folder.Id, "dirid.c9r", true);
        var innerFile = drive.Add(fakeDirIdFolder.Id, "precious.bin", false, "keep"u8.ToArray());

        using var storage = CreateDriveStorage(drive);
        Assert.False(await storage.DeleteEmptyDirectoryAsync("target-dir", "dirid.c9r"));
        Assert.False(folder.Trashed);
        Assert.False(fakeDirIdFolder.Trashed);
        Assert.False(innerFile.Trashed);
    }

    [Fact]
    public async Task X2_drive_storage_does_not_delete_folder_when_suppressed_subfolder_named_dirid_c9r_is_live()
    {
        using var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "target-dir", true);
        var fakeDirIdFolder = drive.Add(folder.Id, "dirid.c9r", true);
        var innerFile = drive.Add(fakeDirIdFolder.Id, "precious.bin", false, "keep"u8.ToArray());

        using var storage = CreateDriveStorage(drive);
        // Simulate Drive consistency cache suppression: trash via storage, then restore directly on Drive server.
        await storage.DeleteAsync("target-dir/dirid.c9r");
        Assert.True(fakeDirIdFolder.Trashed);
        fakeDirIdFolder.Trashed = false;

        // HasLiveChildAsync sees fakeDirIdFolder suppressed by _trashedAt; MUST verify live via api.GetAsync instead of skipping!
        Assert.False(await storage.DeleteEmptyDirectoryAsync("target-dir", "dirid.c9r"));
        Assert.False(folder.Trashed);
        Assert.False(fakeDirIdFolder.Trashed);
        Assert.False(innerFile.Trashed);
    }

    [Fact]
    public async Task X2_native_vault_does_not_delete_directory_whose_cipher_folder_has_dirid_c9r_subfolder()
    {
        using var drive = new MemoryDrive();
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = CreateDriveStorage(drive);
        using var vault = new NativeVault(storage, key);
        await vault.CreateDirectoryAsync("sub");

        var cipherDir = vault.CiphertextDirectory("sub");
        Assert.NotNull(cipherDir);
        // Replace dirid.c9r file with a real subfolder named dirid.c9r holding user data.
        await storage.DeleteAsync(cipherDir + "/dirid.c9r");
        await storage.CreateDirectoryAsync(cipherDir + "/dirid.c9r");
        await storage.WriteAllBytesAsync(cipherDir + "/dirid.c9r/precious.bin", "keep"u8.ToArray());

        Assert.False(await vault.DeleteEmptyDirectoryAsync("sub"));
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("sub"));
        Assert.True(await storage.FileExistsAsync(cipherDir + "/dirid.c9r/precious.bin"));
    }

    [Fact]
    public async Task X2_native_vault_does_not_treat_name_c9s_subfolder_as_empty_marker_on_create_or_delete()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x2-name-c9s")).FullName;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using var format = new CryptomatorFormat(key);
        var longDirName = LongName("dir-x2");
        var encrypted = format.EncryptName(longDirName, "") + ".c9r";
        var shortened = CryptomatorFormat.ShortenedName(encrypted);

        using var baseLocal = new LocalVaultStorage(vaultDir);
        IVaultStorage baseStorage = baseLocal;
        using var storage = new NoEmptyDeleteStorageWrapper(baseLocal);
        using var vault = new NativeVault(storage, key);

        var rootCipher = format.DirectoryPath("");
        await baseStorage.CreateDirectoryAsync(rootCipher);
        var nodePath = rootCipher + "/" + shortened;

        // 1. CreateDirectoryCoreAsync must refuse to take over a .c9s folder containing a real subfolder named name.c9s.
        await baseStorage.CreateDirectoryAsync(nodePath + "/name.c9s");
        await baseStorage.WriteAllBytesAsync(nodePath + "/name.c9s/precious.bin", "keep"u8.ToArray());
        await Assert.ThrowsAsync<IOException>(() => vault.CreateDirectoryAsync(longDirName));
        Assert.True(await baseStorage.FileExistsAsync(nodePath + "/name.c9s/precious.bin"));

        // 2. DeleteDirectoryMarkerNodeAsync fallback (for non-Local/Drive storage) must actually be reached and refuse
        //    when the remaining entry inside the .c9s marker folder is a real subfolder named name.c9s.
        var dirId = Guid.NewGuid().ToString();
        var childCipher = format.DirectoryPath(dirId);
        await baseStorage.CreateDirectoryAsync(childCipher);
        await baseStorage.WriteAllBytesAsync(nodePath + "/dir.c9r", Encoding.UTF8.GetBytes(dirId));

        Assert.False(await vault.DeleteEmptyDirectoryAsync(longDirName));
        // Confirm DeleteEmptyDirectoryNodeCoreAsync deleted childCipher and entered DeleteDirectoryMarkerNodeAsync
        // (which deleted dir.c9r before refusing to delete nodePath because name.c9s is a real directory).
        Assert.False(await baseStorage.DirectoryExistsAsync(childCipher));
        Assert.False(await baseStorage.FileExistsAsync(nodePath + "/dir.c9r"));
        Assert.True(await baseStorage.FileExistsAsync(nodePath + "/name.c9s/precious.bin"));
    }

    // ---------------------------------------------------------------- X-3: Unversioned .c9s file deletion scope

    [Fact]
    public async Task X3_local_unversioned_shortened_file_deletes_preserve_unexpected_siblings_in_c9s_container()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-local")).FullName;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        // Case 1: DeleteCoreAsync (DeleteAsync on a long-name file)
        var longFile1 = LongName("direct-del");
        await vault.WriteAsync(longFile1, new MemoryStream("payload-1"u8.ToArray()));
        var contents1 = vault.CiphertextFile(longFile1)!;
        var node1 = VaultStorage.Parent(contents1);
        await storage.WriteAllBytesAsync(node1 + "/symlink.c9r", "do-not-delete"u8.ToArray());

        await vault.DeleteAsync(longFile1);
        Assert.False(await storage.FileExistsAsync(contents1));
        Assert.True(await storage.FileExistsAsync(node1 + "/symlink.c9r"));

        // Case 2: DeleteDirectoryNodeRecursiveAsync (DeleteAsync on a parent folder containing a long-name file with extra sibling)
        await vault.CreateDirectoryAsync("folder");
        var longFile2 = "folder/" + LongName("recursive-del");
        await vault.WriteAsync(longFile2, new MemoryStream("payload-2"u8.ToArray()));
        var contents2 = vault.CiphertextFile(longFile2)!;
        var node2 = VaultStorage.Parent(contents2);
        await storage.WriteAllBytesAsync(node2 + "/symlink.c9r", "do-not-delete-2"u8.ToArray());

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("folder"));
        Assert.False(await storage.FileExistsAsync(contents2));
        Assert.True(await storage.FileExistsAsync(node2 + "/symlink.c9r"));

        // Case 3: DeletePhysicalFileAsync with Version == null
        var longFile3 = LongName("phys-del");
        await vault.WriteAsync(longFile3, new MemoryStream("payload-3"u8.ToArray()));
        var contents3 = vault.CiphertextFile(longFile3)!;
        var node3 = VaultStorage.Parent(contents3);
        await storage.WriteAllBytesAsync(node3 + "/extra.c9r", "do-not-delete-3"u8.ToArray());

        await vault.DeletePhysicalFileAsync(new NativeVault.PhysicalDeleteFile(
            longFile3, longFile3, "", node3, Version: null, Size: 9, ModifiedUtc: DateTime.UtcNow));
        Assert.False(await storage.FileExistsAsync(contents3));
        Assert.True(await storage.FileExistsAsync(node3 + "/extra.c9r"));
    }

    [Fact]
    public async Task X3_ambiguous_c9s_node_with_both_dir_c9r_and_contents_c9r_is_refused_and_preserved()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-ambiguous")).FullName;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        await vault.CreateDirectoryAsync("ambig-parent");
        var longFile = "ambig-parent/" + LongName("both-markers");
        await vault.WriteAsync(longFile, new MemoryStream("payload"u8.ToArray()));
        var contents = vault.CiphertextFile(longFile)!;
        var node = VaultStorage.Parent(contents);
        // Inject dir.c9r alongside contents.c9r to make the .c9s container ambiguous.
        await storage.WriteAllBytesAsync(node + "/dir.c9r", Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));

        // Recursive delete of parent sees contents.c9r in EntriesAsync and MUST refuse instead of deleting the ambiguous .c9s node.
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("ambig-parent"));
        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));

        // DeletePhysicalFileAsync (both unversioned and versioned) MUST also refuse!
        var found = await storage.FindAsync(contents);
        Assert.NotNull(found);
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(longFile, Path.GetFileName(longFile), vault.DirectoryId("ambig-parent")!, node, Version: null, Size: 7, ModifiedUtc: DateTime.UtcNow)));
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(longFile, Path.GetFileName(longFile), vault.DirectoryId("ambig-parent")!, node, Version: found.Version, Size: 7, ModifiedUtc: DateTime.UtcNow, ObjectId: found.ObjectId)));
        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));
    }

    [Fact]
    public async Task X3_direct_delete_of_ambiguous_c9s_node_does_not_delete_referenced_folder_children()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-ambiguous-direct")).FullName;
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        // Real populated folder whose directory ID will be pointed to by an ambiguous .c9s node's dir.c9r.
        await vault.CreateDirectoryAsync("referenced-folder");
        await vault.WriteAsync("referenced-folder/precious-1.txt", new MemoryStream("keep-1"u8.ToArray()));
        await vault.CreateDirectoryAsync("referenced-folder/nested");
        await vault.WriteAsync("referenced-folder/nested/precious-2.txt", new MemoryStream("keep-2"u8.ToArray()));
        var referencedDirId = vault.DirectoryId("referenced-folder")!;

        var longAmbiguous = LongName("direct-ambiguous");
        await vault.WriteAsync(longAmbiguous, new MemoryStream("payload"u8.ToArray()));
        var contents = vault.CiphertextFile(longAmbiguous)!;
        var node = VaultStorage.Parent(contents);
        // Inject dir.c9r pointing to referenced-folder alongside contents.c9r.
        await storage.WriteAllBytesAsync(node + "/dir.c9r", Encoding.UTF8.GetBytes(referencedDirId));

        // Direct DeleteAsync (DeleteCoreAsync -> would enter directory branch without upfront ambiguity check) MUST refuse
        // BEFORE deleting any child of referenced-folder!
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync(longAmbiguous));

        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/nested/precious-2.txt"));

        // CollectFolderDeletePlanAsync MUST NOT plan any child of referenced-folder either.
        var plan = await vault.CollectFolderDeletePlanAsync(longAmbiguous);
        Assert.Empty(plan.Files);
        Assert.Empty(plan.SubfoldersPostOrder);
        Assert.Null(plan.Root);

        // Deleting a child path through an ambiguous .c9s ancestor MUST refuse and preserve referenced-folder/precious-1.txt
        // (both via WalkAsync directory traversal and via AreAncestorsIntactAsync direct ancestor verification).
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => vault.DeleteAsync(longAmbiguous + "/precious-1.txt"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));

        var preciousCipher = vault.CiphertextFile("referenced-folder/precious-1.txt")!;
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(
                longAmbiguous + "/precious-1.txt",
                "precious-1.txt",
                referencedDirId,
                preciousCipher,
                Version: null,
                Size: 6,
                ModifiedUtc: DateTime.UtcNow,
                Ancestors: [new NativeVault.AncestorLink(node, referencedDirId)])));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));

        // Direct DeleteEmptyDirectoryAsync on an ambiguous .c9s node pointing to a real empty folder MUST NOT delete its cipher folder.
        await vault.CreateDirectoryAsync("referenced-empty");
        var emptyDirId = vault.DirectoryId("referenced-empty")!;
        var emptyCipher = vault.CiphertextDirectory("referenced-empty")!;
        var longAmbiguousEmpty = LongName("direct-ambiguous-empty");
        await vault.WriteAsync(longAmbiguousEmpty, new MemoryStream("payload-empty"u8.ToArray()));
        var emptyContents = vault.CiphertextFile(longAmbiguousEmpty)!;
        var emptyNode = VaultStorage.Parent(emptyContents);
        await storage.WriteAllBytesAsync(emptyNode + "/dir.c9r", Encoding.UTF8.GetBytes(emptyDirId));

        Assert.False(await vault.DeleteEmptyDirectoryAsync(longAmbiguousEmpty));
        Assert.True(await storage.DirectoryExistsAsync(emptyCipher));
        Assert.True(await storage.FileExistsAsync(emptyCipher + "/dirid.c9r"));
        Assert.True(await storage.FileExistsAsync(emptyContents));
        Assert.True(await storage.FileExistsAsync(emptyNode + "/dir.c9r"));
    }

    [Fact]
    public async Task X3_drive_unversioned_shortened_file_delete_preserves_siblings_and_cleans_up_clean_c9s()
    {
        using var drive = new MemoryDrive();
        var key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = CreateDriveStorage(drive);
        using var vault = new NativeVault(storage, key);

        // 1. .c9s with unexpected sibling: only contents.c9r is trashed; .c9s container and sibling stay intact.
        var longWithSibling = LongName("drive-sibling");
        await vault.WriteAsync(longWithSibling, new MemoryStream("abc"u8.ToArray()));
        var contents1 = vault.CiphertextFile(longWithSibling)!;
        var node1 = VaultStorage.Parent(contents1);
        await storage.WriteAllBytesAsync(node1 + "/symlink.c9r", "keep"u8.ToArray());

        await vault.DeleteAsync(longWithSibling);
        Assert.False(await storage.FileExistsAsync(contents1));
        Assert.True(await storage.FileExistsAsync(node1 + "/symlink.c9r"));
        Assert.True(await storage.DirectoryExistsAsync(node1));

        // 2. Clean .c9s (only name.c9s + contents.c9r): both contents.c9r and the .c9s container are cleaned up.
        var longClean = LongName("drive-clean");
        await vault.WriteAsync(longClean, new MemoryStream("def"u8.ToArray()));
        var contents2 = vault.CiphertextFile(longClean)!;
        var node2 = VaultStorage.Parent(contents2);

        await vault.DeleteAsync(longClean);
        Assert.False(await storage.FileExistsAsync(contents2));
        Assert.False(await storage.DirectoryExistsAsync(node2));
    }

    // ---------------------------------------------------------------- X-4: Dokan >16 MiB Pipe ZeroingMemoryPool

    [Fact]
    public async Task X4_zeroing_memory_pool_wipes_buffers_before_returning_and_matches_shared_max_buffer_size()
    {
        Assert.Equal(MemoryPool<byte>.Shared.MaxBufferSize, ZeroingMemoryPool.Instance.MaxBufferSize);

        using var tracking = new TrackingMemoryPool();
        var zeroing = new ZeroingMemoryPool(tracking);
        Assert.Equal(tracking.MaxBufferSize, zeroing.MaxBufferSize);

        // Direct owner lifecycle: non-zero bytes are wiped before inner.Dispose(), double-dispose is safe, post-dispose throws.
        var owner = zeroing.Rent(4096);
        owner.Memory.Span.Fill(0xA5);
        owner.Dispose();
        owner.Dispose(); // idempotent
        Assert.Throws<ObjectDisposedException>(() => _ = owner.Memory);
        Assert.Equal(1, tracking.RentedCount);
        Assert.Equal(1, tracking.DisposedCount);
        Assert.Equal(0, tracking.NonZeroDisposedCount);

        // Pipe lifecycle: write and consume data across multiple segments, assert every returned segment is zeroed.
        var pipe = new Pipe(new PipeOptions(pool: zeroing, pauseWriterThreshold: 64 * 1024, resumeWriterThreshold: 32 * 1024, useSynchronizationContext: false));
        var payload = new byte[128 * 1024];
        Array.Fill(payload, (byte)0x5C);
        var writerTask = Task.Run(async () =>
        {
            await pipe.Writer.WriteAsync(payload);
            await pipe.Writer.CompleteAsync();
        });
        long totalRead = 0;
        while (true)
        {
            var result = await pipe.Reader.ReadAsync();
            totalRead += result.Buffer.Length;
            pipe.Reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writerTask;

        Assert.Equal(payload.Length, totalRead);
        Assert.True(tracking.RentedCount > 1);
        Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
        Assert.Equal(0, tracking.NonZeroDisposedCount);
    }

    [Fact]
    public async Task X4_dokan_streaming_write_over_16MiB_zeros_every_returned_pipe_buffer_and_preserves_integrity()
    {
        var vaultDir = Path.Combine(_root, "x4-dokan-vault");
        CryptomatorVaultCreator.Create(vaultDir, "test-pass");
        var key = VaultKeys.UnlockWithPassword(vaultDir, "test-pass");
        using var vault = new NativeVault(vaultDir, key);
        CryptographicOperations.ZeroMemory(key);
        await using var backend = new NativeVaultBackend(vault);

        using var tracking = new TrackingMemoryPool();
        DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = tracking;
        try
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ZeroPool Vault", cts.Token);

            const int totalLarge = 17 * 1024 * 1024;
            const int chunkSize = 1024 * 1024;
            var info = new FakeDokanFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\secret-stream.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\secret-stream.bin", totalLarge, info));

            using var expectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[chunkSize];
            for (var i = 0; i < totalLarge / chunkSize; i++)
            {
                Array.Fill(chunk, (byte)((i * 29 + 7) | 1)); // guaranteed non-zero secret plaintext
                expectedHash.AppendData(chunk);
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\secret-stream.bin", chunk, out var written, (long)i * chunkSize, info));
                Assert.Equal(chunkSize, written);
            }
            ops.Cleanup("\\secret-stream.bin", info);
            ops.CloseFile("\\secret-stream.bin", info);

            Assert.True(tracking.RentedCount > 0, "Pipe must rent from ZeroingMemoryPool (never fall back to ArrayPool.Shared).");
            Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
            Assert.Equal(0, tracking.NonZeroDisposedCount);

            var expectedSha = Convert.ToHexString(expectedHash.GetHashAndReset());
            using var verify = new MemoryStream();
            await backend.ReadFileAsync("secret-stream.bin", verify);
            Assert.Equal(totalLarge, verify.Length);
            Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(verify.ToArray())));
        }
        finally
        {
            DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = null;
        }
    }

    [Fact]
    public async Task X4_dokan_abort_during_active_pipe_read_preserves_reader_ownership_and_zeros_all_segments_on_exit()
    {
        var readerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readerObservedCancel = false;

        await using var backend = new BlockingStreamingUploadBackend(async (stream, ct) =>
        {
            var buf = new byte[64 * 1024];
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            Assert.True(n > 0);
            Assert.All(buf.AsSpan(0, n).ToArray(), static b => Assert.Equal((byte)0x5C, b));
            readerEntered.TrySetResult();

            // Hold reader active while WriteSession.Abort() runs on the writer thread.
            await releaseReader.Task.ConfigureAwait(false);
            try
            {
                while (await stream.ReadAsync(buf, ct).ConfigureAwait(false) > 0) { }
            }
            catch (OperationCanceledException)
            {
                readerObservedCancel = true;
                throw;
            }
            ct.ThrowIfCancellationRequested();
        });

        using var tracking = new TrackingMemoryPool();
        DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = tracking;
        try
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "AbortRace Vault", cts.Token);

            const long declaredLarge = 17L * 1024 * 1024;
            var info = new FakeDokanFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\abort-race.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\abort-race.bin", declaredLarge, info));

            var payload = new byte[2 * 1024 * 1024];
            Array.Fill(payload, (byte)0x5C);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\abort-race.bin", payload, out var written, 0, info));
            Assert.Equal(payload.Length, written);

            await readerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Trigger WriteSession.Poison() -> WriteSession.Abort() via backward seek while upload task is mid-read.
            var seekStatus = ops.WriteFile("\\abort-race.bin", payload.AsSpan(0, 4096).ToArray(), out _, 0, info);
            Assert.Equal(DokanResult.NotImplemented, seekStatus);

            // Single-reader ownership contract: Abort() MUST NOT complete PipeReader (and prematurely zero/return queued
            // segments) while the upload reader task is still active!
            Assert.True(tracking.RentedCount > 0);
            Assert.True(tracking.DisposedCount < tracking.RentedCount,
                $"Abort() must not dispose queued PipeReader segments while upload reader is active (rented={tracking.RentedCount}, disposed={tracking.DisposedCount}).");

            // Release the upload reader; its finally block must complete PipeReader exactly once and zero all segments.
            releaseReader.TrySetResult();
            ops.Cleanup("\\abort-race.bin", info);
            ops.CloseFile("\\abort-race.bin", info);

            Assert.True(readerObservedCancel);
            Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
            Assert.Equal(0, tracking.NonZeroDisposedCount);
        }
        finally
        {
            releaseReader.TrySetResult();
            DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- X-5: Crypto ZeroMemory discipline & compatibility

    [Fact]
    public void X5_crypto_name_siv_s2v_and_masterkey_file_wipe_sensitive_working_buffers()
    {
        static bool CallsZeroMemoryInHandler(MethodInfo method)
        {
            var body = method.GetMethodBody();
            Assert.NotNull(body);
            var il = body.GetILAsByteArray();
            Assert.NotNull(il);
            var module = method.Module;

            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags is not (ExceptionHandlingClauseOptions.Finally or ExceptionHandlingClauseOptions.Clause))
                    continue;
                var end = clause.HandlerOffset + clause.HandlerLength;
                for (var i = clause.HandlerOffset; i + 4 < end; i++)
                {
                    if (il[i] != 0x28) continue;
                    var token = BitConverter.ToInt32(il, i + 1);
                    try
                    {
                        var target = module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments());
                        if (target?.DeclaringType == typeof(CryptographicOperations) && target.Name == nameof(CryptographicOperations.ZeroMemory))
                            return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        static bool CallsMethodInsideProtectedTry(MethodInfo method, string targetName)
        {
            var body = method.GetMethodBody();
            Assert.NotNull(body);
            var il = body.GetILAsByteArray();
            Assert.NotNull(il);
            var module = method.Module;

            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags != ExceptionHandlingClauseOptions.Finally) continue;
                var end = clause.TryOffset + clause.TryLength;
                for (var i = clause.TryOffset; i + 4 < end; i++)
                {
                    if (il[i] != 0x28) continue;
                    var token = BitConverter.ToInt32(il, i + 1);
                    try
                    {
                        var target = module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments());
                        if (target?.Name == targetName) return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var encryptNameRaw = typeof(CryptomatorFormat).GetMethod("EncryptNameRaw", Any)!;
        var decryptName = typeof(CryptomatorFormat).GetMethod(nameof(CryptomatorFormat.DecryptName), Any)!;
        var sivDecrypt = typeof(CryptomatorFormat).GetMethod("SivDecrypt", Any)!;
        var s2v = typeof(CryptomatorVaultCreator).GetMethod("S2V", Any)!;
        var cmac = typeof(CryptomatorVaultCreator).GetMethod(nameof(CryptomatorVaultCreator.Cmac), Any)!;
        var masterkeyFile = typeof(CryptomatorVaultCreator).GetMethod(nameof(CryptomatorVaultCreator.MasterkeyFile), Any)!;

        Assert.True(CallsZeroMemoryInHandler(encryptNameRaw), "EncryptNameRaw must ZeroMemory plaintext UTF-8 bytes in finally.");
        Assert.True(CallsZeroMemoryInHandler(decryptName), "DecryptName must ZeroMemory decrypted plaintext bytes in finally.");
        Assert.True(CallsZeroMemoryInHandler(sivDecrypt), "SivDecrypt must ZeroMemory plaintext working array on auth failure / exception.");
        Assert.True(CallsZeroMemoryInHandler(s2v), "S2V must ZeroMemory intermediate working arrays in finally.");
        Assert.True(CallsZeroMemoryInHandler(cmac), "Cmac must ZeroMemory subkeys and intermediate block buffers in finally.");
        Assert.True(CallsMethodInsideProtectedTry(masterkeyFile, nameof(CryptomatorVaultCreator.Scrypt)),
            "MasterkeyFile must call Scrypt inside try so passwordBytes are wiped on exception.");
    }

    [Fact]
    public void X5_crypto_roundtrips_tamper_rejection_and_caller_buffer_immutability_are_preserved()
    {
        var encKey = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(32);
        var encKeyCopy = encKey.ToArray();
        var macKeyCopy = macKey.ToArray();

        // Short (<16B), exact (16B), and long (>=32B, multi-block CMAC) UTF-8 names + Japanese NFC/NFD.
        using var format = new CryptomatorFormat(encKey, macKey);
        foreach (var name in new[]
        {
            "a.txt",
            "0123456789abcdef",
            "0123456789abcdef0123456789abcdef",
            "0123456789abcdef0123456789abcdef-long-secret-filename-over-48-bytes.docx",
            "秘密ファイル-日本語-0123456789.docx",
            "がぎぐげご.txt".Normalize(NormalizationForm.FormD)
        })
        {
            var cipher = format.EncryptNameRaw(name, "parent-id-123");
            Assert.Equal(name, format.DecryptName(cipher, "parent-id-123"));

            // Tampering ciphertext / tag must throw CryptographicException without corrupting keys.
            var raw = Convert.FromBase64String(cipher.Replace('-', '+').Replace('_', '/'));
            raw[0] ^= 0x01;
            var tampered = Convert.ToBase64String(raw).Replace('+', '-').Replace('/', '_');
            Assert.Throws<CryptographicException>(() => format.DecryptName(tampered, "parent-id-123"));
            Assert.Equal(name, format.DecryptName(cipher, "parent-id-123"));
        }

        // RFC 4493 Section 4 official AES-128 CMAC test vectors (0B, 16B, 40B, 64B) ensure bit-exact compatibility.
        var rfcKey = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");
        var rfcMsg64 = Convert.FromHexString(
            "6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51" +
            "30c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710");
        Assert.Equal("BB1D6929E95937287FA37D129B756746", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, [])));
        Assert.Equal("070A16B46B4D4144F79BDD9DD04A287C", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64[..16])));
        Assert.Equal("DFA66747DE9AE63030CA32611497C827", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64[..40])));
        Assert.Equal("51F0BEBF7E3B9D92FC49741779363CFE", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64)));

        // Caller-owned buffers passed to SivEncrypt must not be zeroed or mutated.
        var plain = "do-not-mutate-caller-buffer-1234567890"u8.ToArray();
        var plainCopy = plain.ToArray();
        var aad = "aad-dir-id"u8.ToArray();
        var aadCopy = aad.ToArray();
        var encrypted = CryptomatorVaultCreator.SivEncrypt(macKey, encKey, plain, aad);
        Assert.Equal(plainCopy, plain);
        Assert.Equal(aadCopy, aad);
        Assert.Equal(encKeyCopy, encKey);
        Assert.Equal(macKeyCopy, macKey);
        Assert.Equal(16 + plain.Length, encrypted.Length);

        // MasterkeyFile round-trip & exception path (invalid cost).
        var salt = RandomNumberGenerator.GetBytes(8);
        Assert.Throws<ArgumentException>(() => CryptomatorVaultCreator.MasterkeyFile("secret-pw", encKey, macKey, salt, cost: 3));
        var json = CryptomatorVaultCreator.MasterkeyFile("secret-pw", encKey, macKey, salt, cost: 16);
        var (unwrappedEnc, unwrappedMac) = CryptomatorVaultCreator.Unlock(json, "secret-pw");
        Assert.Equal(encKeyCopy, unwrappedEnc);
        Assert.Equal(macKeyCopy, unwrappedMac);
    }

    // ---------------------------------------------------------------- Helpers

    private static CF_CALLBACK_INFO MakeCallbackInfo(string syncRoot, string relativeDirectory)
    {
        var rootWithoutDrive = syncRoot.Length >= 2 && syncRoot[1] == ':' ? syncRoot[2..] : syncRoot;
        var norm = string.IsNullOrEmpty(relativeDirectory)
            ? rootWithoutDrive
            : rootWithoutDrive.TrimEnd('\\') + "\\" + relativeDirectory.Replace('/', '\\');
        return new CF_CALLBACK_INFO
        {
            StructSize = (uint)Marshal.SizeOf<CF_CALLBACK_INFO>(),
            NormalizedPath = norm
        };
    }

    private sealed class ListingOnlyBackend(IReadOnlyList<VaultEntry> entries, Action<string>? onList = null) : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string relativeDirectory, CancellationToken cancellationToken = default)
        {
            onList?.Invoke(relativeDirectory);
            return Task.FromResult(entries);
        }
        public Task<VaultEntry?> CurrentFileAsync(string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<VaultEntry?>(null);
        public Task ReadFileAsync(string relativePath, Stream destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string relativePath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PutFileAsync(string relativePath, Stream plaintext, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AddDirectoryAsync(string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MoveAsync(string oldRelativePath, string newRelativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeMadePlaceholderSystem : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => new(LocalKind.Unknown);
        public LocalEvidence? MadeEvidence(string path, VaultEntry entry) => new(LocalKind.NoData, FileId: "fid:" + entry.Path);
        public string? FileId(string path) => null;
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => false;
    }

    private sealed class TrackingMemoryPool : MemoryPool<byte>
    {
        private int _rented;
        private int _disposed;
        private int _nonZeroDisposed;

        public int RentedCount => Volatile.Read(ref _rented);
        public int DisposedCount => Volatile.Read(ref _disposed);
        public int NonZeroDisposedCount => Volatile.Read(ref _nonZeroDisposed);

        public override int MaxBufferSize => Shared.MaxBufferSize;

        public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
        {
            var size = minBufferSize <= 0 ? 4096 : minBufferSize;
            Interlocked.Increment(ref _rented);
            return new TrackingOwner(this, new byte[size]);
        }

        protected override void Dispose(bool disposing) { }

        private sealed class TrackingOwner(TrackingMemoryPool pool, byte[] buffer) : IMemoryOwner<byte>
        {
            private int _disposed;
            public Memory<byte> Memory => buffer;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                var hasNonZero = false;
                for (var i = 0; i < buffer.Length; i++)
                {
                    if (buffer[i] != 0) { hasNonZero = true; break; }
                }
                if (hasNonZero) Interlocked.Increment(ref pool._nonZeroDisposed);
                Interlocked.Increment(ref pool._disposed);
            }
        }
    }

    private sealed class FakeDokanFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId { get; set; } = Environment.ProcessId;
        public bool SynchronousIo { get; set; } = true;
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => System.Security.Principal.WindowsIdentity.GetCurrent();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    /// <summary>Custom IVaultStorage wrapper that delegates to LocalVaultStorage except DeleteEmptyDirectoryAsync returns false for .c9s containers (simulating custom storage fallback in DeleteDirectoryMarkerNodeAsync).</summary>
    private sealed class NoEmptyDeleteStorageWrapper(LocalVaultStorage inner) : IVaultStorage
    {
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public IReadOnlyList<StorageEntry> List(string folder) => inner.List(folder);
        public StorageEntry? Find(string path) => inner.Find(path);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken) =>
            inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken) =>
            inner.MutateAsync(expected, change, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default) =>
            path.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase)
                ? Task.FromResult(false)
                : inner.DeleteEmptyDirectoryAsync(path, allowedFile, cancellationToken);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() { }
    }

    private sealed class BlockingStreamingUploadBackend(Func<Stream, CancellationToken, Task> onPut) : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string relativeDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task<VaultEntry?> CurrentFileAsync(string relativePath, CancellationToken cancellationToken = default) =>
            Task.FromResult<VaultEntry?>(null);
        public Task ReadFileAsync(string relativePath, Stream destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string relativePath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task PutFileAsync(string relativePath, Stream plaintext, CancellationToken cancellationToken = default) =>
            onPut(plaintext, cancellationToken);
        public async Task<VaultEntry?> PutVersionEntryAsync(string relativePath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc = null, CancellationToken cancellationToken = default)
        {
            await onPut(plaintext, cancellationToken).ConfigureAwait(false);
            return new VaultEntry(relativePath, false, 0, modifiedUtc ?? DateTime.UtcNow, ObjectId: "obj", Revision: "rev");
        }
        public Task AddDirectoryAsync(string relativePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldRelativePath, string newRelativePath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
}

// ============================================================================
// Consolidated from: AstraMultiDeviceSimTests.cs (2 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Vault;
using Xunit;

public sealed class AstraMultiDeviceSimTests
{
    [Theory]
    [InlineData(7, "read")]
    [InlineData(71, "tail")]
    [InlineData(16, "feed")]
    [InlineData(16, "move")]
    [InlineData(16, "read")]
    [InlineData(71, "read")]
    public async Task Warm_reader_observes_complete_remote_write_and_move(int length, string operation)
    {
        var drive = new MemoryDrive();
        var timestamp = DateTime.UtcNow.AddDays(-1);
        drive.Add(MemoryDrive.RootId, "shared", false, new byte[16], timestamp);
        var tokenPath = Path.Combine(TestIsolation.Root, Guid.NewGuid().ToString("N"));
        var a = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = tokenPath };
        var b = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);

        try
        {
            Assert.Null(await a.ChangedFoldersAsync(default));
            Assert.Equal(new byte[16], await a.ReadAllBytesAsync("shared"));
            var expected = Enumerable.Repeat((byte)42, length).ToArray();
            await b.WriteAsync("shared", length, timestamp, s => s.WriteAsync(expected).AsTask(), default);
            var observer = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
            Assert.Equal(expected, await observer.ReadAllBytesAsync("shared"));
            if (operation == "feed") Assert.Contains("", (await a.ChangedFoldersAsync(default))!);
            if (operation == "tail")
            {
                // (contract B/C: b's write is a new file; a reads it once Drive's change feed has told a, through one opening)
                await a.ChangedFoldersAsync(default);
                var tail = new byte[1];
                await using var session = await a.OpenReadSessionAsync("shared", null, default);
                Assert.Equal(length, session.Length);
                Assert.Equal(1, await session.ReadAtAsync(length - 1, tail, default));
                Assert.Equal(expected[^1], tail[0]);
                return;
            }
            if (operation != "move")
            {
                Assert.Equal(expected, await a.ReadAllBytesAsync("shared"));
                return;
            }
            await a.MoveAsync("shared", "renamed");
            var fresh = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
            Assert.Null(await fresh.FindAsync("shared"));
            Assert.Equal(expected, await fresh.ReadAllBytesAsync("renamed"));
        }
        finally { File.Delete(tokenPath); }
    }
    [Fact]
    public async Task Both_children_of_concurrently_created_folders_are_discoverable()
    {
        var drive = new MemoryDrive();
        using var a = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        using var b = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        Assert.Null(await a.FindAsync("shared"));
        Assert.Null(await b.FindAsync("shared"));
        await a.CreateDirectoryAsync("shared");
        await b.CreateDirectoryAsync("shared");
        await a.WriteAllBytesAsync("shared/from-a", new byte[] { 1 });
        await b.WriteAllBytesAsync("shared/from-b", new byte[] { 2 });
        using var observer = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        Assert.Equal(new[] { "from-a", "from-b" },
            (await observer.ListAsync("shared")).Select(item => item.Name).Order());
    }
}
}

// ============================================================================
// Consolidated from: AstraQaTests.cs (3 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.IO;
using System.Net;
using CryptDrive.Google;
using Xunit;

/// <summary>
/// A file's bytes that stop arriving half way (GPT-6.2-astra's QA, collab-audit-astra-low-part2.md §3). At the time of
/// the audit the read failed with what had arrived; since 1.0 the rest of the range is asked for again from where it
/// stopped (<see cref="DriveApi.ReadAsync"/>), each byte is counted once, and a connection that keeps dropping still
/// fails the read after a few tries.
/// </summary>
public class AstraQaTests
{
    /// <summary>A body handed out one byte per read; after <paramref name="dropAfter"/> bytes the connection drops.</summary>
    private sealed class Body(byte[] bytes, int? dropAfter) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken token = default)
        {
            if (dropAfter is { } after && Position == after) throw new IOException("fixture disconnect");
            return base.ReadAsync(buffer[..1], token);
        }
    }

    /// <summary>A file of seven bytes (…, 10, 20 at 5 and 6); <paramref name="dropAfter"/> says after how many bytes the answer to each request (by its number) drops.</summary>
    private sealed class Handler(Func<int, int?> dropAfter) : HttpMessageHandler
    {
        private static readonly byte[] File = [1, 2, 3, 4, 5, 10, 20];
        public readonly List<string> Ranges = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var range = request.Headers.Range!.Ranges.Single();
            Ranges.Add(request.Headers.Range.ToString());
            var (from, to) = ((int)range.From!.Value, (int)Math.Min(range.To!.Value, File.Length - 1));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new StreamContent(new Body(File[from..(to + 1)], dropAfter(Ranges.Count)))
            });
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RangeBodyRead(bool drop)
    {
        // (the first answer drops after one byte; the next ones arrive whole)
        using var handler = new Handler(request => drop && request == 1 ? 1 : null);
        var api = new DriveApi(_ => Task.FromResult("fixture"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var bytes = new byte[2];
        var received = 0;
        Assert.Equal(2, await api.ReadAsync("fixture", 5, bytes, CancellationToken.None, n => received += n));
        Assert.Equal(2, received);
        Assert.Equal(new byte[] { 10, 20 }, bytes);
        // The rest only is asked for again, from where it stopped.
        Assert.Equal(drop ? ["bytes=5-6", "bytes=6-6"] : new[] { "bytes=5-6" }, handler.Ranges);
    }

    [Fact]
    public async Task A_body_that_keeps_dropping_fails_the_read_after_a_few_tries()
    {
        using var handler = new Handler(_ => 0);
        var api = new DriveApi(_ => Task.FromResult("fixture"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var received = 0;
        await Assert.ThrowsAsync<IOException>(() => api.ReadAsync("fixture", 5, new byte[2], CancellationToken.None, n => received += n));
        Assert.Equal(0, received);
        Assert.Equal(5, handler.Ranges.Count);
        Assert.All(handler.Ranges, range => Assert.Equal("bytes=5-6", range));
    }

    /// <summary>
    /// A read that reaches the end the reader knows asks for one byte more: a file that grew since is "changed", never
    /// read as the whole file up to its old end (F52-07).
    /// </summary>
    [Fact]
    public async Task A_read_to_the_end_the_reader_knows_tells_a_file_that_grew()
    {
        using var handler = new Handler(_ => null);
        var api = new DriveApi(_ => Task.FromResult("fixture"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        // The reader knows the file as 5 bytes long; it holds 7.
        var error = await Assert.ThrowsAsync<DriveItemChangedException>(() => api.ReadAsync("fixture", 0, new byte[5], CancellationToken.None, null, expectedSize: 5));
        Assert.True(error.ActualSize > 5);
        Assert.Equal(["bytes=0-5"], handler.Ranges);
        // As long as the reader is right about the end, the same read is an ordinary one.
        var whole = new byte[7];
        Assert.Equal(7, await api.ReadAsync("fixture", 0, whole, CancellationToken.None, null, expectedSize: 7));
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5, 10, 20 }, whole);
    }
}
}

// ============================================================================
// Consolidated from: Fable52SimTests.cs (29 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// Fable 5.2 の協調監査（2026-12-03）で書いた再現テストとステートフル検証。各テストは「あるべき挙動」を表明する。
/// <c>Trait("Fable52", "Repro")</c> のものは監査時点のコミット a5736cd で失敗し（＝不具合の証明）、修正後に合格する。
/// <c>Trait("Fable52", "Guard")</c> のものは現行でも合格する回帰ガード（モデルベース検証・障害注入に耐える経路）。
/// 本文の番号（F52-xx）は collab-audit-fable52.md の項目番号。
/// </summary>
public sealed class Fable52SimTests
{
    private static byte[] Bytes(int seed, int size)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static Task Put(IVaultFileSystem fs, string path, byte[] bytes, int minute = 1) =>
        fs.WriteAsync(path, new BytesSource(VaultStorage.Name(path), bytes, SimWorld.Epoch.AddMinutes(minute)));

    private static async Task<byte[]> ReadAll(IVaultFileSystem fs, string path)
    {
        await using var stream = await fs.OpenReadAsync(path);
        var all = new MemoryStream();
        await stream.CopyToAsync(all);
        return all.ToArray();
    }

    /// <summary>A search as the explorer's, asked again once the vault was looked at behind the first answer.</summary>
    private static async Task<List<string>> Search(SimWorld.Actor actor, string query)
    {
        await actor.Fs.SearchAsync("", query);
        await actor.Vault.SearchIndexIdleForTesting();
        return (await actor.Fs.SearchAsync("", query)).Select(item => item.Path).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>From the first request of <paramref name="kind"/> on, Google does what is asked once more, but its answer is lost and the connection stays away.</summary>
    private static void LoseAnswerThenStayAway(SimDrive drive, string kind)
    {
        var away = false;
        drive.Fault = request =>
        {
            if (away) return SimFault.DropBefore;
            if (request.Kind != kind) return SimFault.None;
            away = true;
            return SimFault.DropAfter;
        };
    }

    private static bool IsFailure(Exception? error) => error is IOException or HttpRequestException or TaskCanceledException;

    // ================================================================= F52-01: the search index after a folder was renamed

    /// <summary>
    /// F52-01a。検索を一度使った後、フォルダーの中身を変えてからそのフォルダーを改名し、改名後のフォルダーに新しい
    /// サブフォルダーを作ってもう一度検索すると、その中身が「旧名のパス」と「新名のパス」の両方で出る（幽霊の重複）。
    /// 窓 1 枚・端末 1 台、通信障害なしで起きる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01a_A_search_after_a_folder_was_renamed_finds_each_file_once_where_it_is_now()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "Projects/readme.txt", Bytes(1, 100));
        Assert.Equal(["Projects/readme.txt"], await Search(window, "readme"));
        await Put(window.Fs, "Projects/notes.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("Projects", "Archive");
        await Put(window.Fs, "Archive/2026/plan.txt", Bytes(3, 10));
        Assert.Equal(["Archive/2026/plan.txt"], await Search(window, "plan"));
    }

    /// <summary>
    /// F52-01b。上の検索は幽霊パスを保管庫のディレクトリ ID 表にも書き戻す。その後、旧名で新しいフォルダーを作って
    /// 同じサブフォルダー名へ保存すると、ファイルは改名後の（別の）フォルダーへ入り、指定した場所には無い。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01b_After_a_rename_and_a_search_a_new_folder_of_the_old_name_gets_its_own_files()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "2026/invoices/january.pdf", Bytes(1, 100));
        await Search(window, "january");
        await Put(window.Fs, "2026/readme.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("2026", "2026-archive");
        await Search(window, "january");

        // The new year's folder, made with the old name, and a file saved into its "invoices".
        await window.Fs.CreateFolderAsync("2026");
        var february = Bytes(3, 200);
        await Put(window.Fs, "2026/invoices/february.pdf", february);

        var (dirs, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.DoesNotContain("2026-archive/invoices/february.pdf", files.Keys);
        Assert.True(files.TryGetValue("2026/invoices/february.pdf", out var saved), "the file is not in the folder it was saved into");
        Assert.Equal(february, saved);
        Assert.Contains("2026/invoices", dirs);
    }

    /// <summary>F52-01c。幽霊の検索結果（旧名のパス）を「重複」と見て削除すると、唯一の実体が消える。</summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01c_Deleting_a_path_that_no_longer_exists_never_deletes_the_file_under_its_new_name()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(1, 100);
        await Put(window.Fs, "Projects/sub/f.txt", content);
        await Search(window, "f.txt");
        await Put(window.Fs, "Projects/new.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("Projects", "Archive");
        await Search(window, "f.txt");

        // "Projects/sub/f.txt" is no path of the vault any more: deleting it must be refused, and must delete nothing.
        var error = await Record.ExceptionAsync(() => window.Fs.DeleteAsync("Projects/sub/f.txt"));
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.ContainsKey("Archive/sub/f.txt"), "deleting the stale path deleted the file under its new name");
        Assert.IsAssignableFrom<IOException>(error);
    }

    /// <summary>F52-01 の機械的な発見元：モデルベース検証がこれらのシードで食い違う（縮小後 6～8 手）。</summary>
    [Theory, Trait("Fable52", "Repro")]
    [InlineData(36)]
    [InlineData(67)]
    [InlineData(94)]
    public Task F52_01_Model_runs_that_found_the_ghost_paths(int seed) => RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 70), seed);

    // ================================================================= F52-02: an answer lost on the way back

    /// <summary>
    /// F52-02a。削除（ごみ箱へ移動）の要求は Google に届いたが応答が失われ、再試行も尽きて「削除できませんでした」になる。
    /// 記憶上はそのファイルがまだ在ることになっているので、同じ名前で次に保存した内容は、ごみ箱の中のファイルへ書き込まれる
    /// （成功と表示され、保管庫のどこにも現れない）。保存するのは Windows エクスプローラー連携・ミラー・転送のいずれか
    /// （同じ記憶を共有する別の NativeVault）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02a_A_file_saved_after_a_delete_whose_answer_was_lost_is_in_the_vault_not_in_the_trash()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        await Put(window.Fs, "report.txt", Bytes(1, 1000));

        LoseAnswerThenStayAway(world.Drive!, "patch");
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.DeleteAsync("report.txt"))));
        world.Drive!.Fault = null;

        var bridge = world.AddActor("bridge", pc);
        var saved = Bytes(2, 500);
        await Put(bridge.Fs, "report.txt", saved, minute: 5);

        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("report.txt", out var found), "the save was reported as done, but the file is nowhere in the vault (it was written into a file in Drive's trash)");
        Assert.Equal(saved, found);
    }

    /// <summary>
    /// F52-02b。改名の応答が失われた後、旧名へ保存すると、改名後の（別名になった）ファイルの中身が置き換わり、
    /// 旧名のファイルはできない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02b_A_file_saved_under_the_old_name_after_a_rename_whose_answer_was_lost_does_not_replace_the_renamed_file()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        var original = Bytes(1, 1000);
        await Put(window.Fs, "report.txt", original);

        LoseAnswerThenStayAway(world.Drive!, "patch");
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.MoveAsync("report.txt", "report-2025.txt"))));
        world.Drive!.Fault = null;

        var bridge = world.AddActor("bridge", pc);
        var next = Bytes(2, 500);
        await Put(bridge.Fs, "report.txt", next, minute: 5);

        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.ContainsKey("report-2025.txt"), "Google renamed the file (only its answer was lost)");
        Assert.Equal(original, files["report-2025.txt"]);
        Assert.True(files.TryGetValue("report.txt", out var found), "the file saved under the old name is not there");
        Assert.Equal(next, found);
    }

    /// <summary>
    /// F52-02c。上書きアップロードの応答が失われると、Drive 上は新しい内容なのに、この PC は古い版の鍵と大きさで読み、
    /// 正常なファイルを「破損」（認証エラー）として扱う。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02c_A_file_whose_upload_answer_was_lost_is_read_as_it_is_in_the_drive()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "data.bin", Bytes(1, 100_000));
        Assert.Equal(100_000, (await ReadAll(window.Fs, "data.bin")).Length);

        LoseAnswerThenStayAway(world.Drive!, "uploadSmall");
        var replaced = Bytes(2, 70_000);
        Assert.True(IsFailure(await Record.ExceptionAsync(() => Put(window.Fs, "data.bin", replaced, minute: 5))));
        world.Drive!.Fault = null;

        var (_, files, _) = await world.FreshViewAsync();
        Assert.Equal(replaced, files["data.bin"]);
        // What this PC reads is what the vault holds (never "damaged").
        Assert.Equal(replaced, await ReadAll(window.Fs, "data.bin"));
    }

    // ================================================================= F52-03: a look that failed

    /// <summary>
    /// F52-03。フォルダーの移動・削除などの直前確認（今の状態を名前で問い直す）が通信断で失敗すると、そのフォルダーは
    /// 「無い」と記憶されたままになる。その後の保存（転送ジョブなど別の NativeVault）は同名の空フォルダーを新しく作り、
    /// 元のフォルダーとその中身は、新しい方の陰に隠れてどの端末からも見えなくなる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_03_A_look_at_a_folder_that_failed_does_not_hide_the_folder_behind_a_new_empty_one()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        var kept = Bytes(1, 300);
        await Put(window.Fs, "Photos/2025.jpg", kept);
        await window.Fs.ListAsync("");

        // No connection while the folder is renamed: "名前を変更できませんでした".
        world.Drive!.Fault = _ => SimFault.DropBefore;
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.MoveAsync("Photos", "Pictures"))));
        world.Drive.Fault = null;

        // The connection is back; an upload into the folder (a transfer has a vault of its own on the same storage).
        var transfer = world.AddActor("transfer", pc);
        var added = Bytes(2, 200);
        await Put(transfer.Fs, "Photos/2026.jpg", added, minute: 5);

        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.True(files.ContainsKey("Photos/2025.jpg"), "the folder's file from before is gone from every PC's view (hidden behind a second folder of the same name)");
        Assert.Equal(kept, files["Photos/2025.jpg"]);
        Assert.Equal(added, files["Photos/2026.jpg"]);
    }

    // ================================================================= F52-04..07: two devices

    /// <summary>
    /// F52-04。端末 B が端末 A の削除を知らないまま同じファイルへ上書き保存すると、ごみ箱の中のファイルが更新され、
    /// 「アップロードしました」になるが保管庫には現れない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04a_A_file_saved_over_one_another_device_deleted_is_in_the_vault_or_refused()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "notes.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync(""));
        await a.Fs.DeleteAsync("notes.txt");

        var saved = Bytes(2, 500);
        var error = await Record.ExceptionAsync(() => Put(b.Fs, "notes.txt", saved, minute: 5));
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("notes.txt", out var found), "the save was reported as done, but the file is in Drive's trash");
        Assert.Equal(saved, found);
    }

    /// <summary>F52-04b。同じく、別端末が削除したフォルダーの中へ保存すると、成功表示のままごみ箱の中に作られる。</summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04b_A_file_saved_into_a_folder_another_device_deleted_is_in_the_vault_or_refused()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "docs/a.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync("docs"));
        await a.Fs.DeleteAsync("docs");

        var saved = Bytes(2, 500);
        var error = await Record.ExceptionAsync(() => Put(b.Fs, "docs/b.txt", saved, minute: 5));
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("docs/b.txt", out var found), "the save was reported as done, but the file is inside a trashed folder");
        Assert.Equal(saved, found);
    }

    /// <summary>
    /// F52-04c。別端末が削除したフォルダーは、こちらでは「空のフォルダー」として開ける（「見つかりません」にならない）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04c_A_folder_another_device_deleted_is_not_shown_as_an_empty_folder()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "docs/a.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync("docs"));
        await a.Fs.DeleteAsync("docs");
        await Assert.ThrowsAnyAsync<IOException>(() => b.Fs.ListAsync("docs"));
    }

    /// <summary>
    /// F52-05。二台がそれぞれ別のファイルを同じ名前へ改名すると、両方とも成功し、Drive には同名の 2 件ができる。
    /// 片方は「古い複製」として隠れ、その名前への次の保存で、誰も削除していないのにごみ箱へ送られる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_05_Two_devices_renaming_different_files_to_one_name_lose_neither()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        var (draft, final) = (Bytes(1, 1000), Bytes(2, 2000));
        await Put(a.Fs, "draft.txt", draft, minute: 1);
        await Put(a.Fs, "final.txt", final, minute: 2);
        Assert.Equal(2, (await b.Fs.ListAsync("")).Count);

        await a.Fs.MoveAsync("draft.txt", "report.txt");
        // (device B has not looked again; it may be refused, or keep both: never hide one of them)
        await Record.ExceptionAsync(() => b.Fs.MoveAsync("final.txt", "report.txt"));

        var (_, files, _) = await world.FreshViewAsync();
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(draft));
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(final));

        // A third PC saves "report.txt" again: standard PATCH overwrites without polluting Drive's trash;
        // prior content is preserved in Drive Revisions and the rival file stays untouched.
        var c = world.AddActor("deviceC");
        await c.Fs.ListAsync("");
        await Put(c.Fs, "report.txt", Bytes(3, 300), minute: 9);
        var all = world.Drive!.AllFiles();
        Assert.DoesNotContain(all, file => world.Drive.IsTrashed(file));
        Assert.Contains(all, file => !world.Drive.IsTrashed(file) && file.Revisions.Count >= 2);
        (_, files, _) = await world.FreshViewAsync();
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(final) || bytes.AsSpan().SequenceEqual(draft));
    }

    /// <summary>
    /// F52-06。同時でなくても起きる同名フォルダーの二重作成：A が作ったフォルダーの中に B がサブフォルダーとファイルを
    /// 作った後、A（自分が作った時点の「空」を覚えたまま）が同じサブフォルダーへ保存すると、同名フォルダーが 2 つでき、
    /// B のファイルはどの端末からも見えなくなる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_06_A_folder_another_device_made_meanwhile_is_not_shadowed_by_a_second_one()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await a.Fs.CreateFolderAsync("Shared");
        var fromB = Bytes(1, 1000);
        await Put(b.Fs, "Shared/2026/b.txt", fromB, minute: 1);
        var fromA = Bytes(2, 500);
        await Put(a.Fs, "Shared/2026/a.txt", fromA, minute: 2);

        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.True(files.ContainsKey("Shared/2026/b.txt"), "device B's file is hidden behind device A's second folder of the same name");
        Assert.True(files.ContainsKey("Shared/2026/a.txt"));
    }

    /// <summary>
    /// F52-07。別端末が上書きして大きくなったファイルを、古い大きさを覚えたままの端末で読む（PCへ保存・開く）と、
    /// 古い大きさが 32 KiB の倍数のとき、新しい内容の先頭だけが「正常終了」で返る（切り詰められたファイルが保存される）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_07_A_file_another_device_replaced_is_read_whole_or_not_at_all()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "ledger.db", Bytes(1, 32768), minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));
        var grown = Bytes(2, 65536);
        await Put(a.Fs, "ledger.db", grown, minute: 2);

        byte[] read;
        try { read = await ReadAll(b.Fs, "ledger.db"); }
        catch (Exception error) when (IsFailure(error) || error is System.Security.Cryptography.CryptographicException) { return; }
        Assert.True(read.AsSpan().SequenceEqual(grown), $"device B read {read.Length} of the file's {grown.Length} bytes and took that for the whole file");
    }

    /// <summary>
    /// F52-08。大きなファイルの上書きアップロード（再開可能アップロード）の途中で別端末がそのファイルを削除すると、
    /// アップロードは「完了」するが、内容はごみ箱の中のファイルに入る。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_08_An_upload_over_a_file_another_device_deletes_meanwhile_is_in_the_vault_or_fails()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "movie.bin", Bytes(1, 6 * 1024 * 1024), minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));

        var deleted = false;
        world.Drive!.Before = async request =>
        {
            // (while device A's upload session is open and its bytes are on their way)
            if (request.Kind != "uploadChunk" || deleted) return;
            deleted = true;
            world.Drive.Before = null;
            await b.Fs.DeleteAsync("movie.bin");
        };
        var next = Bytes(2, 6 * 1024 * 1024);
        var error = await Record.ExceptionAsync(() => Put(a.Fs, "movie.bin", next, minute: 5));
        Assert.True(deleted);
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("movie.bin", out var found), "the upload was reported as done, but its file is in Drive's trash");
        Assert.Equal(next, found);
    }

    // ================================================================= F52-09: saving search results to this PC

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, () => dispatcher!.InvokeShutdown());
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var wait = 0; job.IsActive && wait < 600; wait++) await Task.Delay(50);
        Assert.False(job.IsActive, "the transfer did not end");
        return job;
    }

    /// <summary>
    /// F52-09。検索結果には別フォルダーの同名ファイルが並ぶ。それらをまとめて「PCへ保存」すると、保存先の名前を
    /// 保存前にまとめて決めるため 2 件目が 1 件目と同じパスになり、ジョブが失敗する（2 件目以降は保存されない）。
    /// フォルダー同士が同名なら、黙って 1 つのフォルダーへ混ざる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_09_Search_results_of_one_name_from_different_folders_are_all_saved_to_this_pc()
    {
        using var world = new SimWorld(onDrive: false);
        var window = world.AddActor("window");
        var (first, second) = (Bytes(1, 100), Bytes(2, 200));
        await Put(window.Fs, "2025/report.txt", first);
        await Put(window.Fs, "2026/report.txt", second);
        var found = (await window.Fs.SearchAsync("", "report")).OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(2, found.Count);

        var target = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, "fable52-save-" + Guid.NewGuid().ToString("N"))).FullName;
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var job = await Finished(new TransferQueue(dispatcher) { Activities = new ActivityLog() }.SaveToPc(window.Fs, found, target));
            Assert.Equal(TransferState.Completed, job.State);
            var saved = Directory.GetFiles(target).Select(File.ReadAllBytes).ToList();
            Assert.Equal(2, saved.Count);
            Assert.Contains(saved, bytes => bytes.AsSpan().SequenceEqual(first));
            Assert.Contains(saved, bytes => bytes.AsSpan().SequenceEqual(second));
        }
        finally { stop(); }
    }

    // ================================================================= known (astra 01 / neon C-01 / fable 5), with what is new about it

    /// <summary>
    /// 既知の「古いディレクトリ ID」（bug-audit-astra.md 01、bug-audit-neon.md C-01、bug-audit-fable.md 5）の実行可能な確認。
    /// 新しく確かめた点：端末が Drive の変更フィードを読み終えた後でも直らない（DriveVaultStorage の記憶は更新されるが、
    /// NativeVault の ID 表は更新されない）。別端末が改名したフォルダーの旧名へ保存すると、改名後のフォルダーへ入る。
    /// </summary>
    [Fact, Trait("Fable52", "KnownRepro")]
    public async Task Known_C01_A_folder_another_device_renamed_is_not_alive_under_its_old_name_once_the_change_feed_was_read()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await b.Drive!.ChangedFoldersAsync(CancellationToken.None);
        await Put(a.Fs, "Work/doc.txt", Bytes(1, 100));
        await b.Drive.ChangedFoldersAsync(CancellationToken.None);
        Assert.Single(await b.Fs.ListAsync("Work"));
        await a.Fs.MoveAsync("Work", "Done");
        await b.Drive.ChangedFoldersAsync(CancellationToken.None);

        var saved = Bytes(2, 50);
        await Put(b.Fs, "Work/new.txt", saved, minute: 5);
        var (_, files, _) = await world.FreshViewAsync();
        Assert.DoesNotContain("Done/new.txt", files.Keys);
        Assert.Equal(saved, files.GetValueOrDefault("Work/new.txt"));
    }

    /// <summary>
    /// 追加の探索（既定では何もしない）。環境変数 F52_EXPLORE に「構成:最初のシード:個数」を入れて実行すると、その範囲の
    /// シードを走らせ、食い違ったものを縮小して報告する。構成は local / drive / windows / faults / outages / devices。
    /// 例: <c>$env:F52_EXPLORE = "drive:1:300"; dotnet test --filter Explore_more_seeds</c>
    /// </summary>
    [Fact, Trait("Fable52", "Explore")]
    public async Task Explore_more_seeds()
    {
        if (Environment.GetEnvironmentVariable("F52_EXPLORE") is not { Length: > 0 } spec) return;
        var parts = spec.Split(':');
        var (world, actors, options) = parts[0] switch
        {
            "local" => (Local(1), 1, new SimRunner.Options(Steps: 50)),
            "windows" => (DriveWindows(2), 2, new SimRunner.Options(Steps: 60)),
            "faults" => (DriveWindows(1), 1, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, FaultRate: 0.08)),
            "outages" => (DriveWindows(1), 1, new SimRunner.Options(Steps: 40, Search: false, ActorViews: false, Outages: true)),
            "devices" => (DriveDevices(2), 2, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, Poll: true, Devices: true)),
            _ => (DriveWindows(1), 1, new SimRunner.Options(Steps: 70))
        };
        var found = new List<string>();
        for (var seed = int.Parse(parts[1]); seed < int.Parse(parts[1]) + int.Parse(parts[2]); seed++)
        {
            var ops = SimRunner.Generate(seed, actors, options);
            try { await SimRunner.RunAsync(world, ops, options); }
            catch (SimDivergence divergence)
            {
                var (small, problem) = await SimRunner.ShrinkAsync(world, ops, options, divergence.Message);
                var at = int.Parse(problem.Split(':')[0]["step ".Length..]);
                found.Add($"seed {seed}:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", small.Take(at + 1)) + Environment.NewLine + problem);
            }
        }
        Assert.True(found.Count == 0, $"{found.Count} seeds ended apart:" + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, found));
    }

    /// <summary>Devices: each has its own storage (its own memory of the drive).</summary>
    private static Func<SimWorld> DriveDevices(int actors) => () =>
    {
        var world = new SimWorld(onDrive: true);
        for (var index = 0; index < actors; index++) world.AddActor("device" + index);
        return world;
    };

    // ================================================================= guards: what holds today and must keep holding

    private static Func<SimWorld> Local(int actors) => () =>
    {
        var world = new SimWorld(onDrive: false);
        for (var index = 0; index < actors; index++) world.AddActor("window" + index);
        return world;
    };

    /// <summary>Windows of one process: their vaults share the one storage of the location.</summary>
    private static Func<SimWorld> DriveWindows(int actors) => () =>
    {
        var world = new SimWorld(onDrive: true);
        var shared = world.NewStorage("pc");
        for (var index = 0; index < actors; index++) world.AddActor("window" + index, shared);
        return world;
    };

    private static async Task RunModel(Func<SimWorld> world, int actors, SimRunner.Options options, int seed)
    {
        var ops = SimRunner.Generate(seed, actors, options);
        try { await SimRunner.RunAsync(world, ops, options); }
        catch (SimDivergence divergence)
        {
            var (small, problem) = await SimRunner.ShrinkAsync(world, ops, options, divergence.Message);
            var at = int.Parse(problem.Split(':')[0]["step ".Length..]);
            Assert.Fail($"seed {seed}: the vault and the model are apart after these steps:\n  " + string.Join("\n  ", small.Take(at + 1)) + "\n" + problem);
        }
    }

    /// <summary>
    /// モデルベース検証（1 ウィンドウ、この PC 上の保管庫）：作成・上書き・改名（大文字小文字のみを含む）・移動・コピー・
    /// 削除・全体読み・範囲読み・一覧・検索の乱数列を実行し、毎手、起動し直した PC から見た全フォルダー・全バイトを
    /// 単純なモデルと照合する。0・1・32767・32768・32769・65536 バイトと 230 文字超の名前（.c9s）を含む。
    /// </summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_one_window_on_this_pc(int seed) => RunModel(Local(1), 1, new SimRunner.Options(Steps: 50), seed);

    /// <summary>同じ検証を、シミュレートした Google ドライブ上の保管庫で（DriveVaultStorage の記憶を通る）。</summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public Task Model_one_window_in_google_drive(int seed) => RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 70), seed);

    /// <summary>二つのウィンドウ（同じ PC、記憶は共有）がファイルを扱う限り、どちらから見ても同じ（フォルダーの改名を除く：既知の古い ID の問題）。</summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_two_windows_moving_files_only(int seed) => RunModel(DriveWindows(2), 2, new SimRunner.Options(Steps: 60, DirMoves: false, ActorViews: false), seed);

    /// <summary>
    /// 再試行で吸収できる一時障害（要求の 8% を、届く前の切断・応答の喪失・503・429・タイムアウトにする）の下でも、
    /// 成功と報告された操作はすべて残り、失敗した操作は「前」か「後」のどちらかになる。
    /// </summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_one_window_with_requests_failing_now_and_then(int seed) =>
        RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, FaultRate: 0.08), seed);

    /// <summary>
    /// 再開可能アップロード（5 MiB 超）：チャンクの応答喪失・途中までの受信（308 と短い Range）・503・429・
    /// タイムアウト・開始要求の切断が重なっても、保管庫の内容は 1 バイトも違わず、同名のファイルは 1 件だけ。
    /// </summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_resumable_upload_survives_lost_answers_partial_chunks_busy_answers_and_timeouts()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(7, 19 * 1024 * 1024 + 12345);
        var chunk = 0;
        var started = false;
        world.Drive!.Fault = request =>
        {
            if (request.Kind == "uploadStart" && !started) { started = true; return SimFault.DropBefore; }
            if (request.Kind != "uploadChunk") return SimFault.None;
            return Interlocked.Increment(ref chunk) switch
            {
                1 => SimFault.DropAfter,
                3 => SimFault.PartialChunk,
                5 => SimFault.Busy503,
                6 => SimFault.Timeout,
                8 => SimFault.TooMany429,
                _ => SimFault.None
            };
        };
        await Put(window.Fs, "big/video.bin", content);
        world.Drive.Fault = null;
        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.Equal(content, files["big/video.bin"]);
        Assert.Single(world.Drive.AllFiles(), file => file.Content.Length > 10 * 1024 * 1024);
    }

    /// <summary>最後のチャンクの応答だけが失われても（Google 側では完了）、同じファイルが二重にできない。</summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_resumable_upload_whose_last_answer_is_lost_makes_one_file()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(8, 9 * 1024 * 1024);
        var chunks = 0;
        world.Drive!.Fault = request => request.Kind == "uploadChunk" && Interlocked.Increment(ref chunks) == 2 ? SimFault.DropAfter : SimFault.None;
        await Put(window.Fs, "video.bin", content);
        world.Drive.Fault = null;
        var (_, files, _) = await world.FreshViewAsync();
        Assert.Equal(content, files["video.bin"]);
        Assert.Single(world.Drive.AllFiles(), file => file.Content.Length > 5 * 1024 * 1024);
    }

    /// <summary>上書きアップロードを途中で中止しても、前の内容がそのまま残り、Google 側の未完了セッションは閉じられる。</summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task An_upload_called_off_half_way_leaves_the_old_file_and_no_half_file()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var old = Bytes(1, 6 * 1024 * 1024);
        await Put(window.Fs, "video.bin", old);
        using var cancel = new CancellationTokenSource();
        world.Drive!.Before = request =>
        {
            if (request.Kind == "uploadChunk") cancel.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            window.Fs.WriteAsync("video.bin", new BytesSource("video.bin", Bytes(2, 17 * 1024 * 1024), SimWorld.Epoch.AddMinutes(9)), cancel.Token));
        world.Drive.Before = null;
        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.Equal(old, files["video.bin"]);
        Assert.Equal(old, await ReadAll(window.Fs, "video.bin"));
        lock (world.Drive.Log) Assert.Contains(world.Drive.Log, request => request.Kind == "uploadCancel");
    }

    /// <summary>
    /// 「PCへ保存」の途中で別端末が同じファイルを別の内容（同じ大きさ）に上書きしても、保存結果は旧版か新版の
    /// どちらか丸ごと、または失敗であり、両者が混ざったファイルにはならない（端末をまたぐ場合。同一プロセス内の
    /// 上書きで混ざる件は bug-audit-astra.md の 05）。
    /// </summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_file_replaced_by_another_device_while_it_is_read_is_never_a_mix_of_both()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        var (old, next) = (Bytes(1, 3 * 1024 * 1024), Bytes(2, 3 * 1024 * 1024));
        await Put(a.Fs, "movie.bin", old, minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));
        var media = 0;
        world.Drive!.Before = async request =>
        {
            if (request.Kind != "media" || Interlocked.Increment(ref media) != 2) return;
            await Put(a.Fs, "movie.bin", next, minute: 2);
        };
        byte[] read;
        try { read = await ReadAll(b.Fs, "movie.bin"); }
        catch (Exception error) when (IsFailure(error) || error is System.Security.Cryptography.CryptographicException) { return; }
        finally { world.Drive.Before = null; }
        Assert.True(read.AsSpan().SequenceEqual(old) || read.AsSpan().SequenceEqual(next), "the file read is neither the old nor the new one");
    }
}

/// <summary>
/// CryptDrive のエクスプローラー ウィンドウそのもの（WPF、表示はしない）を動かす再現テスト：検索結果の画面での
/// ドラッグ・貼り付け、改名済みフォルダーの旧パスの表示。
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Fable52ExplorerWindowTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "fable52-window-" + Guid.NewGuid().ToString("N"));

    public Fable52ExplorerWindowTests()
    {
        Directory.CreateDirectory(_root);
        CryptDrive.Localization.Loc.SetForTesting(CryptDrive.Localization.Loc.Source);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A vault made in a folder of the test, as the explorer sees one in Google Drive (no Windows Explorer folder connected).</summary>
    private (VaultProfile Vault, byte[] Key) DriveVault()
    {
        var folder = CryptDrive.Crypto.CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "fable52-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive") };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        CryptDrive.Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        return (vault, CryptDrive.Crypto.VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private static VaultExplorerWindow NewWindow(string vaultId)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher) { Activities = new ActivityLog() },
            ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
        };
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
    }

    private static void Pump(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>A drop on <paramref name="target"/> of items dragged out of an explorer's list (its "CryptDrive.VaultItems" data), as WPF raises it.</summary>
    private static void Drop(System.Windows.UIElement target, string fsId, params string[] paths)
    {
        var data = new System.Windows.DataObject("CryptDrive.VaultItems", string.Join('\n', new[] { fsId }.Concat(paths)));
        var constructor = typeof(System.Windows.DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)[0];
        var args = (System.Windows.DragEventArgs)constructor.Invoke([data, System.Windows.DragDropKeyStates.None, System.Windows.DragDropEffects.Move | System.Windows.DragDropEffects.Copy, target, new System.Windows.Point(4, 4)]);
        args.RoutedEvent = System.Windows.DragDrop.DropEvent;
        target.RaiseEvent(args);
    }

    /// <summary>
    /// F52-10a。検索結果の画面では、行をほんの少しドラッグして同じ一覧の上（空白や別のファイルの行）で離すだけで、
    /// そのファイルがサブフォルダーから「検索したフォルダー」の直下へ移動する（確認なし）。通常のフォルダー表示では
    /// 同じ操作は何も起こさない。Windows のエクスプローラーの検索結果では何も起きない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_10a_A_search_result_dropped_on_the_results_stays_in_its_folder()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("2025");
            open.CreateDirectory("2025/invoices");
            await open.WriteAsync("2025/invoices/january.pdf", new MemoryStream(new byte[10]));
        }
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("january"));
                Assert.Equal(["2025/invoices/january.pdf"], window.RowsForTesting.Select(row => row.Path));
                Drop(window.ListForTesting, vault.Id, "2025/invoices/january.pdf");
                // (what the drop started, if anything, is over)
                var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
                Pump(() => DateTime.UtcNow > until, "the drop");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
        using var check = new NativeVault(vault.EncryptedFolder, key);
        Assert.Equal(["january.pdf"], check.List("2025/invoices").Select(entry => entry.Name));
        Assert.DoesNotContain(check.List(""), entry => entry.Name == "january.pdf");
    }

    /// <summary>
    /// F52-10b。検索結果の画面で切り取り→貼り付けをすると、検索したフォルダーの直下へ移動する。別フォルダーの同名
    /// ファイルを複数選んでいた場合、2 件目以降は黙ってスキップされ、ジョブは「完了」になる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_10b_Search_results_of_one_name_cut_and_pasted_are_all_moved_or_the_user_is_told()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            foreach (var year in new[] { "2025", "2026" })
            {
                open.CreateDirectory(year);
                await open.WriteAsync(year + "/report.txt", new MemoryStream(new byte[year == "2025" ? 5 : 9]));
            }
            open.CreateDirectory("inbox");
        }
        TransferJob? job = null;
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("report"));
                Assert.Equal(2, window.RowsForTesting.Count);
                window.SelectForTesting(window.RowsForTesting);
                window.CutForTesting();
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "inbox")));
                var paste = window.PasteForTesting();
                Pump(() => paste.IsCompleted, "the paste");
                job = paste.Result;
                if (job is not null) Pump(() => job.Finished.IsCompleted, "the move");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
        using var check = new NativeVault(vault.EncryptedFolder, key);
        var moved = check.List("inbox").Count;
        var left = check.List("2025").Count + check.List("2026").Count;
        Assert.Equal(2, moved + left);
        // Both were asked to move: both are in "inbox" (one under another name), or the job does not say "完了" for two items.
        Assert.True(moved == 2 || job is null || job.State != TransferState.Completed || job.MadeItems.Count == 2 && left == 0,
            $"{moved} of 2 items moved, {left} stayed where it was, and the transfer says {job?.State} without a word about it");
    }

    /// <summary>
    /// F52-01d（ウィンドウで見た F52-01）。検索を使った後に別の経路（転送ジョブや Windows エクスプローラー連携と同じく、
    /// 同じ保管庫の別の NativeVault）でフォルダーが改名されると、検索結果に旧名のパスが出て、旧名のパスを開くと
    /// 「見つかりません」ではなく改名後のフォルダーの中身が表示される。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01d_The_window_never_shows_a_renamed_folders_items_under_its_old_path()
    {
        var (vault, key) = DriveVault();
        using var other = new NativeVault(vault.EncryptedFolder, key);
        other.CreateDirectory("Projects");
        await other.WriteAsync("Projects/readme.txt", new MemoryStream(new byte[3]));
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("readme"));
                Assert.Equal(["Projects/readme.txt"], window.RowsForTesting.Select(row => row.Path));

                // (off the window's thread, as a transfer or the Windows Explorer folder's bridge works)
                Wait(Task.Run(async () =>
                {
                    await other.WriteAsync("Projects/notes.txt", new MemoryStream(new byte[3]));
                    await other.MoveAsync("Projects", "Archive");
                    await other.CreateDirectoryAsync("Archive/2026");
                    await other.WriteAsync("Archive/2026/plan.txt", new MemoryStream(new byte[3]));
                }));

                Wait(window.SearchForTesting("plan"));
                Pump(() => window.RowsForTesting.Count > 0, "the results");
                var found = window.RowsForTesting.Select(row => row.Path).Order(StringComparer.Ordinal).ToList();
                Wait(window.SearchForTesting(""));
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Projects/2026")));
                var shownUnderTheOldPath = window.RowsForTesting.Select(row => row.Path).ToList();
                Assert.Equal(["Archive/2026/plan.txt"], found);
                Assert.Empty(shownUnderTheOldPath);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}

// ============================================================================================ the simulated Google Drive

/// <summary>What the simulated Google Drive does with one request (fault injection).</summary>
internal enum SimFault
{
    None,
    /// <summary>The connection drops before Google sees the request (nothing changes there).</summary>
    DropBefore,
    /// <summary>Google does what was asked, but the answer never arrives (the client cannot tell it from <see cref="DropBefore"/>).</summary>
    DropAfter,
    Busy503,
    TooMany429,
    RateLimit403,
    /// <summary>No answer in time: what HttpClient's own timeout throws (a TaskCanceledException whose token is not the caller's).</summary>
    Timeout,
    /// <summary>A chunk of a resumable upload of which Google keeps only the first half (308 with a shorter Range).</summary>
    PartialChunk
}

/// <summary>One request as the simulated Drive saw it.</summary>
internal sealed record SimRequest(int Number, string Kind, HttpMethod Method, string? TargetId);

/// <summary>
/// A Google Drive (API v3) in memory for stateful simulation: what <see cref="MemoryDrive"/> does, plus what the real
/// Drive does and matters for races between devices: an item inside a trashed folder counts as trashed (files.list with
/// "trashed = false" leaves it out), a trashed file can still be renamed, moved and given new content, a file can be made
/// inside a trashed folder, resumable uploads (308 / Range / DELETE), and faults injected per request (a dropped
/// connection before or after Google acted, 429 / 503 / 403 rateLimitExceeded, HttpClient's timeout, a chunk kept only
/// in part). Every device of a test has its own <see cref="DriveApi"/> and <see cref="DriveVaultStorage"/> over the one
/// drive, as PCs have.
/// </summary>
internal sealed partial class SimDrive : HttpMessageHandler
{
    public sealed class Node
    {
        public required string Id;
        public required string Name;
        public required bool IsFolder;
        public string? Parent;
        public byte[] Content = [];
        public DateTime Modified;
        public bool Trashed;
        /// <summary>Drive's version: up by one with every change of the item.</summary>
        public long Version = 1;
        /// <summary>Drive's revision history for a binary file (headRevisionId → bytes).</summary>
        public readonly Dictionary<string, byte[]> Revisions = new(StringComparer.Ordinal);
        public string? Head;
    }

    private sealed class Session
    {
        public string? ExistingId, Parent, Name;
        public DateTime? Modified;
        public long Total;
        public readonly MemoryStream Received = new();
        public Node? Done;
        public bool Cancelled;
    }

    public const string RootId = "sim-root";
    public readonly Dictionary<string, Node> Items = new(StringComparer.Ordinal);
    public readonly List<string> Changes = [];
    public readonly List<SimRequest> Log = [];
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private int _nextId, _nextSession, _requests, _revision;
    private DateTime _clock = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>How far Drive's clock goes on with each change (modifiedTime has milliseconds).</summary>
    public TimeSpan ClockStep = TimeSpan.FromSeconds(1);

    /// <summary>Decides what happens to a request (none: it is answered).</summary>
    public Func<SimRequest, SimFault>? Fault;

    /// <summary>Awaited before a request is looked at (outside the drive's lock): another device acts in between.</summary>
    public Func<SimRequest, Task>? Before;

    public int Requests => Volatile.Read(ref _requests);

    public SimDrive() => Items[RootId] = new Node { Id = RootId, Name = "vault", IsFolder = true, Parent = "my-drive", Modified = _clock };

    public DriveApi Api() => new(_ => Task.FromResult("token"), this) { RetryDelay = TimeSpan.FromMilliseconds(1), ChunkSize = 8 * 1024 * 1024 };

    private DateTime Tick() => _clock += ClockStep;

    private void NewRevision(Node item)
    {
        var rev = "r" + (++_revision);
        item.Revisions[rev] = item.Content.ToArray();
        item.Head = rev;
    }

    /// <summary>Trashed itself, or inside a trashed folder (as Drive's "trashed" says for both).</summary>
    public bool IsTrashed(Node node)
    {
        for (var current = node; current is not null; current = current.Parent is { } parent && Items.TryGetValue(parent, out var up) ? up : null)
            if (current.Trashed) return true;
        return false;
    }

    /// <summary>The items in a folder that a fresh listing shows.</summary>
    public IEnumerable<Node> Children(string parent) { lock (Items) return Items.Values.Where(item => item.Parent == parent && !IsTrashed(item)).ToList(); }

    /// <summary>Every file (not folder) Drive holds, trashed or not: nothing is ever destroyed here, only trashed.</summary>
    public IReadOnlyList<Node> AllFiles() { lock (Items) return Items.Values.Where(item => !item.IsFolder).ToList(); }

    private Node Add(string parent, string name, bool folder, byte[]? content = null, DateTime? modified = null)
    {
        var now = Tick();
        var item = new Node { Id = "s" + (++_nextId).ToString("D6"), Name = name, IsFolder = folder, Parent = parent, Content = content ?? [], Modified = modified ?? now };
        if (!folder) NewRevision(item);
        Items[item.Id] = item;
        Changes.Add(item.Id);
        return item;
    }

    private JsonObject Json(Node item) => new()
    {
        ["id"] = item.Id, ["name"] = item.Name, ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
        ["size"] = item.IsFolder ? null : item.Content.Length.ToString(), ["modifiedTime"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        ["parents"] = item.Parent is null ? null : new JsonArray(item.Parent), ["trashed"] = IsTrashed(item),
        ["version"] = item.Version.ToString(),
        ["md5Checksum"] = item.IsFolder ? null : Convert.ToHexString(System.Security.Cryptography.MD5.HashData(item.Content)).ToLowerInvariant(),
        ["headRevisionId"] = item.IsFolder ? null : item.Head
    };

    private static HttpResponseMessage Answer(JsonNode json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string reason) =>
        Answer(new JsonObject { ["error"] = new JsonObject { ["message"] = reason, ["errors"] = new JsonArray(new JsonObject { ["reason"] = reason }) } }, status);

    [GeneratedRegex("'(?<parent>[^']+)' in parents")]
    private static partial Regex ParentQuery();

    [GeneratedRegex(" and name = '(?<name>(?:[^'\\\\]|\\\\.)*)'")]
    private static partial Regex NameQuery();

    private static (string Kind, string? Target) Classify(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var last = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        if (path.EndsWith("/changes/startPageToken")) return ("startPageToken", null);
        if (path.EndsWith("/changes")) return ("changes", null);
        if (path.StartsWith("/upload/"))
        {
            if (query["upload_id"] is { } session) return (request.Method == HttpMethod.Delete ? "uploadCancel" : "uploadChunk", session);
            var target = path.EndsWith("/files") ? null : last;
            return (query["uploadType"] == "resumable" ? "uploadStart" : "uploadSmall", target);
        }
        if (path.EndsWith("/files") && request.Method == HttpMethod.Get) return ("list", null);
        if (path.EndsWith("/copy") && request.Method == HttpMethod.Post) return ("copy", Uri.UnescapeDataString(path.Split('/')[^2]));
        if (path.EndsWith("/files") && request.Method == HttpMethod.Post) return ("createFolder", null);
        // (a revision of a file's content: its bytes never change, the sim's files are never written in place)
        if (request.Method == HttpMethod.Get && path.Contains("/revisions/", StringComparison.Ordinal)) return ("media", Uri.UnescapeDataString(path.Split('/')[^3]));
        if (request.Method == HttpMethod.Get) return (query["alt"] == "media" ? "media" : "get", last);
        if (request.Method == HttpMethod.Patch) return ("patch", last);
        return ("other", last);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (kind, target) = Classify(request);
        var sim = new SimRequest(Interlocked.Increment(ref _requests), kind, request.Method, target);
        lock (Log) Log.Add(sim);
        if (Before is { } before) await before(sim);
        cancellationToken.ThrowIfCancellationRequested();
        var fault = Fault?.Invoke(sim) ?? SimFault.None;
        switch (fault)
        {
            case SimFault.DropBefore: throw new HttpRequestException("sim: the connection dropped before the request arrived");
            case SimFault.Timeout: throw new TaskCanceledException("sim: no answer in time", new TimeoutException());
            case SimFault.Busy503: return Error(HttpStatusCode.ServiceUnavailable, "backendError");
            case SimFault.TooMany429: return Error(HttpStatusCode.TooManyRequests, "rateLimitExceeded");
            case SimFault.RateLimit403: return Error(HttpStatusCode.Forbidden, "userRateLimitExceeded");
        }
        var response = await HandleAsync(request, kind, target, fault == SimFault.PartialChunk, cancellationToken);
        if (fault != SimFault.DropAfter) return response;
        response.Dispose();
        throw new HttpRequestException("sim: Google did it, but its answer was lost");
    }

    private static DateTime? ModifiedOf(JsonNode metadata) =>
        (string?)metadata["modifiedTime"] is { } time ? DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal) : null;

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string kind, string? target, bool partial, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        switch (kind)
        {
            case "startPageToken":
                lock (Items) return Answer(new JsonObject { ["startPageToken"] = Changes.Count.ToString() });
            case "changes":
                lock (Items)
                {
                    var from = int.Parse(query["pageToken"]!);
                    var changes = new JsonArray(Changes.Skip(from).Select(id => (JsonNode)new JsonObject
                    {
                        ["fileId"] = id, ["removed"] = !Items.ContainsKey(id), ["file"] = Items.TryGetValue(id, out var item) ? Json(item) : null
                    }).ToArray());
                    return Answer(new JsonObject { ["changes"] = changes, ["newStartPageToken"] = Changes.Count.ToString() });
                }
            case "uploadSmall":
            {
                var parts = ((MultipartContent)request.Content!).ToList();
                var metadata = JsonNode.Parse(await parts[0].ReadAsStringAsync(cancellationToken))!;
                var content = await parts[1].ReadAsByteArrayAsync(cancellationToken);
                lock (Items) return Store(target, metadata, content);
            }
            case "uploadStart":
            {
                var metadata = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                lock (Items)
                {
                    if (request.Method == HttpMethod.Patch && metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                    if (target is not null && !Items.ContainsKey(target)) return Error(HttpStatusCode.NotFound, "notFound");
                    var id = "u" + (++_nextSession);
                    _sessions[id] = new Session
                    {
                        ExistingId = target, Parent = (string?)metadata["parents"]?[0], Name = (string?)metadata["name"], Modified = ModifiedOf(metadata),
                        Total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").First())
                    };
                    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                    response.Headers.Location = new Uri($"https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id={id}");
                    return response;
                }
            }
            case "uploadCancel":
                lock (Items)
                {
                    if (_sessions.TryGetValue(target!, out var cancelled)) cancelled.Cancelled = true;
                    return new HttpResponseMessage((HttpStatusCode)499) { Content = new StringContent("") };
                }
            case "uploadChunk":
            {
                var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                var range = request.Content?.Headers.ContentRange;
                lock (Items)
                {
                    if (!_sessions.TryGetValue(target!, out var session) || session.Cancelled) return Error(HttpStatusCode.NotFound, "notFound");
                    if (session.Done is { } done) return Answer(Json(done));
                    if (range?.From is { } from && bytes.Length > 0)
                    {
                        if (from != session.Received.Length) return Error(HttpStatusCode.BadRequest, "badRange");
                        session.Received.Write(bytes, 0, partial ? bytes.Length / 2 : bytes.Length);
                    }
                    if (session.Received.Length < session.Total)
                    {
                        var more = new HttpResponseMessage((HttpStatusCode)308) { Content = new StringContent("") };
                        if (session.Received.Length > 0) more.Headers.TryAddWithoutValidation("Range", $"bytes=0-{session.Received.Length - 1}");
                        return more;
                    }
                    var metadata = new JsonObject();
                    if (session.ExistingId is null)
                    {
                        metadata["name"] = session.Name;
                        if (session.Parent is not null) metadata["parents"] = new JsonArray(session.Parent);
                    }
                    if (session.Modified is { } modified) metadata["modifiedTime"] = modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                    var stored = Store(session.ExistingId, metadata, session.Received.ToArray());
                    if (stored.IsSuccessStatusCode) session.Done = Items.Values.First(item => item.Id == (string)JsonNode.Parse(stored.Content.ReadAsStringAsync(CancellationToken.None).Result)!["id"]!);
                    return stored;
                }
            }
        }
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Items)
        {
            switch (kind)
            {
                case "list":
                {
                    var q = query["q"]!;
                    var parents = ParentQuery().Matches(q).Select(match => match.Groups["parent"].Value).ToHashSet(StringComparer.Ordinal);
                    var named = NameQuery().Match(q);
                    var name = named.Success ? named.Groups["name"].Value.Replace("\\'", "'").Replace("\\\\", "\\") : null;
                    var all = Items.Values.Where(item => item.Parent is { } parent && parents.Contains(parent) && !IsTrashed(item) && (name is null || item.Name == name))
                        .OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
                    return Answer(new JsonObject { ["files"] = new JsonArray(all.Select(item => (JsonNode)Json(item)).ToArray()) });
                }
                case "copy":
                {
                    if (!Items.TryGetValue(target!, out var source) || source.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
                    var metadata = JsonNode.Parse(body!)!;
                    return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, false, source.Content.ToArray(), ModifiedOf(metadata))));
                }
                case "createFolder":
                {
                    var metadata = JsonNode.Parse(body!)!;
                    return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, true)));
                }
            }
            if (!Items.TryGetValue(target!, out var found)) return Error(HttpStatusCode.NotFound, "notFound");
            switch (kind)
            {
                case "media":
                {
                    var content = found.Content;
                    var path = request.RequestUri!.AbsolutePath;
                    if (path.IndexOf("/revisions/", StringComparison.Ordinal) is var at and > 0)
                    {
                        var rev = Uri.UnescapeDataString(path[(at + "/revisions/".Length)..]);
                        if (!found.Revisions.TryGetValue(rev, out content)) return Error(HttpStatusCode.NotFound, "revisionNotFound");
                    }
                    var range = request.Headers.Range!.Ranges.Single();
                    var from = (int)range.From!.Value;
                    if (from >= content.Length) return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new StringContent("{}") };
                    var to = (int)Math.Min(range.To!.Value, content.Length - 1);
                    var answer = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content[from..(to + 1)]) };
                    answer.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, content.Length);
                    return answer;
                }
                case "get": return Answer(Json(found));
                case "patch":
                {
                    var change = JsonNode.Parse(body!)!;
                    if (change["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                    if (query["addParents"] is { } to)
                    {
                        if (query["removeParents"] != found.Parent) return Error(HttpStatusCode.BadRequest, "badParent");
                        found.Parent = to;
                    }
                    if ((bool?)change["trashed"] == true) found.Trashed = true;
                    if ((bool?)change["trashed"] == false) found.Trashed = false;
                    if ((string?)change["name"] is { } newName) found.Name = newName;
                    Tick();
                    found.Version++;
                    Changes.Add(found.Id);
                    return Answer(Json(found));
                }
            }
        }
        throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
    }

    /// <summary>New content for <paramref name="existingId"/> (PATCH, preserving Trashed &amp; prior Revisions), or a new file (POST).</summary>
    private HttpResponseMessage Store(string? existingId, JsonNode metadata, byte[] content)
    {
        if (existingId is not null)
        {
            if (metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
            if (!Items.TryGetValue(existingId, out var existing) || existing.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
            existing.Content = content;
            existing.Modified = ModifiedOf(metadata) ?? Tick();
            existing.Version++;
            NewRevision(existing);
            Changes.Add(existing.Id);
            return Answer(Json(existing));
        }
        var parent = (string)metadata["parents"]![0]!;
        if (!Items.ContainsKey(parent)) return Error(HttpStatusCode.NotFound, "notFound");
        var added = Add(parent, (string)metadata["name"]!, false, content, ModifiedOf(metadata));
        return Answer(Json(added));
    }
}

// ============================================================================================ the model and its runner

/// <summary>The simple truth a vault is compared with: cleartext paths → bytes, and the folders.</summary>
internal sealed class SimModel
{
    public readonly SortedDictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    public readonly SortedSet<string> Dirs = new(StringComparer.Ordinal);

    public bool IsDir(string path) => path.Length == 0 || Dirs.Contains(path);
    public bool IsFile(string path) => Files.ContainsKey(path);
    public bool Exists(string path) => IsDir(path) || IsFile(path);

    private static IEnumerable<string> Ancestors(string path)
    {
        for (var parent = VaultStorage.Parent(path); parent.Length > 0; parent = VaultStorage.Parent(parent)) yield return parent;
    }

    private bool AncestorIsFile(string path) => Ancestors(path).Any(IsFile);

    private void MakeAncestors(string path) { foreach (var ancestor in Ancestors(path)) Dirs.Add(ancestor); }

    private static bool Under(string path, string folder) => path.StartsWith(folder + "/", StringComparison.Ordinal);

    /// <summary>Each returns null when the operation succeeds (and was applied), else why it must fail (nothing changed).</summary>
    public string? Write(string path, byte[] bytes)
    {
        if (AncestorIsFile(path)) return "a parent is a file";
        if (IsDir(path)) return "a folder of that name";
        MakeAncestors(path);
        Files[path] = bytes;
        return null;
    }

    public string? CreateFolder(string path)
    {
        if (AncestorIsFile(path)) return "a parent is a file";
        if (IsFile(path)) return "a file of that name";
        MakeAncestors(path);
        Dirs.Add(path);
        return null;
    }

    public string? Delete(string path)
    {
        if (path.Length == 0 || !Exists(path)) return "not there";
        Files.Remove(path);
        Dirs.Remove(path);
        foreach (var key in Files.Keys.Where(key => Under(key, path)).ToArray()) Files.Remove(key);
        foreach (var key in Dirs.Where(key => Under(key, path)).ToArray()) Dirs.Remove(key);
        return null;
    }

    public string? Move(string from, string to)
    {
        if (from == to) return null;
        if (from.Length == 0 || !Exists(from)) return "not there";
        if (AncestorIsFile(to)) return "a parent is a file";
        // (the explorer's file system makes the destination's folders before the vault looks at the move itself)
        MakeAncestors(to);
        if (Under(to, from)) return "into itself";
        if (Exists(to)) return "the target exists";
        Relocate(from, to, keep: false);
        return null;
    }

    public string? Copy(string from, string to)
    {
        if (from == to || Under(to, from)) return "into itself";
        if (from.Length == 0 || !Exists(from)) return "not there";
        if (AncestorIsFile(to)) return "a parent is a file";
        MakeAncestors(to);
        if (Exists(to)) return "the target exists";
        Relocate(from, to, keep: true);
        return null;
    }

    private void Relocate(string from, string to, bool keep)
    {
        if (IsFile(from))
        {
            Files[to] = Files[from];
            if (!keep) Files.Remove(from);
            return;
        }
        var files = Files.Where(pair => Under(pair.Key, from)).ToArray();
        var dirs = Dirs.Where(key => Under(key, from)).ToArray();
        if (!keep)
        {
            Dirs.Remove(from);
            foreach (var (key, _) in files) Files.Remove(key);
            foreach (var key in dirs) Dirs.Remove(key);
        }
        Dirs.Add(to);
        foreach (var (key, bytes) in files) Files[to + key[from.Length..]] = bytes;
        foreach (var key in dirs) Dirs.Add(to + key[from.Length..]);
    }

    public IEnumerable<string> ChildNames(string folder) =>
        Files.Keys.Concat(Dirs).Where(key => VaultStorage.Parent(key) == folder).Select(VaultStorage.Name);

    public string Describe() =>
        string.Join("\n", Dirs.Select(dir => $"  [dir ] {SimOp.Short(dir)}").Concat(Files.Select(file => $"  [file] {SimOp.Short(file.Key)} ({file.Value.Length} B, {SimOp.Tag(file.Value)})")));
}

internal enum SimOpKind { Write, CreateFolder, Delete, Move, Copy, Read, ReadRange, List, Search, Poll }

/// <summary>One step of a run, with everything it needs (a run replays the same from its steps alone).</summary>
internal sealed record SimOp(SimOpKind Kind, int Actor, string Path, string To = "", int Size = 0, int Seed = 0, int Minute = 0)
{
    public byte[] Bytes()
    {
        var bytes = new byte[Size];
        new Random(Seed).NextBytes(bytes);
        return bytes;
    }

    public static string Short(string path) => string.Join('/', path.Split('/').Select(part => part.Length > 24 ? part[..10] + "…(" + part.Length + ")" : part));
    public static string Tag(byte[] bytes) => bytes.Length == 0 ? "empty" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..8];

    public override string ToString() => Kind switch
    {
        SimOpKind.Write => $"#{Actor} write {Short(Path)} ({Size} B, seed {Seed}, t+{Minute}m)",
        SimOpKind.Move or SimOpKind.Copy => $"#{Actor} {Kind.ToString().ToLowerInvariant()} {Short(Path)} -> {Short(To)}",
        SimOpKind.Search => $"#{Actor} search \"{Path}\"",
        SimOpKind.Poll => $"#{Actor} reads Drive's change feed",
        _ => $"#{Actor} {Kind.ToString().ToLowerInvariant()} {Short(Path)}"
    };
}

/// <summary>A file's bytes as something to upload (the explorer's uploads read such a source).</summary>
internal sealed class BytesSource(string name, byte[] bytes, DateTime? modifiedUtc) : ITransferSource
{
    public string Name => name;
    public bool IsDirectory => false;
    public long Length => bytes.Length;
    public DateTime? ModifiedUtc => modifiedUtc;
    public string? LocalPath => null;
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ITransferSource>>([]);
}

/// <summary>A run found the vault and the model apart.</summary>
internal sealed class SimDivergence(string message) : Exception(message);

/// <summary>
/// A vault somewhere (a folder of this PC, or the simulated Drive) and the "actors" using it: explorer windows of one
/// process (their vaults share one storage, as <see cref="VaultStorage.Open"/> gives them) or devices (each its own
/// storage and so its own memory of the drive). A fresh reader (a new storage, a new vault: a PC that just started)
/// tells what is really there.
/// </summary>
internal sealed class SimWorld : IDisposable
{
    public sealed record Actor(string Name, NativeVault Vault, NativeVaultFileSystem Fs, DriveVaultStorage? Drive);

    private readonly byte[] _key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
    private readonly string _work = Path.Combine(TestIsolation.Root, "fable52-" + Guid.NewGuid().ToString("N"));
    private readonly string? _localFolder;
    private readonly string _run = Guid.NewGuid().ToString("N")[..10];
    private int _fresh;
    public readonly SimDrive? Drive;
    public readonly List<Actor> Actors = [];
    public static readonly DateTime Epoch = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <param name="onDrive">The simulated Google Drive, else a folder of this PC.</param>
    public SimWorld(bool onDrive)
    {
        Directory.CreateDirectory(_work);
        if (onDrive) Drive = new SimDrive();
        else _localFolder = Directory.CreateDirectory(Path.Combine(_work, "vault")).FullName;
        using var format = new CryptomatorFormat(_key.ToArray());
        var storage = NewStorage("setup");
        storage.CreateDirectory(format.DirectoryPath(""));
    }

    public IVaultStorage NewStorage(string device) => Drive is null
        ? new LocalVaultStorage(_localFolder!)
        : new DriveVaultStorage(Drive.Api(), SimDrive.RootId, $"googledrive:sim-{_run}-{device}") { PageTokenFile = Path.Combine(_work, $"changes-{device}.txt") };

    /// <summary>An explorer window (or a device) with a vault of its own; <paramref name="shared"/> is the storage of the process it runs in.</summary>
    public Actor AddActor(string name, IVaultStorage? shared = null)
    {
        var storage = shared ?? NewStorage(name);
        var vault = new NativeVault(storage, _key.ToArray());
        var actor = new Actor(name, vault, new NativeVaultFileSystem("sim", name, vault), storage as DriveVaultStorage);
        Actors.Add(actor);
        return actor;
    }

    /// <summary>What a PC that just started finds: every folder and every file's bytes, read through a new storage and vault.</summary>
    public async Task<(SortedSet<string> Dirs, SortedDictionary<string, byte[]> Files, List<string> Problems)> FreshViewAsync()
    {
        var dirs = new SortedSet<string>(StringComparer.Ordinal);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var problems = new List<string>();
        using var vault = new NativeVault(NewStorage("fresh" + Interlocked.Increment(ref _fresh)), _key.ToArray());
        var pending = new Queue<string>([""]);
        while (pending.TryDequeue(out var folder))
        {
            IReadOnlyList<NativeVault.Entry> entries;
            try { entries = await vault.ListAsync(folder); }
            catch (Exception error) { problems.Add($"listing {SimOp.Short(folder)}: {error.GetType().Name}: {error.Message}"); continue; }
            foreach (var group in entries.GroupBy(entry => entry.Path, StringComparer.Ordinal).Where(group => group.Count() > 1))
                problems.Add($"{SimOp.Short(group.Key)} is listed {group.Count()} times");
            foreach (var entry in entries)
            {
                if (entry.IsDirectory) { dirs.Add(entry.Path); pending.Enqueue(entry.Path); continue; }
                try
                {
                    var content = new MemoryStream();
                    await vault.ReadAsync(entry.Path, content);
                    files[entry.Path] = content.ToArray();
                    if (entry.Size != content.Length) problems.Add($"{SimOp.Short(entry.Path)} is listed with {entry.Size} B but holds {content.Length} B");
                }
                catch (Exception error) { problems.Add($"reading {SimOp.Short(entry.Path)}: {error.GetType().Name}: {error.Message}"); }
            }
        }
        return (dirs, files, problems);
    }

    public void Dispose()
    {
        foreach (var actor in Actors) actor.Vault.Dispose();
        try { Directory.Delete(_work, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Stateful, model-based runs ("Mysteries of Dropbox"): random sequences of what the explorer does (write, replace, make
/// folders, rename also by case alone, move, copy, delete, read whole and in ranges, list, search), each through one of
/// the actors, each compared with <see cref="SimModel"/>: an operation succeeds exactly when the model says it can, and
/// afterwards a PC that just started finds exactly the model's folders, files and bytes.
/// </summary>
internal static class SimRunner
{
    /// <param name="Devices">The actors are devices: what one did is not known to the other at once, so a refusal or a missing file there is no fault; only what a PC that just started finds counts.</param>
    /// <param name="FaultRate">The share of requests to the simulated Drive that fail (dropped before or after Google acted, 503, 429, a timeout).</param>
    /// <param name="Outages">Now and then the connection goes away in the middle of an operation and stays away until it ends.</param>
    public sealed record Options(int Steps = 60, bool Search = true, bool ActorViews = true, bool SameMinute = false, bool Poll = false,
        bool LongNames = true, bool CaseTwins = true, bool Deletes = true, bool DirMoves = true, bool Devices = false, double FaultRate = 0, bool Outages = false,
        bool TolerateCollisions = false, bool PollEachStep = false);

    private static readonly string Long1 = new string('L', 226) + ".txt";
    private static readonly string Long2 = new string('M', 240);

    private static string[] Names(Options options) =>
    [
        "a", "b", "doc.txt", "写真", "x y.bin",
        .. options.CaseTwins ? new[] { "A", "Doc.txt" } : [],
        .. options.LongNames ? new[] { Long1, Long2 } : []
    ];

    private static readonly int[] Sizes = [0, 1, 100, 32767, 32768, 32769, 65536, 70000];
    private static readonly string[] Queries = ["a", "doc", "L", "写", "x y", "DOC"];

    /// <summary>The steps of a run: made from a seed against a model of their own, so that most of them make sense.</summary>
    public static List<SimOp> Generate(int seed, int actors, Options options)
    {
        var random = new Random(seed);
        var model = new SimModel();
        var names = Names(options);
        var ops = new List<SimOp>();
        string Pick(IReadOnlyCollection<string> from) => from.ElementAt(random.Next(from.Count));
        string AnyDir() => random.Next(3) == 0 || model.Dirs.Count == 0 ? "" : Pick(model.Dirs);
        string NewPath()
        {
            var dir = AnyDir();
            if (dir.Count(c => c == '/') >= 2) dir = VaultStorage.Parent(dir);
            var path = VaultStorage.Combine(dir, Pick(names));
            // (sometimes one more folder that is not there yet)
            return random.Next(8) == 0 ? VaultStorage.Combine(path, Pick(names)) : path;
        }
        string Existing(bool files, bool dirs)
        {
            var pool = (files ? model.Files.Keys : Enumerable.Empty<string>()).Concat(dirs ? model.Dirs : []).ToList();
            return pool.Count == 0 || random.Next(12) == 0 ? NewPath() : Pick(pool);
        }
        for (var step = 0; step < options.Steps; step++)
        {
            var actor = random.Next(actors);
            var roll = random.Next(100);
            SimOp op;
            if (options.Poll && roll < 6) op = new SimOp(SimOpKind.Poll, actor, "");
            else if (roll < 32) op = new SimOp(SimOpKind.Write, actor, random.Next(3) == 0 ? Existing(true, false) : NewPath(), Size: Sizes[random.Next(Sizes.Length)], Seed: random.Next(), Minute: options.SameMinute ? 0 : step + 1);
            else if (roll < 40) op = new SimOp(SimOpKind.CreateFolder, actor, NewPath());
            else if (roll < 50 && options.Deletes) op = new SimOp(SimOpKind.Delete, actor, Existing(true, true));
            else if (roll < 68)
            {
                var from = Existing(true, options.DirMoves);
                // A rename where it is (also to the same name in another case), or a move elsewhere.
                var to = random.Next(3) switch
                {
                    0 => VaultStorage.Combine(VaultStorage.Parent(from), Pick(names)),
                    1 => VaultStorage.Combine(AnyDir(), VaultStorage.Name(from)),
                    _ => NewPath()
                };
                op = new SimOp(SimOpKind.Move, actor, from, to);
            }
            else if (roll < 76) op = new SimOp(SimOpKind.Copy, actor, Existing(true, true), NewPath());
            else if (roll < 84) op = new SimOp(SimOpKind.Read, actor, Existing(true, false));
            else if (roll < 89) op = new SimOp(SimOpKind.ReadRange, actor, Existing(true, false), Seed: random.Next());
            else if (roll < 95) op = new SimOp(SimOpKind.List, actor, AnyDir());
            else op = new SimOp(SimOpKind.Search, actor, Pick(Queries));
            ops.Add(op);
            Apply(model, op);
        }
        return ops;
    }

    private static string? Apply(SimModel model, SimOp op) => op.Kind switch
    {
        SimOpKind.Write => model.Write(op.Path, op.Bytes()),
        SimOpKind.CreateFolder => model.CreateFolder(op.Path),
        SimOpKind.Delete => model.Delete(op.Path),
        SimOpKind.Move => model.Move(op.Path, op.To),
        SimOpKind.Copy => model.Copy(op.Path, op.To),
        _ => null
    };

    /// <summary>The errors an operation may fail with (anything else is a crash, not a refusal).</summary>
    private static bool IsRefusal(Exception error) => error is IOException or ArgumentException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException;

    private static readonly SimFault[] Faults = [SimFault.DropBefore, SimFault.DropAfter, SimFault.DropAfter, SimFault.Busy503, SimFault.TooMany429, SimFault.Timeout];

    /// <summary>Runs the steps; throws <see cref="SimDivergence"/> at the first step after which vault and model differ.</summary>
    public static async Task RunAsync(Func<SimWorld> makeWorld, IReadOnlyList<SimOp> ops, Options options, Action<string>? trace = null)
    {
        using var world = makeWorld();
        var model = new SimModel();
        for (var step = 0; step < ops.Count; step++)
        {
            var op = ops[step];
            var actor = world.Actors[op.Actor % world.Actors.Count];
            string? problem = null;
            if (world.Drive is { } drive && (options.FaultRate > 0 || options.Outages))
            {
                var random = new Random(unchecked(op.Seed * 31 + op.Path.Length * 131 + step * 7919));
                var outageAt = options.Outages && random.Next(3) == 0 ? random.Next(1, 14) : int.MaxValue;
                var outageAfter = random.Next(2) == 0;
                var count = 0;
                drive.Fault = _ =>
                {
                    var number = Interlocked.Increment(ref count);
                    if (number == outageAt) return outageAfter ? SimFault.DropAfter : SimFault.DropBefore;
                    if (number > outageAt) return SimFault.DropBefore;
                    lock (random) return random.NextDouble() < options.FaultRate ? Faults[random.Next(Faults.Length)] : SimFault.None;
                };
                if (trace is not null)
                {
                    var decide = drive.Fault;
                    drive.Fault = request =>
                    {
                        var fault = decide(request);
                        trace($"       request {request.Number} {request.Kind} {request.Method} {request.TargetId}{(fault == SimFault.None ? "" : "  !! " + fault)}");
                        return fault;
                    };
                }
            }
            // (a device that reads Drive's change feed before it acts knows what the others did)
            if (options.PollEachStep && actor.Drive is { } own) await own.ChangedFoldersAsync(CancellationToken.None);
            try { (problem, model) = await StepAsync(world, actor, model, op, options); }
            catch (SimDivergence) { throw; }
            catch (Exception error) { problem = $"crashed with {error.GetType().Name}: {error.Message}"; }
            finally { if (world.Drive is { } simulated) simulated.Fault = null; }
            problem ??= await CompareAsync(world, model);
            if (problem is null && options.ActorViews) problem = await ActorViewsAsync(world, model);
            trace?.Invoke($"{step,3}: {op}{(problem is null ? "" : "   <== " + problem)}");
            if (problem is not null) throw new SimDivergence($"step {step}: {op}\n{problem}");
        }
    }

    private static async Task<(string? Problem, SimModel Model)> StepAsync(SimWorld world, SimWorld.Actor actor, SimModel model, SimOp op, Options options)
    {
        var fs = actor.Fs;
        var faulty = options.FaultRate > 0 || options.Outages;
        switch (op.Kind)
        {
            case SimOpKind.Poll:
                try { if (actor.Drive is { } drive) await drive.ChangedFoldersAsync(CancellationToken.None); }
                catch (Exception error) when (faulty && IsRefusal(error)) { }
                return (null, model);
            case SimOpKind.Read:
            case SimOpKind.ReadRange:
            {
                var expected = model.Files.GetValueOrDefault(op.Path);
                byte[] actual;
                try
                {
                    await using var stream = await fs.OpenReadAsync(op.Path);
                    if (op.Kind == SimOpKind.Read)
                    {
                        var all = new MemoryStream();
                        await stream.CopyToAsync(all);
                        actual = all.ToArray();
                    }
                    else
                    {
                        var random = new Random(op.Seed);
                        var offset = stream.Length == 0 ? 0 : random.Next((int)stream.Length);
                        var count = random.Next(1, 40000);
                        stream.Position = offset;
                        var buffer = new byte[count];
                        var total = 0;
                        int read;
                        while (total < count && (read = await stream.ReadAsync(buffer.AsMemory(total))) > 0) total += read;
                        actual = buffer[..total];
                        expected = expected?[Math.Min(offset, expected.Length)..Math.Min(expected.Length, offset + count)];
                    }
                }
                catch (Exception error) when (IsRefusal(error))
                {
                    return (expected is null || options.Devices || faulty ? null : $"{actor.Name} could not read a file that is there: {error.GetType().Name}: {error.Message}", model);
                }
                catch (System.Security.Cryptography.CryptographicException error)
                {
                    return ($"{actor.Name} read a file as damaged ({error.Message}); the model has {(expected is null ? "no such file" : expected.Length + " B")}", model);
                }
                if (expected is null) return (options.Devices ? null : $"{actor.Name} read {actual.Length} B of a file the model does not have", model);
                return (actual.AsSpan().SequenceEqual(expected) ? null : $"{actor.Name} read other bytes ({actual.Length} B, {SimOp.Tag(actual)}) than were written ({expected.Length} B, {SimOp.Tag(expected)})", model);
            }
            case SimOpKind.List:
            {
                if (!options.ActorViews) return (null, model);
                var expected = model.IsDir(op.Path) ? model.ChildNames(op.Path).Order(StringComparer.Ordinal).ToList() : null;
                List<string> actual;
                try { actual = (await fs.ListAsync(op.Path)).Select(item => item.Name).Order(StringComparer.Ordinal).ToList(); }
                catch (Exception error) when (IsRefusal(error)) { return (expected is null || faulty ? null : $"{actor.Name} could not list a folder that is there: {error.Message}", model); }
                if (expected is null) return (actual.Count == 0 ? null : $"{actor.Name} listed {actual.Count} items in a folder the model does not have", model);
                return (actual.SequenceEqual(expected) ? null : $"{actor.Name} lists [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]", model);
            }
            case SimOpKind.Search:
            {
                if (!options.Search) return (null, model);
                var expected = model.Files.Keys.Concat(model.Dirs).Where(path => VaultStorage.Name(path).Contains(op.Path, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToList();
                List<string> actual;
                try
                {
                    // (a first search answers from the copy kept on this PC and looks at the vault behind it: asked again once that is over)
                    await fs.SearchAsync("", op.Path);
                    await actor.Vault.SearchIndexIdleForTesting();
                    actual = (await fs.SearchAsync("", op.Path)).Select(item => item.Path).Order(StringComparer.Ordinal).ToList();
                }
                catch (Exception error) when (faulty && IsRefusal(error)) { return (null, model); }
                return (actual.SequenceEqual(expected) ? null
                    : $"{actor.Name}'s search finds [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]", model);
            }
        }
        // A change: it succeeds exactly when the model says it can.
        var after = Clone(model);
        var refusal = Apply(after, op);
        Exception? failure = null;
        try
        {
            switch (op.Kind)
            {
                case SimOpKind.Write: await fs.WriteAsync(op.Path, new BytesSource(VaultStorage.Name(op.Path), op.Bytes(), SimWorld.Epoch.AddMinutes(op.Minute))); break;
                case SimOpKind.CreateFolder: await fs.CreateFolderAsync(op.Path); break;
                case SimOpKind.Delete: await fs.DeleteAsync(op.Path); break;
                case SimOpKind.Move: await fs.MoveAsync(op.Path, op.To); break;
                case SimOpKind.Copy: await fs.CopyAsync(op.Path, op.To); break;
            }
        }
        catch (Exception error) when (IsRefusal(error)) { failure = error; }
        if (failure is null && refusal is not null)
            return (options.TolerateCollisions ? null : $"{actor.Name} was let do what must be refused ({refusal})", options.TolerateCollisions ? await AdoptAsync(world) : after);
        if (failure is not null && refusal is null)
        {
            // A device that does not know yet what another did may refuse; so may anything while the connection fails.
            // Either way the vault must be as before, or as if it had worked: never in between.
            if (!options.Devices && !faulty) return ($"{actor.Name} was refused what must work: {failure.GetType().Name}: {failure.Message}", after);
            if (world.Drive is { } drive) drive.Fault = null;
            if (await CompareAsync(world, model) is null) return (null, model);
            if (await CompareAsync(world, after) is null) return (null, after);
            // (a folder's deletion or copy cut short may leave part of it: said, but the run goes on from what is there)
            if (op.Kind is SimOpKind.Delete) return (null, await AdoptAsync(world));
            return ($"{actor.Name} failed ({failure.GetType().Name}: {failure.Message}) and left the vault neither as before nor as after: {await CompareAsync(world, model)}", model);
        }
        // (the model keeps what the operation did in any case: a refused move has made the destination's folders)
        return (null, after);
    }

    /// <summary>The model becomes what a PC that just started finds (the run goes on from there).</summary>
    private static async Task<SimModel> AdoptAsync(SimWorld world)
    {
        var (dirs, files, _) = await world.FreshViewAsync();
        var adopted = new SimModel();
        foreach (var dir in dirs) adopted.Dirs.Add(dir);
        foreach (var (path, bytes) in files) adopted.Files[path] = bytes;
        return adopted;
    }

    private static SimModel Clone(SimModel model)
    {
        var clone = new SimModel();
        foreach (var (path, bytes) in model.Files) clone.Files[path] = bytes;
        foreach (var dir in model.Dirs) clone.Dirs.Add(dir);
        return clone;
    }

    /// <summary>What a PC that just started finds, against the model.</summary>
    public static async Task<string?> CompareAsync(SimWorld world, SimModel model)
    {
        var (dirs, files, problems) = await world.FreshViewAsync();
        var differences = new List<string>(problems);
        foreach (var dir in model.Dirs.Except(dirs)) differences.Add($"the folder {SimOp.Short(dir)} is gone");
        foreach (var dir in dirs.Except(model.Dirs)) differences.Add($"a folder {SimOp.Short(dir)} that should not be there");
        foreach (var (path, bytes) in model.Files)
        {
            if (!files.TryGetValue(path, out var actual)) { differences.Add($"the file {SimOp.Short(path)} ({bytes.Length} B) is gone"); continue; }
            if (!actual.AsSpan().SequenceEqual(bytes)) differences.Add($"the file {SimOp.Short(path)} holds other bytes ({actual.Length} B, {SimOp.Tag(actual)}) than were written ({bytes.Length} B, {SimOp.Tag(bytes)})");
        }
        foreach (var path in files.Keys.Except(model.Files.Keys)) differences.Add($"a file {SimOp.Short(path)} that should not be there");
        return differences.Count == 0 ? null : "a PC that just started finds: " + string.Join("; ", differences.Take(8));
    }

    /// <summary>Every actor sees every folder as the model has it (its own memory of the vault is not behind).</summary>
    private static async Task<string?> ActorViewsAsync(SimWorld world, SimModel model)
    {
        foreach (var actor in world.Actors)
            foreach (var dir in model.Dirs.Prepend(""))
            {
                var expected = model.ChildNames(dir).Order(StringComparer.Ordinal).ToList();
                List<string> actual;
                try { actual = (await actor.Fs.ListAsync(dir)).Select(item => item.Name).Order(StringComparer.Ordinal).ToList(); }
                catch (Exception error) when (IsRefusal(error)) { return $"{actor.Name} cannot list {SimOp.Short(dir)}: {error.GetType().Name}: {error.Message}"; }
                if (!actual.SequenceEqual(expected))
                    return $"{actor.Name} lists {SimOp.Short(dir)} as [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]";
            }
        return null;
    }

    /// <summary>The fewest steps that still end apart (steps are taken away while the run still fails).</summary>
    public static async Task<(List<SimOp> Ops, string Problem)> ShrinkAsync(Func<SimWorld> makeWorld, List<SimOp> ops, Options options, string problem)
    {
        var current = ops;
        for (var changed = true; changed;)
        {
            changed = false;
            for (var index = current.Count - 1; index >= 0; index--)
            {
                var candidate = current.Where((_, at) => at != index).ToList();
                try { await RunAsync(makeWorld, candidate, options); }
                catch (SimDivergence divergence)
                {
                    current = candidate;
                    problem = divergence.Message;
                    changed = true;
                }
            }
        }
        return (current, problem);
    }
}
}
