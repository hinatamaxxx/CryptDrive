using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Vanara.PInvoke;
using Xunit;
using static Vanara.PInvoke.CldApi;
using static Vanara.PInvoke.Kernel32;
using FileAccess = System.IO.FileAccess;
using ActivityKind = CryptDrive.Upload.ActivityKind;

namespace CryptDrive.Tests;

/// <summary>
/// Wave 3 (2026-12-05): the root causes the Fable 5.2 live probes, Microsoft's and the open-source sync engines' lessons
/// and GPT-6.2-sol's audits found under the Wave 2 fixes — above all the three-valued verification principle: a check,
/// a look at the vault or a record that cannot be read now is "not known now", never "changed", "gone" or "empty".
/// <para>
/// The tests marked so run against Windows' Cloud Files for real (sync roots of their own, in the temporary folder): only
/// when CRYPTDRIVE_CLOUD_FILES_TESTS=1. Some start this test assembly again as a second process (a program that is no
/// sync provider saving a document; a provider killed while its vault is unlocked): <see cref="Wave3Child"/>. The
/// others use stand-ins and always run.
/// </para>
/// </summary>
// (the marks' folder is shared with KeptInSyncTests, LockedExplorerFolderTests and ConflictCopyLoopTests: not side by side)
[Collection(LanguageCollection.Name)]
public sealed class Wave3RootCauseTests : IDisposable
{
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;
    private const FileAttributes Pinned = (FileAttributes)0x00080000;
    private readonly string _root = Path.Combine(TestIsolation.Root, "wave3", Guid.NewGuid().ToString("N"));

    public Wave3RootCauseTests()
    {
        Directory.CreateDirectory(_root);
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
    }

