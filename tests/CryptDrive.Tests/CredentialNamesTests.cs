using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using Xunit;

namespace CryptDrive.Tests;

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
