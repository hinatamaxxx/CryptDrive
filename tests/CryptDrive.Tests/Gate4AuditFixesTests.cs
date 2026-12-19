using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Gate 4 regression tests covering accepted minimal fixes from the 4 Gate 3 blind audits
/// (Neon P1-1..P1-5/P2-1..P2-2, Fable P1-2/P2-3/P2-5/P2-6, Opus F1..F5, Sol P1-01..P1-06/P2-01..P2-10).
/// </summary>
public sealed class Gate4AuditFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDrive-Gate4-" + Guid.NewGuid().ToString("N")[..8]);

    private (NativeVault Vault, NativeVaultFileSystem Fs, LocalVaultStorage Storage) MakeLocalVault(string name)
    {
        var dir = Path.Combine(_root, name);
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var storage = new LocalVaultStorage(created.Folder);
        var vault = new NativeVault(storage, key);
        var fs = new NativeVaultFileSystem("v-" + name, name, vault);
        return (vault, fs, storage);
    }

    private static async Task<TransferJob> RunOnQueueAsync(Func<TransferQueue, TransferJob> start)
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => start(queue));
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(15));
            return job;
        }
        finally
        {
            dispatcher?.BeginInvokeShutdown(DispatcherPriority.Normal);
            thread.Join(TimeSpan.FromSeconds(5));
        }
    }

    private static string ReadAll(NativeVault vault, string path)
    {
        using var ms = new MemoryStream();
        vault.ReadAsync(path, ms).GetAwaiter().GetResult();
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // ---------------------------------------------------------------- Opus F2: SessionEnding with production SyncContext

    private sealed class TrackedOwned : IAsyncDisposable
    {
        public bool Disposed;
        public async ValueTask DisposeAsync()
        {
            await Task.Yield();
            Disposed = true;
        }
    }

    [Fact]
    public void OpusF2_StopAllForSessionEnding_with_DispatcherSynchronizationContext_completes_under_1s()
    {
        WindowPagesTests.OnSta(() =>
        {
            var prev = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var started = new TaskCompletionSource();
                var owned = new TrackedOwned();
                var job = queue.Enqueue(new TransferJob("session-ending-test", "", async (_, token) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }, "v") { Owned = owned });
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
                sw.Stop();

                Assert.True(job.WorkStopped.IsCompleted);
                Assert.True(owned.Disposed);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Expected <1s, took {sw.Elapsed}");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prev);
            }
        });
    }

    // ---------------------------------------------------------------- Opus F3 + Sol P2-07 + Fable P2-6: SyncState

    [Fact]
    public void OpusF3_SyncState_treats_CryptographicException_as_transient_and_recovers_when_readable()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "transient-dpapi.sync");
        using (var seed = new SyncState(file, "v-f3"))
            seed.SetBaseline("existing.txt", new SyncBaseline("v-f3", "o1", "r1", "AA", 1, "id-1"));
        var originalBytes = File.ReadAllBytes(file);

        // Simulate a transient DPAPI failure (NTE_BAD_KEY_STATE 0x8009000B, not a corrupt/truncated payload).
        SyncState.ReadDiskForTesting.Value = (_, _) => throw new System.Security.Cryptography.CryptographicException("Key not valid for use in specified state.") { HResult = unchecked((int)0x8009000B) };
        try
        {
            using var state = new SyncState(file, "v-f3");
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("added.txt", new SyncBaseline("v-f3", "o2", "r2", "BB", 2, "id-2"));
            Assert.Equal(originalBytes, File.ReadAllBytes(file)); // Untouched while unreadable
            Assert.True(state.PendingCount > 0); // Queued as transient overlay, NOT discarded as permanently corrupt

            // DPAPI key becomes available again.
            SyncState.ReadDiskForTesting.Value = null;

            state.Flush();
            Assert.Equal(RecordRead.Read, state.State);
            Assert.Equal(0, state.PendingCount);
            Assert.Equal("AA", state.GetBaseline("existing.txt")?.PlainSha256);
            Assert.Equal("BB", state.GetBaseline("added.txt")?.PlainSha256);
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
        }
    }

    [Fact]
    public void SolP207_SyncState_replays_ForgetBaselines_before_Move_in_order()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "ordered-ops.sync");
        using (var initial = new SyncState(file, "v-ord"))
            initial.SetBaseline("A/doc.txt", new SyncBaseline("v-ord", "o1", "r1", "AA", 1, "id-a"));

        SyncState state;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            state = new SyncState(file, "v-ord");
            Assert.Equal(RecordRead.Unread, state.State);
            state.ForgetBaselines("A");
            state.Move("A", "B");
        }
        using (state)
        {
            state.Flush();
            Assert.Equal(RecordRead.Read, state.State);
            Assert.Null(state.GetBaseline("A/doc.txt"));
            Assert.Null(state.GetBaseline("B/doc.txt"));
        }
        using var reloaded = new SyncState(file, "v-ord");
        Assert.Null(reloaded.GetBaseline("B/doc.txt"));
    }

    [Fact]
    public async Task FableP26_SyncState_rearms_timer_after_failed_debounced_save()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "retry-save.sync");
        using (var initial = new SyncState(file, "v-retry"))
            initial.SetBaseline("old.txt", new SyncBaseline("v-retry", "o1", "r1", "AA", 1, "id-1"));

        var previousRetry = SyncState.RetryEvery;
        SyncState.RetryEvery = TimeSpan.FromMilliseconds(150);
        try
        {
            using var state = new SyncState(file, "v-retry", TimeSpan.FromMilliseconds(50));
            // Hold the file without delete sharing so DurableFile's 5 swap attempts fail while the debounce timer fires.
            using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                state.SetBaseline("new.txt", new SyncBaseline("v-retry", "o2", "r2", "BB", 2, "id-2"));
                // Wait long enough for the 50ms debounce + 5 retries (~1.5s max) to fail while held.
                await Task.Delay(TimeSpan.FromMilliseconds(1800));
            }
            // Now released: do NOT call Flush() or mutate again — the re-armed retry timer MUST persist "new.txt".
            var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
            var persisted = false;
            while (DateTime.UtcNow < deadline)
            {
                using var probe = new SyncState(file, "v-retry");
                if (probe.GetBaseline("new.txt")?.PlainSha256 == "BB") { persisted = true; break; }
                await Task.Delay(100);
            }
            Assert.True(persisted, "Expected SyncState retry timer to re-arm and persist after transient save failure.");
        }
        finally
        {
            SyncState.RetryEvery = previousRetry;
        }
    }

    // ---------------------------------------------------------------- Fable P1-2: Drive PATCH pre-commit check

    [Fact]
    public async Task FableP12_DriveVaultStorage_PATCH_precommit_check_detects_concurrent_remote_edit()
    {
        using var drive = new MemoryDrive();
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "changes-f12.txt")
        };

        await storage.WriteAllBytesAsync("doc.c9r", "v1-bytes"u8.ToArray());
        var initial = await storage.FindAsync("doc.c9r");
        Assert.NotNull(initial);
        var id = initial!.ObjectId!;

        // Overwrite starts, streams bytes, and another PC commits v2 on Drive right before PATCH commits.
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            storage.WriteAsync("doc.c9r", 10, null, async stream =>
            {
                await stream.WriteAsync("pc-a-stale"u8.ToArray());
                drive.Overwrite(id, "pc-b-winner!"u8.ToArray());
            }, CancellationToken.None));

        // PC B's content MUST still be intact on Drive!
        Assert.Equal("pc-b-winner!"u8.ToArray(), drive.Items[id].Content);

        // And via MutateAsync with expected target, returns Conflict outcome cleanly.
        var fresh = await storage.FindAsync("doc.c9r");
        Assert.NotNull(fresh);
        var res = await storage.MutateAsync(
            StorageTarget.Of("doc.c9r", fresh!),
            new StorageMutation.Write(10, null, async stream =>
            {
                await stream.WriteAsync("pc-a-again"u8.ToArray());
                drive.Overwrite(id, "pc-b-second"u8.ToArray());
            }),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, res.Outcome);
        Assert.Equal("pc-b-second"u8.ToArray(), drive.Items[id].Content);
    }

    // ---------------------------------------------------------------- Fable P2-5 / Sol P2-10: ByHandleFileInformation 52-byte layout

    [Fact]
    public void FableP25_ByHandleFileInformation_is_52_bytes_with_LastWriteTime_at_offset_20()
    {
        Assert.Equal(52, Marshal.SizeOf<FileHandles.ByHandleFileInformation>());
        Assert.Equal((nint)4, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.CreationTime)));
        Assert.Equal((nint)12, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.LastAccessTime)));
        Assert.Equal((nint)20, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.LastWriteTime)));
        Assert.Equal((nint)28, Marshal.OffsetOf<FileHandles.ByHandleFileInformation>(nameof(FileHandles.ByHandleFileInformation.VolumeSerialNumber)));
    }

    // ---------------------------------------------------------------- Neon P1-1 + Sol P1-01: MergeVaultFolderAsync given set

    [Fact]
    public async Task NeonP11_MergeVaultFolderAsync_protects_numbered_and_case_variant_siblings()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p11");
        using var _ = vault;

        // Repro A: Dest/Docs/backup is a FILE; Src/Docs has DIR backup/a.txt ("v1") and DIR backup (2)/a.txt ("v2").
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Docs");
        await vault.WriteAsync("Dest/Docs/backup", new MemoryStream("existing-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src");
        await vault.CreateDirectoryAsync("Src/Docs");
        await vault.CreateDirectoryAsync("Src/Docs/backup");
        await vault.WriteAsync("Src/Docs/backup/a.txt", new MemoryStream("v1"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src/Docs/backup (2)");
        await vault.WriteAsync("Src/Docs/backup (2)/a.txt", new MemoryStream("v2"u8.ToArray()));

        var destDocsKey = await fs.DirectoryKeyAsync("Dest/Docs");
        var movedAll = await VaultExplorerWindow.MergeVaultFolderAsync(
            fs, fs.FsId, "Src/Docs", "Dest/Docs", destDocsKey, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        Assert.True(movedAll);
        Assert.Equal("existing-file", ReadAll(vault, "Dest/Docs/backup"));
        // Both folders and both a.txt versions must survive without clobbering each other.
        var children = (await vault.ListAsync("Dest/Docs")).Where(e => e.IsDirectory).Select(e => ReadAll(vault, e.Path + "/a.txt")).OrderBy(x => x).ToList();
        Assert.Equal(["v1", "v2"], children);

        // Repro B: Case-variant siblings Report.txt ("upper") and report.txt ("lower") merged with Overwrite over existing Dest2/report.txt.
        await vault.CreateDirectoryAsync("Dest2");
        await vault.WriteAsync("Dest2/report.txt", new MemoryStream("old"u8.ToArray()));
        await vault.CreateDirectoryAsync("Src2");
        await vault.WriteAsync("Src2/Report.txt", new MemoryStream("upper"u8.ToArray()));
        await vault.WriteAsync("Src2/report.txt", new MemoryStream("lower"u8.ToArray()));

        var dest2Key = await fs.DirectoryKeyAsync("Dest2");
        await VaultExplorerWindow.MergeVaultFolderAsync(
            fs, fs.FsId, "Src2", "Dest2", dest2Key, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        var dest2Files = (await vault.ListAsync("Dest2")).Select(e => ReadAll(vault, e.Path)).OrderBy(x => x).ToList();
        Assert.Equal(["lower", "upper"], dest2Files);
    }

    // ---------------------------------------------------------------- Neon P1-2: TransferQueue subfolder given set

    [Fact]
    public async Task NeonP12_TransferQueue_Upload_protects_subfolder_siblings_from_overwrite_and_cut_loss()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p12");
        using var _ = vault;
        await vault.CreateDirectoryAsync("Docs");
        await vault.WriteAsync("Docs/backup", new MemoryStream("vault-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("Docs/v1.0.bak");

        // Local Docs has BOTH folder mismatch + numbered sibling AND file mismatch + numbered sibling!
        var localDocs = Path.Combine(_root, "local-p12", "Docs");
        Directory.CreateDirectory(Path.Combine(localDocs, "backup"));
        Directory.CreateDirectory(Path.Combine(localDocs, "backup (2)"));
        File.WriteAllText(Path.Combine(localDocs, "backup", "a.txt"), "dir-v1");
        File.WriteAllText(Path.Combine(localDocs, "backup (2)", "a.txt"), "dir-v2");
        File.WriteAllText(Path.Combine(localDocs, "v1.0.bak"), "file-v1");
        File.WriteAllText(Path.Combine(localDocs, "v1.0 (2).bak"), "file-v2");

        var job = await RunOnQueueAsync(queue => queue.Upload(fs, [new LocalTransferSource(localDocs)], "",
            ExistingFilePolicy.Overwrite, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: true));
        Assert.Equal(TransferState.Completed, job.State);

        // Existing vault file & folder stay intact.
        Assert.Equal("vault-file", ReadAll(vault, "Docs/backup"));
        Assert.True((await vault.FindAsync("Docs/v1.0.bak"))?.IsDirectory);

        // Both uploaded directories' a.txt survived in distinct folders.
        var dirContents = (await vault.ListAsync("Docs"))
            .Where(e => e.IsDirectory && e.Name.StartsWith("backup", StringComparison.OrdinalIgnoreCase))
            .Select(e => ReadAll(vault, e.Path + "/a.txt"))
            .OrderBy(x => x)
            .ToList();
        Assert.Equal(["dir-v1", "dir-v2"], dirContents);

        // Both uploaded files survived without clobbering each other.
        var fileContents = (await vault.ListAsync("Docs"))
            .Where(e => !e.IsDirectory && e.Name.StartsWith("v1.0", StringComparison.OrdinalIgnoreCase))
            .Select(e => ReadAll(vault, e.Path))
            .OrderBy(x => x)
            .ToList();
        Assert.Equal(["file-v1", "file-v2"], fileContents);
    }

    // ---------------------------------------------------------------- Neon P1-3 + Sol P1-06: Contract A on merge & copy

    [Fact]
    public async Task NeonP13_SolP106_FolderMerge_and_RecursiveCopy_enforce_ContractA_DirectoryKey()
    {
        var (vault, fs, _) = MakeLocalVault("neon-p13");
        using var _ = vault;

        await vault.CreateDirectoryAsync("Src");
        await vault.CreateDirectoryAsync("Src/Box");
        await vault.WriteAsync("Src/Box/item.txt", new MemoryStream("hello"u8.ToArray()));
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Box");

        var originalDestKey = await fs.DirectoryKeyAsync("Dest");
        // Another PC replaces Dest with a brand-new folder also containing Box.
        await vault.MoveAsync("Dest", "Dest-old");
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Box");

        await Assert.ThrowsAsync<DirectoryReplacedException>(() =>
            VaultExplorerWindow.ResolveVerifiedMergeTargetAsync(fs, "Dest", originalDestKey, "Dest/Box", CancellationToken.None));
        // Nothing written into replacement Dest/Box!
        Assert.Empty(await vault.ListAsync("Dest/Box"));

        // Direct stale expectedIntoKey into MergeVaultFolderAsync also throws DirectoryReplacedException.
        var oldBoxKey = await fs.DirectoryKeyAsync("Dest-old/Box");
        await Assert.ThrowsAsync<DirectoryReplacedException>(() =>
            VaultExplorerWindow.MergeVaultFolderAsync(fs, fs.FsId, "Src/Box", "Dest/Box", oldBoxKey, move: false, ExistingFilePolicy.Overwrite, null, CancellationToken.None));
        Assert.Empty(await vault.ListAsync("Dest/Box"));
    }

    // ---------------------------------------------------------------- Sol P1-02: Empty-only directory delete on merge

    private sealed class LateArrivalFs(NativeVaultFileSystem inner, Func<Task> onBeforeEmptyDelete) : IVaultFileSystem
    {
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken ct = default) => inner.ListAsync(folder, ct);
        public Task<(IReadOnlyList<VaultFsItem>? Items, DirectoryKey? Key)> ListVerifiedAsync(string folder, DirectoryKey? expected, CancellationToken ct = default) => inner.ListVerifiedAsync(folder, expected, ct);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task CreateFolderAsync(string path, CancellationToken ct = default) => inner.CreateFolderAsync(path, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task MoveAsync(string from, string to, CancellationToken ct = default) => inner.MoveAsync(from, to, ct);
        public Task MoveAsync(string from, string to, DirectoryKey? into, CancellationToken ct) => inner.MoveAsync(from, to, into, ct);
        public Task CopyAsync(string from, string to, CancellationToken ct = default) => inner.CopyAsync(from, to, ct);
        public Task CopyAsync(string from, string to, DirectoryKey? into, CancellationToken ct) => inner.CopyAsync(from, to, into, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken ct = default, Action<long>? progress = null) => inner.WriteAsync(path, source, ct, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken ct = default) => inner.DirectoryKeyAsync(folder, ct);
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken ct = default)
        {
            await onBeforeEmptyDelete();
            return await inner.DeleteEmptyDirectoryAsync(path, expectedKey, ct);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SolP102_MergeVaultFolderAsync_retains_source_folder_when_late_child_arrives()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p102");
        using var _ = vault;

        await vault.CreateDirectoryAsync("Source");
        await vault.CreateDirectoryAsync("Source/Pack");
        await vault.WriteAsync("Source/Pack/first.txt", new MemoryStream("first"u8.ToArray()));
        await vault.CreateDirectoryAsync("Dest");
        await vault.CreateDirectoryAsync("Dest/Pack");

        var lateArrived = false;
        var wrapped = new LateArrivalFs(fs, async () =>
        {
            if (!lateArrived)
            {
                lateArrived = true;
                await vault.WriteAsync("Source/Pack/late.txt", new MemoryStream("late-data"u8.ToArray()));
            }
        });

        var destPackKey = await fs.DirectoryKeyAsync("Dest/Pack");
        var movedAll = await VaultExplorerWindow.MergeVaultFolderAsync(
            wrapped, fs.FsId, "Source/Pack", "Dest/Pack", destPackKey, move: true, ExistingFilePolicy.Overwrite, null, CancellationToken.None);

        Assert.False(movedAll);
        Assert.Equal("first", ReadAll(vault, "Dest/Pack/first.txt"));
        // The late-arriving file MUST NOT be recursively deleted with Source/Pack!
        Assert.Equal("late-data", ReadAll(vault, "Source/Pack/late.txt"));
    }

    // ---------------------------------------------------------------- Sol P1-03 + P1-04: ReplaceAsync guards

    [Fact]
    public async Task SolP103_P104_ReplaceAsync_rejects_directory_type_change_and_retains_edited_aside()
    {
        var (vault, _, _) = MakeLocalVault("sol-p103");
        using var _ = vault;

        // P1-03: Destination became a populated directory -> ReplaceAsync rejects with StorageConflictException and preserves it.
        await vault.CreateDirectoryAsync("From");
        await vault.WriteAsync("From/notes", new MemoryStream("src-file"u8.ToArray()));
        await vault.CreateDirectoryAsync("To");
        await vault.CreateDirectoryAsync("To/notes");
        await vault.WriteAsync("To/notes/keep.txt", new MemoryStream("precious"u8.ToArray()));

        await Assert.ThrowsAsync<StorageConflictException>(() =>
            vault.ReplaceAsync("From/notes", "To/notes", move: true, expectedVersion: "v1"));
        Assert.Equal("precious", ReadAll(vault, "To/notes/keep.txt"));
        Assert.Equal("src-file", ReadAll(vault, "From/notes"));

        // P1-03 reverse: Source became a directory -> ReplaceAsync rejects and rolls back Step 1!
        await vault.CreateDirectoryAsync("FromDir");
        await vault.WriteAsync("FromDir/child.txt", new MemoryStream("c"u8.ToArray()));
        await vault.WriteAsync("To/target.txt", new MemoryStream("original-target"u8.ToArray()));
        var targetEntry = await vault.FindAsync("To/target.txt");
        await Assert.ThrowsAsync<StorageConflictException>(() =>
            vault.ReplaceAsync("FromDir", "To/target.txt", move: true, expectedVersion: targetEntry!.Version));
        Assert.Equal("original-target", ReadAll(vault, "To/target.txt"));
        Assert.Equal("c", ReadAll(vault, "FromDir/child.txt"));
    }

    private sealed class EditAsideMidSwapStorage(IVaultStorage inner, Func<string, Task> afterAsideMove) : IVaultStorage
    {
        private bool _edited;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct)
        {
            var result = await inner.MutateAsync(expected, change, ct);
            if (!_edited && change is StorageMutation.Move move && result.Applied)
            {
                _edited = true;
                await afterAsideMove(move.NewPath);
            }
            return result;
        }
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task SolP104_ReplaceAsync_retains_aside_file_if_edited_concurrently_before_step3_delete()
    {
        var dir = Path.Combine(_root, "sol-p104");
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var inner = new LocalVaultStorage(created.Folder);
        NativeVault? vault = null;
        var wrapped = new EditAsideMidSwapStorage(inner, async _ =>
        {
            // Another client discovers the visible .cryptdrive-replaced-* aside file and edits it mid-swap.
            var aside = (await vault!.ListAsync("")).Single(e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
            await vault.WriteAsync(aside.Path, new MemoryStream("edited-aside-content"u8.ToArray()));
        });
        using (vault = new NativeVault(wrapped, key))
        {
            await vault.WriteAsync("old.txt", new MemoryStream("old-v1"u8.ToArray()));
            await vault.WriteAsync("new.txt", new MemoryStream("new-v2"u8.ToArray()));
            var oldEntry = await vault.FindAsync("old.txt");

            await vault.ReplaceAsync("new.txt", "old.txt", move: true, expectedVersion: oldEntry!.Version);

            Assert.Equal("new-v2", ReadAll(vault, "old.txt"));
            var asideKept = (await vault.ListAsync("")).SingleOrDefault(e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
            Assert.NotNull(asideKept);
            Assert.Equal("edited-aside-content", ReadAll(vault, asideKept!.Path));
        }
    }

    // ---------------------------------------------------------------- Sol P1-05: Create-only Skip / KeepBoth

    private sealed class ConcurrentArrivalFs(NativeVaultFileSystem inner, Func<string, Task> beforeFirstWrite) : IVaultFileSystem
    {
        private bool _injected;
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken ct = default) => inner.ListAsync(folder, ct);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task CreateFolderAsync(string path, CancellationToken ct = default) => inner.CreateFolderAsync(path, ct);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task MoveAsync(string from, string to, CancellationToken ct = default) => inner.MoveAsync(from, to, ct);
        public Task CopyAsync(string from, string to, CancellationToken ct = default) => inner.CopyAsync(from, to, ct);
        public Task<Stream> OpenReadAsync(string path, CancellationToken ct = default) => inner.OpenReadAsync(path, ct);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken ct = default, Action<long>? progress = null) => inner.WriteAsync(path, source, ct, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken ct = default) => inner.DirectoryKeyAsync(folder, ct);
        public Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? parent, CancellationToken ct) => inner.CreateFolderInAsync(path, parent, ct);
        public Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken ct = default, Action<long>? progress = null) =>
            inner.WriteConfirmedAsync(path, source, into, ct, progress);
        public async Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken ct = default, Action<long>? progress = null)
        {
            if (!_injected)
            {
                _injected = true;
                await beforeFirstWrite(path);
            }
            return await inner.WriteConfirmedCreateOnlyAsync(path, source, into, ct, progress);
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task SolP105_TransferQueue_Skip_and_KeepBoth_never_overwrite_concurrent_remote_file()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p105");
        using var _ = vault;
        // Case 1: Skip + cut — remote new.txt arrives after listing; must NOT overwrite remote, and local cut file stays!
        var localSkip = Path.Combine(_root, "p105-skip", "new.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(localSkip)!);
        File.WriteAllText(localSkip, "local-skip");
        var fsSkip = new ConcurrentArrivalFs(fs, async path =>
            await vault.WriteAsync(path, new MemoryStream("remote-first"u8.ToArray())));

        var jobSkip = await RunOnQueueAsync(queue => queue.Upload(fsSkip, [new LocalTransferSource(localSkip)], "",
            ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: true));
        Assert.Equal(TransferState.Completed, jobSkip.State);
        Assert.Equal("remote-first", ReadAll(vault, "new.txt"));
        Assert.True(File.Exists(localSkip), "Skipped cut source must stay on disk");

        // Case 2: KeepBoth — remote arrived.txt arrives after listing; must NOT overwrite remote and lands as arrived (2).txt!
        var localKeep = Path.Combine(_root, "p105-keep", "arrived.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(localKeep)!);
        File.WriteAllText(localKeep, "local-keep");
        var fsKeep = new ConcurrentArrivalFs(fs, async path =>
            await vault.WriteAsync(path, new MemoryStream("remote-arrived"u8.ToArray())));

        var jobKeep = await RunOnQueueAsync(queue => queue.Upload(fsKeep, [new LocalTransferSource(localKeep)], "",
            ExistingFilePolicy.KeepBoth, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources: false));
        Assert.Equal(TransferState.Completed, jobKeep.State);
        Assert.Equal("remote-arrived", ReadAll(vault, "arrived.txt"));
        Assert.Equal("local-keep", ReadAll(vault, "arrived (2).txt"));
    }

    // ---------------------------------------------------------------- Sol P2-04, P2-06, P2-09 & P3

    [Fact]
    public void SolP204_FreeSyncFolder_skips_path_occupied_by_existing_file()
    {
        Directory.CreateDirectory(_root);
        var previousParent = VaultCatalog.DefaultSyncParent;
        var fileAtRoot = Path.Combine(_root, "Reports");
        File.WriteAllText(fileAtRoot, "ordinary-file");
        var oldSub = Path.Combine(_root, "OldVault");
        Directory.CreateDirectory(oldSub);

        var allocated = VaultCatalog.RenamedSyncFolder(oldSub, "Reports", []);
        Assert.Equal(Path.Combine(_root, "Reports (2)"), allocated);
    }

    [Fact]
    public async Task SolP206_EnsureDirectoryInAsync_reuses_live_directory_in_early_occupied_branch()
    {
        var (vault, _, _) = MakeLocalVault("sol-p206");
        using var _ = vault;
        await vault.CreateDirectoryAsync("Shared");
        var existingId = await vault.DirectoryIdAsync("Shared");
        Assert.NotNull(existingId);

        var reusedId = await vault.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
        Assert.Equal(existingId, reusedId);
    }

    [Fact]
    public async Task SolP209_TransferQueue_Upload_keeps_empty_cut_folder_when_provenOutside_is_false()
    {
        var (vault, fs, _) = MakeLocalVault("sol-p209");
        using var _ = vault;
        var emptyDir = Path.Combine(_root, "p209-empty-cut");
        Directory.CreateDirectory(emptyDir);

        var job = await RunOnQueueAsync(queue => queue.Upload(fs, [new LocalTransferSource(emptyDir, requireReceipt: false)], "",
            ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            deleteSources: true, provenOutside: false));

        Assert.Equal(TransferState.Completed, job.State);
        Assert.True(Directory.Exists(emptyDir), "Empty cut folder must stay when provenOutside is false");
        Assert.True(job.KeptSources >= 1);
    }

    // ---------------------------------------------------------------- Gate 5: Final Surgical Seal

    private sealed class RefusingPlaceholders : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => CloudFilesProvider.LocalEvidenceOf(path);
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => false;
    }

    private sealed class TrackingBackend(IVaultBackend inner) : IVaultBackend
    {
        public readonly List<string> Puts = [];
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) { Puts.Add(vaultPath); await inner.PutFileAsync(vaultPath, plaintext, ct); }
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) { Puts.Add(vaultPath); return inner.PutVersionAsync(vaultPath, plaintext, expected, ct); }
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => inner.CurrentFileAsync(vaultPath, ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Gate5_Unread_SyncState_defers_without_overwriting_or_spamming_conflict_copies()
    {
        var (vault, _, _) = MakeLocalVault("g5-unread");
        var folder = Directory.CreateDirectory(Path.Combine(_root, "g5-unread-sync")).FullName;
        var syncFile = Path.Combine(_root, "g5-unread.sync");
        File.WriteAllBytes(syncFile, RandomNumberGenerator.GetBytes(256)); // DPAPI ERROR_INVALID_DATA -> Unread

        await vault.WriteAsync("plan.txt", new MemoryStream("the other PC's plan"u8.ToArray()));
        await using var backend = new TrackingBackend(new NativeVaultBackend(vault));
        await backend.ListChildrenAsync("");
        using var provider = new CloudFilesProvider(folder, backend)
        {
            VaultId = "v-g5-unread", BaselineFile = syncFile, Placeholders = new RefusingPlaceholders()
        };
        var local = Path.Combine(folder, "plan.txt");
        File.WriteAllText(local, "this PC's plan");

        await provider.UploadWhenReadyAsync(local);
        await provider.UploadWhenReadyAsync(local);
        await provider.UploadWhenReadyAsync(local);

        Assert.Equal(RecordRead.Unread, provider.SyncState.State);
        Assert.False(provider.SyncState.TryGetCopy("plan.txt", out _));
        Assert.Empty(backend.Puts);
        Assert.Equal("this PC's plan", File.ReadAllText(local));
        using var remote = new MemoryStream();
        await vault.ReadAsync("plan.txt", remote);
        Assert.Equal("the other PC's plan", System.Text.Encoding.UTF8.GetString(remote.ToArray()));
    }

    [Fact]
    public void Gate5_SyncState_treats_corrupt_DPAPI_payload_and_empty_file_as_permanently_corrupt()
    {
        Directory.CreateDirectory(_root);
        // 1) Corrupt DPAPI blob (flipped byte -> ERROR_INVALID_DATA 0x0000000D) -> permanent fail-closed, PendingCount == 0.
        var tampered = Path.Combine(_root, "g5-tampered.sync");
        using (var seed = new SyncState(tampered, "v-g5"))
            seed.SetBaseline("a.txt", new SyncBaseline("v-g5", "o1", "r1", "AA", 1, "id-1"));
        var bytes = File.ReadAllBytes(tampered);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(tampered, bytes);

        using (var state = new SyncState(tampered, "v-g5", TimeSpan.FromMilliseconds(50)))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("b.txt", new SyncBaseline("v-g5", "o2", "r2", "BB", 2, "id-2"));
            state.ForgetBaselines("a.txt");
            state.Move("b.txt", "c.txt");
            Assert.Equal(0, state.PendingCount);
            Assert.Equal(bytes, File.ReadAllBytes(tampered));
        }

        // 2) Empty 0-byte .sync file -> permanent fail-closed, PendingCount == 0.
        var empty = Path.Combine(_root, "g5-empty.sync");
        File.WriteAllBytes(empty, []);
        using (var state = new SyncState(empty, "v-g5"))
        {
            Assert.Equal(RecordRead.Unread, state.State);
            state.SetBaseline("x.txt", new SyncBaseline("v-g5", "o3", "r3", "CC", 3, "id-3"));
            Assert.Equal(0, state.PendingCount);
            Assert.Empty(File.ReadAllBytes(empty));
        }
    }

    [Fact]
    public async Task Gate5_NativeVaultBackend_CurrentFileAsync_resolves_case_via_AsLastListed()
    {
        var (vault, _, _) = MakeLocalVault("g5-case");
        await vault.WriteAsync("Foo.txt", new MemoryStream("remote-v2"u8.ToArray()));
        await using var backend = new NativeVaultBackend(vault);
        await backend.ListChildrenAsync("");

        var found = await backend.CurrentFileAsync("foo.txt");
        Assert.NotNull(found);
        Assert.Equal("Foo.txt", found!.Path);

        Assert.True(await backend.CopyAsync("foo.txt", "FooCopy.txt"));
        Assert.Equal("remote-v2", ReadAll(vault, "FooCopy.txt"));
    }

    private sealed class FailPostMoveFindStorage(IVaultStorage inner) : IVaultStorage
    {
        private readonly HashSet<string> _movedTargets = new(StringComparer.Ordinal);
        public bool InjectFailure = true;
        public int PostMoveFindCalls;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default)
        {
            if (InjectFailure && _movedTargets.Remove(path))
            {
                PostMoveFindCalls++;
                throw new IOException("Transient read hiccup after move");
            }
            return inner.FindAsync(path, ct);
        }
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public async Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default)
        {
            await inner.MoveAsync(oldPath, newPath, ct);
            _movedTargets.Add(newPath);
        }
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task Gate5_MoveAsync_and_ReplaceAsync_succeed_when_post_move_FindAsync_throws_transiently()
    {
        var dir = Path.Combine(_root, "g5-move");
        var created = CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "pw");
        var storage = new FailPostMoveFindStorage(new LocalVaultStorage(created.Folder));
        using var vault = new NativeVault(storage, key);

        await vault.WriteAsync("a.txt", new MemoryStream("alpha"u8.ToArray()));
        await vault.MoveAsync("a.txt", "b.txt");
        Assert.Equal(0, storage.PostMoveFindCalls); // Normal MoveAsync does not even query post-move FindAsync.

        await vault.WriteAsync("src.txt", new MemoryStream("new-body"u8.ToArray()));
        await vault.WriteAsync("dst.txt", new MemoryStream("old-body"u8.ToArray()));
        // Step 1 MoveReturningEntryAsync tolerates post-move FindAsync IOException so ReplaceAsync finishes cleanly.
        await vault.ReplaceAsync("src.txt", "dst.txt", move: true);
        Assert.Equal(1, storage.PostMoveFindCalls);
        storage.InjectFailure = false;
        Assert.Equal("new-body", ReadAll(vault, "dst.txt"));
        Assert.DoesNotContain(await vault.ListAsync(""), e => e.Name.Contains(NativeVault.AsideMark, StringComparison.Ordinal));
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
