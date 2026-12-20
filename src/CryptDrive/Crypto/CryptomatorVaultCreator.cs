using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CryptDrive.Crypto;

/// <summary>
/// Creates an empty vault in Cryptomator's format 8 (SIV_GCM), the format Cryptomator 1.6 and later create,
/// so the vault opens in Cryptomator, Cyberduck and CryptDrive alike. Written after Cryptomator's cryptolib:
/// masterkey.cryptomator holds the two 256-bit keys wrapped (RFC 3394) with a key derived from the password by
/// scrypt (N = 32768, r = 8, p = 1); vault.cryptomator is a JWT signed with HMAC-SHA256 over both keys; the root
/// folder is d/XX/YYYY…, the Base32 SHA-1 of the AES-SIV encrypted empty directory id.
/// </summary>
public static class CryptomatorVaultCreator
{
    public const int ScryptCost = 1 << 15;
    public const int ScryptBlockSize = 8;
    /// <summary>The largest scrypt parameters a masterkey file is opened with (N·r up to 2^20·8: 1 GiB of memory).</summary>
    private const int MaxScryptCost = 1 << 20, MaxScryptBlockSize = 32;
    private const int MasterkeyVersion = 999;

    public sealed record CreatedVault(string Folder, string RootDirectory);

    /// <summary>
    /// Creates the vault in a new, empty <paramref name="folder"/> (a location, see <see cref="Vault.VaultStorage"/>). The
    /// password is normalized to NFC like Cryptomator does.
    /// </summary>
    public static CreatedVault Create(string folder, string password)
    {
        using var storage = Vault.VaultStorage.Open(folder);
        return Create(storage, password);
    }

    /// <summary>
    /// Creates the vault in the new, empty folder of <paramref name="storage"/>, opened by the caller with the account it
    /// was made in (post-audit P0-1b: never a location looked up again with whatever account is signed in now).
    /// </summary>
    internal static CreatedVault Create(Vault.IVaultStorage storage, string password)
    {
        var folder = storage.Location;
        if (storage.List("").Count > 0)
            throw new IOException(Loc.T("保管庫は空のフォルダーに作成してください。"));
        var encKey = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(32);
        try
        {
            var masterkey = MasterkeyFile(password, encKey, macKey, RandomNumberGenerator.GetBytes(8));
            var config = VaultConfig(encKey, macKey, Guid.NewGuid().ToString());
            var root = RootDirectory(encKey, macKey);
            storage.CreateDirectory($"d/{root[..2]}/{root[2..]}");
            storage.WriteAllBytes("masterkey.cryptomator", new UTF8Encoding(false).GetBytes(masterkey));
            storage.WriteAllBytes("vault.cryptomator", new UTF8Encoding(false).GetBytes(config));
            return new CreatedVault(folder, $"d/{root[..2]}/{root[2..]}");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(encKey);
            CryptographicOperations.ZeroMemory(macKey);
        }
    }

