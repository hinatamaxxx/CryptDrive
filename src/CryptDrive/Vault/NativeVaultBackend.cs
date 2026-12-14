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
public sealed class NativeVaultBackend(NativeVault vault) : IVaultBackend
{
    private readonly SemaphoreSlim _changeLock = new(1, 1);
    /// <summary>Files written at once (each waits for its upload when the vault is in Google Drive).</summary>
    private readonly SemaphoreSlim _writes = new(8, 8);

    public VaultIndex Index { get; } = new();
    public NativeVault Vault => vault;

    private static VaultEntry ToEntry(NativeVault.Entry entry) =>
        new(entry.Path, entry.IsDirectory, entry.Size, new DateTimeOffset(entry.ModifiedUtc, TimeSpan.Zero), entry.Version, entry.ObjectId);

    public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => ListChildrenAsync(directory, now: false, cancellationToken);

    public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => ListChildrenAsync(directory, now: true, cancellationToken);

    private async Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, bool now, CancellationToken cancellationToken)
    {
        directory = NativeVault.Normalize(directory is "." ? "" : directory);
        if (now) await vault.AskAgainAsync(directory, cancellationToken);
        if (directory.Length > 0 && await vault.DirectoryIdAsync(directory, cancellationToken) is null)
        {
            // (not as written on this PC: perhaps as the vault writes it)
            var written = await AsWrittenAsync(directory, cancellationToken, refreshOnMiss: now);
            if (written is not null && now && !string.Equals(written, directory, StringComparison.Ordinal))
                await vault.AskAgainAsync(written, cancellationToken);
            if (written is null || await vault.DirectoryIdAsync(written, cancellationToken) is null)
            {
                foreach (var stale in Index.Entries.Keys.Where(path => path.Equals(directory, StringComparison.OrdinalIgnoreCase) || path.StartsWith(directory + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                    Index.Entries.TryRemove(stale, out _);
                return [];
            }
            directory = written;
        }
        var children = (await vault.ListAsync(directory, cancellationToken)).Select(ToEntry).ToList();
        foreach (var entry in children.DistinctBy(entry => entry.Path, StringComparer.OrdinalIgnoreCase)) Index.Entries[entry.Path] = entry;
        var found = children.Select(entry => entry.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in Index.Entries.Keys.Where(path => Parent(path).Equals(directory, StringComparison.OrdinalIgnoreCase) && !found.Contains(path)).ToArray())
            Index.Entries.TryRemove(stale, out _);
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

    public async Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default)
    {
        var file = await ReadAsWrittenAsync(vaultPath, path => vault.OpenFileAsync(path, cancellationToken), cancellationToken);
        // The placeholder stands for a file of another size: dispose the opened file before failing.
        if (file.Length != expectedSize)
        {
            var path = file.Path;
            file.Dispose();
            throw new StorageFileChangedException(path);
        }
        return new VaultReadHandle((offset, destination, token) => vault.ReadAsync(file, offset, destination, token), file);
    }

    /// <summary>The path a write goes to: the item the vault has under this name in another spelling, when there is one (never a second item beside it).</summary>
    private async Task<string> ResolvePrefixAsync(string vaultPath, CancellationToken cancellationToken)
    {
        var path = NativeVault.Normalize(vaultPath);
        if (path.Length == 0) return "";
        if (Index.Entries.TryGetValue(path, out var known) && known.Path == path) return path;
        var parts = path.Split('/');
        var resolved = "";
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var candidate = resolved.Length == 0 ? part : resolved + "/" + part;
            if (Index.Entries.TryGetValue(candidate, out var cached) && cached.Path == candidate)
            {
                resolved = cached.Path;
                continue;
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
        PutCoreAsync(vaultPath, plaintext, null, false, cancellationToken);

    public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) =>
        PutCoreAsync(vaultPath, plaintext, expected, expected is null, cancellationToken);

    private async Task PutCoreAsync(string vaultPath, Stream plaintext, VaultEntry? expected, bool createOnly, CancellationToken cancellationToken)
    {
        // Folders are made one at a time; the files themselves are written side by side.
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            vaultPath = await ResolvePrefixAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            await EnsureParentsAsync(vaultPath, cancellationToken).ConfigureAwait(false);
        }
        finally { _changeLock.Release(); }
        await _writes.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // (a file of this PC keeps its own time in the vault: Explorer's folder tells by it that the two are the same)
            var binding = new ChangeBinding(ExpectedVersion: expected?.Revision, ExpectedObjectId: expected?.ObjectId);
            var entry = await vault.WriteConfirmedAsync(vaultPath, plaintext, binding, cancellationToken, SourceModifiedUtc(plaintext), createOnly: createOnly).ConfigureAwait(false)
                ?? throw new IOException("Upload content could not be confirmed.");
            Index.Entries[entry.Path] = ToEntry(entry);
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
            Index.Entries[vaultPath] = new VaultEntry(vaultPath, true, 0, DateTimeOffset.UtcNow);
        }
        finally { _changeLock.Release(); }
    }

    /// <summary>
    /// Creates missing parent folders, as writing into a mounted Cryptomator drive would; before one is made, the name
    /// is asked for as it is now (<see cref="NativeVault.EnsureDirectoryAsync"/>).
    /// </summary>
    private Task EnsureParentsAsync(string vaultPath, CancellationToken cancellationToken) =>
        vault.EnsureDirectoryAsync(Parent(NativeVault.Normalize(vaultPath)), cancellationToken);

    public async Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Asked now: what is remembered may come from a listing older than a move, and nothing would be deleted.
            if (await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                vaultPath = existing.Path;
                await vault.DeleteAsync(vaultPath, cancellationToken).ConfigureAwait(false);
            }
            vaultPath = NativeVault.Normalize(vaultPath);
            foreach (var key in Index.Entries.Keys.Where(key => key.Equals(vaultPath, StringComparison.OrdinalIgnoreCase) || key.StartsWith(vaultPath + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
                Index.Entries.TryRemove(key, out _);
        }
        finally { _changeLock.Release(); }
    }

    public async Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // (asked now: gone already is what was asked for)
            if (await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { } existing)
            {
                vaultPath = existing.Path;
                // The storage compares the version with the object it finds at the path itself (never an id remembered).
                try { await vault.DeleteAsync(vaultPath, expectedVersion, cancellationToken).ConfigureAwait(false); }
                catch (StorageConflictException) { return false; }
            }
            vaultPath = NativeVault.Normalize(vaultPath);
            Index.Entries.TryRemove(vaultPath, out _);
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(oldPath, newPath, null, cancellationToken);

    public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) =>
        MoveCoreAsync(source, target, expectedVersion, cancellationToken);

    private async Task<bool> MoveCoreAsync(string oldPath, string newPath, string? expectedVersion, CancellationToken cancellationToken)
    {
        await _changeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (await FindExistingAsync(oldPath, cancellationToken).ConfigureAwait(false) is not { } existing) return false;
            oldPath = existing.Path;
            newPath = await ResolveDestinationAsync(newPath, cancellationToken).ConfigureAwait(false);
            await EnsureParentsAsync(newPath, cancellationToken).ConfigureAwait(false);
            if (expectedVersion is null)
                await vault.MoveAsync(oldPath, newPath, cancellationToken).ConfigureAwait(false);
            else
            {
                if (await FindExistingAsync(newPath, cancellationToken).ConfigureAwait(false) is not { IsDirectory: false } target) return false;
                try { await vault.ReplaceAsync(oldPath, newPath, move: true, expectedVersion, cancellationToken: cancellationToken, existingPath: target.Path).ConfigureAwait(false); }
                catch (StorageConflictException) { return false; }
                Index.Entries.TryRemove(newPath, out _);
            }
            oldPath = NativeVault.Normalize(oldPath);
            newPath = NativeVault.Normalize(newPath);
            foreach (var entry in Index.Entries.Values.Where(e => e.Path.Equals(oldPath, StringComparison.OrdinalIgnoreCase) || e.Path.StartsWith(oldPath + "/", StringComparison.OrdinalIgnoreCase)).ToArray())
            {
                Index.Entries.TryRemove(entry.Path, out _);
                var movedPath = newPath + entry.Path[oldPath.Length..];
                Index.Entries[movedPath] = entry with { Path = movedPath };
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
            return true;
        }
        finally { _changeLock.Release(); }
    }

    public async Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        await FindExistingAsync(vaultPath, cancellationToken).ConfigureAwait(false) is { IsDirectory: false } entry ? ToEntry(entry) : null;

    public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => vault.ChangedDirectoriesAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        // (the locks are left to the garbage collector: a change still under way releases them when it ends, and must
        // not fail on a lock that was thrown away under it)
        vault.Dispose();
        return ValueTask.CompletedTask;
    }
}
