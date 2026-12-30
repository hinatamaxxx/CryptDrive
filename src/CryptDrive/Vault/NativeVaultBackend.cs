using System.Collections.Concurrent;

namespace CryptDrive.Vault;

/// <summary>
/// The Explorer view of a vault that CryptDrive decrypts itself (<see cref="NativeVault"/>), without Cryptomator.
/// Changes made elsewhere (another PC, Cryptomator) are picked up by the provider's periodic refresh.
/// <para>
/// Windows takes names that differ by case only for one name; the vault does not. Paths arrive here as they are
/// written on this PC, so a path the vault does not have as written is looked for as the vault writes it
/// (<see cref="AsWrittenAsync"/>): a file whose name was given another case elsewhere is still opened, and what is
/// saved under the old spelling goes into that very item, not into a second one beside it.
/// </para>
/// </summary>
public sealed class NativeVaultBackend : IVaultBackend
{
    private const long ListedFreshMs = 15_000;
    private readonly NativeVault vault;
    private readonly SemaphoreSlim _changeLock = new(1, 1);
    /// <summary>Files written at once (each waits for its upload when the vault is in Google Drive).</summary>
    private readonly SemaphoreSlim _writes = new(8, 8);
    private readonly ConcurrentDictionary<string, long> _listedAt = new(StringComparer.Ordinal);
    private readonly object _indexSync = new();
    private long _mutationEpoch;

    public NativeVaultBackend(NativeVault vault)
    {
        this.vault = vault;
        this.vault.RemoteDirectoryChanged += OnRemoteDirectoryChanged;
    }

    public VaultIndex Index { get; } = new();
    public NativeVault Vault => vault;

    private void InvalidateListedDirectory(string directory)
    {
        var norm = NativeVault.Normalize(directory);
        _listedAt.TryRemove(norm, out _);
        foreach (var key in _listedAt.Keys.Where(k => k.Equals(norm, StringComparison.OrdinalIgnoreCase)).ToArray())
            _listedAt.TryRemove(key, out _);
    }

