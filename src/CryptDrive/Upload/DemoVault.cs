using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using CryptDrive.Vault;

namespace CryptDrive.Upload;

/// <summary>
/// Remote read-only pre-purchase demo vault (never stored in <c>settings.json</c> and never registered as a CFAPI
/// SyncRoot). Connects lazily over HTTP(S) to GitHub Pages (<c>docs/demo-vault/&lt;lang&gt;/</c>), maintains a pure
/// Cryptomator ciphertext mirror under <c>%LOCALAPPDATA%\CryptDrive\demo-vault\&lt;lang&gt;\</c> validated by
/// manifest SHA-256 fingerprint, prefetches vault metadata and <c>"prefetch": true</c> items for mixed
/// <c>✓</c>/<c>☁</c> out-of-the-box UX, unlocks Cryptomator Vault Format 8 dynamically with password <c>"demo"</c>,
/// and purges all trial/demo caches on activation of the Full License.
/// </summary>
internal static class DemoVault
{
    public const string VaultId = "cryptdrive-local-demo";
    public const string DemoAccountEmail = "demo@example.com";
    public const string DemoAccountGroupKey = "gdrive:demo";
    public const string LocationScheme = "demovault";
    public const string CanonicalBaseUrl = "https://hinatamaxxx.github.io/CryptDrive/demo-vault/";
    public const string DemoUrlVariable = "CRYPTDRIVE_DEMO_VAULT_URL";
    private const string DemoPassword = "demo";

    private static readonly object Gate = new();
    private static readonly SemaphoreSlim InitGate = new(1, 1);
    private static readonly Dictionary<string, HttpDemoVaultStorage> Storages = new(StringComparer.Ordinal);
    private static readonly HashSet<string> DownloadedPaths = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> CachedExtracts = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, (List<string> Subfolders, List<string> Files)> DirectoryListings = new(StringComparer.OrdinalIgnoreCase);
    private static string? _unlockedLanguage;
    private static long _lifecycleEpoch;
    private static CancellationTokenSource _lifecycleCts = new();

    internal static bool InstantDownloadForTesting { get; set; }

    /// <summary>Token cancelled whenever <see cref="LockAndCleanUpOnLicense"/> starts a new lifecycle epoch.</summary>
    internal static CancellationToken LifecycleToken
    {
        get
        {
            lock (Gate) return _lifecycleCts.Token;
        }
    }

