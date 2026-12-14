using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CryptDrive.Crypto;
using Xunit;

namespace CryptDrive.Tests;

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
