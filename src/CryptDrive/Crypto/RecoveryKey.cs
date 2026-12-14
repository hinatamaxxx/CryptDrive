using System.Security.Cryptography;
using System.Text;

namespace CryptDrive.Crypto;

/// <summary>
/// A vault's recovery key: the vault key itself, written so it can be copied down and typed back. Nothing is stored
/// for it anywhere (no file in the vault), it opens the vault for as long as the vault exists, and changing the password
/// does not change it.
/// <list type="bullet">
/// <item>the vault's raw 64-byte key (<c>encKey[32] || macKey[32]</c>, as masterkey.cryptomator wraps it),</item>
/// <item>followed by the first 2 bytes of SHA-256(raw key), a check that catches a mistyped character,</item>
/// <item>66 bytes written in Base32 (RFC 4648: A–Z and 2–7, no padding, 106 characters), in groups of four
/// ("XXXX-XXXX-…-XX").</item>
/// </list>
/// Only standard, public algorithms are used (RFC 4648, FIPS 180-4).
/// </summary>
public static class RecoveryKey
{
    private const int RawKeyLength = 64;
    private const int CheckLength = 2;
    private const int Length = RawKeyLength + CheckLength;

    /// <summary>The number of Base32 characters of a recovery key (66 bytes × 8 / 5, rounded up).</summary>
    public const int Characters = (Length * 8 + 4) / 5;

    private const string Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";

    /// <summary>The recovery key of a vault's raw key (64 bytes): "XXXX-XXXX-…".</summary>
    public static string Encode(ReadOnlySpan<byte> rawKey)
    {
        if (rawKey.Length != RawKeyLength) throw new ArgumentException("A vault key has 64 bytes.", nameof(rawKey));
        var data = new byte[Length];
        try
        {
            rawKey.CopyTo(data);
            Check(rawKey).CopyTo(data.AsSpan(RawKeyLength));
            var text = Base32(data);
            return string.Join('-', text.Chunk(4).Select(group => new string(group)));
        }
        finally { CryptographicOperations.ZeroMemory(data); }
    }

    /// <summary>
    /// The vault's raw key (64 bytes) from a recovery key as typed: lower case, spaces, line breaks and hyphens are
    /// forgiven, and 0, 1 and 8 (not in the alphabet) are read as O, I and B. A key of the wrong length, with a character
    /// outside the alphabet or whose check does not match (a character mistyped) throws <see cref="CryptographicException"/>.
    /// </summary>
    public static byte[] Decode(string typed)
    {
        var text = Normalize(typed);
        if (text.Length != Characters) throw new CryptographicException(Loc.F("回復キーは {0} 文字です（入力は {1} 文字）。", Characters, text.Length));
        var data = FromBase32(text);
        try
        {
            if (data is null) throw new CryptographicException(Loc.T("回復キーに使えない文字があります。"));
            var raw = data[..RawKeyLength];
            if (!CryptographicOperations.FixedTimeEquals(Check(raw), data.AsSpan(RawKeyLength)))
            {
                CryptographicOperations.ZeroMemory(raw);
                throw new CryptographicException(Loc.T("回復キーに入力ミスがあります。もう一度確かめてください。"));
            }
            return raw;
        }
        finally { if (data is not null) CryptographicOperations.ZeroMemory(data); }
    }

    /// <summary>What was typed, as the alphabet's characters only (upper case, no separators).</summary>
    internal static string Normalize(string? typed)
    {
        var text = new StringBuilder(Characters);
        // (full-width letters and digits typed with a Japanese IME are read as the ASCII ones)
        foreach (var c in (typed ?? "").Normalize(NormalizationForm.FormKC).ToUpperInvariant())
        {
            if (char.IsWhiteSpace(c) || c is '-' or '=' or '‐' or '－' or 'ー') continue;
            text.Append(c switch { '0' => 'O', '1' => 'I', '8' => 'B', _ => c });
        }
        return text.ToString();
    }

    /// <summary>The first <see cref="CheckLength"/> bytes of SHA-256 of the raw key.</summary>
    private static byte[] Check(ReadOnlySpan<byte> rawKey) => SHA256.HashData(rawKey)[..CheckLength];

    /// <summary>RFC 4648 Base32, without padding.</summary>
    internal static string Base32(ReadOnlySpan<byte> data)
    {
        var text = new StringBuilder((data.Length * 8 + 4) / 5);
        int buffer = 0, bits = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bits += 8;
            while (bits >= 5)
            {
                text.Append(Alphabet[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
            }
        }
        if (bits > 0) text.Append(Alphabet[(buffer << (5 - bits)) & 31]);
        return text.ToString();
    }

    /// <summary>The bytes of RFC 4648 Base32 without padding; null for a character outside the alphabet or non-zero leftover bits.</summary>
    internal static byte[]? FromBase32(string text)
    {
        var data = new byte[text.Length * 5 / 8];
        var ok = false;
        try
        {
            int buffer = 0, bits = 0, index = 0;
            foreach (var c in text)
            {
                var value = Alphabet.IndexOf(c);
                if (value < 0) return null;
                buffer = (buffer << 5) | value;
                bits += 5;
                if (bits >= 8)
                {
                    data[index++] = (byte)(buffer >> (bits - 8));
                    bits -= 8;
                }
                buffer &= (1 << bits) - 1;
            }
            if (buffer != 0) return null;
            ok = true;
            return data;
        }
        finally { if (!ok) CryptographicOperations.ZeroMemory(data); }
    }
}