    private void InvalidateListedSubtreeLocked(string? directory)
    {
        ++_mutationEpoch;
        if (directory is null)
        {
            _listedAt.Clear();
            return;
        }
        var norm = NativeVault.Normalize(directory);
        if (norm.Length == 0)
        {
            _listedAt.Clear();
            return;
        }
        foreach (var key in _listedAt.Keys.Where(key => key.Equals(norm, StringComparison.OrdinalIgnoreCase) || key.StartsWith(norm + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
            _listedAt.TryRemove(key, out _);
    }

    private void IndexCreatedParentsLocked(string vaultPath)
    {
        var anc = Parent(NativeVault.Normalize(vaultPath));
        while (anc.Length > 0)
        {
            if (!Index.Entries.TryGetValue(anc, out var knownAnc))
            {
                Index.Entries[anc] = new VaultEntry(anc, true, 0, DateTimeOffset.UtcNow);
            }
            else if (!string.Equals(knownAnc.Path, anc, StringComparison.Ordinal))
            {
                InvalidateListedDirectory(Parent(anc));
            }
            else if (!knownAnc.IsDirectory)
            {
                Index.Entries[anc] = new VaultEntry(anc, true, 0, DateTimeOffset.UtcNow);
            }
            anc = Parent(anc);
        }
    }

    private void OnRemoteDirectoryChanged(string? directory)
    {
        lock (_indexSync)
            InvalidateListedSubtreeLocked(directory);
    }

    private static VaultEntry ToEntry(NativeVault.Entry entry) =>
        new(entry.Path, entry.IsDirectory, entry.Size, new DateTimeOffset(entry.ModifiedUtc, TimeSpan.Zero), entry.Version, entry.ObjectId);

    public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => ListChildrenAsync(directory, now: false, cancellationToken);

    public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => ListChildrenAsync(directory, now: true, cancellationToken);

    private async Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, bool now, CancellationToken cancellationToken)
    {
        directory = NativeVault.Normalize(directory is "." ? "" : directory);
        if (now)
        {
            OnRemoteDirectoryChanged(directory);
            await vault.AskAgainAsync(directory, cancellationToken);
        }
        long epochBefore;
        lock (_indexSync) epochBefore = _mutationEpoch;
        string? dirId = null;
        if (directory.Length > 0)
        {
            dirId = await vault.DirectoryIdAsync(directory, cancellationToken);
            if (dirId is null)
            {
                // (not as written on this PC: perhaps as the vault writes it)
                var written = await AsWrittenAsync(directory, cancellationToken, refreshOnMiss: now);
                if (written is not null && now && !string.Equals(written, directory, StringComparison.Ordinal))
                    await vault.AskAgainAsync(written, cancellationToken);
                dirId = written is null ? null : await vault.DirectoryIdAsync(written, cancellationToken);
                if (written is null || dirId is null)
                {
                    lock (_indexSync)
                    {
                        if (_mutationEpoch == epochBefore)
                        {
                            foreach (var stale in Index.Entries.Keys.Where(path => path.Equals(directory, StringComparison.OrdinalIgnoreCase) || path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                                Index.Entries.TryRemove(stale, out _);
                        }
                        InvalidateListedSubtreeLocked(directory);
                    }
                    return [];
                }
                directory = written;
            }
        }
        var children = (await vault.ListAsync(directory, cancellationToken)).Select(ToEntry).ToList();
        var distinctByCase = children.DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var hasCaseCollision = distinctByCase.Count < children.Count;
        var found = children.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        lock (_indexSync)
        {
            if (_mutationEpoch == epochBefore)
            {
                InvalidateListedDirectory(directory);
                if (directory.Length > 0 && dirId is { Length: > 0 })
                {
                    if (Index.Entries.TryGetValue(directory, out var existingDir) && existingDir.IsDirectory && string.Equals(existingDir.Path, directory, StringComparison.Ordinal))
                        Index.Entries[directory] = existingDir with { ObjectId = dirId };
                    else
                        Index.Entries[directory] = new VaultEntry(directory, true, 0, DateTimeOffset.UtcNow, ObjectId: dirId);
                }
                foreach (var entry in distinctByCase) Index.Entries[entry.Path] = entry;
                foreach (var stale in Index.Entries.Keys.Where(path => Parent(path).Equals(directory, StringComparison.OrdinalIgnoreCase) && !found.Contains(path)).ToArray())
                    Index.Entries.TryRemove(stale, out _);
                if (!hasCaseCollision)
                    _listedAt[directory] = Environment.TickCount64;
            }
        }
        return children;
    }

    private static string Parent(string path)
    {
        var slash = path.LastIndexOf('/');
        return slash < 0 ? "" : path[..slash];
    }

    /// <summary>
    /// The path as the vault writes it, when it has it under another spelling (case): from what was last listed (no
    /// request), else by listing its folders from the top. null when the vault has no such item at all.
    /// </summary>
    private async Task<string?> AsWrittenAsync(string path, CancellationToken cancellationToken, bool refreshOnMiss = false)
    {
        path = NativeVault.Normalize(path);
        if (path.Length == 0) return "";
        var written = "";
        foreach (var part in path.Split('/'))
        {
            IReadOnlyList<NativeVault.Entry> siblings;
            try { siblings = await vault.ListAsync(written, cancellationToken).ConfigureAwait(false); }
            catch (DirectoryNotFoundException) { return null; }
            // (the name as written when it is there; else the one name that is the same but for its case)
            var match = siblings.FirstOrDefault(entry => entry.Name == part) ?? siblings.FirstOrDefault(entry => string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase));
            if (match is null && refreshOnMiss)
            {
                await vault.AskAgainAsync(written, cancellationToken).ConfigureAwait(false);
                try { siblings = await vault.ListAsync(written, cancellationToken).ConfigureAwait(false); }
                catch (DirectoryNotFoundException) { return null; }
                match = siblings.FirstOrDefault(entry => entry.Name == part) ?? siblings.FirstOrDefault(entry => string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase));
            }
            if (match is null) return null;
            written = match.Path;
        }
        return written;
    }

    /// <summary>Runs a read; when the vault has no file at the path as written, once more at the path as the vault writes it.</summary>
    private async Task<T> ReadAsWrittenAsync<T>(string vaultPath, Func<string, Task<T>> read, CancellationToken cancellationToken)
    {
        try { return await read(vaultPath); }
        catch (FileNotFoundException) when (!cancellationToken.IsCancellationRequested)
        {
            if (await AsWrittenAsync(vaultPath, cancellationToken) is not { } written || string.Equals(written, NativeVault.Normalize(vaultPath), StringComparison.Ordinal)) throw;
            return await read(written);
        }
    }

    public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) =>
        ReadAsWrittenAsync(vaultPath, async path => { await vault.ReadAsync(path, destination, cancellationToken); return 0; }, cancellationToken);

    public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) =>
        ReadAsWrittenAsync(vaultPath, path => vault.ReadRangeAsync(path, offset, destination, cancellationToken), cancellationToken);

