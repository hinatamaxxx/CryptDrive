using System.Security.Cryptography;
using CryptDrive.Crypto;
using Xunit;

namespace CryptDrive.Tests;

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
