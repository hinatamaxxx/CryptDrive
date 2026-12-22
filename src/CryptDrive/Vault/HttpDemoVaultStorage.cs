using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;
#if !STORE_BUILD
using System.Diagnostics;
using System.Net.Sockets;
#endif

namespace CryptDrive.Vault;

/// <summary>
/// Read-only remote Cryptomator Format 8 storage backed by static files hosted over HTTP(S) (GitHub Pages
/// <c>docs/demo-vault/&lt;lang&gt;/</c>) with a pure local Cryptomator ciphertext mirror under
/// <c>%LOCALAPPDATA%\CryptDrive\demo-vault\&lt;lang&gt;\</c>. Discovers encrypted relative paths dynamically from
/// <c>manifest.json</c> (zero hardcoded plaintext names in C#), validates the manifest SHA-256 fingerprint to
/// automatically purge stale downloads when GitHub updates, prefetches vault metadata and <c>"prefetch": true</c>
/// files for mixed <c>✓</c>/<c>☁</c> out-of-the-box UX, serves cached <c>.c9r</c> files directly from disk, and
/// streams un-cached files over <see cref="HttpClient"/> with write-through caching and real network progress.
/// </summary>
internal sealed class HttpDemoVaultStorage(string location, string requestedLanguage) : IVaultStorage
{
    internal sealed record ManifestDocument(
        [property: JsonPropertyName("files")] IReadOnlyList<ManifestFile>? Files);

