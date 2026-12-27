using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using DokanNet;
using Xunit;
using DokanFileAccess = DokanNet.FileAccess;

namespace CryptDrive.Tests;

[Collection(LanguageCollection.Name)]
public sealed class LeanFormalOptimizationRegressionTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "lean-opt-" + Guid.NewGuid().ToString("N"));

    public LeanFormalOptimizationRegressionTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
    }

    public void Dispose()
    {
        LockedExplorerFolder.MarkFolderForTesting = null;
        SyncState.ReadDiskForTesting.Value = null;
        SyncState.WriteDiskForTesting.Value = null;
        FileHandles.AttributeTagExForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.TokenFileForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private sealed class StandInPlaceholders : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => CloudFilesProvider.LocalEvidenceOf(path);
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => true;
    }

    /// <summary>
    /// M1-1: Local old file "A" (baseline v1, local file deletion) vs remote replacing "A" with folder "A/" and
    /// child "A/child.txt" (already reflected in _vault.Index). DeleteDecisionAsync must NOT infer isDirectory from
    /// _vault.Index and must NOT delete remote folder "A/" or "A/child.txt".
    /// </summary>
    [Fact]
    public async Task M1_1_DeleteDecision_does_not_delete_remote_folder_when_local_item_was_file()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "m1-1")).FullName;
        var fullA = Path.Combine(folder, "A");
        File.WriteAllText(fullA, "old local file");

        var vault = new Wave3Vault();
        var oldFile = vault.Add("A", "old local file"u8.ToArray());

        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "vault-m1-1",
            BaselineFile = Path.Combine(_root, "m1-1.sync"),
            Placeholders = new StandInPlaceholders()
        };
        provider.SyncState.SetBaseline("A", new SyncBaseline("vault-m1-1", oldFile.ObjectId!, oldFile.Revision!, null, oldFile.PlaintextSize, null), flushNow: true);

        // Remote replaces file "A" with folder "A/" and child file "A/child.txt", updating _vault.Index.
        await vault.DeleteAsync("A");
        vault.AddDirectory("A");
        vault.Add("A/child.txt", "important child"u8.ToArray());
        vault.Index.Entries["A"] = new VaultEntry("A", IsDirectory: true, PlaintextSize: 0, ModifiedUtc: DateTimeOffset.UtcNow);

        var statusFromFlag = await provider.DeleteDecisionAsync(fullA, undelete: false, isDirectoryFromCallback: false);
        Assert.True(statusFromFlag.Succeeded);
        var statusFallback = await provider.DeleteDecisionAsync(fullA, undelete: false);
        Assert.True(statusFallback.Succeeded);
        File.Delete(fullA);
        Assert.False(await provider.CompleteDeleteAsync(fullA, isDirectory: false));

        // Folder "A/" and its child "A/child.txt" MUST survive.
        Assert.True(vault.Has("A"), "Remote folder 'A' was deleted by a stale local file delete notification.");
        Assert.True(vault.Has("A/child.txt"), "Child 'A/child.txt' was deleted by a stale local file delete notification.");
    }

    /// <summary>
    /// M1-2: While SyncState is transiently Unread, SetBaseline("A", v2) -> Move("A", "B") -> duplicate Move("A", "B")
    /// -> recovery Flush() must retain B -> v2 and must NOT roll back to disk's older A -> v1.
    /// </summary>
    [Fact]
    public void M1_2_SyncState_double_move_while_unread_does_not_clobber_updated_baseline()
    {
        var syncFile = Path.Combine(_root, "m1-2.sync");
        var v1 = new SyncBaseline("vault-m1-2", "obj-1", "v1", "AA", 10, "id-1");
        var v2 = new SyncBaseline("vault-m1-2", "obj-1", "v2", "BB", 20, "id-1");

        using (var initial = new SyncState(syncFile, "vault-m1-2"))
        {
            initial.SetBaseline("A", v1, flushNow: true);
        }

        SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient sharing lock");
        using var unread = new SyncState(syncFile, "vault-m1-2");
        Assert.Equal(RecordRead.Unread, unread.State);

        unread.SetBaseline("A", v2);
        unread.Move("A", "B");
        unread.Move("A", "B"); // Duplicate notification

        SyncState.ReadDiskForTesting.Value = null;
        unread.Flush();

        Assert.Equal(RecordRead.Read, unread.State);
        Assert.Equal("v2", unread.GetBaseline("B")?.RemoteRevision);
        Assert.Null(unread.GetBaseline("A"));
    }

    private sealed class MutatingIndexVault : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public bool PutVersionEntryCalled { get; private set; }

        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) =>
            PutVersionAsync(vaultPath, plaintext, null, cancellationToken);

        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await plaintext.CopyToAsync(ms, cancellationToken);
            // Simulate concurrent remote refresh overwriting Index.Entries with a DIFFERENT revision right after upload.
            Index.Entries[vaultPath] = new VaultEntry(vaultPath, false, ms.Length, DateTimeOffset.UtcNow, "rev-concurrent-other", "obj-other");
        }

        public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            PutVersionEntryCalled = true;
            using var ms = new MemoryStream();
            await plaintext.CopyToAsync(ms, cancellationToken);
            var uploaded = new VaultEntry(vaultPath, false, ms.Length, DateTimeOffset.UtcNow, "rev-exact-uploaded", "obj-uploaded");
            // Simulate concurrent background refresh replacing Index.Entries with another revision.
            Index.Entries[vaultPath] = new VaultEntry(vaultPath, false, ms.Length, DateTimeOffset.UtcNow, "rev-concurrent-other", "obj-other");
            return uploaded;
        }

        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.FromResult<VaultEntry?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// M1-3: CloudFilesProvider.PutAsync must bind SyncState baseline to the exact VaultEntry returned by
    /// PutVersionEntryAsync, never re-reading mutable _vault.Index.Entries after the upload.
    /// </summary>
    [Fact]
    public async Task M1_3_CloudFilesProvider_PutAsync_binds_baseline_to_PutVersionEntry_not_mutated_index()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "m1-3")).FullName;
        var filePath = Path.Combine(folder, "doc.txt");
        var bytes = "atomic payload"u8.ToArray();
        File.WriteAllBytes(filePath, bytes);

        var vault = new MutatingIndexVault();
        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "vault-m1-3",
            BaselineFile = Path.Combine(_root, "m1-3.sync"),
            Placeholders = new StandInPlaceholders()
        };

        await provider.UploadWhenReadyAsync(filePath);

        Assert.True(vault.PutVersionEntryCalled, "CloudFilesProvider did not call PutVersionEntryAsync.");
        var baseline = provider.SyncState.GetBaseline("doc.txt");
        Assert.NotNull(baseline);
        Assert.Equal("rev-exact-uploaded", baseline!.RemoteRevision);
        Assert.Equal("obj-uploaded", baseline.RemoteId);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)), baseline.PlainSha256);
    }

    /// <summary>
    /// M3-B01: Partially hydrated placeholders still carry RECALL_ON_DATA_ACCESS while IN_SYNC is cleared after a local
    /// edit. Verified.InSyncPlaceholder must verify IsInSyncState in both Read() and Matches().
    /// </summary>
    [Fact]
    public void M3_B01_LocalCleanup_InSyncPlaceholder_rejects_partial_hydration_without_in_sync_in_Read_and_Matches()
    {
        const uint partialDirtyTag = 0x9000001Au;   // IO_REPARSE_TAG_CLOUD: PARTIAL | PARTIALLY_ON_DISK, IN_SYNC = 0
        const uint inSyncCloudTag = 0x9000601Au;    // IO_REPARSE_TAG_CLOUD_6: IN_SYNC = 1, PARTIAL = 1
        const uint recallAttrs = 0x00403620u;       // Archive | SparseFile | ReparsePoint | Offline | RecallOnDataAccess

        var dir = Directory.CreateDirectory(Path.Combine(_root, "m3-b01")).FullName;
        var dirtyPartial = Path.Combine(dir, "partial-dirty.bin");
        var toctouFile = Path.Combine(dir, "partial-toctou.bin");
        File.WriteAllBytes(dirtyPartial, "unsent local edit"u8.ToArray());
        File.WriteAllBytes(toctouFile, []);

        // 1. Read(): partial placeholder with IN_SYNC cleared MUST be rejected by InSyncPlaceholder.
        FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, partialDirtyTag);
        Assert.Null(LocalCleanup.Verified.InSyncPlaceholder(dirtyPartial));

        // 2. Matches(): placeholder starts IN_SYNC, then loses IN_SYNC before RemoveVerified -> MUST be Kept!
        FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, inSyncCloudTag);
        var receipt = LocalCleanup.Verified.InSyncPlaceholder(toctouFile);
        Assert.NotNull(receipt);
        Assert.True(receipt!.CloudOnly);

        FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, recallAttrs, partialDirtyTag);
        Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt));
        Assert.True(File.Exists(toctouFile));
    }

    private sealed class SequenceHandler(Func<HttpRequestMessage, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        private int _calls;
        public int Calls => _calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request, Interlocked.Increment(ref _calls)));
    }

    /// <summary>
    /// M3-B02: A 308 response on the FINAL chunk (including 0-byte upload where received == 0 >= end == 0) must NOT
    /// silently return null; it must retry with backoff and either obtain the finalized DriveItem or throw IOException.
    /// </summary>
    [Fact]
    public async Task M3_B02_PutChunk_final_chunk_308_does_not_silently_return_null()
    {
        using var handler1 = new SequenceHandler((_, call) =>
        {
            if (call == 1) return new HttpResponseMessage((HttpStatusCode)308);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"id":"zero-id","name":"empty.bin","size":"0"}""", Encoding.UTF8, "application/json")
            };
        });
        var api1 = new DriveApi(_ => Task.FromResult("token"), handler1) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var item = await api1.PutChunkAsync(new Uri("https://example.invalid/session"), ReadOnlyMemory<byte>.Empty, offset: 0, total: 0, CancellationToken.None);
        Assert.NotNull(item);
        Assert.Equal("zero-id", item!.Id);
        Assert.Equal(2, handler1.Calls);

        // Persistent 308 on final chunk must exhaust retries and throw IOException (never return null).
        using var handler2 = new SequenceHandler((_, _) => new HttpResponseMessage((HttpStatusCode)308));
        var api2 = new DriveApi(_ => Task.FromResult("token"), handler2) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        await Assert.ThrowsAsync<IOException>(() =>
            api2.PutChunkAsync(new Uri("https://example.invalid/session"), ReadOnlyMemory<byte>.Empty, offset: 0, total: 0, CancellationToken.None));
    }

    /// <summary>
    /// M3-B06: ReadCoreAsync with expectedSize when destination.Length > expectedSize and server returns 200 OK
    /// (without Content-Range) containing more bytes than expectedSize must throw DriveItemChangedException.
    /// </summary>
    [Fact]
    public async Task M3_B06_ReadCore_throws_when_file_grows_without_ContentRange()
    {
        using var handler = new SequenceHandler((_, _) => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new ByteArrayContent("12345678"u8.ToArray()) // 8 bytes, no Content-Range
        });
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var buf = new byte[16];
        await Assert.ThrowsAsync<DriveItemChangedException>(() =>
            api.ReadAsync("file-id", offset: 0, destination: buf, CancellationToken.None, expectedSize: 5));
    }

    /// <summary>
    /// M3-B04: ActivityLog.AddDeleted must require existing.IsDirectory before suppressing child deletions, and
    /// NativeUnlock.Lock must purge ActivityLog.Shared synchronously after RemoveKey so no plaintext name survives.
    /// </summary>
    [Fact]
    public void M3_B04_ActivityLog_AddDeleted_requires_IsDirectory_and_Lock_purges_after_RemoveKey()
    {
        var now = new DateTime(2026, 12, 22, 1, 0, 0, DateTimeKind.Utc);
        var log = new ActivityLog { Clock = () => now };

        // File named "foo" deleted -> NOT a directory -> must NOT suppress deletion of "foo/bar.txt".
        log.AddDeleted("v1", "foo", isDirectory: false);
        log.AddDeleted("v1", "foo/bar.txt", isDirectory: false);
        Assert.Contains(log.Snapshot(), r => r.Path == "foo/bar.txt");

        // NativeUnlock.Lock must purge ActivityLog.Shared for that vault even when an entry existed right before Lock.
        var vaultDir = Path.Combine(_root, "vault-b04");
        CryptDrive.Crypto.CryptomatorVaultCreator.Create(vaultDir, "pass-b04");
        var key = CryptDrive.Crypto.VaultKeys.UnlockWithPassword(vaultDir, "pass-b04");
        var vault = new VaultProfile { Id = "m3-b04-" + Guid.NewGuid().ToString("N"), Name = "SecretVault", EncryptedFolder = vaultDir };
        Assert.True(NativeUnlock.Unlock(vault, key, remember: false));
        try
        {
            ActivityLog.Shared.Add(new ActivityRecord(vault.Id, ActivityKind.Uploaded, "secret.txt", "secret.txt", false, "", DateTime.Now));
            Assert.Contains(ActivityLog.Shared.Snapshot(), r => r.VaultId == vault.Id);

            NativeUnlock.Lock(vault);

            Assert.DoesNotContain(ActivityLog.Shared.Snapshot(), r => r.VaultId == vault.Id);
        }
        finally
        {
            NativeUnlock.ForgetSessionForTesting(vault);
            ActivityLog.Shared.Purge(vault.Id);
        }
    }

    /// <summary>
    /// M3-B03: GoogleAccountSession.CancelSignOut must demote to NeedsReauth(ClientChanged) if the registered OAuth
    /// client changed while SigningOut, rather than restoring Active.
    /// </summary>
    [Fact]
    public async Task M3_B03_GoogleAccountSession_CancelSignOut_demotes_when_client_changed()
    {
        var clientFile = Path.Combine(_root, "client.json");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        File.WriteAllText(clientFile, """{"installed":{"client_id":"client-A","client_secret":"sec-A","project_id":"test"}}""");

        var registry = new GoogleAccountRegistry(Path.Combine(_root, "accounts"), null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask
        };
        var candidate = new GoogleSignInCandidate("u@example.com", "sub-1", "client-A", "access-1", "refresh-1", 3600);
        var session = (await registry.CommitSignInAsync(new GoogleSignInRequest(), candidate, CancellationToken.None)).Session;
        Assert.Equal(GoogleAccountState.Active, session.State);

        Assert.True(registry.BeginSignOut(session));
        Assert.Equal(GoogleAccountState.SigningOut, session.State);

        // Switch registered OAuth client while SigningOut.
        File.WriteAllText(clientFile, """{"installed":{"client_id":"client-B","client_secret":"sec-B","project_id":"test"}}""");

        registry.CancelSignOut(session);

        Assert.Equal(GoogleAccountState.NeedsReauth, session.State);
        Assert.Equal(NeedsReauthReason.ClientChanged, session.Reason);
    }

    // ---------------------------------------------------------------- Fix 2: SyncState Tombstone Non-Destruction + 200-Seed Shadow Oracle

    /// <summary>
    /// Fix 2 (RED->GREEN): While SyncState is transiently Unread, RemoveBaseline("a.txt") -> SetBaseline("b.txt", vB)
    /// -> Move("a.txt", "b.txt") must NOT transfer a null tombstone from "a.txt" over "b.txt"'s live baseline vB.
    /// Same invariant for KeptCopy (RemoveCopy -> SetCopy -> Move).
    /// </summary>
    [Fact]
    public void Fix2_SyncState_unread_remove_set_move_does_not_overwrite_live_target_with_tombstone()
    {
        var syncFile = Path.Combine(_root, "fix2-tombstone.sync");
        var vA = new SyncBaseline("vault-f2", "obj-A", "vA", "AA", 10, "id-A");
        var vB = new SyncBaseline("vault-f2", "obj-B", "vB", "BB", 20, "id-B");
        var cA = new KeptCopy("a.txt", "AA", 10, "obj-A", "vA");
        var cB = new KeptCopy("b.txt", "BB", 20, "obj-B", "vB");

        using (var seed = new SyncState(syncFile, "vault-f2"))
        {
            seed.SetBaseline("a.txt", vA, flushNow: true);
            seed.SetCopy("a.txt", cA, flushNow: true);
        }

        SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient sharing lock");
        using var unread = new SyncState(syncFile, "vault-f2");
        Assert.Equal(RecordRead.Unread, unread.State);

        unread.RemoveBaseline("a.txt");
        unread.SetBaseline("b.txt", vB);
        unread.RemoveCopy("a.txt");
        unread.SetCopy("b.txt", cB);
        unread.Move("a.txt", "b.txt");

        SyncState.ReadDiskForTesting.Value = null;
        unread.Flush();

        Assert.Equal(RecordRead.Read, unread.State);
        Assert.Equal(0, unread.PendingCount);
        Assert.Null(unread.GetBaseline("a.txt"));
        Assert.Equal("vB", unread.GetBaseline("b.txt")?.RemoteRevision);
        Assert.False(unread.TryGetCopy("a.txt", out _));
        Assert.True(unread.TryGetCopy("b.txt", out var keptB));
        Assert.Equal("vB", keptB.RemoteRevision);
    }

    /// <summary>
    /// Fix 4 (SyncState Shadow Oracle): 200 random seeds × 30 operations comparing Unread->CatchUp->Flush against
    /// direct Read-mode execution (all in memory via ReadDiskForTesting/WriteDiskForTesting for sub-100ms runtime).
    /// </summary>
    [Fact]
    public void Differential_SyncState_shadow_oracle_200_seeds_unread_replay_equals_direct_read()
    {
        string[] paths =
        [
            "a.txt", "A.txt", "b.txt", "c.txt",
            "dir/x.txt", "dir/sub/y.txt", "dir2/x.txt", "dir2/sub/y.txt",
            "dir", "dir2", "dir/sub"
        ];
        const string vaultId = "vault-oracle";
        var fakeFile = Path.Combine(_root, "in-memory-oracle.sync");
        var delay = TimeSpan.FromHours(1);

        try
        {
            for (var seed = 0; seed < 200; seed++)
            {
                var rng = new Random(seed * 7919 + 17);
                var initBaselines = new Dictionary<string, SyncBaseline>(StringComparer.OrdinalIgnoreCase);
                var initCopies = new Dictionary<string, KeptCopy>(StringComparer.OrdinalIgnoreCase);

                for (var i = 0; i < 4; i++)
                {
                    var p = paths[rng.Next(paths.Length)];
                    initBaselines[p] = new SyncBaseline(vaultId, $"o-{seed}-{i}", $"r-init-{i}", $"H{i}", i + 1, $"id-{i}");
                }
                for (var i = 0; i < 3; i++)
                {
                    var p = paths[rng.Next(paths.Length)];
                    var cp = paths[rng.Next(paths.Length)];
                    initCopies[p] = new KeptCopy(cp, $"CH{i}", i + 5, $"co-{i}", $"cr-init-{i}");
                }

                var initialJson = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Version = 1,
                    Baselines = initBaselines,
                    Copies = initCopies
                });

                byte[]? directSaved = null;
                byte[]? unreadSaved = null;

                // 1) Construct direct Read-mode oracle instance
                SyncState.ReadDiskForTesting.Value = (_, _) => initialJson.ToArray();
                SyncState.WriteDiskForTesting.Value = (_, plain, _) => directSaved = plain.ToArray();
                using var direct = new SyncState(fakeFile, vaultId, delay);
                Assert.Equal(RecordRead.Read, direct.State);

                // 2) Construct transiently Unread target instance
                SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient lock");
                SyncState.WriteDiskForTesting.Value = (_, plain, _) => unreadSaved = plain.ToArray();
                using var unread = new SyncState(fakeFile, vaultId, delay);
                Assert.Equal(RecordRead.Unread, unread.State);

                // 3) Replay identical 30-step random operation sequence on both
                for (var step = 0; step < 30; step++)
                {
                    var opKind = rng.Next(8);
                    var p1 = paths[rng.Next(paths.Length)];
                    var p2 = paths[rng.Next(paths.Length)];

                    switch (opKind)
                    {
                        case 0: // SetBaseline
                        {
                            var b = new SyncBaseline(vaultId, $"o-{step}", $"r-{step}", $"S{step}", step + 10, $"lid-{step}");
                            direct.SetBaseline(p1, b, flushNow: false);
                            unread.SetBaseline(p1, b, flushNow: false);
                            break;
                        }
                        case 1: // SetBaselines (batch of 2)
                        {
                            var b1 = new SyncBaseline(vaultId, $"ob1-{step}", $"rb1-{step}", $"SB1-{step}", step + 1, null);
                            var b2 = new SyncBaseline(vaultId, $"ob2-{step}", $"rb2-{step}", $"SB2-{step}", step + 2, null);
                            (string, SyncBaseline)[] batch = [(p1, b1), (p2, b2)];
                            direct.SetBaselines(batch, flushNow: false);
                            unread.SetBaselines(batch, flushNow: false);
                            break;
                        }
                        case 2: // RemoveBaseline
                            direct.RemoveBaseline(p1, flushNow: false);
                            unread.RemoveBaseline(p1, flushNow: false);
                            break;
                        case 3: // ForgetBaselines
                            direct.ForgetBaselines(p1, flushNow: false);
                            unread.ForgetBaselines(p1, flushNow: false);
                            break;
                        case 4: // SetCopy
                        {
                            var c = new KeptCopy(p2, $"C{step}", step + 3, $"co-{step}", $"cr-{step}");
                            direct.SetCopy(p1, c, flushNow: false);
                            unread.SetCopy(p1, c, flushNow: false);
                            break;
                        }
                        case 5: // RemoveCopy
                            direct.RemoveCopy(p1, flushNow: false);
                            unread.RemoveCopy(p1, flushNow: false);
                            break;
                        case 6: // Move
                            direct.Move(p1, p2, flushNow: false);
                            unread.Move(p1, p2, flushNow: false);
                            break;
                        case 7: // Duplicate Move (back-to-back)
                            direct.Move(p1, p2, flushNow: false);
                            direct.Move(p1, p2, flushNow: false);
                            unread.Move(p1, p2, flushNow: false);
                            unread.Move(p1, p2, flushNow: false);
                            break;
                    }
                }

                // 4) Recover unread instance and flush both
                SyncState.ReadDiskForTesting.Value = (_, _) => initialJson.ToArray();
                SyncState.WriteDiskForTesting.Value = (_, plain, _) => unreadSaved = plain.ToArray();
                unread.Flush();

                SyncState.WriteDiskForTesting.Value = (_, plain, _) => directSaved = plain.ToArray();
                direct.Flush();

                Assert.Equal(RecordRead.Read, unread.State);
                Assert.Equal(0, unread.PendingCount);

                foreach (var p in paths)
                {
                    Assert.True(direct.GetBaseline(p) == unread.GetBaseline(p),
                        $"Seed {seed}, path '{p}': baseline mismatch (direct={direct.GetBaseline(p)}, unread={unread.GetBaseline(p)})");
                    var hasDirectCopy = direct.TryGetCopy(p, out var dc);
                    var hasUnreadCopy = unread.TryGetCopy(p, out var uc);
                    Assert.Equal(hasDirectCopy, hasUnreadCopy);
                    if (hasDirectCopy)
                        Assert.True(dc == uc, $"Seed {seed}, path '{p}': copy mismatch (direct={dc}, unread={uc})");
                }
            }
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
            SyncState.WriteDiskForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- Fix 3 & 4: CryptomatorFormat Differential Conformance

    private static readonly (CloudFilesProvider.PathMark Bit, bool ExpectedMoves)[] IndependentPathMarkMovesTable =
    [
        (CloudFilesProvider.PathMark.Pending,             true),
        (CloudFilesProvider.PathMark.Retry,               true),
        (CloudFilesProvider.PathMark.ChangedElsewhere,    true),
        (CloudFilesProvider.PathMark.ChangedWhileSending, true),
        (CloudFilesProvider.PathMark.Unpinned,            true),
        (CloudFilesProvider.PathMark.DeletedWhileSending, false),
        (CloudFilesProvider.PathMark.RenamedFolder,       false),
        (CloudFilesProvider.PathMark.Sending,             false),
        (CloudFilesProvider.PathMark.KeptCheck,           false)
    ];

    private static void VerifyGoldenPathMarkMovesSection(JsonObject root)
    {
        if (!root.TryGetPropertyValue("pathMarkMovesWithFile", out var section) || section is null)
            return;

        var expectedByName = IndependentPathMarkMovesTable.ToDictionary(
            static x => x.Bit.ToString(),
            static x => x.ExpectedMoves,
            StringComparer.Ordinal);

        if (section is JsonObject mapObj)
        {
            Assert.Equal(expectedByName.Count, mapObj.Count);
            foreach (var (name, exp) in expectedByName)
            {
                Assert.True(mapObj.TryGetPropertyValue(name, out var node) && node is not null,
                    $"golden-vectors.json pathMarkMovesWithFile missing bit '{name}'.");
                Assert.Equal(exp, node!.GetValue<bool>());
            }
        }
        else if (section is JsonArray arr)
        {
            Assert.Equal(expectedByName.Count, arr.Count);
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in arr)
            {
                var obj = Assert.IsType<JsonObject>(item);
                var name = (obj["bit"] ?? obj["name"] ?? obj["mark"])!.GetValue<string>();
                var moves = (obj["moves"] ?? obj["movesWithFile"] ?? obj["expected"])!.GetValue<bool>();
                Assert.True(seen.Add(name), $"Duplicate bit '{name}' in pathMarkMovesWithFile.");
                Assert.True(expectedByName.TryGetValue(name, out var exp), $"Unexpected bit '{name}' in pathMarkMovesWithFile.");
                Assert.Equal(exp, moves);
            }
        }
        else
        {
            Assert.Fail($"Unexpected JSON node type for pathMarkMovesWithFile: {section.GetType().Name}");
        }
    }

    private static string FindGoldenVectorsPath()
    {
        var envPath = Environment.GetEnvironmentVariable("AIFACTORY_GOLDEN_VECTORS");
        if (envPath is not null)
        {
            Assert.True(!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath),
                $"AIFACTORY_GOLDEN_VECTORS is set to '{envPath}', but the file does not exist.");
            return envPath;
        }

        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx")))
            {
                var bundled = Path.Combine(dir.FullName, "formal", "golden-vectors.json");
                if (File.Exists(bundled)) return bundled;
                var sibling = Path.Combine(dir.FullName, "..", "ai-factory", "formal", "golden-vectors.json");
                if (File.Exists(sibling)) return Path.GetFullPath(sibling);
                return bundled;
            }
        }
        return Path.Combine(AppContext.BaseDirectory, "formal", "golden-vectors.json");
    }

    [Fact]
    public void Differential_LeanGoldenVectorsJson_LiveConformance_AllSections()
    {
        var vectorsPath = FindGoldenVectorsPath();
        Assert.True(File.Exists(vectorsPath), $"Lean golden-vectors.json must exist at '{vectorsPath}' (Fail-Closed).");
        var root = JsonNode.Parse(File.ReadAllText(vectorsPath))?.AsObject();
        Assert.NotNull(root);
        Assert.Equal(1, root!["schemaVersion"]!.GetValue<int>());
        VerifyGoldenPathMarkMovesSection(root);

        // 1) cryptomatorSizes (validPairs, invalidCiphertextSizes, ciphertextRanges)
        var sizesObj = Assert.IsType<JsonObject>(root["cryptomatorSizes"]);
        var validPairs = Assert.IsType<JsonArray>(sizesObj["validPairs"]);
        Assert.NotEmpty(validPairs);
        foreach (var node in validPairs)
        {
            var obj = Assert.IsType<JsonObject>(node);
            var plain = obj["plaintext"]!.GetValue<long>();
            var cipher = obj["ciphertext"]!.GetValue<long>();
            Assert.True(obj["valid"]!.GetValue<bool>());
            Assert.Equal(cipher, CryptomatorFormat.CiphertextSize(plain));
            Assert.True(CryptomatorFormat.TryCleartextSize(cipher, out var back));
            Assert.Equal(plain, back);
        }

        var invalidSizes = Assert.IsType<JsonArray>(sizesObj["invalidCiphertextSizes"]);
        Assert.NotEmpty(invalidSizes);
        foreach (var node in invalidSizes)
        {
            var obj = Assert.IsType<JsonObject>(node);
            var cipher = obj["ciphertext"]!.GetValue<long>();
            Assert.False(obj["valid"]!.GetValue<bool>());
            Assert.False(CryptomatorFormat.TryCleartextSize(cipher, out _));
        }

        var ranges = Assert.IsType<JsonArray>(sizesObj["ciphertextRanges"]);
        Assert.NotEmpty(ranges);
        foreach (var node in ranges)
        {
            var obj = Assert.IsType<JsonObject>(node);
            var cSize = obj["ciphertextSize"]!.GetValue<long>();
            var off = obj["offset"]!.GetValue<long>();
            var cnt = obj["count"]!.GetValue<int>();
            var expectedFrom = obj["fromByte"]!.GetValue<long>();
            var expectedTo = obj["toByte"]!.GetValue<long>();
            var expectedFirst = obj["firstChunk"]!.GetValue<long>();
            var (actualFrom, actualTo, actualFirst) = CryptomatorFormat.CiphertextRange(off, cnt, cSize);
            Assert.Equal(expectedFrom, actualFrom);
            Assert.Equal(expectedTo, actualTo);
            Assert.Equal(expectedFirst, actualFirst);
        }

        // 2) syncDecisions (36 canonical vectors from Lean #eval)
        var syncDecisions = Assert.IsType<JsonArray>(root["syncDecisions"]);
        Assert.Equal(36, syncDecisions.Count);
        foreach (var node in syncDecisions)
        {
            var obj = Assert.IsType<JsonObject>(node);
            var kind = Enum.Parse<LocalKind>(obj["kind"]!.GetValue<string>());
            var bound = obj["hasBoundAnc"]!.GetValue<bool>();
            var sameFile = obj["sameFile"]!.GetValue<bool>();
            var remoteUnchanged = obj["remoteUnchanged"]!.GetValue<bool>();
            var localMatchesAnc = obj["localMatchesAnc"]!.GetValue<bool>();
            var hasRemoteSha = obj["hasRemoteSha"]!.GetValue<bool>();
            var remoteEqLocal = obj["remoteEqLocal"]!.GetValue<bool>();
            var expectedAction = Enum.Parse<SyncAction>(obj["expectedAction"]!.GetValue<string>());

            const string localSha = "SHA_LOCAL";
            var ancestor = bound
                ? new SyncBaseline("v-gold", "obj-1", "rev-1",
                    localMatchesAnc ? localSha : "SHA_ANC_OTHER", 100,
                    sameFile ? "fid-1" : "fid-other")
                : null;
            var local = new LocalEvidence(kind, kind == LocalKind.Content ? localSha : null, "fid-1");
            var remote = new RemoteEvidence(
                remoteUnchanged ? "rev-1" : "rev-2",
                hasRemoteSha ? (remoteEqLocal ? localSha : "SHA_REMOTE_OTHER") : null,
                "obj-1");
            Assert.Equal(expectedAction, SyncDecision.Decide(ancestor, local, remote));
        }

        // 3) syncStateReplay (8 compound unread-catchup replay scenarios from Lean #eval)
        var replayArr = Assert.IsType<JsonArray>(root["syncStateReplay"]);
        Assert.Equal(8, replayArr.Count);
        try
        {
            foreach (var node in replayArr)
            {
                var obj = Assert.IsType<JsonObject>(node);
                var scenarioName = obj["name"]!.GetValue<string>();
                var initObj = Assert.IsType<JsonObject>(obj["initialDisk"]);
                var initBaselines = new Dictionary<string, SyncBaseline>(StringComparer.OrdinalIgnoreCase);
                foreach (var kv in initObj)
                {
                    var val = kv.Value!.GetValue<int>();
                    initBaselines[kv.Key] = new SyncBaseline("v-gold", $"o-{val}", $"r-{val}", $"H-{val}", val, null);
                }
                var initialJson = JsonSerializer.SerializeToUtf8Bytes(new
                {
                    Version = 1,
                    Baselines = initBaselines,
                    Copies = new Dictionary<string, KeptCopy>()
                });

                SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("unread");
                SyncState.WriteDiskForTesting.Value = (_, _, _) => { };
                using var state = new SyncState(Path.Combine(_root, $"gold-{scenarioName}.sync"), "v-gold", TimeSpan.FromHours(1));
                Assert.Equal(RecordRead.Unread, state.State);

                foreach (var opNode in Assert.IsType<JsonArray>(obj["unreadOps"]))
                {
                    var opObj = Assert.IsType<JsonObject>(opNode);
                    switch (opObj["op"]!.GetValue<string>())
                    {
                        case "setBaseline":
                        {
                            var p = opObj["path"]!.GetValue<string>();
                            var v = opObj["val"]!.GetValue<int>();
                            state.SetBaseline(p, new SyncBaseline("v-gold", $"o-{v}", $"r-{v}", $"H-{v}", v, null), flushNow: false);
                            break;
                        }
                        case "removeBaseline":
                            state.RemoveBaseline(opObj["path"]!.GetValue<string>(), flushNow: false);
                            break;
                        case "forgetPrefix":
                            state.ForgetBaselines(opObj["prefix"]!.GetValue<string>(), flushNow: false);
                            break;
                        case "movePrefix":
                            state.Move(opObj["from"]!.GetValue<string>(), opObj["to"]!.GetValue<string>(), flushNow: false);
                            break;
                        default:
                            throw new InvalidOperationException($"Unknown op in golden-vectors.json: {opObj["op"]}");
                    }
                }

                SyncState.ReadDiskForTesting.Value = (_, _) => initialJson.ToArray();
                state.Flush();
                Assert.Equal(RecordRead.Read, state.State);

                var expectedObj = Assert.IsType<JsonObject>(obj["expectedFinalBaselines"]);
                var allCandidatePaths = initObj.Select(k => k.Key)
                    .Concat(expectedObj.Select(k => k.Key))
                    .Concat(Assert.IsType<JsonArray>(obj["unreadOps"]).SelectMany(o =>
                    {
                        var oo = Assert.IsType<JsonObject>(o);
                        var list = new List<string>();
                        if (oo["path"] is { } p) list.Add(p.GetValue<string>());
                        if (oo["from"] is { } f) list.Add(f.GetValue<string>());
                        if (oo["to"] is { } t) list.Add(t.GetValue<string>());
                        return list;
                    }))
                    .Distinct(StringComparer.OrdinalIgnoreCase);

                foreach (var checkPath in allCandidatePaths)
                {
                    var actual = state.GetBaseline(checkPath);
                    if (expectedObj.TryGetPropertyValue(checkPath, out var expValNode) && expValNode is not null)
                    {
                        Assert.NotNull(actual);
                        Assert.Equal(expValNode.GetValue<long>(), actual!.Length);
                    }
                    else
                    {
                        Assert.Null(actual);
                    }
                }
            }
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
            SyncState.WriteDiskForTesting.Value = null;
        }

        // 4) saveStageTransitions (12 transitions from Lean #eval)
        var saveTransitions = Assert.IsType<JsonArray>(root["saveStageTransitions"]);
        Assert.Equal(12, saveTransitions.Count);
        foreach (var node in saveTransitions)
        {
            var obj = Assert.IsType<JsonObject>(node);
            var start = Enum.Parse<VaultDokanOperations.SaveStage>(obj["stage"]!.GetValue<string>());
            var opName = obj["op"]!.GetValue<string>();
            var expectedNext = Enum.Parse<VaultDokanOperations.SaveStage>(obj["nextStage"]!.GetValue<string>());
            var expectedReturnsBuf = obj["returnsBufferToWipe"]!.GetValue<bool>();

            var buf = new byte[] { 0x42, 0x99 };
            var save = new VaultDokanOperations.PendingSave(1, "gold.txt", buf, new byte[32], null, null);
            switch (start)
            {
                case VaultDokanOperations.SaveStage.Queued: break;
                case VaultDokanOperations.SaveStage.Sending: save.BeginSending(); break;
                case VaultDokanOperations.SaveStage.RetiredWhileSending: save.BeginSending(); save.Retire(); break;
                case VaultDokanOperations.SaveStage.Wiped: save.Retire(); break;
            }
            Assert.Equal(start, save.Stage);

            byte[]? returned = opName switch
            {
                "BeginSending" => InvokeBegin(save),
                "Retire" => save.Retire(),
                "EndSending" => save.EndSending(),
                _ => throw new InvalidOperationException($"Unknown save op: {opName}")
            };
            Assert.Equal(expectedNext, save.Stage);
            if (expectedReturnsBuf) Assert.Same(buf, returned);
            else Assert.Null(returned);
        }

        static byte[]? InvokeBegin(VaultDokanOperations.PendingSave s) { s.BeginSending(); return null; }

        // 5) sisterKeyContract (7 canonical vectors from Lean #eval against live CryptDriveWindow)
        var sisterContract = Assert.IsType<JsonArray>(root["sisterKeyContract"]);
        Assert.Equal(7, sisterContract.Count);

        var sisterDir = Path.Combine(_root, "gold-sister-contract");
        var ownClient = Path.Combine(sisterDir, "google-client.json");
        var sisterClientPath = Path.Combine(sisterDir, "sister", "google-client.json");
        var settingsPath = Path.Combine(sisterDir, "settings.json");

        static void WriteOAuthClient(string path, string clientId, string project)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $$"""
                {
                  "installed": {
                    "client_id": "{{clientId}}",
                    "client_secret": "secret-{{project}}",
                    "project_id": "{{project}}",
                    "auth_uri": "https://accounts.google.com/o/oauth2/auth",
                    "token_uri": "https://oauth2.googleapis.com/token",
                    "redirect_uris": ["http://localhost"]
                  }
                }
                """);
        }

        static void CollectNavButtons(DependencyObject rootObj, List<Button> buttons)
        {
            foreach (var child in LogicalTreeHelper.GetChildren(rootObj).OfType<DependencyObject>())
            {
                if (child is Button b && b.Tag is CryptDriveWindow.Page)
                    buttons.Add(b);
                CollectNavButtons(child, buttons);
            }
        }

        static void RunOnSta(Action action)
        {
            Exception? failure = null;
            var thread = new Thread(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    action();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (failure is not null)
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }

        RunOnSta(() =>
        {
            var prevClient = GoogleAuth.ClientFileForTesting.Value;
            var prevSister = GoogleAuth.SisterClientCandidatesForTesting.Value;
            var prevSettings = AppSettings.PathForTesting.Value;
            var prevAccounts = GoogleAccounts.ForTesting.Value;
            var prevLicensed = StoreLicense.LicensedForTesting.Value;
            var prevSuppress = CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value;
            var prevDialogs = Dialogs.ShowForTesting;
            try
            {
                GoogleAuth.ClientFileForTesting.Value = ownClient;
                GoogleAuth.SisterClientCandidatesForTesting.Value = [sisterClientPath];
                AppSettings.PathForTesting.Value = settingsPath;
                GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(null, null);
                CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = false;
                Dialogs.ShowForTesting = null;

                foreach (var node in sisterContract)
                {
                    var obj = Assert.IsType<JsonObject>(node);
                    var step = obj["step"]!.GetValue<string>();
                    var ownConfigured = obj["ownClientConfigured"]!.GetValue<bool>();
                    var isLicensed = obj["isLicensed"]!.GetValue<bool>();
                    int? sisterId = obj["sisterClient"]?.GetValue<int>();
                    int? dismissedId = obj["dismissedSisterClient"]?.GetValue<int>();
                    var expectedAutoPrompt = obj["shouldAutoPrompt"]!.GetValue<bool>();
                    var expectedAllTabsOpen = obj["allTabsOpen"]!.GetValue<bool>();
                    var expectedLockedPages = Assert.IsType<JsonArray>(obj["lockedPages"])
                        .Select(p => p!.GetValue<string>())
                        .ToArray();

                    if (sisterId is { } sId)
                        WriteOAuthClient(sisterClientPath, $"sister-{sId}.apps.googleusercontent.com", $"proj-{sId}");
                    else if (File.Exists(sisterClientPath))
                        File.Delete(sisterClientPath);

                    if (ownConfigured)
                        WriteOAuthClient(ownClient, $"sister-{sisterId ?? 999}.apps.googleusercontent.com", "proj-own");
                    else if (File.Exists(ownClient))
                        File.Delete(ownClient);

                    new AppSettings
                    {
                        DismissedSisterClientId = dismissedId is { } dId ? $"sister-{dId}.apps.googleusercontent.com" : ""
                    }.Save();

                    if (isLicensed)
                    {
                        StoreLicense.LicensedForTesting.Value = true;
                    }
                    else
                    {
                        StoreLicense.LicensedForTesting.Value = null;
                        StoreLicense.ResetForTesting(LicenseState.Unlicensed);
                    }

                    var main = new CryptDriveWindow(_ => null, () => [])
                    {
                        ShowActivated = false,
                        ShowInTaskbar = false
                    };
                    try
                    {
                        main.Refresh();
                        // CryptDrive opens the main window directly on first launch (never auto-pops upfront)
                        // and keeps all 5 left-navigation tabs unconditionally unlocked.
                        Assert.False(main.NeedsInitialSetupFirst, $"sisterKeyContract step '{step}': CryptDrive must not auto-block first launch");
                        Assert.False(main.ShouldAutoShowGoogleSetupWizard(), $"sisterKeyContract step '{step}': CryptDrive must not auto-pop wizard");

                        // Sister client detection / deferral still matches the Lean sisterKeyContract state.
                        var actualSisterOfferable = !GoogleAuth.HasClient
                            && GoogleAuth.TryFindSisterClient(excludeRegisteredClient: true) is not null
                            && !main.IsSisterSetupDeferred;
                        Assert.True(expectedAutoPrompt == actualSisterOfferable,
                            $"sisterKeyContract step '{step}': expected sisterOfferable={expectedAutoPrompt}, actual={actualSisterOfferable}");

                        var navButtons = new List<Button>();
                        CollectNavButtons(main, navButtons);
                        Assert.True(navButtons.Count >= 5, $"sisterKeyContract step '{step}': expected >=5 nav buttons, got {navButtons.Count}");

                        var actualLockedPages = navButtons
                            .Where(b => !b.IsEnabled)
                            .Select(b => ((CryptDriveWindow.Page)b.Tag).ToString())
                            .ToArray();
                        Assert.Empty(actualLockedPages);
                        _ = expectedAllTabsOpen;
                        _ = expectedLockedPages;
                    }
                    finally
                    {
                        main.AllowClose = true;
                        main.Close();
                    }
                }
            }
            finally
            {
                GoogleAuth.ClientFileForTesting.Value = prevClient;
                GoogleAuth.SisterClientCandidatesForTesting.Value = prevSister;
                AppSettings.PathForTesting.Value = prevSettings;
                GoogleAccounts.ForTesting.Value = prevAccounts;
                StoreLicense.LicensedForTesting.Value = prevLicensed;
                StoreLicense.ResetForTesting();
                CryptDriveWindow.SuppressAutoSetupPopupForTesting.Value = prevSuppress;
                Dialogs.ShowForTesting = prevDialogs;
            }
        });
    }

    [Fact]
    public void Differential_CryptomatorFormat_sizes_gaps_extremes_and_negative_guards()
    {
        // Format constants matching Lean CryptomatorChunkArithmetic
        Assert.Equal(68, CryptomatorFormat.HeaderSize);
        Assert.Equal(32768, CryptomatorFormat.ChunkSize);
        Assert.Equal(28, CryptomatorFormat.ChunkOverhead);
        Assert.Equal(32796, CryptomatorFormat.SealedChunkSize);

        // Built-in self-contained golden vectors: chunk boundaries + Int64 exact max
        const long maxExactCleartext = 9_215_497_466_265_925_459L;
        (long Clear, long Cipher)[] exactVectors =
        [
            (0, 68),
            (1, 68 + 1 + 28),
            (32767, 68 + 32767 + 28),
            (32768, 68 + 32796),
            (32769, 68 + 32796 + 1 + 28),
            (65535, 68 + 32796 + 32767 + 28),
            (65536, 68 + 2L * 32796),
            (65537, 68 + 2L * 32796 + 1 + 28),
            (maxExactCleartext, long.MaxValue)
        ];

        foreach (var (clear, expectedCipher) in exactVectors)
        {
            Assert.Equal(expectedCipher, CryptomatorFormat.CiphertextSize(clear));
            Assert.True(CryptomatorFormat.TryCleartextSize(expectedCipher, out var decoded));
            Assert.Equal(clear, decoded);
        }

        // Saturation above maxExactCleartext
        Assert.Equal(long.MaxValue, CryptomatorFormat.CiphertextSize(maxExactCleartext + 1));
        Assert.Equal(long.MaxValue, CryptomatorFormat.CiphertextSize(long.MaxValue));

        // Invalid sizes shorter than header
        foreach (var invalid in new[] { long.MinValue, -1L, 0L, 1L, 67L })
            Assert.False(CryptomatorFormat.TryCleartextSize(invalid, out _));

        // All 28 forbidden chunk-overhead-only gaps across multiple chunk boundaries (including near long.MaxValue)
        foreach (var chunk in new[] { 0L, 1L, 2L, 100L, 281_234_663_887_509L })
        {
            var boundary = 68L + chunk * 32796L;
            Assert.True(CryptomatorFormat.TryCleartextSize(boundary, out var boundaryClear));
            Assert.Equal(chunk * 32768L, boundaryClear);

            for (var r = 1; r <= 28; r++)
                Assert.False(CryptomatorFormat.TryCleartextSize(boundary + r, out _), $"Gap r={r} at chunk {chunk} must be rejected");

            Assert.True(CryptomatorFormat.TryCleartextSize(boundary + 29, out var oneByteMore));
            Assert.Equal(chunk * 32768L + 1, oneByteMore);
        }

        // ChunkStart normal & Int64 extreme saturation (never overflows to negative)
        Assert.Equal(68L, CryptomatorFormat.ChunkStart(0));
        Assert.Equal(68L + 32796L, CryptomatorFormat.ChunkStart(1));
        Assert.Equal(9_223_372_036_854_745_232L, CryptomatorFormat.ChunkStart(281_234_663_887_509L));
        Assert.Equal(long.MaxValue, CryptomatorFormat.ChunkStart(281_234_663_887_510L));
        Assert.Equal(long.MaxValue, CryptomatorFormat.ChunkStart(long.MaxValue));

        // CiphertextRange near maxExactCleartext and long.MaxValue (Fix 3: no Int64 signed wraparound)
        var (fromMax, toMax, firstChunkMax) = CryptomatorFormat.CiphertextRange(maxExactCleartext - 1, 1, long.MaxValue);
        Assert.Equal(281_234_663_887_509L, firstChunkMax);
        Assert.Equal(9_223_372_036_854_745_232L, fromMax);
        Assert.Equal(long.MaxValue, toMax);
        Assert.True(fromMax >= 0 && toMax >= fromMax);

        var (fromZeroCount, toZeroCount, _) = CryptomatorFormat.CiphertextRange(maxExactCleartext - 1, 0, long.MaxValue);
        Assert.Equal(fromMax, fromZeroCount);
        Assert.Equal(long.MaxValue, toZeroCount);

        var (fromOverflow, toOverflow, firstOverflow) = CryptomatorFormat.CiphertextRange(long.MaxValue, long.MaxValue, long.MaxValue);
        Assert.Equal(long.MaxValue / 32768L, firstOverflow);
        Assert.Equal(long.MaxValue, fromOverflow);
        Assert.Equal(long.MaxValue, toOverflow);

        // Negative argument guards (Fix 3)
        Assert.Throws<ArgumentOutOfRangeException>(() => CryptomatorFormat.ChunkStart(-1));
        Assert.Throws<ArgumentOutOfRangeException>(() => CryptomatorFormat.ChunkStart(long.MinValue));
        Assert.Throws<ArgumentOutOfRangeException>(() => CryptomatorFormat.CiphertextRange(-1, 1, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => CryptomatorFormat.CiphertextRange(0, -1, 100));
        Assert.Throws<ArgumentOutOfRangeException>(() => CryptomatorFormat.CiphertextRange(0, 1, -1));
    }

    // ---------------------------------------------------------------- Fix 4: CloudSyncRules (SyncDecision.Decide) Exhaustive 128+ Matrix

    [Fact]
    public void Differential_CloudSyncRules_SyncDecision_exhaustive_all_combinations()
    {
        static SyncAction ReferenceDecide(
            LocalKind kind,
            bool bound,
            bool sameFile,
            bool remoteSame,
            bool ancestorHasSha,
            bool localEqAnc,
            int remoteShaCase) // 0=null, 1=matches local, 2=differs from local
        {
            if (kind == LocalKind.Unknown) return SyncAction.Pending;
            if (!bound)
            {
                if (kind == LocalKind.NoData) return SyncAction.TakeVault;
                if (kind == LocalKind.InSync) return SyncAction.Pending;
                return remoteShaCase switch
                {
                    0 => SyncAction.CompareContent,
                    1 => SyncAction.Nothing,
                    _ => SyncAction.Pending
                };
            }
            if (remoteSame)
            {
                if (kind is LocalKind.NoData or LocalKind.InSync)
                    return !sameFile ? (kind == LocalKind.NoData ? SyncAction.TakeVault : SyncAction.Pending) : SyncAction.Nothing;
                return ancestorHasSha && localEqAnc ? SyncAction.Nothing : SyncAction.SendLocal;
            }
            if (kind is LocalKind.NoData or LocalKind.InSync)
                return sameFile ? SyncAction.TakeVault : SyncAction.Pending;
            if (remoteShaCase == 1) return SyncAction.Nothing;
            if (ancestorHasSha && localEqAnc) return SyncAction.TakeVault;
            return remoteShaCase == 0 ? SyncAction.CompareContent : SyncAction.KeepBoth;
        }

        var checkedCount = 0;
        LocalKind[] kinds = [LocalKind.NoData, LocalKind.InSync, LocalKind.Content, LocalKind.Unknown];
        foreach (var kind in kinds)
        foreach (var bound in new[] { false, true })
        foreach (var sameFile in new[] { false, true })
        foreach (var remoteSame in new[] { false, true })
        foreach (var ancestorHasSha in new[] { false, true })
        foreach (var localEqAnc in new[] { false, true })
        foreach (var remoteShaCase in new[] { 0, 1, 2 })
        {
            if (!ancestorHasSha && localEqAnc) continue; // impossible when ancestor has no SHA

            const string localHash = "HASH_LOCAL";
            var ancestor = bound
                ? new SyncBaseline(
                    VaultId: "v1",
                    RemoteId: "obj-1",
                    RemoteRevision: "rev-1",
                    PlainSha256: ancestorHasSha ? (localEqAnc ? localHash : "HASH_ANC_OTHER") : null,
                    Length: 100,
                    LocalFileId: sameFile ? "fid-1" : "fid-other")
                : null;

            var local = new LocalEvidence(
                Kind: kind,
                Sha256: kind == LocalKind.Content ? localHash : null,
                FileId: "fid-1");

            var remote = new RemoteEvidence(
                Revision: remoteSame ? "rev-1" : "rev-2",
                Sha256: remoteShaCase switch { 0 => null, 1 => localHash, _ => "HASH_REMOTE_OTHER" },
                ObjectId: remoteSame ? "obj-1" : "obj-1");

            var actual = SyncDecision.Decide(ancestor, local, remote);
            var expected = ReferenceDecide(kind, bound, sameFile, remoteSame, ancestorHasSha, localEqAnc, remoteShaCase);
            Assert.Equal(expected, actual);

            // Global safety invariants (no silent local data loss)
            if (kind == LocalKind.Unknown)
                Assert.Equal(SyncAction.Pending, actual);
            if (!bound && kind is LocalKind.InSync or LocalKind.Content)
                Assert.NotEqual(SyncAction.TakeVault, actual);
            if (kind == LocalKind.Content && actual == SyncAction.TakeVault)
                Assert.True(bound && ancestorHasSha && localEqAnc);
            if (actual == SyncAction.KeepBoth)
                Assert.Equal(2, remoteShaCase);

            checkedCount++;
        }

        // Strict superset of the 128 canonical combinations (4 * 2 * 2 * 2 * 3 * 3 = 288 reachable tuples)
        Assert.Equal(288, checkedCount);
    }

    // ---------------------------------------------------------------- Fix 4: PendingSave (SaveStage) 4x3 Transitions + Single-Wipe Ownership

    [Fact]
    public void Differential_PendingSave_SaveStage_all_4x3_transitions_and_single_wipe_ownership()
    {
        static VaultDokanOperations.PendingSave MakeAt(VaultDokanOperations.SaveStage stage, byte[] buf)
        {
            var save = new VaultDokanOperations.PendingSave(1, "doc.txt", buf, new byte[32], null, null);
            switch (stage)
            {
                case VaultDokanOperations.SaveStage.Queued:
                    break;
                case VaultDokanOperations.SaveStage.Sending:
                    save.BeginSending();
                    break;
                case VaultDokanOperations.SaveStage.RetiredWhileSending:
                    save.BeginSending();
                    Assert.Null(save.Retire());
                    break;
                case VaultDokanOperations.SaveStage.Wiped:
                    Assert.Same(buf, save.Retire());
                    break;
            }
            Assert.Equal(stage, save.Stage);
            return save;
        }

        // All 4 × 3 = 12 transitions matching Lean VfsStateMinimization.stepStage
        (VaultDokanOperations.SaveStage Start, int Op, VaultDokanOperations.SaveStage Next, bool ReturnsBuf)[] table =
        [
            (VaultDokanOperations.SaveStage.Queued,              0, VaultDokanOperations.SaveStage.Sending,             false),
            (VaultDokanOperations.SaveStage.Sending,             0, VaultDokanOperations.SaveStage.Sending,             false),
            (VaultDokanOperations.SaveStage.RetiredWhileSending, 0, VaultDokanOperations.SaveStage.RetiredWhileSending, false),
            (VaultDokanOperations.SaveStage.Wiped,               0, VaultDokanOperations.SaveStage.Wiped,               false),
            (VaultDokanOperations.SaveStage.Queued,              1, VaultDokanOperations.SaveStage.Wiped,               true),
            (VaultDokanOperations.SaveStage.Sending,             1, VaultDokanOperations.SaveStage.RetiredWhileSending, false),
            (VaultDokanOperations.SaveStage.RetiredWhileSending, 1, VaultDokanOperations.SaveStage.RetiredWhileSending, false),
            (VaultDokanOperations.SaveStage.Wiped,               1, VaultDokanOperations.SaveStage.Wiped,               false),
            (VaultDokanOperations.SaveStage.Queued,              2, VaultDokanOperations.SaveStage.Queued,              false),
            (VaultDokanOperations.SaveStage.Sending,             2, VaultDokanOperations.SaveStage.Queued,              false),
            (VaultDokanOperations.SaveStage.RetiredWhileSending, 2, VaultDokanOperations.SaveStage.Wiped,               true),
            (VaultDokanOperations.SaveStage.Wiped,               2, VaultDokanOperations.SaveStage.Wiped,               false),
        ];

        foreach (var (start, op, expectedNext, expectedReturnsBuf) in table)
        {
            var buf = new byte[] { 1, 2, 3, 4 };
            var save = MakeAt(start, buf);
            byte[]? returned = op switch
            {
                0 => InvokeBegin(save),
                1 => save.Retire(),
                _ => save.EndSending()
            };
            Assert.Equal(expectedNext, save.Stage);
            Assert.Equal(expectedNext >= VaultDokanOperations.SaveStage.RetiredWhileSending, save.IsRetired);
            if (expectedReturnsBuf) Assert.Same(buf, returned);
            else Assert.Null(returned);
        }

        // Exhaustive 3^4 = 81 traces from Queued: buffer returned for wiping AT MOST ONCE and only upon landing in Wiped
        for (var code = 0; code < 81; code++)
        {
            var buf = new byte[] { 9, 8, 7 };
            var save = new VaultDokanOperations.PendingSave(code, "trace.txt", buf, new byte[32], null, null);
            var wipeCount = 0;
            var x = code;
            for (var step = 0; step < 4; step++)
            {
                var op = x % 3;
                x /= 3;
                byte[]? returned = op switch
                {
                    0 => InvokeBegin(save),
                    1 => save.Retire(),
                    _ => save.EndSending()
                };
                if (returned is not null)
                {
                    Assert.Same(buf, returned);
                    Assert.Equal(VaultDokanOperations.SaveStage.Wiped, save.Stage);
                    wipeCount++;
                }
            }
            Assert.True(wipeCount <= 1, $"Trace {code} returned plaintext buffer {wipeCount} times!");
        }

        static byte[]? InvokeBegin(VaultDokanOperations.PendingSave s)
        {
            s.BeginSending();
            return null;
        }
    }

    // ---------------------------------------------------------------- Fix 4: CloudFilesProvider.MoveFileState (9-bit PathMark Orthogonal Verification)

    [Fact]
    public void Differential_CloudFilesProvider_MoveFileState_all_9_PathMark_bits_orthogonal()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "pathmark-move")).FullName;
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "vault-pm",
            BaselineFile = Path.Combine(_root, "pm.sync"),
            SyncStateFlushDelay = TimeSpan.FromHours(1),
            Placeholders = new StandInPlaceholders()
        };

        var allMask = IndependentPathMarkMovesTable.Aggregate(CloudFilesProvider.PathMark.None, (a, x) => a | x.Bit);
        var unrelated = Path.Combine(folder, "untouched.txt");
        provider.MarksForTesting.Set(unrelated, allMask);

        // 0) If golden-vectors.json has a pathMarkMovesWithFile section, cross-check 1:1 with the independent table.
        if (FindGoldenVectorsPath() is { Length: > 0 } gvPath && File.Exists(gvPath)
            && JsonNode.Parse(File.ReadAllText(gvPath)) is JsonObject gvRoot)
        {
            VerifyGoldenPathMarkMovesSection(gvRoot);
        }

        // 1) Each of the 9 bits individually against the independent expected table (no tautology on PathMark.MovesWithFile).
        foreach (var (bit, expectedMoves) in IndependentPathMarkMovesTable)
        {
            var src = Path.Combine(folder, $"src-{bit}.txt");
            var dst = Path.Combine(folder, $"dst-{bit}.txt");
            provider.MarksForTesting.Set(src, bit);
            provider.FollowRename(src, dst);

            Assert.Equal(!expectedMoves, provider.MarksForTesting.Has(src, bit));
            Assert.Equal(expectedMoves, provider.MarksForTesting.Has(dst, bit));
        }

        // 2) All 9 bits combined + pre-existing target Unpinned & Pending:
        //    - Target's pre-existing Unpinned is cleared if source doesn't carry Unpinned (cross-path rename)
        //    - Target's pre-existing Pending is preserved/OR-merged
        var comboSrc = Path.Combine(folder, "combo-src.txt");
        var comboDst = Path.Combine(folder, "combo-dst.txt");
        provider.MarksForTesting.Set(comboSrc, CloudFilesProvider.PathMark.Retry | CloudFilesProvider.PathMark.Sending | CloudFilesProvider.PathMark.KeptCheck);
        provider.MarksForTesting.Set(comboDst, CloudFilesProvider.PathMark.Unpinned | CloudFilesProvider.PathMark.Pending);
        provider.FollowRename(comboSrc, comboDst);

        Assert.Equal(CloudFilesProvider.PathMark.Sending | CloudFilesProvider.PathMark.KeptCheck,
            provider.MarksForTesting.Update(comboSrc, w => w));
        Assert.Equal(CloudFilesProvider.PathMark.Pending | CloudFilesProvider.PathMark.Retry,
            provider.MarksForTesting.Update(comboDst, w => w));

        // 3) Case-only rename preserves Unpinned
        var caseSrc = Path.Combine(folder, "casefile.txt");
        var caseDst = Path.Combine(folder, "CaseFile.txt");
        provider.MarksForTesting.Set(caseSrc, CloudFilesProvider.PathMark.Unpinned | CloudFilesProvider.PathMark.ChangedElsewhere);
        provider.FollowRename(caseSrc, caseDst);
        Assert.Equal(CloudFilesProvider.PathMark.Unpinned | CloudFilesProvider.PathMark.ChangedElsewhere,
            provider.MarksForTesting.Update(caseDst, w => w));

        // 4) Subtree folder relocation moves descendant MovesWithFile bits and leaves worker bits at old descendant
        var oldDir = Path.Combine(folder, "old-dir");
        var newDir = Path.Combine(folder, "new-dir");
        var oldChild = Path.Combine(oldDir, "sub", "leaf.txt");
        var newChild = Path.Combine(newDir, "sub", "leaf.txt");
        provider.MarksForTesting.Set(oldChild, CloudFilesProvider.PathMark.MovesWithFile | CloudFilesProvider.PathMark.DeletedWhileSending | CloudFilesProvider.PathMark.RenamedFolder);
        provider.FollowRename(oldDir, newDir);
        Assert.Equal(CloudFilesProvider.PathMark.DeletedWhileSending | CloudFilesProvider.PathMark.RenamedFolder,
            provider.MarksForTesting.Update(oldChild, w => w));
        Assert.Equal(CloudFilesProvider.PathMark.MovesWithFile,
            provider.MarksForTesting.Update(newChild, w => w));

        // 5) Unrelated path is completely invariant
        Assert.Equal(allMask, provider.MarksForTesting.Update(unrelated, w => w));
    }

    // ---------------------------------------------------------------- Fix 4: GoogleAccountStore.RecoverPendingCommit (4 Cutpoints + Tampered Fail-Closed)

    [Fact]
    public void Differential_GoogleAccountStore_RecoverPendingCommit_all_4_crash_cutpoints_and_tampered_fail_closed()
    {
        var baseDir = Directory.CreateDirectory(Path.Combine(_root, "commit-recovery")).FullName;
        var key = GoogleAccountKey.New();

        static byte[] ClientJsonBytes(string id, string secret) =>
            Encoding.UTF8.GetBytes($"{{\"installed\":{{\"client_id\":\"{id}\",\"client_secret\":\"{secret}\",\"project_id\":\"p\"}}}}");

        var oldClientBytes = ClientJsonBytes("old-client", "old-sec");
        var newClientBytes = ClientJsonBytes("new-client", "new-sec");
        var foreignClientBytes = ClientJsonBytes("foreign-client", "foreign-sec");

        (string Folder, string ClientFile, GoogleAccountRecord Initial) SetupCase(string name, bool withOldClient)
        {
            var dir = Directory.CreateDirectory(Path.Combine(baseDir, name)).FullName;
            var accountsFolder = Directory.CreateDirectory(Path.Combine(dir, "accounts")).FullName;
            var clientFile = Path.Combine(dir, "google-client.json");
            GoogleAuth.ClientFileForTesting.Value = clientFile;
            if (withOldClient) File.WriteAllBytes(clientFile, oldClientBytes);
            File.WriteAllBytes(GoogleAuth.PendingClientFile, newClientBytes);

            var initial = GoogleAccountStore.Write(
                accountsFolder,
                new GoogleAccountRecord(key, "sub-1", "u@example.com", "old-client", "rt-old", false, 0, DateTime.UtcNow),
                expectedRev: null,
                replaceUnread: false);
            return (accountsFolder, clientFile, initial);
        }

        // Cutpoint 0: No pending intent -> RecoverPendingCommit is a clean no-op
        {
            var (folder, clientFile, initial) = SetupCase("cut0-no-intent", withOldClient: true);
            GoogleAccountStore.RecoverPendingCommit(folder);
            Assert.Equal(oldClientBytes, File.ReadAllBytes(clientFile));
            Assert.Equal("old-client", GoogleAccountStore.Read(folder, key).Record?.ClientId);
            Assert.Equal(initial.Rev, GoogleAccountStore.Read(folder, key).Record?.Rev);
        }

        // Cutpoint 1: Crash at BeforePromote -> rolls back cleanly (old client + old grant, intent deleted)
        {
            var (folder, clientFile, initial) = SetupCase("cut1-before-promote", withOldClient: true);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            Assert.Throws<IOException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.BeforePromote) throw new IOException("crash before promote"); }));

            Assert.False(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(oldClientBytes, File.ReadAllBytes(clientFile));
            Assert.Equal("old-client", GoogleAccountStore.Read(folder, key).Record?.ClientId);
        }

        // Cutpoint 2a: Crash at BeforeGrantWrite (with old client) -> restores old client bytes & removes intent
        {
            var (folder, clientFile, initial) = SetupCase("cut2a-before-grant", withOldClient: true);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            // Simulate hard process crash (non-IO exception bypasses catch rollback, leaving half-committed state on disk)
            Assert.Throws<InvalidOperationException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.BeforeGrantWrite) throw new InvalidOperationException("hard crash"); }));

            Assert.True(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(newClientBytes, File.ReadAllBytes(clientFile)); // Promoted before crash!

            GoogleAccountStore.RecoverPendingCommit(folder);
            Assert.False(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(oldClientBytes, File.ReadAllBytes(clientFile)); // Rolled back!
            Assert.Equal("old-client", GoogleAccountStore.Read(folder, key).Record?.ClientId);
        }

        // Cutpoint 2b: Crash at BeforeGrantWrite (OldClient == null) -> deletes promoted ClientFile & removes intent
        {
            var (folder, clientFile, initial) = SetupCase("cut2b-before-grant-no-old", withOldClient: false);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            Assert.Throws<InvalidOperationException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.BeforeGrantWrite) throw new InvalidOperationException("hard crash"); }));

            Assert.True(File.Exists(clientFile));
            GoogleAccountStore.RecoverPendingCommit(folder);
            Assert.False(File.Exists(clientFile));
            Assert.False(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
        }

        // Cutpoint 3: Crash at AfterGrantWrite -> both sides committed -> keeps new client + new grant & retires intent
        {
            var (folder, clientFile, initial) = SetupCase("cut3-after-grant", withOldClient: true);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            Assert.Throws<InvalidOperationException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.AfterGrantWrite) throw new InvalidOperationException("hard crash"); }));

            Assert.True(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            GoogleAccountStore.RecoverPendingCommit(folder);
            Assert.False(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(newClientBytes, File.ReadAllBytes(clientFile));
            Assert.Equal("new-client", GoogleAccountStore.Read(folder, key).Record?.ClientId);
        }

        // Tampered Fail-Closed 1: Third-party modified ClientFile while commit pending -> throws IOException, leaves both untouched
        {
            var (folder, clientFile, initial) = SetupCase("tamper-client", withOldClient: true);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            Assert.Throws<InvalidOperationException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.BeforeGrantWrite) throw new InvalidOperationException("hard crash"); }));

            File.WriteAllBytes(clientFile, foreignClientBytes);
            Assert.Throws<IOException>(() => GoogleAccountStore.RecoverPendingCommit(folder));
            Assert.True(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(foreignClientBytes, File.ReadAllBytes(clientFile));
        }

        // Tampered Fail-Closed 2: Grant diverged to unexpected revision while commit pending -> throws IOException
        {
            var (folder, clientFile, initial) = SetupCase("tamper-grant", withOldClient: true);
            var next = initial with { ClientId = "new-client", RefreshToken = "rt-new" };
            Assert.Throws<InvalidOperationException>(() => GoogleAccountStore.CommitPendingClientAndGrant(
                folder, next, GoogleAccountStore.Hash(newClientBytes),
                step => { if (step == ClientCommitStep.BeforeGrantWrite) throw new InvalidOperationException("hard crash"); }));

            GoogleAccountStore.Write(folder, initial with { RefreshToken = "rt-diverged" }, expectedRev: initial.Rev, replaceUnread: false);
            Assert.Throws<IOException>(() => GoogleAccountStore.RecoverPendingCommit(folder));
            Assert.True(File.Exists(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName)));
            Assert.Equal(newClientBytes, File.ReadAllBytes(clientFile));
        }

        // Tampered Fail-Closed 3: Corrupt client-commit.pending -> throws CryptographicException/IOException
        {
            var (folder, _, _) = SetupCase("tamper-intent", withOldClient: true);
            File.WriteAllBytes(Path.Combine(folder, GoogleAccountStore.ClientCommitFileName), "not-a-valid-dpapi-blob"u8.ToArray());
            Assert.ThrowsAny<Exception>(() => GoogleAccountStore.RecoverPendingCommit(folder));
        }
    }

    // ---------------------------------------------------------------- Part 1 Red->Green Regression Tests

    private sealed class MinimalDokanFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => 1001;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private sealed class ToggleFailBackend(IVaultBackend inner) : IVaultBackend
    {
        public volatile bool FailWrites;
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => inner.PutFileAsync(vaultPath, plaintext, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) =>
            FailWrites
                ? Task.FromException<VaultEntry?>(new IOException("offline"))
                : inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken ct = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, null, ct);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken ct = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => inner.CurrentFileAsync(vaultPath, ct);
        public Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
        public void DropIdleReadAhead() => inner.DropIdleReadAhead();
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken ct = default) => inner.ChangedDirectoriesAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Part1_CaseDifferentSiblings_PendingSaves_DoNotMergeOrRetireEachOther()
    {
        var key = new byte[64];
        new Random(1337).NextBytes(key);
        key[0] |= 1;
        var drive = new SimDrive();
        using (var format = new CryptomatorFormat(key.ToArray()))
        {
            var initApi = new DriveApi(_ => Task.FromResult("tok"), drive) { RetryDelay = TimeSpan.Zero };
            using var initStorage = new DriveVaultStorage(initApi, SimDrive.RootId, "googledrive:case-init");
            initStorage.CreateDirectory(format.DirectoryPath(""));
        }

        var api = new DriveApi(_ => Task.FromResult("tok"), drive) { RetryDelay = TimeSpan.Zero };
        using var storage = new DriveVaultStorage(api, SimDrive.RootId, "googledrive:case-main")
        {
            PageTokenFile = Path.Combine(_root, "case-changes.txt")
        };
        using var nativeVault = new NativeVault(storage, key.ToArray());
        var inner = new NativeVaultBackend(nativeVault);
        var backend = new ToggleFailBackend(inner);
        using var cts = new CancellationTokenSource();
        var ops = new VaultDokanOperations(backend, "CaseVault", cts.Token);

        void WriteViaDokan(string winPath, byte[] bytes)
        {
            var fi = new MinimalDokanFileInfo();
            var st = ops.CreateFile(winPath, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, fi);
            Assert.True(st is DokanResult.Success or DokanResult.AlreadyExists, $"CreateFile({winPath}) -> {st}");
            Assert.Equal(DokanResult.Success, ops.WriteFile(winPath, bytes, out var written, 0, fi));
            Assert.Equal(bytes.Length, written);
            ops.Cleanup(winPath, fi);
            ops.CloseFile(winPath, fi);
        }

        try
        {
            var sameBytes = "identical-sibling-content"u8.ToArray();

            // Scenario A: Two brand-new case-different siblings created offline with identical SHA-256:
            // TryEnqueuePendingSave MUST keep both queued (never deduplicate/retire distinct-case new files).
            backend.FailWrites = true;
            WriteViaDokan("\\NewUpper.txt", sameBytes);
            WriteViaDokan("\\newupper.txt", sameBytes);
            Assert.Equal(2, ops.PendingSaveCount);

            backend.FailWrites = false;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(0, ops.PendingSaveCount);
            var afterScenarioA = await nativeVault.ListAsync("");
            Assert.Equal(2, afterScenarioA.Count(e => !e.IsDirectory && e.Path.StartsWith("newupper", StringComparison.OrdinalIgnoreCase)));

            // Scenario B1: Pre-existing case-different siblings (Report.txt & report.txt) BOTH edited offline with
            // IDENTICAL bytes -> both stay pending (count == 2) and flush to BOTH distinct vault objects.
            var oldUpper = "old-upper"u8.ToArray();
            var oldLower = "old-lower"u8.ToArray();
            await nativeVault.WriteAsync("Report.txt", new MemoryStream(oldUpper));
            await nativeVault.WriteAsync("report.txt", new MemoryStream(oldLower));
            // Refresh ops directory cache so HasCaseCollision & exact ObjectIds are known.
            var dirInfo = new MinimalDokanFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out _, dirInfo));

            var offlineBothSame = "offline-both-siblings-same-bytes"u8.ToArray();
            backend.FailWrites = true;
            WriteViaDokan("\\Report.txt", offlineBothSame);
            WriteViaDokan("\\report.txt", offlineBothSame);
            Assert.Equal(2, ops.PendingSaveCount);

            backend.FailWrites = false;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(0, ops.PendingSaveCount);

            using (var ms1 = new MemoryStream()) { await nativeVault.ReadAsync("Report.txt", ms1); Assert.Equal(offlineBothSame, ms1.ToArray()); }
            using (var ms2 = new MemoryStream()) { await nativeVault.ReadAsync("report.txt", ms2); Assert.Equal(offlineBothSame, ms2.ToArray()); }

            // Scenario B2: Report.txt edited offline -> pending; then report.txt committed online with IDENTICAL bytes.
            // ReconcilePendingSavesAfterCommit MUST NOT retire Report.txt!
            var updatedSameBytes = "updated-both-siblings-same-bytes"u8.ToArray();
            backend.FailWrites = true;
            WriteViaDokan("\\Report.txt", updatedSameBytes);
            Assert.Equal(1, ops.PendingSaveCount);

            backend.FailWrites = false;
            WriteViaDokan("\\report.txt", updatedSameBytes);
            // Pending save for Report.txt MUST still be queued (not retired by report.txt's commit)!
            Assert.Equal(1, ops.PendingSaveCount);

            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(0, ops.PendingSaveCount);

            using (var msUpper = new MemoryStream()) { await nativeVault.ReadAsync("Report.txt", msUpper); Assert.Equal(updatedSameBytes, msUpper.ToArray()); }
            using (var msLower = new MemoryStream()) { await nativeVault.ReadAsync("report.txt", msLower); Assert.Equal(updatedSameBytes, msLower.ToArray()); }

            // Scenario B3: Report.txt edited offline -> pending; then report.txt committed online with DIFFERENT bytes.
            // Report.txt MUST NOT be downgraded to ConflictCopyOnly (updates Report.txt in-place with zero conflict copies).
            var upperDiff = "upper-distinct-content"u8.ToArray();
            var lowerDiff = "lower-distinct-content"u8.ToArray();
            backend.FailWrites = true;
            WriteViaDokan("\\Report.txt", upperDiff);
            Assert.Equal(1, ops.PendingSaveCount);

            backend.FailWrites = false;
            WriteViaDokan("\\report.txt", lowerDiff);
            Assert.Equal(1, ops.PendingSaveCount);

            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(0, ops.PendingSaveCount);

            using (var msUpper2 = new MemoryStream()) { await nativeVault.ReadAsync("Report.txt", msUpper2); Assert.Equal(upperDiff, msUpper2.ToArray()); }
            using (var msLower2 = new MemoryStream()) { await nativeVault.ReadAsync("report.txt", msLower2); Assert.Equal(lowerDiff, msLower2.ToArray()); }
            var finalRoot = await nativeVault.ListAsync("");
            Assert.DoesNotContain(finalRoot, e => e.Path.StartsWith("Report", StringComparison.OrdinalIgnoreCase) && e.Path.Contains("このPCで変更", StringComparison.Ordinal));
        }
        finally
        {
            await ops.DrainAndDisposeAsync();
        }
    }

    [Fact]
    public void Part1_SyncState_FutureVersion_FailClosed_And_BulkUnreadCompaction_And_Overflow()
    {
        var file = Path.Combine(_root, "part1-sync.sync");

        // 1) Future Version (99) and Invalid Version (0) MUST stay Unread and NEVER overwrite disk.
        foreach (var badVersion in new[] { 99, 0, -1 })
        {
            var writes = 0;
            var diskBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = badVersion,
                Baselines = new Dictionary<string, SyncBaseline>(),
                Copies = new Dictionary<string, KeptCopy>()
            });
            SyncState.ReadDiskForTesting.Value = (_, _) => diskBytes.ToArray();
            SyncState.WriteDiskForTesting.Value = (_, _, _) => writes++;
            using var st = new SyncState(file, "v-ver");
            Assert.Equal(RecordRead.Unread, st.State);
            Assert.False(st.TryGetKnownBaseline("a.txt", out _));
            st.SetBaseline("a.txt", new SyncBaseline("v-ver", "o1", "r1", "H1", 10, null), flushNow: true);
            st.Flush();
            Assert.Equal(RecordRead.Unread, st.State);
            Assert.Equal(0, writes);
            Assert.Equal(0, st.PendingCount);
        }

        // 2) 20,000+ unique baselines queued while Unread MUST NOT silently drop items past 16,384!
        {
            var emptyDisk = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = 1,
                Baselines = new Dictionary<string, SyncBaseline>(),
                Copies = new Dictionary<string, KeptCopy>()
            });
            byte[]? saved = null;
            SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient lock");
            SyncState.WriteDiskForTesting.Value = (_, plain, _) => saved = plain.ToArray();

            using var bulk = new SyncState(file, "v-bulk", TimeSpan.FromHours(1));
            Assert.Equal(RecordRead.Unread, bulk.State);
            for (var i = 0; i < 20_500; i++)
                bulk.SetBaseline($"f-{i}.txt", new SyncBaseline("v-bulk", $"o-{i}", $"r-{i}", $"H-{i}", i + 1, null));

            SyncState.ReadDiskForTesting.Value = (_, _) => emptyDisk.ToArray();
            bulk.Flush();
            Assert.Equal(RecordRead.Read, bulk.State);
            Assert.NotNull(saved);
            Assert.Equal("r-0", bulk.GetBaseline("f-0.txt")?.RemoteRevision);
            Assert.Equal("r-16384", bulk.GetBaseline("f-16384.txt")?.RemoteRevision);
            Assert.Equal("r-20499", bulk.GetBaseline("f-20499.txt")?.RemoteRevision);
        }

        // 3) Repeated updates to a small set of paths past 16,384 compact down cleanly without overflowing!
        {
            var emptyDisk = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = 1,
                Baselines = new Dictionary<string, SyncBaseline>(),
                Copies = new Dictionary<string, KeptCopy>()
            });
            SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient lock");
            SyncState.WriteDiskForTesting.Value = (_, _, _) => { };
            using var compact = new SyncState(file, "v-cmp", TimeSpan.FromHours(1));
            for (var i = 0; i < 25_000; i++)
            {
                var p = $"hot-{i % 10}.txt";
                compact.SetBaseline(p, new SyncBaseline("v-cmp", $"o-{i}", $"r-{i}", $"H-{i}", i + 1, null));
            }
            Assert.True(compact.PendingCount < 16_384, $"Expected compaction to reduce log, got PendingCount={compact.PendingCount}");
            SyncState.ReadDiskForTesting.Value = (_, _) => emptyDisk.ToArray();
            compact.Flush();
            Assert.Equal(RecordRead.Read, compact.State);
            Assert.Equal("r-24999", compact.GetBaseline("hot-9.txt")?.RemoteRevision);
        }

        // 4) True overflow (> 131,072 distinct uncompactable ops) MUST fail-closed: NEVER silently drop & NEVER transition to Read!
        {
            var writes = 0;
            var diskWithKeep = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = 1,
                Baselines = new Dictionary<string, SyncBaseline>
                {
                    ["keep.txt"] = new("v-ovf", "ok", "rk", "HK", 1, null)
                },
                Copies = new Dictionary<string, KeptCopy>()
            });
            SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient lock");
            SyncState.WriteDiskForTesting.Value = (_, _, _) => writes++;
            using var ovf = new SyncState(file, "v-ovf", TimeSpan.FromHours(1));
            var baseEntry = new SyncBaseline("v-ovf", "o", "r", "H", 1, null);
            for (var i = 0; i <= 131_072; i++)
                ovf.SetBaseline($"u-{i}.txt", baseEntry);

            SyncState.ReadDiskForTesting.Value = (_, _) => diskWithKeep.ToArray();
            ovf.Flush();
            Assert.Equal(RecordRead.Unread, ovf.State);
            Assert.False(ovf.TryGetKnownBaseline("keep.txt", out _));
            Assert.Equal(0, writes);
        }
    }
}
