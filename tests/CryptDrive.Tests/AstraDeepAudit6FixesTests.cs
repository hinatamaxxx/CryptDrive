using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using CryptDrive.Vault;
using CryptDrive.Windows;
using DokanNet;
using Vanara.PInvoke;
using Xunit;
using static Vanara.PInvoke.CldApi;
using DokanFileAccess = DokanNet.FileAccess;

namespace CryptDrive.Tests;

/// <summary>
/// Deterministic regression tests for the 6 curated CryptDrive fixes (C2-2, X-1, X-2, X-3, X-4, X-5).
/// </summary>
public sealed class AstraDeepAudit6FixesTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, "astra-6fixes-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private DriveVaultStorage CreateDriveStorage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".page") };

    private static string LongName(string prefix) => prefix + "-" + new string('a', 190) + ".txt";

    // ---------------------------------------------------------------- C2-2: FetchPlaceholders partial batch + _failedDirectories clear race

    [Fact]
    public async Task C2_2_fetch_placeholders_records_failed_directory_on_per_entry_and_overall_batch_failures()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "c2-2-fetch")).FullName;
        var entries = Enumerable.Range(0, 70)
            .Select(i => new VaultEntry($"dir/file-{i:D3}.txt", false, 10, DateTime.UtcNow, ObjectId: $"obj-{i}", Revision: $"rev-{i}"))
            .ToList();

        // Case 1: CfExecute returns S_OK overall, but entry #5 inside the 64-entry batch has individual Result = E_FAIL.
        await using var backend1 = new ListingOnlyBackend(entries);
        var fakePlaceholders1 = new FakeMadePlaceholderSystem();
        using var provider1 = new CloudFilesProvider(syncRoot, backend1)
        {
            VaultId = "v-c2-2-1",
            BaselineFile = Path.Combine(_root, "c2-2-1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders1,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                var tp = opParams.TransferPlaceholders;
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    var failedEntry = tp.EntriesProcessed == 0 && i == 5;
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)(failedEntry ? HRESULT.E_FAIL : HRESULT.S_OK));
                    Marshal.WriteInt64(ptr, (int)usnOffset, failedEntry ? 0L : 100L + i);
                }
                return HRESULT.S_OK;
            }
        };

        await provider1.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));

        Assert.Contains("dir", provider1.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-000.txt", out var b0) && b0 is not null);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-005.txt", out var b5) && b5 is null);
        Assert.True(provider1.SyncState.TryGetKnownBaseline("dir/file-069.txt", out var b69) && b69 is not null);

        // Case 2: Non-last batch fails overall (HRESULT.E_FAIL): only CreateUsn != 0 entries record baselines; last batch also fails overall.
        await using var backend2 = new ListingOnlyBackend(entries);
        var fakePlaceholders2 = new FakeMadePlaceholderSystem();
        var calls = 0;
        using var provider2 = new CloudFilesProvider(syncRoot, backend2)
        {
            VaultId = "v-c2-2-2",
            BaselineFile = Path.Combine(_root, "c2-2-2.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders2,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                calls++;
                var tp = opParams.TransferPlaceholders;
                if (tp.PlaceholderCount == 0) return HRESULT.S_OK; // catch fallback completion
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    // On batch 1: entry 0 succeeded with CreateUsn != 0; entry 1 has S_OK but CreateUsn == 0 (must NOT get baseline).
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)(i <= 1 ? HRESULT.S_OK : HRESULT.E_FAIL));
                    Marshal.WriteInt64(ptr, (int)usnOffset, (tp.EntriesProcessed == 0 && i == 0) ? 777L : 0L);
                }
                return HRESULT.E_FAIL;
            }
        };

        await provider2.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));

        Assert.Equal(3, calls); // batch 1 + batch 2 (throws on isLast) + catch error completion
        Assert.Contains("dir", provider2.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-000.txt", out var b20) && b20 is not null);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-001.txt", out var b21) && b21 is null);
        Assert.True(provider2.SyncState.TryGetKnownBaseline("dir/file-064.txt", out var b264) && b264 is null);

        // Case 3 (D8): Error 363 (0x8007016B) only on batch & per-entry results must NOT be enqueued for every-minute retry.
        await using var backend3 = new ListingOnlyBackend(entries.Take(5).ToList());
        var fakePlaceholders3 = new FakeMadePlaceholderSystem();
        var error363 = new HRESULT(unchecked((int)0x8007016B));
        using var provider3 = new CloudFilesProvider(syncRoot, backend3)
        {
            VaultId = "v-c2-2-3",
            BaselineFile = Path.Combine(_root, "c2-2-3.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            Placeholders = fakePlaceholders3,
            ExecutePlaceholderTransferForTesting = (in CF_OPERATION_INFO _, ref CF_OPERATION_PARAMETERS opParams) =>
            {
                var tp = opParams.TransferPlaceholders;
                if (tp.PlaceholderCount == 0) return HRESULT.S_OK;
                var stride = Marshal.SizeOf<CF_PLACEHOLDER_CREATE_INFO>();
                var basePtr = (IntPtr)tp.PlaceholderArray;
                var resultOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.Result));
                var usnOffset = Marshal.OffsetOf<CF_PLACEHOLDER_CREATE_INFO>(nameof(CF_PLACEHOLDER_CREATE_INFO.CreateUsn));
                for (var i = 0; i < (int)tp.PlaceholderCount; i++)
                {
                    var ptr = IntPtr.Add(basePtr, i * stride);
                    Marshal.WriteInt32(ptr, (int)resultOffset, (int)error363);
                    Marshal.WriteInt64(ptr, (int)usnOffset, 0L);
                }
                return error363;
            }
        };

        await provider3.FetchPlaceholdersForTestingAsync(MakeCallbackInfo(syncRoot, "dir"));
        Assert.DoesNotContain("dir", provider3.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task C2_2_refresh_round_removes_only_snapshotted_failed_directories_preserving_concurrent_additions()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "c2-2-refresh")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "stale-dir"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "concurrent-dir"));

        var visited = new List<string>();
        await using var backend = new ListingOnlyBackend([], onList: dir => visited.Add(dir));

        CloudFilesProvider? provider = null;
        var feedCall = 0;
        provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-c2-2-race",
            BaselineFile = Path.Combine(_root, "c2-2-race.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ =>
            {
                var n = Interlocked.Increment(ref feedCall);
                return Task.FromResult<IReadOnlyCollection<string>?>(n == 1 ? null : []);
            },
            AfterFailedDirectoriesSnapshotForTesting = () =>
            {
                if (feedCall == 2)
                    provider!.MarkFailedDirectoryForTesting("concurrent-dir");
            }
        };
        using (provider)
        {
            // Round 1: full look sets _lastFullLookUtc.
            Assert.True(await provider.FirstRefreshAsync());
            visited.Clear();

            // Seed "stale-dir" as failed before Round 2; "concurrent-dir" arrives AFTER snapshot and BEFORE drain.
            provider.MarkFailedDirectoryForTesting("stale-dir");
            Assert.True(await provider.RefreshRoundAsync());

            Assert.Contains("stale-dir", visited, StringComparer.OrdinalIgnoreCase);
            Assert.DoesNotContain("stale-dir", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);
            Assert.Contains("concurrent-dir", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

            // Round 3: "concurrent-dir" MUST be reconciled because Round 2 did not wipe it with Clear().
            visited.Clear();
            Assert.True(await provider.RefreshRoundAsync());
            Assert.Contains("concurrent-dir", visited, StringComparer.OrdinalIgnoreCase);
            Assert.Empty(provider.FailedDirectoriesForTesting);
        }
    }

    // ---------------------------------------------------------------- X-1: 0-byte corrupted header authentication

    [Fact]
    public async Task X1_corrupted_zero_byte_file_header_is_never_marked_in_sync_by_refresh_round()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x1-vault")).FullName;
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "x1-sync")).FullName;
        var key = RandomNumberGenerator.GetBytes(64);
        using var vault = new NativeVault(vaultDir, key);
        await using var backend = new NativeVaultBackend(vault);

        // Create both a valid 0-byte file and a 0-byte file whose 68-byte header MAC is corrupted.
        await backend.PutFileAsync("good-empty.txt", new MemoryStream([]));
        await backend.PutFileAsync("corrupt-empty.txt", new MemoryStream([]));

        var corruptCipherRel = vault.CiphertextFile("corrupt-empty.txt");
        Assert.NotNull(corruptCipherRel);
        var corruptCipherFull = Path.Combine(vaultDir, corruptCipherRel.Replace('/', Path.DirectorySeparatorChar));
        var cipherBytes = await File.ReadAllBytesAsync(corruptCipherFull);
        Assert.Equal(CryptomatorFormat.HeaderSize, cipherBytes.Length);
        cipherBytes[^1] ^= 0xFF; // Corrupt the AES-GCM header tag while keeping 68-byte length (PlaintextSize == 0).
        await File.WriteAllBytesAsync(corruptCipherFull, cipherBytes);

        // Place matching 0-byte plain local files with no baseline so ReconcileDirectoryAsync runs RemotePlainSha256Async.
        await File.WriteAllBytesAsync(Path.Combine(syncRoot, "good-empty.txt"), []);
        await File.WriteAllBytesAsync(Path.Combine(syncRoot, "corrupt-empty.txt"), []);

        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-x1",
            BaselineFile = Path.Combine(_root, "x1.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ => Task.FromResult<IReadOnlyCollection<string>?>(null)
        };

        Assert.True(await provider.FirstRefreshAsync());

        // Valid 0-byte file authenticates its header and records a baseline.
        Assert.True(provider.SyncState.TryGetKnownBaseline("good-empty.txt", out var goodBaseline));
        Assert.NotNull(goodBaseline);
        Assert.Equal(0, goodBaseline.Length);

        // Corrupted 0-byte file MUST fail header authentication (RemotePlainSha256Async -> null) and NEVER record a baseline.
        Assert.True(provider.SyncState.TryGetKnownBaseline("corrupt-empty.txt", out var corruptBaseline));
        Assert.Null(corruptBaseline);
    }

    // ---------------------------------------------------------------- X-2: dirid.c9r / name.c9s real folder protection

    [Fact]
    public async Task X2_drive_storage_does_not_delete_folder_containing_subfolder_named_dirid_c9r()
    {
        using var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "target-dir", true);
        var fakeDirIdFolder = drive.Add(folder.Id, "dirid.c9r", true);
        var innerFile = drive.Add(fakeDirIdFolder.Id, "precious.bin", false, "keep"u8.ToArray());

        using var storage = CreateDriveStorage(drive);
        Assert.False(await storage.DeleteEmptyDirectoryAsync("target-dir", "dirid.c9r"));
        Assert.False(folder.Trashed);
        Assert.False(fakeDirIdFolder.Trashed);
        Assert.False(innerFile.Trashed);
    }

    [Fact]
    public async Task X2_drive_storage_does_not_delete_folder_when_suppressed_subfolder_named_dirid_c9r_is_live()
    {
        using var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "target-dir", true);
        var fakeDirIdFolder = drive.Add(folder.Id, "dirid.c9r", true);
        var innerFile = drive.Add(fakeDirIdFolder.Id, "precious.bin", false, "keep"u8.ToArray());

        using var storage = CreateDriveStorage(drive);
        // Simulate Drive consistency cache suppression: trash via storage, then restore directly on Drive server.
        await storage.DeleteAsync("target-dir/dirid.c9r");
        Assert.True(fakeDirIdFolder.Trashed);
        fakeDirIdFolder.Trashed = false;

        // HasLiveChildAsync sees fakeDirIdFolder suppressed by _trashedAt; MUST verify live via api.GetAsync instead of skipping!
        Assert.False(await storage.DeleteEmptyDirectoryAsync("target-dir", "dirid.c9r"));
        Assert.False(folder.Trashed);
        Assert.False(fakeDirIdFolder.Trashed);
        Assert.False(innerFile.Trashed);
    }

    [Fact]
    public async Task X2_native_vault_does_not_delete_directory_whose_cipher_folder_has_dirid_c9r_subfolder()
    {
        using var drive = new MemoryDrive();
        var key = RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = CreateDriveStorage(drive);
        using var vault = new NativeVault(storage, key);
        await vault.CreateDirectoryAsync("sub");

        var cipherDir = vault.CiphertextDirectory("sub");
        Assert.NotNull(cipherDir);
        // Replace dirid.c9r file with a real subfolder named dirid.c9r holding user data.
        await storage.DeleteAsync(cipherDir + "/dirid.c9r");
        await storage.CreateDirectoryAsync(cipherDir + "/dirid.c9r");
        await storage.WriteAllBytesAsync(cipherDir + "/dirid.c9r/precious.bin", "keep"u8.ToArray());

        Assert.False(await vault.DeleteEmptyDirectoryAsync("sub"));
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("sub"));
        Assert.True(await storage.FileExistsAsync(cipherDir + "/dirid.c9r/precious.bin"));
    }

    [Fact]
    public async Task X2_native_vault_does_not_treat_name_c9s_subfolder_as_empty_marker_on_create_or_delete()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x2-name-c9s")).FullName;
        var key = RandomNumberGenerator.GetBytes(64);
        using var format = new CryptomatorFormat(key);
        var longDirName = LongName("dir-x2");
        var encrypted = format.EncryptName(longDirName, "") + ".c9r";
        var shortened = CryptomatorFormat.ShortenedName(encrypted);

        using var baseLocal = new LocalVaultStorage(vaultDir);
        IVaultStorage baseStorage = baseLocal;
        using var storage = new NoEmptyDeleteStorageWrapper(baseLocal);
        using var vault = new NativeVault(storage, key);

        var rootCipher = format.DirectoryPath("");
        await baseStorage.CreateDirectoryAsync(rootCipher);
        var nodePath = rootCipher + "/" + shortened;

        // 1. CreateDirectoryCoreAsync must refuse to take over a .c9s folder containing a real subfolder named name.c9s.
        await baseStorage.CreateDirectoryAsync(nodePath + "/name.c9s");
        await baseStorage.WriteAllBytesAsync(nodePath + "/name.c9s/precious.bin", "keep"u8.ToArray());
        await Assert.ThrowsAsync<IOException>(() => vault.CreateDirectoryAsync(longDirName));
        Assert.True(await baseStorage.FileExistsAsync(nodePath + "/name.c9s/precious.bin"));

        // 2. DeleteDirectoryMarkerNodeAsync fallback (for non-Local/Drive storage) must actually be reached and refuse
        //    when the remaining entry inside the .c9s marker folder is a real subfolder named name.c9s.
        var dirId = Guid.NewGuid().ToString();
        var childCipher = format.DirectoryPath(dirId);
        await baseStorage.CreateDirectoryAsync(childCipher);
        await baseStorage.WriteAllBytesAsync(nodePath + "/dir.c9r", Encoding.UTF8.GetBytes(dirId));

        Assert.False(await vault.DeleteEmptyDirectoryAsync(longDirName));
        // Confirm DeleteEmptyDirectoryNodeCoreAsync deleted childCipher and entered DeleteDirectoryMarkerNodeAsync
        // (which deleted dir.c9r before refusing to delete nodePath because name.c9s is a real directory).
        Assert.False(await baseStorage.DirectoryExistsAsync(childCipher));
        Assert.False(await baseStorage.FileExistsAsync(nodePath + "/dir.c9r"));
        Assert.True(await baseStorage.FileExistsAsync(nodePath + "/name.c9s/precious.bin"));
    }

    // ---------------------------------------------------------------- X-3: Unversioned .c9s file deletion scope

    [Fact]
    public async Task X3_local_unversioned_shortened_file_deletes_preserve_unexpected_siblings_in_c9s_container()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-local")).FullName;
        var key = RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        // Case 1: DeleteCoreAsync (DeleteAsync on a long-name file)
        var longFile1 = LongName("direct-del");
        await vault.WriteAsync(longFile1, new MemoryStream("payload-1"u8.ToArray()));
        var contents1 = vault.CiphertextFile(longFile1)!;
        var node1 = VaultStorage.Parent(contents1);
        await storage.WriteAllBytesAsync(node1 + "/symlink.c9r", "do-not-delete"u8.ToArray());

        await vault.DeleteAsync(longFile1);
        Assert.False(await storage.FileExistsAsync(contents1));
        Assert.True(await storage.FileExistsAsync(node1 + "/symlink.c9r"));

        // Case 2: DeleteDirectoryNodeRecursiveAsync (DeleteAsync on a parent folder containing a long-name file with extra sibling)
        await vault.CreateDirectoryAsync("folder");
        var longFile2 = "folder/" + LongName("recursive-del");
        await vault.WriteAsync(longFile2, new MemoryStream("payload-2"u8.ToArray()));
        var contents2 = vault.CiphertextFile(longFile2)!;
        var node2 = VaultStorage.Parent(contents2);
        await storage.WriteAllBytesAsync(node2 + "/symlink.c9r", "do-not-delete-2"u8.ToArray());

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("folder"));
        Assert.False(await storage.FileExistsAsync(contents2));
        Assert.True(await storage.FileExistsAsync(node2 + "/symlink.c9r"));

        // Case 3: DeletePhysicalFileAsync with Version == null
        var longFile3 = LongName("phys-del");
        await vault.WriteAsync(longFile3, new MemoryStream("payload-3"u8.ToArray()));
        var contents3 = vault.CiphertextFile(longFile3)!;
        var node3 = VaultStorage.Parent(contents3);
        await storage.WriteAllBytesAsync(node3 + "/extra.c9r", "do-not-delete-3"u8.ToArray());

        await vault.DeletePhysicalFileAsync(new NativeVault.PhysicalDeleteFile(
            longFile3, longFile3, "", node3, Version: null, Size: 9, ModifiedUtc: DateTime.UtcNow));
        Assert.False(await storage.FileExistsAsync(contents3));
        Assert.True(await storage.FileExistsAsync(node3 + "/extra.c9r"));
    }

    [Fact]
    public async Task X3_ambiguous_c9s_node_with_both_dir_c9r_and_contents_c9r_is_refused_and_preserved()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-ambiguous")).FullName;
        var key = RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        await vault.CreateDirectoryAsync("ambig-parent");
        var longFile = "ambig-parent/" + LongName("both-markers");
        await vault.WriteAsync(longFile, new MemoryStream("payload"u8.ToArray()));
        var contents = vault.CiphertextFile(longFile)!;
        var node = VaultStorage.Parent(contents);
        // Inject dir.c9r alongside contents.c9r to make the .c9s container ambiguous.
        await storage.WriteAllBytesAsync(node + "/dir.c9r", Encoding.UTF8.GetBytes(Guid.NewGuid().ToString()));

        // Recursive delete of parent sees contents.c9r in EntriesAsync and MUST refuse instead of deleting the ambiguous .c9s node.
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("ambig-parent"));
        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));

        // DeletePhysicalFileAsync (both unversioned and versioned) MUST also refuse!
        var found = await storage.FindAsync(contents);
        Assert.NotNull(found);
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(longFile, Path.GetFileName(longFile), vault.DirectoryId("ambig-parent")!, node, Version: null, Size: 7, ModifiedUtc: DateTime.UtcNow)));
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(longFile, Path.GetFileName(longFile), vault.DirectoryId("ambig-parent")!, node, Version: found.Version, Size: 7, ModifiedUtc: DateTime.UtcNow, ObjectId: found.ObjectId)));
        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));
    }

    [Fact]
    public async Task X3_direct_delete_of_ambiguous_c9s_node_does_not_delete_referenced_folder_children()
    {
        var vaultDir = Directory.CreateDirectory(Path.Combine(_root, "x3-ambiguous-direct")).FullName;
        var key = RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = new LocalVaultStorage(vaultDir);
        using var vault = new NativeVault(storage, key);

        // Real populated folder whose directory ID will be pointed to by an ambiguous .c9s node's dir.c9r.
        await vault.CreateDirectoryAsync("referenced-folder");
        await vault.WriteAsync("referenced-folder/precious-1.txt", new MemoryStream("keep-1"u8.ToArray()));
        await vault.CreateDirectoryAsync("referenced-folder/nested");
        await vault.WriteAsync("referenced-folder/nested/precious-2.txt", new MemoryStream("keep-2"u8.ToArray()));
        var referencedDirId = vault.DirectoryId("referenced-folder")!;

        var longAmbiguous = LongName("direct-ambiguous");
        await vault.WriteAsync(longAmbiguous, new MemoryStream("payload"u8.ToArray()));
        var contents = vault.CiphertextFile(longAmbiguous)!;
        var node = VaultStorage.Parent(contents);
        // Inject dir.c9r pointing to referenced-folder alongside contents.c9r.
        await storage.WriteAllBytesAsync(node + "/dir.c9r", Encoding.UTF8.GetBytes(referencedDirId));

        // Direct DeleteAsync (DeleteCoreAsync -> would enter directory branch without upfront ambiguity check) MUST refuse
        // BEFORE deleting any child of referenced-folder!
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync(longAmbiguous));

        Assert.True(await storage.FileExistsAsync(contents));
        Assert.True(await storage.FileExistsAsync(node + "/dir.c9r"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/nested/precious-2.txt"));

        // CollectFolderDeletePlanAsync MUST NOT plan any child of referenced-folder either.
        var plan = await vault.CollectFolderDeletePlanAsync(longAmbiguous);
        Assert.Empty(plan.Files);
        Assert.Empty(plan.SubfoldersPostOrder);
        Assert.Null(plan.Root);

        // Deleting a child path through an ambiguous .c9s ancestor MUST refuse and preserve referenced-folder/precious-1.txt
        // (both via WalkAsync directory traversal and via AreAncestorsIntactAsync direct ancestor verification).
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => vault.DeleteAsync(longAmbiguous + "/precious-1.txt"));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));

        var preciousCipher = vault.CiphertextFile("referenced-folder/precious-1.txt")!;
        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(
            new NativeVault.PhysicalDeleteFile(
                longAmbiguous + "/precious-1.txt",
                "precious-1.txt",
                referencedDirId,
                preciousCipher,
                Version: null,
                Size: 6,
                ModifiedUtc: DateTime.UtcNow,
                Ancestors: [new NativeVault.AncestorLink(node, referencedDirId)])));
        Assert.NotNull(await vault.FindAsync("referenced-folder/precious-1.txt"));

        // Direct DeleteEmptyDirectoryAsync on an ambiguous .c9s node pointing to a real empty folder MUST NOT delete its cipher folder.
        await vault.CreateDirectoryAsync("referenced-empty");
        var emptyDirId = vault.DirectoryId("referenced-empty")!;
        var emptyCipher = vault.CiphertextDirectory("referenced-empty")!;
        var longAmbiguousEmpty = LongName("direct-ambiguous-empty");
        await vault.WriteAsync(longAmbiguousEmpty, new MemoryStream("payload-empty"u8.ToArray()));
        var emptyContents = vault.CiphertextFile(longAmbiguousEmpty)!;
        var emptyNode = VaultStorage.Parent(emptyContents);
        await storage.WriteAllBytesAsync(emptyNode + "/dir.c9r", Encoding.UTF8.GetBytes(emptyDirId));

        Assert.False(await vault.DeleteEmptyDirectoryAsync(longAmbiguousEmpty));
        Assert.True(await storage.DirectoryExistsAsync(emptyCipher));
        Assert.True(await storage.FileExistsAsync(emptyCipher + "/dirid.c9r"));
        Assert.True(await storage.FileExistsAsync(emptyContents));
        Assert.True(await storage.FileExistsAsync(emptyNode + "/dir.c9r"));
    }

    [Fact]
    public async Task X3_drive_unversioned_shortened_file_delete_preserves_siblings_and_cleans_up_clean_c9s()
    {
        using var drive = new MemoryDrive();
        var key = RandomNumberGenerator.GetBytes(64);
        using IVaultStorage storage = CreateDriveStorage(drive);
        using var vault = new NativeVault(storage, key);

        // 1. .c9s with unexpected sibling: only contents.c9r is trashed; .c9s container and sibling stay intact.
        var longWithSibling = LongName("drive-sibling");
        await vault.WriteAsync(longWithSibling, new MemoryStream("abc"u8.ToArray()));
        var contents1 = vault.CiphertextFile(longWithSibling)!;
        var node1 = VaultStorage.Parent(contents1);
        await storage.WriteAllBytesAsync(node1 + "/symlink.c9r", "keep"u8.ToArray());

        await vault.DeleteAsync(longWithSibling);
        Assert.False(await storage.FileExistsAsync(contents1));
        Assert.True(await storage.FileExistsAsync(node1 + "/symlink.c9r"));
        Assert.True(await storage.DirectoryExistsAsync(node1));

        // 2. Clean .c9s (only name.c9s + contents.c9r): both contents.c9r and the .c9s container are cleaned up.
        var longClean = LongName("drive-clean");
        await vault.WriteAsync(longClean, new MemoryStream("def"u8.ToArray()));
        var contents2 = vault.CiphertextFile(longClean)!;
        var node2 = VaultStorage.Parent(contents2);

        await vault.DeleteAsync(longClean);
        Assert.False(await storage.FileExistsAsync(contents2));
        Assert.False(await storage.DirectoryExistsAsync(node2));
    }

    // ---------------------------------------------------------------- X-4: Dokan >16 MiB Pipe ZeroingMemoryPool

    [Fact]
    public async Task X4_zeroing_memory_pool_wipes_buffers_before_returning_and_matches_shared_max_buffer_size()
    {
        Assert.Equal(MemoryPool<byte>.Shared.MaxBufferSize, ZeroingMemoryPool.Instance.MaxBufferSize);

        using var tracking = new TrackingMemoryPool();
        var zeroing = new ZeroingMemoryPool(tracking);
        Assert.Equal(tracking.MaxBufferSize, zeroing.MaxBufferSize);

        // Direct owner lifecycle: non-zero bytes are wiped before inner.Dispose(), double-dispose is safe, post-dispose throws.
        var owner = zeroing.Rent(4096);
        owner.Memory.Span.Fill(0xA5);
        owner.Dispose();
        owner.Dispose(); // idempotent
        Assert.Throws<ObjectDisposedException>(() => _ = owner.Memory);
        Assert.Equal(1, tracking.RentedCount);
        Assert.Equal(1, tracking.DisposedCount);
        Assert.Equal(0, tracking.NonZeroDisposedCount);

        // Pipe lifecycle: write and consume data across multiple segments, assert every returned segment is zeroed.
        var pipe = new Pipe(new PipeOptions(pool: zeroing, pauseWriterThreshold: 64 * 1024, resumeWriterThreshold: 32 * 1024, useSynchronizationContext: false));
        var payload = new byte[128 * 1024];
        Array.Fill(payload, (byte)0x5C);
        var writerTask = Task.Run(async () =>
        {
            await pipe.Writer.WriteAsync(payload);
            await pipe.Writer.CompleteAsync();
        });
        long totalRead = 0;
        while (true)
        {
            var result = await pipe.Reader.ReadAsync();
            totalRead += result.Buffer.Length;
            pipe.Reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writerTask;

        Assert.Equal(payload.Length, totalRead);
        Assert.True(tracking.RentedCount > 1);
        Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
        Assert.Equal(0, tracking.NonZeroDisposedCount);
    }

    [Fact]
    public async Task X4_dokan_streaming_write_over_16MiB_zeros_every_returned_pipe_buffer_and_preserves_integrity()
    {
        var vaultDir = Path.Combine(_root, "x4-dokan-vault");
        CryptomatorVaultCreator.Create(vaultDir, "test-pass");
        var key = VaultKeys.UnlockWithPassword(vaultDir, "test-pass");
        using var vault = new NativeVault(vaultDir, key);
        CryptographicOperations.ZeroMemory(key);
        await using var backend = new NativeVaultBackend(vault);

        using var tracking = new TrackingMemoryPool();
        DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = tracking;
        try
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ZeroPool Vault", cts.Token);

            const int totalLarge = 17 * 1024 * 1024;
            const int chunkSize = 1024 * 1024;
            var info = new FakeDokanFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\secret-stream.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\secret-stream.bin", totalLarge, info));

            using var expectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[chunkSize];
            for (var i = 0; i < totalLarge / chunkSize; i++)
            {
                Array.Fill(chunk, (byte)((i * 29 + 7) | 1)); // guaranteed non-zero secret plaintext
                expectedHash.AppendData(chunk);
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\secret-stream.bin", chunk, out var written, (long)i * chunkSize, info));
                Assert.Equal(chunkSize, written);
            }
            ops.Cleanup("\\secret-stream.bin", info);
            ops.CloseFile("\\secret-stream.bin", info);

            Assert.True(tracking.RentedCount > 0, "Pipe must rent from ZeroingMemoryPool (never fall back to ArrayPool.Shared).");
            Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
            Assert.Equal(0, tracking.NonZeroDisposedCount);

            var expectedSha = Convert.ToHexString(expectedHash.GetHashAndReset());
            using var verify = new MemoryStream();
            await backend.ReadFileAsync("secret-stream.bin", verify);
            Assert.Equal(totalLarge, verify.Length);
            Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(verify.ToArray())));
        }
        finally
        {
            DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = null;
        }
    }

    [Fact]
    public async Task X4_dokan_abort_during_active_pipe_read_preserves_reader_ownership_and_zeros_all_segments_on_exit()
    {
        var readerEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseReader = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var readerObservedCancel = false;

        await using var backend = new BlockingStreamingUploadBackend(async (stream, ct) =>
        {
            var buf = new byte[64 * 1024];
            var n = await stream.ReadAsync(buf, ct).ConfigureAwait(false);
            Assert.True(n > 0);
            Assert.All(buf.AsSpan(0, n).ToArray(), static b => Assert.Equal((byte)0x5C, b));
            readerEntered.TrySetResult();

            // Hold reader active while WriteSession.Abort() runs on the writer thread.
            await releaseReader.Task.ConfigureAwait(false);
            try
            {
                while (await stream.ReadAsync(buf, ct).ConfigureAwait(false) > 0) { }
            }
            catch (OperationCanceledException)
            {
                readerObservedCancel = true;
                throw;
            }
            ct.ThrowIfCancellationRequested();
        });

        using var tracking = new TrackingMemoryPool();
        DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = tracking;
        try
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "AbortRace Vault", cts.Token);

            const long declaredLarge = 17L * 1024 * 1024;
            var info = new FakeDokanFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\abort-race.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\abort-race.bin", declaredLarge, info));

            var payload = new byte[2 * 1024 * 1024];
            Array.Fill(payload, (byte)0x5C);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\abort-race.bin", payload, out var written, 0, info));
            Assert.Equal(payload.Length, written);

            await readerEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Trigger WriteSession.Poison() -> WriteSession.Abort() via backward seek while upload task is mid-read.
            var seekStatus = ops.WriteFile("\\abort-race.bin", payload.AsSpan(0, 4096).ToArray(), out _, 0, info);
            Assert.Equal(DokanResult.NotImplemented, seekStatus);

            // Single-reader ownership contract: Abort() MUST NOT complete PipeReader (and prematurely zero/return queued
            // segments) while the upload reader task is still active!
            Assert.True(tracking.RentedCount > 0);
            Assert.True(tracking.DisposedCount < tracking.RentedCount,
                $"Abort() must not dispose queued PipeReader segments while upload reader is active (rented={tracking.RentedCount}, disposed={tracking.DisposedCount}).");

            // Release the upload reader; its finally block must complete PipeReader exactly once and zero all segments.
            releaseReader.TrySetResult();
            ops.Cleanup("\\abort-race.bin", info);
            ops.CloseFile("\\abort-race.bin", info);

            Assert.True(readerObservedCancel);
            Assert.Equal(tracking.RentedCount, tracking.DisposedCount);
            Assert.Equal(0, tracking.NonZeroDisposedCount);
        }
        finally
        {
            releaseReader.TrySetResult();
            DokanUsbDriveProvider.PipeBackingPoolForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- X-5: Crypto ZeroMemory discipline & compatibility

    [Fact]
    public void X5_crypto_name_siv_s2v_and_masterkey_file_wipe_sensitive_working_buffers()
    {
        static bool CallsZeroMemoryInHandler(MethodInfo method)
        {
            var body = method.GetMethodBody();
            Assert.NotNull(body);
            var il = body.GetILAsByteArray();
            Assert.NotNull(il);
            var module = method.Module;

            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags is not (ExceptionHandlingClauseOptions.Finally or ExceptionHandlingClauseOptions.Clause))
                    continue;
                var end = clause.HandlerOffset + clause.HandlerLength;
                for (var i = clause.HandlerOffset; i + 4 < end; i++)
                {
                    if (il[i] != 0x28) continue;
                    var token = BitConverter.ToInt32(il, i + 1);
                    try
                    {
                        var target = module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments());
                        if (target?.DeclaringType == typeof(CryptographicOperations) && target.Name == nameof(CryptographicOperations.ZeroMemory))
                            return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        static bool CallsMethodInsideProtectedTry(MethodInfo method, string targetName)
        {
            var body = method.GetMethodBody();
            Assert.NotNull(body);
            var il = body.GetILAsByteArray();
            Assert.NotNull(il);
            var module = method.Module;

            foreach (var clause in body.ExceptionHandlingClauses)
            {
                if (clause.Flags != ExceptionHandlingClauseOptions.Finally) continue;
                var end = clause.TryOffset + clause.TryLength;
                for (var i = clause.TryOffset; i + 4 < end; i++)
                {
                    if (il[i] != 0x28) continue;
                    var token = BitConverter.ToInt32(il, i + 1);
                    try
                    {
                        var target = module.ResolveMethod(token, method.DeclaringType?.GetGenericArguments(), method.GetGenericArguments());
                        if (target?.Name == targetName) return true;
                    }
                    catch { }
                }
            }
            return false;
        }

        const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static;
        var encryptNameRaw = typeof(CryptomatorFormat).GetMethod("EncryptNameRaw", Any)!;
        var decryptName = typeof(CryptomatorFormat).GetMethod(nameof(CryptomatorFormat.DecryptName), Any)!;
        var sivDecrypt = typeof(CryptomatorFormat).GetMethod("SivDecrypt", Any)!;
        var s2v = typeof(CryptomatorVaultCreator).GetMethod("S2V", Any)!;
        var cmac = typeof(CryptomatorVaultCreator).GetMethod(nameof(CryptomatorVaultCreator.Cmac), Any)!;
        var masterkeyFile = typeof(CryptomatorVaultCreator).GetMethod(nameof(CryptomatorVaultCreator.MasterkeyFile), Any)!;

        Assert.True(CallsZeroMemoryInHandler(encryptNameRaw), "EncryptNameRaw must ZeroMemory plaintext UTF-8 bytes in finally.");
        Assert.True(CallsZeroMemoryInHandler(decryptName), "DecryptName must ZeroMemory decrypted plaintext bytes in finally.");
        Assert.True(CallsZeroMemoryInHandler(sivDecrypt), "SivDecrypt must ZeroMemory plaintext working array on auth failure / exception.");
        Assert.True(CallsZeroMemoryInHandler(s2v), "S2V must ZeroMemory intermediate working arrays in finally.");
        Assert.True(CallsZeroMemoryInHandler(cmac), "Cmac must ZeroMemory subkeys and intermediate block buffers in finally.");
        Assert.True(CallsMethodInsideProtectedTry(masterkeyFile, nameof(CryptomatorVaultCreator.Scrypt)),
            "MasterkeyFile must call Scrypt inside try so passwordBytes are wiped on exception.");
    }

    [Fact]
    public void X5_crypto_roundtrips_tamper_rejection_and_caller_buffer_immutability_are_preserved()
    {
        var encKey = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(32);
        var encKeyCopy = encKey.ToArray();
        var macKeyCopy = macKey.ToArray();

        // Short (<16B), exact (16B), and long (>=32B, multi-block CMAC) UTF-8 names + Japanese NFC/NFD.
        using var format = new CryptomatorFormat(encKey, macKey);
        foreach (var name in new[]
        {
            "a.txt",
            "0123456789abcdef",
            "0123456789abcdef0123456789abcdef",
            "0123456789abcdef0123456789abcdef-long-secret-filename-over-48-bytes.docx",
            "秘密ファイル-日本語-0123456789.docx",
            "がぎぐげご.txt".Normalize(NormalizationForm.FormD)
        })
        {
            var cipher = format.EncryptNameRaw(name, "parent-id-123");
            Assert.Equal(name, format.DecryptName(cipher, "parent-id-123"));

            // Tampering ciphertext / tag must throw CryptographicException without corrupting keys.
            var raw = Convert.FromBase64String(cipher.Replace('-', '+').Replace('_', '/'));
            raw[0] ^= 0x01;
            var tampered = Convert.ToBase64String(raw).Replace('+', '-').Replace('/', '_');
            Assert.Throws<CryptographicException>(() => format.DecryptName(tampered, "parent-id-123"));
            Assert.Equal(name, format.DecryptName(cipher, "parent-id-123"));
        }

        // RFC 4493 Section 4 official AES-128 CMAC test vectors (0B, 16B, 40B, 64B) ensure bit-exact compatibility.
        var rfcKey = Convert.FromHexString("2b7e151628aed2a6abf7158809cf4f3c");
        var rfcMsg64 = Convert.FromHexString(
            "6bc1bee22e409f96e93d7e117393172aae2d8a571e03ac9c9eb76fac45af8e51" +
            "30c81c46a35ce411e5fbc1191a0a52eff69f2445df4f9b17ad2b417be66c3710");
        Assert.Equal("BB1D6929E95937287FA37D129B756746", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, [])));
        Assert.Equal("070A16B46B4D4144F79BDD9DD04A287C", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64[..16])));
        Assert.Equal("DFA66747DE9AE63030CA32611497C827", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64[..40])));
        Assert.Equal("51F0BEBF7E3B9D92FC49741779363CFE", Convert.ToHexString(CryptomatorVaultCreator.Cmac(rfcKey, rfcMsg64)));

        // Caller-owned buffers passed to SivEncrypt must not be zeroed or mutated.
        var plain = "do-not-mutate-caller-buffer-1234567890"u8.ToArray();
        var plainCopy = plain.ToArray();
        var aad = "aad-dir-id"u8.ToArray();
        var aadCopy = aad.ToArray();
        var encrypted = CryptomatorVaultCreator.SivEncrypt(macKey, encKey, plain, aad);
        Assert.Equal(plainCopy, plain);
        Assert.Equal(aadCopy, aad);
        Assert.Equal(encKeyCopy, encKey);
        Assert.Equal(macKeyCopy, macKey);
        Assert.Equal(16 + plain.Length, encrypted.Length);

        // MasterkeyFile round-trip & exception path (invalid cost).
        var salt = RandomNumberGenerator.GetBytes(8);
        Assert.Throws<ArgumentException>(() => CryptomatorVaultCreator.MasterkeyFile("secret-pw", encKey, macKey, salt, cost: 3));
        var json = CryptomatorVaultCreator.MasterkeyFile("secret-pw", encKey, macKey, salt, cost: 16);
        var (unwrappedEnc, unwrappedMac) = CryptomatorVaultCreator.Unlock(json, "secret-pw");
        Assert.Equal(encKeyCopy, unwrappedEnc);
        Assert.Equal(macKeyCopy, unwrappedMac);
    }

    // ---------------------------------------------------------------- Helpers

    private static CF_CALLBACK_INFO MakeCallbackInfo(string syncRoot, string relativeDirectory)
    {
        var rootWithoutDrive = syncRoot.Length >= 2 && syncRoot[1] == ':' ? syncRoot[2..] : syncRoot;
        var norm = string.IsNullOrEmpty(relativeDirectory)
            ? rootWithoutDrive
            : rootWithoutDrive.TrimEnd('\\') + "\\" + relativeDirectory.Replace('/', '\\');
        return new CF_CALLBACK_INFO
        {
            StructSize = (uint)Marshal.SizeOf<CF_CALLBACK_INFO>(),
            NormalizedPath = norm
        };
    }

    private sealed class ListingOnlyBackend(IReadOnlyList<VaultEntry> entries, Action<string>? onList = null) : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string relativeDirectory, CancellationToken cancellationToken = default)
        {
            onList?.Invoke(relativeDirectory);
            return Task.FromResult(entries);
        }
        public Task<VaultEntry?> CurrentFileAsync(string relativePath, CancellationToken cancellationToken = default) => Task.FromResult<VaultEntry?>(null);
        public Task ReadFileAsync(string relativePath, Stream destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string relativePath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PutFileAsync(string relativePath, Stream plaintext, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AddDirectoryAsync(string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MoveAsync(string oldRelativePath, string newRelativePath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeMadePlaceholderSystem : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => new(LocalKind.Unknown);
        public LocalEvidence? MadeEvidence(string path, VaultEntry entry) => new(LocalKind.NoData, FileId: "fid:" + entry.Path);
        public string? FileId(string path) => null;
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => false;
    }

    private sealed class TrackingMemoryPool : MemoryPool<byte>
    {
        private int _rented;
        private int _disposed;
        private int _nonZeroDisposed;

        public int RentedCount => Volatile.Read(ref _rented);
        public int DisposedCount => Volatile.Read(ref _disposed);
        public int NonZeroDisposedCount => Volatile.Read(ref _nonZeroDisposed);

        public override int MaxBufferSize => Shared.MaxBufferSize;

        public override IMemoryOwner<byte> Rent(int minBufferSize = -1)
        {
            var size = minBufferSize <= 0 ? 4096 : minBufferSize;
            Interlocked.Increment(ref _rented);
            return new TrackingOwner(this, new byte[size]);
        }

        protected override void Dispose(bool disposing) { }

        private sealed class TrackingOwner(TrackingMemoryPool pool, byte[] buffer) : IMemoryOwner<byte>
        {
            private int _disposed;
            public Memory<byte> Memory => buffer;

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
                var hasNonZero = false;
                for (var i = 0; i < buffer.Length; i++)
                {
                    if (buffer[i] != 0) { hasNonZero = true; break; }
                }
                if (hasNonZero) Interlocked.Increment(ref pool._nonZeroDisposed);
                Interlocked.Increment(ref pool._disposed);
            }
        }
    }

    private sealed class FakeDokanFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId { get; set; } = Environment.ProcessId;
        public bool SynchronousIo { get; set; } = true;
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => System.Security.Principal.WindowsIdentity.GetCurrent();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    /// <summary>Custom IVaultStorage wrapper that delegates to LocalVaultStorage except DeleteEmptyDirectoryAsync returns false for .c9s containers (simulating custom storage fallback in DeleteDirectoryMarkerNodeAsync).</summary>
    private sealed class NoEmptyDeleteStorageWrapper(LocalVaultStorage inner) : IVaultStorage
    {
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public IReadOnlyList<StorageEntry> List(string folder) => inner.List(folder);
        public StorageEntry? Find(string path) => inner.Find(path);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken) =>
            inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken) =>
            inner.MutateAsync(expected, change, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default) =>
            path.EndsWith(".c9s", StringComparison.OrdinalIgnoreCase)
                ? Task.FromResult(false)
                : inner.DeleteEmptyDirectoryAsync(path, allowedFile, cancellationToken);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() { }
    }

    private sealed class BlockingStreamingUploadBackend(Func<Stream, CancellationToken, Task> onPut) : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string relativeDirectory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task<VaultEntry?> CurrentFileAsync(string relativePath, CancellationToken cancellationToken = default) =>
            Task.FromResult<VaultEntry?>(null);
        public Task ReadFileAsync(string relativePath, Stream destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string relativePath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task PutFileAsync(string relativePath, Stream plaintext, CancellationToken cancellationToken = default) =>
            onPut(plaintext, cancellationToken);
        public async Task<VaultEntry?> PutVersionEntryAsync(string relativePath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc = null, CancellationToken cancellationToken = default)
        {
            await onPut(plaintext, cancellationToken).ConfigureAwait(false);
            return new VaultEntry(relativePath, false, 0, modifiedUtc ?? DateTime.UtcNow, ObjectId: "obj", Revision: "rev");
        }
        public Task AddDirectoryAsync(string relativePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string relativePath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldRelativePath, string newRelativePath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