    internal sealed record ManifestFile(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("size")] long Size,
        [property: JsonPropertyName("mtimeUtc")] DateTime MtimeUtc,
        [property: JsonPropertyName("prefetch"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool Prefetch = false);

    private sealed record ManifestSnapshot(
        Uri LangBaseUri,
        string ResolvedLanguage,
        bool IsLoopback,
        string Fingerprint,
        HashSet<string> PrefetchPaths,
        Dictionary<string, StorageEntry> Entries,
        Dictionary<string, IReadOnlyList<StorageEntry>> Children);

    private const int SmallFileLimit = 64 * 1024;
    private const int MaxSmallFileCache = 2048;
    private const int StreamChunkSize = 64 * 1024;
    private const double LoopbackPaceBytesPerSecond = 3.0 * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private static readonly HttpClient SharedHttp = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            ConnectTimeout = TimeSpan.FromSeconds(15),
            AutomaticDecompression = DecompressionMethods.None
        };
        var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(60) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("CryptDrive/1.0");
        return client;
    }

    private readonly SemaphoreSlim _manifestGate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte[]> _smallFiles = new(StringComparer.Ordinal);
    private volatile ManifestSnapshot? _manifest;

    public string Location { get; } = location;
    public string RequestedLanguage { get; } = string.IsNullOrWhiteSpace(requestedLanguage) ? "en" : requestedLanguage.Trim();
    public bool IsRemote => true;

    /// <summary>The language folder actually resolved on the remote server (e.g. "ja" or "en"), or null before first fetch.</summary>
    public string? ResolvedLanguage => _manifest?.ResolvedLanguage;

    /// <summary>True once a manifest snapshot is currently loaded in memory.</summary>
    internal bool HasManifest => _manifest is not null;

    private static string Normalize(string path) => path.Replace('\\', '/').Trim('/');

    private static Uri FileUri(Uri langBaseUri, string relativePath)
    {
        var escaped = string.Join('/', relativePath.Split('/').Select(Uri.EscapeDataString));
        return new Uri(langBaseUri, escaped);
    }

    private static T Sync<T>(Func<Task<T>> work) =>
        SynchronizationContext.Current is not null
            ? Task.Run(work).GetAwaiter().GetResult()
            : work().GetAwaiter().GetResult();

    // ---------------------------------------------------------------- local mirror cache helpers

    private static string? TryResolveLocalPath(string resolvedLang, string normalizedRelativePath)
    {
        if (normalizedRelativePath.Length == 0) return null;
        var mirrorRoot = Path.GetFullPath(Upload.DemoVault.LocalMirrorFolder(resolvedLang))
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var prefix = mirrorRoot + Path.DirectorySeparatorChar;
        var segments = normalizedRelativePath.Split('/');
        foreach (var seg in segments)
            if (seg.Length == 0 || seg is "." or ".." || seg.Contains('\\')) return null;
        var candidate = Path.GetFullPath(Path.Combine([mirrorRoot, .. segments]));
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? candidate : null;
    }

    private static long? TryGetLocalFileLength(string localPath)
    {
        try
        {
            var info = new FileInfo(localPath);
            return info.Exists && info.LinkTarget is null ? info.Length : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool IsCachedLocally(ManifestSnapshot snapshot, string normalizedRelativePath, out StorageEntry entry, out string localPath)
    {
        entry = default!;
        localPath = "";
        if (!snapshot.Entries.TryGetValue(normalizedRelativePath, out var found) || found.IsDirectory)
            return false;
        if (TryResolveLocalPath(snapshot.ResolvedLanguage, normalizedRelativePath) is not { } resolved)
            return false;
        if (TryGetLocalFileLength(resolved) != found.Size)
            return false;
        entry = found;
        localPath = resolved;
        return true;
    }

    /// <summary>True iff <paramref name="relativePath"/> is in the loaded manifest and exists locally with exact size.</summary>
    internal bool IsCachedLocally(string relativePath) =>
        _manifest is { } snapshot && IsCachedLocally(snapshot, Normalize(relativePath), out _, out _);

    private static bool ShouldPrefetch(ManifestSnapshot snapshot, string relativePath) =>
        relativePath.Equals(Crypto.VaultKeys.VaultConfigFile, StringComparison.Ordinal)
        || relativePath.Equals(Crypto.VaultKeys.MasterkeyFile, StringComparison.Ordinal)
        || relativePath.Equals("dir.c9r", StringComparison.Ordinal)
        || relativePath.Equals("dirid.c9r", StringComparison.Ordinal)
        || relativePath.EndsWith("/dir.c9r", StringComparison.Ordinal)
        || relativePath.EndsWith("/dirid.c9r", StringComparison.Ordinal)
        || relativePath.EndsWith(".c9s", StringComparison.Ordinal)
        || snapshot.PrefetchPaths.Contains(relativePath);

    private static async Task WriteFileAtomicallyAsync(string cacheRoot, string destinationPath, byte[] bytes, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(cacheRoot);
        var tmp = Path.Combine(cacheRoot, $".tmp-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            File.Move(tmp, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tmp);
            throw;
        }
    }

    private static void TryDeleteTemp(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        try { if (File.Exists(path)) File.Delete(path); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    // ---------------------------------------------------------------- manifest loading, mirror sync & prefetch

    /// <summary>
    /// Ensures the remote <c>manifest.json</c> is loaded (or reloaded when <paramref name="forceReload"/> is true),
    /// validates the SHA-256 fingerprint against <c>.manifest-&lt;lang&gt;.sha256</c> (purging stale local downloads
    /// automatically when the remote vault changed), and ensures vault metadata + <c>"prefetch": true</c> files are
    /// present in the pure local Cryptomator mirror folder.
    /// </summary>
    internal async Task<(string MirrorFolder, bool ManifestChanged)> EnsureSyncedLocalMirrorAsync(bool forceReload, CancellationToken cancellationToken)
    {
        await _manifestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var changed = false;
            var snapshot = _manifest;
            if (forceReload || snapshot is null)
            {
                snapshot = await FetchManifestAsync(cancellationToken).ConfigureAwait(false);
                changed = await SyncMirrorAndPrefetchLockedAsync(snapshot, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
                _manifest = snapshot;
            }
            else
            {
                changed = await SyncMirrorAndPrefetchLockedAsync(snapshot, cancellationToken).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            return (Upload.DemoVault.LocalMirrorFolder(snapshot.ResolvedLanguage), changed);
        }
        finally
        {
            _manifestGate.Release();
        }
    }

    private async Task<ManifestSnapshot> EnsureManifestAsync(CancellationToken cancellationToken)
    {
        if (_manifest is { } ready) return ready;
        await _manifestGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (_manifest is { } cached) return cached;
            var snapshot = await FetchManifestAsync(cancellationToken).ConfigureAwait(false);
            await SyncMirrorAndPrefetchLockedAsync(snapshot, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            _manifest = snapshot;
            return snapshot;
        }
        finally
        {
            _manifestGate.Release();
        }
    }

    private async Task<bool> SyncMirrorAndPrefetchLockedAsync(ManifestSnapshot snapshot, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cacheRoot = Upload.DemoVault.LocalCacheRoot;
        var mirrorDir = Upload.DemoVault.LocalMirrorFolder(snapshot.ResolvedLanguage);
        var hashFile = Upload.DemoVault.ManifestHashFile(snapshot.ResolvedLanguage);
        Directory.CreateDirectory(cacheRoot);

        string? storedHash = null;
        try
        {
            if (File.Exists(hashFile))
                storedHash = File.ReadAllText(hashFile, Encoding.UTF8).Trim();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }

        var hashMatches = string.Equals(storedHash, snapshot.Fingerprint, StringComparison.OrdinalIgnoreCase);
        var manifestChanged = !hashMatches;
        if (!hashMatches)
        {
            Upload.DemoVault.ResetMirrorCache(mirrorDir);
            _smallFiles.Clear();
            Directory.CreateDirectory(mirrorDir);
        }
        else if (!Directory.Exists(mirrorDir))
        {
            Directory.CreateDirectory(mirrorDir);
        }

        // Prefetch vault config, masterkey, directory metadata (.c9r/.c9s), and manifest "prefetch": true files
        // without loopback artificial delay so opening the demo vault or ciphertext folder is snappy.
        var toFetch = new List<(string RelativePath, StorageEntry Entry, string LocalPath)>();
        foreach (var (relPath, entry) in snapshot.Entries)
        {
            if (entry.IsDirectory || !ShouldPrefetch(snapshot, relPath)) continue;
            if (TryResolveLocalPath(snapshot.ResolvedLanguage, relPath) is not { } localPath) continue;
            if (TryGetLocalFileLength(localPath) == entry.Size) continue;
            toFetch.Add((relPath, entry, localPath));
        }

        if (toFetch.Count > 0)
        {
            using var gate = new SemaphoreSlim(4, 4);
            var tasks = toFetch.Select(async item =>
            {
                await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    await DownloadToMirrorAsync(snapshot.LangBaseUri, cacheRoot, item.RelativePath, item.Entry, item.LocalPath, cancellationToken).ConfigureAwait(false);
                }
                finally
                {
                    gate.Release();
                }
            });
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (manifestChanged)
            await WriteFileAtomicallyAsync(cacheRoot, hashFile, Encoding.UTF8.GetBytes(snapshot.Fingerprint + "\n"), cancellationToken).ConfigureAwait(false);
        return manifestChanged;
    }

    private static async Task DownloadToMirrorAsync(Uri langBaseUri, string cacheRoot, string relativePath, StorageEntry entry, string destinationPath, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        byte[] bytes;
        try
        {
            using var response = await SharedHttp.GetAsync(FileUri(langBaseUri, relativePath), HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), relativePath);
            response.EnsureSuccessStatusCode();
            bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException error) when (!Cancellation.IsRequested(error, cancellationToken))
        {
            throw Cancellation.AsFailure(error);
        }

        if (bytes.Length != entry.Size)
            throw new StorageFileChangedException(relativePath);

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(cacheRoot);
        var tmp = Path.Combine(cacheRoot, $".tmp-{Guid.NewGuid():N}");
        try
        {
            await File.WriteAllBytesAsync(tmp, bytes, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (Path.GetDirectoryName(destinationPath) is { Length: > 0 } dir)
                Directory.CreateDirectory(dir);
            File.Move(tmp, destinationPath, overwrite: true);
        }
        catch
        {
            TryDeleteTemp(tmp);
            throw;
        }
    }

    private async Task<ManifestSnapshot> FetchManifestAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var overrideBase = DevOverrideBaseUri();
        if (overrideBase is not null)
        {
            var result = await TryFetchManifestFromBaseAsync(overrideBase, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (result.Snapshot is not null) return result.Snapshot;
            throw new IOException(Loc.T("デモ保管庫に接続できませんでした。インターネット接続を確認してから最新の情報に更新してください。"), result.Error);
        }

        var canonical = new Uri(Upload.DemoVault.CanonicalBaseUrl, UriKind.Absolute);
        var remote = await TryFetchManifestFromBaseAsync(canonical, cancellationToken).ConfigureAwait(false);
        cancellationToken.ThrowIfCancellationRequested();
        if (remote.Snapshot is not null) return remote.Snapshot;

#if !STORE_BUILD
        if (!Windows.StoreLicense.FromStore && !Windows.AppUpdater.IsStoreBuild
            && EnsureDevLoopbackBaseUri() is { } loopbackBase)
        {
            var local = await TryFetchManifestFromBaseAsync(loopbackBase, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            if (local.Snapshot is not null) return local.Snapshot;
        }
#endif

        throw new IOException(Loc.T("デモ保管庫に接続できませんでした。インターネット接続を確認してから最新の情報に更新してください。"), remote.Error);
    }

    private async Task<(ManifestSnapshot? Snapshot, Exception? Error)> TryFetchManifestFromBaseAsync(Uri baseUri, CancellationToken cancellationToken)
    {
        var candidates = string.Equals(RequestedLanguage, "en", StringComparison.OrdinalIgnoreCase)
            ? new[] { "en" }
            : new[] { RequestedLanguage, "en" };

        Exception? lastError = null;
        foreach (var lang in candidates)
        {
            var langBase = new Uri(baseUri, Uri.EscapeDataString(lang) + "/");
            var manifestUri = new Uri(langBase, "manifest.json");
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, manifestUri);
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using var response = await SharedHttp.SendAsync(request, HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    lastError = new FileNotFoundException("Demo vault manifest was not found.", manifestUri.AbsoluteUri);
                    continue;
                }
                response.EnsureSuccessStatusCode();
                var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                return (ParseManifest(langBase, lang, json), null);
            }
            catch (OperationCanceledException error) when (Cancellation.IsRequested(error, cancellationToken))
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or IOException or JsonException || Cancellation.IsTimeout(error, cancellationToken))
            {
                lastError = error;
                // Connection/timeout failure on the first candidate means this host is unreachable; no need to retry fallback on the same host.
                break;
            }
        }
        return (null, lastError);
    }

    private static ManifestSnapshot ParseManifest(Uri langBaseUri, string resolvedLang, string json)
    {
        var doc = JsonSerializer.Deserialize<ManifestDocument>(json, JsonOptions)
            ?? throw new IOException("Invalid demo vault manifest.");
        var files = doc.Files ?? [];

        var entries = new Dictionary<string, StorageEntry>(StringComparer.Ordinal);
        var childBuckets = new Dictionary<string, List<StorageEntry>>(StringComparer.Ordinal);
        var dirModified = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var prefetchPaths = new HashSet<string>(StringComparer.Ordinal);
        var canonicalLines = new List<(string Path, long Size, long Ticks, bool Prefetch)>();

        entries[""] = new StorageEntry("", true, 0, DateTime.UnixEpoch, ObjectId: "", ParentId: null);
        childBuckets[""] = [];

        foreach (var file in files)
        {
            var path = Normalize(file.Path ?? "");
            if (path.Length == 0 || path.Split('/').Any(seg => seg.Length == 0 || seg is "." or ".."))
                continue;
            var mtime = file.MtimeUtc == default ? DateTime.UnixEpoch : DateTime.SpecifyKind(file.MtimeUtc, DateTimeKind.Utc);
            var parent = VaultStorage.Parent(path);
            var name = VaultStorage.Name(path);
            var version = $"{path}:{file.Size}:{mtime.Ticks}";
            var entry = new StorageEntry(name, IsDirectory: false, Size: file.Size, ModifiedUtc: mtime,
                Revision: version, ObjectId: path, ParentId: parent, Version: version);

            if (!entries.TryAdd(path, entry)) continue;
            if (file.Prefetch) prefetchPaths.Add(path);
            canonicalLines.Add((path, file.Size, mtime.Ticks, file.Prefetch));
            EnsureDirectoryChain(parent, mtime, entries, childBuckets, dirModified);
            childBuckets[parent].Add(entry);
        }

        canonicalLines.Sort((a, b) => StringComparer.Ordinal.Compare(a.Path, b.Path));
        var sb = new StringBuilder(canonicalLines.Count * 64);
        foreach (var line in canonicalLines)
            sb.Append(line.Path).Append('|').Append(line.Size).Append('|').Append(line.Ticks).Append('|').Append(line.Prefetch ? '1' : '0').Append('\n');
        var fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();

        // Apply latest child modification timestamp to synthetic directory entries.
        foreach (var (dirPath, mtime) in dirModified)
        {
            if (entries.TryGetValue(dirPath, out var existing) && existing.IsDirectory && existing.ModifiedUtc != mtime)
            {
                var updated = existing with { ModifiedUtc = mtime };
                entries[dirPath] = updated;
                var parent = VaultStorage.Parent(dirPath);
                if (dirPath.Length > 0 && childBuckets.TryGetValue(parent, out var siblings))
                {
                    var idx = siblings.FindIndex(item => item.IsDirectory && item.Name == existing.Name);
                    if (idx >= 0) siblings[idx] = updated;
                }
            }
        }

        var children = childBuckets.ToDictionary(
            pair => pair.Key,
            pair => (IReadOnlyList<StorageEntry>)pair.Value,
            StringComparer.Ordinal);

        return new ManifestSnapshot(langBaseUri, resolvedLang, langBaseUri.IsLoopback, fingerprint, prefetchPaths, entries, children);
    }

    private static void EnsureDirectoryChain(
        string directory,
        DateTime childModifiedUtc,
        Dictionary<string, StorageEntry> entries,
        Dictionary<string, List<StorageEntry>> childBuckets,
        Dictionary<string, DateTime> dirModified)
    {
        if (directory.Length == 0) return;
        var current = directory;
        var missing = new Stack<string>();
        while (current.Length > 0)
        {
            if (!dirModified.TryGetValue(current, out var known) || childModifiedUtc > known)
                dirModified[current] = childModifiedUtc;
            if (!entries.ContainsKey(current)) missing.Push(current);
            current = VaultStorage.Parent(current);
        }
        while (missing.TryPop(out var dir))
        {
            var parent = VaultStorage.Parent(dir);
            var name = VaultStorage.Name(dir);
            var entry = new StorageEntry(name, IsDirectory: true, Size: 0, ModifiedUtc: dirModified[dir], ObjectId: dir, ParentId: parent);
            entries[dir] = entry;
            if (!childBuckets.ContainsKey(dir)) childBuckets[dir] = [];
            if (!childBuckets.TryGetValue(parent, out var parentChildren))
                childBuckets[parent] = parentChildren = [];
            parentChildren.Add(entry);
        }
    }

    private static Uri? DevOverrideBaseUri()
    {
#if !STORE_BUILD
        if (!Windows.StoreLicense.FromStore && !Windows.AppUpdater.IsStoreBuild)
        {
            var raw = Environment.GetEnvironmentVariable(Upload.DemoVault.DemoUrlVariable);
            if (!string.IsNullOrWhiteSpace(raw)
                && Uri.TryCreate(raw.Trim().TrimEnd('/') + "/", UriKind.Absolute, out var uri)
                && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return uri;
            }
        }
#endif
        return null;
    }

    // ---------------------------------------------------------------- IVaultStorage reads

    public StorageEntry? Find(string path) => Sync(() => FindAsync(path));

    public async Task<StorageEntry?> FindAsync(string path, CancellationToken cancellationToken = default)
    {
        var snapshot = await EnsureManifestAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Entries.GetValueOrDefault(Normalize(path));
    }

    public IReadOnlyList<StorageEntry> List(string directory) => Sync(() => ListAsync(directory));

    public async Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken cancellationToken = default)
    {
        var snapshot = await EnsureManifestAsync(cancellationToken).ConfigureAwait(false);
        return snapshot.Children.TryGetValue(Normalize(directory), out var list) ? list : [];
    }

    public byte[] ReadAllBytes(string path) => Sync(() => ReadAllBytesAsync(path));

    public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        var normalized = Normalize(path);
        var snapshot = await EnsureManifestAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.Entries.TryGetValue(normalized, out var entry) || entry.IsDirectory)
            throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), normalized);

        if (entry.Size <= SmallFileLimit && _smallFiles.TryGetValue(normalized, out var cached))
            return cached.ToArray();

        if (IsCachedLocally(snapshot, normalized, out _, out var localPath))
        {
            await using var file = new FileStream(localPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, StreamChunkSize, useAsync: true);
            var localBytes = new byte[file.Length];
            await file.ReadExactlyAsync(localBytes, cancellationToken).ConfigureAwait(false);
            if (localBytes.Length <= SmallFileLimit)
            {
                if (_smallFiles.Count >= MaxSmallFileCache) _smallFiles.Clear();
                _smallFiles[normalized] = localBytes;
                return localBytes.ToArray();
            }
            return localBytes;
        }

        using var response = await SharedHttp.GetAsync(FileUri(snapshot.LangBaseUri, normalized), HttpCompletionOption.ResponseContentRead, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
            throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), normalized);
        response.EnsureSuccessStatusCode();
        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length == entry.Size && TryResolveLocalPath(snapshot.ResolvedLanguage, normalized) is { } destPath)
        {
            try { await WriteFileAtomicallyAsync(Upload.DemoVault.LocalCacheRoot, destPath, bytes, cancellationToken).ConfigureAwait(false); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        if (bytes.Length <= SmallFileLimit)
        {
            if (_smallFiles.Count >= MaxSmallFileCache) _smallFiles.Clear();
            _smallFiles[normalized] = bytes;
            return bytes.ToArray();
        }
        return bytes;
    }

    public Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellationToken = default) =>
        ReadAllBytesAsync(path, cancellationToken);

    public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
    {
        var normalized = Normalize(path);
        var snapshot = await EnsureManifestAsync(cancellationToken).ConfigureAwait(false);
        if (!snapshot.Entries.TryGetValue(normalized, out var entry) || entry.IsDirectory)
            throw new FileNotFoundException(Loc.T("保管庫にファイルがありません。"), normalized);
        if (expectedVersion is not null && !string.Equals(entry.Version, expectedVersion, StringComparison.Ordinal))
            throw new StorageFileChangedException(normalized);
        if (IsCachedLocally(snapshot, normalized, out _, out var cachedPath))
            return new LocalFileReadSession(normalized, cachedPath, entry);
        var destPath = TryResolveLocalPath(snapshot.ResolvedLanguage, normalized);
        return new HttpReadSession(normalized, FileUri(snapshot.LangBaseUri, normalized), entry, snapshot.IsLoopback, destPath, Upload.DemoVault.LocalCacheRoot);
    }

    public void Forget(string path)
    {
        var normalized = Normalize(path);
        if (normalized.Length == 0)
        {
            _manifest = null;
            _smallFiles.Clear();
        }
        else
        {
            _smallFiles.TryRemove(normalized, out _);
        }
    }

    public void ForgetCorrupt(string path)
    {
        Forget(path);
        if (_manifest is { } snapshot && IsCachedLocally(snapshot, Normalize(path), out _, out var pathOnDisk))
            TryDeleteTemp(pathOnDisk);
    }

    // ---------------------------------------------------------------- read-only guards

    private static NotSupportedException ReadOnlyError() => new(Loc.T("デモ保管庫は閲覧専用です"));

    public void WriteAllBytes(string path, byte[] content) => throw ReadOnlyError();
    public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) => throw ReadOnlyError();
    public void CreateDirectory(string path) => throw ReadOnlyError();
    public void Delete(string path) => throw ReadOnlyError();
    public void Move(string oldPath, string newPath) => throw ReadOnlyError();

    /// <summary>Shared registered storage instance; lifetime is managed by <see cref="Upload.DemoVault"/>.</summary>
    public void Dispose() { }

    // ---------------------------------------------------------------- local cache & streaming HTTP read sessions

    private sealed class LocalFileReadSession : IStorageReadSession
    {
        private readonly string _path;
        private readonly StorageEntry _entry;
        private readonly SafeFileHandle _handle;

        public LocalFileReadSession(string path, string localPath, StorageEntry entry)
        {
            _path = path;
            _entry = entry;
            _handle = File.OpenHandle(localPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, FileOptions.Asynchronous);
        }

        public string ObjectId => _entry.ObjectId ?? _path;
        public string Revision => _entry.Revision ?? _path;
        public bool Shareable => true;
        public long Length => _entry.Size;

        public async ValueTask<int> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken, Action<int>? received = null)
        {
            if (offset >= Length || destination.Length == 0) return 0;
            var want = (int)Math.Min(destination.Length, Length - offset);
            var total = 0;
            while (total < want)
            {
                var read = await RandomAccess.ReadAsync(_handle, destination.Slice(total, want - total), offset + total, cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new StorageFileChangedException(_path);
                total += read;
                received?.Invoke(read);
            }
            return total;
        }

        public ValueTask DisposeAsync()
        {
            _handle.Dispose();
            return ValueTask.CompletedTask;
        }
    }

    private sealed class HttpReadSession(string path, Uri uri, StorageEntry entry, bool isLoopback, string? localDestinationPath, string cacheRoot) : IStorageReadSession
    {
        private readonly object _writeGate = new();
        private readonly List<(long Start, long End)> _writtenRanges = [];
        private SafeFileHandle? _tmpHandle;
        private string? _tmpPath;
        private int _writeStopped = string.IsNullOrEmpty(localDestinationPath) ? 1 : 0;

        public string ObjectId => entry.ObjectId ?? path;
        public string Revision => entry.Revision ?? path;
        public bool Shareable => true;
        public long Length => entry.Size;

        public async ValueTask<int> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken, Action<int>? received = null)
        {
            if (offset >= Length || destination.Length == 0) return 0;
            var want = (int)Math.Min(destination.Length, Length - offset);
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            if (offset > 0 || want < Length)
                request.Headers.Range = new RangeHeaderValue(offset, offset + want - 1);

            using var response = await SharedHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.NotFound)
                throw new StorageFileChangedException(path);
            response.EnsureSuccessStatusCode();

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.OK && offset > 0)
            {
                var skipBuffer = new byte[Math.Min(StreamChunkSize, (int)Math.Min(offset, int.MaxValue))];
                long skipped = 0;
                while (skipped < offset)
                {
                    var toSkip = (int)Math.Min(skipBuffer.Length, offset - skipped);
                    var n = await stream.ReadAsync(skipBuffer.AsMemory(0, toSkip), cancellationToken).ConfigureAwait(false);
                    if (n == 0) throw new StorageFileChangedException(path);
                    skipped += n;
                }
            }

            var total = 0;
