// ============================================================================
// Consolidated from: CryptomatorFormatTests.cs (7 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using CryptDrive.Crypto;
using Xunit;

public sealed class CryptomatorFormatTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(64);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(32 * 1024)]
    [InlineData(32 * 1024 + 1)]
    [InlineData(100_000)]
    public async Task ContentRoundTripsAndHasCryptomatorSizes(int size)
    {
        using var format = new CryptomatorFormat(Key);
        var plain = RandomNumberGenerator.GetBytes(size);
        using var cipher = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(plain), cipher);
        Assert.Equal(CryptomatorFormat.CiphertextSize(size), cipher.Length);
        Assert.Equal(size, CryptomatorFormat.CleartextSize(cipher.Length));
        cipher.Position = 0;
        using var back = new MemoryStream();
        await format.DecryptAsync(cipher, back);
        Assert.Equal(plain, back.ToArray());
    }

    [Fact]
    public async Task RangesSpanChunks()
    {
        using var format = new CryptomatorFormat(Key);
        var plain = RandomNumberGenerator.GetBytes(80_000);
        using var cipher = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(plain), cipher);
        var bytes = cipher.ToArray();
        using var fileKey = format.OpenHeader(bytes.AsSpan(0, CryptomatorFormat.HeaderSize));
        Assert.Equal(plain.AsSpan(30_000, 40_000).ToArray(), Range(30_000, 40_000));
        // A range past the end gives what there is.
        Assert.Equal(plain.AsSpan(79_950, 50).ToArray(), Range(79_950, 100));

        byte[] Range(long offset, int count)
        {
            var (from, to, firstChunk) = CryptomatorFormat.CiphertextRange(offset, count, bytes.Length);
            var part = new byte[count];
            var read = CryptomatorFormat.DecryptChunks(fileKey, firstChunk, bytes.AsSpan((int)from, (int)(to - from)), (int)(offset - firstChunk * CryptomatorFormat.ChunkSize), part);
            return part[..read];
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(67)]
    [InlineData(68 + 1)]
    [InlineData(68 + 28)]
    [InlineData(68 + 32 * 1024 + 28 + 10)]
    public void ImpossibleSizesAreRefusedNotReadAsShorterFiles(long size)
    {
        Assert.Throws<CryptographicException>(() => CryptomatorFormat.CleartextSize(size));
        Assert.False(CryptomatorFormat.TryCleartextSize(size, out _));
        // Listed as Cryptomator lists it (0), so the rest of the folder still shows.
        Assert.Equal(0, CryptomatorFormat.ListedSize(size));
    }

    [Fact]
    public async Task TruncatedFilesAndHeadersAreRefused()
    {
        using var format = new CryptomatorFormat(Key);
        using var cipher = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(new byte[0]), cipher);
        var empty = cipher.ToArray();
        Assert.Equal(CryptomatorFormat.HeaderSize, empty.Length);
        // An empty file still has its header, which is authenticated.
        await format.DecryptAsync(new MemoryStream(empty), new MemoryStream());
        var forged = empty.ToArray();
        forged[^1] ^= 1;
        await Assert.ThrowsAnyAsync<CryptographicException>(() => format.DecryptAsync(new MemoryStream(forged), new MemoryStream()));
        await Assert.ThrowsAnyAsync<CryptographicException>(() => format.DecryptAsync(new MemoryStream(empty[..40]), new MemoryStream()));
        // A chunk cut down to its nonce and tag (or less) is refused, never read as the end of the file.
        Assert.Throws<CryptographicException>(() =>
        {
            using var fileKey = format.OpenHeader(empty);
            CryptomatorFormat.DecryptChunks(fileKey, 0, new byte[20], 0, new byte[100]);
        });
    }

    [Fact]
    public async Task TamperedContentIsRefused()
    {
        using var format = new CryptomatorFormat(Key);
        using var cipher = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(new byte[1000]), cipher);
        var bytes = cipher.ToArray();
        bytes[200] ^= 1;
        await Assert.ThrowsAnyAsync<CryptographicException>(() => format.DecryptAsync(new MemoryStream(bytes), new MemoryStream()));
    }

    [Fact]
    public void NamesRoundTripPerParentAndAreAuthenticated()
    {
        using var format = new CryptomatorFormat(Key);
        var encrypted = format.EncryptName("写真 2026.jpg", "parent-id");
        Assert.Equal("写真 2026.jpg", format.DecryptName(encrypted, "parent-id"));
        Assert.Throws<CryptographicException>(() => format.DecryptName(encrypted, "other-parent"));
        // Decomposed input is stored as NFC, as Cryptomator does.
        Assert.Equal("ガ", format.DecryptName(format.EncryptName("ガ", ""), ""));
    }

    [Fact]
    public void RootFolderMatchesTheVaultCreator()
    {
        var enc = Key[..32];
        var mac = Key[32..];
        using var format = new CryptomatorFormat(enc, mac);
        var root = CryptomatorVaultCreator.RootDirectory(enc, mac);
        Assert.Equal("d/" + root[..2] + "/" + root[2..], format.DirectoryPath(""));
        // '/' only, on every Windows: the paths are Google Drive's and the vault's, never this PC's.
        Assert.DoesNotContain('\\', format.DirectoryPath(Guid.NewGuid().ToString()));
    }
}
}