    public void Dispose()
    {
        LockedExplorerFolder.MarkFolderForTesting = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool WithCloudFiles => Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS") == "1";

    private static string Sha256Of(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    /// <summary>Notes the plain files of a folder as kept in sync at a lock (the stand-in of a placeholder in sync, as the other tests do).</summary>
    private static void NoteKept(string folder, string vaultId) =>
        LockedExplorerFolder.RecordKeptInSync(folder, "test", isInSync: _ => true,
            attributesOf: info => info is FileInfo ? info.Attributes | FileAttributes.ReparsePoint : info.Attributes, vaultId: vaultId);

    // ================================================================= R-1: the one test for a cloud folder never opened

    [Fact]
    public void R1_a_cloud_folder_never_opened_is_known_by_recall_on_data_access_or_offline()
    {
        // (the attributes Windows gave such a folder in the live probes: exposed, and disguised)
        Assert.True(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00403410));
        Assert.True(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00402010));
        Assert.True(FileHandles.IsUnopenedCloudFolder(FileAttributes.Directory | FileAttributes.Offline));
        // (a populated folder, a file recalled on access, and RECALL_ON_OPEN alone: no)
        Assert.False(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00002410));
        Assert.False(FileHandles.IsUnopenedCloudFolder((FileAttributes)0x00403620));
        Assert.False(FileHandles.IsUnopenedCloudFolder(FileAttributes.Directory | (FileAttributes)0x00040000));
        // (the errors of a provider not running, or ended: a folder whose names are in the cloud only)
        Assert.True(FileHandles.IsCloudFileError(new IOException("not running", unchecked((int)0x8007016A))));
        Assert.True(FileHandles.IsCloudFileError(new IOException("terminated", unchecked((int)0x80070194))));
        Assert.False(FileHandles.IsCloudFileError(new IOException("sharing", unchecked((int)0x80070020))));
        Assert.False(FileHandles.IsCloudFileError(new UnauthorizedAccessException()));
    }

    // ================================================================= R-6 / N-6 / W-06: records that cannot be read now

    /// <summary>
    /// R-6 (GPT SYNC-08): the sync baselines that cannot be read now (another program holds them) are "not known now",
    /// never "empty": nothing is written over them while they cannot be read, and once they can, the changes made meanwhile
    /// are kept with what they held. Up to Wave 2 the first change wrote one ancestor over every file's.
    /// </summary>
    [Fact]
    public void R6_baselines_that_cannot_be_read_now_are_never_written_over()
    {
        var file = Path.Combine(_root, "held.sync");
        using (var first = new SyncState(file, "vault-r6"))
        {
            first.SetBaseline("a.txt", new SyncBaseline("vault-r6", "o1", "r1", "AA", 1, "id-a"));
            first.SetBaseline("b.txt", new SyncBaseline("vault-r6", "o2", "r2", "BB", 2, "id-b"));
        }
        var before = File.ReadAllBytes(file);
        SyncState second;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            second = new SyncState(file, "vault-r6");
            Assert.Equal(RecordRead.Unread, second.State);
            Assert.Null(second.GetBaseline("a.txt"));
            second.SetBaseline("c.txt", new SyncBaseline("vault-r6", "o3", "r3", "CC", 3, "id-c"));
            second.ForgetBaselines("b.txt");
        }
        Assert.Equal(before, File.ReadAllBytes(file));
        // Readable again: the next change reads it, and the bounded overlays are merged onto what it holds.
        using (second)
        {
            second.SetBaseline("d.txt", new SyncBaseline("vault-r6", "o4", "r4", "DD", 4, "id-d"));
            Assert.Equal(RecordRead.Read, second.State);
            Assert.Equal(0, second.PendingCount);
        }
        using var third = new SyncState(file, "vault-r6");
        Assert.Equal("AA", third.GetBaseline("a.txt")?.PlainSha256);
        Assert.Null(third.GetBaseline("b.txt"));
        Assert.Equal("CC", third.GetBaseline("c.txt")?.PlainSha256);
        Assert.Equal("DD", third.GetBaseline("d.txt")?.PlainSha256);
    }

    /// <summary>R-6 + Option B + Opus F3: a damaged record stays untouched; permanent JSON corruption never leaks _pending* memory.</summary>
    [Fact]
    public void R6_a_damaged_record_is_never_replaced()
    {
        var jsonCorrupt = Path.Combine(_root, "damaged-json.sync");
        DurableFile.Write(jsonCorrupt, "not-valid-json"u8.ToArray(), "CryptDrive sync state v1"u8.ToArray());
        var beforeJson = File.ReadAllBytes(jsonCorrupt);
        using (var state = new SyncState(jsonCorrupt, "vault-r6d"))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            for (var i = 0; i < 200; i++)
                state.SetBaseline($"x-{i}.txt", new SyncBaseline("vault-r6d", "o", "r", "XX", 1, null));
            Assert.Equal(beforeJson, File.ReadAllBytes(jsonCorrupt));
            // Permanent JSON corruption never accumulates pending overlays (0 memory leak).
            Assert.Equal(0, state.PendingCount);
            // This session still remembers what it set in memory, while TryGetKnownBaseline stays fail-closed (false).
            Assert.Equal("XX", state.GetBaseline("x-0.txt")?.PlainSha256);
            Assert.False(state.TryGetKnownBaseline("x-0.txt", out _));
        }
        // Undecryptable DPAPI blob is also kept untouched and stays fail-closed (transiently retryable, Opus F3).
        var dpapiFile = Path.Combine(_root, "damaged.sync");
        File.WriteAllBytes(dpapiFile, [1, 2, 3, 4, 5]);
        using (var unread = new SyncState(dpapiFile, "vault-r6d"))
        {
            Assert.Equal(RecordRead.Unread, unread.State);
            unread.SetBaseline("x-0.txt", new SyncBaseline("vault-r6d", "o", "r", "XX", 1, null));
            Assert.Equal([1, 2, 3, 4, 5], File.ReadAllBytes(dpapiFile));
            Assert.False(unread.TryGetKnownBaseline("x-0.txt", out _));
        }
        // Nothing there: a first start, read, empty.
        using var fresh = new SyncState(Path.Combine(_root, "none", "fresh.sync"), "vault-r6d");
        Assert.Equal(RecordRead.Read, fresh.State);
    }

    /// <summary>N-6: unified SyncState protects conflict copies while locked, and ForgetRecordsOf removes .sync plus legacy files.</summary>
    [Fact]
    public void N6_conflict_copies_that_cannot_be_read_now_are_never_written_over_and_go_with_the_vault()
    {
        var root = Path.Combine(_root, "folder-n6");
        var previous = SyncState.Folder;
        SyncState.Folder = Path.Combine(_root, "sync");
        try
        {
            var stateFile = SyncState.FileFor(root, "vault-n6");
            var legacyBaseline = Path.ChangeExtension(stateFile, ".baseline");
            var legacyCopies = Path.ChangeExtension(stateFile, ".copies");
            using (var initial = new SyncState(stateFile, "vault-n6"))
            {
                initial.SetBaseline("a.txt", new SyncBaseline("vault-n6", "o", "r", "AA", 1, null));
                initial.SetCopy("plan.txt", new KeptCopy("plan (copy).txt", "AB", 2, "o9", "r9"));
            }
            File.WriteAllBytes(legacyBaseline, [1]);
            File.WriteAllBytes(legacyCopies, [2]);
            var before = File.ReadAllBytes(stateFile);
            using (new FileStream(stateFile, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                using var unread = new SyncState(stateFile, "vault-n6");
                Assert.Equal(RecordRead.Unread, unread.State);
                unread.SetCopy("other.txt", new KeptCopy("other (copy).txt", "CD", 3));
                unread.RemoveCopy("other.txt");
            }
            Assert.Equal(before, File.ReadAllBytes(stateFile));
            using (var check = new SyncState(stateFile, "vault-n6"))
                Assert.True(check.ContainsCopy("plan.txt"));
            SyncState.ForgetRecordsOf(root, "vault-n6");
            Assert.False(File.Exists(stateFile));
            Assert.False(File.Exists(legacyBaseline));
            Assert.False(File.Exists(legacyCopies));
        }
        finally { SyncState.Folder = previous; }
    }

    /// <summary>Option B: 500ms debounced SyncState coalesces routine writes and persists reliably on Flush() / Dispose().</summary>
    [Fact]
    public void OptionB_SyncState_debounced_writes_coalesce_and_flush_on_Flush_and_Dispose()
    {
        var file = Path.Combine(_root, "debounced.sync");
        using (var state = new SyncState(file, "vault-db", TimeSpan.FromSeconds(10)))
        {
            state.SetBaseline("a.txt", new SyncBaseline("vault-db", "o1", "r1", "AA", 1, "id-a"));
            state.SetBaseline("b.txt", new SyncBaseline("vault-db", "o2", "r2", "BB", 2, "id-b"));
            // Debounced: not flushed to disk yet until Flush() or Dispose().
            Assert.False(File.Exists(file));
            state.Flush();
            Assert.True(File.Exists(file));
            // Immediate critical write (flushNow: true) persists right away.
            state.SetCopy("c.txt", new KeptCopy("c (copy).txt", "CC", 3), flushNow: true);
            using var mid = new SyncState(file, "vault-db");
            Assert.Equal("AA", mid.GetBaseline("a.txt")?.PlainSha256);
            Assert.True(mid.ContainsCopy("c.txt"));
            // Deferred write persisted automatically on Dispose().
            state.SetBaseline("d.txt", new SyncBaseline("vault-db", "o4", "r4", "DD", 4, "id-d"));
        }
        using var reloaded = new SyncState(file, "vault-db");
        Assert.Equal("DD", reloaded.GetBaseline("d.txt")?.PlainSha256);
    }

    /// <summary>Option B: FileHandles.CaptureStamp captures NTFS USN on both sync and async handles and detects edits or timestamp tampers.</summary>
    [Fact]
    public void OptionB_CaptureStamp_tracks_NTFS_USN_on_sync_and_async_handles_and_detects_edits()
    {
        var file = Path.Combine(_root, "stamp.bin");
        File.WriteAllText(file, "12345");
        var time = File.GetLastWriteTimeUtc(file);
        LocalFileStamp syncStamp, asyncStamp;
        using (var handle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete))
            syncStamp = FileHandles.CaptureStamp(handle);
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, useAsync: true))
            asyncStamp = FileHandles.CaptureStamp(fs.SafeFileHandle);

        Assert.Equal(5, syncStamp.Length);
        Assert.Equal(syncStamp.FileId, asyncStamp.FileId);
        Assert.Equal(syncStamp.Usn, asyncStamp.Usn);
        if (syncStamp.Usn is > 0)
        {
            Assert.True(asyncStamp.MatchesUnchanged(syncStamp));
            // Same-length overwrite with restored LastWriteTime still advances NTFS USN & ChangeTime -> MatchesUnchanged is false.
            File.WriteAllText(file, "54321");
            File.SetLastWriteTimeUtc(file, time);
            using var afterHandle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete);
            var editedStamp = FileHandles.CaptureStamp(afterHandle);
            Assert.False(editedStamp.MatchesUnchanged(syncStamp));
        }
    }

    /// <summary>DurableFile: no record is null (a first start); a record that is there but cannot be read throws, never null.</summary>
    [Fact]
    public async Task A_durable_record_tells_none_from_unreadable()
    {
        var entropy = "test"u8.ToArray();
        Assert.Null(DurableFile.Read(Path.Combine(_root, "absent", "none.bin"), entropy));
        var file = Path.Combine(_root, "record.bin");
        DurableFile.Write(file, "hello"u8.ToArray(), entropy);
        Assert.Equal("hello"u8.ToArray(), DurableFile.Read(file, entropy));
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.ThrowsAny<IOException>(() => DurableFile.Read(file, entropy));
        // (written while another program reads it a moment: tried again, and kept)
        var holder = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        var release = Task.Run(async () => { await Task.Delay(150); holder.Dispose(); });
        DurableFile.Write(file, "again"u8.ToArray(), entropy);
        await release;
        Assert.Equal("again"u8.ToArray(), DurableFile.Read(file, entropy));
    }

    // ================================================================= IO-03 / IO-01

    /// <summary>IO-03: a vault's file is taken for sent before only when Drive holds those very bytes (its MD5), never for its length alone.</summary>
    [Fact]
    public void IO3_a_migrated_file_counts_as_sent_only_on_its_checksum()
    {
        var file = Path.Combine(_root, "dir.c9r");
        File.WriteAllBytes(file, "the new directory id ...."u8.ToArray());
        var md5 = Convert.ToHexString(MD5.HashData(File.ReadAllBytes(file))).ToLowerInvariant();
        var length = new FileInfo(file).Length;
        Assert.True(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow, Content: $"md5:{md5}:{length}"), file, CancellationToken.None));
        var other = Convert.ToHexString(MD5.HashData("the old directory id ...."u8.ToArray())).ToLowerInvariant();
        Assert.False(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow, Content: $"md5:{other}:{length}"), file, CancellationToken.None));
        Assert.False(TransferQueue.SentBefore(new StorageEntry("dir.c9r", false, length, DateTime.UtcNow), file, CancellationToken.None));
    }

    /// <summary>IO-01: a new file whose content Drive cannot confirm (no checksum) is written, but gives no receipt (a cut file stays).</summary>
    [Fact]
    public async Task IO1_a_new_file_drive_cannot_confirm_gives_no_receipt()
    {
        var confirmed = new MemoryDrive();
        var storage = new DriveVaultStorage(confirmed.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "t1.txt") };
        var landed = await storage.WriteConfirmedAsync("a.c9r", 3, null, stream => stream.WriteAsync("abc"u8.ToArray()).AsTask(), CancellationToken.None);
        Assert.NotNull(landed);
        var blind = new MemoryDrive { OmitChecksums = true };
        var unconfirmed = new DriveVaultStorage(blind.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "t2.txt") };
        Assert.Null(await unconfirmed.WriteConfirmedAsync("b.c9r", 3, null, stream => stream.WriteAsync("abc"u8.ToArray()).AsTask(), CancellationToken.None));
        Assert.NotNull(await unconfirmed.FindAsync("b.c9r"));
    }

    // ================================================================= MS/OSS: the safety valves

    /// <summary>MS/OSS 3.13, 3.14: a name Windows cannot take, or a time before 1601, never stops a folder.</summary>
    [Fact]
    public void A_name_windows_cannot_take_or_a_time_out_of_range_never_stops_a_folder()
    {
        foreach (var good in new[] { "a.txt", "#notes", "日本語.docx", ".hidden", "CONSOLE.txt" }) Assert.True(CloudFilesProvider.IsShowableName(good), good);
        foreach (var bad in new[] { "a:b", "what?", "trailing.", "trailing ", "CON", "nul.txt", "COM1", "lpt9.log", "tab\tname", "" }) Assert.False(CloudFilesProvider.IsShowableName(bad), bad);
        var earliest = CloudFilesProvider.ToFileTime(default);
        Assert.NotEqual(0, earliest.dwHighDateTime | earliest.dwLowDateTime);
        CloudFilesProvider.ToFileTime(new DateTimeOffset(1500, 1, 1, 0, 0, 0, TimeSpan.Zero));
        CloudFilesProvider.ToFileTime(DateTimeOffset.MaxValue);
    }

    /// <summary>
    /// P0-1: a placeholder is never filled from a vault's file of another size (another version there now): a backend
    /// that cannot tell versions apart says so (StorageFileChangedException), and the provider answers Windows with
    /// STATUS_CLOUD_FILE_NOT_IN_SYNC.
    /// </summary>
    [Fact]
    public async Task P0_1_a_placeholder_is_never_filled_from_another_size()
    {
        IVaultBackend vault = new Wave3Vault();
        ((Wave3Vault)vault).Add("grown.bin", RandomNumberGenerator.GetBytes(150));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.OpenReadAsync("grown.bin", 100));
        using var read = await vault.OpenReadAsync("grown.bin", 150);
        Assert.Equal(150, await read.ReadAsync(0, new byte[200], CancellationToken.None));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.OpenReadAsync("gone.bin", 10));
        Assert.Equal(0xC000CF08u, CloudFilesProvider.StatusCloudFileNotInSync);
    }

    /// <summary>P0-4: a deletion called off (NOTIFY_DELETE with IS_UNDELETE) deletes nothing in the vault, and Windows is told yes.</summary>
    [Fact]
    public async Task P0_4_a_deletion_called_off_deletes_nothing_in_the_vault()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "undelete")).FullName;
        var vault = new Wave3Vault();
        var entry = vault.Add("kept.txt", "kept"u8.ToArray());
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-undelete", BaselineFile = Path.Combine(_root, "undelete.baseline"), Placeholders = new StandIn(() => true) };
        provider.SyncState.SetBaseline("kept.txt", new SyncBaseline("vault-undelete", entry.ObjectId!, entry.Revision!, null, 4, null), flushNow: true);
        Assert.True((await provider.DeleteDecisionAsync(Path.Combine(folder, "kept.txt"), undelete: true)).Succeeded);
        Assert.True(vault.Has("kept.txt"));
        Assert.Equal(CloudFilesProvider.DeleteFlagIsUndelete, 0x2u);
        // (the deletion itself: the version this PC shared goes)
        Assert.True((await provider.DeleteDecisionAsync(Path.Combine(folder, "kept.txt"), undelete: false)).Succeeded);
        Assert.False(vault.Has("kept.txt"));
    }

    // ================================================================= the upload's side (stand-ins)

    /// <summary>
    /// W-03: a file kept since the lock whose vault file is gone now (deleted elsewhere while locked) is never marked in
    /// sync on its own hash (it was, and the next look took it for a file the vault had deleted): it is this PC's file,
    /// and it is sent.
    /// </summary>
    [Fact]
    public async Task W3_a_kept_file_gone_from_the_vault_is_never_marked_in_sync_and_is_sent()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "w3")).FullName;
        var path = Path.Combine(folder, "plan.txt");
        File.WriteAllText(path, "the plan at the lock");
        NoteKept(folder, "vault-w3");
        var vault = new Wave3Vault();
        var placeholders = new StandIn(() => true);
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-w3", BaselineFile = Path.Combine(_root, "w3.baseline"), Placeholders = placeholders };
        await provider.UploadWhenReadyAsync(path);
        Assert.Equal(["plan.txt"], vault.Puts.ToArray());
        Assert.Equal("the plan at the lock", vault.Text("plan.txt"));
        Assert.Equal(0, placeholders.Calls);
    }

    /// <summary>
    /// N-1 / W-01: a file kept since the lock, without an ancestor, too large to compare at once (as the 712 MB video):
    /// compared in the background, once (nothing waits for good, and the file is not read again at each look meanwhile).
    /// Other bytes in the vault: both kept (one copy). The same bytes in the vault and the file edited here since the lock:
    /// the edit is sent as the edit it is (it was held back for good, or kept as a copy while the file took back the
    /// vault's old version).
    /// </summary>
    [Fact]
    public async Task N1_a_large_kept_file_without_an_ancestor_is_compared_in_the_background_once()
    {
        // Other bytes of the same length in the vault: compared in the background, then both kept.
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, "n1-other")).FullName;
            var path = Path.Combine(folder, "video.bin");
            var mine = RandomNumberGenerator.GetBytes(8192);
            File.WriteAllBytes(path, mine);
            NoteKept(folder, "vault-n1-other");
            var vault = new Wave3Vault();
            var entry = vault.Add("video.bin", RandomNumberGenerator.GetBytes(8192));
            var gate = new TaskCompletionSource();
            vault.BeforeRead = gate.Task;
            var placeholders = new StandIn(() => true);
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-n1-other", BaselineFile = Path.Combine(_root, "n1-other.baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            await provider.UploadWhenReadyAsync(path);
            Assert.True(provider.IsDirty(path));
            Assert.True(provider.IsTransferring);
            // (looked at again and again meanwhile: the file is not read, nothing is sent)
            for (var look = 0; look < 5; look++) await provider.ApplyRemoteEntryAsync("video.bin", entry);
            for (var look = 0; look < 3; look++) await provider.UploadWhenReadyAsync(path);
            Assert.Equal(0, placeholders.Evidences);
            Assert.Empty(vault.Puts);
            Assert.Equal(1, vault.ReadsStarted);
            gate.SetResult();
            Assert.True(await provider.WaitForKeptChecksAsync(TimeSpan.FromSeconds(30)));
            var copy = Assert.Single(vault.Puts);
            Assert.StartsWith("video (", copy, StringComparison.Ordinal);
            Assert.Equal(mine, vault.Bytes(copy));
            Assert.Equal(1, placeholders.Calls);
            Assert.Equal(entry, placeholders.LastEntry);
        }
        // The same bytes in the vault, the file edited here since the lock: sent as an edit (no copy, the vault not taken back).
        {
            var folder = Directory.CreateDirectory(Path.Combine(_root, "n1-edited")).FullName;
            var path = Path.Combine(folder, "video.bin");
            var atLock = RandomNumberGenerator.GetBytes(8192);
            File.WriteAllBytes(path, atLock);
            NoteKept(folder, "vault-n1-edited");
            var vault = new Wave3Vault();
            vault.Add("video.bin", atLock);
            var placeholders = new StandIn(() => true);
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-n1-edited", BaselineFile = Path.Combine(_root, "n1-edited.baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            var edited = atLock.Concat("one more"u8.ToArray()).ToArray();
            File.WriteAllBytes(path, edited);
            await provider.UploadWhenReadyAsync(path);
            Assert.True(await provider.WaitForKeptChecksAsync(TimeSpan.FromSeconds(30)));
            Assert.Equal(["video.bin"], vault.Puts.ToArray());
            Assert.Equal(edited, vault.Bytes("video.bin"));
            Assert.Equal(0, placeholders.Calls);
            Assert.Equal(edited, File.ReadAllBytes(path));
            Assert.Equal(Sha256Of(edited), provider.SyncState.GetBaseline("video.bin")?.PlainSha256);
        }
    }

    /// <summary>
    /// R-5: a file gone before it is sent (a program's temporary file, deleted as its save ends) leaves no "upload failed"
    /// line, and is not tried again. R-2: a file sent but not made a placeholder yet, deleted here, leaves the vault too —
    /// only the version this PC shared (another PC's newer one stays).
    /// </summary>
    [Fact]
    public async Task R2_R5_files_deleted_here_before_they_are_placeholders()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "r2")).FullName;
        var vault = new Wave3Vault();
        var activity = new ActivityLog();
        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "vault-r2", BaselineFile = Path.Combine(_root, "r2.baseline"), Placeholders = new StandIn(() => true), Activity = activity
        };
        // R-5: gone during the wait before it is sent.
        var temporary = Path.Combine(folder, "~WRD0001.tmp");
        File.WriteAllText(temporary, "a moment");
        var sending = provider.UploadWhenReadyAsync(temporary);
        File.Delete(temporary);
        await sending;
        Assert.Empty(vault.Puts);
        Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
        Assert.False(provider.IsTransferring);

        // R-2: sent (its mark could not be set: no sync root here, as a file held open stays a plain file), then deleted here.
        var note = Path.Combine(folder, "note.txt");
        File.WriteAllText(note, "sent");
        await provider.UploadWhenReadyAsync(note);
        Assert.True(vault.Has("note.txt"));
        File.Delete(note);
        await provider.LocalDeletedAsync(note);
        Assert.False(vault.Has("note.txt"));
        Assert.Contains(activity.Snapshot(), record => record.Kind == ActivityKind.Deleted && record.Path == "note.txt");

        // Another PC's newer version there by then: it stays.
        var plan = Path.Combine(folder, "plan.txt");
        File.WriteAllText(plan, "mine");
        await provider.UploadWhenReadyAsync(plan);
        vault.Add("plan.txt", "another PC's newer plan"u8.ToArray());
        File.Delete(plan);
        await provider.LocalDeletedAsync(plan);
        Assert.True(vault.Has("plan.txt"));
        Assert.Equal("another PC's newer plan", vault.Text("plan.txt"));
    }

    /// <summary>
    /// R-4 / R-2: Word's owner file ("~$…"), written and held open for writing while the document is edited, then deleted
    /// as it is closed, never reaches the vault (it was sent at once, and came back on every PC); a file that grows while a
    /// program writes it is sent once, when it is done, never again and again.
    /// </summary>
    [Fact]
    public async Task R4_a_file_held_open_for_writing_never_reaches_the_vault_half_written()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "r4")).FullName;
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(folder, vault) { VaultId = "vault-r4", BaselineFile = Path.Combine(_root, "r4.baseline"), Placeholders = new StandIn(() => true) };
        var owner = Path.Combine(folder, "~$c.docx");
        using (var held = new FileStream(owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
        {
            held.Write(new byte[162]);
            held.Flush(flushToDisk: true);
            for (var look = 0; look < 3; look++) await provider.UploadWhenReadyAsync(owner);
        }
        File.Delete(owner);
        await provider.LocalDeletedAsync(owner);
        await provider.UploadWhenReadyAsync(owner);
        Assert.Empty(vault.Puts);
        Assert.False(provider.IsTransferring);

        var growing = Path.Combine(folder, "recording.bin");
        using (var writer = new FileStream(growing, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
        {
            for (var chunk = 0; chunk < 4; chunk++)
            {
                writer.Write(RandomNumberGenerator.GetBytes(4096));
                writer.Flush(flushToDisk: true);
                await provider.UploadWhenReadyAsync(growing);
            }
        }
        Assert.Empty(vault.Puts);
        await provider.UploadWhenReadyAsync(growing);
        Assert.Equal(["recording.bin"], vault.Puts.ToArray());
        Assert.Equal(4 * 4096, vault.Bytes("recording.bin").Length);
    }

    /// <summary>
    /// W-04: a copy recorded without its object and version is not taken for this PC's bytes on its length alone (other
    /// bytes of the same length there: this PC's go up again as a copy of their own); and a copy whose version changed
    /// but holds the same bytes is not sent again for being too large to compare at once (712 MB went up again so).
    /// </summary>
    [Fact]
    public async Task W4_a_copy_is_proven_by_its_bytes_never_by_its_length_or_given_up_for_its_size()
    {
        foreach (var largeAndSame in new[] { false, true })
        {
            var name = largeAndSame ? "w4-large" : "w4-blind";
            var folder = Directory.CreateDirectory(Path.Combine(_root, name)).FullName;
            var vault = new Wave3Vault();
            vault.Add("plan.bin", RandomNumberGenerator.GetBytes(4000));
            var answers = new Queue<bool>([false, true, true]);
            var placeholders = new StandIn(() => answers.Dequeue());
            using var provider = new CloudFilesProvider(folder, vault)
            {
                VaultId = "vault-" + name, BaselineFile = Path.Combine(_root, name + ".baseline"), Placeholders = placeholders, MaxCompareBytes = 1024
            };
            var path = Path.Combine(folder, "plan.bin");
            var mine = RandomNumberGenerator.GetBytes(5000);
            File.WriteAllBytes(path, mine);
            await provider.UploadWhenReadyAsync(path);
            var copy = Assert.Single(vault.Puts);
            if (largeAndSame)
            {
                // (the copy's version changes, its bytes stay: as a re-upload of the same content elsewhere)
                vault.Add(copy, mine);
            }
            else
            {
                // (recorded without its object and version, and other bytes of the same length there now)
                if (provider.SyncState.TryGetCopy("plan.bin", out var keptCopy))
                    provider.SyncState.SetCopy("plan.bin", keptCopy with { RemoteId = null, RemoteRevision = null });
                vault.Add(copy, RandomNumberGenerator.GetBytes(5000));
            }
            await provider.UploadWhenReadyAsync(path);
            if (largeAndSame) Assert.Single(vault.Puts);
            else
            {
                Assert.Equal(2, vault.Puts.Count);
                Assert.Equal(mine, vault.Bytes(vault.Puts.ToArray()[1]));
            }
            Assert.Equal(2, placeholders.Calls);
        }
    }

    /// <summary>
    /// W-07: a plain file kept since the lock counts as sent (and as the vault's, for a removal) only when the lock noted
    /// its bytes: a line without them (1.0's note, a file not read at the lock) matches an edit of the same size and time too.
    /// </summary>
    [Fact]
    public void W7_a_note_without_the_bytes_is_no_proof()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "w7")).FullName;
        var file = Path.Combine(folder, "kept.txt");
        File.WriteAllText(file, "kept");
        NoteKept(folder, "vault-w7");
        Assert.False(CloudFilesProvider.HasUnsentFiles(folder, [], "vault-w7"));
        Assert.Single(CloudFilesProvider.InSyncFiles(folder, [], vaultId: "vault-w7"));
        // (1.0's note: names, sizes and times in plain text, no bytes)
        var info = new FileInfo(file);
        var note = Directory.GetFiles(Path.Combine(_root, "marks"), "*.in-sync.txt").Single();
        File.WriteAllText(note, $"{info.Length}\t{info.LastWriteTimeUtc.Ticks}\tkept.txt");
        Assert.True(CloudFilesProvider.HasUnsentFiles(folder, [], "vault-w7"));
        Assert.Empty(CloudFilesProvider.InSyncFiles(folder, [], vaultId: "vault-w7"));
    }

    /// <summary>N-2: the lock's note takes a file's bytes from its ancestor (the same file, the same length) and reads only the others, up to its deadline.</summary>
    [Fact]
    public void N2_an_ancestors_bytes_are_the_receipts_own_only_for_that_file_and_length()
    {
        var baseline = new SyncBaseline("v", "o", "r", "AA", 10, "0000000000000001:00000000000000000000000000000002");
        Assert.Equal("AA", baseline.KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
        Assert.Null(baseline.KnownSha256For("0000000000000001:00000000000000000000000000000003", 10));
        Assert.Null(baseline.KnownSha256For("0000000000000001:00000000000000000000000000000002", 11));
        Assert.Null((baseline with { LocalFileId = null }).KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
        Assert.Null((baseline with { PlainSha256 = null }).KnownSha256For("0000000000000001:00000000000000000000000000000002", 10));
    }

    // ================================================================= Windows' Cloud Files for real

    /// <summary>
    /// N-3 / R-1 (live 2026-12-05): a vault with a folder never opened, its provider disconnected (the folder still
    /// registered, as a lock does just before it unregisters it). The lock's note is taken whole (it failed at the first
    /// such folder: 0x8007016A), the folders after it are still walked, and the kept file counts as sent.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_folder_never_opened_never_ends_the_note_after_a_disconnect()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-n3";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.AddDirectory("unpop");
        vault.Add("unpop/inner.bin", RandomNumberGenerator.GetBytes(1000));
        vault.AddDirectory("zfolder");
        var video = RandomNumberGenerator.GetBytes(300_000);
        vault.Add("video.bin", video);
        // (a folder made on this PC with a file in it, sent: walked after the folder never opened)
        var local = Path.Combine(syncRoot, "zlocal", "kept2.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(local)!);
        var kept2 = RandomNumberGenerator.GetBytes(200_000);
        File.WriteAllBytes(local, kept2);
        var mode = PlaceholderCompatibility.Set(PlaceholderCompatibility.Expose);
        try
        {
            var path = Path.Combine(syncRoot, "video.bin");
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                await WaitUntilAsync(() => File.Exists(path) && Directory.Exists(Path.Combine(syncRoot, "unpop")));
                Hydrate(path);
                await WaitUntilAsync(() => (File.GetAttributes(path) & RecallOnDataAccess) == 0 && CloudFilesProvider.IsInSyncPlaceholder(path) && CloudFilesProvider.IsInSyncPlaceholder(local));
                Assert.True(CloudFilesProvider.IsInSyncPlaceholder(local), "the file made here was never sent and marked in sync");
                // (Windows marks a folder made here, once converted with on-demand population, as it marks one never opened:
                // its attributes are no proof that nothing of this PC is in it, R-1)
            }
            Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
            Assert.True(FileHandles.IsUnopenedCloudFolder(File.GetAttributes(Path.Combine(syncRoot, "unpop"))));
            var note = LockedExplorerFolder.RecordKeptInSync(syncRoot, "test", vaultId: vaultId, baselines: SyncState.ReadOnce(Path.Combine(_root, vaultId + ".baseline"), vaultId));
            Assert.NotNull(note);
            Assert.True(note.CloudFolders >= 1);
            Assert.Equal(Sha256Of(video), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.Equal(Sha256Of(kept2), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["zlocal/kept2.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
            var folders = LocalCleanup.FoldersOf(syncRoot).Select(Path.GetFileName).ToList();
            Assert.Contains("unpop", folders);
            Assert.Contains("zfolder", folders);
            Assert.Contains("zlocal", folders);
            // And the lock itself: the note is kept with the bytes, and the file is a plain file of the vault's after it.
            Assert.NotNull(LockedExplorerFolder.HideWhileLocked(syncRoot, "test", vaultId, Path.Combine(_root, vaultId + ".baseline")));
            Assert.Equal(Sha256Of(video), LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
        }
        finally
        {
            if (mode >= 0) PlaceholderCompatibility.Set(mode);
            CleanUp(syncRoot);
        }
    }

    /// <summary>
    /// N-3 (live 2026-12-05): CryptDrive killed while its vault is unlocked (a crash, a power cut, the Store's update),
    /// the next start finds it locked: the lock's note is taken whole, a folder never opened (0x80070194 now) aside, and
    /// the file kept on this PC is noted with its bytes (it was noted not at all, and sent again whole at the next unlock).
    /// </summary>
    [Fact]
    public void Cloud_files_the_note_is_taken_after_the_provider_was_killed()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-kill";
        var syncRoot = SyncRootPath();
        var baselineFile = Path.Combine(_root, vaultId + ".baseline");
        var mode = PlaceholderCompatibility.Set(PlaceholderCompatibility.Expose);
        try
        {
            var order = new Wave3Child.Order("provider", syncRoot, VaultId: vaultId, BaselineFile: baselineFile, Ready: Path.Combine(_root, "ready.txt"), Failed: Path.Combine(_root, "failed.txt"));
            Wave3Child.RunUntilReadyAndKill(order);
            var path = Path.Combine(syncRoot, "video.bin");
            Assert.True(ShellSyncRootRegistration.IsRegistered(syncRoot));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path));
            var sha = Sha256Of(File.ReadAllBytes(path));
            Assert.NotNull(LockedExplorerFolder.HideWhileLocked(syncRoot, "test", vaultId, baselineFile));
            Assert.Equal(sha, LockedExplorerFolder.KeptInSync(syncRoot, vaultId)["video.bin"].Sha256);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vaultId));
        }
        finally
        {
            if (mode >= 0) PlaceholderCompatibility.Set(mode);
            CleanUp(syncRoot);
        }
    }

    /// <summary>
    /// N-2: a file sent from this PC (its ancestor knows its bytes) is never read for the note as the provider disconnects;
    /// a file fetched from the vault is read once (its ancestor learns its bytes), and the second lock reads nothing. A
    /// file kept on this device learns them as it is fetched. With no time left (the deadline), the disconnect goes ahead,
    /// the files not read noted without their bytes.
    /// </summary>
    [Fact]
    public async Task Cloud_files_the_second_lock_reads_no_kept_file_and_the_deadline_never_holds_up_the_disconnect()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-n2";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("cloud.bin", RandomNumberGenerator.GetBytes(400_000));
        vault.Add("pinned.bin", RandomNumberGenerator.GetBytes(300_000));
        Directory.CreateDirectory(syncRoot);
        var mine = Path.Combine(syncRoot, "mine.bin");
        File.WriteAllBytes(mine, RandomNumberGenerator.GetBytes(350_000));
        var (cloud, pinned) = (Path.Combine(syncRoot, "cloud.bin"), Path.Combine(syncRoot, "pinned.bin"));
        try
        {
            LockedExplorerFolder.KeptNote? first, second;
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(mine) && File.Exists(cloud) && File.Exists(pinned));
                provider.Pin("pinned.bin");
                Hydrate(cloud);
                await WaitUntilAsync(() => HasData(cloud) && HasData(pinned) && provider.SyncState.GetBaseline("pinned.bin")?.PlainSha256 is not null);
                Assert.NotNull(provider.SyncState.GetBaseline("mine.bin")?.PlainSha256);
                Assert.NotNull(provider.SyncState.GetBaseline("pinned.bin")?.PlainSha256);
                Assert.Null(provider.SyncState.GetBaseline("cloud.bin")?.PlainSha256);
                provider.Dispose();
                first = provider.LastKeptNote;
            }
            Assert.NotNull(first);
            Assert.Equal((3, 1, 2, 0), (first.Noted, first.Read, first.Known, first.WithoutSha));
            using (var provider = Provider(syncRoot, vault, vaultId))
            {
                provider.Start();
                Assert.NotNull(provider.SyncState.GetBaseline("cloud.bin")?.PlainSha256);
                await Task.Delay(1500);
                provider.Dispose();
                second = provider.LastKeptNote;
            }
            Assert.NotNull(second);
            Assert.Equal((3, 0, 3), (second.Noted, second.Read, second.Known));
            // No time left: the disconnect goes ahead; what the ancestors know is noted, the rest without its bytes.
            vault.Add("late.bin", RandomNumberGenerator.GetBytes(200_000));
            var late = Path.Combine(syncRoot, "late.bin");
            var provider3 = Provider(syncRoot, vault, vaultId, deadline: TimeSpan.Zero);
            provider3.Start();
            await WaitUntilAsync(() => File.Exists(late));
            Hydrate(late);
            await WaitUntilAsync(() => HasData(late));
            provider3.Dispose();
            Assert.False(provider3.IsConnected);
            Assert.Equal((4, 0, 3, 1), (provider3.LastKeptNote!.Noted, provider3.LastKeptNote.Read, provider3.LastKeptNote.Known, provider3.LastKeptNote.WithoutSha));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// N-1 through the provider and Windows' Cloud Files: a file kept since the lock, without an ancestor, too large to
    /// compare at once (2 MB standing for the 712 MB video), the same bytes as the vault's: compared once in the
    /// background (its bytes not read again at each look at its folder meanwhile), then the vault's placeholder in sync
    /// again with its ancestor, nothing sent. It waited for good, read whole at each look.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_large_kept_file_without_an_ancestor_is_bound_after_its_background_check()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-n1";
        var syncRoot = SyncRootPath();
        var bytes = RandomNumberGenerator.GetBytes((2 << 20) + 5);
        var vault = new Wave3Vault();
        var entry = vault.Add("video.bin", bytes);
        var gate = new TaskCompletionSource();
        vault.BeforeRead = gate.Task;
        Directory.CreateDirectory(syncRoot);
        var path = Path.Combine(syncRoot, "video.bin");
        File.WriteAllBytes(path, bytes);
        try
        {
            NoteKept(syncRoot, vaultId);
            var counting = new CountingPlaceholders();
            using var provider = new CloudFilesProvider(syncRoot, vault)
            {
                DisplayName = "CryptDrive wave 3 test", VaultId = vaultId, BaselineFile = Path.Combine(_root, vaultId + ".baseline"), MaxCompareBytes = 1024, Placeholders = counting
            };
            provider.Start();
            await WaitUntilAsync(() => vault.ReadsStarted > 0);
            for (var look = 0; look < 5; look++) await provider.ApplyRemoteEntryAsync("video.bin", entry);
            Assert.Equal(0, counting.Evidences);
            Assert.True(provider.IsDirty(path));
            gate.SetResult();
            await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(path));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path), "the kept file was never bound after its background check");
            Assert.Empty(vault.Puts);
            var ancestor = provider.SyncState.GetBaseline("video.bin");
            Assert.Equal((entry.ObjectId, entry.Revision, Sha256Of(bytes)), (ancestor?.RemoteId, ancestor?.RemoteRevision, ancestor?.PlainSha256));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// N-4 (live 2026-12-05): right after an unlock, another reader holds a kept file (the look at the vault hashing it):
    /// making it the vault's placeholder again meets a sharing violation, which is tried again quietly — no "upload
    /// failed" line (there was one, and it stayed even after the file was in sync a minute later).
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_kept_file_read_elsewhere_at_the_unlock_leaves_no_failure()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-n4";
        var syncRoot = SyncRootPath();
        var bytes = RandomNumberGenerator.GetBytes(1 << 20);
        var vault = new Wave3Vault();
        var entry = vault.Add("video.bin", bytes);
        Directory.CreateDirectory(syncRoot);
        var path = Path.Combine(syncRoot, "video.bin");
        File.WriteAllBytes(path, bytes);
        var activity = new ActivityLog();
        try
        {
            NoteKept(syncRoot, vaultId);
            using var provider = Provider(syncRoot, vault, vaultId, activity: activity);
            provider.SyncState.SetBaseline("video.bin", new SyncBaseline(vaultId, entry.ObjectId!, entry.Revision!, Sha256Of(bytes), bytes.Length, null));
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                provider.Start();
                await Task.Delay(4000);
                Assert.False(CloudFilesProvider.IsInSyncPlaceholder(path));
                Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
            }
            await WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(path), () => provider.UploadWhenReadyAsync(path));
            Assert.True(CloudFilesProvider.IsInSyncPlaceholder(path));
            Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
            Assert.Empty(vault.Puts);
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// P0-1 through Windows: a placeholder made for a vault's file of 100 000 bytes, the file grown to 150 000 elsewhere
    /// before the folder is looked at again. Fetching it fails (STATUS_CLOUD_FILE_NOT_IN_SYNC) instead of filling it with
    /// the newer version's start cut off at the old size; the folder is looked at again, and the placeholder follows.
    /// </summary>
    [Fact]
    public async Task Cloud_files_a_placeholder_is_never_filled_from_a_version_of_another_size()
    {
        if (!WithCloudFiles) return;
        const string vaultId = "vault-w3-fetch";
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("grow.bin", RandomNumberGenerator.GetBytes(100_000));
        var path = Path.Combine(syncRoot, "grow.bin");
        try
        {
            using var provider = Provider(syncRoot, vault, vaultId);
            provider.Start();
            await WaitUntilAsync(() => File.Exists(path) && new FileInfo(path).Length == 100_000);
            var newer = RandomNumberGenerator.GetBytes(150_000);
            vault.Add("grow.bin", newer);
            var refused = Hydrate(path);
            // (refused as not in sync: nothing of the newer version cut off at the old size is written)
            Assert.True(refused.Failed);
            Assert.Equal(HRESULT.HRESULT_FROM_WIN32(377), refused);
            Assert.NotEqual(0, (int)(File.GetAttributes(path) & RecallOnDataAccess));
            // (the folder is looked at again: the placeholder follows the vault's version)
            await WaitUntilAsync(() => SizeOnHandle(path) == 150_000);
            Assert.Equal(150_000, SizeOnHandle(path));
            Assert.True(Hydrate(path).Succeeded);
            Assert.Equal(newer, File.ReadAllBytes(path));
        }
        finally { CleanUp(syncRoot); }
    }

    /// <summary>
    /// The ways programs save a document of a vault's folder (a program that is no sync provider: a second process):
    /// Word's (owner file, temporary file, the old one renamed away, then deleted), a temporary file moved over the
    /// document (MoveFileEx REPLACE_EXISTING: it failed when the temporary file was in the vault first, R-3), ReplaceFile
    /// (with and without a backup), and written in place, each fast and slow. Each time the vault holds what was saved,
    /// no owner or temporary file is left in the vault or here (R-2), and no "upload failed" line is left (R-5).
    /// </summary>
    [Theory]
    [InlineData("word")]
    [InlineData("word-slow")]
    [InlineData("moveover")]
    [InlineData("moveover-slow")]
    [InlineData("replace")]
    [InlineData("replace-slow")]
    [InlineData("replace-backup-slow")]
    [InlineData("inplace")]
    public async Task Cloud_files_a_document_saved_the_ways_programs_save(string how)
    {
        if (!WithCloudFiles) return;
        var vaultId = "vault-w3-save-" + how;
        var syncRoot = SyncRootPath();
        var vault = new Wave3Vault();
        vault.Add("doc.docx", RandomNumberGenerator.GetBytes(60_000));
        var path = Path.Combine(syncRoot, "doc.docx");
        var activity = new ActivityLog();
        try
        {
            using var provider = Provider(syncRoot, vault, vaultId, activity: activity);
            provider.Start();
            await WaitUntilAsync(() => File.Exists(path));
            Hydrate(path);
            await WaitUntilAsync(() => HasData(path));
            var saved = Wave3Child.Save(how, path, _root);
            await WaitUntilAsync(() => vault.Has("doc.docx") && Sha256Of(vault.Bytes("doc.docx")) == saved && !provider.IsTransferring && CloudFilesProvider.IsInSyncPlaceholder(path),
                timeout: TimeSpan.FromSeconds(60));
            await Task.Delay(2500);
            await provider.RefreshRoundAsync();
            await Task.Delay(1500);
            Assert.Equal(saved, Sha256Of(vault.Bytes("doc.docx")));
            Assert.Equal(saved, Sha256Of(File.ReadAllBytes(path)));
            var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "doc.docx", "doc.docx.bak" };
            Assert.All(vault.Paths, item => Assert.Contains(item, allowed));
            Assert.All(Directory.GetFiles(syncRoot).Select(Path.GetFileName), item => Assert.Contains(item!, allowed));
            Assert.DoesNotContain(activity.Snapshot(), record => record.Kind == ActivityKind.Failed);
        }
        finally { CleanUp(syncRoot); }
    }

    // ================================================================= helpers

    private CloudFilesProvider Provider(string syncRoot, Wave3Vault vault, string vaultId, ActivityLog? activity = null, TimeSpan? deadline = null) =>
        new(syncRoot, vault)
        {
            DisplayName = "CryptDrive wave 3 test", VaultId = vaultId, BaselineFile = Path.Combine(_root, vaultId + ".baseline"), Activity = activity,
            KeptNoteDeadline = deadline ?? TimeSpan.FromSeconds(30)
        };

    internal static string SyncRootPath() => Path.Combine(Path.GetTempPath(), "CryptDriveWave3Test-" + Guid.NewGuid().ToString("N")[..8], "Vault");

    /// <summary>Takes the test's sync root out of Explorer and deletes it (the provider is disconnected by then).</summary>
    private static void CleanUp(string syncRoot)
    {
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) LockedExplorerFolder.HideWhileLocked(syncRoot, "test"); }
        catch (COMException) { }
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); }
        catch (COMException) { }
        try { LockedExplorerFolder.TakeHiddenMark(syncRoot); }
        catch (IOException) { }
        try { Directory.Delete(Path.GetDirectoryName(syncRoot)!, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A file's size as its own handle says (a directory's listing of it can be older).</summary>
    private static long SizeOnHandle(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return RandomAccess.GetLength(handle);
    }

    private static bool HasData(string path)
    {
        try { return (File.GetAttributes(path) & (RecallOnDataAccess | FileAttributes.Offline)) == 0; }
        catch (IOException) { return false; }
    }

    /// <summary>Fetches a placeholder's data, as a program asking for it would (explicitly: allowed in the provider's own process).</summary>
    internal static HRESULT Hydrate(string path)
    {
        using var handle = CreateFile(path, Kernel32.FileAccess.FILE_READ_DATA | Kernel32.FileAccess.FILE_READ_ATTRIBUTES,
            FileShare.Read | FileShare.Write | FileShare.Delete, null, FileMode.Open, FileFlagsAndAttributes.FILE_FLAG_BACKUP_SEMANTICS);
        if (handle.IsInvalid) return HRESULT.HRESULT_FROM_WIN32(unchecked((uint)Marshal.GetLastWin32Error()));
        return CfHydratePlaceholder(handle, 0, -1, CF_HYDRATE_FLAGS.CF_HYDRATE_FLAG_NONE, IntPtr.Zero);
    }

    /// <summary>Waits until <paramref name="done"/> holds (30 s at most, or <paramref name="timeout"/>), trying <paramref name="again"/> every 3 s meanwhile.</summary>
    internal static async Task WaitUntilAsync(Func<bool> done, Func<Task>? again = null, TimeSpan? timeout = null)
    {
        var started = DateTime.UtcNow;
        var tried = started;
        while (!Safe(done) && DateTime.UtcNow - started < (timeout ?? TimeSpan.FromSeconds(30)))
        {
            await Task.Delay(100);
            if (again is null || DateTime.UtcNow - tried < TimeSpan.FromSeconds(3)) continue;
            tried = DateTime.UtcNow;
            await again();
        }

        static bool Safe(Func<bool> check)
        {
            try { return check(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or KeyNotFoundException) { return false; }
        }
    }

    /// <summary>Windows' Cloud Files as the test says: each file read as it is, whether it gives way answered by <paramref name="takeVault"/>; each full read and each call counted.</summary>
    private sealed class StandIn(Func<bool> takeVault) : IPlaceholderSystem
    {
        public int Calls, Evidences;
        public VaultEntry? LastEntry;
        public LocalEvidence Evidence(string path)
        {
            Interlocked.Increment(ref Evidences);
            return CloudFilesProvider.LocalEvidenceOf(path);
        }
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected)
        {
            Interlocked.Increment(ref Calls);
            LastEntry = entry;
            return takeVault();
        }
    }

    /// <summary>Windows' own placeholders, each full read of a file counted.</summary>
    private sealed class CountingPlaceholders : IPlaceholderSystem
    {
        public int Evidences;
        public LocalEvidence Evidence(string path)
        {
            Interlocked.Increment(ref Evidences);
            return WindowsPlaceholders.Instance.Evidence(path);
        }
        // (a look at whether a file holds no data reads none of it: not counted)
        public LocalEvidence? NoDataEvidence(string path) => WindowsPlaceholders.Instance.NoDataEvidence(path);
        public LocalEvidence? MadeEvidence(string path, VaultEntry entry) => WindowsPlaceholders.Instance.MadeEvidence(path, entry);
        public string? FileId(string path) => WindowsPlaceholders.Instance.FileId(path);
        public void Create(string parent, VaultEntry entry) => WindowsPlaceholders.Instance.Create(parent, entry);
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => WindowsPlaceholders.Instance.TakeVault(path, entry, expected);
    }
}

