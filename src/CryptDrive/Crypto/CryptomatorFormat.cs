using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace CryptDrive.Crypto;

/// <summary>
/// Cryptomator's vault format 8 with the SIV_GCM cipher combo, as cryptolib implements it, so CryptDrive can
/// read and write vault files itself:
/// - Names: AES-SIV over the UTF-8 (NFC) name with the parent directory's id as associated data, Base64URL
///   (with padding) plus ".c9r". Directory ids are hashed to d/XX/YYYY… (see <see cref="CryptomatorVaultCreator"/>).
/// - Content: a 68-byte header (12-byte nonce, AES-GCM of 8 reserved bytes and the 32-byte content key, tag),
///   then chunks of up to 32 KiB, each a 12-byte nonce, AES-GCM with the content key over the chunk with the chunk
///   number (8 bytes, big-endian) and the header nonce as associated data, and the 16-byte tag.
/// </summary>
public sealed class CryptomatorFormat : IDisposable
{
    public const int HeaderSize = 68;
    public const int ChunkSize = 32 * 1024;
    public const int ChunkOverhead = 12 + 16;
    private const int NonceSize = 12, TagSize = 16;
    private readonly byte[] _encKey;
    private readonly byte[] _macKey;
    /// <summary>
    /// Every use of the masterkey holds a read lock; <see cref="Dispose"/> takes the write lock, so the keys are wiped
    /// only once no use is under way, and every use after that throws <see cref="ObjectDisposedException"/>: nothing is
    /// ever encrypted or decrypted with the wiped (all-zero) keys.
    /// </summary>
    private readonly ReaderWriterLockSlim _keyLock = new(LockRecursionPolicy.NoRecursion);
    private bool _disposed;

    /// <param name="rawKey">The vault's 64-byte masterkey: encryption key, then MAC key.</param>
    public CryptomatorFormat(byte[] rawKey)
    {
        if (rawKey.Length != 64) throw new ArgumentException("The masterkey must be 64 bytes.", nameof(rawKey));
        _encKey = rawKey[..32];
        _macKey = rawKey[32..];
    }

    /// <param name="encKey">The 32-byte encryption key (copied).</param>
    /// <param name="macKey">The 32-byte MAC key (copied).</param>
    public CryptomatorFormat(byte[] encKey, byte[] macKey)
    {
        // (copied as they are: no 64-byte joined copy is made, which nothing would wipe)
        if (encKey.Length != 32 || macKey.Length != 32) throw new ArgumentException("The masterkey must be 64 bytes.", nameof(encKey));
        _encKey = encKey.ToArray();
        _macKey = macKey.ToArray();
    }

    // ---------------------------------------------------------------- names and directories

    /// <summary>The folder below d/ (two characters, then thirty) that holds the entries of a directory.</summary>
    public string DirectoryPath(string directoryId)
    {
        string hash;
        EnterKeys();
        try { hash = CryptomatorVaultCreator.HashDirectoryId(directoryId, _encKey, _macKey); }
        finally { _keyLock.ExitReadLock(); }
        return "d/" + hash[..2] + "/" + hash[2..];
    }

    /// <summary>Whether <see cref="Dispose"/> was called (the keys are wiped; every use throws).</summary>
    public bool IsDisposed => Volatile.Read(ref _disposed);

    /// <summary>Takes the read lock on the keys, or throws <see cref="ObjectDisposedException"/> once they are wiped.</summary>
    private void EnterKeys()
    {
        _keyLock.EnterReadLock();
        if (!_disposed) return;
        _keyLock.ExitReadLock();
        throw new ObjectDisposedException(nameof(CryptomatorFormat), "The vault was locked: its keys are no longer available.");
    }

    private void ThrowIfDisposed()
    {
        if (Volatile.Read(ref _disposed)) throw new ObjectDisposedException(nameof(CryptomatorFormat), "The vault was locked: its keys are no longer available.");
    }

    /// <summary>The encrypted name without ".c9r" (normalized to Unicode NFC).</summary>
    public string EncryptName(string name, string parentDirectoryId) =>
        EncryptNameRaw(name.IsNormalized(NormalizationForm.FormC) ? name : name.Normalize(NormalizationForm.FormC), parentDirectoryId);