// ============================================================================
// Consolidated from: CryptomatorVaultCreatorTests.cs (6 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptDrive.Crypto;
using Xunit;

public sealed class CryptomatorVaultCreatorTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveVaultCreatorTests", Guid.NewGuid().ToString("N"));

    private static byte[] Hex(string hex) => Convert.FromHexString(hex.Replace(" ", ""));

    [Fact]
    public void ScryptMatchesRfc7914()
    {
        Assert.Equal(Hex("77d6576238657b203b19ca42c18a0497f16b4844e3074ae8dfdffa3fede21442fcd0069ded0948f8326a753a0fc81f17e8d3e0fb2e0d3628cf35e20c38d18906"),
            CryptomatorVaultCreator.Scrypt([], [], 16, 1, 1, 64));
        Assert.Equal(Hex("fdbabe1c9d3472007856e7190d01e9fe7c6ad7cbc8237830e77376634b3731622eaf30d92e22a3886ff109279d9830dac727afb94a83ee6d8360cbdfa2cc0640"),
            CryptomatorVaultCreator.Scrypt(Encoding.ASCII.GetBytes("password"), Encoding.ASCII.GetBytes("NaCl"), 1024, 8, 16, 64));
    }

    [Fact]
    public void AesKeyWrapMatchesRfc3394()
    {
        var kek = Hex("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F");
        var key = Hex("00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F");
        var wrapped = CryptomatorVaultCreator.AesKeyWrap(kek, key);
        Assert.Equal(Hex("28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21"), wrapped);
        Assert.Equal(key, CryptomatorVaultCreator.AesKeyUnwrap(kek, wrapped));
    }

    [Fact]
    public void CmacMatchesRfc4493()
    {
        var key = Hex("2b7e151628aed2a6abf7158809cf4f3c");
        Assert.Equal(Hex("bb1d6929e95937287fa37d129b756746"), CryptomatorVaultCreator.Cmac(key, []));
        Assert.Equal(Hex("070a16b46b4d4144f79bdd9dd04a287c"), CryptomatorVaultCreator.Cmac(key, Hex("6bc1bee22e409f96e93d7e117393172a")));
        Assert.Equal(Hex("dfa66747de9ae63030ca32611497c827"),
            CryptomatorVaultCreator.Cmac(key, Hex("6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e5130c81c46a35ce411")));
    }

    [Fact]
    public void SivMatchesRfc5297()
    {
        var keys = Hex("fffefdfcfbfaf9f8f7f6f5f4f3f2f1f0f0f1f2f3f4f5f6f7f8f9fafbfcfdfeff");
        var output = CryptomatorVaultCreator.SivEncrypt(keys[..16], keys[16..], Hex("112233445566778899aabbccddee"), Hex("101112131415161718191a1b1c1d1e1f2021222324252627"));
        Assert.Equal(Hex("85632d07c6e8f37f950acd320a2ecc9340c02b9690c4dc04daef7f6afe5c"), output);
    }

    [Fact]
    public void Base32IsRfc4648()
    {
        Assert.Equal("MZXW6YTBOI======", CryptomatorVaultCreator.Base32(Encoding.ASCII.GetBytes("foobar")));
        Assert.Equal(32, CryptomatorVaultCreator.Base32(new byte[20]).Length);
    }

    [Fact]
    public void CreatesAVaultThatUnlocksWithItsPassword()
    {
        var vault = CryptomatorVaultCreator.Create(Path.Combine(_root, "金庫"), "pässwörd");
        Assert.True(Directory.Exists(Path.Combine(vault.Folder, vault.RootDirectory)));
        var masterkey = File.ReadAllText(Path.Combine(vault.Folder, "masterkey.cryptomator"));
        using (var json = JsonDocument.Parse(masterkey))
        {
            Assert.Equal(999, json.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(32768, json.RootElement.GetProperty("scryptCostParam").GetInt32());
        }
        // The decomposed form of the same password unlocks too (normalized to NFC, as Cryptomator does).
        var (encKey, macKey) = CryptomatorVaultCreator.Unlock(masterkey, "pässwörd");
        Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.Unlock(masterkey, "wrong"));
        var root = CryptomatorVaultCreator.RootDirectory(encKey, macKey);
        Assert.Equal($"d/{root[..2]}/{root[2..]}", vault.RootDirectory);

        // vault.cryptomator is an HS256 JWT over encKey‖macKey with format 8.
        var parts = File.ReadAllText(Path.Combine(vault.Folder, "vault.cryptomator")).Split('.');
        static byte[] FromBase64Url(string text) => Convert.FromBase64String(text.Replace('-', '+').Replace('_', '/').PadRight((text.Length + 3) / 4 * 4, '='));
        Assert.Equal(FromBase64Url(parts[2]), HMACSHA256.HashData((byte[])[.. encKey, .. macKey], Encoding.ASCII.GetBytes(parts[0] + "." + parts[1])));
        using var payload = JsonDocument.Parse(FromBase64Url(parts[1]));
        Assert.Equal(8, payload.RootElement.GetProperty("format").GetInt32());
        Assert.Equal("SIV_GCM", payload.RootElement.GetProperty("cipherCombo").GetString());
        Assert.Throws<IOException>(() => CryptomatorVaultCreator.Create(vault.Folder, "x"));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: VaultKeysTests.cs (11 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Upload;
using Xunit;

/// <summary>How a vault's key is kept and recovered: the vault's password (Cryptomator's), the recovery key, and this PC.</summary>
[Collection(LanguageCollection.Name)]
public sealed class VaultKeysTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveVaultKeysTests", Guid.NewGuid().ToString("N"));

    private (string Folder, byte[] Key) NewVault()
    {
        var vault = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "old-password");
        return (vault.Folder, VaultKeys.UnlockWithPassword(vault.Folder, "old-password"));
    }

    private static VaultProfile Profile(string folder) => new() { Id = "test-" + Guid.NewGuid().ToString("N")[..8], Name = "vault", EncryptedFolder = folder };

    [Fact]
    public void KeysRememberedOnThisPcStayWithThisWindowsUser()
    {
        var vaultId = "test-" + Guid.NewGuid().ToString("N")[..8];
        var key = RandomNumberGenerator.GetBytes(64);
        try
        {
            Assert.Null(VaultKeys.Remembered(vaultId));
            VaultKeys.Remember(vaultId, key);
            Assert.Equal(key, VaultKeys.Remembered(vaultId));
        }
        finally { VaultKeys.Forget(vaultId); }
        Assert.Null(VaultKeys.Remembered(vaultId));
    }

    /// <summary>
    /// The recovery key's format against values computed apart from CryptDrive (Python's base64.b32encode and hashlib):
    /// the raw key, the first two bytes of its SHA-256, RFC 4648 Base32 without padding, in groups of four.
    /// </summary>
    [Theory]
    [InlineData("counting", "AAAQ-EAYE-AUDA-OCAJ-BIFQ-YDIO-B4IB-CEQT-CQKR-MFYY-DENB-WHA5-DYPS-AIJC-EMSC-KJRH-FAUS-UKZM-FUXC-6MBR-GIZT-INJW-G44D-SOR3-HQ6T-4P75-5I")]
    [InlineData("zeros", "AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAAA-AAHV-UU")]
    public void TheRecoveryKeyIsTheKeyAndItsCheckInBase32(string which, string expected)
    {
        var key = which == "zeros" ? new byte[64] : Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
        Assert.Equal(expected, RecoveryKey.Encode(key));
        Assert.Equal(RecoveryKey.Characters, expected.Replace("-", "").Length);
        Assert.Equal(key, RecoveryKey.Decode(expected));
        // As typed: lower case, spaces instead of hyphens, line breaks, full-width characters, 0 / 1 / 8 for O / I / B.
        Assert.Equal(key, RecoveryKey.Decode(expected.ToLowerInvariant().Replace("-", " ")));
        Assert.Equal(key, RecoveryKey.Decode(expected.Replace("-", "\r\n")));
        Assert.Equal(key, RecoveryKey.Decode(new string(expected.Select(c => c is >= 'A' and <= 'Z' ? (char)(c - 'A' + 0xFF21) : c).ToArray())));
        Assert.Equal(key, RecoveryKey.Decode(expected.Replace('O', '0').Replace('I', '1').Replace('B', '8')));
    }

    [Fact]
    public void AMistypedRecoveryKeyIsRefused()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        var recovery = RecoveryKey.Encode(key);
        Assert.Matches("^([A-Z2-7]{4}-){26}[A-Z2-7]{2}$", recovery);
        Assert.Equal(key, RecoveryKey.Decode(recovery));
        // One character changed: the check catches it (or the leftover bits do).
        for (var position = 0; position < recovery.Length; position += 7)
        {
            if (recovery[position] == '-') continue;
            var changed = recovery[..position] + (recovery[position] == 'A' ? 'B' : 'A') + recovery[(position + 1)..];
            Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Decode(changed));
        }
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Decode(recovery[..^3]));
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Decode(recovery + "A"));
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Decode(recovery[..^1] + "9"));
        Assert.ThrowsAny<CryptographicException>(() => RecoveryKey.Decode(""));
    }

    [Fact]
    public void TheRecoveryKeyOpensTheVaultSetsANewPasswordAndStaysTheSame()
    {
        var (folder, key) = NewVault();
        var profile = Profile(folder);
        try
        {
            // Shown with the password; nothing is written to the vault for it.
            var before = Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToArray();
            Assert.ThrowsAny<CryptographicException>(() => NativeUnlock.RecoveryKey(profile, "wrong password"));
            var recovery = NativeUnlock.RecoveryKey(profile, "old-password");
            Assert.Equal(RecoveryKey.Encode(key), recovery);
            Assert.Equal(before, Directory.GetFiles(folder).Select(Path.GetFileName).Order().ToArray());

            // Another vault's recovery key (well formed) is not this vault's.
            Assert.ThrowsAny<CryptographicException>(() => NativeUnlock.UnlockWithRecoveryKey(profile, RecoveryKey.Encode(RandomNumberGenerator.GetBytes(64)), remember: false));
            Assert.ThrowsAny<CryptographicException>(() => NativeUnlock.CheckRecoveryKey(profile, RecoveryKey.Encode(RandomNumberGenerator.GetBytes(64))));
            NativeUnlock.CheckRecoveryKey(profile, recovery);
            Assert.False(NativeUnlock.IsUnlocked(profile));

            // A forgotten password: set anew with the recovery key (the vault is not unlocked by it).
            NativeUnlock.ResetPasswordWithRecoveryKey(profile, recovery.ToLowerInvariant(), "forgotten no more");
            Assert.False(NativeUnlock.IsUnlocked(profile));
            Assert.Equal(key, VaultKeys.UnlockWithPassword(folder, "forgotten no more"));
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(folder, "old-password"));
            // The recovery key did not change with the password.
            Assert.Equal(recovery, NativeUnlock.RecoveryKey(profile, "forgotten no more"));

            // Unlocking with it, then setting a new password, as the unlock dialog does.
            NativeUnlock.UnlockWithRecoveryKey(profile, recovery, remember: false);
            Assert.Equal(key, NativeUnlock.Key(profile));
            NativeUnlock.SetNewPassword(profile, "third");
            Assert.Equal(key, VaultKeys.UnlockWithPassword(folder, "third"));
            Assert.Throws<ArgumentException>(() => NativeUnlock.SetNewPassword(profile, ""));
        }
        finally { NativeUnlock.Forget(profile); }
    }

    [Fact]
    public void ChangingThePasswordKeepsTheOldKeyFileAsCryptomatorDoesAndDeletesNoBackup()
    {
        var (folder, key) = NewVault();
        // A backup Cryptomator made earlier: its users keep it to repair a damaged masterkey.cryptomator.
        var cryptomatorBackup = Path.Combine(folder, "masterkey.cryptomator.1A2B3C4D.bkup");
        File.Copy(Path.Combine(folder, "masterkey.cryptomator"), cryptomatorBackup);
        var old = File.ReadAllBytes(Path.Combine(folder, "masterkey.cryptomator"));
        var profile = Profile(folder);
        try
        {
            Assert.ThrowsAny<CryptographicException>(() => NativeUnlock.ChangePassword(profile, "wrong", "new-password"));
            Assert.Single(Directory.GetFiles(folder, "masterkey.cryptomator*.bkup"));
            NativeUnlock.ChangePassword(profile, "old-password", "new-password");
            Assert.Equal(key, VaultKeys.UnlockWithPassword(folder, "new-password"));
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(folder, "old-password"));
            // As Cryptomator: the file before the change, named by the first four bytes of its SHA-256 (upper-case hex).
            var expected = $"masterkey.cryptomator.{Convert.ToHexString(SHA256.HashData(old))[..8]}.bkup";
            Assert.Equal(expected, VaultKeys.BackupName(old));
            Assert.Matches("^masterkey\\.cryptomator\\.[0-9A-F]{8}\\.bkup$", expected);
            Assert.Equal(old, File.ReadAllBytes(Path.Combine(folder, expected)));
            // The backup that was there stays.
            Assert.True(File.Exists(cryptomatorBackup));
            Assert.Equal(2, Directory.GetFiles(folder, "masterkey.cryptomator*.bkup").Length);
        }
        finally { NativeUnlock.Forget(profile); }
    }

    [Fact]
    public void AutomaticUnlockingIsTurnedOnOnlyWithThePasswordEvenWhenUnlocked()
    {
        var (folder, key) = NewVault();
        var profile = Profile(folder);
        try
        {
            NativeUnlock.Unlock(profile, key, remember: false);
            Assert.False(NativeUnlock.IsAutoUnlockEnabled(profile));
            // Unlocked already, a wrong password still turns nothing on.
            Assert.ThrowsAny<CryptographicException>(() => NativeUnlock.EnableAutoUnlock(profile, "wrong"));
            Assert.False(NativeUnlock.IsAutoUnlockEnabled(profile));
            NativeUnlock.EnableAutoUnlock(profile, "old-password");
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.Equal(key, VaultKeys.Remembered(profile.Id));
            // Turned off: the key kept on this PC is deleted; the vault stays unlocked until it is locked.
            NativeUnlock.SetAutoUnlock(profile, false);
            Assert.False(NativeUnlock.IsAutoUnlockEnabled(profile));
            Assert.Null(VaultKeys.Remembered(profile.Id));
            Assert.True(NativeUnlock.IsUnlocked(profile));
        }
        finally { NativeUnlock.Forget(profile); }
        // Locked, turning it on with the password unlocks it too.
        var other = Profile(folder);
        try
        {
            NativeUnlock.EnableAutoUnlock(other, "old-password");
            Assert.True(NativeUnlock.IsUnlocked(other));
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(other));
        }
        finally { NativeUnlock.Forget(other); }
    }

    [Fact]
    public async Task AWrongPasswordIsSaidInTheDialogAndARightOneClosesIt()
    {
        // What the dialog's button runs while it waits: null closes the dialog; otherwise the words said in red.
        Assert.Null(await VaultUnlocking.Attempt(() => { }, "wrong"));
        Assert.Equal("wrong", await VaultUnlocking.Attempt(() => throw new CryptographicException(), "wrong"));
        Assert.Equal("offline", await VaultUnlocking.Attempt(() => throw new IOException("offline"), "wrong"));
        var (folder, _) = NewVault();
        var profile = Profile(folder);
        try
        {
            Assert.Equal("パスワードが違います。", await VaultUnlocking.Attempt(() => NativeUnlock.UnlockWithPassword(profile, "nope", remember: false), "パスワードが違います。"));
            Assert.False(NativeUnlock.IsUnlocked(profile));
            Assert.Null(await VaultUnlocking.Attempt(() => NativeUnlock.UnlockWithPassword(profile, "old-password", remember: false), "パスワードが違います。"));
            // Unlocked by the time the dialog closes: the window behind shows it at once.
            Assert.True(NativeUnlock.IsUnlocked(profile));
        }
        finally { NativeUnlock.Forget(profile); }
    }

    // ---------------------------------------------------------------- the vault's files kept on this PC

    /// <summary>
    /// A vault folder reached "over the network" (as Google Drive): the reads are counted, and it can be taken offline.
    /// Its files are those of a folder of the test's.
    /// </summary>
    private sealed class RemoteFolder : CryptDrive.Vault.IVaultStorage
    {
        private readonly CryptDrive.Vault.LocalVaultStorage _local;
        public RemoteFolder(string folder)
        {
            _local = new(folder);
            Location = "testremote:" + Guid.NewGuid().ToString("N");
            CryptDrive.Vault.VaultStorage.Register(this);
        }
        public string Location { get; }
        public bool IsRemote => true;
        public volatile bool Offline;
        public int Reads;
        private void Online() { if (Offline) throw new IOException("offline"); }
        public CryptDrive.Vault.StorageEntry? Find(string path) { Online(); return _local.Find(path); }
        public IReadOnlyList<CryptDrive.Vault.StorageEntry> List(string directory) { Online(); return _local.List(directory); }
        public byte[] ReadAllBytes(string path)
        {
            Online();
            Interlocked.Increment(ref Reads);
            return _local.ReadAllBytes(path);
        }
        public Task<CryptDrive.Vault.IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            _local.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) { Online(); _local.WriteAllBytes(path, content); }
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            _local.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => _local.CreateDirectory(path);
        public void Delete(string path) => _local.Delete(path);
        public void Move(string oldPath, string newPath) => _local.Move(oldPath, newPath);
        public void Dispose() { }
    }

    /// <summary>
    /// A cloud vault's masterkey.cryptomator and vault.cryptomator are kept on this PC (DPAPI-protected, in the tests'
    /// own folder, never this PC's %LOCALAPPDATA%), so its password is checked with no request at all: offline, the right
    /// password opens it and a wrong one is said to be wrong. Taking the vault off the list deletes them.
    /// </summary>
    [Fact]
    public void ACloudVaultsPasswordIsCheckedOnThisPcWithNoRequest()
    {
        var (folder, key) = NewVault();
        var remote = new RemoteFolder(folder);
        var profile = Profile(remote.Location);
        try
        {
            Assert.StartsWith(VaultKeys.RememberedFolder!, VaultKeys.MetaFolder, StringComparison.OrdinalIgnoreCase);
            VaultKeys.WarmUpCache(remote.Location);
            foreach (var name in new[] { "masterkey.cryptomator", "vault.cryptomator" })
            {
                var kept = VaultKeys.MetaPath(remote.Location, name);
                Assert.True(File.Exists(kept), name);
                Assert.StartsWith(VaultKeys.MetaFolder, kept, StringComparison.OrdinalIgnoreCase);
                // (protected: the file on disk is not the vault's file, and its name says nothing of the vault)
                Assert.NotEqual(File.ReadAllBytes(Path.Combine(folder, name)), File.ReadAllBytes(kept));
                Assert.DoesNotContain(remote.Location, Path.GetFileName(kept));
                Assert.Equal(File.ReadAllBytes(Path.Combine(folder, name)), VaultKeys.CachedFile(remote.Location, name));
            }

            remote.Offline = true;
            var reads = remote.Reads;
            Assert.Equal(key, VaultKeys.UnlockWithPassword(remote.Location, "old-password"));
            Assert.Equal(reads, remote.Reads);
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(remote.Location, "wrong password"));
            // (the vault's format and its key are checked from the kept vault.cryptomator too)
            Assert.True(NativeUnlock.IsNative(profile));
            Assert.True(NativeUnlock.Matches(profile, key));

            NativeUnlock.Forget(profile);
            Assert.False(File.Exists(VaultKeys.MetaPath(remote.Location, "masterkey.cryptomator")));
            Assert.False(File.Exists(VaultKeys.MetaPath(remote.Location, "vault.cryptomator")));
            Assert.Null(VaultKeys.CachedFile(remote.Location, "masterkey.cryptomator"));
        }
        finally { NativeUnlock.Forget(profile); }
    }

    /// <summary>
    /// The password changed on another PC: the kept masterkey.cryptomator does not open with the new one, so the vault's
    /// own file is read, kept, and opened; from then on the new password opens it with no request, and the old one no
    /// longer does.
    /// </summary>
    [Fact]
    public void APasswordChangedOnAnotherPcIsTakenFromTheVault()
    {
        var (folder, key) = NewVault();
        var remote = new RemoteFolder(folder);
        var profile = Profile(remote.Location);
        try
        {
            // (the first unlock reads the vault's file and keeps it)
            Assert.Equal(key, VaultKeys.UnlockWithPassword(remote.Location, "old-password"));
            var kept = VaultKeys.CachedFile(remote.Location, "masterkey.cryptomator");
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "masterkey.cryptomator")), kept);

            // Another PC changes the password (in the vault's own folder, not through this PC's copy).
            VaultKeys.ChangePassword(folder, key, "new-password");
            Assert.Equal(kept, VaultKeys.CachedFile(remote.Location, "masterkey.cryptomator"));

            var reads = remote.Reads;
            Assert.Equal(key, VaultKeys.UnlockWithPassword(remote.Location, "new-password"));
            Assert.True(remote.Reads > reads);
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "masterkey.cryptomator")), VaultKeys.CachedFile(remote.Location, "masterkey.cryptomator"));

            remote.Offline = true;
            Assert.Equal(key, VaultKeys.UnlockWithPassword(remote.Location, "new-password"));
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(remote.Location, "old-password"));
        }
        finally { NativeUnlock.Forget(profile); }
    }

    /// <summary>
    /// The password changed on this PC: the kept masterkey.cryptomator is the new one at once, so the old password no
    /// longer opens the vault here, even offline.
    /// </summary>
    [Fact]
    public void ChangingThePasswordHereUpdatesTheKeptFile()
    {
        var (folder, key) = NewVault();
        var remote = new RemoteFolder(folder);
        var profile = Profile(remote.Location);
        try
        {
            VaultKeys.WarmUpCache(remote.Location);
            VaultKeys.ChangePassword(remote.Location, key, "new-password");
            Assert.Equal(File.ReadAllBytes(Path.Combine(folder, "masterkey.cryptomator")), VaultKeys.CachedFile(remote.Location, "masterkey.cryptomator"));
            remote.Offline = true;
            Assert.Equal(key, VaultKeys.UnlockWithPassword(remote.Location, "new-password"));
            Assert.ThrowsAny<CryptographicException>(() => VaultKeys.UnlockWithPassword(remote.Location, "old-password"));
        }
        finally { NativeUnlock.Forget(profile); }
    }

    /// <summary>A vault folder on this PC is read as it is: nothing of it is kept elsewhere.</summary>
    [Fact]
    public void AVaultOnThisPcIsNotKeptTwice()
    {
        var (folder, key) = NewVault();
        Assert.Equal(key, VaultKeys.UnlockWithPassword(folder, "old-password"));
        VaultKeys.WarmUpCache(folder);
        Assert.False(File.Exists(VaultKeys.MetaPath(folder, "masterkey.cryptomator")));
        Assert.False(File.Exists(VaultKeys.MetaPath(folder, "vault.cryptomator")));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: DisposedKeyTests.cs (9 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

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
}

// ============================================================================
// Consolidated from: WindowsCredentialsTests.cs (3 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using CryptDrive.Crypto;
using Xunit;

/// <summary>
/// Windows' Credential Manager, where the keys of automatic unlocking are kept: written, read, listed and deleted under
/// a name of the test's own ("CryptDrive-UnitTest-…", never a "CryptDrive:Vault:…" of the user's), deleted again
/// whatever happens.
/// </summary>
public sealed class WindowsCredentialsTests
{
    [Fact]
    public void ACredentialIsWrittenReadListedAndDeleted()
    {
        var target = "CryptDrive-UnitTest-" + Guid.NewGuid().ToString("N");
        var secret = RandomNumberGenerator.GetBytes(200);
        try
        {
            Assert.False(WindowsCredentials.Exists(target));
            Assert.Null(WindowsCredentials.Read(target));
            WindowsCredentials.Write(target, secret, "CryptDrive unit test", "CryptDrive unit test (deleted at once)");
            Assert.True(WindowsCredentials.Exists(target));
            Assert.Equal(secret, WindowsCredentials.Read(target));
            Assert.Contains(target, WindowsCredentials.Targets("CryptDrive-UnitTest-*"));
            // Written again: replaced.
            var other = RandomNumberGenerator.GetBytes(64);
            WindowsCredentials.Write(target, other, "CryptDrive unit test");
            Assert.Equal(other, WindowsCredentials.Read(target));
            Assert.True(WindowsCredentials.Delete(target));
            Assert.False(WindowsCredentials.Exists(target));
            Assert.False(WindowsCredentials.Delete(target));
            Assert.DoesNotContain(target, WindowsCredentials.Targets("CryptDrive-UnitTest-*"));
        }
        finally { WindowsCredentials.Delete(target); }
    }

    [Fact]
    public void TheTestsKeepTheirKeysInFilesAndNeverInTheCredentialManager()
    {
        // (every test runs with the tests' own folder: see TestIsolation)
        Assert.NotNull(VaultKeys.AllTestsRememberedFolder);
        Assert.StartsWith(Path.GetTempPath(), VaultKeys.RememberedFolder, StringComparison.OrdinalIgnoreCase);
        var vaultId = "test-" + Guid.NewGuid().ToString("N")[..8];
        var key = RandomNumberGenerator.GetBytes(64);
        try
        {
            VaultKeys.Remember(vaultId, key, "vault");
            Assert.True(File.Exists(Path.Combine(VaultKeys.RememberedFolder!, vaultId + ".key")));
            Assert.False(WindowsCredentials.Exists(VaultKeys.CredentialPrefix + vaultId));
            Assert.Equal(key, VaultKeys.Remembered(vaultId));
        }
        finally { VaultKeys.Forget(vaultId); }
        Assert.False(VaultKeys.IsRemembered(vaultId));
    }

    [Fact]
    public void TheCredentialManagerOpensOnWindowsCredentials() =>
        // (checked by hand on Windows 11: without /page it opens on "Web 資格情報")
        Assert.Equal("/name Microsoft.CredentialManager /page ?SelectedVault=CredmanVault", WindowsCredentials.WindowsCredentialsPage);
}
}