/// <summary>
/// A vault in memory with objects and versions (each write a new version), as NativeVault behaves for the provider: a
/// move onto a name that is taken is refused, a deletion can be bound to a version, and the default reading of the
/// interface checks the size of the version it reads (<see cref="IVaultBackend.OpenReadAsync"/>). What was sent, and
/// how many reads began, are kept; reads can be held back (<see cref="BeforeRead"/>).
/// </summary>
internal sealed class Wave3Vault : IVaultBackend
{
    private readonly ConcurrentDictionary<string, (byte[]? Bytes, VaultEntry Entry)> _files = new(StringComparer.OrdinalIgnoreCase);
    private int _versions;
    public VaultIndex Index { get; } = new();
    public readonly ConcurrentQueue<string> Puts = new();
    public int ReadsStarted;
    /// <summary>Waited for before any read of a file's bytes.</summary>
    public Task? BeforeRead { get; set; }

    public VaultEntry Add(string path, byte[] bytes)
    {
        var version = Interlocked.Increment(ref _versions);
        var entry = new VaultEntry(path, false, bytes.Length, DateTimeOffset.UtcNow.AddHours(-1), "r" + version, "o:" + path + ":" + version);
        _files[path] = (bytes, entry);
        Index.Entries[path] = entry;
        return entry;
    }