    private static (long Epoch, CancellationTokenSource LifecycleCts, CancellationTokenSource LinkedCts) BeginLifecycleOperation(CancellationToken cancellationToken)
    {
        lock (Gate)
            return (_lifecycleEpoch, _lifecycleCts, CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _lifecycleCts.Token));
    }

    private static bool IsEpochSuperseded(long epoch)
    {
        lock (Gate) return _lifecycleEpoch != epoch;
    }

    private static void ThrowIfLifecycleChanged(long epoch, CancellationTokenSource lifecycleCts, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (IsEpochSuperseded(epoch))
        {
            lifecycleCts.Cancel();
            throw new OperationCanceledException(token);
        }
    }

    private static void CleanupSupersededLocked(HttpDemoVaultStorage? storage, VaultProfile? profile)
    {
        if (storage is not null)
        {
            storage.Forget("");
            NativeVault.DeleteSearchIndex(storage.Location);
        }
        if (profile is not null)
            NativeUnlock.Forget(profile);
        ClearDownloads();
        Explorer.OpenedFiles.CleanUpVault(VaultId);
        CleanUpLocalCacheFolder();
    }

    /// <summary>Local cache root for the demo vault ciphertext mirror and manifest hash files.</summary>
    public static string LocalCacheRoot => Path.Combine(
        AppSettings.SandboxFolder is { Length: > 0 } sandbox
            ? sandbox
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive"),
        "demo-vault");

    /// <summary>Pure Cryptomator ciphertext mirror folder for <paramref name="resolvedLang"/> (safe to inspect in Explorer or official Cryptomator).</summary>
    public static string LocalMirrorFolder(string resolvedLang) => Path.Combine(LocalCacheRoot, resolvedLang);

    /// <summary>Stored SHA-256 fingerprint file for <paramref name="resolvedLang"/> (kept one level above the pure Cryptomator mirror).</summary>
    public static string ManifestHashFile(string resolvedLang) => Path.Combine(LocalCacheRoot, $".manifest-{resolvedLang}.sha256");

    public static string LocationFor(string language) =>
        $"{LocationScheme}:{(string.IsNullOrWhiteSpace(language) ? "en" : language.Trim())}";

    public static string CurrentLocation => EnsureStorageRegistered(Loc.EffectiveLanguage).Location;

    /// <summary>The resolved remote language folder ("ja", "en", etc.), defaulting before first fetch.</summary>
    public static string ResolvedRemoteLanguage
    {
        get
        {
            var lang = Loc.EffectiveLanguage;
            lock (Gate)
            {
                if (Storages.TryGetValue(lang, out var storage) && storage.ResolvedLanguage is { Length: > 0 } resolved)
                    return resolved;
            }
            return string.Equals(lang, "ja", StringComparison.Ordinal) ? "ja" : "en";
        }
    }

    public static bool IsReadyForCurrentLanguage
    {
        get
        {
            var lang = Loc.EffectiveLanguage;
            lock (Gate)
                return string.Equals(_unlockedLanguage, lang, StringComparison.Ordinal)
                    && NativeUnlock.HasKeyInMemory(VaultId)
                    && Storages.TryGetValue(lang, out var storage)
                    && storage.HasManifest;
        }
    }

    public static VaultProfile Profile => ProfileFor(Loc.EffectiveLanguage);

    private static VaultProfile ProfileFor(string language) => new()
    {
        Id = VaultId,
        Name = Loc.T("デモ保管庫"),
        EncryptedFolder = EnsureStorageRegistered(language).Location,
        SyncFolder = "",
        ExplorerSync = false
    };

    internal static HttpDemoVaultStorage EnsureStorageRegistered(string language)
    {
        var key = string.IsNullOrWhiteSpace(language) ? "en" : language.Trim();
        lock (Gate)
        {
            if (Storages.TryGetValue(key, out var existing))
            {
                VaultStorage.Register(existing);
                return existing;
            }
            var storage = new HttpDemoVaultStorage(LocationFor(key), key);
            Storages[key] = storage;
            VaultStorage.Register(storage);
            return storage;
        }
    }

    /// <summary>Only the current language's read-only sample is independent of Google setup.</summary>
    internal static bool IsAllowed(VaultProfile vault) =>
        vault.Id == VaultId
        && string.Equals(vault.EncryptedFolder, LocationFor(Loc.EffectiveLanguage), StringComparison.Ordinal);

    private static string NormalizePath(string path) => path.Replace('\\', '/').Trim('/');

    private static (string Folder, List<string> Subfolders, List<string> Files, List<(string Path, bool Cached)>? CachedStates) PrepareDirectoryListing(
        string folderPath, IReadOnlyList<Explorer.VaultFsItem> items, HttpDemoVaultStorage? storage)
    {
        var folder = NormalizePath(folderPath);
        var subfolders = new List<string>();
        var files = new List<string>();
        var cachedStates = storage is not null ? new List<(string Path, bool Cached)>() : null;
        foreach (var item in items)
        {
            var itemPath = NormalizePath(item.Path);
            if (item.IsDirectory)
            {
                subfolders.Add(itemPath);
            }
            else
            {
                files.Add(itemPath);
                if (cachedStates is not null && item.ObjectId is { Length: > 0 } cipherPath)
                    cachedStates.Add((itemPath, storage!.IsCachedLocally(cipherPath)));
            }
        }
        return (folder, subfolders, files, cachedStates);
    }

    private static void ApplyDirectoryListingLocked(string folder, List<string> subfolders, List<string> files, List<(string Path, bool Cached)>? cachedStates)
    {
        DirectoryListings[folder] = (subfolders, files);
        if (cachedStates is not null)
        {
            foreach (var (itemPath, cached) in cachedStates)
            {
                if (cached) DownloadedPaths.Add(itemPath);
                else DownloadedPaths.Remove(itemPath);
            }
        }
    }

    public static void RecordDirectoryListing(string folderPath, IReadOnlyList<Explorer.VaultFsItem> items, HttpDemoVaultStorage? storage = null)
    {
        var (folder, subfolders, files, cachedStates) = PrepareDirectoryListing(folderPath, items, storage);
        lock (Gate) ApplyDirectoryListingLocked(folder, subfolders, files, cachedStates);
    }

    private static void RecordDirectoryListingIfEpoch(
        long epoch, CancellationTokenSource lifecycleCts, CancellationToken cancellationToken,
        string folderPath, IReadOnlyList<Explorer.VaultFsItem> items, HttpDemoVaultStorage storage)
    {
        ThrowIfLifecycleChanged(epoch, lifecycleCts, cancellationToken);
        var (folder, subfolders, files, cachedStates) = PrepareDirectoryListing(folderPath, items, storage);
        var superseded = false;
        lock (Gate)
        {
            if (_lifecycleEpoch != epoch) superseded = true;
            else ApplyDirectoryListingLocked(folder, subfolders, files, cachedStates);
        }
        if (superseded)
        {
            lifecycleCts.Cancel();
            throw new OperationCanceledException(cancellationToken);
        }
    }

    /// <summary>True when the encrypted payload for <paramref name="cipherObjectId"/> is already present in the local mirror.</summary>
    internal static bool IsPayloadCachedLocally(string? cipherObjectId)
    {
        if (string.IsNullOrEmpty(cipherObjectId)) return false;
        HttpDemoVaultStorage? storage;
        lock (Gate) Storages.TryGetValue(Loc.EffectiveLanguage, out storage);
        return storage is not null && storage.IsCachedLocally(cipherObjectId);
    }

    public static bool IsDownloaded(string path)
    {
        var normalized = NormalizePath(path);
        lock (Gate) return DownloadedPaths.Contains(normalized);
    }

    public static Explorer.LocalState StateOf(string path, bool isDirectory)
    {
        var norm = NormalizePath(path);
        lock (Gate)
        {
            if (!isDirectory)
                return DownloadedPaths.Contains(norm) ? Explorer.LocalState.Available : Explorer.LocalState.OnlineOnly;
            var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return IsFolderAvailableLocked(norm, out var fileCount, visited) && fileCount > 0
                ? Explorer.LocalState.Available
                : Explorer.LocalState.OnlineOnly;
        }
    }

    private static bool IsFolderAvailableLocked(string folder, out int fileCount, HashSet<string> visited)
    {
        fileCount = 0;
        if (!visited.Add(folder) || !DirectoryListings.TryGetValue(folder, out var children))
            return false;
        foreach (var file in children.Files)
        {
            fileCount++;
            if (!DownloadedPaths.Contains(file)) return false;
        }
        foreach (var sub in children.Subfolders)
        {
            if (!IsFolderAvailableLocked(sub, out var subFiles, visited)) return false;
            fileCount += subFiles;
        }
        return true;
    }

    public static void MarkDownloaded(string path, string? windowId = null, string? extractedFile = null)
    {
        var normalized = NormalizePath(path);
        lock (Gate)
        {
            DownloadedPaths.Add(normalized);
            if (!string.IsNullOrEmpty(windowId) && !string.IsNullOrEmpty(extractedFile))
                CachedExtracts[$"{windowId}:{normalized}"] = extractedFile;
        }
    }

    public static string? TryGetCachedExtract(string windowId, string path)
    {
        var key = $"{windowId}:{NormalizePath(path)}";
        lock (Gate)
        {
            if (CachedExtracts.TryGetValue(key, out var file) && File.Exists(file))
                return file;
            CachedExtracts.Remove(key);
            return null;
        }
    }

    public static void ClearDownloads()
    {
        lock (Gate)
        {
            DownloadedPaths.Clear();
            CachedExtracts.Clear();
            DirectoryListings.Clear();
        }
    }

    internal static void ResetMirrorCache(string mirrorDir)
    {
        if (Directory.Exists(mirrorDir))
            DeleteDirectorySafely(mirrorDir);
        ClearDownloads();
        Explorer.OpenedFiles.CleanUpVault(VaultId);
    }

    /// <summary>
    /// Ensures the local ciphertext mirror folder for the current language is initialized/synced with the remote
    /// <c>manifest.json</c> and prefetched files, and returns its pure Cryptomator directory path for Windows Explorer.
    /// </summary>
    public static async Task<string> EnsureLocalCiphertextFolderAsync(CancellationToken cancellationToken = default)
    {
        var (epoch, lifecycleCts, linkedCts) = BeginLifecycleOperation(cancellationToken);
        using (linkedCts)
        {
            var token = linkedCts.Token;
            await InitGate.WaitAsync(token).ConfigureAwait(false);
            HttpDemoVaultStorage? storage = null;
            VaultProfile? profile = null;
            try
            {
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                var currentLang = Loc.EffectiveLanguage;
                storage = EnsureStorageRegistered(currentLang);
                profile = ProfileFor(currentLang);
                var (mirrorFolder, manifestChanged) = await storage.EnsureSyncedLocalMirrorAsync(forceReload: false, token).ConfigureAwait(false);
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                if (manifestChanged)
                {
                    NativeUnlock.Forget(profile);
                    NativeVault.DeleteSearchIndex(storage.Location);
                    lock (Gate)
                    {
                        if (_lifecycleEpoch == epoch && string.Equals(_unlockedLanguage, currentLang, StringComparison.Ordinal))
                            _unlockedLanguage = null;
                    }
                    ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                }
                return mirrorFolder;
            }
            catch (Exception) when (IsEpochSuperseded(epoch))
            {
                lifecycleCts.Cancel();
                CleanupSupersededLocked(storage, profile);
                throw new OperationCanceledException(token);
            }
            finally
            {
                InitGate.Release();
            }
        }
    }

    /// <summary>Lazily connects to the remote HTTP(S) demo vault for the current language, syncs/prefetches the local mirror, and unlocks it in memory only.</summary>
    public static async Task EnsureInitializedAndUnlockedAsync(CancellationToken cancellationToken = default)
    {
        if (IsReadyForCurrentLanguage) return;
        var (epoch, lifecycleCts, linkedCts) = BeginLifecycleOperation(cancellationToken);
        using (linkedCts)
        {
            var token = linkedCts.Token;
            await InitGate.WaitAsync(token).ConfigureAwait(false);
            HttpDemoVaultStorage? storage = null;
            VaultProfile? profile = null;
            try
            {
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                if (IsReadyForCurrentLanguage) return;
                var currentLang = Loc.EffectiveLanguage;
                storage = EnsureStorageRegistered(currentLang);
                profile = ProfileFor(currentLang);

                string? previousLang;
                lock (Gate) previousLang = _unlockedLanguage;
                if (previousLang is not null && !string.Equals(previousLang, currentLang, StringComparison.Ordinal))
                {
                    ClearDownloads();
                    Explorer.OpenedFiles.CleanUpVault(VaultId);
                    lock (Gate) _unlockedLanguage = null;
                }

                var (_, manifestChanged) = await storage.EnsureSyncedLocalMirrorAsync(forceReload: false, token).ConfigureAwait(false);
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                if (manifestChanged)
                {
                    NativeUnlock.ForgetCachedConfig(storage.Location);
                    NativeVault.DeleteSearchIndex(storage.Location);
                    lock (Gate) _unlockedLanguage = null;
                }

                await UnlockAndSeedStatesLockedAsync(currentLang, storage, profile, epoch, lifecycleCts, token).ConfigureAwait(false);
            }
            catch (Exception) when (IsEpochSuperseded(epoch))
            {
                lifecycleCts.Cancel();
                CleanupSupersededLocked(storage, profile);
                throw new OperationCanceledException(token);
            }
            finally
            {
                InitGate.Release();
            }
        }
    }

    /// <summary>
    /// Re-fetches <c>manifest.json</c> with <c>Cache-Control: no-cache</c>. When the remote manifest SHA-256 changed,
    /// purges stale local <c>.c9r</c> downloads and <see cref="Explorer.OpenedFiles"/> extracts, re-prefetches, and
    /// re-unlocks with the updated vault keys. Returns <c>true</c> iff the remote manifest changed.
    /// </summary>
    public static async Task<bool> RefreshManifestAsync(CancellationToken cancellationToken = default)
    {
        var (epoch, lifecycleCts, linkedCts) = BeginLifecycleOperation(cancellationToken);
        using (linkedCts)
        {
            var token = linkedCts.Token;
            await InitGate.WaitAsync(token).ConfigureAwait(false);
            HttpDemoVaultStorage? storage = null;
            VaultProfile? profile = null;
            try
            {
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                var currentLang = Loc.EffectiveLanguage;
                storage = EnsureStorageRegistered(currentLang);
                profile = ProfileFor(currentLang);

                var (_, manifestChanged) = await storage.EnsureSyncedLocalMirrorAsync(forceReload: true, token).ConfigureAwait(false);
                ThrowIfLifecycleChanged(epoch, lifecycleCts, token);
                if (manifestChanged)
                {
                    NativeUnlock.ForgetCachedConfig(storage.Location);
                    NativeVault.DeleteSearchIndex(storage.Location);
                    lock (Gate) _unlockedLanguage = null;
                    await UnlockAndSeedStatesLockedAsync(currentLang, storage, profile, epoch, lifecycleCts, token).ConfigureAwait(false);
                    return true;
                }

                if (NativeUnlock.Key(profile) is { } existingKey)
                {
                    try { await SeedDirectoryStatesAsync(storage, existingKey, epoch, lifecycleCts, token).ConfigureAwait(false); }
                    finally { CryptographicOperations.ZeroMemory(existingKey); }
                }
                return false;
            }
            catch (Exception) when (IsEpochSuperseded(epoch))
            {
                lifecycleCts.Cancel();
                CleanupSupersededLocked(storage, profile);
                throw new OperationCanceledException(token);
            }
            finally
            {
                InitGate.Release();
            }
        }
    }

    private static async Task UnlockAndSeedStatesLockedAsync(
        string currentLang, HttpDemoVaultStorage storage, VaultProfile profile, long epoch, CancellationTokenSource lifecycleCts, CancellationToken cancellationToken)
    {
        ThrowIfLifecycleChanged(epoch, lifecycleCts, cancellationToken);
        var configBytes = await storage.ReadAllBytesAsync(VaultKeys.VaultConfigFile, cancellationToken).ConfigureAwait(false);
        _ = await storage.ReadAllBytesAsync(VaultKeys.MasterkeyFile, cancellationToken).ConfigureAwait(false);
        ThrowIfLifecycleChanged(epoch, lifecycleCts, cancellationToken);
        NativeVault.RememberConfig(storage.Location, Encoding.UTF8.GetString(configBytes));

        var key = VaultKeys.UnlockWithPassword(storage, DemoPassword);
        try
        {
            ThrowIfLifecycleChanged(epoch, lifecycleCts, cancellationToken);
            NativeUnlock.Unlock(profile, key, remember: false);
            try
            {
                await SeedDirectoryStatesAsync(storage, key, epoch, lifecycleCts, cancellationToken).ConfigureAwait(false);
                var superseded = false;
                lock (Gate)
                {
                    if (_lifecycleEpoch != epoch) superseded = true;
                    else _unlockedLanguage = currentLang;
                }
                if (superseded)
                {
                    lifecycleCts.Cancel();
                    throw new OperationCanceledException(cancellationToken);
                }
            }
            catch (OperationCanceledException error) when (Cancellation.IsRequested(error, cancellationToken))
            {
                NativeUnlock.Forget(profile);
                throw;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    /// <summary>
    /// Walks the demo vault's already-prefetched local directory metadata (zero network calls) so <c>✓</c>/<c>☁</c>
    /// states for both root items and subfolders are accurate immediately on first open and after refresh.
    /// </summary>
    private static async Task SeedDirectoryStatesAsync(
        HttpDemoVaultStorage storage, byte[] key, long epoch, CancellationTokenSource lifecycleCts, CancellationToken cancellationToken)
    {
        using var vault = new NativeVault(storage, key);
        var folders = new Queue<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        folders.Enqueue("");
        visited.Add("");
        while (folders.TryDequeue(out var folder))
        {
            ThrowIfLifecycleChanged(epoch, lifecycleCts, cancellationToken);
            var entries = await vault.ListAsync(folder, cancellationToken).ConfigureAwait(false);
            var items = entries.Select(e => new Explorer.VaultFsItem(e.Path, e.Name, e.IsDirectory, e.Size, e.ModifiedUtc, e.Version, e.ObjectId)).ToList();
            RecordDirectoryListingIfEpoch(epoch, lifecycleCts, cancellationToken, folder, items, storage);
            foreach (var entry in entries)
            {
                if (entry.IsDirectory && visited.Add(entry.Path))
                    folders.Enqueue(entry.Path);
            }
        }
    }

    /// <summary>Synchronous wrapper for tests and callers outside an async context.</summary>
    public static void EnsureInitializedAndUnlocked()
    {
        if (SynchronizationContext.Current is not null)
            Task.Run(() => EnsureInitializedAndUnlockedAsync()).GetAwaiter().GetResult();
        else
            EnsureInitializedAndUnlockedAsync().GetAwaiter().GetResult();
    }

    /// <summary>
    /// Locks and completely removes all trial/demo caches, local ciphertext mirrors, manifest hashes, opened temp
    /// extracts, search indexes, and the dev loopback server when transitioning to or starting in the Full version.
    /// </summary>
    public static void LockAndCleanUpOnLicense()
    {
        CancellationTokenSource previousCts;
        HttpDemoVaultStorage[] allStorages;
        lock (Gate)
        {
            _lifecycleEpoch++;
            previousCts = _lifecycleCts;
            _lifecycleCts = new CancellationTokenSource();
            DownloadedPaths.Clear();
            CachedExtracts.Clear();
            DirectoryListings.Clear();
            _unlockedLanguage = null;
            allStorages = [.. Storages.Values];
        }

        previousCts.Cancel();

#if !STORE_BUILD
        HttpDemoVaultStorage.StopDevLoopbackServer();
#endif

        foreach (var storage in allStorages)
        {
            storage.Forget("");
            NativeUnlock.Forget(new VaultProfile
            {
                Id = VaultId,
                Name = Loc.T("デモ保管庫"),
                EncryptedFolder = storage.Location
            });
            NativeVault.DeleteSearchIndex(storage.Location);
        }

        NativeUnlock.Forget(Profile);
        NativeVault.DeleteSearchIndex(Profile.EncryptedFolder);
        Explorer.OpenedFiles.CleanUpVault(VaultId);
        CleanUpLocalCacheFolder();
    }

    internal static void DeleteDirectorySafely(string root)
    {
        if (!Directory.Exists(root)) return;
        var folders = LocalCleanup.FoldersOf(root);
        foreach (var folder in folders)
        {
            NativeVault.DeleteSearchIndex(folder);
            try
            {
                foreach (var file in new DirectoryInfo(folder).EnumerateFiles())
                {
                    try
                    {
                        if (file.LinkTarget is null && file.IsReadOnly) file.IsReadOnly = false;
                        file.Delete();
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    {
                        Console.Error.WriteLine($"Could not delete demo cache file: {Windows.AppLog.Describe(error)}");
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"Could not enumerate demo cache folder: {Windows.AppLog.Describe(error)}");
            }
        }
        LocalCleanup.RemoveEmptyFolders(folders);
    }

    private static void CleanUpLocalCacheFolder()
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { LocalCacheRoot };
        var defaultLocal = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CryptDrive", "demo-vault");
        if (AppSettings.SandboxFolder is not { Length: > 0 })
            candidates.Add(defaultLocal);

        foreach (var root in candidates)
        {
            NativeVault.DeleteSearchIndex(root);
            DeleteDirectorySafely(root);
        }
    }
}
