using System.Security.Cryptography;
using CryptDrive.Crypto;
using Xunit;

namespace CryptDrive.Tests;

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