// ============================================================================
// Consolidated from: CredentialNamesTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using Xunit;

/// <summary>
/// The keys of automatic unlocking in Windows' Credential Manager are named after their vault ("CryptDrive: 仕事"), so
/// its user sees which is which, and are told apart by opening them (DPAPI with the vault's id), never by their name:
/// a vault renamed, two of the same name, and an earlier version's "CryptDrive:Vault:&lt;id&gt;" all keep the right key.
/// A Credential Manager of the test's own stands in for this PC's (nothing of the user's is read or written).
/// </summary>
public sealed class CredentialNamesTests : IDisposable
{
    private sealed class Store : VaultKeys.ICredentialStore
    {
        public readonly Dictionary<string, (byte[] Secret, string User)> Entries = new(StringComparer.OrdinalIgnoreCase);
        public IReadOnlyList<(string Target, byte[] Secret)> List() =>
            Entries.Where(entry => VaultKeys.IsVaultCredential(entry.Key)).Select(entry => (entry.Key, entry.Value.Secret)).ToList();
        public void Write(string target, byte[] secret, string userName, string comment)
        {
            // (Windows keeps the name as first written when only its case differs)
            var existing = Entries.Keys.FirstOrDefault(key => key.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) Entries.Remove(existing);
            Entries[target] = (secret.ToArray(), userName);
        }
        public bool Delete(string target) => Entries.Remove(target);
    }