#if !STORE_BUILD
            var pace = isLoopback && !Upload.DemoVault.InstantDownloadForTesting && Length > SmallFileLimit;
            var watch = pace ? Stopwatch.StartNew() : null;
#else
            _ = isLoopback;
#endif
            while (total < want)
            {
                var slice = destination.Slice(total, Math.Min(StreamChunkSize, want - total));
                var read = await stream.ReadAsync(slice, cancellationToken).ConfigureAwait(false);
                if (read == 0) throw new StorageFileChangedException(path);
                total += read;
                received?.Invoke(read);
#if !STORE_BUILD
                if (watch is not null)
                {
                    var expected = TimeSpan.FromSeconds(total / LoopbackPaceBytesPerSecond);
                    var delay = expected - watch.Elapsed;
                    if (delay > TimeSpan.FromMilliseconds(1))
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                }
#endif
            }
            WriteThroughRange(offset, destination.Span[..total]);
            return total;
        }

        private void WriteThroughRange(long offset, ReadOnlySpan<byte> data)
        {
            if (Volatile.Read(ref _writeStopped) != 0 || data.Length == 0) return;
            lock (_writeGate)
            {
                if (Volatile.Read(ref _writeStopped) != 0) return;
                try
                {
                    if (_tmpHandle is null)
                    {
                        Directory.CreateDirectory(cacheRoot);
                        _tmpPath = Path.Combine(cacheRoot, $".tmp-{Guid.NewGuid():N}");
                        _tmpHandle = File.OpenHandle(_tmpPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                    }
                    RandomAccess.Write(_tmpHandle, data, offset);
                    MergeRange(_writtenRanges, offset, offset + data.Length);
                    if (_writtenRanges.Count == 1 && _writtenRanges[0].Start == 0 && _writtenRanges[0].End >= Length)
                    {
                        _tmpHandle.Dispose();
                        _tmpHandle = null;
                        if (Path.GetDirectoryName(localDestinationPath!) is { Length: > 0 } dir)
                            Directory.CreateDirectory(dir);
                        File.Move(_tmpPath!, localDestinationPath!, overwrite: true);
                        _tmpPath = null;
                        Volatile.Write(ref _writeStopped, 1);
                    }
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Volatile.Write(ref _writeStopped, 1);
                    CleanupTempLocked();
                }
            }
        }

        private static void MergeRange(List<(long Start, long End)> ranges, long start, long end)
        {
            ranges.Add((start, end));
            ranges.Sort((a, b) => a.Start.CompareTo(b.Start));
            var write = 0;
            for (var i = 1; i < ranges.Count; i++)
            {
                if (ranges[i].Start <= ranges[write].End)
                    ranges[write] = (ranges[write].Start, Math.Max(ranges[write].End, ranges[i].End));
                else
                    ranges[++write] = ranges[i];
            }
            if (write + 1 < ranges.Count)
                ranges.RemoveRange(write + 1, ranges.Count - (write + 1));
        }

        private void CleanupTempLocked()
        {
            try { _tmpHandle?.Dispose(); }
            catch (Exception error) when (error is IOException or ObjectDisposedException) { }
            _tmpHandle = null;
            TryDeleteTemp(_tmpPath);
            _tmpPath = null;
        }

        public ValueTask DisposeAsync()
        {
            lock (_writeGate)
            {
                Volatile.Write(ref _writeStopped, 1);
                CleanupTempLocked();
            }
            return ValueTask.CompletedTask;
        }
    }

    // ---------------------------------------------------------------- dev-only pre-push loopback HTTP server (#if !STORE_BUILD)

