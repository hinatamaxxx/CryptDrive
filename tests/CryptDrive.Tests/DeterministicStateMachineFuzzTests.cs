using System.Net;
using System.Security.Cryptography;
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
/// Deterministic state-machine fuzzer with shadow oracle invariants covering real
/// <see cref="DokanUsbDriveProvider"/> (<see cref="VaultDokanOperations"/>), <see cref="NativeVault"/>,
/// <see cref="NativeVaultBackend"/>, <see cref="DriveVaultStorage"/>, and <see cref="MemoryDrive"/>.
/// Default run executes 100 seeds × 30 steps (3,000 transitions); set <c>AIFACTORY_FUZZ_SEEDS</c>
/// (e.g. <c>1000</c>) to scale deterministically.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class DeterministicStateMachineFuzzTests : IDisposable
{
    private const int DefaultSeedCount = 100;
    private const int DefaultStepsPerSeed = 30;

    private static readonly string[] FileSlots =
    [
        "alpha.bin",
        "beta.txt",
        "sub/gamma.bin",
        "sub/delta.txt"
    ];

    private enum FaultMode
    {
        None,
        TransientIo,
        RateLimit403,
        QuotaExceeded,
        Permission403,
        DropResponseAfterServerCommit
    }

    private sealed record PayloadSpec(string Label, byte[] Bytes, string Sha256Hex);

    private sealed class PendingOracleEntry(string slot, PayloadSpec payload, int notifyBefore, int activityFailBefore)
    {
        public string Slot { get; } = slot;
        public PayloadSpec Payload { get; } = payload;
        public int NotifyCountBefore { get; } = notifyBefore;
        public int ActivityFailCountBefore { get; } = activityFailBefore;
    }

    private sealed class SlotOracleState
    {
        public PayloadSpec? LastCommittedLocalPayload;
        public PayloadSpec? PreviousLocalPayload;
        public bool HadExternalRemoteConflict;
        public bool HadUnreconciledDroppedResponse;
        public bool LatestWriteNotPersistedAtEnd;
        public int LatestWriteNotifyBefore;
        public int LatestWriteActivityFailBefore;
        public readonly Dictionary<string, PendingOracleEntry> TrackedPendingByHash = new(StringComparer.Ordinal);
    }

    private readonly string _root = Path.Combine(TestIsolation.Root, "det-fuzz-" + Guid.NewGuid().ToString("N")[..8]);
    private readonly string _templateVaultFolder;
    private readonly byte[] _templateKey;

    public DeterministicStateMachineFuzzTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
        // Create one real Cryptomator vault once per test class so NativeUnlock.Unlock succeeds in <0.1ms per seed (no per-seed scrypt).
        _templateVaultFolder = Path.Combine(_root, "template-vault");
        CryptomatorVaultCreator.Create(_templateVaultFolder, "fuzz-password");
        _templateKey = VaultKeys.UnlockWithPassword(_templateVaultFolder, "fuzz-password");
    }

    public void Dispose()
    {
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = false;
        DokanUsbDriveProvider.MountDriveForTesting.Value = null;
        DokanUsbDriveProvider.DirectoryUpdatedNotificationForTesting.Value = null;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        CryptographicOperations.ZeroMemory(_templateKey);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class FakeFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => 4242;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private sealed class FaultInjectingBackend(IVaultBackend inner) : IVaultBackend
    {
        public volatile FaultMode Mode = FaultMode.None;
        public Func<string, Stream, VaultEntry?, DateTime?, CancellationToken, Task<VaultEntry?>>? OnPutVersionEntryAsync;
        public Func<string, CancellationToken, Task<VaultEntry?>>? OnCurrentFileAsync;
        public Func<string, long, string?, CancellationToken, Task<VaultReadHandle>>? OnOpenReadAsync;

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) =>
            OnOpenReadAsync is not null
                ? OnOpenReadAsync(vaultPath, expectedSize, expectedVersion, ct)
                : inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => inner.PutFileAsync(vaultPath, plaintext, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);

        public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default)
        {
            if (OnPutVersionEntryAsync is not null)
                return await OnPutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);

            switch (Mode)
            {
                case FaultMode.None:
                    return await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
                case FaultMode.TransientIo:
                    throw new IOException("Fuzz injected TransientIo (503/network drop).");
                case FaultMode.RateLimit403:
                    throw new DriveApiException("Fuzz injected 403 rateLimitExceeded.", HttpStatusCode.Forbidden, "rateLimitExceeded");
                case FaultMode.QuotaExceeded:
                    throw new DriveLimitException("Fuzz injected 403 storageQuotaExceeded.", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded");
                case FaultMode.Permission403:
                    throw new UnauthorizedAccessException("Fuzz injected 403 permission denied.");
                case FaultMode.DropResponseAfterServerCommit:
                    await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
                    throw new IOException("Fuzz injected DropResponseAfterServerCommit (R3-117).");
                default:
                    return await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
            }
        }

        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken ct = default) =>
            inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, null, ct);

        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken ct = default)
        {
            if (Mode == FaultMode.TransientIo)
                throw new IOException("Fuzz injected TransientIo during SetModifiedTimeAsync.");
            return inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct);
        }

        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
        public Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);

        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) =>
            OnCurrentFileAsync is not null
                ? OnCurrentFileAsync(vaultPath, ct)
                : inner.CurrentFileAsync(vaultPath, ct);

        public Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
        public void DropIdleReadAhead() => inner.DropIdleReadAhead();
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken ct = default) => inner.ChangedDirectoriesAsync(ct);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class HookedVaultStorage(IVaultStorage inner) : IVaultStorage
    {
        public Func<string, Task>? BeforeDeleteAsync;

        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) => inner.DirectoryExistsAsync(path, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Forget(string path) => inner.Forget(path);
        public void Delete(string path) => inner.Delete(path);
        public async Task DeleteAsync(string path, CancellationToken ct = default)
        {
            if (BeforeDeleteAsync is { } hook) await hook(path).ConfigureAwait(false);
            await inner.DeleteAsync(path, ct).ConfigureAwait(false);
        }
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
        public void Dispose() => inner.Dispose();
    }

    // ================================================================= Public Tests

    [Fact]
    public async Task Fuzz_100Seeds_30Steps_AllOracleInvariantsHold()
    {
        var seedCount = DefaultSeedCount;
        if (Environment.GetEnvironmentVariable("AIFACTORY_FUZZ_SEEDS") is { Length: > 0 } raw
            && int.TryParse(raw, out var parsed)
            && parsed > 0)
        {
            seedCount = parsed;
        }

        for (var seed = 1; seed <= seedCount; seed++)
        {
            await RunSingleSeedAsync(seed, DefaultStepsPerSeed);
        }
    }

    [Fact]
    public async Task ConcurrentFlushAndSamePathWrite_InterleaveFuzz_PreservesAllInvariants()
    {
        // 24 deterministic seeds covering all 3 flush pause points (CurrentFile / OpenRead / PutVersionEntry)
        // × 4 concurrent same-path write scenarios (identical payload / different payload / transient failure / A->B->A).
        for (var seed = 1; seed <= 24; seed++)
        {
            await RunConcurrentInterleaveSeedAsync(seed);
        }
    }

    [Fact]
    public async Task FolderDeleteWithConcurrentMoveOut_AllDepthsAndModes_ProtectsPhysicalAncestors()
    {
        for (var seed = 1; seed <= 20; seed++)
        {
            var rng = new Random(seed * 9973 + 17);
            var key = DeterministicKey(rng);
            var drive = new SimDrive();
            InitializeVaultInMemory(drive, key, $"delonly-{seed}");
            var trace = new List<string>();
            await ExecuteFolderDeleteWithConcurrentMoveOutAsync(seed, 0, rng, drive, key, trace);
            AssertAllZeroKeyCannotDecryptAnyCiphertext(seed, 0, drive, trace);
        }
    }

    // ================================================================= Core Single-Seed Runner (100% Deterministic)

    internal async Task RunSingleSeedAsync(int seed, int steps = DefaultStepsPerSeed)
    {
        var rng = new Random(seed);
        var key = DeterministicKey(rng);
        var drive = new SimDrive();
        var vaultId = $"fuzz-s{seed}";
        var trace = new List<string>(steps + 4);

        InitializeVaultInMemory(drive, key, $"init-s{seed}");

        var payloadPool = BuildPayloadPool(seed, rng);
        var knownPayloadHashes = new HashSet<string>(payloadPool.Select(p => p.Sha256Hex), StringComparer.Ordinal);
        var allObservedPendingBuffers = new List<byte[]>();

        var notifications = new List<(string Title, string Message)>();
        var capturedFailedActivities = new Dictionary<string, ActivityRecord>(StringComparer.Ordinal);
        void OnActivityChanged()
        {
            foreach (var rec in ActivityLog.Shared.Snapshot())
            {
                if (rec.VaultId == vaultId && rec.Kind == ActivityKind.Failed)
                {
                    lock (capturedFailedActivities) capturedFailedActivities[rec.Id] = rec;
                }
            }
        }

        var profile = new VaultProfile
        {
            Id = vaultId,
            Name = $"FuzzVault{seed}",
            EncryptedFolder = _templateVaultFolder,
            SyncFolder = Path.Combine(_root, "sync-" + vaultId)
        };
        NativeUnlock.Unlock(profile, _templateKey, remember: false);
        ActivityLog.Shared.Changed += OnActivityChanged;

        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) =>
        {
            lock (notifications) notifications.Add((t, m));
        };

        var localStorage = CreateDriveStorage(drive, $"s{seed}-local");
        var localVault = new NativeVault(localStorage, key.ToArray());
        var innerBackend = new NativeVaultBackend(localVault);
        var faultBackend = new FaultInjectingBackend(innerBackend);

        using (var setupRemote = new NativeVault(CreateDriveStorage(drive, $"s{seed}-setup"), key.ToArray()))
            await setupRemote.EnsureDirectoryAsync("sub");
        var subExistsOnRemote = true;

        var provider = new DokanUsbDriveProvider(faultBackend, vaultId, $"FuzzVault{seed}");
        var slotStates = FileSlots.ToDictionary(s => s, _ => new SlotOracleState(), StringComparer.OrdinalIgnoreCase);
        var idleHandles = new Dictionary<string, FakeFileInfo>(StringComparer.OrdinalIgnoreCase);

        try
        {
            provider.Start();
            var ops = provider.OperationsForTestingInternal;
            // Ensure local ops sees "sub" before faults start.
            await innerBackend.ListChildrenNowAsync("");

            for (var step = 0; step < steps; step++)
            {
                var roll = rng.Next(100);
                // Weighted state-space selection: high frequency of writes on 4 slots (including A->B->A reuse),
                // fault mode switching, flush ticks, idle handles, remote edits/trash, and folder delete move-out.
                if (roll < 30)
                {
                    var slot = FileSlots[rng.Next(FileSlots.Length)];
                    var payload = PickWeightedPayload(seed, step, slot, slotStates[slot], payloadPool, knownPayloadHashes, rng);
                    await ExecuteWriteCommandAsync(
                        seed, step, ops, drive, key, slot, payload, withSetFileTime: false,
                        faultBackend, slotStates[slot], notifications, capturedFailedActivities, allObservedPendingBuffers, trace);
                }
                else if (roll < 46)
                {
                    var slot = FileSlots[rng.Next(FileSlots.Length)];
                    var payload = PickWeightedPayload(seed, step, slot, slotStates[slot], payloadPool, knownPayloadHashes, rng);
                    await ExecuteWriteCommandAsync(
                        seed, step, ops, drive, key, slot, payload, withSetFileTime: true,
                        faultBackend, slotStates[slot], notifications, capturedFailedActivities, allObservedPendingBuffers, trace);
                }
                else if (roll < 64)
                {
                    var modes = Enum.GetValues<FaultMode>();
                    // Bias toward FaultMode.None (35%) and DropResponseAfterServerCommit (18%) alongside the other 4 modes.
                    var modeRoll = rng.Next(100);
                    var nextMode = modeRoll < 35 ? FaultMode.None
                        : modeRoll < 53 ? FaultMode.DropResponseAfterServerCommit
                        : modeRoll < 67 ? FaultMode.TransientIo
                        : modeRoll < 78 ? FaultMode.RateLimit403
                        : modeRoll < 89 ? FaultMode.QuotaExceeded
                        : FaultMode.Permission403;
                    faultBackend.Mode = nextMode;
                    trace.Add($"{step}:Fault({nextMode})");
                }
                else if (roll < 78)
                {
                    var respectBackoff = rng.Next(2) == 0;
                    trace.Add($"{step}:Flush(backoff={respectBackoff})");
                    var pendingBefore = SnapshotPendingHashes(ops);
                    await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: respectBackoff);
                    CapturePendingBuffers(ops, allObservedPendingBuffers);
                    await ReconcileOracleAfterFlushAsync(
                        seed, step, ops, drive, key, faultBackend.Mode, pendingBefore,
                        slotStates, notifications, capturedFailedActivities, trace);
                }
                else if (roll < 86)
                {
                    var slot = FileSlots[rng.Next(FileSlots.Length)];
                    ToggleIdleWriteOpenHandle(ops, slot, idleHandles, step, trace);
                }
                else if (roll < 92)
                {
                    var slot = subExistsOnRemote
                        ? FileSlots[rng.Next(FileSlots.Length)]
                        : FileSlots[rng.Next(2)]; // root slots only while "sub" is trashed
                    var remotePayload = MakePayload($"R{step}", seed, step + 10_000, 400 + rng.Next(2000), rng);
                    knownPayloadHashes.Add(remotePayload.Sha256Hex);
                    using var remoteActor = new NativeVault(CreateDriveStorage(drive, $"s{seed}-rem-{step}"), key.ToArray());
                    await remoteActor.WriteAsync(slot, new MemoryStream(remotePayload.Bytes));
                    slotStates[slot].HadExternalRemoteConflict = true;
                    trace.Add($"{step}:RemoteEdit({slot},{remotePayload.Label})");
                }
                else if (roll < 96)
                {
                    if (subExistsOnRemote)
                    {
                        using var remoteActor = new NativeVault(CreateDriveStorage(drive, $"s{seed}-trash-{step}"), key.ToArray());
                        await remoteActor.DeleteAsync("sub");
                        subExistsOnRemote = false;
                        slotStates["sub/gamma.bin"].HadExternalRemoteConflict = true;
                        slotStates["sub/delta.txt"].HadExternalRemoteConflict = true;
                        trace.Add($"{step}:RemoteTrashParent(sub)");
                    }
                    else
                    {
                        trace.Add($"{step}:RemoteTrashParent(sub=alreadyGone)");
                    }
                }
                else
                {
                    await ExecuteFolderDeleteWithConcurrentMoveOutAsync(seed, step, rng, drive, key, trace);
                }

                // Per-step Invariant ③: when idle (no write/flush running), IsActivelyMovingData MUST be false.
                AssertTrue(
                    !provider.IsActivelyMovingData && !DokanUsbDriveProvider.IsVaultActivelyMovingData(vaultId) && !ops.HasActiveWrites,
                    seed, step, trace,
                    $"Invariant ③ violated while idle: IsActivelyMovingData={provider.IsActivelyMovingData}, HasActiveWrites={ops.HasActiveWrites}");

                // Idle pending saves MUST NOT falsely claim FindFileInUse for slots without an open handle.
                foreach (var s in FileSlots)
                {
                    if (!idleHandles.ContainsKey(s))
                    {
                        var inUse = ops.FindFileInUse(provider.MountedLetter, s);
                        AssertTrue(inUse is null, seed, step, trace,
                            $"Invariant ③ violated: idle slot '{s}' reported FindFileInUse={inUse}");
                    }
                }
            }

            // Deterministically decide whether to close idle handles & recover network before StopAndLockVault
            // (~50% clean-recovery end to heavily verify Invariant ② latest-edit-wins ordering;
            //  ~50% keep fault mode / open handles as-is to verify Invariant ③ non-blocking StopAsync under all faults!).
            if (seed % 2 == 0)
            {
                CloseAllIdleHandles(ops, idleHandles, steps, trace);
                faultBackend.Mode = FaultMode.None;
                trace.Add($"{steps}:RecoverBeforeStop(None)");
            }
            else
            {
                // Still leave fault mode intact (QuotaExceeded / Permission403 / TransientIo / etc.) to prove
                // StopAsync never hangs or traps the user under any fault mode!
                trace.Add($"{steps}:StopUnderFault({faultBackend.Mode},idleHandles={idleHandles.Count})");
            }

            CapturePendingBuffers(ops, allObservedPendingBuffers);

            // StopAndLockVault: Invariant ③ — MUST complete without deadlock or timeout under ANY fault mode.
            await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
            trace.Add($"{steps + 1}:StopAndLockVault()");

            // Snapshot remote vault state via a brand-new fresh NativeVault before disposing our key copy.
            var (remoteFiles, remoteProblems) = await ReadFreshRemoteVaultAsync(drive, key, $"s{seed}-verify");

            // Dispose local vault & backend -> wipes master key (Invariant ④).
            await faultBackend.DisposeAsync();
            localVault.Dispose();

            // ---------------- Final Verification of All 4 Oracle Invariants ----------------

            AssertTrue(remoteProblems.Count == 0, seed, steps + 1, trace,
                $"Fresh remote vault decryption/listing had problems: {string.Join("; ", remoteProblems)}");

            // Invariant ②a: Zero all-zero corrupted files & every decrypted file is a known valid payload (non-corrupted).
            foreach (var (path, bytes) in remoteFiles)
            {
                // Skip scratch files from FolderDeleteWithConcurrentMoveOut (prefix "safe_").
                if (path.StartsWith("safe_", StringComparison.Ordinal) || path.StartsWith("del_", StringComparison.Ordinal))
                    continue;

                AssertTrue(bytes.Length > 0 && !IsAllZero(bytes), seed, steps + 1, trace,
                    $"Invariant ② violated: remote file '{path}' ({bytes.Length} B) is empty or all-zero corrupted!");
                var hash = Sha256Hex(bytes);
                AssertTrue(knownPayloadHashes.Contains(hash), seed, steps + 1, trace,
                    $"Invariant ② violated: remote file '{path}' decrypted to unknown/corrupted bytes (sha256={hash[..12]}).");
            }

            // Every RAM pending buffer observed during the run MUST be zeroed after StopAndLockVault!
            foreach (var buf in allObservedPendingBuffers)
            {
                AssertTrue(IsAllZero(buf), seed, steps + 1, trace,
                    "Invariant ②/④ violated: detached RAM PendingSave plaintext buffer was NOT zero-wiped after drain/stop!");
            }

            // Invariant ①: Zero silent data loss for every tracked pending payload AND latest local commit
            // with strict 1:1 consumption of both SaveFailedNotification events and per-slot ActivityKind.Failed records.
            OnActivityChanged();
            int totalNotifications;
            lock (notifications) totalNotifications = notifications.Count;
            List<ActivityRecord> failedActivities;
            lock (capturedFailedActivities) failedActivities = capturedFailedActivities.Values.ToList();

            var slotFailedCounts = FileSlots.ToDictionary(
                s => s,
                s => failedActivities.Count(r => r.Path.Equals(s, StringComparison.OrdinalIgnoreCase)),
                StringComparer.OrdinalIgnoreCase);

            var unsavedCommits = new List<(string Slot, string Label, int NotifyBefore, int ActivityFailBefore)>();
            foreach (var slot in FileSlots)
            {
                var st = slotStates[slot];

                foreach (var pending in st.TrackedPendingByHash.Values)
                {
                    var onRemote = ExistsOnRemoteForSlot(remoteFiles, slot, pending.Payload.Bytes)
                        || ExistsInMemoryDriveRevisions(drive, key, pending.Payload.Bytes);
                    if (!onRemote)
                        unsavedCommits.Add((slot, pending.Payload.Label, pending.NotifyCountBefore, pending.ActivityFailCountBefore));
                }

                if (st.LastCommittedLocalPayload is { } latest && !st.HadExternalRemoteConflict)
                {
                    var latestOnRemote = ExistsOnRemoteForSlot(remoteFiles, slot, latest.Bytes);
                    if (!latestOnRemote)
                    {
                        if (!st.TrackedPendingByHash.ContainsKey(latest.Sha256Hex))
                            unsavedCommits.Add((slot, $"latest:{latest.Label}", st.LatestWriteNotifyBefore, st.LatestWriteActivityFailBefore));
                    }
                    else if (!st.HadUnreconciledDroppedResponse
                             && !st.LatestWriteNotPersistedAtEnd
                             && seed % 2 == 0)
                    {
                        // Invariant ②b: No external remote conflict / no unreconciled dropped response, and cleanly recovered before Stop ->
                        // original path MUST hold the exact last committed payload (including after offline A -> B -> A!).
                        AssertTrue(
                            remoteFiles.TryGetValue(slot, out var actualAtOriginal) && actualAtOriginal.AsSpan().SequenceEqual(latest.Bytes),
                            seed, steps + 1, trace,
                            $"Invariant ② violated (latest-edit-wins ordering): slot='{slot}' expected latest={latest.Label} ({latest.Sha256Hex[..8]}) at original path, got {(remoteFiles.TryGetValue(slot, out var got) ? Sha256Hex(got)[..8] : "<missing>")}.");
                    }
                }
            }

            // Greedy 1:1 bipartite consumption over [Before, total) guarantees:
            //  - each unsaved commit consumes its own distinct SaveFailedNotification event (no single notification covers 2 unsaved commits),
            //  - each unsaved commit consumes its own distinct per-slot ActivityKind.Failed record fired at/after that commit.
            var usedNotifications = new HashSet<int>();
            var usedSlotActivities = FileSlots.ToDictionary(s => s, _ => new HashSet<int>(), StringComparer.OrdinalIgnoreCase);

            static bool TryConsumeEarliest(HashSet<int> used, int fromInclusive, int totalCount)
            {
                for (var idx = fromInclusive; idx < totalCount; idx++)
                {
                    if (used.Add(idx))
                        return true;
                }
                return false;
            }

            foreach (var unsaved in unsavedCommits
                .OrderBy(static u => u.NotifyBefore)
                .ThenBy(static u => u.ActivityFailBefore))
            {
                var consumedNotification = TryConsumeEarliest(usedNotifications, unsaved.NotifyBefore, totalNotifications);
                var consumedActivity = TryConsumeEarliest(usedSlotActivities[unsaved.Slot], unsaved.ActivityFailBefore, slotFailedCounts[unsaved.Slot]);
                AssertTrue(consumedNotification && consumedActivity, seed, steps + 1, trace,
                    $"Invariant ① violated (1:1 notification/activity mismatch): slot='{unsaved.Slot}', payload={unsaved.Label} missing on remote AND could not consume 1:1 failure notice (consumedNotif={consumedNotification}, consumedAct={consumedActivity}, totalNotif={totalNotifications}, notifBefore={unsaved.NotifyBefore}, slotFailTotal={slotFailedCounts[unsaved.Slot]}, actBefore={unsaved.ActivityFailBefore}).");
            }

            // Invariant ④: Disposed vault throws ObjectDisposedException & zero ciphertext headers open with all-zero key.
            AssertTrue(localVault.IsDisposed, seed, steps + 1, trace, "Invariant ④ violated: NativeVault.IsDisposed is false after lock.");
            await AssertThrowsObjectDisposedAsync(() => localVault.ListAsync(""), seed, steps + 1, trace, "ListAsync after lock");
            await AssertThrowsObjectDisposedAsync(() => localVault.WriteAsync("after-lock.txt", new MemoryStream([1, 2, 3])), seed, steps + 1, trace, "WriteAsync after lock");
            AssertAllZeroKeyCannotDecryptAnyCiphertext(seed, steps + 1, drive, trace);
        }
        finally
        {
            ActivityLog.Shared.Changed -= OnActivityChanged;
            try
            {
                if (provider.MountedLetter is not null)
                    await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch { }
            provider.Dispose();
            try { await faultBackend.DisposeAsync(); } catch { }
            localVault.Dispose();
            CryptographicOperations.ZeroMemory(key);
            NativeUnlock.Forget(profile);
            ActivityLog.Shared.Purge(vaultId);
        }
    }

    // ================================================================= Concurrent Flush + Write Interleave Fuzz

    private async Task RunConcurrentInterleaveSeedAsync(int seed)
    {
        var rng = new Random(seed * 7919 + 31);
        var key = DeterministicKey(rng);
        var drive = new SimDrive();
        var vaultId = $"fuzz-conc-s{seed}";
        var trace = new List<string>();
        var allObservedPendingBuffers = new List<byte[]>();

        InitializeVaultInMemory(drive, key, $"conc-init-{seed}");

        var payloadA = MakePayload("A", seed, 1, 2048, rng);
        var payloadB = MakePayload("B", seed, 2, 35000, rng); // crosses 32 KiB chunk boundary
        var knownHashes = new HashSet<string>(StringComparer.Ordinal) { payloadA.Sha256Hex, payloadB.Sha256Hex };

        var notifications = new List<(string Title, string Message)>();
        var profile = new VaultProfile
        {
            Id = vaultId,
            Name = $"ConcFuzz{seed}",
            EncryptedFolder = _templateVaultFolder,
            SyncFolder = Path.Combine(_root, "sync-" + vaultId)
        };
        NativeUnlock.Unlock(profile, _templateKey, remember: false);

        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) =>
        {
            lock (notifications) notifications.Add((t, m));
        };

        var localVault = new NativeVault(CreateDriveStorage(drive, $"conc-{seed}-local"), key.ToArray());
        var innerBackend = new NativeVaultBackend(localVault);
        var faultBackend = new FaultInjectingBackend(innerBackend);
        var provider = new DokanUsbDriveProvider(faultBackend, vaultId, $"ConcFuzz{seed}");

        var pauseKind = (seed - 1) % 3;        // 0 = CurrentFile, 1 = OpenRead (R3-117), 2 = PutVersionEntry
        var writeScenario = ((seed - 1) / 3) % 4; // 0 = same payload A, 1 = diff payload B, 2 = failing B, 3 = B then A

        try
        {
            provider.Start();
            var ops = provider.OperationsForTestingInternal;
            const string slot = "race.bin";
            const string winPath = "\\race.bin";

            // Seed initial file if pauseKind == 1 (so R3-117 OpenReadAsync is exercised during flush!).
            if (pauseKind == 1)
            {
                faultBackend.Mode = FaultMode.DropResponseAfterServerCommit;
                trace.Add("0:Fault(DropResponseAfterServerCommit)");
            }
            else
            {
                faultBackend.Mode = FaultMode.TransientIo;
                trace.Add("0:Fault(TransientIo)");
            }

            // Step 1: Queue initial pending save A.
            var h1 = new FakeFileInfo();
            AssertTrue(
                ops.CreateFile(winPath, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, h1) is DokanResult.Success or DokanResult.AlreadyExists,
                seed, 1, trace, "CreateFile failed for initial pending save.");
            AssertTrue(ops.WriteFile(winPath, payloadA.Bytes, out var w1, 0, h1) == DokanResult.Success && w1 == payloadA.Bytes.Length,
                seed, 1, trace, "WriteFile failed for initial pending save.");
            ops.Cleanup(winPath, h1);
            ops.CloseFile(winPath, h1);
            trace.Add($"1:Write({slot},A)");
            CapturePendingBuffers(ops, allObservedPendingBuffers);
            AssertTrue(ops.PendingSaveCount == 1, seed, 1, trace, $"Expected 1 pending save, got {ops.PendingSaveCount}.");

            // Step 2: Configure deterministic pause inside FlushPendingSavesAsync.
            faultBackend.Mode = FaultMode.None;
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var armed = 1;

            if (pauseKind == 0)
            {
                faultBackend.OnCurrentFileAsync = async (path, ct) =>
                {
                    if (path.Equals(slot, StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref armed, 0) == 1)
                    {
                        entered.TrySetResult();
                        await release.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    return await innerBackend.CurrentFileAsync(path, ct).ConfigureAwait(false);
                };
            }
            else if (pauseKind == 1)
            {
                faultBackend.OnOpenReadAsync = async (path, size, ver, ct) =>
                {
                    if (path.Equals(slot, StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref armed, 0) == 1)
                    {
                        entered.TrySetResult();
                        await release.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    return await innerBackend.OpenReadAsync(path, size, ver, ct).ConfigureAwait(false);
                };
            }
            else
            {
                faultBackend.OnPutVersionEntryAsync = async (path, stream, expected, modified, ct) =>
                {
                    if (path.Equals(slot, StringComparison.OrdinalIgnoreCase) && Interlocked.Exchange(ref armed, 0) == 1)
                    {
                        entered.TrySetResult();
                        await release.Task.WaitAsync(ct).ConfigureAwait(false);
                    }
                    return await innerBackend.PutVersionEntryAsync(path, stream, expected, modified, ct).ConfigureAwait(false);
                };
            }

            trace.Add($"2:StartFlush(pauseKind={pauseKind})");
            var flushTask = Task.Run(() => ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false));
            var expectedPayloads = new List<PayloadSpec> { payloadA };
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

                // While flush is paused in-flight, IsActivelyMovingData MUST be true!
                AssertTrue(provider.IsActivelyMovingData, seed, 2, trace, "Expected IsActivelyMovingData == true while flush is in-flight.");

                // Step 3: Concurrently commit a write to the exact same path!
                void DoWrite(PayloadSpec p, bool failTransient)
                {
                    faultBackend.OnPutVersionEntryAsync = failTransient
                        ? (_, _, _, _, _) => throw new IOException("Concurrent transient write failure")
                        : null;
                    var h = new FakeFileInfo();
                    var st = ops.CreateFile(winPath, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, h);
                    AssertTrue(st is DokanResult.Success or DokanResult.AlreadyExists, seed, 3, trace, $"Concurrent CreateFile returned {st}");
                    AssertTrue(ops.WriteFile(winPath, p.Bytes, out var written, 0, h) == DokanResult.Success && written == p.Bytes.Length,
                        seed, 3, trace, "Concurrent WriteFile failed.");
                    ops.Cleanup(winPath, h);
                    ops.CloseFile(winPath, h);
                    CapturePendingBuffers(ops, allObservedPendingBuffers);
                }

                switch (writeScenario)
                {
                    case 0:
                        DoWrite(payloadA, failTransient: false);
                        trace.Add("3:ConcurrentWrite(A,ok)");
                        break;
                    case 1:
                        DoWrite(payloadB, failTransient: false);
                        expectedPayloads.Add(payloadB);
                        trace.Add("3:ConcurrentWrite(B,ok)");
                        break;
                    case 2:
                        DoWrite(payloadB, failTransient: true);
                        expectedPayloads.Add(payloadB);
                        trace.Add("3:ConcurrentWrite(B,transientFail)");
                        break;
                    default:
                        DoWrite(payloadB, failTransient: true);
                        DoWrite(payloadA, failTransient: false);
                        expectedPayloads.Add(payloadB);
                        trace.Add("3:ConcurrentWrite(B=fail -> A=ok)");
                        break;
                }
            }
            finally
            {
                // Clear hooks and release paused flush even on assertion/write failure to avoid hanging flushTask.
                faultBackend.OnCurrentFileAsync = null;
                faultBackend.OnOpenReadAsync = null;
                faultBackend.OnPutVersionEntryAsync = null;
                release.TrySetResult();
            }

            await flushTask.WaitAsync(TimeSpan.FromSeconds(10));

            // Final flush & StopAndLockVault.
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            AssertTrue(!provider.IsActivelyMovingData && !ops.HasActiveWrites, seed, 4, trace,
                "Invariant ③ violated after concurrent flush completed.");
            await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(15));
            trace.Add("4:StopAndLockVault()");

            var (remoteFiles, problems) = await ReadFreshRemoteVaultAsync(drive, key, $"conc-{seed}-verify");
            await faultBackend.DisposeAsync();
            localVault.Dispose();

            AssertTrue(problems.Count == 0, seed, 4, trace, $"Remote vault problems: {string.Join("; ", problems)}");
            AssertTrue(remoteFiles.Count >= 1, seed, 4, trace, "Expected at least 1 file on remote vault.");

            // Invariant ②a: Zero all-zero corruption & every file decrypts to known A or B.
            foreach (var (path, bytes) in remoteFiles)
            {
                AssertTrue(bytes.Length > 0 && !IsAllZero(bytes), seed, 4, trace,
                    $"Invariant ② violated: concurrent race produced all-zero/empty file '{path}'!");
                AssertTrue(knownHashes.Contains(Sha256Hex(bytes)), seed, 4, trace,
                    $"Invariant ② violated: concurrent race produced corrupted bytes at '{path}'!");
            }

            // All pending RAM buffers must be zeroed after flush/stop.
            foreach (var buf in allObservedPendingBuffers)
            {
                AssertTrue(IsAllZero(buf), seed, 4, trace,
                    "Invariant ②/④ violated: RAM pending buffer not zeroed after concurrent flush/stop!");
            }

            // Invariant ①: Every expected payload either exists on remote (live file / conflict copy, or verified earlier
            // revision in Drive Revisions when A had already committed via DropResponseAfterServerCommit and B intentionally
            // updated it) OR consumes a distinct 1:1 failure notification + per-slot ActivityKind.Failed record.
            int remainingNotif;
            lock (notifications) remainingNotif = notifications.Count;
            var remainingFailRecords = ActivityLog.Shared.Snapshot().Count(r =>
                r.VaultId == vaultId && r.Kind == ActivityKind.Failed && r.Path.Equals(slot, StringComparison.OrdinalIgnoreCase));
            foreach (var expected in expectedPayloads)
            {
                var found = ExistsOnRemoteForSlot(remoteFiles, slot, expected.Bytes)
                    || (pauseKind == 1 && ReferenceEquals(expected, payloadA) && ExistsInMemoryDriveRevisions(drive, key, expected.Bytes));
                if (!found)
                {
                    AssertTrue(remainingNotif > 0 && remainingFailRecords > 0, seed, 4, trace,
                        $"Invariant ① violated: payload {expected.Label} lost silently in concurrent interleave (remainingNotif={remainingNotif}, remainingFailRecords={remainingFailRecords})!");
                    remainingNotif--;
                    remainingFailRecords--;
                }
            }

            // Invariant ④: Disposed vault throws ObjectDisposedException & zero all-zero ciphertexts.
            AssertTrue(localVault.IsDisposed, seed, 4, trace, "Vault not disposed after StopAndLockVault.");
            await AssertThrowsObjectDisposedAsync(() => localVault.ListAsync(""), seed, 4, trace, "ListAsync after lock");
            AssertAllZeroKeyCannotDecryptAnyCiphertext(seed, 4, drive, trace);
        }
        finally
        {
            try
            {
                if (provider.MountedLetter is not null)
                    await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            catch { }
            provider.Dispose();
            try { await faultBackend.DisposeAsync(); } catch { }
            localVault.Dispose();
            CryptographicOperations.ZeroMemory(key);
            NativeUnlock.Forget(profile);
            ActivityLog.Shared.Purge(vaultId);
        }
    }

    // ================================================================= Command Executors

    private async Task ExecuteWriteCommandAsync(
        int seed,
        int step,
        VaultDokanOperations ops,
        SimDrive drive,
        byte[] key,
        string slot,
        PayloadSpec payload,
        bool withSetFileTime,
        FaultInjectingBackend faultBackend,
        SlotOracleState state,
        List<(string Title, string Message)> notifications,
        Dictionary<string, ActivityRecord> capturedFailedActivities,
        List<byte[]> allObservedPendingBuffers,
        List<string> trace)
    {
        var winPath = "\\" + slot.Replace('/', '\\');
        int notifyBefore;
        lock (notifications) notifyBefore = notifications.Count;
        var activityFailBefore = CountCapturedFailedActivity(capturedFailedActivities, slot);

        var info = new FakeFileInfo();
        var createStatus = ops.CreateFile(
            winPath,
            DokanFileAccess.GenericWrite,
            FileShare.ReadWrite,
            FileMode.Create,
            FileOptions.None,
            FileAttributes.Normal,
            info);

        if (createStatus != DokanResult.Success && createStatus != DokanResult.AlreadyExists)
        {
            trace.Add($"{step}:{(withSetFileTime ? "OverwriteTime" : "Write")}({slot},{payload.Label})=CreateErr({createStatus})");
            return;
        }

        var writeStatus = ops.WriteFile(winPath, payload.Bytes, out var written, 0, info);
        if (writeStatus != DokanResult.Success || written != payload.Bytes.Length)
        {
            ops.Cleanup(winPath, info);
            ops.CloseFile(winPath, info);
            trace.Add($"{step}:{(withSetFileTime ? "OverwriteTime" : "Write")}({slot},{payload.Label})=WriteErr({writeStatus})");
            return;
        }

        if (withSetFileTime)
        {
            var stamp = new DateTime(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc).AddMinutes(step + 1);
            var timeStatus = ops.SetFileTime(winPath, null, null, stamp, info);
            AssertTrue(timeStatus == DokanResult.Success, seed, step, trace,
                $"SetFileTime returned unexpected status {timeStatus} on '{slot}'.");
        }

        ops.Cleanup(winPath, info);
        ops.CloseFile(winPath, info);

        var cmdName = withSetFileTime ? "OverwriteTime" : "Write";
        trace.Add($"{step}:{cmdName}({slot},{payload.Label},mode={faultBackend.Mode})");

        CapturePendingBuffers(ops, allObservedPendingBuffers);

        // Track previous/latest committed payloads for A -> B -> A bias & Invariant ②b.
        if (state.LastCommittedLocalPayload is not null && state.LastCommittedLocalPayload.Sha256Hex != payload.Sha256Hex)
            state.PreviousLocalPayload = state.LastCommittedLocalPayload;
        state.LastCommittedLocalPayload = payload;
        if (state.TrackedPendingByHash.TryGetValue(payload.Sha256Hex, out var existingPending))
        {
            // Identical (slot, sha256) already pending in RAM: TryEnqueuePendingSave deduplicates and preserves
            // its existing FailureNotified state to prevent notification spam on repeated retries/saves.
            state.LatestWriteNotifyBefore = existingPending.NotifyCountBefore;
            state.LatestWriteActivityFailBefore = existingPending.ActivityFailCountBefore;
        }
        else
        {
            state.LatestWriteNotifyBefore = notifyBefore;
            state.LatestWriteActivityFailBefore = activityFailBefore;
        }

        if (faultBackend.Mode == FaultMode.DropResponseAfterServerCommit)
            state.HadUnreconciledDroppedResponse = true;

        // Per-step Invariant ① check immediately after Cleanup:
        // Payload MUST be either (a) present in RAM pending queue, (b) already persisted on remote vault, or (c) notified as failed!
        var pendingHashes = SnapshotPendingHashes(ops);
        if (pendingHashes.Contains(payload.Sha256Hex))
        {
            state.LatestWriteNotPersistedAtEnd = true;
            if (!state.TrackedPendingByHash.ContainsKey(payload.Sha256Hex))
                state.TrackedPendingByHash[payload.Sha256Hex] = new PendingOracleEntry(slot, payload, notifyBefore, activityFailBefore);
        }
        else
        {
            var (remoteFiles, problems) = await ReadFreshRemoteVaultAsync(drive, key, $"s{seed}-step{step}");
            AssertTrue(problems.Count == 0, seed, step, trace,
                $"Remote vault unreadable after step {step}: {string.Join("; ", problems)}");

            var landedOnRemote = ExistsOnRemoteForSlot(remoteFiles, slot, payload.Bytes);
            if (landedOnRemote)
            {
                state.LatestWriteNotPersistedAtEnd = false;
                // If this commit reconciled an identical pending hash, mark it landed.
                state.TrackedPendingByHash.Remove(payload.Sha256Hex);
            }
            else
            {
                int notifyAfter;
                lock (notifications) notifyAfter = notifications.Count;
                var activityAfter = CountCapturedFailedActivity(capturedFailedActivities, slot);
                AssertTrue(notifyAfter > notifyBefore && activityAfter > activityFailBefore, seed, step, trace,
                    $"Invariant ① violated immediately at step {step}: '{slot}' ({payload.Label}) neither pending in RAM, nor on remote, nor notified (notif {notifyBefore}->{notifyAfter}, act {activityFailBefore}->{activityAfter}).");
                state.LatestWriteNotPersistedAtEnd = true;
            }
        }
    }

    private async Task ReconcileOracleAfterFlushAsync(
        int seed,
        int step,
        VaultDokanOperations ops,
        SimDrive drive,
        byte[] key,
        FaultMode mode,
        HashSet<string> pendingBefore,
        Dictionary<string, SlotOracleState> slotStates,
        List<(string Title, string Message)> notifications,
        Dictionary<string, ActivityRecord> capturedFailedActivities,
        List<string> trace)
    {
        if (pendingBefore.Count == 0) return;

        var pendingAfter = SnapshotPendingHashes(ops);
        var removedHashes = pendingBefore.Except(pendingAfter, StringComparer.Ordinal).ToList();
        if (removedHashes.Count == 0) return;

        var (remoteFiles, problems) = await ReadFreshRemoteVaultAsync(drive, key, $"s{seed}-flush{step}");
        AssertTrue(problems.Count == 0, seed, step, trace,
            $"Remote vault unreadable after flush at step {step}: {string.Join("; ", problems)}");

        int totalNotif;
        lock (notifications) totalNotif = notifications.Count;
        List<ActivityRecord> failedActivities;
        lock (capturedFailedActivities) failedActivities = capturedFailedActivities.Values.ToList();

        foreach (var slot in FileSlots)
        {
            var st = slotStates[slot];
            foreach (var hash in removedHashes)
            {
                if (!st.TrackedPendingByHash.TryGetValue(hash, out var entry)) continue;
                var landed = ExistsOnRemoteForSlot(remoteFiles, slot, entry.Payload.Bytes)
                    || ExistsInMemoryDriveRevisions(drive, key, entry.Payload.Bytes);
                if (landed)
                {
                    st.TrackedPendingByHash.Remove(hash);
                    if (st.LastCommittedLocalPayload?.Sha256Hex == hash)
                        st.LatestWriteNotPersistedAtEnd = false;
                }
                else
                {
                    var notified = totalNotif > entry.NotifyCountBefore;
                    var actFailed = failedActivities.Count(r => r.Path.Equals(slot, StringComparison.OrdinalIgnoreCase)) > entry.ActivityFailCountBefore;
                    AssertTrue(notified && actFailed, seed, step, trace,
                        $"Invariant ① violated during Flush at step {step}: pending payload {entry.Payload.Label} for '{slot}' disappeared from queue without landing on remote or notifying!");
                }
            }

            // If all pending saves cleared while FaultMode == None and remote now matches our latest write,
            // any prior dropped-response cache skew has been reconciled.
            if (mode == FaultMode.None && st.TrackedPendingByHash.Count == 0 && !st.HadExternalRemoteConflict
                && st.LastCommittedLocalPayload is { } latest
                && remoteFiles.TryGetValue(slot, out var remoteAtOrig)
                && remoteAtOrig.AsSpan().SequenceEqual(latest.Bytes))
            {
                st.HadUnreconciledDroppedResponse = false;
                st.LatestWriteNotPersistedAtEnd = false;
            }
        }
    }

    private static void ToggleIdleWriteOpenHandle(
        VaultDokanOperations ops,
        string slot,
        Dictionary<string, FakeFileInfo> idleHandles,
        int step,
        List<string> trace)
    {
        var winPath = "\\" + slot.Replace('/', '\\');
        if (idleHandles.Remove(slot, out var existing))
        {
            ops.Cleanup(winPath, existing);
            ops.CloseFile(winPath, existing);
            trace.Add($"{step}:CloseIdleWriteHandle({slot})");
            return;
        }

        var info = new FakeFileInfo();
        var status = ops.CreateFile(
            winPath,
            DokanFileAccess.GenericWrite,
            FileShare.ReadWrite,
            FileMode.Open,
            FileOptions.None,
            FileAttributes.Normal,
            info);

        if (status == DokanResult.Success)
        {
            idleHandles[slot] = info;
            trace.Add($"{step}:OpenIdleWriteHandle({slot})");
        }
        else
        {
            trace.Add($"{step}:OpenIdleWriteHandle({slot})=Skip({status})");
        }
    }

    private static void CloseAllIdleHandles(
        VaultDokanOperations ops,
        Dictionary<string, FakeFileInfo> idleHandles,
        int step,
        List<string> trace)
    {
        foreach (var (slot, info) in idleHandles.ToArray())
        {
            var winPath = "\\" + slot.Replace('/', '\\');
            ops.Cleanup(winPath, info);
            ops.CloseFile(winPath, info);
            idleHandles.Remove(slot);
            trace.Add($"{step}:CloseIdleWriteHandle({slot})");
        }
    }

    private async Task ExecuteFolderDeleteWithConcurrentMoveOutAsync(
        int seed,
        int step,
        Random rng,
        SimDrive drive,
        byte[] key,
        List<string> trace)
    {
        var usePlanned = rng.Next(2) == 0;
        var fileCount = 2 + rng.Next(3); // 2..4 files
        var prefix = $"del_{step}";
        var safePrefix = $"safe_{step}";
        var outerPath = $"{prefix}/outer";
        var targetPath = rng.Next(2) == 0 ? $"{outerPath}/target" : $"{outerPath}/mid/target";
        var movedOuterPath = $"{safePrefix}/outer";

        var hooked = new HookedVaultStorage(CreateDriveStorage(drive, $"s{seed}-del{step}-victim"));
        using var victimVault = new NativeVault(hooked, key.ToArray());
        using var moverVault = new NativeVault(CreateDriveStorage(drive, $"s{seed}-del{step}-mover"), key.ToArray());

        await moverVault.EnsureDirectoryAsync(targetPath);
        await moverVault.EnsureDirectoryAsync(safePrefix);

        var createdFiles = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        for (var i = 0; i < fileCount; i++)
        {
            var rel = i == fileCount - 1 ? $"{targetPath}/deep/f{i}.bin" : $"{targetPath}/f{i}.bin";
            if (i == fileCount - 1) await moverVault.EnsureDirectoryAsync($"{targetPath}/deep");
            var bytes = MakePayload($"D{step}_{i}", seed, step * 100 + i + 50_000, 128 + i * 64, rng).Bytes;
            await moverVault.WriteAsync(rel, new MemoryStream(bytes));
            createdFiles[rel] = bytes;
        }

        if (usePlanned)
        {
            var plan = await victimVault.CollectFolderDeletePlanAsync(targetPath);
            AssertTrue(plan.Files.Count == fileCount, seed, step, trace,
                $"FolderDeleteWithConcurrentMoveOut(planned): expected {fileCount} files, got {plan.Files.Count}.");

            // Delete 1st planned file normally.
            await victimVault.DeletePhysicalFileAsync(plan.Files[0]);

            // Concurrent move-out of ancestor folder before remaining files are deleted.
            await moverVault.MoveAsync(outerPath, movedOuterPath);

            // Remaining planned files MUST abort with StorageConflictException (physical ancestor dir.c9r check)!
            for (var i = 1; i < plan.Files.Count; i++)
            {
                var idx = i;
                var ex = await Record.ExceptionAsync(() => victimVault.DeletePhysicalFileAsync(plan.Files[idx]));
                AssertTrue(ex is StorageConflictException, seed, step, trace,
                    $"FolderDeleteWithConcurrentMoveOut(planned): expected StorageConflictException for '{plan.Files[idx].Path}', got {ex?.GetType().Name ?? "no exception"}.");
            }
            foreach (var sub in plan.SubfoldersPostOrder)
                AssertTrue(!await victimVault.DeletePhysicalEmptyDirectoryAsync(sub), seed, step, trace,
                    "FolderDeleteWithConcurrentMoveOut(planned): moved subfolder should not be deleted.");
            if (plan.Root is not null)
                AssertTrue(!await victimVault.DeletePhysicalEmptyDirectoryAsync(plan.Root), seed, step, trace,
                    "FolderDeleteWithConcurrentMoveOut(planned): moved root folder should not be deleted.");

            // Verify all remaining files survived intact with exact decrypted bytes under safePrefix!
            for (var i = 1; i < plan.Files.Count; i++)
            {
                var origRel = plan.Files[i].Path;
                var movedRel = movedOuterPath + origRel[outerPath.Length..];
                using var ms = new MemoryStream();
                await moverVault.ReadAsync(movedRel, ms);
                AssertTrue(ms.ToArray().AsSpan().SequenceEqual(createdFiles[origRel]), seed, step, trace,
                    $"FolderDeleteWithConcurrentMoveOut(planned): moved file '{movedRel}' missing or corrupted!");
            }

            trace.Add($"{step}:FolderDeleteMoveOut(planned,files={fileCount},survived={fileCount - 1})");
        }
        else
        {
            var deletes = 0;
            var moved = false;
            hooked.BeforeDeleteAsync = async _ =>
            {
                if (!moved && Interlocked.Increment(ref deletes) == 1)
                {
                    moved = true;
                    await moverVault.MoveAsync(outerPath, movedOuterPath).ConfigureAwait(false);
                }
            };

            var ex = await Record.ExceptionAsync(() => victimVault.DeleteAsync(targetPath));
            AssertTrue(ex is StorageConflictException, seed, step, trace,
                $"FolderDeleteWithConcurrentMoveOut(recursive): expected StorageConflictException, got {ex?.GetType().Name ?? "no exception"}.");

            // At least fileCount - 1 files MUST have survived intact at the moved destination!
            var movedTarget = movedOuterPath + targetPath[outerPath.Length..];
            var survived = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            await CollectVaultTreeAsync(moverVault, movedTarget, survived);
            AssertTrue(survived.Count >= fileCount - 1, seed, step, trace,
                $"FolderDeleteWithConcurrentMoveOut(recursive): expected >= {fileCount - 1} surviving files, got {survived.Count}.");
            foreach (var (movedPath, actualBytes) in survived)
            {
                var origPath = outerPath + movedPath[movedOuterPath.Length..];
                AssertTrue(createdFiles.TryGetValue(origPath, out var expectedBytes) && actualBytes.AsSpan().SequenceEqual(expectedBytes),
                    seed, step, trace,
                    $"FolderDeleteWithConcurrentMoveOut(recursive): surviving file '{movedPath}' bytes mismatched!");
            }

            trace.Add($"{step}:FolderDeleteMoveOut(recursive,files={fileCount},survived={survived.Count})");
        }
    }

    // ================================================================= Helpers & Oracle Utilities

    private DriveVaultStorage CreateDriveStorage(SimDrive drive, string tag)
    {
        var api = new DriveApi(_ => Task.FromResult("token"), drive) { RetryDelay = TimeSpan.Zero };
        return new DriveVaultStorage(api, SimDrive.RootId, $"googledrive:fuzz-{tag}")
        {
            PageTokenFile = Path.Combine(_root, $"changes-{tag}.txt")
        };
    }

    private void InitializeVaultInMemory(SimDrive drive, byte[] key, string tag)
    {
        using var format = new CryptomatorFormat(key.ToArray());
        using var storage = CreateDriveStorage(drive, tag);
        storage.CreateDirectory(format.DirectoryPath(""));
    }

    private static byte[] DeterministicKey(Random rng)
    {
        var key = new byte[64];
        rng.NextBytes(key);
        // Guarantee the key itself is never all-zero.
        key[0] |= 0x01;
        return key;
    }

    private static List<PayloadSpec> BuildPayloadPool(int seed, Random rng) =>
    [
        MakePayload("A", seed, 1, 512, rng),
        MakePayload("B", seed, 2, 4096, rng),
        MakePayload("C", seed, 3, 33000, rng), // crosses Cryptomator 32 KiB chunk boundary
        MakePayload("D", seed, 4, 777, rng)
    ];

    private static PayloadSpec MakePayload(string label, int seed, int tag, int length, Random rng)
    {
        var bytes = new byte[length];
        rng.NextBytes(bytes);
        // Stamp deterministic non-zero header so payload can NEVER accidentally be all-zero or collide.
        bytes[0] = (byte)((seed & 0x7F) | 0x80);
        bytes[1] = (byte)((tag & 0x7F) | 0x80);
        bytes[2] = (byte)(((tag >> 7) & 0x7F) | 0x80);
        bytes[3] = 0xA5;
        return new PayloadSpec(label, bytes, Sha256Hex(bytes));
    }

    private static PayloadSpec PickWeightedPayload(
        int seed,
        int step,
        string slot,
        SlotOracleState state,
        List<PayloadSpec> pool,
        HashSet<string> knownHashes,
        Random rng)
    {
        var roll = rng.Next(100);
        // High probability of A -> B -> A rollback when a previous distinct payload exists!
        if (roll < 35 && state.PreviousLocalPayload is { } prev)
            return prev;
        // High probability of repeating A/B/C/D from small pool.
        if (roll < 85)
            return pool[rng.Next(pool.Count)];
        // Occasional fresh payload to test distinct multi-version conflict copies.
        var fresh = MakePayload($"V{step}", seed, step + 1000 + slot.Length, 300 + rng.Next(4096), rng);
        knownHashes.Add(fresh.Sha256Hex);
        return fresh;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static bool IsAllZero(byte[] bytes)
    {
        for (var i = 0; i < bytes.Length; i++)
            if (bytes[i] != 0) return false;
        return true;
    }

    private static HashSet<string> SnapshotPendingHashes(VaultDokanOperations ops)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var buf in ops.SnapshotPendingSaveBuffersForTesting())
            set.Add(Sha256Hex(buf));
        return set;
    }

    private static void CapturePendingBuffers(VaultDokanOperations ops, List<byte[]> observed)
    {
        foreach (var buf in ops.SnapshotPendingSaveBuffersForTesting())
        {
            var alreadyTracked = false;
            for (var i = 0; i < observed.Count; i++)
            {
                if (ReferenceEquals(observed[i], buf)) { alreadyTracked = true; break; }
            }
            if (!alreadyTracked) observed.Add(buf);
        }
    }

    private static int CountCapturedFailedActivity(Dictionary<string, ActivityRecord> captured, string slot)
    {
        lock (captured)
            return captured.Values.Count(r => r.Path.Equals(slot, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Decrypts every stored revision in <see cref="MemoryDrive"/> to verify whether <paramref name="expectedBytes"/>
    /// genuinely reached the remote server as a committed Drive revision (e.g. via DropResponseAfterServerCommit
    /// before a subsequent newer edit legitimately updated the same file).
    /// </summary>
    private static bool ExistsInMemoryDriveRevisions(SimDrive drive, byte[] key, byte[] expectedBytes)
    {
        using var format = new CryptomatorFormat(key.ToArray());
        var items = drive.AllFiles();
        foreach (var item in items)
        {
            if (!item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase)) continue;
            byte[][] revisions;
            lock (drive.Items) revisions = item.Revisions.Values.ToArray();
            foreach (var cipher in revisions)
            {
                if (cipher.Length < CryptomatorFormat.HeaderSize) continue;
                try
                {
                    using var plain = new MemoryStream();
                    format.DecryptAsync(new MemoryStream(cipher), plain).GetAwaiter().GetResult();
                    if (plain.ToArray().AsSpan().SequenceEqual(expectedBytes))
                        return true;
                }
                catch (CryptographicException) { }
            }
        }
        return false;
    }

    private async Task<(Dictionary<string, byte[]> Files, List<string> Problems)> ReadFreshRemoteVaultAsync(
        SimDrive drive,
        byte[] key,
        string tag)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var problems = new List<string>();
        using var fresh = new NativeVault(CreateDriveStorage(drive, tag), key.ToArray());
        var queue = new Queue<string>([""]);
        while (queue.TryDequeue(out var dir))
        {
            IReadOnlyList<NativeVault.Entry> entries;
            try { entries = await fresh.ListAsync(dir); }
            catch (Exception ex) { problems.Add($"List({dir}): {ex.GetType().Name}: {ex.Message}"); continue; }
            foreach (var entry in entries)
            {
                if (entry.IsDirectory) { queue.Enqueue(entry.Path); continue; }
                try
                {
                    using var ms = new MemoryStream();
                    await fresh.ReadAsync(entry.Path, ms);
                    files[entry.Path] = ms.ToArray();
                }
                catch (Exception ex) { problems.Add($"Read({entry.Path}): {ex.GetType().Name}: {ex.Message}"); }
            }
        }
        return (files, problems);
    }

    private static async Task CollectVaultTreeAsync(NativeVault vault, string dir, Dictionary<string, byte[]> files)
    {
        var entries = await vault.ListAsync(dir);
        foreach (var entry in entries)
        {
            if (entry.IsDirectory)
            {
                await CollectVaultTreeAsync(vault, entry.Path, files);
                continue;
            }
            using var ms = new MemoryStream();
            await vault.ReadAsync(entry.Path, ms);
            files[entry.Path] = ms.ToArray();
        }
    }

    private static bool ExistsOnRemoteForSlot(Dictionary<string, byte[]> remoteFiles, string slot, byte[] expectedBytes)
    {
        if (remoteFiles.TryGetValue(slot, out var direct) && direct.AsSpan().SequenceEqual(expectedBytes))
            return true;

        var slash = slot.LastIndexOf('/');
        var parent = slash >= 0 ? slot[..slash] : "";
        var fileName = slash >= 0 ? slot[(slash + 1)..] : slot;
        var stem = Path.GetFileNameWithoutExtension(fileName);
        var ext = Path.GetExtension(fileName);
        var conflictPrefix = $"{stem} (このPCで変更 ";

        foreach (var (path, bytes) in remoteFiles)
        {
            var pSlash = path.LastIndexOf('/');
            var pParent = pSlash >= 0 ? path[..pSlash] : "";
            var pName = pSlash >= 0 ? path[(pSlash + 1)..] : path;

            // Conflict copy resides in original parent OR vault root (when parent folder was trashed remotely).
            var allowedParent = pParent.Equals(parent, StringComparison.OrdinalIgnoreCase) || pParent.Length == 0;
            if (!allowedParent) continue;

            if (pName.StartsWith(conflictPrefix, StringComparison.OrdinalIgnoreCase)
                && pName.EndsWith(ext, StringComparison.OrdinalIgnoreCase)
                && bytes.AsSpan().SequenceEqual(expectedBytes))
            {
                return true;
            }
        }
        return false;
    }

    private static void AssertAllZeroKeyCannotDecryptAnyCiphertext(int seed, int step, SimDrive drive, List<string> trace)
    {
        using var zeroFormat = new CryptomatorFormat(new byte[64]);
        var items = drive.AllFiles();
        foreach (var item in items)
        {
            if (!item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase)) continue;
            if (item.Content.Length < CryptomatorFormat.HeaderSize) continue;
            var decryptedWithZeroKey = false;
            try
            {
                zeroFormat.ReadHeader(item.Content);
                decryptedWithZeroKey = true;
            }
            catch (CryptographicException) { }
            AssertTrue(!decryptedWithZeroKey, seed, step, trace,
                $"Invariant ④ violated: ciphertext item '{item.Name}' ({item.Id}) opened with all-zero key!");
        }
    }

    private static async Task AssertThrowsObjectDisposedAsync(Func<Task> action, int seed, int step, List<string> trace, string label)
    {
        var ex = await Record.ExceptionAsync(action);
        AssertTrue(ex is ObjectDisposedException, seed, step, trace,
            $"Invariant ④ violated ({label}): expected ObjectDisposedException, got {ex?.GetType().Name ?? "no exception"}.");
    }

    private static void AssertTrue(bool condition, int seed, int step, List<string> trace, string message)
    {
        if (condition) return;
        Assert.Fail($"Seed={seed}, Step={step}, Trace=[{string.Join(" -> ", trace)}]\n{message}");
    }
}