    private readonly Store _store = new();

    private static byte[] Key() => RandomNumberGenerator.GetBytes(64);

    [Fact]
    public void A_key_is_named_after_its_vault_and_follows_a_new_name()
    {
        VaultKeys.CredentialStoreForTesting.Value = _store;
        var key = Key();
        VaultKeys.Remember("a1b2c3d4e5f6", key, "仕事");
        Assert.Equal(["CryptDrive: 仕事"], _store.Entries.Keys);
        Assert.Equal("仕事", _store.Entries["CryptDrive: 仕事"].User);
        Assert.True(VaultKeys.IsRemembered("a1b2c3d4e5f6"));
        Assert.Equal(key, VaultKeys.Remembered("a1b2c3d4e5f6"));

        VaultKeys.Rename("a1b2c3d4e5f6", "仕事用");
        Assert.Equal(["CryptDrive: 仕事用"], _store.Entries.Keys);
        Assert.Equal(key, VaultKeys.Remembered("a1b2c3d4e5f6"));
        // Remembered again (unlocked with automatic unlocking on): still one, under its name.
        VaultKeys.Remember("a1b2c3d4e5f6", key, "仕事用");
        Assert.Equal(["CryptDrive: 仕事用"], _store.Entries.Keys);

        VaultKeys.Forget("a1b2c3d4e5f6");
        Assert.Empty(_store.Entries);
        Assert.False(VaultKeys.IsRemembered("a1b2c3d4e5f6"));
        Assert.Null(VaultKeys.Remembered("a1b2c3d4e5f6"));
    }