    /// <summary>The masterkey file: both keys wrapped with the scrypt key of the password, plus the version MAC.</summary>
    public static string MasterkeyFile(string password, byte[] encKey, byte[] macKey, byte[] salt, int cost = ScryptCost)
    {
        var passwordBytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
        byte[] kek;
        try { kek = Scrypt(passwordBytes, salt, cost, ScryptBlockSize, 1, 32); }
        finally { CryptographicOperations.ZeroMemory(passwordBytes); }
        try
        {
            var version = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(version, MasterkeyVersion);
            return JsonSerializer.Serialize(new Dictionary<string, object>
            {
                ["version"] = MasterkeyVersion,
                ["scryptSalt"] = Convert.ToBase64String(salt),
                ["scryptCostParam"] = cost,
                ["scryptBlockSize"] = ScryptBlockSize,
                ["primaryMasterKey"] = Convert.ToBase64String(AesKeyWrap(kek, encKey)),
                ["hmacMasterKey"] = Convert.ToBase64String(AesKeyWrap(kek, macKey)),
                ["versionMac"] = Convert.ToBase64String(HMACSHA256.HashData(macKey, version))
            }, new JsonSerializerOptions { WriteIndented = true });
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>Checks a password against a masterkey file and returns (encKey, macKey); throws on a wrong password.</summary>
    public static (byte[] EncKey, byte[] MacKey) Unlock(string masterkeyJson, string password)
    {
        int cost, blockSize;
        byte[] salt, wrappedEnc, wrappedMac;
        // A file that is not such a key file (a part missing, a part of another kind, not JSON, not Base64) is a damaged
        // key file, said one way (final audit appendix B #1): every caller tells a CryptographicException apart, and one
        // that is not (KeyNotFoundException, InvalidOperationException…) kept the vault's own file from being read again.
        try
        {
            using var json = JsonDocument.Parse(masterkeyJson);
            var root = json.RootElement;
            (cost, blockSize) = (root.GetProperty("scryptCostParam").GetInt32(), root.GetProperty("scryptBlockSize").GetInt32());
            salt = Convert.FromBase64String(root.GetProperty("scryptSalt").GetString()!);
            wrappedEnc = Convert.FromBase64String(root.GetProperty("primaryMasterKey").GetString()!);
            wrappedMac = Convert.FromBase64String(root.GetProperty("hmacMasterKey").GetString()!);
        }
        catch (Exception error) when (error is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or ArgumentException)
        {
            throw new CryptographicException(Loc.T("保管庫の鍵ファイル（masterkey.cryptomator）が破損しています。"), error);
        }
        // The file is read from Google Drive: parameters no Cryptomator writes (up to 1 GiB of memory here) are refused
        // rather than tried, so a damaged or crafted file cannot exhaust this PC's memory. (scrypt's N is a power of two.)
        if (cost < 2 || (cost & (cost - 1)) != 0 || cost > MaxScryptCost || blockSize < 1 || blockSize > MaxScryptBlockSize || (long)cost * blockSize > MaxScryptCost * (long)ScryptBlockSize)
            throw new CryptographicException(Loc.T("鍵ファイルを確認できませんでした。"));
        // (the password's bytes are cleared once the key is derived from them)
        var passwordBytes = Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC));
        byte[] kek;
        try { kek = Scrypt(passwordBytes, salt, cost, blockSize, 1, 32); }
        finally { CryptographicOperations.ZeroMemory(passwordBytes); }
        try
        {
            var encKey = AesKeyUnwrap(kek, wrappedEnc);
            byte[] macKey;
            // (the second key refused: the first one, unwrapped already, is wiped before the refusal goes on)
            try { macKey = AesKeyUnwrap(kek, wrappedMac); }
            catch
            {
                CryptographicOperations.ZeroMemory(encKey);
                throw;
            }
            return (encKey, macKey);
        }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>vault.cryptomator: {"format":8,"shorteningThreshold":220,"jti":…,"cipherCombo":"SIV_GCM"} signed with HS256 over encKey‖macKey.</summary>
    public static string VaultConfig(byte[] encKey, byte[] macKey, string id)
    {
        var header = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, string>
        {
            ["kid"] = "masterkeyfile:masterkey.cryptomator", ["typ"] = "JWT", ["alg"] = "HS256"
        }));
        var payload = Base64Url(JsonSerializer.SerializeToUtf8Bytes(new Dictionary<string, object>
        {
            ["format"] = 8, ["shorteningThreshold"] = 220, ["jti"] = id, ["cipherCombo"] = "SIV_GCM"
        }));
        // (the 64-byte key signed with is wiped once used)
        byte[] signingKey = [.. encKey, .. macKey];
        try
        {
            var signature = HMACSHA256.HashData(signingKey, Encoding.ASCII.GetBytes(header + "." + payload));
            return header + "." + payload + "." + Base64Url(signature);
        }
        finally { CryptographicOperations.ZeroMemory(signingKey); }
    }

    /// <summary>Whether vault.cryptomator describes a vault CryptDrive reads (format 8, SIV_GCM); the signature is not checked.</summary>
    public static bool IsSupportedVaultConfig(string jwt)
    {
        var parts = jwt.Trim().Split('.');
        if (parts.Length != 3) return false;
        try
        {
            var text = parts[1].Replace('-', '+').Replace('_', '/');
            using var payload = JsonDocument.Parse(Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=')));
            return payload.RootElement.TryGetProperty("format", out var format) && format.GetInt32() == 8 &&
                   payload.RootElement.TryGetProperty("cipherCombo", out var combo) && combo.GetString() == "SIV_GCM";
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException) { return false; }
    }

    /// <summary>
    /// The vault's "shorteningThreshold" (vault.cryptomator): encrypted names longer than this, with ".c9r", are kept in
    /// a ".c9s" folder. 220 unless the vault was made with another one (Cryptomator's expert setting, 36 to 220). The
    /// caller has checked the signature (<see cref="VerifyVaultConfig"/>). null when it is missing or not such a number.
    /// </summary>
    public static int? ShorteningThresholdOf(string jwt)
    {
        var parts = jwt.Trim().Split('.');
        if (parts.Length != 3) return null;
        try
        {
            var text = parts[1].Replace('-', '+').Replace('_', '/');
            using var payload = JsonDocument.Parse(Convert.FromBase64String(text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=')));
            return payload.RootElement.TryGetProperty("shorteningThreshold", out var threshold) && threshold.TryGetInt32(out var value) && value is >= 36 and <= 220 ? value : null;
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException) { return null; }
    }

    /// <summary>Whether vault.cryptomator is signed with this 64-byte key (encKey‖macKey) and uses the SIV_GCM format CryptDrive reads.</summary>
    public static bool VerifyVaultConfig(string jwt, byte[] rawKey)
    {
        var parts = jwt.Trim().Split('.');
        if (parts.Length != 3) return false;
        try
        {
            var expected = HMACSHA256.HashData(rawKey, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
            var given = Convert.FromBase64String(Pad(parts[2]));
            if (!CryptographicOperations.FixedTimeEquals(expected, given)) return false;
            using var payload = JsonDocument.Parse(Convert.FromBase64String(Pad(parts[1])));
            return payload.RootElement.TryGetProperty("format", out var format) && format.GetInt32() == 8 &&
                   payload.RootElement.TryGetProperty("cipherCombo", out var combo) && combo.GetString() == "SIV_GCM";
        }
        catch (Exception error) when (error is FormatException or JsonException or InvalidOperationException) { return false; }

        static string Pad(string base64Url)
        {
            var text = base64Url.Replace('-', '+').Replace('_', '/');
            return text.PadRight(text.Length + (4 - text.Length % 4) % 4, '=');
        }
    }

    /// <summary>The root folder's name below d/ (32 Base32 characters: 2 for the parent folder, 30 for the folder).</summary>
    public static string RootDirectory(byte[] encKey, byte[] macKey) => HashDirectoryId("", encKey, macKey);

    public static string HashDirectoryId(string directoryId, byte[] encKey, byte[] macKey) =>
        Base32(SHA1.HashData(SivEncrypt(macKey, encKey, Encoding.UTF8.GetBytes(directoryId))));

    // ---------------------------------------------------------------- primitives

    /// <summary>scrypt (RFC 7914) with PBKDF2-HMAC-SHA256.</summary>
    public static byte[] Scrypt(byte[] password, byte[] salt, int n, int r, int p, int length)
    {
        if (n < 2 || (n & (n - 1)) != 0) throw new ArgumentException("N must be a power of two.", nameof(n));
        var blockBytes = 128 * r;
        var b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * blockBytes);
        uint[]? x = null, v = null, scratch = null;
        // (every working buffer derived from the password is wiped, whatever happens: b, x and scratch too, not only v)
        try
        {
            x = new uint[32 * r];
            v = new uint[32 * r * n];
            scratch = new uint[32 * r];
            for (var i = 0; i < p; i++)
            {
                var block = b.AsSpan(i * blockBytes, blockBytes);
                for (var k = 0; k < x.Length; k++) x[k] = BinaryPrimitives.ReadUInt32LittleEndian(block[(k * 4)..]);
                for (var k = 0; k < n; k++)
                {
                    Array.Copy(x, 0, v, k * x.Length, x.Length);
                    BlockMix(x, scratch, r);
                }
                for (var k = 0; k < n; k++)
                {
                    var j = (int)(x[(2 * r - 1) * 16] & (uint)(n - 1));
                    for (var m = 0; m < x.Length; m++) x[m] ^= v[j * x.Length + m];
                    BlockMix(x, scratch, r);
                }
                for (var k = 0; k < x.Length; k++) BinaryPrimitives.WriteUInt32LittleEndian(block[(k * 4)..], x[k]);
            }
            return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, length);
        }
        finally
        {
            // (the uint[] buffers as their bytes, by the wipe the JIT never drops: post-fix 4.2)
            CryptographicOperations.ZeroMemory(b);
            if (x is not null) CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(x.AsSpan()));
            if (v is not null) CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()));
            if (scratch is not null) CryptographicOperations.ZeroMemory(System.Runtime.InteropServices.MemoryMarshal.AsBytes(scratch.AsSpan()));
        }
    }

    private static void BlockMix(uint[] b, uint[] y, int r)
    {
        Span<uint> x = stackalloc uint[16];
        b.AsSpan((2 * r - 1) * 16, 16).CopyTo(x);
        for (var i = 0; i < 2 * r; i++)
        {
            for (var k = 0; k < 16; k++) x[k] ^= b[i * 16 + k];
            Salsa208(x);
            // Even blocks first, then odd ones.
            x.CopyTo(y.AsSpan(((i & 1) == 0 ? i / 2 : r + i / 2) * 16, 16));
        }
        y.CopyTo(b, 0);
    }

    private static void Salsa208(Span<uint> b)
    {
        Span<uint> x = stackalloc uint[16];
        b.CopyTo(x);
        for (var i = 0; i < 8; i += 2)
        {
            x[4] ^= uint.RotateLeft(x[0] + x[12], 7); x[8] ^= uint.RotateLeft(x[4] + x[0], 9);
            x[12] ^= uint.RotateLeft(x[8] + x[4], 13); x[0] ^= uint.RotateLeft(x[12] + x[8], 18);
            x[9] ^= uint.RotateLeft(x[5] + x[1], 7); x[13] ^= uint.RotateLeft(x[9] + x[5], 9);
            x[1] ^= uint.RotateLeft(x[13] + x[9], 13); x[5] ^= uint.RotateLeft(x[1] + x[13], 18);
            x[14] ^= uint.RotateLeft(x[10] + x[6], 7); x[2] ^= uint.RotateLeft(x[14] + x[10], 9);
            x[6] ^= uint.RotateLeft(x[2] + x[14], 13); x[10] ^= uint.RotateLeft(x[6] + x[2], 18);
            x[3] ^= uint.RotateLeft(x[15] + x[11], 7); x[7] ^= uint.RotateLeft(x[3] + x[15], 9);
            x[11] ^= uint.RotateLeft(x[7] + x[3], 13); x[15] ^= uint.RotateLeft(x[11] + x[7], 18);
            x[1] ^= uint.RotateLeft(x[0] + x[3], 7); x[2] ^= uint.RotateLeft(x[1] + x[0], 9);
            x[3] ^= uint.RotateLeft(x[2] + x[1], 13); x[0] ^= uint.RotateLeft(x[3] + x[2], 18);
            x[6] ^= uint.RotateLeft(x[5] + x[4], 7); x[7] ^= uint.RotateLeft(x[6] + x[5], 9);
            x[4] ^= uint.RotateLeft(x[7] + x[6], 13); x[5] ^= uint.RotateLeft(x[4] + x[7], 18);
            x[11] ^= uint.RotateLeft(x[10] + x[9], 7); x[8] ^= uint.RotateLeft(x[11] + x[10], 9);
            x[9] ^= uint.RotateLeft(x[8] + x[11], 13); x[10] ^= uint.RotateLeft(x[9] + x[8], 18);
            x[12] ^= uint.RotateLeft(x[15] + x[14], 7); x[13] ^= uint.RotateLeft(x[12] + x[15], 9);
            x[14] ^= uint.RotateLeft(x[13] + x[12], 13); x[15] ^= uint.RotateLeft(x[14] + x[13], 18);
        }
        for (var i = 0; i < 16; i++) b[i] += x[i];
    }

    /// <summary>AES key wrap (RFC 3394) with the default initial value.</summary>
    public static byte[] AesKeyWrap(byte[] kek, byte[] key)
    {
        using var aes = Aes.Create();
        aes.Key = kek;
        var n = key.Length / 8;
        var a = new byte[8];
        a.AsSpan().Fill(0xA6);
        var r = key.ToArray();
        var block = new byte[16];
        // (the copy of the key and the blocks it passes through are wiped once wrapped)
        try
        {
            for (var j = 0; j < 6; j++)
                for (var i = 1; i <= n; i++)
                {
                    a.CopyTo(block, 0);
                    Array.Copy(r, (i - 1) * 8, block, 8, 8);
                    var encrypted = aes.EncryptEcb(block, PaddingMode.None);
                    var t = (ulong)(n * j + i);
                    BinaryPrimitives.WriteUInt64BigEndian(a, BinaryPrimitives.ReadUInt64BigEndian(encrypted) ^ t);
                    Array.Copy(encrypted, 8, r, (i - 1) * 8, 8);
                    CryptographicOperations.ZeroMemory(encrypted);
                }
            return [.. a, .. r];
        }
        finally
        {
            CryptographicOperations.ZeroMemory(r);
            CryptographicOperations.ZeroMemory(block);
        }
    }

    /// <summary>RFC 3394 unwrapping of a 256-bit key: <paramref name="wrapped"/> must be exactly 40 bytes (the 8-byte IV and the 32-byte key).</summary>
    public static byte[] AesKeyUnwrap(byte[] kek, byte[] wrapped)
    {
        if (wrapped.Length != 40) throw new CryptographicException(Loc.T("保管庫の鍵ファイル（masterkey.cryptomator）が破損しています。"));
        using var aes = Aes.Create();
        aes.Key = kek;
        var n = wrapped.Length / 8 - 1;
        var a = wrapped[..8];
        var r = wrapped[8..];
        var block = new byte[16];
        try
        {
            for (var j = 5; j >= 0; j--)
                for (var i = n; i >= 1; i--)
                {
                    var t = (ulong)(n * j + i);
                    BinaryPrimitives.WriteUInt64BigEndian(block, BinaryPrimitives.ReadUInt64BigEndian(a) ^ t);
                    Array.Copy(r, (i - 1) * 8, block, 8, 8);
                    var decrypted = aes.DecryptEcb(block, PaddingMode.None);
                    a = decrypted[..8];
                    Array.Copy(decrypted, 8, r, (i - 1) * 8, 8);
                    CryptographicOperations.ZeroMemory(decrypted);
                }
            // (the check value compared in constant time)
            if (!CryptographicOperations.FixedTimeEquals(a, DefaultIv))
            {
                CryptographicOperations.ZeroMemory(r);
                throw new CryptographicException(Loc.T("パスワードが違います。"));
            }
            return r;
        }
        finally { CryptographicOperations.ZeroMemory(block); }
    }

    /// <summary>RFC 3394's default initial value (A6A6A6A6A6A6A6A6), the check value of an unwrapped key.</summary>
    private static readonly byte[] DefaultIv = [0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6, 0xA6];

    /// <summary>AES-SIV (RFC 5297): S2V with <paramref name="macKey"/>, CTR with <paramref name="ctrKey"/>; returns V ‖ C.</summary>
    public static byte[] SivEncrypt(byte[] macKey, byte[] ctrKey, byte[] plaintext, params byte[][] associatedData)
    {
        var v = S2V(macKey, [.. associatedData, plaintext]);
        var q = v.ToArray();
        q[8] &= 0x7F;
        q[12] &= 0x7F;
        using var aes = Aes.Create();
        aes.Key = ctrKey;
        var output = new byte[16 + plaintext.Length];
        v.CopyTo(output, 0);
        var counter = q;
        for (var offset = 0; offset < plaintext.Length; offset += 16)
        {
            var stream = aes.EncryptEcb(counter, PaddingMode.None);
            try
            {
                for (var i = 0; i < 16 && offset + i < plaintext.Length; i++) output[16 + offset + i] = (byte)(plaintext[offset + i] ^ stream[i]);
            }
            finally { CryptographicOperations.ZeroMemory(stream); }
            for (var i = 15; i >= 0 && ++counter[i] == 0; i--) { }
        }
        return output;
    }

    private static byte[] S2V(byte[] key, byte[][] strings)
    {
        var d = Cmac(key, new byte[16]);
        Span<byte> doubled = stackalloc byte[16];
        Span<byte> padded = stackalloc byte[16];
        byte[]? t = null;
        try
        {
            for (var i = 0; i < strings.Length - 1; i++)
            {
                DoubleInto(d, doubled);
                var mac = Cmac(key, strings[i]);
                try { XorInto(doubled, mac, d); }
                finally { CryptographicOperations.ZeroMemory(mac); }
            }
            var last = strings[^1];
            if (last.Length >= 16)
            {
                t = last.ToArray();
                for (var i = 0; i < 16; i++) t[t.Length - 16 + i] ^= d[i];
            }
            else
            {
                last.CopyTo(padded);
                padded[last.Length] = 0x80;
                DoubleInto(d, doubled);
                t = new byte[16];
                XorInto(doubled, padded, t);
            }
            return Cmac(key, t);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(d);
            CryptographicOperations.ZeroMemory(doubled);
            CryptographicOperations.ZeroMemory(padded);
            if (t is not null) CryptographicOperations.ZeroMemory(t);
        }
    }

    /// <summary>AES-CMAC (RFC 4493).</summary>
    public static byte[] Cmac(byte[] key, byte[] message)
    {
        using var aes = Aes.Create();
        aes.Key = key;
        Span<byte> zero = stackalloc byte[16];
        Span<byte> l = stackalloc byte[16];
        Span<byte> k1 = stackalloc byte[16];
        Span<byte> k2 = stackalloc byte[16];
        Span<byte> last = stackalloc byte[16];
        Span<byte> x = stackalloc byte[16];
        Span<byte> block = stackalloc byte[16];
        try
        {
            aes.EncryptEcb(zero, l, PaddingMode.None);
            DoubleInto(l, k1);
            DoubleInto(k1, k2);

            var blocks = Math.Max(1, (message.Length + 15) / 16);
            var complete = message.Length > 0 && message.Length % 16 == 0;
            var lastStart = (blocks - 1) * 16;
            message.AsSpan(lastStart).CopyTo(last);
            if (complete)
            {
                XorInPlace(last, k1);
            }
            else
            {
                last[message.Length - lastStart] = 0x80;
                XorInPlace(last, k2);
            }

            for (var i = 0; i < blocks - 1; i++)
            {
                XorInto(x, message.AsSpan(i * 16, 16), block);
                aes.EncryptEcb(block, x, PaddingMode.None);
            }

            XorInto(x, last, block);
            var tag = new byte[16];
            aes.EncryptEcb(block, tag, PaddingMode.None);
            return tag;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(l);
            CryptographicOperations.ZeroMemory(k1);
            CryptographicOperations.ZeroMemory(k2);
            CryptographicOperations.ZeroMemory(last);
            CryptographicOperations.ZeroMemory(x);
            CryptographicOperations.ZeroMemory(block);
        }
    }

    private static void DoubleInto(ReadOnlySpan<byte> value, Span<byte> destination)
    {
        var carry = (value[0] & 0x80) != 0;
        for (var i = 0; i < 15; i++) destination[i] = (byte)((value[i] << 1) | (value[i + 1] >> 7));
        destination[15] = (byte)(value[15] << 1);
        if (carry) destination[15] ^= 0x87;
    }

    private static void XorInto(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b, Span<byte> destination)
    {
        for (var i = 0; i < a.Length; i++) destination[i] = (byte)(a[i] ^ b[i]);
    }

    private static void XorInPlace(Span<byte> target, ReadOnlySpan<byte> mask)
    {
        for (var i = 0; i < target.Length; i++) target[i] ^= mask[i];
    }

    private static string Base64Url(byte[] data) => Convert.ToBase64String(data).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>RFC 4648 Base32 with upper-case letters (as Guava's BaseEncoding.base32()).</summary>
    public static string Base32(byte[] data)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
        var builder = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var value in data)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                builder.Append(alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) builder.Append(alphabet[(buffer << (5 - bits)) & 31]);
        while (builder.Length % 8 != 0) builder.Append('=');
        return builder.ToString();
    }
}