#if !STORE_BUILD
    private static readonly object LoopbackGate = new();
    private static LocalDemoHttpServer? _devLoopback;

    private static Uri? EnsureDevLoopbackBaseUri()
    {
        lock (LoopbackGate)
        {
            if (_devLoopback is not null) return _devLoopback.BaseUri;
            var root = FindLocalDemoVaultDirectory();
            if (root is null) return null;
            _devLoopback = new LocalDemoHttpServer(root);
            return _devLoopback.BaseUri;
        }
    }

    internal static void StopDevLoopbackServer()
    {
        LocalDemoHttpServer? server;
        lock (LoopbackGate)
        {
            server = _devLoopback;
            _devLoopback = null;
        }
        server?.Dispose();
    }

    private static string? FindLocalDemoVaultDirectory()
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Environment.CurrentDirectory })
        {
            if (string.IsNullOrWhiteSpace(start)) continue;
            for (var dir = new DirectoryInfo(start); dir is not null; dir = dir.Parent)
            {
                var candidate = Path.Combine(dir.FullName, "docs", "demo-vault");
                if (Directory.Exists(candidate)) return candidate;
            }
        }
        return null;
    }

    /// <summary>
    /// Minimal read-only loopback HTTP server serving only files beneath a given <c>demo-vault</c> root directory
    /// (GET/HEAD, HTTP 200 / 206 Range / 404, strict canonical path prefix validation). Compiled out in STORE_BUILD.
    /// </summary>
    internal sealed class LocalDemoHttpServer : IDisposable
    {
        private readonly string _rootWithSep;
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _cts = new();

        public LocalDemoHttpServer(string rootDirectory)
        {
            var full = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            _rootWithSep = full + Path.DirectorySeparatorChar;
            _listener = new TcpListener(IPAddress.Loopback, 0);
            _listener.Start();
            var port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            BaseUri = new Uri($"http://127.0.0.1:{port}/demo-vault/");
            _ = Task.Run(() => AcceptLoopAsync(_cts.Token));
        }

        public Uri BaseUri { get; }

        private async Task AcceptLoopAsync(CancellationToken ct)
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false); }
                catch (OperationCanceledException error) when (Cancellation.IsRequested(error, ct)) { break; }
                catch (Exception error) when (error is SocketException or ObjectDisposedException) { break; }
                _ = Task.Run(() => HandleClientAsync(client, ct), CancellationToken.None);
            }
        }

        private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
        {
            using (client)
            {
                try
                {
                    await using var stream = client.GetStream();
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(30));

                    var headerText = await ReadHeadersAsync(stream, timeout.Token).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(headerText)) return;

                    var lines = headerText.Split("\r\n", StringSplitOptions.None);
                    var requestParts = lines[0].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
                    if (requestParts.Length < 2) { await SendStatusAsync(stream, "400 Bad Request", timeout.Token).ConfigureAwait(false); return; }

                    var method = requestParts[0];
                    if (method is not ("GET" or "HEAD")) { await SendStatusAsync(stream, "405 Method Not Allowed", timeout.Token).ConfigureAwait(false); return; }

                    var targetPath = requestParts[1];
                    var q = targetPath.IndexOf('?');
                    if (q >= 0) targetPath = targetPath[..q];

                    const string prefix = "/demo-vault/";
                    if (!targetPath.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        await SendStatusAsync(stream, "404 Not Found", timeout.Token).ConfigureAwait(false);
                        return;
                    }

                    var rawRelative = targetPath[prefix.Length..];
                    var segments = rawRelative.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (segments.Length == 0)
                    {
                        await SendStatusAsync(stream, "404 Not Found", timeout.Token).ConfigureAwait(false);
                        return;
                    }
                    var decoded = new string[segments.Length];
                    for (var i = 0; i < segments.Length; i++)
                    {
                        var seg = Uri.UnescapeDataString(segments[i]);
                        if (seg.Length == 0 || seg is "." or ".." || seg.Contains('\\') || seg.Contains('/') || seg.Contains('\0'))
                        {
                            await SendStatusAsync(stream, "404 Not Found", timeout.Token).ConfigureAwait(false);
                            return;
                        }
                        decoded[i] = seg;
                    }

                    var fullPath = Path.GetFullPath(Path.Combine([_rootWithSep, .. decoded]));
                    if (!fullPath.StartsWith(_rootWithSep, StringComparison.OrdinalIgnoreCase) || !File.Exists(fullPath))
                    {
                        await SendStatusAsync(stream, "404 Not Found", timeout.Token).ConfigureAwait(false);
                        return;
                    }

                    string? rangeHeader = null;
                    for (var i = 1; i < lines.Length; i++)
                    {
                        if (lines[i].StartsWith("Range:", StringComparison.OrdinalIgnoreCase))
                        {
                            rangeHeader = lines[i]["Range:".Length..].Trim();
                            break;
                        }
                    }

                    await using var file = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, StreamChunkSize, useAsync: true);
                    var length = file.Length;
                    long start = 0;
                    var end = length - 1;
                    var partial = false;
                    if (!string.IsNullOrEmpty(rangeHeader))
                    {
                        if (!TryParseRange(rangeHeader, length, out start, out end))
                        {
                            await SendStatusAsync(stream, "416 Range Not Satisfiable", timeout.Token).ConfigureAwait(false);
                            return;
                        }
                        partial = true;
                    }

                    var contentLength = length == 0 ? 0 : end - start + 1;
                    var contentType = fullPath.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ? "application/json" : "application/octet-stream";
                    var sb = new StringBuilder();
                    sb.Append(partial ? "HTTP/1.1 206 Partial Content\r\n" : "HTTP/1.1 200 OK\r\n");
                    sb.Append("Accept-Ranges: bytes\r\n");
                    sb.Append("Content-Type: ").Append(contentType).Append("\r\n");
                    if (partial) sb.Append("Content-Range: bytes ").Append(start).Append('-').Append(end).Append('/').Append(length).Append("\r\n");
                    sb.Append("Content-Length: ").Append(contentLength).Append("\r\n");
                    sb.Append("Connection: close\r\n\r\n");
                    var headerBytes = Encoding.ASCII.GetBytes(sb.ToString());
                    await stream.WriteAsync(headerBytes, timeout.Token).ConfigureAwait(false);

                    if (method == "GET" && contentLength > 0)
                    {
                        file.Position = start;
                        var buffer = new byte[StreamChunkSize];
                        var remaining = contentLength;
                        while (remaining > 0)
                        {
                            var read = await file.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining)), timeout.Token).ConfigureAwait(false);
                            if (read == 0) break;
                            await stream.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                            remaining -= read;
                        }
                    }
                    await stream.FlushAsync(timeout.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException error) when (Cancellation.IsRequested(error, ct) || Cancellation.IsTimeout(error, ct)) { }
                catch (Exception error) when (error is IOException or SocketException or ObjectDisposedException or UnauthorizedAccessException) { }
            }
        }

        private static async Task<string> ReadHeadersAsync(NetworkStream stream, CancellationToken ct)
        {
            var buffer = new byte[16 * 1024];
            var total = 0;
            while (total < buffer.Length)
            {
                var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct).ConfigureAwait(false);
                if (read == 0) break;
                total += read;
                var text = Encoding.ASCII.GetString(buffer, 0, total);
                var marker = text.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                if (marker >= 0) return text[..marker];
            }
            return "";
        }

        private static bool TryParseRange(string header, long length, out long start, out long end)
        {
            start = 0;
            end = length - 1;
            if (length <= 0 || !header.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            var spec = header["bytes=".Length..].Split(',')[0].Trim();
            var dash = spec.IndexOf('-');
            if (dash < 0) return false;
            var left = spec[..dash].Trim();
            var right = spec[(dash + 1)..].Trim();
            if (left.Length == 0)
            {
                if (!long.TryParse(right, out var suffix) || suffix <= 0) return false;
                start = Math.Max(0, length - suffix);
                end = length - 1;
                return true;
            }
            if (!long.TryParse(left, out start) || start < 0 || start >= length) return false;
            if (right.Length == 0) { end = length - 1; return true; }
            if (!long.TryParse(right, out end) || end < start) return false;
            if (end >= length) end = length - 1;
            return true;
        }

        private static Task SendStatusAsync(NetworkStream stream, string status, CancellationToken ct)
        {
            var bytes = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
            return stream.WriteAsync(bytes, ct).AsTask();
        }

        public void Dispose()
        {
            try { _cts.Cancel(); }
            catch (ObjectDisposedException) { }
            try { _listener.Stop(); }
            catch (SocketException) { }
            _cts.Dispose();
        }
    }
#endif
}