    [Fact]
    public void Two_vaults_of_the_same_name_keep_their_own_keys()
    {
        VaultKeys.CredentialStoreForTesting.Value = _store;
        var first = Key();
        var second = Key();
        VaultKeys.Remember("111111aaaaaa", first, "CryptDrive");
        VaultKeys.Remember("222222bbbbbb", second, "CryptDrive");
        Assert.Equal(new[] { "CryptDrive: CryptDrive", "CryptDrive: CryptDrive (222222)" }.Order(), _store.Entries.Keys.Order());
        Assert.Equal(first, VaultKeys.Remembered("111111aaaaaa"));
        Assert.Equal(second, VaultKeys.Remembered("222222bbbbbb"));
        // Renamed to the other's name: the other keeps its key, this one gets its id after the name.
        VaultKeys.Remember("333333cccccc", Key(), "写真");
        VaultKeys.Rename("333333cccccc", "CRYPTDRIVE");
        Assert.Contains("CryptDrive: CRYPTDRIVE (333333)", _store.Entries.Keys);
        Assert.Equal(first, VaultKeys.Remembered("111111aaaaaa"));
        VaultKeys.Forget("111111aaaaaa");
        Assert.Equal(second, VaultKeys.Remembered("222222bbbbbb"));
        Assert.Null(VaultKeys.Remembered("111111aaaaaa"));
    }

