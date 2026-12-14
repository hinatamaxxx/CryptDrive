using System.Security.Cryptography;
using CryptDrive.Crypto;
using CryptDrive.Upload;
using Xunit;

namespace CryptDrive.Tests;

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
