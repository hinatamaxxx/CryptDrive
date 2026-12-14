using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Regression tests for the Wave 1 bug fixes and handoff fixes:
/// SyncState post-Dispose save (P1-3) and Unread Move tombstone clearing (P2-10),
/// CloudFilesProvider populated directory move (P0-3), BridgeTeardownException on disconnect failure (P0-5),
/// Word safe-save TransientSyncFiles rename (P1-1), UploadChecks junction vault containment (P1-4),
/// FileKey concurrent Rent/Return/Dispose safety (P1-9c), NativeVault CachedKeyAsync canceled task eviction (P1-9b),
/// VaultAccounts Unread fail-closed &amp; Waiting resolution (P1-5a, P1-5b), AppSettings.LoadStrict synchronization (P1-6b),
/// and LocalTransferSource root link skip &amp; NFC normalization.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Wave1TrialRemovalAndBugFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "wave1-" + Guid.NewGuid().ToString("N"));

    public Wave1TrialRemovalAndBugFixesTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        GoogleAuth.TokenFileForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        VaultAccounts.ProbeForTesting = null;
        VaultAccounts.ForgetProbesForTesting();
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private (NativeVault Vault, string Folder, byte[] MasterKey) MakeLocalVault(string name)
    {
        var dir = Path.Combine(_root, name);
        CryptomatorVaultCreator.Create(dir, "pw");
        var key = VaultKeys.UnlockWithPassword(dir, "pw");
        return (new NativeVault(dir, key), dir, key);
    }

    private static bool TryMakeJunction(string link, string target)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo("cmd.exe")
            {
                ArgumentList = { "/c", "mklink", "/J", link, target },
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            })!;
            process.WaitForExit(10_000);
            return Directory.Exists(link) && new DirectoryInfo(link).LinkTarget is not null;
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    private sealed class RefusingPlaceholders : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => CloudFilesProvider.LocalEvidenceOf(path);
        public string? FileId(string path) => FileHandles.IdentityOf(path, directory: false)?.ToString();
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => false;
    }

    // ---------------------------------------------------------------- P1-3: SyncState post-Dispose save

    [Fact]
    public void P1_3_SyncState_save_after_Dispose_persists_synchronously_without_timer()
    {
        var syncFile = Path.Combine(_root, "p1-3.sync");
        var b1 = new SyncBaseline("v1", "o1", "r1", "AA", 10, "id-1");
        var b2 = new SyncBaseline("v1", "o2", "r2", "BB", 20, "id-2");

        var state = new SyncState(syncFile, "v1", TimeSpan.FromSeconds(30));
        state.SetBaseline("a.txt", b1);
        state.Dispose();

        // Mutations after Dispose() must not touch the disposed timer and must persist synchronously.
        state.SetBaseline("b.txt", b2);

        using var reopened = new SyncState(syncFile, "v1");
        Assert.Equal(RecordRead.Read, reopened.State);
        Assert.Equal(b1, reopened.GetBaseline("a.txt"));
        Assert.Equal(b2, reopened.GetBaseline("b.txt"));
    }

    // ---------------------------------------------------------------- P2-10: SyncState Unread Move clears tombstone

    [Fact]
    public void P2_10_SyncState_Unread_Move_clears_destination_tombstone_before_merging()
    {
        var syncFile = Path.Combine(_root, "p2-10.sync");
        var baselineA = new SyncBaseline("v1", "oA", "rA", "AA", 11, "id-a");
        var baselineB = new SyncBaseline("v1", "oB", "rB", "BB", 22, "id-b");

        using (var seed = new SyncState(syncFile, "v1"))
        {
            seed.SetBaseline("a.txt", baselineA, flushNow: true);
            seed.SetBaseline("b.txt", baselineB, flushNow: true);
        }

        SyncState unread;
        using (new FileStream(syncFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            unread = new SyncState(syncFile, "v1", TimeSpan.FromSeconds(30));
            Assert.Equal(RecordRead.Unread, unread.State);
            // Delete destination (queues tombstone for b.txt), then move a.txt -> b.txt while Unread.
            unread.RemoveBaseline("b.txt");
            unread.Move("a.txt", "b.txt");
        }

        using (unread)
        {
            // Lock released: Flush merges pending ops and pending baselines cleanly.
            unread.Flush();
            Assert.Equal(RecordRead.Read, unread.State);
            Assert.Null(unread.GetBaseline("a.txt"));
            Assert.Equal(baselineA, unread.GetBaseline("b.txt"));
        }

        using var reopened = new SyncState(syncFile, "v1");
        Assert.Null(reopened.GetBaseline("a.txt"));
        Assert.Equal(baselineA, reopened.GetBaseline("b.txt"));
    }

    // ---------------------------------------------------------------- P0-3: Same-volume populated directory move

    [Fact]
    public async Task P0_3_CloudFilesProvider_populated_directory_syncs_children_and_skips_transients()
    {
        var (vault, _, _) = MakeLocalVault("p0-3-vault");
        using var _ = vault;
        var folder = Directory.CreateDirectory(Path.Combine(_root, "p0-3-sync")).FullName;
        var moved = Directory.CreateDirectory(Path.Combine(folder, "moved")).FullName;
        var nested = Directory.CreateDirectory(Path.Combine(moved, "nested")).FullName;
        File.WriteAllText(Path.Combine(nested, "hello.txt"), "nested payload");
        File.WriteAllText(Path.Combine(moved, "~$lock.docx"), "office lock");
        File.WriteAllText(Path.Combine(moved, "draft.tmp"), "temp data");

        await using var backend = new NativeVaultBackend(vault);
        using var provider = new CloudFilesProvider(folder, backend)
        {
            VaultId = "v-p0-3",
            BaselineFile = Path.Combine(_root, "p0-3.sync"),
            Placeholders = new RefusingPlaceholders()
        };

        // Simulates a same-volume move into the sync root (Windows emits only one Renamed/Created event for the top folder).
        await provider.LocalRenamedAsync(new RenamedEventArgs(WatcherChangeTypes.Renamed, folder, "moved", "outside"));

        using var ms = new MemoryStream();
        await vault.ReadAsync("moved/nested/hello.txt", ms);
        Assert.Equal("nested payload", Encoding.UTF8.GetString(ms.ToArray()));
        var movedEntries = await vault.ListAsync("moved");
        Assert.DoesNotContain(movedEntries, e => e.Name == "~$lock.docx" || e.Name == "draft.tmp");
    }

    // ---------------------------------------------------------------- P0-5: DisconnectAndDrainAsync throws BridgeTeardownException

    [Fact]
    public async Task P0_5_DisconnectAndDrainAsync_throws_BridgeTeardownException_when_disconnect_fails()
    {
        var attempts = 0;
        var retries = 0;
        var drained = false;

        var error = await Assert.ThrowsAsync<BridgeTeardownException>(() =>
            CloudFilesProvider.DisconnectAndDrainAsync(
                disconnect: () => { attempts++; return false; },
                retryDelay: () => { retries++; return Task.CompletedTask; },
                drain: () => { drained = true; return Task.CompletedTask; },
                maxAttempts: 3));

        Assert.Equal(3, attempts);
        Assert.Equal(2, retries);
        Assert.False(drained);
        Assert.Contains("3", error.Message, StringComparison.Ordinal);

        // Succeeds and drains when disconnect succeeds on retry.
        attempts = 0;
        drained = false;
        await CloudFilesProvider.DisconnectAndDrainAsync(
            disconnect: () => ++attempts >= 2,
            retryDelay: () => Task.CompletedTask,
            drain: () => { drained = true; return Task.CompletedTask; },
            maxAttempts: 3);
        Assert.Equal(2, attempts);
        Assert.True(drained);
    }

    // ---------------------------------------------------------------- P1-1: Word safe-save TransientSyncFiles rename

    [Fact]
    public async Task P1_1_Word_safe_save_rename_preserves_baseline_and_uploads_without_conflict_copy()
    {
        var (vault, _, _) = MakeLocalVault("p1-1-vault");
        using var _ = vault;
        var folder = Directory.CreateDirectory(Path.Combine(_root, "p1-1-sync")).FullName;
        var syncFile = Path.Combine(_root, "p1-1.sync");

        await vault.WriteAsync("report.docx", new MemoryStream("v1-content"u8.ToArray()));
        await using var backend = new NativeVaultBackend(vault);
        await backend.ListChildrenAsync("");
        var entry = await backend.CurrentFileAsync("report.docx");
        Assert.NotNull(entry);

        using var provider = new CloudFilesProvider(folder, backend)
        {
            VaultId = "v-p1-1",
            BaselineFile = syncFile,
            Placeholders = new RefusingPlaceholders()
        };

        var reportPath = Path.Combine(folder, "report.docx");
        File.WriteAllText(reportPath, "v1-content");
        var v1Hash = Convert.ToHexString(SHA256.HashData("v1-content"u8.ToArray()));
        provider.SyncState.SetBaseline("report.docx", new SyncBaseline("v-p1-1", entry!.ObjectId!, entry.Revision!, v1Hash, 10, FileHandles.IdentityOf(reportPath, directory: false)?.ToString()), flushNow: true);

        // Step 1: Word writes new version to ~WRL0001.tmp, then renames report.docx -> ~WRL0002.tmp.
        var tempNew = Path.Combine(folder, "~WRL0001.tmp");
        var tempOld = Path.Combine(folder, "~WRL0002.tmp");
        File.WriteAllText(tempNew, "v2-word-safe-save");
        File.Move(reportPath, tempOld);
        await provider.LocalRenamedAsync(new RenamedEventArgs(WatcherChangeTypes.Renamed, folder, "~WRL0002.tmp", "report.docx"));

        // Baseline of report.docx must survive the rename to a transient temp file.
        Assert.NotNull(provider.SyncState.GetBaseline("report.docx"));

        // Step 2: Word renames ~WRL0001.tmp -> report.docx.
        File.Move(tempNew, reportPath);
        await provider.LocalRenamedAsync(new RenamedEventArgs(WatcherChangeTypes.Renamed, folder, "report.docx", "~WRL0001.tmp"));

        // Updated in-place with no conflict copy and no transient files uploaded.
        var entries = await vault.ListAsync("");
        var single = Assert.Single(entries);
        Assert.Equal("report.docx", single.Name);
        using var ms = new MemoryStream();
        await vault.ReadAsync("report.docx", ms);
        Assert.Equal("v2-word-safe-save", Encoding.UTF8.GetString(ms.ToArray()));
    }

    // ---------------------------------------------------------------- P1-4: UploadChecks junction vault containment

    [Fact]
    public void P1_4_UploadChecks_SourceProblem_detects_top_level_and_ancestor_junctions()
    {
        var outer = Directory.CreateDirectory(Path.Combine(_root, "p1-4-outer")).FullName;
        var syncFolder = Directory.CreateDirectory(Path.Combine(outer, "vault-sync")).FullName;
        File.WriteAllText(Path.Combine(syncFolder, "secret.txt"), "inside");

        var linkToSync = Path.Combine(_root, "link-to-sync");
        var linkToOuter = Path.Combine(_root, "link-to-outer");
        if (!TryMakeJunction(linkToSync, syncFolder) || !TryMakeJunction(linkToOuter, outer)) return;

        var profiles = new[]
        {
            new VaultProfile { Id = "v1", Name = "Vault1", EncryptedFolder = Path.Combine(_root, "enc"), SyncFolder = syncFolder, ExplorerSync = true }
        };

        // Top-level junction pointing directly to SyncFolder -> blocked.
        Assert.NotNull(UploadChecks.SourceProblem([linkToSync], profiles));
        // File inside junction pointing into SyncFolder -> blocked.
        Assert.NotNull(UploadChecks.SourceProblem([Path.Combine(linkToSync, "secret.txt")], profiles));
        // Top-level junction pointing to an ancestor holding SyncFolder -> blocked.
        Assert.NotNull(UploadChecks.SourceProblem([linkToOuter], profiles));
    }

    // ---------------------------------------------------------------- P1-9c: FileKey concurrent Rent/Return/Dispose

    [Fact]
    public async Task P1_9c_FileKey_concurrent_Rent_Return_and_Dispose_never_throws_CryptographicException()
    {
        var encKey = RandomNumberGenerator.GetBytes(32);
        var macKey = RandomNumberGenerator.GetBytes(32);
        using var format = new CryptomatorFormat(encKey, macKey);

        var plaintext = "hello synchronized file key"u8.ToArray();
        using var cipherStream = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(plaintext), cipherStream);
        var ciphertext = cipherStream.ToArray();
        var header = ciphertext[..CryptomatorFormat.HeaderSize];
        var chunk = ciphertext[CryptomatorFormat.HeaderSize..];

        for (var round = 0; round < 30; round++)
        {
            var fileKey = format.OpenHeader(header);
            var start = new ManualResetEventSlim(false);
            var cryptoErrors = 0;

            var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
            {
                start.Wait();
                var outBuf = new byte[plaintext.Length];
                for (var i = 0; i < 40; i++)
                {
                    AesGcm? gcm = null;
                    try
                    {
                        gcm = fileKey.Rent();
                        const int nonceSize = 12;
                        var aad = new byte[8 + nonceSize];
                        fileKey.Nonce.CopyTo(aad, 8);
                        gcm.Decrypt(
                            chunk.AsSpan(0, nonceSize),
                            chunk.AsSpan(nonceSize, plaintext.Length),
                            chunk.AsSpan(nonceSize + plaintext.Length, 16),
                            outBuf,
                            aad);
                        Assert.Equal(plaintext, outBuf);
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }
                    catch (CryptographicException)
                    {
                        Interlocked.Increment(ref cryptoErrors);
                        break;
                    }
                    finally
                    {
                        if (gcm is not null) fileKey.Return(gcm);
                    }
                }
            })).ToArray();

            var disposer = Task.Run(() =>
            {
                start.Wait();
                Thread.SpinWait(round * 25);
                fileKey.Dispose();
            });

            start.Set();
            await Task.WhenAll(readers.Append(disposer));
            Assert.Equal(0, cryptoErrors);
            Assert.Throws<ObjectDisposedException>(() => fileKey.Rent());
        }
    }

    // ---------------------------------------------------------------- P1-9b: NativeVault CachedKeyAsync evicts canceled tasks

    [Fact]
    public async Task P1_9b_NativeVault_CachedKeyAsync_evicts_canceled_key_task_and_recovers_on_retry()
    {
        var (_, dir, key) = MakeLocalVault("p1-9b-vault");
        using (var setup = new NativeVault(dir, key))
            await setup.WriteAsync("doc.txt", new MemoryStream("recoverable payload"u8.ToArray()));

        var cancelFirstHeaderRead = 1;
        using var storage = new CancelOnceReadStorage(new LocalVaultStorage(dir), () => Interlocked.Exchange(ref cancelFirstHeaderRead, 0) == 1);
        using var vault = new NativeVault(storage, key);

        // First read sees a canceled Task<FileKey> from the session -> must NOT poison the key cache.
        var buffer = new byte[64];
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.ReadRangeAsync("doc.txt", 0, buffer));

        // Second read must evict the canceled task and decrypt cleanly.
        var read = await vault.ReadRangeAsync("doc.txt", 0, buffer);
        Assert.Equal("recoverable payload", Encoding.UTF8.GetString(buffer, 0, read));
    }

    private sealed class CancelOnceReadStorage(IVaultStorage inner, Func<bool> shouldCancelHeaderRead) : IVaultStorage
    {
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) => inner.DirectoryExistsAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) =>
            new CancelOnceReadSession(await inner.OpenReadSessionAsync(path, expectedVersion, ct).ConfigureAwait(false), shouldCancelHeaderRead);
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
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void Dispose() => inner.Dispose();
    }

    private sealed class CancelOnceReadSession(IStorageReadSession inner, Func<bool> shouldCancelHeaderRead) : IStorageReadSession
    {
        public string ObjectId => inner.ObjectId;
        public string Revision => inner.Revision;
        public bool Shareable => inner.Shareable;
        public long Length => inner.Length;
        public ValueTask<int> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken, Action<int>? received = null)
        {
            if (offset == 0 && shouldCancelHeaderRead())
                return new ValueTask<int>(Task.FromCanceled<int>(new CancellationToken(canceled: true)));
            return inner.ReadAtAsync(offset, destination, cancellationToken, received);
        }
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // ---------------------------------------------------------------- P1-5a & P1-5b: VaultAccounts Unread fail-closed & Waiting

    [Fact]
    public async Task P1_5a_P1_5b_VaultAccounts_fail_closed_on_unread_settings_and_waiting_on_unread_session()
    {
        var accountsFolder = Path.Combine(_root, "p1-5-accounts");
        var clientFile = Path.Combine(_root, "p1-5-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"cid-1","client_secret":"sec-1","project_id":"test"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        GoogleAuth.TokenFileForTesting.Value = Path.Combine(_root, "p1-5-legacy.bin");

        var registry = new GoogleAccountRegistry(accountsFolder, null, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        _ = await registry.CommitSignInAsync(
            new GoogleSignInRequest(),
            new GoogleSignInCandidate("owner@example.com", "sub-owner", "cid-1", "access-1", "refresh-1", 3600),
            CancellationToken.None);
        GoogleAccounts.ForTesting.Value = registry;

        // P1-5a: When settings.json cannot be read (Unread == true) and _known does not contain the folder,
        // VaultAccounts.ForLocation must fail closed (VaultAccountUnresolvedException) instead of leaking the sole session.
        var settingsPath = Path.Combine(_root, "p1-5-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings().Save();
        VaultAccounts.Remember([]);

        using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Assert.True(AppSettings.Load().Unread);
            Assert.Throws<VaultAccountUnresolvedException>(() => VaultAccounts.ForLocation("googledrive://unknown-folder-id"));
        }

        // P1-5b: When a known session transitions to Unread (transiently unreadable record while identity is retained),
        // VaultAccounts.Resolve returns Waiting (NOT SignedOut).
        var unreadRegistry = new GoogleAccountRegistry(null, null);
        var unreadSession = unreadRegistry.AddForTesting("owner@example.com", "sub-owner", state: GoogleAccountState.Unread);
        Assert.Equal(GoogleAccountState.Unread, unreadSession.State);

        var boundVault = new VaultProfile
        {
            Id = "v-p1-5b",
            Name = "Bound",
            EncryptedFolder = "googledrive://folder-123",
            AccountEmail = "owner@example.com",
            AccountSub = "sub-owner"
        };
        var resolved = VaultAccounts.Resolve(boundVault, unreadRegistry.Sessions);
        var waiting = Assert.IsType<VaultAccount.Waiting>(resolved);
        Assert.Same(unreadSession, waiting.Session);
    }

    // ---------------------------------------------------------------- P1-6b: AppSettings.LoadStrict synchronization

    [Fact]
    public async Task P1_6b_AppSettings_LoadStrict_does_not_roll_back_concurrent_Update()
    {
        var settingsPath = Path.Combine(_root, "p1-6b-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;

        // Seed an unnormalized settings.json (missing Id triggers Normalized() write-back inside LoadStrict).
        File.WriteAllText(settingsPath, """{"SchemaVersion":1,"Vaults":[{"Id":"","Name":"Seed","EncryptedFolder":"C:\\seed"}]}""");

        var start = new ManualResetEventSlim(false);
        var readers = Enumerable.Range(0, 4).Select(readerIndex => Task.Run(() =>
        {
            _ = readerIndex;
            start.Wait();
            for (var i = 0; i < 15; i++)
                _ = AppSettings.LoadStrict();
        })).ToArray();

        var updater = Task.Run(() =>
        {
            start.Wait();
            for (var i = 0; i < 10; i++)
            {
                var id = $"added-{i}";
                AppSettings.Update(s => s with
                {
                    Vaults = [.. s.Vaults, new VaultProfile { Id = id, Name = id, EncryptedFolder = Path.Combine(_root, id) }]
                });
            }
        });

        start.Set();
        await Task.WhenAll(readers.Append(updater));

        var final = AppSettings.LoadStrict();
        for (var i = 0; i < 10; i++)
            Assert.Contains(final.Vaults, v => v.Id == $"added-{i}");
    }

    // ---------------------------------------------------------------- LocalTransferSource root link skip & NFC name

    [Fact]
    public async Task LocalTransferSource_skips_root_junction_and_normalizes_NFD_name_to_NFC()
    {
        var target = Directory.CreateDirectory(Path.Combine(_root, "lts-target")).FullName;
        File.WriteAllText(Path.Combine(target, "inside.txt"), "data");

        var junction = Path.Combine(_root, "lts-junction");
        if (TryMakeJunction(junction, target))
        {
            var children = await new LocalTransferSource(junction).ChildrenAsync(CancellationToken.None);
            Assert.Empty(children);
        }

        // NFD "e" + combining acute accent U+0301 -> NFC U+00E9 ("é.txt").
        var nfdFile = Path.Combine(_root, "e\u0301.txt");
        File.WriteAllText(nfdFile, "nfc");
        var source = new LocalTransferSource(nfdFile, requireReceipt: false);
        Assert.Equal("\u00E9.txt", source.Name);
        Assert.True(source.Name.IsNormalized(NormalizationForm.FormC));
    }
}