    [Fact]
    public void An_earlier_versions_key_is_found_and_renamed()
    {
        VaultKeys.CredentialStoreForTesting.Value = _store;
        var key = Key();
        var legacy = VaultKeys.LegacyCredentialPrefix + "cd2ed37eee79";
        _store.Write(legacy, DataProtection.Protect(key, Encoding.UTF8.GetBytes("cd2ed37eee79")), "CryptDrive", "");
        Assert.True(VaultKeys.IsRemembered("cd2ed37eee79"));
        Assert.Equal(key, VaultKeys.Remembered("cd2ed37eee79"));
        VaultKeys.Rename("cd2ed37eee79", "CryptDrive");
        Assert.Equal(["CryptDrive: CryptDrive"], _store.Entries.Keys);
        Assert.Equal(key, VaultKeys.Remembered("cd2ed37eee79"));

        // Remembering it does the same.
        _store.Entries.Clear();
        _store.Write(legacy, DataProtection.Protect(key, Encoding.UTF8.GetBytes("cd2ed37eee79")), "CryptDrive", "");
        VaultKeys.Remember("cd2ed37eee79", key, "仕事");
        Assert.Equal(["CryptDrive: 仕事"], _store.Entries.Keys);
    }

    [Fact]
    public void Forgetting_everything_leaves_other_credentials_alone()
    {
        VaultKeys.CredentialStoreForTesting.Value = _store;
        _store.Entries["CryptDriveBackup"] = ([1, 2, 3], "someone");
        _store.Entries["git:https://github.com"] = ([4], "someone");
        VaultKeys.Remember("a1b2c3d4e5f6", Key(), "仕事");
        _store.Write(VaultKeys.LegacyCredentialPrefix + "0123456789ab", [9], "CryptDrive", "");
        VaultKeys.ForgetAll();
        Assert.Equal(new[] { "CryptDriveBackup", "git:https://github.com" }.Order(), _store.Entries.Keys.Order());
        Assert.False(VaultKeys.IsVaultCredential("CryptDriveBackup"));
        Assert.False(VaultKeys.IsVaultCredential("CryptDrive:Other"));
    }

    public void Dispose() => VaultKeys.CredentialStoreForTesting.Value = null;
}
}
