using System.Net;
using System.Security.Cryptography;
using System.Text;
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

/// <summary>
/// Deterministic regression tests for Round 2 performance &amp; fault-hardening items:
/// A1 (+ D1, D3), A2, A8, D10, D8, B9, B1, B4, and D2.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class PerformanceHardeningRound2Tests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "perf-r2-" + Guid.NewGuid().ToString("N")[..8]);

    public PerformanceHardeningRound2Tests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = false;
        DokanUsbDriveProvider.MountDriveForTesting.Value = null;
        DokanUsbDriveProvider.DirectoryUpdatedNotificationForTesting.Value = null;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private (NativeVaultBackend Backend, NativeVault Vault, string Folder) CreateLocalVault(string name)
    {
        var folder = Path.Combine(_root, name);
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        var vault = new NativeVault(new LocalVaultStorage(folder), key);
        CryptographicOperations.ZeroMemory(key);
        return (new NativeVaultBackend(vault), vault, folder);
    }

    private sealed class FakeFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => 1234;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private sealed class InterceptingBackend(IVaultBackend inner) : IVaultBackend
    {
        public Func<string, Stream, VaultEntry?, DateTime?, CancellationToken, Task<VaultEntry?>>? OnPutVersionEntryAsync;
        public Func<string, DateTime, string?, string?, CancellationToken, Task<VaultEntry?>>? OnSetModifiedTimeAsync;
        public Func<string, long, string?, CancellationToken, Task<VaultReadHandle>>? OnOpenReadAsync;
        public Func<CancellationToken, Task<IReadOnlyCollection<string>?>>? OnChangedDirectoriesAsync;
        public Func<CancellationToken, Task<bool>>? OnCanWriteAsync;
        public Action? OnDropIdleReadAhead;
        public int PutCalls;
        public int CurrentFileCalls;

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) =>
            OnOpenReadAsync is not null ? OnOpenReadAsync(vaultPath, expectedSize, expectedVersion, ct) : inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => inner.PutFileAsync(vaultPath, plaintext, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
        public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default)
        {
            Interlocked.Increment(ref PutCalls);
            if (OnPutVersionEntryAsync is not null)
                return await OnPutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
            return await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
        }
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken ct = default) =>
            SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, null, ct);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken ct = default) =>
            OnSetModifiedTimeAsync is not null ? OnSetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct) : inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default)
        {
            Interlocked.Increment(ref CurrentFileCalls);
            return inner.CurrentFileAsync(vaultPath, ct);
        }
        public Task<bool> CanWriteAsync(CancellationToken ct = default) => OnCanWriteAsync is not null ? OnCanWriteAsync(ct) : inner.CanWriteAsync(ct);
        public void DropIdleReadAhead() { OnDropIdleReadAhead?.Invoke(); inner.DropIdleReadAhead(); }
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken ct = default) =>
            OnChangedDirectoriesAsync is not null ? OnChangedDirectoriesAsync(ct) : inner.ChangedDirectoriesAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // ---------------------------------------------------------------- A1: Cleanup failure RAM rescue, R3-117, R3-43, notifications

    [Fact]
    public async Task A1_8KiB_Cleanup_transient_lost_response_completes_without_duplicate_on_retry_R3_117()
    {
        var (inner, _, _) = CreateLocalVault("a1-lost-response");
        await using var backend = new InterceptingBackend(inner);
        var payload = new byte[8192];
        RandomNumberGenerator.Fill(payload);

        var dropResponseOnce = true;
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            var entry = await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
            if (dropResponseOnce)
            {
                dropResponseOnce = false;
                throw new IOException("Simulated lost response after server persisted bytes.");
            }
            return entry;
        };

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1LostResp", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\notes.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\notes.bin", payload, out var written, 0, info));
        Assert.Equal(payload.Length, written);

        ops.Cleanup("\\notes.bin", info);
        ops.CloseFile("\\notes.bin", info);

        // Must be queued in RAM without falsely claiming an active write or open handle while idle.
        Assert.True(ops.HasPendingSaves);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(payload.Length, ops.PendingSaveBytes);
        Assert.False(ops.HasActiveWrites);
        Assert.Null(ops.FindFileInUse('Z', "notes.bin"));

        var putsBeforeRetry = backend.PutCalls;
        await ops.FlushPendingSavesAsync(cts.Token);

        // R3-117: remote SHA-256 already matched -> zero extra Put calls, zero duplicates, pending cleared.
        Assert.Equal(putsBeforeRetry, backend.PutCalls);
        Assert.False(ops.HasPendingSaves);
        Assert.False(ops.HasActiveWrites);
        Assert.Null(ops.FindFileInUse('Z', "notes.bin"));
        Assert.Contains("", notifiedDirs);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Single(children);
        Assert.Equal("notes.bin", children[0].Path);
        using var verifyMs = new MemoryStream();
        await inner.ReadFileAsync("notes.bin", verifyMs);
        Assert.Equal(payload, verifyMs.ToArray());
    }

    [Fact]
    public async Task A1_8KiB_Cleanup_transient_error_then_remote_edit_saves_conflict_copy_protecting_both()
    {
        var (inner, _, _) = CreateLocalVault("a1-remote-conflict");
        await using var backend = new InterceptingBackend(inner);

        var v1 = new byte[8192];
        var v2Local = new byte[8192];
        var v3Remote = new byte[8192];
        RandomNumberGenerator.Fill(v1);
        RandomNumberGenerator.Fill(v2Local);
        RandomNumberGenerator.Fill(v3Remote);

        using (var seed = new MemoryStream(v1))
            await inner.PutFileAsync("report.bin", seed);

        var failTransient = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failTransient)
                throw new HttpRequestException("Simulated temporary network outage.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1ConflictRetry", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\report.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\report.bin", v2Local, out _, 0, info));
        ops.Cleanup("\\report.bin", info);
        ops.CloseFile("\\report.bin", info);

        Assert.Equal(1, ops.PendingSaveCount);

        // Another PC updates report.bin while we were offline.
        using (var remoteMs = new MemoryStream(v3Remote))
            await inner.PutFileAsync("report.bin", remoteMs);

        // Network recovers -> retry must preserve v3Remote at report.bin AND save v2Local as conflict copy!
        failTransient = false;
        await ops.FlushPendingSavesAsync(cts.Token);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Contains("", notifiedDirs);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "report.bin");
        Assert.Contains("(このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("report.bin", origMs);
        Assert.Equal(v3Remote, origMs.ToArray());

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal(v2Local, conflictMs.ToArray());
    }

    [Fact]
    public async Task A1_direct_conflict_in_Cleanup_saves_conflict_copy_and_falls_back_to_root_if_parent_gone()
    {
        var (inner, _, _) = CreateLocalVault("a1-direct-conflict");
        await using var backend = new InterceptingBackend(inner);
        await inner.AddDirectoryAsync("work");
        using (var seed = new MemoryStream("v1"u8.ToArray()))
            await inner.PutFileAsync("work/doc.txt", seed);

        var notifiedDirs = new List<string?>();
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1DirectConflict", cts.Token, vaultId: "", notifyDirectoryUpdated: dir => notifiedDirs.Add(dir));

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\work\\doc.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\work\\doc.txt", "local-rescue"u8.ToArray(), out _, 0, info));

        // Remote deletes the entire parent folder before Cleanup commits, and the stale versioned write rejects without recreating "work"!
        await inner.DeleteAsync("work");
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (expected is not null && path.Equals("work/doc.txt", StringComparison.OrdinalIgnoreCase))
                throw new StorageConflictException(path, "parent removed");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        ops.Cleanup("\\work\\doc.txt", info);
        ops.CloseFile("\\work\\doc.txt", info);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Contains("", notifiedDirs);
        var rootChildren = await inner.ListChildrenNowAsync("");
        var rescued = Assert.Single(rootChildren);
        Assert.StartsWith("doc (このPCで変更 ", rescued.Path);
        using var ms = new MemoryStream();
        await inner.ReadFileAsync(rescued.Path, ms);
        Assert.Equal("local-rescue", Encoding.UTF8.GetString(ms.ToArray()));
    }

    [Fact]
    public async Task A1_R3_43_subsequent_commit_same_sha256_discards_pending_while_different_sha256_keeps_as_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-r3-43");
        await using var backend = new InterceptingBackend(inner);

        var failNext = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failNext) throw new IOException("Transient drop.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1R343", cts.Token);

        // 1. First edit "alpha" fails transiently -> queued.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\same.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\same.txt", "alpha"u8.ToArray(), out _, 0, h1));
        ops.Cleanup("\\same.txt", h1);
        ops.CloseFile("\\same.txt", h1);
        Assert.Equal(1, ops.PendingSaveCount);

        // 2. Subsequent save of IDENTICAL content "alpha" succeeds -> pending entry must be discarded & zeroed.
        failNext = false;
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\same.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\same.txt", "alpha"u8.ToArray(), out _, 0, h2));
        ops.Cleanup("\\same.txt", h2);
        ops.CloseFile("\\same.txt", h2);
        Assert.Equal(0, ops.PendingSaveCount);

        // 3. First edit "old-version" to diff.txt fails transiently -> queued.
        failNext = true;
        var h3 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\diff.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h3));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\diff.txt", "old-version"u8.ToArray(), out _, 0, h3));
        ops.Cleanup("\\diff.txt", h3);
        ops.CloseFile("\\diff.txt", h3);
        Assert.Equal(1, ops.PendingSaveCount);

        // 4. Subsequent save of DIFFERENT content "new-version" succeeds -> pending entry stays marked conflict-copy-only.
        failNext = false;
        var h4 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\diff.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h4));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\diff.txt", "new-version"u8.ToArray(), out _, 0, h4));
        ops.Cleanup("\\diff.txt", h4);
        ops.CloseFile("\\diff.txt", h4);
        Assert.Equal(1, ops.PendingSaveCount);

        // 5. Flush -> diff.txt keeps "new-version", and "old-version" is saved as conflict copy!
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        var children = await inner.ListChildrenNowAsync("");
        var diffConflict = Assert.Single(children, c => c.Path.StartsWith("diff (このPCで変更 ", StringComparison.Ordinal));
        using var newerMs = new MemoryStream();
        await inner.ReadFileAsync("diff.txt", newerMs);
        Assert.Equal("new-version", Encoding.UTF8.GetString(newerMs.ToArray()));
        using var olderMs = new MemoryStream();
        await inner.ReadFileAsync(diffConflict.Path, olderMs);
        Assert.Equal("old-version", Encoding.UTF8.GetString(olderMs.ToArray()));
    }

    [Fact]
    public async Task A1_unrecoverable_failures_and_presized_32MiB_stream_are_not_queued_and_notify_user()
    {
        var (inner, _, _) = CreateLocalVault("a1-unrecoverable");
        await using var backend = new InterceptingBackend(inner);

        var notifications = new List<(string Title, string Message)>();
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1Unrec", cts.Token) { MaxPendingSaveBytes = 4096 };

        // Case 1: 32 MiB pre-sized incomplete stream (declaredEof > ram.Length) -> NOT queued, notifies user.
        var presized = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\incomplete32m.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, presized));
        Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\incomplete32m.bin", 32L * 1024 * 1024, presized));
        ops.Cleanup("\\incomplete32m.bin", presized);
        ops.CloseFile("\\incomplete32m.bin", presized);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.False(ops.HasActiveWrites);
        Assert.Single(notifications);

        // Case 2: UnauthorizedAccessException (403) within 64 MiB cap -> retained in RAM, notifies ONCE, does not spam on retries, recovers when permission restored.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new UnauthorizedAccessException("403 Forbidden");
        var perm = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\perm.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, perm));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\perm.bin", new byte[1024], out _, 0, perm));
        ops.Cleanup("\\perm.bin", perm);
        ops.CloseFile("\\perm.bin", perm);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(2, notifications.Count);

        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(2, notifications.Count); // No repeated notification spam on retry!

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("perm.bin"));

        // Case 3: DriveLimitException (storageQuotaExceeded) within cap -> retained in RAM, notifies ONCE, recovers once quota is freed.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new DriveLimitException("Quota full", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");
        var quota = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\quota.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, quota));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\quota.bin", new byte[1024], out _, 0, quota));
        ops.Cleanup("\\quota.bin", quota);
        ops.CloseFile("\\quota.bin", quota);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(3, notifications.Count);

        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(3, notifications.Count);

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token, respectBackoff: false);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("quota.bin"));

        // Case 3b: DriveApiException(403, "rateLimitExceeded") -> treated as transient (queued silently without alarm, then recovers).
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new DriveApiException("Rate limit", HttpStatusCode.Forbidden, "rateLimitExceeded");
        var rateLimited = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\rate.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, rateLimited));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\rate.bin", new byte[512], out _, 0, rateLimited));
        ops.Cleanup("\\rate.bin", rateLimited);
        ops.CloseFile("\\rate.bin", rateLimited);
        Assert.Equal(1, ops.PendingSaveCount);
        Assert.Equal(3, notifications.Count);

        backend.OnPutVersionEntryAsync = null;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.NotNull(await inner.CurrentFileAsync("rate.bin"));

        // Case 4: Pending RAM cap exceeded (> 4096 bytes) on transient error -> NOT queued, notifies user.
        backend.OnPutVersionEntryAsync = (_, _, _, _, _) => throw new IOException("Transient error");
        var overCap = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\overcap.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, overCap));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\overcap.bin", new byte[8192], out _, 0, overCap));
        ops.Cleanup("\\overcap.bin", overCap);
        ops.CloseFile("\\overcap.bin", overCap);
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(4, notifications.Count);

        // Case 5: Body already committed (IsDirty == false), post-commit timestamp sync throws -> NO conflict copy, NOT queued.
        backend.OnPutVersionEntryAsync = null;
        backend.OnSetModifiedTimeAsync = (_, _, _, _, _) => throw new IOException("Timestamp update failed");
        var tsOnly = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-only.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, tsOnly));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-only.txt", "body-ok"u8.ToArray(), out _, 0, tsOnly));
        Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-only.txt", null, null, new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), tsOnly));
        ops.Cleanup("\\ts-only.txt", tsOnly);
        ops.CloseFile("\\ts-only.txt", tsOnly);
        Assert.Equal(0, ops.PendingSaveCount);
        var files = await inner.ListChildrenNowAsync("");
        Assert.Contains(files, f => f.Path == "ts-only.txt");
        Assert.DoesNotContain(files, f => f.Path.StartsWith("ts-only (このPCで変更 ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A1_StopCoreAsync_flushes_pending_saves_before_cancelling_stop_token()
    {
        var (inner, _, _) = CreateLocalVault("a1-stop-flush");
        await using var backend = new InterceptingBackend(inner);
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;

        var failTransient = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (failTransient) throw new IOException("Offline during Cleanup.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var provider = new DokanUsbDriveProvider(backend, "v-a1-stop", "StopFlushVault");
        provider.Start();

        var ops = provider.OperationsForTestingInternal;
        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\saved-on-unmount.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\saved-on-unmount.txt", "last-chance-payload"u8.ToArray(), out _, 0, info));
        ops.Cleanup("\\saved-on-unmount.txt", info);
        ops.CloseFile("\\saved-on-unmount.txt", info);

        Assert.Equal(1, ops.PendingSaveCount);
        Assert.True(provider.IsTransferring);

        failTransient = false;
        await provider.StopAsync();

        using var ms = new MemoryStream();
        await inner.ReadFileAsync("saved-on-unmount.txt", ms);
        Assert.Equal("last-chance-payload", Encoding.UTF8.GetString(ms.ToArray()));
    }

    // ---------------------------------------------------------------- D1 & D3

    [Fact]
    public void D1_EnsureRamCapacityZeroingOld_zeroes_previous_backing_array_on_growth()
    {
        var secret = Encoding.UTF8.GetBytes("TOP-SECRET-PLAINTEXT-BUFFER-PAYLOAD-0123456789");
        var ms = new MemoryStream(64);
        ms.Write(secret, 0, secret.Length);
        Assert.True(ms.TryGetBuffer(out var oldSegment));
        var oldBackingArray = oldSegment.Array!;
        Assert.Contains(oldBackingArray, b => b != 0);

        using var grown = VaultDokanOperations.EnsureRamCapacityZeroingOldForTesting(ms, 8192);
        Assert.True(grown.Capacity >= 8192);
        Assert.Equal(secret, grown.ToArray());
        // Old backing array must be completely wiped to 0x00!
        Assert.All(oldBackingArray, b => Assert.Equal((byte)0, b));
    }

    [Fact]
    public async Task D3_MapError_returns_DiskFull_for_storageQuotaExceeded_and_Error_for_uploadLimitExceeded()
    {
        var (inner, _, _) = CreateLocalVault("d3-diskfull");
        await using var backend = new InterceptingBackend(inner);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "D3Test", cts.Token);

        backend.OnPutVersionEntryAsync = (_, _, _, _, _) =>
            throw new DriveLimitException("Storage quota exceeded", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");

        var quotaInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\q.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, quotaInfo));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\q.txt", "hello"u8.ToArray(), out _, 0, quotaInfo));
        Assert.Equal(DokanResult.DiskFull, ops.FlushFileBuffers("\\q.txt", quotaInfo));
        ops.Cleanup("\\q.txt", quotaInfo);
        ops.CloseFile("\\q.txt", quotaInfo);

        backend.OnPutVersionEntryAsync = (_, _, _, _, _) =>
            throw new DriveLimitException("750GB daily limit", TimeSpan.FromHours(1), HttpStatusCode.Forbidden, "uploadLimitExceeded");

        var dailyInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\d.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, dailyInfo));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\d.txt", "hello"u8.ToArray(), out _, 0, dailyInfo));
        Assert.Equal(DokanResult.Error, ops.FlushFileBuffers("\\d.txt", dailyInfo));
        ops.Cleanup("\\d.txt", dailyInfo);
        ops.CloseFile("\\d.txt", dailyInfo);
    }

    // ---------------------------------------------------------------- A2: WriteProtection for read-only shared vaults

    private sealed class CapabilitiesHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(respond(request));
    }

    [Fact]
    public async Task A2_DriveApi_CanEditFolderAsync_and_DokanUsbDriveProvider_WriteProtection()
    {
        var readOnlyApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"capabilities":{"canEdit":false,"canAddChildren":false}}""", Encoding.UTF8, "application/json")
            }));
        Assert.False(await readOnlyApi.CanEditFolderAsync("folder-ro", CancellationToken.None));

        var writableApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"capabilities":{"canEdit":true,"canAddChildren":true}}""", Encoding.UTF8, "application/json")
            }));
        Assert.True(await writableApi.CanEditFolderAsync("folder-rw", CancellationToken.None));

        var failingApi = new DriveApi(_ => Task.FromResult("tok"), new CapabilitiesHandler(_ =>
            new HttpResponseMessage(HttpStatusCode.InternalServerError)));
        Assert.True(await failingApi.CanEditFolderAsync("folder-err", CancellationToken.None));

        var (inner, _, _) = CreateLocalVault("a2-write-protect");
        await using var backend = new InterceptingBackend(inner) { OnCanWriteAsync = _ => Task.FromResult(false) };
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;

        using var provider = new DokanUsbDriveProvider(backend, "v-a2-ro", "SharedReadOnly");
        provider.Start();
        Assert.True((provider.EffectiveMountOptions & DokanOptions.WriteProtection) != 0);
        await provider.StopAsync();
    }

    // ---------------------------------------------------------------- A8: Live ancestor physical-node verification on delete

    private sealed class HookedStorage(IVaultStorage inner) : IVaultStorage
    {
        public Action<string>? BeforeDelete;

        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Forget(string path) => inner.Forget(path);
        public void Delete(string path) { BeforeDelete?.Invoke(path); inner.Delete(path); }
        public Task DeleteAsync(string path, CancellationToken ct = default) { BeforeDelete?.Invoke(path); return inner.DeleteAsync(path, ct); }
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task A8_planned_delete_aborts_immediately_when_ancestor_moves_after_first_file_deleted()
    {
        var (_, vault, _) = CreateLocalVault("a8-planned");
        using var _ = vault;
        await vault.EnsureDirectoryAsync("a/b/sub");
        await vault.WriteAsync("a/b/f1.txt", new MemoryStream("1"u8.ToArray()));
        await vault.WriteAsync("a/b/f2.txt", new MemoryStream("2"u8.ToArray()));
        await vault.WriteAsync("a/b/sub/f3.txt", new MemoryStream("3"u8.ToArray()));
        await vault.EnsureDirectoryAsync("safe");

        var plan = await vault.CollectFolderDeletePlanAsync("a/b");
        Assert.Equal(3, plan.Files.Count);

        // Delete 1st planned file normally.
        await vault.DeletePhysicalFileAsync(plan.Files[0]);

        // Move grandparent "a" out to "safe/a" immediately (no 2s cache reuse allowed!).
        await vault.MoveAsync("a", "safe/a");

        // Remaining planned files and subdirectories MUST refuse to trash moved items!
        for (var i = 1; i < plan.Files.Count; i++)
            await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(plan.Files[i]));
        foreach (var sub in plan.SubfoldersPostOrder)
            Assert.False(await vault.DeletePhysicalEmptyDirectoryAsync(sub));
        Assert.False(await vault.DeletePhysicalEmptyDirectoryAsync(plan.Root!));

        // Verify the remaining files survived intact at their new location!
        var remainingFiles = plan.Files.Skip(1).Select(f => "safe/" + f.Path).ToList();
        foreach (var movedPath in remainingFiles)
            Assert.NotNull(await vault.FindNowAsync(movedPath));
    }

    [Fact]
    public async Task A8_recursive_delete_stops_and_protects_remaining_files_when_ancestor_moves_mid_delete()
    {
        var folder = Path.Combine(_root, "a8-recursive");
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        var hooked = new HookedStorage(new LocalVaultStorage(folder));
        using var vault = new NativeVault(hooked, key);
        CryptographicOperations.ZeroMemory(key);

        await vault.EnsureDirectoryAsync("outer/target");
        await vault.WriteAsync("outer/target/one.txt", new MemoryStream("one"u8.ToArray()));
        await vault.WriteAsync("outer/target/two.txt", new MemoryStream("two"u8.ToArray()));
        await vault.WriteAsync("outer/target/three.txt", new MemoryStream("three"u8.ToArray()));
        await vault.EnsureDirectoryAsync("safe");

        var deletes = 0;
        var moved = false;
        hooked.BeforeDelete = _ =>
        {
            if (Interlocked.Increment(ref deletes) == 2 && !moved)
            {
                // Move outer -> safe/outer BEFORE 2nd file's delete completes? Wait: we want the move to happen
                // AFTER 1st file is deleted so 2nd file's pre-delete ancestor check catches it!
            }
        };
        // Trigger move immediately after the 1st delete completes by moving inside BeforeDelete on call 1?
        // Wait: BeforeDelete runs right before DeleteAsync(file1). To simulate moving AFTER file1 is deleted and
        // BEFORE file2 is deleted, we wrap via a second vault handle right after delete #1 finishes!
        hooked.BeforeDelete = null;
        var deletedNodes = 0;
        var moveDone = false;
        var outerNode = vault.DirectoryId("outer");
        Assert.NotNull(outerNode);
        // Move "outer" to "safe/outer" after 1st child file is deleted (via a separate NativeVault instance on same storage).
        var key2 = VaultKeys.UnlockWithPassword(folder, "password");
        using var mover = new NativeVault(new LocalVaultStorage(folder), key2);
        CryptographicOperations.ZeroMemory(key2);

        hooked.BeforeDelete = nodePath =>
        {
            if (!moveDone && Interlocked.Increment(ref deletedNodes) == 1)
            {
                // After file 1 is deleted, move outer -> safe/outer asynchronously? Do it synchronously right after file 1?
                // Wait: doing it BEFORE file 1 is deleted tests that even file 1 is caught if moved before its check,
                // whereas we want to verify DeleteDirectoryNodeRecursiveAsync's check before file 2!
                // Simply move right before file 1 is deleted? Wait: AreAncestorsIntactAsync runs BEFORE BeforeDelete.
                // So if we move during file 1's DeleteAsync, file 2's AreAncestorsIntactAsync will catch it and abort!
                moveDone = true;
                mover.Move("outer", "safe/outer");
            }
        };

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeleteAsync("outer/target"));

        // At least 2 of the 3 files (file 2 and file 3) MUST have survived inside safe/outer/target!
        var survived = await mover.ListAsync("safe/outer/target");
        Assert.True(survived.Count >= 2, $"Expected >= 2 surviving files after mid-delete move, got {survived.Count}");
    }

    [Fact]
    public async Task A8_single_file_delete_aborts_when_ancestor_moved_before_delete()
    {
        var folder = Path.Combine(_root, "a8-single");
        CryptomatorVaultCreator.Create(folder, "password");
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        using var vault = new NativeVault(new LocalVaultStorage(folder), key);
        using var mover = new NativeVault(new LocalVaultStorage(folder), key);
        CryptographicOperations.ZeroMemory(key);

        await vault.EnsureDirectoryAsync("dir/sub");
        await vault.WriteAsync("dir/sub/keep.txt", new MemoryStream("precious"u8.ToArray()));
        await vault.EnsureDirectoryAsync("escaped");

        var entry = await vault.FindNowAsync("dir/sub/keep.txt");
        Assert.NotNull(entry);
        Assert.NotNull(entry!.Version);

        // Hook right after DirectoryTable resolves "dir/sub" so "dir" is moved before DeleteVersionedNodeAsync runs!
        var moved = false;
        vault.BeforeDirectoryRegistration = () =>
        {
            if (!moved)
            {
                moved = true;
                mover.Move("dir", "escaped/dir");
            }
            return Task.CompletedTask;
        };

        // DeleteVersionedAsync (versioned single delete) must NOT trash escaped/dir/sub/keep.txt!
        await Assert.ThrowsAnyAsync<IOException>(() => vault.DeleteAsync("dir/sub/keep.txt", entry.Version, CancellationToken.None));
        Assert.NotNull(await mover.FindNowAsync("escaped/dir/sub/keep.txt"));

        // Also test unversioned DeleteAsync on another file!
        vault.BeforeDirectoryRegistration = null;
        await mover.EnsureDirectoryAsync("dir2/sub2");
        await mover.WriteAsync("dir2/sub2/keep2.txt", new MemoryStream("precious2"u8.ToArray()));
        var moved2 = false;
        vault.BeforeDirectoryRegistration = () =>
        {
            if (!moved2)
            {
                moved2 = true;
                mover.Move("dir2", "escaped/dir2");
            }
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<IOException>(() => vault.DeleteAsync("dir2/sub2/keep2.txt"));
        Assert.NotNull(await mover.FindNowAsync("escaped/dir2/sub2/keep2.txt"));
    }

    // ---------------------------------------------------------------- B4 & D2 & B1 integration on DokanUsbDriveProvider

    [Fact]
    public async Task B4_ReadFile_StorageFileChangedException_invalidates_parent_directory_cache()
    {
        var (inner, _, _) = CreateLocalVault("b4-read-invalidate");
        await inner.AddDirectoryAsync("docs");
        using (var ms = new MemoryStream("content-v1"u8.ToArray()))
            await inner.PutFileAsync("docs/a.txt", ms);

        await using var backend = new InterceptingBackend(inner);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "B4Test", cts.Token) { CacheTtlMs = 60_000 };

        // Populate directory cache for "docs".
        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\a.txt", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));
        var callsAfterOpen = ops.DirectoryListCalls;

        // Force StorageFileChangedException during ReadFile.
        backend.OnOpenReadAsync = (_, _, _, _) => throw new StorageFileChangedException("docs/a.txt");
        var buf = new byte[16];
        Assert.Equal(DokanResult.SharingViolation, ops.ReadFile("\\docs\\a.txt", buf, out _, 0, info));
        ops.Cleanup("\\docs\\a.txt", info);
        ops.CloseFile("\\docs\\a.txt", info);

        // Next lookup in "docs" must re-list "docs" because B4 invalidated its directory cache!
        var info2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\a.txt", DokanFileAccess.ReadAttributes, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info2));
        Assert.True(ops.DirectoryListCalls > callsAfterOpen, "Parent directory cache should have been invalidated on StorageFileChangedException.");
        ops.Cleanup("\\docs\\a.txt", info2);
        ops.CloseFile("\\docs\\a.txt", info2);
    }

    [Fact]
    public async Task B1_and_D2_RefreshTick_drops_idle_readahead_and_notifies_individually_up_to_16_dirs()
    {
        var (inner, _, _) = CreateLocalVault("b1-d2-tick");
        var droppedCalls = 0;
        IReadOnlyCollection<string>? nextChanged = ["a", "b", "c"];
        await using var backend = new InterceptingBackend(inner)
        {
            OnDropIdleReadAhead = () => Interlocked.Increment(ref droppedCalls),
            OnChangedDirectoriesAsync = _ => Task.FromResult<IReadOnlyCollection<string>?>(nextChanged)
        };

        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        var notifications = new List<string>();
        DokanUsbDriveProvider.DirectoryUpdatedNotificationForTesting.Value = path => notifications.Add(path);

        using var provider = new DokanUsbDriveProvider(backend, "v-b1-d2", "TickTest");
        provider.Start();
        var letter = provider.MountedLetter!.Value;

        // 3 changed dirs (<= 16) -> 3 individual notifications, and DropIdleReadAhead called.
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(1, droppedCalls);
        Assert.Equal(3, notifications.Count);
        Assert.Contains($"{letter}:\\a", notifications);
        Assert.Contains($"{letter}:\\b", notifications);
        Assert.Contains($"{letter}:\\c", notifications);

        // 17 changed dirs (> 16) -> single root notification.
        notifications.Clear();
        nextChanged = Enumerable.Range(0, 17).Select(i => $"d{i}").ToArray();
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(2, droppedCalls);
        Assert.Single(notifications);
        Assert.Equal($"{letter}:\\", notifications[0]);

        // Even when ChangedDirectoriesAsync throws, DropIdleReadAhead was still called!
        backend.OnChangedDirectoriesAsync = _ => throw new IOException("Simulated feed failure");
        await provider.RunRefreshTickAsync(CancellationToken.None);
        Assert.Equal(3, droppedCalls);

        await provider.StopAsync();
    }

    // ---------------------------------------------------------------- D10, D8, B9: CloudFilesProvider

    private sealed class ScriptedCloudBackend : IVaultBackend
    {
        public Func<string, CancellationToken, Task<IReadOnlyList<VaultEntry>>>? OnListChildren;
        public Func<string, CancellationToken, Task>? OnAddDirectory;
        public VaultIndex Index { get; } = new();

        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) =>
            OnListChildren is not null ? OnListChildren(directory, ct) : Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => Task.CompletedTask;
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => Task.FromResult(0);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => Task.CompletedTask;
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) =>
            OnAddDirectory is not null ? OnAddDirectory(vaultPath, ct) : Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => Task.FromResult(true);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => Task.FromResult<VaultEntry?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task D10_AddLocalDirectoryAsync_sets_rescan_flag_when_vault_directory_creation_fails()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d10-sync")).FullName;
        var movedDir = Directory.CreateDirectory(Path.Combine(syncRoot, "moved-folder")).FullName;
        File.WriteAllText(Path.Combine(movedDir, "child.txt"), "unsent");

        await using var backend = new ScriptedCloudBackend
        {
            OnAddDirectory = (_, _) => throw new IOException("Temporary network error")
        };
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-d10",
            BaselineFile = Path.Combine(_root, "d10.sync"),
            SyncStateFlushDelay = TimeSpan.Zero
        };

        Assert.False(provider.RescanChangesPendingForTesting);
        await Assert.ThrowsAsync<IOException>(() => provider.AddLocalDirectoryForTestingAsync(movedDir));
        Assert.True(provider.RescanChangesPendingForTesting);
    }

    [Fact]
    public async Task D8_Error363_0x8007016B_is_not_added_to_failed_directories_while_other_errors_are()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d8-sync")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "err363"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "otherErr"));

        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = (dir, _) => dir switch
            {
                "err363" => throw new IOException("Cloud file unsuccessful", unchecked((int)0x8007016B)),
                "otherErr" => throw new IOException("Generic transient I/O error"),
                _ => Task.FromResult<IReadOnlyList<VaultEntry>>([])
            }
        };
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-d8",
            BaselineFile = Path.Combine(_root, "d8.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangedDirectories = _ => Task.FromResult<IReadOnlyCollection<string>?>(null)
        };

        Assert.True(await provider.FirstRefreshAsync());
        var failed = provider.FailedDirectoriesForTesting;
        Assert.DoesNotContain("err363", failed, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("otherErr", failed, StringComparer.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task B9_long_refresh_round_prioritizes_changed_folder_once_prevents_loop_and_resets_on_null()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "b9-sync")).FullName;
        foreach (var name in new[] { "a", "b", "c", "d", "e" })
            Directory.CreateDirectory(Path.Combine(syncRoot, name));

        var visitOrder = new List<string>();
        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = async (dir, ct) =>
            {
                visitOrder.Add(dir);
                await Task.Delay(15, ct);
                return [];
            }
        };

        var feedCalls = 0;
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-b9",
            BaselineFile = Path.Combine(_root, "b9.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangesInterval = TimeSpan.FromMilliseconds(10),
            ChangedDirectories = _ =>
            {
                var call = Interlocked.Increment(ref feedCalls);
                return call switch
                {
                    1 => Task.FromResult<IReadOnlyCollection<string>?>(null), // initial full look: queue is ["", "a", "b", "c", "d", "e"]
                    2 => Task.FromResult<IReadOnlyCollection<string>?>(["e"]), // after "": prioritize "e" ahead of a,b,c,d
                    3 => Task.FromResult<IReadOnlyCollection<string>?>([]) ,   // after "e": let "a" run normally
                    4 => Task.FromResult<IReadOnlyCollection<string>?>(["a"]), // after "a": re-prioritize already-passed "a" once
                    5 => Task.FromResult<IReadOnlyCollection<string>?>(["a"]), // after 2nd "a": repeated "a" -> MUST NOT loop, defer to _failedDirectories!
                    6 => Task.FromResult<IReadOnlyCollection<string>?>(null), // feed reset -> reset _lastFullLookUtc to null
                    _ => Task.FromResult<IReadOnlyCollection<string>?>([])
                };
            }
        };

        Assert.True(await provider.FirstRefreshAsync());

        // "e" must have been prioritized ahead of "c" and "d".
        var idxE = visitOrder.IndexOf("e");
        var idxC = visitOrder.IndexOf("c");
        Assert.True(idxE >= 0 && idxC >= 0 && idxE < idxC, $"Expected 'e' before 'c', order was: [{string.Join(", ", visitOrder)}]");

        // "a" was visited initially + prioritized at most ONCE (total 2 visits), never an infinite loop!
        Assert.Equal(2, visitOrder.Count(d => d == "a"));
        Assert.Contains("a", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

        // Mid-round null feed reset _lastFullLookUtc to null.
        Assert.Null(provider.LastFullLookUtcForTesting);
    }

    // ---------------------------------------------------------------- Audit fix regressions (Items 1, 2, 4, 5, 9)

    [Fact]
    public async Task A1_pending_retry_sending_race_with_same_path_commit_does_not_create_all_zero_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-sending-race");
        await using var backend = new InterceptingBackend(inner);
        var payload = Encoding.UTF8.GetBytes("NON-ZERO-PLAINTEXT-MUST-NOT-BE-ZEROED-IN-FLIGHT-0123456789");

        var failInitial = true;
        var blockRetryPut = false;
        var retryEnteredPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRetryPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var observedRetryBytes = Array.Empty<byte>();

        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            if (failInitial)
                throw new IOException("Initial transient network outage.");
            if (blockRetryPut && path.Equals("race.txt", StringComparison.OrdinalIgnoreCase))
            {
                blockRetryPut = false;
                retryEnteredPut.TrySetResult();
                await releaseRetryPut.Task.WaitAsync(ct);
                // Read stream AFTER concurrent commit ran ReconcilePendingSavesAfterCommit -> buffer MUST NOT be zeroed while Sending == true!
                using var copy = new MemoryStream();
                await stream.CopyToAsync(copy, ct);
                observedRetryBytes = copy.ToArray();
                throw new StorageConflictException(path, "Concurrent commit already landed.");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1SendingRace", cts.Token);

        // 1. Initial save fails transiently -> queued in RAM.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\race.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\race.txt", payload, out _, 0, h1));
        ops.Cleanup("\\race.txt", h1);
        ops.CloseFile("\\race.txt", h1);
        Assert.Equal(1, ops.PendingSaveCount);

        var queuedBuffers = ops.SnapshotPendingSaveBuffersForTesting();
        Assert.Single(queuedBuffers);
        Assert.Equal(payload, queuedBuffers[0]);

        // 2. Start FlushPendingSavesAsync and pause it mid-PutVersionEntryAsync.
        failInitial = false;
        blockRetryPut = true;
        var flushTask = Task.Run(() => ops.FlushPendingSavesAsync(cts.Token));
        await retryEnteredPut.Task.WaitAsync(TimeSpan.FromSeconds(5));

        // 3. While FlushPendingSavesAsync is in-flight, another handle saves the EXACT same payload to race.txt and succeeds!
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\race.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\race.txt", payload, out _, 0, h2));
        ops.Cleanup("\\race.txt", h2);
        ops.CloseFile("\\race.txt", h2);

        // Pending entry was removed from queue, but its plaintext MUST NOT have been zeroed while Sending == true!
        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(payload, queuedBuffers[0]);

        // 4. Release the blocked PutVersionEntryAsync -> throws StorageConflictException -> MUST NOT create an all-zero conflict copy, and MUST zero in finally!
        releaseRetryPut.TrySetResult();
        await flushTask.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Equal(payload, observedRetryBytes);
        Assert.All(queuedBuffers[0], b => Assert.Equal((byte)0, b));

        var children = await inner.ListChildrenNowAsync("");
        var onlyFile = Assert.Single(children);
        Assert.Equal("race.txt", onlyFile.Path);
        using var verifyMs = new MemoryStream();
        await inner.ReadFileAsync("race.txt", verifyMs);
        Assert.Equal(payload, verifyMs.ToArray());
    }

    [Fact]
    public async Task A1_StopAsync_with_unflushed_offline_pending_save_records_activity_notifies_and_zeroes_plaintext()
    {
        var (inner, _, folder) = CreateLocalVault("a1-stop-offline-notify");
        await using var backend = new InterceptingBackend(inner)
        {
            OnPutVersionEntryAsync = (_, _, _, _, _) => throw new IOException("Still offline during unmount.")
        };

        var vaultId = "v-a1-offline-stop-" + Guid.NewGuid().ToString("N")[..8];
        var profile = new VaultProfile
        {
            Id = vaultId,
            Name = "OfflineStopVault",
            EncryptedFolder = folder,
            SyncFolder = Path.Combine(_root, "sync-" + vaultId)
        };
        var rawKey = VaultKeys.UnlockWithPassword(folder, "password");
        NativeUnlock.Unlock(profile, rawKey, remember: false);
        CryptographicOperations.ZeroMemory(rawKey);

        var notifications = new List<(string Title, string Message)>();
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));

        try
        {
            var provider = new DokanUsbDriveProvider(backend, vaultId, "OfflineStopVault");
            provider.Start();

            var ops = provider.OperationsForTestingInternal;
            var secret = Encoding.UTF8.GetBytes("UNSAVED-OFFLINE-SECRET-DATA-9876543210");
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\offline.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\offline.txt", secret, out _, 0, info));
            ops.Cleanup("\\offline.txt", info);
            ops.CloseFile("\\offline.txt", info);

            Assert.Equal(1, ops.PendingSaveCount);
            Assert.Empty(notifications);
            var buffers = ops.SnapshotPendingSaveBuffersForTesting();
            Assert.Single(buffers);
            Assert.Equal(secret, buffers[0]);

            // Stop while still offline -> final flush still fails -> DrainAndDisposeCoreAsync MUST log ActivityKind.Failed, notify user, AND wipe RAM!
            await provider.StopAsync();

            Assert.Single(notifications);
            var failedRecord = Assert.Single(ActivityLog.Shared.Snapshot(), r => r.VaultId == vaultId && r.Kind == ActivityKind.Failed && r.Path == "offline.txt");
            Assert.Contains("Still offline", failedRecord.ErrorMessage);
            Assert.All(buffers[0], b => Assert.Equal((byte)0, b));
        }
        finally
        {
            NativeUnlock.Forget(profile);
            ActivityLog.Shared.Purge(vaultId);
        }
    }

    [Fact]
    public async Task A1_offline_sequential_saves_v1_then_v2_keeps_latest_v2_at_original_path_and_v1_as_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-v1-v2-order");
        await using var backend = new InterceptingBackend(inner);

        var offline = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (offline) throw new HttpRequestException("Offline.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1Order", cts.Token);

        // 1. Offline save v1.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.txt", "version-1-older"u8.ToArray(), out _, 0, h1));
        ops.Cleanup("\\draft.txt", h1);
        ops.CloseFile("\\draft.txt", h1);

        // 2. Offline save v2 to the exact same path.
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.txt", "version-2-latest"u8.ToArray(), out _, 0, h2));
        ops.Cleanup("\\draft.txt", h2);
        ops.CloseFile("\\draft.txt", h2);

        Assert.Equal(2, ops.PendingSaveCount);

        // 3. Network recovers -> latest v2 MUST take "draft.txt", older v1 MUST become the conflict copy!
        offline = false;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "draft.txt");
        Assert.StartsWith("draft (このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("draft.txt", origMs);
        Assert.Equal("version-2-latest", Encoding.UTF8.GetString(origMs.ToArray()));

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal("version-1-older", Encoding.UTF8.GetString(conflictMs.ToArray()));
    }

    [Fact]
    public async Task A1_lost_response_on_FlushFileBuffers_then_Cleanup_conflict_dedups_via_R3_117_without_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-flush-lost-resp-conflict");
        await using var backend = new InterceptingBackend(inner);
        using (var seed = new MemoryStream("v1-initial"u8.ToArray()))
            await inner.PutFileAsync("memo.txt", seed);

        var updatedPayload = "v2-persisted-despite-lost-response"u8.ToArray();
        var putAttempt = 0;
        backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
        {
            var attempt = Interlocked.Increment(ref putAttempt);
            if (attempt == 1)
            {
                // FlushFileBuffers PUT actually persists on the server, then loses the HTTP response!
                await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
                throw new IOException("Connection reset after server committed v2.");
            }
            if (attempt == 2)
            {
                // Subsequent Cleanup retries with stale expected version -> server rejects with StorageConflictException!
                throw new StorageConflictException(path, "Version already advanced by lost-response PUT.");
            }
            return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "A1FlushLostResp", cts.Token);

        var info = new FakeFileInfo();
        Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\memo.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, info));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\memo.txt", updatedPayload, out _, 0, info));
        Assert.NotEqual(DokanResult.Success, ops.FlushFileBuffers("\\memo.txt", info));

        // Cleanup hits StorageConflictException -> unified pending queue + FlushPendingSavesAsync runs R3-117 SHA-256 check -> zero conflict copy!
        ops.Cleanup("\\memo.txt", info);
        ops.CloseFile("\\memo.txt", info);

        Assert.Equal(0, ops.PendingSaveCount);
        Assert.Equal(2, backend.PutCalls); // No 3rd PUT for a redundant conflict copy!

        var children = await inner.ListChildrenNowAsync("");
        var single = Assert.Single(children);
        Assert.Equal("memo.txt", single.Path);
        using var ms = new MemoryStream();
        await inner.ReadFileAsync("memo.txt", ms);
        Assert.Equal(updatedPayload, ms.ToArray());
    }

    [Fact]
    public async Task B9_partial_refresh_round_exceeding_ChangesInterval_queues_out_of_queue_descendants_for_next_round()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "b9-partial-descendants")).FullName;
        Directory.CreateDirectory(Path.Combine(syncRoot, "A", "sub"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "B", "sub1"));
        Directory.CreateDirectory(Path.Combine(syncRoot, "B", "sub2"));

        var visitedRound2 = new List<string>();
        var visitedRound3 = new List<string>();
        var currentRound = 1;

        await using var backend = new ScriptedCloudBackend
        {
            OnListChildren = async (dir, ct) =>
            {
                if (currentRound == 2)
                {
                    visitedRound2.Add(dir);
                    await Task.Delay(15, ct);
                }
                else if (currentRound == 3)
                {
                    visitedRound3.Add(dir);
                }
                return [];
            }
        };

        var feedCalls = 0;
        using var provider = new CloudFilesProvider(syncRoot, backend)
        {
            VaultId = "v-b9-partial",
            BaselineFile = Path.Combine(_root, "b9-partial.sync"),
            SyncStateFlushDelay = TimeSpan.Zero,
            ChangesInterval = TimeSpan.FromMilliseconds(10),
            ChangedDirectories = _ =>
            {
                var call = Interlocked.Increment(ref feedCalls);
                return call switch
                {
                    1 => Task.FromResult<IReadOnlyCollection<string>?>(null),  // Round 1: initial full look populates _knownDirectories & sets _lastFullLookUtc
                    2 => Task.FromResult<IReadOnlyCollection<string>?>(["B"]), // Round 2 (everything == false): queue is ["B", "B/sub1", "B/sub2"]
                    3 => Task.FromResult<IReadOnlyCollection<string>?>(["A"]), // Mid-round 2 poll: "A" changed while "A/sub" was neither in queue nor processed!
                    _ => Task.FromResult<IReadOnlyCollection<string>?>([])
                };
            }
        };

        // Round 1: initial full look.
        Assert.True(await provider.FirstRefreshAsync());
        Assert.NotNull(provider.LastFullLookUtcForTesting);

        // Round 2: partial refresh (everything == false) exceeds ChangesInterval; mid-round change arrives for "A".
        currentRound = 2;
        Assert.True(await provider.RefreshRoundAsync());

        Assert.Contains("A", visitedRound2, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("A/sub", provider.FailedDirectoriesForTesting, StringComparer.OrdinalIgnoreCase);

        // Round 3: "A/sub" queued in _failedDirectories MUST be reconciled on the next round!
        currentRound = 3;
        Assert.True(await provider.RefreshRoundAsync());
        Assert.Contains("A/sub", visitedRound3, StringComparer.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- Convergence Round 2 fixes

    [Fact]
    public async Task A1_offline_sequential_saves_A_B_A_keeps_latest_A_at_original_path_and_B_as_sole_conflict_copy()
    {
        var (inner, _, _) = CreateLocalVault("a1-a-b-a-order");
        await using var backend = new InterceptingBackend(inner);

        var offline = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (offline) throw new HttpRequestException("Offline.");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        var payloadA = "content-A-latest-reverted"u8.ToArray();
        var payloadB = "content-B-intermediate"u8.ToArray();

        using var cts = new CancellationTokenSource();
        // Exact cap for A + B: retiring old A must reclaim its bytes so A -> B -> A fits within MaxPendingSaveBytes.
        using var ops = new VaultDokanOperations(backend, "A1ABA", cts.Token)
        {
            MaxPendingSaveBytes = payloadA.Length + payloadB.Length
        };

        // 1. Offline save A.
        var h1 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadA, out _, 0, h1));
        ops.Cleanup("\\cycle.txt", h1);
        ops.CloseFile("\\cycle.txt", h1);
        var initialABuffer = Assert.Single(ops.SnapshotPendingSaveBuffersForTesting());

        // 2. Offline save B (marks old A as ConflictCopyOnly).
        var h2 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h2));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadB, out _, 0, h2));
        ops.Cleanup("\\cycle.txt", h2);
        ops.CloseFile("\\cycle.txt", h2);
        Assert.Equal(2, ops.PendingSaveCount);

        // 3. Offline revert & save A again -> must retire & zero old A, mark B as ConflictCopyOnly, and enqueue latest A!
        var h3 = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\cycle.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h3));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\cycle.txt", payloadA, out _, 0, h3));
        ops.Cleanup("\\cycle.txt", h3);
        ops.CloseFile("\\cycle.txt", h3);

        Assert.Equal(2, ops.PendingSaveCount);
        Assert.Equal(payloadA.Length + payloadB.Length, ops.PendingSaveBytes);
        Assert.All(initialABuffer, b => Assert.Equal((byte)0, b));

        // 4. Network recovers -> original path MUST hold A, sole conflict copy MUST hold B, no redundant A conflict copy!
        offline = false;
        await ops.FlushPendingSavesAsync(cts.Token);
        Assert.Equal(0, ops.PendingSaveCount);

        var children = await inner.ListChildrenNowAsync("");
        Assert.Equal(2, children.Count);
        var conflict = Assert.Single(children, c => c.Path != "cycle.txt");
        Assert.StartsWith("cycle (このPCで変更 ", conflict.Path);

        using var origMs = new MemoryStream();
        await inner.ReadFileAsync("cycle.txt", origMs);
        Assert.Equal(payloadA, origMs.ToArray());

        using var conflictMs = new MemoryStream();
        await inner.ReadFileAsync(conflict.Path, conflictMs);
        Assert.Equal(payloadB, conflictMs.ToArray());
    }

    [Fact]
    public async Task A1_idle_pending_save_does_not_block_sleep_or_FindFileInUse_respects_DriveLimit_backoff_and_defers_for_write_open_handle()
    {
        var (inner, _, _) = CreateLocalVault("a1-idle-backoff-busy");
        await using var backend = new InterceptingBackend(inner);
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (_, _) => { };

        using (var seed = new MemoryStream("seed-v0"u8.ToArray()))
            await inner.PutFileAsync("limited.txt", seed);

        var vaultId = "v-a1-idle-" + Guid.NewGuid().ToString("N")[..8];
        var throwQuotaLimit = true;
        backend.OnPutVersionEntryAsync = (path, stream, expected, modified, ct) =>
        {
            if (throwQuotaLimit)
                throw new DriveLimitException("Quota exceeded", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");
            return inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
        };

        using var provider = new DokanUsbDriveProvider(backend, vaultId, "IdleBackoffVault");
        provider.Start();
        var ops = provider.OperationsForTestingInternal;

        try
        {
            // 1. Save fails with DriveLimitException -> queued in RAM, idle.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\limited.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, h1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\limited.txt", "quota-pending"u8.ToArray(), out _, 0, h1));
            ops.Cleanup("\\limited.txt", h1);
            ops.CloseFile("\\limited.txt", h1);

            Assert.Equal(1, ops.PendingSaveCount);
            // Idle pending save MUST NOT report active data movement (sleep guard) or file-in-use (lock guard),
            // while IsTransferring / AnyTransferring remain true (shutdown / delete / rename guard).
            Assert.False(ops.HasActiveWrites);
            Assert.False(provider.IsActivelyMovingData);
            Assert.False(DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId));
            Assert.False(DokanUsbDriveProvider.AnyActivelyMovingData);
            Assert.Null(ops.FindFileInUse(provider.MountedLetter, "limited.txt"));
            Assert.Null(DokanUsbDriveProvider.FindFileInUse(vaultId, "limited.txt"));
            Assert.True(provider.IsTransferring);
            Assert.True(DokanUsbDriveProvider.IsVaultTransferring(vaultId));
            Assert.True(DokanUsbDriveProvider.AnyTransferring);

            // 2. Periodic flush (respectBackoff: true) before WaitBeforeRetry elapses MUST skip without hitting Drive API.
            var putsBeforeBackoffFlush = backend.PutCalls;
            var currentBeforeBackoffFlush = backend.CurrentFileCalls;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: true);
            Assert.Equal(putsBeforeBackoffFlush, backend.PutCalls);
            Assert.Equal(currentBeforeBackoffFlush, backend.CurrentFileCalls);
            Assert.Equal(1, ops.PendingSaveCount);

            // 3. Open an existing file for write BEFORE its first WriteFile (dirty == false, not in _activeWrites) ->
            //    IsPendingTargetBusy MUST still defer flush even with respectBackoff: false!
            throwQuotaLimit = false;
            var openWriteInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\limited.txt", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, openWriteInfo));
            Assert.False(ops.HasActiveWrites);
            var putsWhileWriteOpen = backend.PutCalls;
            var currentWhileWriteOpen = backend.CurrentFileCalls;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            Assert.Equal(putsWhileWriteOpen, backend.PutCalls);
            Assert.Equal(currentWhileWriteOpen, backend.CurrentFileCalls);
            Assert.Equal(1, ops.PendingSaveCount);

            // Close the un-written handle without writing.
            ops.Cleanup("\\limited.txt", openWriteInfo);
            ops.CloseFile("\\limited.txt", openWriteInfo);

            // 4. Now flush with respectBackoff: false (e.g. final unmount flush) -> actively moves data and commits cleanly.
            var enteredPut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var releasePut = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            backend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
            {
                enteredPut.TrySetResult();
                await releasePut.Task.WaitAsync(ct);
                return await inner.PutVersionEntryAsync(path, stream, expected, modified, ct);
            };

            var flushTask = Task.Run(() => ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false));
            await enteredPut.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.True(provider.IsActivelyMovingData);
            Assert.True(DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId));
            Assert.True(DokanUsbDriveProvider.AnyActivelyMovingData);

            releasePut.TrySetResult();
            await flushTask.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.Equal(0, ops.PendingSaveCount);
            Assert.False(provider.IsActivelyMovingData);
            Assert.False(provider.IsTransferring);
            using var verifyMs = new MemoryStream();
            await inner.ReadFileAsync("limited.txt", verifyMs);
            Assert.Equal("quota-pending", Encoding.UTF8.GetString(verifyMs.ToArray()));
        }
        finally
        {
            await provider.StopAsync();
        }
    }
}