    public VaultEntry AddDirectory(string path)
    {
        var entry = new VaultEntry(path, true, 0, DateTimeOffset.UtcNow.AddHours(-1));
        _files[path] = (null, entry);
        return entry;
    }

    public bool Has(string path) => _files.ContainsKey(path);
    public byte[] Bytes(string path) => _files[path].Bytes ?? [];
    public string Text(string path) => System.Text.Encoding.UTF8.GetString(Bytes(path));
    public IEnumerable<string> Paths => _files.Where(pair => !pair.Value.Entry.IsDirectory).Select(pair => pair.Key).ToList();

    private static string Parent(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : "";

    public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<VaultEntry> children = _files.Values.Select(file => file.Entry).Where(entry => Parent(entry.Path).Equals(directory.Trim('/'), StringComparison.OrdinalIgnoreCase)).ToList();
        foreach (var gone in Index.Entries.Keys.Where(key => Parent(key).Equals(directory.Trim('/'), StringComparison.OrdinalIgnoreCase) && !_files.ContainsKey(key)).ToList()) Index.Entries.TryRemove(gone, out _);
        foreach (var child in children) Index.Entries[child.Path] = child;
        return Task.FromResult(children);
    }

    public async Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref ReadsStarted);
        if (BeforeRead is { } gate) await gate.WaitAsync(cancellationToken);
        await destination.WriteAsync(Bytes(vaultPath), cancellationToken);
    }

    public async Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
    {
        if (offset == 0) Interlocked.Increment(ref ReadsStarted);
        if (BeforeRead is { } gate) await gate.WaitAsync(cancellationToken);
        var data = Bytes(vaultPath);
        var count = (int)Math.Max(0, Math.Min(destination.Length, data.Length - offset));
        data.AsMemory((int)Math.Min(offset, data.Length), count).CopyTo(destination);
        return count;
    }

    public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default)
    {
        using var copy = new MemoryStream();
        await plaintext.CopyToAsync(copy, cancellationToken);
        var version = Interlocked.Increment(ref _versions);
        var entry = new VaultEntry(vaultPath, false, copy.Length, DateTimeOffset.UtcNow, "r" + version, "o:" + vaultPath + ":" + version);
        _files[vaultPath] = (copy.ToArray(), entry);
        Index.Entries[vaultPath] = entry;
        Puts.Enqueue(vaultPath);
    }

    public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        AddDirectory(vaultPath);
        return Task.CompletedTask;
    }

    public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default)
    {
        foreach (var key in _files.Keys.Where(key => key.Equals(vaultPath, StringComparison.OrdinalIgnoreCase) || key.StartsWith(vaultPath + "/", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _files.TryRemove(key, out _);
            Index.Entries.TryRemove(key, out _);
        }
        return Task.CompletedTask;
    }

    public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default)
    {
        if (_files.TryGetValue(vaultPath, out var file) && file.Entry.Revision != expectedVersion) return Task.FromResult(false);
        _files.TryRemove(vaultPath, out _);
        Index.Entries.TryRemove(vaultPath, out _);
        return Task.FromResult(true);
    }

    public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
    {
        if (!_files.TryGetValue(oldPath, out var file)) return Task.FromResult(false);
        // (as NativeVault.MoveAsync: a name that is taken is refused)
        if (_files.ContainsKey(newPath) && !string.Equals(oldPath, newPath, StringComparison.OrdinalIgnoreCase)) throw new IOException($"'{newPath}' is there already.");
        _files.TryRemove(oldPath, out _);
        var entry = file.Entry with { Path = newPath };
        _files[newPath] = (file.Bytes, entry);
        Index.Entries.TryRemove(oldPath, out _);
        Index.Entries[newPath] = entry;
        return Task.FromResult(true);
    }

    public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
        Task.FromResult(_files.TryGetValue(vaultPath, out var file) ? file.Entry : null);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>
/// The second process of <see cref="Wave3RootCauseTests"/>: this test assembly started again by itself, with what to do in
/// an environment variable. "save": a program that is no sync provider saves a document
/// the way a program does, and ends. "provider": a vault's provider with a file kept on this PC (fetched, in sync) and a
/// folder never opened, which waits to be killed. Without the variable (every test run) it does nothing.
/// </summary>
internal static class Wave3Child
{
    private const string Variable = "CRYPTDRIVE_TESTS_WAVE3_CHILD";

    internal sealed record Order(string Kind, string Path, string How = "", string VaultId = "", string BaselineFile = "", string Ready = "", string Failed = "", string Done = "");

    [ModuleInitializer]
    internal static void RunIfChild()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } json) return;
        var order = JsonSerializer.Deserialize<Order>(json)!;
        // (the work runs on a thread of its own, once this initializer has returned: a thread of the provider touching a
        // type of this assembly waits until the module's initializer is done, so blocking here would never end)
        new Thread(() =>
        {
            try
            {
                if (order.Kind == "save")
                {
                    var sha = SaveNow(order.How, order.Path);
                    File.WriteAllText(order.Done, sha);
                    Environment.Exit(0);
                }
                RunProviderAsync(order).GetAwaiter().GetResult();
            }
            catch (Exception error) { File.WriteAllText(order.Failed.Length > 0 ? order.Failed : order.Done + ".failed", error.ToString()); }
            Environment.Exit(3);
        }) { IsBackground = false }.Start();
        // (returned at once: the test assembly's own entry point does nothing, and the thread above ends the process)
    }

    /// <summary>A program saves the document at <paramref name="path"/> the way <paramref name="how"/> names (in a second process); the SHA-256 of what it saved.</summary>
    internal static string Save(string how, string path, string work)
    {
        var done = Path.Combine(work, "saved-" + Guid.NewGuid().ToString("N") + ".txt");
        using var child = Start(new Order("save", path, How: how, Done: done));
        if (!child.WaitForExit(120_000)) { child.Kill(entireProcessTree: true); throw new Xunit.Sdk.XunitException("The saving program did not end in time."); }
        if (File.Exists(done + ".failed")) throw new Xunit.Sdk.XunitException("The saving program failed: " + File.ReadAllText(done + ".failed"));
        if (!File.Exists(done)) throw new Xunit.Sdk.XunitException($"The saving program ended ({child.ExitCode}) without saving.");
        return File.ReadAllText(done).Trim();
    }

    /// <summary>Starts the provider's process, waits until it is ready (a file kept on this PC, in sync), and kills it there.</summary>
    internal static void RunUntilReadyAndKill(Order order)
    {
        using var child = Start(order);
        var until = DateTime.UtcNow + TimeSpan.FromMinutes(2);
        try
        {
            while (!File.Exists(order.Ready))
            {
                if (File.Exists(order.Failed)) throw new Xunit.Sdk.XunitException("The provider's process failed: " + File.ReadAllText(order.Failed));
                if (child.HasExited) throw new Xunit.Sdk.XunitException($"The provider's process ended ({child.ExitCode}) before it was ready.");
                if (DateTime.UtcNow > until) throw new Xunit.Sdk.XunitException("The provider's process was not ready in time.");
                Thread.Sleep(50);
            }
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
            child.WaitForExit(30_000);
        }
    }

    private static Process Start(Order order)
    {
        var start = new ProcessStartInfo(DotnetHost())
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            WorkingDirectory = AppContext.BaseDirectory
        };
        start.ArgumentList.Add(typeof(Wave3Child).Assembly.Location);
        start.Environment[Variable] = JsonSerializer.Serialize(order);
        var child = Process.Start(start) ?? throw new InvalidOperationException("The child process did not start.");
        child.OutputDataReceived += (_, _) => { };
        child.ErrorDataReceived += (_, _) => { };
        child.BeginOutputReadLine();
        child.BeginErrorReadLine();
        return child;
    }

    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dotnet = Path.GetFullPath(Path.Combine(runtime, "..", "..", "..", "dotnet.exe"));
        return File.Exists(dotnet) ? dotnet : "dotnet";
    }

    /// <summary>The program's save (the ways of Fable's live probes), in this process; the SHA-256 of the bytes saved.</summary>
    private static string SaveNow(string how, string path)
    {
        var slow = how.EndsWith("-slow", StringComparison.Ordinal);
        var kind = slow ? how[..^5] : how;
        var folder = Path.GetDirectoryName(path)!;
        var saved = RandomNumberGenerator.GetBytes(70_000);
        void Pause(int milliseconds) { if (slow) Thread.Sleep(milliseconds); }
        // (a program tries again a moment when another one holds the file for an instant, as Word does)
        static void Retry(Action act)
        {
            for (var attempt = 1; ; attempt++)
            {
                try { act(); return; }
                catch (IOException error) when (attempt < 20 && error.HResult is unchecked((int)0x80070020) or unchecked((int)0x80070021)) { Thread.Sleep(100); }
            }
        }
        switch (kind)
        {
            case "word":
            {
                var owner = Path.Combine(folder, "~$" + Path.GetFileName(path)[2..]);
                var temporary = Path.Combine(folder, "~WRD0001.tmp");
                var old = Path.Combine(folder, "~WRL0002.tmp");
                using (var ownerFile = new FileStream(owner, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.Read))
                {
                    ownerFile.Write(new byte[162]);
                    ownerFile.Flush();
                    File.SetAttributes(owner, File.GetAttributes(owner) | FileAttributes.Hidden);
                    Pause(4000);
                    File.WriteAllBytes(temporary, saved);
                    Pause(6000);
                    Retry(() => File.Move(path, old));
                    Pause(1500);
                    Retry(() => File.Move(temporary, path));
                    Pause(1500);
                    Retry(() => File.Delete(old));
                    Pause(3000);
                }
                File.SetAttributes(owner, FileAttributes.Normal);
                File.Delete(owner);
                break;
            }
            case "moveover":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Move(temporary, path, overwrite: true));
                break;
            }
            case "replace":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Replace(temporary, path, null));
                break;
            }
            case "replace-backup":
            {
                var temporary = Path.Combine(folder, ".doc.docx.tmp");
                File.WriteAllBytes(temporary, saved);
                Pause(7000);
                Retry(() => File.Replace(temporary, path, Path.Combine(folder, "doc.docx.bak")));
                break;
            }
            case "inplace":
                Retry(() => File.WriteAllBytes(path, saved));
                break;
            default: throw new ArgumentException(how);
        }
        return Convert.ToHexString(SHA256.HashData(saved));
    }

    /// <summary>
    /// A vault's provider (this process connected to the sync root, as CryptDrive is) with a file kept on this PC (fetched,
    /// in sync) and a folder never opened; then it waits for good, to be killed.
    /// </summary>
    private static async Task RunProviderAsync(Order order)
    {
        PlaceholderCompatibility.ExposeForProcess();
        var vault = new Wave3Vault();
        vault.AddDirectory("sub");
        vault.Add("sub/inner.bin", RandomNumberGenerator.GetBytes(1000));
        vault.Add("video.bin", RandomNumberGenerator.GetBytes(500_000));
        var provider = new CloudFilesProvider(order.Path, vault) { DisplayName = "CryptDrive wave 3 child", VaultId = order.VaultId, BaselineFile = order.BaselineFile };
        provider.Start();
        var video = Path.Combine(order.Path, "video.bin");
        await Wave3RootCauseTests.WaitUntilAsync(() => File.Exists(video) && Directory.Exists(Path.Combine(order.Path, "sub")));
        var hydrated = Wave3RootCauseTests.Hydrate(video);
        if (hydrated.Failed) throw new IOException($"The kept file could not be fetched: {hydrated}");
        await Wave3RootCauseTests.WaitUntilAsync(() => CloudFilesProvider.IsInSyncPlaceholder(video) && (File.GetAttributes(video) & (FileAttributes)0x00400000) == 0);
        File.WriteAllText(order.Ready, "ready");
        Thread.Sleep(Timeout.Infinite);
        GC.KeepAlive(provider);
    }
}