    public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) =>
        OpenReadAsync(vaultPath, expectedSize, expectedVersion: null, cancellationToken);

    public async Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default)
    {
        var version = string.IsNullOrEmpty(expectedVersion) ? null : expectedVersion;
        var file = await ReadAsWrittenAsync(vaultPath, path => vault.OpenFileAsync(path, version, cancellationToken), cancellationToken);
        // The placeholder stands for a file of another size: dispose the opened file before failing.
        if (file.Length != expectedSize)
        {
            var path = file.Path;
            file.Dispose();
            throw new StorageFileChangedException(path);
        }
        return new VaultReadHandle((offset, destination, token) => vault.ReadAsync(file, offset, destination, token), file);
    }

    private bool IsListedFresh(string directory) =>
        _listedAt.TryGetValue(directory, out var listedAt) && Environment.TickCount64 - listedAt < ListedFreshMs;

    /// <summary>The path a write goes to: the item the vault has under this name in another spelling, when there is one (never a second item beside it).</summary>
    private async Task<string> ResolvePrefixAsync(string vaultPath, CancellationToken cancellationToken)
    {
        var path = NativeVault.Normalize(vaultPath);
        if (path.Length == 0) return "";
        var parts = path.Split('/');
        var resolved = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var candidate = resolved.Length == 0 ? part : resolved + "/" + part;
            bool fresh;
            bool hasCached;
            VaultEntry? cached = null;
            lock (_indexSync)
            {
                fresh = IsListedFresh(resolved);
                hasCached = fresh && Index.Entries.TryGetValue(candidate, out cached);
            }
            if (fresh)
            {
                if (hasCached && cached!.Path == candidate)
                {
                    resolved = cached.Path;
                    if (!cached.IsDirectory)
                        return i == parts.Length - 1 ? resolved : resolved + "/" + string.Join('/', parts[(i + 1)..]);
                    continue;
                }
                if (!hasCached)
                {
                    return resolved.Length == 0 ? path : resolved + "/" + string.Join('/', parts[i..]);
                }
            }
            IReadOnlyList<NativeVault.Entry> siblings;
            try { siblings = await vault.ListAsync(resolved, cancellationToken).ConfigureAwait(false); }
            catch (DirectoryNotFoundException)
            {
                return resolved.Length == 0 ? path : resolved + "/" + string.Join('/', parts[i..]);
            }
            var match = siblings.FirstOrDefault(entry => entry.Name == part)
                        ?? siblings.FirstOrDefault(entry => string.Equals(entry.Name, part, StringComparison.OrdinalIgnoreCase));
            if (match is null)
                return resolved.Length == 0 ? path : resolved + "/" + string.Join('/', parts[i..]);
            resolved = match.Path;
            if (!match.IsDirectory)
                return i == parts.Length - 1 ? resolved : resolved + "/" + string.Join('/', parts[(i + 1)..]);
        }
        return resolved;
    }

    /// <summary>Resolves destination parent folders case-insensitively while preserving the requested leaf name (allows case-only renames).</summary>
    private async Task<string> ResolveDestinationAsync(string vaultPath, CancellationToken cancellationToken)
    {
        var path = NativeVault.Normalize(vaultPath);
        var parent = Parent(path);
        if (parent.Length == 0) return path;
        var resolvedParent = await ResolvePrefixAsync(parent, cancellationToken).ConfigureAwait(false);
        return resolvedParent.Length == 0 ? path : resolvedParent + path[parent.Length..];
    }

    /// <summary>Finds an existing vault item live, falling back to case-insensitive vault resolution when the cache is cold or stale (P1-10b).</summary>
    private async Task<NativeVault.Entry?> FindExistingAsync(string vaultPath, CancellationToken cancellationToken)
    {
        var candidate = NativeVault.Normalize(vaultPath);
        if (await vault.FindNowAsync(candidate, cancellationToken).ConfigureAwait(false) is { } found) return found;
        if (await AsWrittenAsync(vaultPath, cancellationToken, refreshOnMiss: true).ConfigureAwait(false) is { } written &&
            !string.Equals(written, candidate, StringComparison.Ordinal))
            return await vault.FindNowAsync(written, cancellationToken).ConfigureAwait(false);
        return null;
    }

    public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) =>
        PutCoreAsync(vaultPath, plaintext, null, false, null, cancellationToken);

    public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) =>
        PutCoreAsync(vaultPath, plaintext, expected, expected is null, null, cancellationToken);

    public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) =>
        PutCoreAsync(vaultPath, plaintext, expected, expected is null, modifiedUtc, cancellationToken);

    public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) =>
        await PutCoreAsync(vaultPath, plaintext, expected, expected is null, modifiedUtc, cancellationToken).ConfigureAwait(false);

    public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken, string? expectedParentObjectId) =>
        await PutCoreAsync(vaultPath, plaintext, expected, expected is null, modifiedUtc, cancellationToken, expectedParentObjectId).ConfigureAwait(false);

    private async Task<VaultEntry> PutCoreAsync(string vaultPath, Stream plaintext, VaultEntry? expected, bool createOnly, DateTime? modifiedUtc, CancellationToken cancellationToken, string? expectedParentObjectId = null)
    {
        // Folders are made one at a time; the files themselves are written side by side.
        // When bound to expectedParentObjectId, never recreate a deleted/replaced parent directory silently.
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            vaultPath = await ResolvePrefixAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(expectedParentObjectId))
                await EnsureParentsAsync(vaultPath, cancellationToken).ConfigureAwait(false);
        }
        finally { _changeLock.Release(); }
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // (a file of this PC keeps its own time in the vault: Explorer's folder tells by it that the two are the same)
            var binding = new ChangeBinding(ParentId: expectedParentObjectId, ExpectedVersion: expected?.Revision, ExpectedObjectId: expected?.ObjectId);
            var entry = await vault.WriteConfirmedAsync(vaultPath, plaintext, binding, cancellationToken, modifiedUtc ?? SourceModifiedUtc(plaintext), createOnly: createOnly).ConfigureAwait(false)
                ?? throw new IOException("Upload content could not be confirmed.");
            var committed = ToEntry(entry);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                IndexCreatedParentsLocked(entry.Path);
                if (Index.Entries.TryGetValue(entry.Path, out var existingEntry)
                    && !string.Equals(existingEntry.Path, entry.Path, StringComparison.Ordinal))
                {
                    InvalidateListedDirectory(Parent(entry.Path));
                    Index.Entries.TryRemove(entry.Path, out _);
                }
                Index.Entries[entry.Path] = committed;
            }
            return committed;
        }
        finally { _writes.Release(); }
    }

    /// <summary>When the file of this PC that <paramref name="plaintext"/> reads was last written (null for another stream).</summary>
    internal static DateTime? SourceModifiedUtc(Stream plaintext)
    {
        while (plaintext is Upload.HashingReadStream hashing) plaintext = hashing.Inner;
        if (plaintext is not FileStream { Name: { Length: > 0 } name }) return null;
        try { return File.Exists(name) ? File.GetLastWriteTimeUtc(name) : null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    public async Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            vaultPath = await ResolvePrefixAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            await EnsureParentsAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            await vault.EnsureDirectoryAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            var dirId = await vault.DirectoryIdAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                IndexCreatedParentsLocked(vaultPath);
                if (Index.Entries.TryGetValue(vaultPath, out var existingEntry)
                    && !string.Equals(existingEntry.Path, vaultPath, StringComparison.Ordinal))
                {
                    InvalidateListedDirectory(Parent(vaultPath));
                    Index.Entries.TryRemove(vaultPath, out _);
                }
                Index.Entries[vaultPath] = new VaultEntry(vaultPath, true, 0, DateTimeOffset.UtcNow, ObjectId: dirId);
            }
        }
        finally { _changeLock.Release(); }
    }

    /// <summary>
    /// Creates missing parent folders, as writing into a mounted Cryptomator drive would; before one is made, the name
    /// is asked for as it is now (<see cref="NativeVault.EnsureDirectoryAsync"/>).
    /// </summary>
    private async Task EnsureParentsAsync(string vaultPath, CancellationToken cancellationToken)
    {
        var parent = Parent(NativeVault.Normalize(vaultPath));
        if (parent.Length == 0) return;
        await vault.EnsureDirectoryAsync(parent, cancellationToken).ConfigureAwait(false);
        lock (_indexSync)
        {
            ++_mutationEpoch;
            IndexCreatedParentsLocked(vaultPath);
        }
    }

    public async Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Asked now: what is remembered may come from a listing older than a move, and nothing would be deleted.
            var existed = false;
            if (await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                existed = true;
                vaultPath = existing.Path;
                await vault.DeleteAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            }
            vaultPath = NativeVault.Normalize(vaultPath);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                if (existed)
                {
                    foreach (var entry in Index.Entries.Values.Where(e => e.Path.Equals(vaultPath, StringComparison.Ordinal) || e.Path.StartsWith(vaultPath + "/", StringComparison.Ordinal)).ToArray())
                        Index.Entries.TryRemove(entry.Path, out _);
                }
                else
                {
                    foreach (var key in Index.Entries.Keys.Where(key => key.Equals(vaultPath, StringComparison.OrdinalIgnoreCase) || key.StartsWith(vaultPath + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                        Index.Entries.TryRemove(key, out _);
                }
                InvalidateListedSubtreeLocked(vaultPath);
                InvalidateListedDirectory(Parent(vaultPath));
            }
        }
        finally { _changeLock.Release(); }
    }

    public async Task<bool> DeleteDirectoryFromSyncRootAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var existing = await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            if (existing is null)
            {
                var normalizedMissing = NativeVault.Normalize(vaultPath);
                lock (_indexSync)
                {
                    ++_mutationEpoch;
                    foreach (var key in Index.Entries.Keys.Where(key => key.Equals(normalizedMissing, StringComparison.OrdinalIgnoreCase) || key.StartsWith(normalizedMissing + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                        Index.Entries.TryRemove(key, out _);
                    InvalidateListedSubtreeLocked(normalizedMissing);
                    InvalidateListedDirectory(Parent(normalizedMissing));
                }
                return true;
            }
            if (!existing.IsDirectory)
            {
                var normalizedFile = NativeVault.Normalize(existing.Path);
                lock (_indexSync)
                    InvalidateListedDirectory(Parent(normalizedFile));
                return false;
            }
            bool deleted;
            try
            {
                deleted = await vault.DeleteEmptyDirectoryAsync(existing.Path, cancellationToken: cancellationToken).ConfigureAwait(false);
            }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
            {
                deleted = true;
            }
            if (!deleted)
            {
                var normalizedPath = NativeVault.Normalize(existing.Path);
                lock (_indexSync)
                    InvalidateListedDirectory(Parent(normalizedPath));
                return false;
            }
            var normalized = NativeVault.Normalize(existing.Path);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                foreach (var entry in Index.Entries.Values.Where(e => e.Path.Equals(normalized, StringComparison.Ordinal) || e.Path.StartsWith(normalized + "/", StringComparison.Ordinal)).ToArray())
                    Index.Entries.TryRemove(entry.Path, out _);
                InvalidateListedSubtreeLocked(normalized);
                InvalidateListedDirectory(Parent(normalized));
            }
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        DeleteEmptyDirectoryAsync(vaultPath, expectedObjectId: null, cancellationToken);

    public async Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, string? expectedObjectId, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is not { IsDirectory: true } existing)
                return false;
            var deleted = await vault.DeleteEmptyDirectoryAsync(existing.Path, expectedDirectoryId: expectedObjectId, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (deleted)
            {
                var normalized = NativeVault.Normalize(existing.Path);
                lock (_indexSync)
                {
                    ++_mutationEpoch;
                    if (Index.Entries.TryGetValue(normalized, out var idxEntry)
                        && idxEntry.Path.Equals(normalized, StringComparison.Ordinal))
                        Index.Entries.TryRemove(normalized, out _);
                    InvalidateListedSubtreeLocked(normalized);
                    InvalidateListedDirectory(Parent(normalized));
                }
            }
            return deleted;
        }
        finally { _changeLock.Release(); }
    }

    public Task<string?> DirectoryObjectIdAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        vault.DirectoryIdAsync(vaultPath, cancellationToken);

    public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) =>
        DeleteVersionAsync(vaultPath, expectedVersion, expectedObjectId: null, cancellationToken);

    public async Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // (asked now: gone already is what was asked for)
            var existed = false;
            if (await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                existed = true;
                vaultPath = existing.Path;
                if (!string.IsNullOrEmpty(expectedObjectId) && !string.Equals(existing.ObjectId, expectedObjectId, StringComparison.Ordinal))
                {
                    var normalizedMismatch = NativeVault.Normalize(vaultPath);
                    lock (_indexSync) InvalidateListedDirectory(Parent(normalizedMismatch));
                    return false;
                }
                // The storage compares the version (and object id when given) with the object it finds at the path itself.
                try { await vault.DeleteAsync(vaultPath, expectedVersion, expectedObjectId, cancellationToken).ConfigureAwait(false); }
                catch (StorageConflictException) { return false; }
            }
            vaultPath = NativeVault.Normalize(vaultPath);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                if (!existed || (Index.Entries.TryGetValue(vaultPath, out var idxEntry) && idxEntry.Path.Equals(vaultPath, StringComparison.Ordinal)))
                    Index.Entries.TryRemove(vaultPath, out _);
                InvalidateListedDirectory(Parent(vaultPath));
            }
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(oldPath, newPath, expectedVersion: null, expectedSourceObjectId: null, expectedSourceVersion: null, cancellationToken);

    public Task<bool> MoveAsync(string oldPath, string newPath, string? expectedSourceObjectId, string? expectedSourceVersion, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(oldPath, newPath, expectedVersion: null, expectedSourceObjectId, expectedSourceVersion, cancellationToken);

    public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(source, target, expectedVersion, expectedSourceObjectId: null, expectedSourceVersion: null, cancellationToken);

    public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, string? expectedSourceObjectId, string? expectedSourceVersion, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(source, target, expectedVersion, expectedSourceObjectId, expectedSourceVersion, cancellationToken);

    private async Task<bool> MoveCoreAsync(string oldPath, string newPath, string? expectedVersion, string? expectedSourceObjectId, string? expectedSourceVersion, CancellationToken cancellationToken)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var origOldPath = oldPath;
            var candidateOld = NativeVault.Normalize(oldPath);
            var candidateNew = NativeVault.Normalize(newPath);
            var isCaseOnlyRequest = string.Equals(candidateOld, candidateNew, StringComparison.OrdinalIgnoreCase);
            NativeVault.Entry? existing;
            if (expectedVersion is null && !isCaseOnlyRequest && expectedSourceVersion is null)
            {
                var cached = await vault.FindAsync(candidateOld, cancellationToken).ConfigureAwait(false);
                existing = cached is not null && (string.IsNullOrEmpty(expectedSourceObjectId) || string.Equals(cached.ObjectId, expectedSourceObjectId, StringComparison.Ordinal))
                    ? cached
                    : await FindExistingAsync(oldPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                existing = await FindExistingAsync(oldPath, cancellationToken).ConfigureAwait(false);
            }
            if (existing is null)
            {
                lock (_indexSync)
                {
                    ++_mutationEpoch;
                    foreach (var key in Index.Entries.Keys.Where(k => k.Equals(candidateOld, StringComparison.OrdinalIgnoreCase) || k.StartsWith(candidateOld + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                        Index.Entries.TryRemove(key, out _);
                    InvalidateListedSubtreeLocked(candidateOld);
                    InvalidateListedDirectory(Parent(candidateOld));
                }
                return false;
            }
            if (existing.IsDirectory)
            {
                if (expectedSourceObjectId is { Length: > 0 })
                {
                    var liveDirId = await vault.DirectoryIdAsync(existing.Path, cancellationToken).ConfigureAwait(false);
                    if (!string.Equals(liveDirId, expectedSourceObjectId, StringComparison.Ordinal))
                    {
                        var normalizedMismatch = NativeVault.Normalize(existing.Path);
                        lock (_indexSync)
                        {
                            InvalidateListedSubtreeLocked(normalizedMismatch);
                            InvalidateListedDirectory(Parent(normalizedMismatch));
                        }
                        return false;
                    }
                }
            }
            else
            {
                if ((expectedSourceObjectId is { Length: > 0 } && !string.Equals(existing.ObjectId, expectedSourceObjectId, StringComparison.Ordinal))
                    || (expectedSourceVersion is { Length: > 0 } && !string.Equals(existing.Version, expectedSourceVersion, StringComparison.Ordinal)))
                {
                    var normalizedMismatch = NativeVault.Normalize(existing.Path);
                    lock (_indexSync)
                        InvalidateListedDirectory(Parent(normalizedMismatch));
                    return false;
                }
            }
            oldPath = existing.Path;
            var initialOldPath = NativeVault.Normalize(oldPath);
            newPath = await ResolveDestinationAsync(newPath, cancellationToken).ConfigureAwait(false);
            if (string.Equals(oldPath, newPath, StringComparison.Ordinal))
            {
                var canonical = NativeVault.Normalize(newPath);
                lock (_indexSync)
                {
                    ++_mutationEpoch;
                    IndexCreatedParentsLocked(canonical);
                    var hasPrevIdx = Index.Entries.TryGetValue(canonical, out var prevIdx);
                    var hadMismatchedSpelling = !string.Equals(candidateOld, canonical, StringComparison.Ordinal)
                        || (hasPrevIdx && !string.Equals(prevIdx!.Path, canonical, StringComparison.Ordinal));
                    if (hadMismatchedSpelling)
                    {
                        InvalidateListedDirectory(Parent(candidateOld));
                        InvalidateListedDirectory(Parent(canonical));
                        if (existing.IsDirectory)
                        {
                            var oldPrefix1 = !string.Equals(candidateOld, canonical, StringComparison.Ordinal) ? candidateOld + "/" : null;
                            var oldPrefix2 = hasPrevIdx && !string.Equals(prevIdx!.Path, canonical, StringComparison.Ordinal) ? prevIdx!.Path + "/" : null;
                            foreach (var stale in Index.Entries.Values.Where(e =>
                                (oldPrefix1 is not null && e.Path.StartsWith(oldPrefix1, StringComparison.Ordinal))
                                || (oldPrefix2 is not null && e.Path.StartsWith(oldPrefix2, StringComparison.Ordinal))).ToArray())
                            {
                                Index.Entries.TryRemove(stale.Path, out _);
                            }
                            InvalidateListedSubtreeLocked(candidateOld);
                        }
                    }
                    Index.Entries.TryRemove(canonical, out _);
                    Index.Entries[canonical] = existing.IsDirectory
                        ? new VaultEntry(canonical, true, 0, new DateTimeOffset(existing.ModifiedUtc, TimeSpan.Zero))
                        : ToEntry(existing);
                }
                return true;
            }
            await EnsureParentsAsync(newPath, cancellationToken).ConfigureAwait(false);
            if (expectedVersion is null)
            {
                var sourceBinding = (expectedSourceObjectId is { Length: > 0 } || (!existing.IsDirectory && expectedSourceVersion is { Length: > 0 }))
                    ? new ChangeBinding(ExpectedVersion: existing.IsDirectory ? null : expectedSourceVersion, ExpectedObjectId: expectedSourceObjectId)
                    : ChangeBinding.None;
                try
                {
                    await vault.MoveAsync(oldPath, newPath, sourceBinding, cancellationToken).ConfigureAwait(false);
                }
                catch (StorageConflictException)
                {
                    var normalizedOld = NativeVault.Normalize(oldPath);
                    lock (_indexSync)
                    {
                        InvalidateListedDirectory(Parent(normalizedOld));
                        if (existing.IsDirectory) InvalidateListedSubtreeLocked(normalizedOld);
                    }
                    return false;
                }
                catch (Exception error) when (error is FileNotFoundException or StorageItemGoneException or Google.DriveApiException { StatusCode: System.Net.HttpStatusCode.NotFound })
                {
                    var liveExisting = await FindExistingAsync(origOldPath, cancellationToken).ConfigureAwait(false);
                    if (liveExisting is null)
                    {
                        var normalizedOld = NativeVault.Normalize(oldPath);
                        lock (_indexSync)
                        {
                            ++_mutationEpoch;
                            foreach (var key in Index.Entries.Keys.Where(k =>
                                k.Equals(candidateOld, StringComparison.OrdinalIgnoreCase)
                                || k.StartsWith(candidateOld + "/", StringComparison.OrdinalIgnoreCase)
                                || k.Equals(normalizedOld, StringComparison.OrdinalIgnoreCase)
                                || k.StartsWith(normalizedOld + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                                Index.Entries.TryRemove(key, out _);
                            InvalidateListedSubtreeLocked(candidateOld);
                            if (!string.Equals(normalizedOld, candidateOld, StringComparison.OrdinalIgnoreCase))
                                InvalidateListedSubtreeLocked(normalizedOld);
                            InvalidateListedDirectory(Parent(candidateOld));
                            InvalidateListedDirectory(Parent(normalizedOld));
                        }
                        return false;
                    }
                    if (!string.Equals(liveExisting.Path, oldPath, StringComparison.Ordinal)
                        && (existing.IsDirectory || liveExisting.IsDirectory || existing.ObjectId is null || !string.Equals(liveExisting.ObjectId, existing.ObjectId, StringComparison.Ordinal)))
                    {
                        var normalizedOld = NativeVault.Normalize(oldPath);
                        lock (_indexSync)
                        {
                            ++_mutationEpoch;
                            foreach (var entry in Index.Entries.Values.Where(e => e.Path.Equals(normalizedOld, StringComparison.Ordinal) || e.Path.StartsWith(normalizedOld + "/", StringComparison.Ordinal)).ToArray())
                                Index.Entries.TryRemove(entry.Path, out _);
                            foreach (var key in _listedAt.Keys.Where(k => k.Equals(normalizedOld, StringComparison.Ordinal) || k.StartsWith(normalizedOld + "/", StringComparison.Ordinal)).ToArray())
                                _listedAt.TryRemove(key, out _);
                            InvalidateListedDirectory(Parent(normalizedOld));
                        }
                        return false;
                    }
                    oldPath = liveExisting.Path;
                    existing = liveExisting;
                    if (!string.Equals(oldPath, newPath, StringComparison.Ordinal))
                    {
                        try { await vault.MoveAsync(oldPath, newPath, sourceBinding, cancellationToken).ConfigureAwait(false); }
                        catch (StorageConflictException)
                        {
                            var normalizedOld = NativeVault.Normalize(oldPath);
                            lock (_indexSync)
                            {
                                InvalidateListedDirectory(Parent(normalizedOld));
                                if (existing.IsDirectory) InvalidateListedSubtreeLocked(normalizedOld);
                            }
                            return false;
                        }
                    }
                }
            }
            else
            {
                if (await FindExistingAsync(newPath, cancellationToken).ConfigureAwait(false) is not { IsDirectory: false } target) return false;
                try { await vault.ReplaceAsync(oldPath, newPath, move: true, expectedVersion, cancellationToken: cancellationToken, existingPath: target.Path, expectedSourceObjectId: expectedSourceObjectId, expectedSourceVersion: expectedSourceVersion).ConfigureAwait(false); }
                catch (StorageConflictException) { return false; }
                lock (_indexSync)
                {
                    ++_mutationEpoch;
                    if (Index.Entries.TryGetValue(target.Path, out var targetIdx)
                        && targetIdx.Path.Equals(target.Path, StringComparison.Ordinal))
                        Index.Entries.TryRemove(target.Path, out _);
                }
            }
            oldPath = NativeVault.Normalize(oldPath);
            newPath = NativeVault.Normalize(newPath);
            NativeVault.Entry? exactMoved = null;
            if (!existing.IsDirectory)
            {
                try { exactMoved = await vault.FindAsync(newPath, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { exactMoved = null; }
            }
            lock (_indexSync)
            {
                ++_mutationEpoch;
                IndexCreatedParentsLocked(newPath);
                if (!string.Equals(initialOldPath, oldPath, StringComparison.Ordinal))
                {
                    if (Index.Entries.TryGetValue(initialOldPath, out var staleInitial)
                        && staleInitial.Path.Equals(initialOldPath, StringComparison.Ordinal)
                        && (existing.ObjectId is null || string.Equals(staleInitial.ObjectId, existing.ObjectId, StringComparison.Ordinal)))
                    {
                        Index.Entries.TryRemove(initialOldPath, out _);
                    }
                    InvalidateListedDirectory(Parent(initialOldPath));
                }
                var hadCaseSiblingAtOld = Index.Entries.TryGetValue(oldPath, out var existingOldIdx)
                    && !existingOldIdx.Path.Equals(oldPath, StringComparison.Ordinal);
                var hadCaseSiblingAtNew = Index.Entries.TryGetValue(newPath, out var existingNewIdx)
                    && !existingNewIdx.Path.Equals(newPath, StringComparison.Ordinal);
                foreach (var entry in Index.Entries.Values.Where(e => e.Path.Equals(oldPath, StringComparison.Ordinal) || e.Path.StartsWith(oldPath + "/", StringComparison.Ordinal)).ToArray())
                {
                    Index.Entries.TryRemove(entry.Path, out _);
                    var movedPath = newPath + entry.Path[oldPath.Length..];
                    Index.Entries.TryRemove(movedPath, out _);
                    Index.Entries[movedPath] = entry with { Path = movedPath };
                }
                Index.Entries.TryRemove(newPath, out _);
                if (exactMoved is not null)
                    Index.Entries[newPath] = ToEntry(exactMoved);
                else if (existing.IsDirectory)
                    Index.Entries[newPath] = new VaultEntry(newPath, true, 0, new DateTimeOffset(existing.ModifiedUtc, TimeSpan.Zero));
                else
                {
                    Index.Entries[newPath] = ToEntry(existing) with { Path = newPath };
                    InvalidateListedDirectory(Parent(newPath));
                }
                foreach (var key in _listedAt.Keys.Where(key => key.Equals(oldPath, StringComparison.Ordinal) || key.StartsWith(oldPath + "/", StringComparison.Ordinal)).ToArray())
                {
                    if (_listedAt.TryRemove(key, out var listedAt))
                    {
                        var movedKey = newPath + key[oldPath.Length..];
                        _listedAt[movedKey] = listedAt;
                    }
                }
                if (hadCaseSiblingAtOld)
                {
                    InvalidateListedDirectory(Parent(oldPath));
                    InvalidateListedDirectory(Parent(newPath));
                }
                else if (hadCaseSiblingAtNew)
                {
                    InvalidateListedDirectory(Parent(newPath));
                }
            }
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public async Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await FindExistingAsync(sourcePath, cancellationToken).ConfigureAwait(false) is not { } existing) return false;
            sourcePath = existing.Path;
            destinationPath = await ResolveDestinationAsync(destinationPath, cancellationToken).ConfigureAwait(false);
            await EnsureParentsAsync(destinationPath, cancellationToken).ConfigureAwait(false);
            await vault.CopyAsync(sourcePath, destinationPath, cancellationToken).ConfigureAwait(false);
            lock (_indexSync)
            {
                ++_mutationEpoch;
                IndexCreatedParentsLocked(destinationPath);
                InvalidateListedDirectory(Parent(destinationPath));
                InvalidateListedSubtreeLocked(destinationPath);
            }
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public async Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { IsDirectory: false } entry ? ToEntry(entry) : null;

    public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) =>
        SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId: null, cancellationToken);

    public async Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default)
    {
        var candidate = NativeVault.Normalize(vaultPath);
        var hasExpectedObj = !string.IsNullOrEmpty(expectedObjectId);
        NativeVault.Entry? existing = null;
        string? targetPath = null;
        var usedCachedLookup = false;
        long epochBefore = 0;
        bool hadExact = false;
        VaultEntry? beforeEntry = null;
        lock (_indexSync)
        {
            if (Index.Entries.TryGetValue(candidate, out var indexed)
                && indexed.Path == candidate
                && !indexed.IsDirectory
                && (string.IsNullOrEmpty(expectedVersion) || string.Equals(indexed.Revision, expectedVersion, StringComparison.Ordinal))
                && (!hasExpectedObj || (indexed.ObjectId is not null && string.Equals(indexed.ObjectId, expectedObjectId, StringComparison.Ordinal))))
            {
                targetPath = indexed.Path;
                usedCachedLookup = true;
                epochBefore = _mutationEpoch;
                hadExact = true;
                beforeEntry = indexed;
            }
        }
        if (targetPath is null)
        {
            existing = await vault.FindAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (existing is null
                || existing.IsDirectory
                || (!string.IsNullOrEmpty(expectedVersion) && !string.Equals(existing.Version, expectedVersion, StringComparison.Ordinal))
                || (hasExpectedObj && (existing.ObjectId is null || !string.Equals(existing.ObjectId, expectedObjectId, StringComparison.Ordinal))))
            {
                existing = await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                usedCachedLookup = true;
            }
            if (existing is not { IsDirectory: false })
                throw new FileNotFoundException("File not found.", vaultPath);
            if (hasExpectedObj && existing.ObjectId is not null && !string.Equals(existing.ObjectId, expectedObjectId, StringComparison.Ordinal))
            {
                if (!string.Equals(existing.Path, candidate, StringComparison.Ordinal))
                    throw new FileNotFoundException("File not found.", vaultPath);
                throw new StorageConflictException(existing.Path, "another item");
            }
            if (!string.IsNullOrEmpty(expectedVersion) && !string.Equals(existing.Version, expectedVersion, StringComparison.Ordinal))
                throw new StorageConflictException(existing.Path, "changed");
            targetPath = existing.Path;
            lock (_indexSync)
            {
                epochBefore = _mutationEpoch;
                hadExact = Index.Entries.TryGetValue(targetPath, out beforeEntry) && beforeEntry.Path == targetPath;
            }
        }
        NativeVault.Entry? updated;
        try
        {
            updated = await vault.SetModifiedTimeAsync(targetPath, modifiedUtc, expectedVersion, cancellationToken, expectedObjectId).ConfigureAwait(false);
        }
        catch (Exception error) when (usedCachedLookup && error is FileNotFoundException or StorageItemGoneException)
        {
            lock (_indexSync)
            {
                if (Index.Entries.TryGetValue(targetPath, out var staleIdx)
                    && string.Equals(staleIdx.Path, targetPath, StringComparison.Ordinal))
                {
                    ++_mutationEpoch;
                    Index.Entries.TryRemove(targetPath, out _);
                    InvalidateListedDirectory(Parent(targetPath));
                }
            }
            var live = await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            if (live is not { IsDirectory: false })
                throw new FileNotFoundException("File not found.", vaultPath);
            var effectiveExpectedObjId = hasExpectedObj ? expectedObjectId : (hadExact ? beforeEntry?.ObjectId : existing?.ObjectId);
            if (!string.IsNullOrEmpty(effectiveExpectedObjId)
                && live.ObjectId is not null
                && !string.Equals(live.ObjectId, effectiveExpectedObjId, StringComparison.Ordinal))
            {
                if (!string.Equals(live.Path, targetPath, StringComparison.Ordinal))
                    throw new FileNotFoundException("File not found.", vaultPath);
                throw new StorageConflictException(live.Path, "another item");
            }
            if (!string.IsNullOrEmpty(expectedVersion)
                && !string.Equals(live.Version, expectedVersion, StringComparison.Ordinal))
            {
                throw new StorageConflictException(live.Path, "changed");
            }
            targetPath = live.Path;
            lock (_indexSync)
            {
                epochBefore = _mutationEpoch;
                hadExact = Index.Entries.TryGetValue(targetPath, out beforeEntry) && beforeEntry.Path == targetPath;
            }
            updated = await vault.SetModifiedTimeAsync(targetPath, modifiedUtc, expectedVersion, cancellationToken, expectedObjectId).ConfigureAwait(false);
        }
        if (updated is null) return null;
        var entry = ToEntry(updated);
        lock (_indexSync)
        {
            if (_mutationEpoch == epochBefore
                || (Index.Entries.TryGetValue(entry.Path, out var current)
                    && current.Path == entry.Path
                    && !current.IsDirectory
                    && ((current.ObjectId is not null && entry.ObjectId is not null && current.ObjectId == entry.ObjectId && current.Revision == entry.Revision)
                        || (hadExact && current == beforeEntry))))
            {
                ++_mutationEpoch;
                if (Index.Entries.TryGetValue(entry.Path, out var existingEntry)
                    && !string.Equals(existingEntry.Path, entry.Path, StringComparison.Ordinal))
                {
                    InvalidateListedDirectory(Parent(entry.Path));
                    Index.Entries.TryRemove(entry.Path, out _);
                }
                Index.Entries[entry.Path] = entry;
            }
        }
        return entry;
    }

    public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) =>
        vault.CanWriteAsync(cancellationToken);

    public void DropIdleReadAhead() => vault.DropIdleReadAhead();

    public async Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default)
    {
        var changed = await vault.ChangedDirectoriesAsync(cancellationToken).ConfigureAwait(false);
        lock (_indexSync)
        {
            if (changed is null) InvalidateListedSubtreeLocked(null);
            else foreach (var dir in changed) InvalidateListedSubtreeLocked(dir);
        }
        return changed;
    }

    public ValueTask DisposeAsync()
    {
        vault.RemoteDirectoryChanged -= OnRemoteDirectoryChanged;
        // (the locks are left to the garbage collector: a change still under way releases them when it ends, and must
        // not fail on a lock that was thrown away under it)
        vault.Dispose();
        return ValueTask.CompletedTask;
    }
}