    /// <summary>The encrypted name without ".c9r" using the exact UTF-8 bytes of <paramref name="name"/> (for macOS/iOS NFD lookup fallback).</summary>
    internal string EncryptNameRaw(string name, string parentDirectoryId)
    {
        var nameBytes = Encoding.UTF8.GetBytes(name);
        byte[] encrypted;
        try
        {
            EnterKeys();
            try
            {
                encrypted = CryptomatorVaultCreator.SivEncrypt(_macKey, _encKey, nameBytes,
                    Encoding.UTF8.GetBytes(parentDirectoryId));
            }
            finally { _keyLock.ExitReadLock(); }
        }
        finally { CryptographicOperations.ZeroMemory(nameBytes); }
        return Convert.ToBase64String(encrypted).Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The cleartext name of an encrypted name (without ".c9r"); throws if it was not made with these keys and parent.</summary>
    public string DecryptName(string encryptedName, string parentDirectoryId)
    {
        var bytes = Convert.FromBase64String(encryptedName.Replace('-', '+').Replace('_', '/'));
        byte[] plaintext;
        EnterKeys();
        try { plaintext = SivDecrypt(bytes, Encoding.UTF8.GetBytes(parentDirectoryId)); }
        finally { _keyLock.ExitReadLock(); }
        try { return Encoding.UTF8.GetString(plaintext); }
        finally { CryptographicOperations.ZeroMemory(plaintext); }
    }

    /// <summary>Names longer than this (encrypted, with ".c9r") are stored shortened in a ".c9s" folder.</summary>
    public const int ShorteningThreshold = 220;

    /// <summary>The ".c9s" folder name of a long encrypted name: Base64URL of the SHA-1 of the full name.</summary>
    public static string ShortenedName(string fullEncryptedName) =>
        Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(fullEncryptedName))).Replace('+', '-').Replace('/', '_') + ".c9s";

    private byte[] SivDecrypt(byte[] input, byte[] associatedData)
    {
        if (input.Length < 16) throw new CryptographicException("Encrypted name is too short.");
        var v = input[..16];
        var q = v.ToArray();
        q[8] &= 0x7F;
        q[12] &= 0x7F;
        var plaintext = new byte[input.Length - 16];
        try
        {
            using (var aes = Aes.Create())
            {
                aes.Key = _encKey;
                for (var offset = 0; offset < plaintext.Length; offset += 16)
                {
                    var stream = aes.EncryptEcb(q, PaddingMode.None);
                    try
                    {
                        for (var i = 0; i < 16 && offset + i < plaintext.Length; i++) plaintext[offset + i] = (byte)(input[16 + offset + i] ^ stream[i]);
                    }
                    finally { CryptographicOperations.ZeroMemory(stream); }
                    for (var i = 15; i >= 0 && ++q[i] == 0; i--) { }
                }
            }
            // Re-encrypting must give the same synthetic IV, or the name was tampered with or made with other keys.
            var check = CryptomatorVaultCreator.SivEncrypt(_macKey, _encKey, plaintext, associatedData);
            if (!CryptographicOperations.FixedTimeEquals(check.AsSpan(0, 16), v)) throw new CryptographicException("Encrypted name could not be authenticated.");
            return plaintext;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(plaintext);
            throw;
        }
    }

    // ---------------------------------------------------------------- content

    /// <summary>
    /// The cleartext size of an encrypted file of <paramref name="ciphertextSize"/> bytes. A size no file of the format
    /// can have (shorter than the header, or ending in a chunk with no content: a truncated or damaged file) throws
    /// <see cref="CryptographicException"/>, so it is never read as a shorter or empty file.
    /// </summary>
    public static long CleartextSize(long ciphertextSize) =>
        TryCleartextSize(ciphertextSize, out var size) ? size : throw new CryptographicException("The encrypted file has an impossible size (it is truncated or damaged).");

    /// <summary>The cleartext size, or false when no encrypted file of the format has <paramref name="ciphertextSize"/> bytes.</summary>
    public static bool TryCleartextSize(long ciphertextSize, out long cleartextSize)
    {
        cleartextSize = 0;
        if (ciphertextSize < HeaderSize) return false;
        var payload = ciphertextSize - HeaderSize;
        var fullChunks = payload / SealedChunkSize;
        var rest = payload % SealedChunkSize;
        if (rest is > 0 and <= ChunkOverhead) return false;
        cleartextSize = fullChunks * ChunkSize + (rest > 0 ? rest - ChunkOverhead : 0);
        return true;
    }

    /// <summary>
    /// The size shown in a listing: as <see cref="CleartextSize"/>, but 0 for a damaged file (as Cryptomator lists it), so
    /// one such file does not hide the rest of its folder; reading it still fails.
    /// </summary>
    public static long ListedSize(long ciphertextSize) => TryCleartextSize(ciphertextSize, out var size) ? size : 0;

    public static long CiphertextSize(long cleartextSize)
    {
        if (cleartextSize <= 0) return HeaderSize;
        var fullChunks = (Int128)(cleartextSize / ChunkSize);
        var rest = cleartextSize % ChunkSize;
        var total = (Int128)HeaderSize + fullChunks * (ChunkSize + ChunkOverhead) + (rest > 0 ? rest + ChunkOverhead : 0);
        return total >= long.MaxValue ? long.MaxValue : (long)total;
    }

    /// <summary>Reads a file header: the header nonce and the content key.</summary>
    public (byte[] Nonce, byte[] ContentKey) ReadHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < HeaderSize) throw new CryptographicException("The file header is incomplete.");
        var nonce = header[..NonceSize].ToArray();
        var payload = new byte[40];
        try
        {
            EnterKeys();
            try
            {
                using var gcm = new AesGcm(_encKey, TagSize);
                gcm.Decrypt(nonce, header.Slice(NonceSize, 40), header.Slice(NonceSize + 40, TagSize), payload);
            }
            finally { _keyLock.ExitReadLock(); }
            return (nonce, payload[8..]);
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    private byte[] WriteHeader(byte[] nonce, byte[] contentKey)
    {
        var payload = new byte[40];
        try
        {
            payload.AsSpan(0, 8).Fill(0xFF);
            contentKey.CopyTo(payload, 8);
            var header = new byte[HeaderSize];
            nonce.CopyTo(header, 0);
            EnterKeys();
            try
            {
                using var gcm = new AesGcm(_encKey, TagSize);
                gcm.Encrypt(nonce, payload, header.AsSpan(NonceSize, 40), header.AsSpan(NonceSize + 40, TagSize));
            }
            finally { _keyLock.ExitReadLock(); }
            return header;
        }
        finally { CryptographicOperations.ZeroMemory(payload); }
    }

    private static byte[] ChunkAad(long chunk, byte[] headerNonce)
    {
        var aad = new byte[8 + NonceSize];
        BinaryPrimitives.WriteInt64BigEndian(aad, chunk);
        headerNonce.CopyTo(aad, 8);
        return aad;
    }

    /// <summary>Decrypts a whole file.</summary>
    public async Task DecryptAsync(Stream ciphertext, Stream cleartext, CancellationToken cancellationToken = default)
    {
        var header = new byte[HeaderSize];
        // A file shorter than its header is damaged (an empty file still has its header, which is authenticated below).
        if (await ciphertext.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, cancellationToken) < HeaderSize)
            throw new CryptographicException("The file header is incomplete.");
        var (nonce, contentKey) = ReadHeader(header);
        var plain = new byte[ChunkSize];
        // (the file's key and the last plain chunk are cleared on every way out: a damaged chunk, a cancellation, a lock, neon M-03)
        try
        {
            using var gcm = new AesGcm(contentKey, TagSize);
            var buffer = new byte[ChunkSize + ChunkOverhead];
            for (long chunk = 0; ; chunk++)
            {
                // (locked meanwhile: the rest is not read)
                ThrowIfDisposed();
                var read = await ciphertext.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken);
                if (read == 0) break;
                if (read <= ChunkOverhead) throw new CryptographicException("A file chunk is incomplete.");
                var length = read - ChunkOverhead;
                gcm.Decrypt(buffer.AsSpan(0, NonceSize), buffer.AsSpan(NonceSize, length), buffer.AsSpan(NonceSize + length, TagSize), plain.AsSpan(0, length), ChunkAad(chunk, nonce));
                await cleartext.WriteAsync(plain.AsMemory(0, length), cancellationToken);
                if (read < buffer.Length) break;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    // ---------------------------------------------------------------- content, chunk by chunk from bytes in memory

    /// <summary>A chunk as it is stored: nonce, encrypted bytes, tag.</summary>
    public const int SealedChunkSize = ChunkSize + ChunkOverhead;

    /// <summary>Where chunk <paramref name="chunk"/> starts in the encrypted file.</summary>
    public static long ChunkStart(long chunk)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(chunk);
        var start = (Int128)HeaderSize + (Int128)chunk * SealedChunkSize;
        return start >= long.MaxValue ? long.MaxValue : (long)start;
    }

    /// <summary>
    /// The encrypted bytes [From, To) that hold the cleartext range [offset, offset + count) of a file whose encrypted
    /// size is <paramref name="ciphertextSize"/>, from the start of its first chunk to the end of its last.
    /// </summary>
    public static (long From, long To, long FirstChunk) CiphertextRange(long offset, long count, long ciphertextSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(ciphertextSize);
        var first = offset / ChunkSize;
        var last = (long)(((Int128)offset + Math.Max(1L, count) - 1) / ChunkSize);
        var to = (Int128)HeaderSize + ((Int128)last + 1) * SealedChunkSize;
        var clampedTo = to >= ciphertextSize ? ciphertextSize : (long)to;
        return (ChunkStart(first), clampedTo, first);
    }

    /// <summary>A file's content key, from its header, ready to decrypt its chunks (from any number of threads).</summary>
    public FileKey OpenHeader(ReadOnlySpan<byte> header)
    {
        var (nonce, contentKey) = ReadHeader(header);
        return new FileKey(nonce, contentKey);
    }

    /// <summary>
    /// Decrypts cleartext from <paramref name="sealedChunks"/>: whole stored chunks, the first of them chunk
    /// <paramref name="firstChunk"/>, starting <paramref name="skip"/> bytes into the first chunk's cleartext, into
    /// <paramref name="destination"/>. A short last chunk ends the file. The number of bytes written; a chunk that does
    /// not authenticate throws.
    /// </summary>
    public static int DecryptChunks(FileKey key, long firstChunk, ReadOnlySpan<byte> sealedChunks, int skip, Span<byte> destination)
    {
        var gcm = key.Rent();
        byte[]? spare = null;
        try
        {
            Span<byte> aad = stackalloc byte[8 + NonceSize];
            key.Nonce.CopyTo(aad[8..]);
            var written = 0;
            var at = 0;
            for (var chunk = firstChunk; written < destination.Length && at < sealedChunks.Length; chunk++)
            {
                var sealedLength = Math.Min(SealedChunkSize, sealedChunks.Length - at);
                // A chunk with no content is never written: the file was cut off here.
                if (sealedLength <= ChunkOverhead) throw new CryptographicException("A file chunk is incomplete.");
                var length = sealedLength - ChunkOverhead;
                var piece = sealedChunks.Slice(at, sealedLength);
                BinaryPrimitives.WriteInt64BigEndian(aad, chunk);
                var start = chunk == firstChunk ? skip : 0;
                if (start >= length) break;
                var take = Math.Min(length - start, destination.Length - written);
                if (start == 0 && take == length)
                    gcm.Decrypt(piece[..NonceSize], piece.Slice(NonceSize, length), piece.Slice(NonceSize + length, TagSize), destination.Slice(written, length), aad);
                else
                {
                    // Only part of this chunk is wanted: the whole of it is decrypted aside (a tag covers the whole chunk).
                    spare ??= System.Buffers.ArrayPool<byte>.Shared.Rent(ChunkSize);
                    gcm.Decrypt(piece[..NonceSize], piece.Slice(NonceSize, length), piece.Slice(NonceSize + length, TagSize), spare.AsSpan(0, length), aad);
                    spare.AsSpan(start, take).CopyTo(destination[written..]);
                }
                written += take;
                at += sealedLength;
                if (sealedLength < SealedChunkSize) break;
            }
            return written;
        }
        finally
        {
            key.Return(gcm);
            if (spare is not null)
            {
                CryptographicOperations.ZeroMemory(spare.AsSpan(0, ChunkSize));
                System.Buffers.ArrayPool<byte>.Shared.Return(spare);
            }
        }
    }

    /// <summary>Encrypts a whole file with a fresh content key.</summary>
    public async Task EncryptAsync(Stream cleartext, Stream ciphertext, CancellationToken cancellationToken = default)
    {
        var headerNonce = RandomNumberGenerator.GetBytes(NonceSize);
        var contentKey = RandomNumberGenerator.GetBytes(32);
        // (the plaintext read is wiped once the file is encrypted, as decrypting wipes what it decrypted)
        var plain = new byte[ChunkSize];
        try
        {
            await ciphertext.WriteAsync(WriteHeader(headerNonce, contentKey), cancellationToken);
            using var gcm = new AesGcm(contentKey, TagSize);
            var output = new byte[ChunkSize + ChunkOverhead];
            var aad = new byte[8 + NonceSize];
            headerNonce.CopyTo(aad.AsSpan(8));
            for (long chunk = 0; ; chunk++)
            {
                // Locked meanwhile: the rest of the file is not written (it stays incomplete, and the upload fails).
                ThrowIfDisposed();
                var read = await cleartext.ReadAtLeastAsync(plain, plain.Length, throwOnEndOfStream: false, cancellationToken);
                if (read == 0) break;
                RandomNumberGenerator.Fill(output.AsSpan(0, NonceSize));
                BinaryPrimitives.WriteInt64BigEndian(aad, chunk);
                gcm.Encrypt(output.AsSpan(0, NonceSize), plain.AsSpan(0, read), output.AsSpan(NonceSize, read), output.AsSpan(NonceSize + read, TagSize), aad);
                await ciphertext.WriteAsync(output.AsMemory(0, read + ChunkOverhead), cancellationToken);
                if (read < plain.Length) break;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
            CryptographicOperations.ZeroMemory(plain);
        }
    }

    /// <summary>
    /// Wipes the keys once every use under way has ended (a use holds them only for its own few AES blocks). Every use
    /// afterwards throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    public void Dispose()
    {
        _keyLock.EnterWriteLock();
        try
        {
            if (_disposed) return;
            Volatile.Write(ref _disposed, true);
            CryptographicOperations.ZeroMemory(_encKey);
            CryptographicOperations.ZeroMemory(_macKey);
        }
        finally { _keyLock.ExitWriteLock(); }
    }
}

/// <summary>
/// A file's header nonce and content key (see <see cref="CryptomatorFormat.OpenHeader"/>), kept while the file is read,
/// so that each read does not decrypt the header again. AES-GCM instances are lent out one per thread at a time.
/// </summary>
public sealed class FileKey : IDisposable
{
    private const int TagSize = 16;
    private readonly Lock _lock = new();
    private readonly byte[] _contentKey;
    private readonly Stack<AesGcm> _spare = new();
    private bool _disposed;

    internal FileKey(byte[] nonce, byte[] contentKey) => (Nonce, _contentKey) = (nonce, contentKey);

    /// <summary>The header nonce (each chunk's associated data).</summary>
    public byte[] Nonce { get; }

    internal AesGcm Rent()
    {
        lock (_lock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _spare.Count > 0 ? _spare.Pop() : new AesGcm(_contentKey, TagSize);
        }
    }

    internal void Return(AesGcm gcm)
    {
        var dispose = false;
        lock (_lock)
        {
            if (_disposed || _spare.Count >= Environment.ProcessorCount) dispose = true;
            else _spare.Push(gcm);
        }
        if (dispose) gcm.Dispose();
    }

    public void Dispose()
    {
        List<AesGcm>? toDispose = null;
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            CryptographicOperations.ZeroMemory(_contentKey);
            if (_spare.Count > 0)
            {
                toDispose = new List<AesGcm>(_spare);
                _spare.Clear();
            }
        }
        if (toDispose is not null)
            foreach (var gcm in toDispose) gcm.Dispose();
    }
}
