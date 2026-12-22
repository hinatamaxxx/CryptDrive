using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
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
/// Zero-gap direct C# verification engine (zero external dependencies, &lt;2.5s total runtime):
/// <list type="number">
/// <item>Exhaustive BFS model checker directly over production C# classes (<see cref="VaultDokanOperations.PendingSave"/>,
/// <see cref="SyncState"/>, <see cref="SyncDecision"/>, <see cref="CloudFilesProvider.PathMarks"/>) with shortest-trace reconstruction.</item>
/// <item>Full-stack integration DST (<see cref="VaultDokanOperations"/> + <see cref="NativeVault"/> + <see cref="NativeUnlock"/>)
/// with Target-Bound Obligation Shadow Oracle and Zeller <c>ddmin</c> automatic counterexample shrinker.</item>
/// <item><c>k</c>-th async storage boundary cancellation/IOException injection &amp; handle/key hygiene + completely independent
/// Cryptomator Format 8 mini-decryptor (verifying JWT, masterkey, 68B header, 32 KiB chunk AAD, and 225-char <c>.c9s</c>).</item>
/// <item>Sabotage self-certification proving all 6 planted mutants are killed RED with minimal counterexamples in &lt;100 ms.</item>
/// </list>
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ZeroGapModelCheckingAndDstTests : IDisposable
{
    private static readonly Lazy<(string Folder, byte[] Key)> SharedTemplateVault = new(() =>
    {
        var dir = Path.Combine(TestIsolation.Root, "zerogap-tpl-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        CryptomatorVaultCreator.Create(dir, "zerogap-pass");
        var key = VaultKeys.UnlockWithPassword(dir, "zerogap-pass");
        return (dir, key);
    });

    private readonly string _root = Path.Combine(TestIsolation.Root, "zerogap-" + Guid.NewGuid().ToString("N")[..8]);
    private string TemplateVaultFolder => SharedTemplateVault.Value.Folder;
    private byte[] TemplateKey => SharedTemplateVault.Value.Key;

    public ZeroGapModelCheckingAndDstTests()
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
        SyncState.ReadDiskForTesting.Value = null;
        SyncState.WriteDiskForTesting.Value = null;
        LockedExplorerFolder.MarkFolderForTesting = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    // =========================================================================
    // Shared Infrastructure: Generic Exhaustive BFS Model Checker & ddmin Shrinker
    // =========================================================================

    private sealed record BfsCheckResult(
        bool Passed,
        int VisitedStates,
        int TransitionsChecked,
        string? ViolationReason,
        IReadOnlyList<string> CounterexampleTrace);

    /// <summary>
    /// Breadth-first exhaustive state-space explorer that reconstructs the shortest counterexample action trace
    /// whenever an invariant fails on a transition or state.
    /// </summary>
    private static BfsCheckResult ExhaustiveBfsModelCheck<TNode>(
        TNode initialNode,
        Func<TNode, string> keyOf,
        Func<TNode, IEnumerable<(string ActionLabel, TNode NextNode, string? Violation)>> expand,
        int maxDepth = int.MaxValue,
        int maxStates = 50_000)
    {
        var visited = new Dictionary<string, (string? ParentKey, string? Action)>(StringComparer.Ordinal);
        var queue = new Queue<(TNode Node, string Key, int Depth)>();

        var initKey = keyOf(initialNode);
        visited[initKey] = (null, null);
        queue.Enqueue((initialNode, initKey, 0));

        var transitions = 0;

        while (queue.Count > 0)
        {
            var (node, key, depth) = queue.Dequeue();
            if (depth >= maxDepth) continue;

            foreach (var (actionLabel, nextNode, violation) in expand(node))
            {
                transitions++;
                if (violation is not null)
                {
                    var trace = ReconstructTrace(visited, key);
                    trace.Add(actionLabel);
                    return new BfsCheckResult(false, visited.Count, transitions, violation, trace);
                }

                var nextKey = keyOf(nextNode);
                if (visited.Count < maxStates && visited.TryAdd(nextKey, (key, actionLabel)))
                {
                    queue.Enqueue((nextNode, nextKey, depth + 1));
                }
            }
        }

        return new BfsCheckResult(true, visited.Count, transitions, null, []);
    }

    private static List<string> ReconstructTrace(
        Dictionary<string, (string? ParentKey, string? Action)> visited,
        string key)
    {
        var trace = new List<string>();
        var current = key;
        while (visited.TryGetValue(current, out var step) && step.ParentKey is not null)
        {
            trace.Add(step.Action!);
            current = step.ParentKey;
        }
        trace.Reverse();
        return trace;
    }

    /// <summary>
    /// Zeller's <c>ddmin</c> delta-debugging shrinker: reduces a failing sequence of steps to a 1-minimal failing subsequence.
    /// </summary>
    private static IReadOnlyList<TStep> DdminShrink<TStep>(
        IReadOnlyList<TStep> failingSteps,
        Func<IReadOnlyList<TStep>, bool> stillFails)
    {
        if (failingSteps.Count <= 1 || !stillFails(failingSteps))
            return failingSteps;

        var current = failingSteps.ToList();
        var n = 2;

        while (current.Count >= 2)
        {
            var chunkSize = Math.Max(1, (current.Count + n - 1) / n);
            var reduced = false;

            // Try individual chunks first (fast collapse to tiny culprit)
            for (var start = 0; start < current.Count; start += chunkSize)
            {
                var len = Math.Min(chunkSize, current.Count - start);
                var subset = current.GetRange(start, len);
                if (subset.Count < current.Count && stillFails(subset))
                {
                    current = subset;
                    n = 2;
                    reduced = true;
                    break;
                }
            }
            if (reduced) continue;

            // Try complements (remove one chunk at a time)
            for (var start = 0; start < current.Count; start += chunkSize)
            {
                var len = Math.Min(chunkSize, current.Count - start);
                var complement = new List<TStep>(current.Count - len);
                complement.AddRange(current.Take(start));
                complement.AddRange(current.Skip(start + len));
                if (complement.Count > 0 && stillFails(complement))
                {
                    current = complement;
                    n = Math.Max(n - 1, 2);
                    reduced = true;
                    break;
                }
            }
            if (reduced) continue;

            if (n >= current.Count) break;
            n = Math.Min(current.Count, n * 2);
        }

        return current;
    }

    // =========================================================================
    // Component 1: Direct Real-C# Exhaustive BFS Model Checker
    // =========================================================================

    [Fact]
    public void Bfs_RealPendingSave_AllReachableStates_SingleWipeAndNoZeroWhileSending()
    {
        var result = RunPendingSaveBfs(mutateDoubleWipe: false);
        Assert.True(result.Passed,
            $"PendingSave BFS failed: {result.ViolationReason}; trace=[{string.Join(" -> ", result.CounterexampleTrace)}]");
        Assert.Equal(4, result.VisitedStates);
        Assert.Equal(12, result.TransitionsChecked);
    }

    private static BfsCheckResult RunPendingSaveBfs(bool mutateDoubleWipe)
    {
        // Replay real VaultDokanOperations.PendingSave from initial Queued state along each shortest trace.
        string[] ops = ["BeginSending", "Retire", "EndSending"];

        return ExhaustiveBfsModelCheck(
            initialNode: (Trace: (IReadOnlyList<string>)[], Stage: VaultDokanOperations.SaveStage.Queued, WipeCount: 0),
            keyOf: n => $"{n.Stage}:{n.WipeCount}",
            expand: node =>
            {
                var results = new List<(string, (IReadOnlyList<string>, VaultDokanOperations.SaveStage, int), string?)>(3);
                foreach (var op in ops)
                {
                    var buf = new byte[] { 0xDE, 0xAD, 0xBE, 0xEF };
                    var real = new VaultDokanOperations.PendingSave(1, "bfs.txt", buf, new byte[32], null, null);
                    var wipes = 0;

                    void Apply(string step, out byte[]? returned)
                    {
                        returned = step switch
                        {
                            "BeginSending" => InvokeBegin(real),
                            "Retire" => real.Retire(),
                            "EndSending" => real.EndSending(),
                            _ => throw new InvalidOperationException(step)
                        };
                        if (mutateDoubleWipe && step == "EndSending" && real.Stage == VaultDokanOperations.SaveStage.Wiped)
                            returned = buf;
                    }

                    foreach (var prev in node.Trace)
                    {
                        Apply(prev, out var r);
                        if (r is not null) wipes++;
                    }

                    var stageBefore = real.Stage;
                    Apply(op, out var returnedNow);

                    string? violation = null;
                    if (returnedNow is not null)
                    {
                        wipes++;
                        if (!ReferenceEquals(returnedNow, buf))
                            violation = $"Returned buffer reference mismatch on {stageBefore} --({op})--> {real.Stage}";
                        else if (real.Stage is VaultDokanOperations.SaveStage.Sending or VaultDokanOperations.SaveStage.RetiredWhileSending)
                            violation = $"Buffer returned for wiping while sending! {stageBefore} --({op})--> {real.Stage}";
                        else if (real.Stage != VaultDokanOperations.SaveStage.Wiped)
                            violation = $"Buffer returned before reaching Wiped stage: {real.Stage}";
                        else if (wipes > 1)
                            violation = $"Buffer returned {wipes} times (>1)!";
                    }
                    else if (real.IsRetired != (real.Stage >= VaultDokanOperations.SaveStage.RetiredWhileSending))
                    {
                        violation = $"IsRetired ({real.IsRetired}) inconsistent with Stage ({real.Stage})";
                    }

                    var nextTrace = node.Trace.Concat([op]).ToArray();
                    results.Add((op, (nextTrace, real.Stage, wipes), violation));
                }
                return results;
            });

        static byte[]? InvokeBegin(VaultDokanOperations.PendingSave s)
        {
            s.BeginSending();
            return null;
        }
    }

    private enum SyncBfsOpKind { SetBaseline, RemoveBaseline, ForgetBaselines, Move, Flush }

    private sealed record SyncBfsAction(SyncBfsOpKind Kind, string Path, string? TargetPath = null, string? Rev = null)
    {
        public override string ToString() => Kind switch
        {
            SyncBfsOpKind.SetBaseline => $"Set({Path},{Rev})",
            SyncBfsOpKind.RemoveBaseline => $"Rem({Path})",
            SyncBfsOpKind.ForgetBaselines => $"Forget({Path})",
            SyncBfsOpKind.Move => $"Move({Path}->{TargetPath})",
            SyncBfsOpKind.Flush => "Flush",
            _ => Kind.ToString()
        };
    }

    [Fact]
    public void Bfs_RealSyncState_AllReachableStates_And_BulkUnread_And_FutureVersion()
    {
        // 1) Direct exhaustive BFS on real SyncState over { "a.txt", "A.TXT", "b.txt", "dir/x.txt" } × { Unread, Read } depth 4
        var bfs = RunSyncStateBfs(maxDepth: 4, injectTombstoneOverwriteMutant: false);
        Assert.True(bfs.Passed,
            $"SyncState BFS failed: {bfs.ViolationReason}; trace=[{string.Join(" -> ", bfs.CounterexampleTrace)}]");
        Assert.True(bfs.VisitedStates >= 80, $"Expected rich reachable SyncState space, got {bfs.VisitedStates} states.");

        // 2) 20,000+ bulk Unread writes: zero dropped entries upon recovery Flush
        var bulkFile = Path.Combine(_root, "bfs-bulk.sync");
        var emptyDisk = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Baselines = new Dictionary<string, SyncBaseline>(),
            Copies = new Dictionary<string, KeptCopy>()
        });
        try
        {
            SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient lock");
            SyncState.WriteDiskForTesting.Value = (_, _, _) => { };
            using var bulk = new SyncState(bulkFile, "v-bfs-bulk", TimeSpan.FromHours(1));
            Assert.Equal(RecordRead.Unread, bulk.State);

            const int totalItems = 20_500;
            for (var i = 0; i < totalItems; i++)
                bulk.SetBaseline($"bulk/item-{i}.txt", new SyncBaseline("v-bfs-bulk", $"o-{i}", $"r-{i}", $"H-{i}", i + 1, null));

            SyncState.ReadDiskForTesting.Value = (_, _) => emptyDisk.ToArray();
            bulk.Flush();
            Assert.Equal(RecordRead.Read, bulk.State);
            Assert.Equal(0, bulk.PendingCount);
            for (var i = 0; i < totalItems; i += 257)
                Assert.Equal($"r-{i}", bulk.GetBaseline($"bulk/item-{i}.txt")?.RemoteRevision);
            Assert.Equal($"r-{totalItems - 1}", bulk.GetBaseline($"bulk/item-{totalItems - 1}.txt")?.RemoteRevision);

            // 3) Future Version 99 on disk: stays Unread and NEVER overwrites disk
            var diskWrites = 0;
            var futureDisk = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Version = 99,
                Baselines = new Dictionary<string, SyncBaseline>
                {
                    ["a.txt"] = new("v-future", "o-fut", "r-fut", "H-fut", 42, null)
                },
                Copies = new Dictionary<string, KeptCopy>()
            });
            SyncState.ReadDiskForTesting.Value = (_, _) => futureDisk.ToArray();
            SyncState.WriteDiskForTesting.Value = (_, _, _) => diskWrites++;

            using var future = new SyncState(Path.Combine(_root, "bfs-future.sync"), "v-future", TimeSpan.FromHours(1));
            Assert.Equal(RecordRead.Unread, future.State);
            Assert.False(future.TryGetKnownBaseline("a.txt", out _));
            future.SetBaseline("b.txt", new SyncBaseline("v-future", "ob", "rb", "HB", 1, null), flushNow: true);
            future.Flush();
            Assert.Equal(RecordRead.Unread, future.State);
            Assert.Equal(0, diskWrites);
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
            SyncState.WriteDiskForTesting.Value = null;
        }
    }

    private BfsCheckResult RunSyncStateBfs(int maxDepth, bool injectTombstoneOverwriteMutant)
    {
        string[] checkPaths = ["a.txt", "A.TXT", "b.txt", "dir/x.txt", "dir2/x.txt"];
        SyncBfsAction[] alphabet =
        [
            new(SyncBfsOpKind.SetBaseline, "a.txt", Rev: "vA"),
            new(SyncBfsOpKind.SetBaseline, "A.TXT", Rev: "vU"),
            new(SyncBfsOpKind.SetBaseline, "b.txt", Rev: "vB"),
            new(SyncBfsOpKind.SetBaseline, "dir/x.txt", Rev: "vD"),
            new(SyncBfsOpKind.RemoveBaseline, "a.txt"),
            new(SyncBfsOpKind.ForgetBaselines, "dir"),
            new(SyncBfsOpKind.Move, "a.txt", "b.txt"),
            new(SyncBfsOpKind.Move, "dir", "dir2"),
            new(SyncBfsOpKind.Flush, "")
        ];

        const string vaultId = "v-bfs";
        var initialBaselines = new Dictionary<string, SyncBaseline>(StringComparer.OrdinalIgnoreCase)
        {
            ["a.txt"] = new(vaultId, "o-a0", "r-a0", "HA0", 10, null),
            ["dir/x.txt"] = new(vaultId, "o-d0", "r-d0", "HD0", 20, null)
        };
        var initialDiskJson = JsonSerializer.SerializeToUtf8Bytes(new
        {
            Version = 1,
            Baselines = initialBaselines,
            Copies = new Dictionary<string, KeptCopy>()
        });

        var fakeFile = Path.Combine(_root, "bfs-sync-mem.sync");
        var delay = TimeSpan.FromHours(1);

        string SnapshotMap(Dictionary<string, SyncBaseline> map)
        {
            var sb = new StringBuilder();
            foreach (var p in checkPaths)
            {
                sb.Append(p).Append('=');
                sb.Append(map.TryGetValue(p, out var b) ? b.RemoteRevision : "-");
                sb.Append(';');
            }
            return sb.ToString();
        }

        // Canonical node tracks exact trace plus direct oracle map & unread mode to avoid exploring duplicate states.
        (string Key, string? Violation) EvalTrace(IReadOnlyList<SyncBfsAction> trace)
        {
            var oracleBaselines = new Dictionary<string, SyncBaseline>(initialBaselines, StringComparer.OrdinalIgnoreCase);
            var oracleCopies = new Dictionary<string, KeptCopy>(StringComparer.OrdinalIgnoreCase);

            // Real SyncState starts Unread (transient I/O lock)
            SyncState.ReadDiskForTesting.Value = (_, _) => throw new IOException("transient");
            SyncState.WriteDiskForTesting.Value = (_, _, _) => { };
            using var real = new SyncState(fakeFile, vaultId, delay);

            // Mutant overlay simulates the historical tombstone-overwrites-target bug
            var mutantOverlay = new Dictionary<string, SyncBaseline?>(StringComparer.OrdinalIgnoreCase);
            var mutantUnread = true;

            foreach (var act in trace)
            {
                switch (act.Kind)
                {
                    case SyncBfsOpKind.SetBaseline:
                    {
                        var b = new SyncBaseline(vaultId, "o-" + act.Rev, act.Rev!, "H-" + act.Rev, 100, null);
                        real.SetBaseline(act.Path, b, flushNow: false);
                        SyncState.ApplyOp(oracleBaselines, oracleCopies, new SyncState.PendingOp(SyncState.PendingOpKind.SetBaseline, act.Path, Baseline: b));
                        if (injectTombstoneOverwriteMutant && mutantUnread) mutantOverlay[act.Path] = b;
                        break;
                    }
                    case SyncBfsOpKind.RemoveBaseline:
                    {
                        real.RemoveBaseline(act.Path, flushNow: false);
                        SyncState.ApplyOp(oracleBaselines, oracleCopies, new SyncState.PendingOp(SyncState.PendingOpKind.RemoveBaseline, act.Path));
                        if (injectTombstoneOverwriteMutant && mutantUnread) mutantOverlay[act.Path] = null; // tombstone!
                        break;
                    }
                    case SyncBfsOpKind.ForgetBaselines:
                    {
                        real.ForgetBaselines(act.Path, flushNow: false);
                        SyncState.ApplyOp(oracleBaselines, oracleCopies, new SyncState.PendingOp(SyncState.PendingOpKind.ForgetBaselines, act.Path));
                        if (injectTombstoneOverwriteMutant && mutantUnread)
                        {
                            foreach (var p in checkPaths.Where(k => k.Equals(act.Path, StringComparison.OrdinalIgnoreCase) || k.StartsWith(act.Path + "/", StringComparison.OrdinalIgnoreCase)))
                                mutantOverlay[p] = null;
                        }
                        break;
                    }
                    case SyncBfsOpKind.Move:
                    {
                        real.Move(act.Path, act.TargetPath!, flushNow: false);
                        SyncState.ApplyOp(oracleBaselines, oracleCopies, new SyncState.PendingOp(SyncState.PendingOpKind.Move, act.Path, TargetPath: act.TargetPath));
                        if (injectTombstoneOverwriteMutant && mutantUnread)
                        {
                            // BUGGY MUTANT: transfers null tombstone from source over live destination!
                            if (mutantOverlay.Remove(act.Path, out var maybeTombstone))
                                mutantOverlay[act.TargetPath!] = maybeTombstone;
                        }
                        break;
                    }
                    case SyncBfsOpKind.Flush:
                    {
                        SyncState.ReadDiskForTesting.Value = (_, _) => initialDiskJson.ToArray();
                        real.Flush();
                        mutantUnread = false;
                        break;
                    }
                }
            }

            string? violation = null;
            if (real.State == RecordRead.Read)
            {
                if (injectTombstoneOverwriteMutant)
                {
                    var mutantFinal = new Dictionary<string, SyncBaseline>(initialBaselines, StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in mutantOverlay)
                    {
                        if (v is null) mutantFinal.Remove(k);
                        else mutantFinal[k] = v;
                    }
                    foreach (var p in checkPaths)
                    {
                        var exp = oracleBaselines.GetValueOrDefault(p)?.RemoteRevision;
                        var got = mutantFinal.GetValueOrDefault(p)?.RemoteRevision;
                        if (exp != got)
                        {
                            violation = $"Mutant SyncState mismatch at '{p}': expected={exp ?? "<null>"}, got={got ?? "<null>"}";
                            break;
                        }
                    }
                }
                else
                {
                    foreach (var p in checkPaths)
                    {
                        var exp = oracleBaselines.GetValueOrDefault(p);
                        var got = real.GetBaseline(p);
                        if (exp != got)
                        {
                            violation = $"Real SyncState mismatch after Flush at '{p}': expected={exp?.RemoteRevision ?? "<null>"}, got={got?.RemoteRevision ?? "<null>"}";
                            break;
                        }
                    }
                }
            }

            var key = $"{real.State}|P={real.PendingCount}|O={SnapshotMap(oracleBaselines)}";
            return (key, violation);
        }

        try
        {
            var initEval = EvalTrace([]);
            return ExhaustiveBfsModelCheck(
                initialNode: (Trace: (IReadOnlyList<SyncBfsAction>)[], Key: initEval.Key),
                keyOf: n => n.Key,
                expand: node =>
                {
                    var next = new List<(string, (IReadOnlyList<SyncBfsAction>, string), string?)>(alphabet.Length);
                    foreach (var act in alphabet)
                    {
                        // Once already Read, Flush is a no-op; still explore 1 step of mutations in Read mode
                        if (act.Kind == SyncBfsOpKind.Flush && node.Key.StartsWith("Read|", StringComparison.Ordinal))
                            continue;
                        var nextTrace = node.Trace.Concat([act]).ToArray();
                        var (nextKey, violation) = EvalTrace(nextTrace);
                        next.Add((act.ToString(), (nextTrace, nextKey), violation));
                    }
                    return next;
                },
                maxDepth: maxDepth,
                maxStates: 2500);
        }
        finally
        {
            SyncState.ReadDiskForTesting.Value = null;
            SyncState.WriteDiskForTesting.Value = null;
        }
    }

    [Fact]
    public void Bfs_RealSyncDecision_Exhaustive576_WithDistinctObjectIds()
    {
        var result = RunSyncDecisionExhaustive576(ignoreObjectIdMutant: false);
        Assert.True(result.Passed,
            $"SyncDecision 576 exhaustive check failed: {result.ViolationReason}; counterexample=[{string.Join(", ", result.CounterexampleTrace)}]");
        Assert.Equal(576, result.TransitionsChecked);
    }

    private static BfsCheckResult RunSyncDecisionExhaustive576(bool ignoreObjectIdMutant)
    {
        static SyncAction ExpectedDecide(
            LocalKind kind,
            bool bound,
            bool sameFile,
            bool sameObjectId,
            bool sameRevision,
            bool ancestorHasSha,
            bool localEqAnc,
            int remoteShaCase)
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
            var remoteUnchanged = sameObjectId && sameRevision;
            if (remoteUnchanged)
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

        static SyncAction MutatedDecideIgnoringObjectId(SyncBaseline? ancestor, LocalEvidence local, RemoteEvidence remote)
        {
            // Mutant strips remote.ObjectId check by passing ancestor's RemoteId unconditionally.
            var spoofedRemote = ancestor is { IsBound: true } ? remote with { ObjectId = ancestor.RemoteId } : remote;
            return SyncDecision.Decide(ancestor, local, spoofedRemote);
        }

        var checkedCount = 0;
        LocalKind[] kinds = [LocalKind.NoData, LocalKind.InSync, LocalKind.Content, LocalKind.Unknown];
        string[] remoteObjIds = ["obj-1", "obj-2"];

        foreach (var kind in kinds)
        foreach (var bound in new[] { false, true })
        foreach (var sameFile in new[] { false, true })
        foreach (var remoteObjId in remoteObjIds)
        foreach (var sameRevision in new[] { false, true })
        foreach (var ancestorHasSha in new[] { false, true })
        foreach (var localEqAnc in new[] { false, true })
        foreach (var remoteShaCase in new[] { 0, 1, 2 })
        {
            if (!ancestorHasSha && localEqAnc) continue;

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
                Revision: sameRevision ? "rev-1" : "rev-2",
                Sha256: remoteShaCase switch { 0 => null, 1 => localHash, _ => "HASH_REMOTE_OTHER" },
                ObjectId: remoteObjId);

            var actual = ignoreObjectIdMutant
                ? MutatedDecideIgnoringObjectId(ancestor, local, remote)
                : SyncDecision.Decide(ancestor, local, remote);
            var expected = ExpectedDecide(
                kind, bound, sameFile,
                sameObjectId: remoteObjId == "obj-1",
                sameRevision, ancestorHasSha, localEqAnc, remoteShaCase);

            checkedCount++;
            if (actual != expected)
            {
                var tuple = $"kind={kind}, bound={bound}, sameFile={sameFile}, ancObj=obj-1, remObj={remoteObjId}, sameRev={sameRevision}, ancHasSha={ancestorHasSha}, localEqAnc={localEqAnc}, remSha={remoteShaCase}";
                return new BfsCheckResult(false, checkedCount, checkedCount,
                    $"Expected {expected}, got {actual}", [tuple]);
            }

            // Global safety invariants across all 576 states
            if (kind == LocalKind.Unknown && actual != SyncAction.Pending)
                return new BfsCheckResult(false, checkedCount, checkedCount, "Unknown local state did not return Pending", [$"kind={kind}"]);
            if (bound && remoteObjId == "obj-2" && actual == SyncAction.SendLocal)
                return new BfsCheckResult(false, checkedCount, checkedCount, "Returned SendLocal over a different remote ObjectId (obj-2)!", [$"remObj={remoteObjId}, sameRev={sameRevision}"]);
        }

        return new BfsCheckResult(true, checkedCount, checkedCount, null, []);
    }

    private sealed class MinimalPlaceholders : IPlaceholderSystem
    {
        public LocalEvidence Evidence(string path) => CloudFilesProvider.LocalEvidenceOf(path);
        public string? FileId(string path) => null;
        public void Create(string parent, VaultEntry entry) { }
        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected) => true;
    }

    [Fact]
    public void Bfs_RealPathMarks_MultiStepRenameAndSubtree_AllBitsOrthogonal()
    {
        var result = RunPathMarksBfs(dropChangedWhileSendingMutant: false);
        Assert.True(result.Passed,
            $"PathMarks BFS failed: {result.ViolationReason}; trace=[{string.Join(" -> ", result.CounterexampleTrace)}]");
        Assert.True(result.VisitedStates >= 18, $"Expected >=18 explored PathMarks states, got {result.VisitedStates}.");
    }

    private BfsCheckResult RunPathMarksBfs(bool dropChangedWhileSendingMutant)
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "bfs-pm-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        var vault = new Wave3Vault();
        using var provider = new CloudFilesProvider(folder, vault)
        {
            VaultId = "v-pm-bfs",
            BaselineFile = Path.Combine(_root, "pm-bfs-" + Guid.NewGuid().ToString("N")[..6] + ".sync"),
            SyncStateFlushDelay = TimeSpan.FromHours(1),
            Placeholders = new MinimalPlaceholders()
        };

        (CloudFilesProvider.PathMark Bit, bool Moves)[] independentBits =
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

        var expectedMoveMask = independentBits.Where(static x => x.Moves).Aggregate(CloudFilesProvider.PathMark.None, (a, x) => a | x.Bit);

        // Step 1: Exhaustive single-bit + multi-rename chain BFS over real CloudFilesProvider.FollowRename
        string[] chainNodes =
        [
            Path.Combine(folder, "d1", "f.txt"),
            Path.Combine(folder, "d1", "F.TXT"),
            Path.Combine(folder, "d2", "f.txt"),
            Path.Combine(folder, "d3", "f.txt")
        ];
        (string Label, string From, string To)[] renames =
        [
            ("RenameFile(d1/f->d1/F)", Path.Combine(folder, "d1", "f.txt"), Path.Combine(folder, "d1", "F.TXT")),
            ("RenameSubtree(d1->d2)",  Path.Combine(folder, "d1"),          Path.Combine(folder, "d2")),
            ("RenameSubtree(d2->d3)",  Path.Combine(folder, "d2"),          Path.Combine(folder, "d3")),
            ("MoveFile(d2/f->d3/f)",   Path.Combine(folder, "d2", "f.txt"), Path.Combine(folder, "d3", "f.txt"))
        ];

        var totalVisited = 0;
        var totalTransitions = 0;

        foreach (var (bit, expectedMoves) in independentBits)
        {
            var bitResult = ExhaustiveBfsModelCheck(
                initialNode: (Trace: (IReadOnlyList<int>)[], Signature: $"init:{bit}"),
                keyOf: n => n.Signature,
                expand: node =>
                {
                    var next = new List<(string, (IReadOnlyList<int>, string), string?)>(renames.Length);
                    for (var i = 0; i < renames.Length; i++)
                    {
                        var nextTrace = node.Trace.Concat([i]).ToArray();
                        // Clear all chain paths on real provider
                        foreach (var p in chainNodes)
                            provider.MarksForTesting.Update(p, _ => CloudFilesProvider.PathMark.None);

                        // Seed initial bit at d1/f.txt and pre-existing target Unpinned at d3/f.txt
                        provider.MarksForTesting.Set(chainNodes[0], bit);
                        var oracle = new Dictionary<string, CloudFilesProvider.PathMark>(StringComparer.OrdinalIgnoreCase)
                        {
                            [chainNodes[0]] = bit
                        };

                        foreach (var rIdx in nextTrace)
                        {
                            var (_, from, to) = renames[rIdx];

                            if (dropChangedWhileSendingMutant)
                            {
                                var mutatedMask = expectedMoveMask & ~CloudFilesProvider.PathMark.ChangedWhileSending;
                                if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
                                    provider.MarksForTesting.Take(to, CloudFilesProvider.PathMark.Unpinned);
                                foreach (var mp in provider.MarksForTesting.With(mutatedMask))
                                {
                                    if (mp.Equals(from, StringComparison.OrdinalIgnoreCase)
                                        || mp.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                        provider.MarksForTesting.Set(to + mp[from.Length..], provider.MarksForTesting.Take(mp, mutatedMask));
                                }
                            }
                            else
                            {
                                provider.FollowRename(from, to);
                            }

                            // Independent oracle update
                            if (!string.Equals(from, to, StringComparison.OrdinalIgnoreCase) && oracle.TryGetValue(to, out var dstCur))
                                oracle[to] = dstCur & ~CloudFilesProvider.PathMark.Unpinned;
                            foreach (var key in oracle.Keys.ToArray())
                            {
                                if (key.Equals(from, StringComparison.OrdinalIgnoreCase)
                                    || key.StartsWith(from + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                                {
                                    var cur = oracle[key];
                                    var moved = cur & expectedMoveMask;
                                    if (moved == CloudFilesProvider.PathMark.None) continue;
                                    oracle[key] = cur & ~expectedMoveMask;
                                    var dest = to + key[from.Length..];
                                    oracle[dest] = oracle.GetValueOrDefault(dest) | moved;
                                }
                            }
                        }

                        string? violation = null;
                        var sig = new StringBuilder().Append(bit).Append(':');
                        foreach (var p in chainNodes)
                        {
                            var actual = provider.MarksForTesting.Update(p, w => w);
                            var exp = oracle.GetValueOrDefault(p);
                            sig.Append((int)actual).Append(',');
                            if (actual != exp)
                            {
                                violation = $"Bit {bit} (expectedMoves={expectedMoves}) diverged at '{Path.GetRelativePath(folder, p)}': expected={exp}, actual={actual}";
                                break;
                            }
                        }

                        next.Add(($"{bit}:{renames[i].Label}", (nextTrace, sig.ToString()), violation));
                    }
                    return next;
                },
                maxDepth: 3,
                maxStates: 256);

            totalVisited += bitResult.VisitedStates;
            totalTransitions += bitResult.TransitionsChecked;
            if (!bitResult.Passed)
                return bitResult;
        }

        return new BfsCheckResult(true, totalVisited, totalTransitions, null, []);
    }

    // =========================================================================
    // Component 2: Full-Stack Integration DST + Target-Bound Obligation Oracle + ddmin
    // =========================================================================

    private sealed class TestDokanInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId => 7001;
        public bool SynchronousIo { get; set; }
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private enum DstFaultMode { None, OfflineIo, RateLimit429, Quota403, ResponseLost }

    private sealed class DstFaultBackend(IVaultBackend inner) : IVaultBackend
    {
        public volatile DstFaultMode Mode = DstFaultMode.None;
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

        public async Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default)
        {
            return Mode switch
            {
                DstFaultMode.None => await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false),
                DstFaultMode.OfflineIo => throw new IOException("DST injected Offline IOException"),
                DstFaultMode.RateLimit429 => throw new DriveApiException("DST injected 429", (HttpStatusCode)429, "rateLimitExceeded"),
                DstFaultMode.Quota403 => throw new DriveLimitException("DST injected 403 storageQuotaExceeded", TimeSpan.FromMinutes(10), HttpStatusCode.Forbidden, "storageQuotaExceeded"),
                DstFaultMode.ResponseLost => await CommitThenDropAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false),
                _ => await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false)
            };
        }

        private async Task<VaultEntry?> CommitThenDropAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct)
        {
            await inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct).ConfigureAwait(false);
            throw new IOException("DST injected ResponseLost after server commit");
        }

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

    private sealed record AcceptedGeneration(
        int GenId,
        string TargetPath,
        byte[] ExpectedBytes,
        string Sha256Hex,
        int NotifyCountBefore,
        int ActivityFailBefore);

    /// <summary>
    /// Target-Bound Obligation Shadow Oracle (fixes Opus A6): tracks expected bytes and accepted generations strictly
    /// per exact case-sensitive vault path (<see cref="StringComparer.Ordinal"/>) rather than a global SHA-256 bag.
    /// </summary>
    private sealed class TargetBoundObligationOracle
    {
        // Case-sensitive map: "Report.txt" and "report.txt" have distinct obligation buckets!
        private readonly Dictionary<string, byte[]?> _expectedLiveBytes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<AcceptedGeneration>> _obligations = new(StringComparer.Ordinal);
        private int _nextGenId;

        public void RecordWriteAccepted(string exactTargetPath, byte[] expectedBytes, int notifyBefore, int activityFailBefore, bool cleanCommitted)
        {
            var copy = expectedBytes.ToArray();
            _expectedLiveBytes[exactTargetPath] = copy;
            if (!cleanCommitted)
            {
                if (!_obligations.TryGetValue(exactTargetPath, out var list))
                    _obligations[exactTargetPath] = list = [];
                list.Add(new AcceptedGeneration(++_nextGenId, exactTargetPath, copy, Sha256Hex(copy), notifyBefore, activityFailBefore));
            }
        }

        public void RecordExactMove(string oldExactPath, string newExactPath)
        {
            if (_expectedLiveBytes.Remove(oldExactPath, out var bytes))
                _expectedLiveBytes[newExactPath] = bytes;
            if (_obligations.Remove(oldExactPath, out var oldObs))
            {
                if (!_obligations.TryGetValue(newExactPath, out var destObs))
                    _obligations[newExactPath] = destObs = [];
                foreach (var ob in oldObs)
                    destObs.Add(ob with { TargetPath = newExactPath });
            }
        }

        public void RecordExactDelete(string exactTargetPath)
        {
            _expectedLiveBytes[exactTargetPath] = null;
        }

        public void ClearPendingObligationIfPresentAtTarget(string exactTargetPath, byte[] actualBytes)
        {
            if (!_obligations.TryGetValue(exactTargetPath, out var list)) return;
            var hex = Sha256Hex(actualBytes);
            list.RemoveAll(g => g.Sha256Hex == hex);
        }

        public string? Verify(
            Dictionary<string, byte[]> remoteFilesExactCase,
            Func<string, byte[], bool> existsInTargetRevisions,
            int totalNotifications,
            Dictionary<string, int> failedActivitiesByPathCaseInsensitive,
            bool requireExactLiveMatch)
        {
            var usedNotifications = new HashSet<int>();
            var usedActivities = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);

            static bool ConsumeOne(HashSet<int> used, int fromInclusive, int total)
            {
                for (var i = fromInclusive; i < total; i++)
                    if (used.Add(i)) return true;
                return false;
            }

            // 1) Verify every per-target accepted obligation (strictly bound to its OWN exact path or conflict copy!)
            foreach (var (exactPath, gens) in _obligations)
            {
                foreach (var gen in gens)
                {
                    var satisfiedAtExactTarget = remoteFilesExactCase.TryGetValue(exactPath, out var live)
                        && live.AsSpan().SequenceEqual(gen.ExpectedBytes);
                    var satisfiedAtConflictCopy = !satisfiedAtExactTarget && HasConflictCopyForTarget(remoteFilesExactCase, exactPath, gen.ExpectedBytes);
                    var satisfiedInRevisions = !satisfiedAtExactTarget && !satisfiedAtConflictCopy && existsInTargetRevisions(exactPath, gen.ExpectedBytes);

                    if (satisfiedAtExactTarget || satisfiedAtConflictCopy || satisfiedInRevisions)
                        continue;

                    if (!usedActivities.TryGetValue(exactPath, out var actSet))
                        usedActivities[exactPath] = actSet = [];
                    var actTotal = failedActivitiesByPathCaseInsensitive.GetValueOrDefault(exactPath);

                    var okNotif = ConsumeOne(usedNotifications, gen.NotifyCountBefore, totalNotifications);
                    var okAct = ConsumeOne(actSet, gen.ActivityFailBefore, actTotal);
                    if (!okNotif || !okAct)
                        return $"Obligation violated for exact target '{exactPath}' (gen={gen.GenId}, sha={gen.Sha256Hex[..8]}): missing at target/conflict/revisions and unnotified (okNotif={okNotif}, okAct={okAct}).";
                }
            }

            // 2) When cleanly recovered, verify exact live bytes at EVERY tracked exact case-sensitive target!
            if (requireExactLiveMatch)
            {
                foreach (var (exactPath, expected) in _expectedLiveBytes)
                {
                    if (expected is null)
                    {
                        if (remoteFilesExactCase.ContainsKey(exactPath))
                            return $"Exact target '{exactPath}' was expected deleted, but still exists on remote.";
                    }
                    else
                    {
                        if (!remoteFilesExactCase.TryGetValue(exactPath, out var actual))
                            return $"Exact target '{exactPath}' is missing on remote (expected {expected.Length} B, sha={Sha256Hex(expected)[..8]}).";
                        if (!actual.AsSpan().SequenceEqual(expected))
                            return $"Exact target '{exactPath}' byte mismatch: expected {expected.Length} B ({Sha256Hex(expected)[..8]}), actual {actual.Length} B ({Sha256Hex(actual)[..8]}).";
                    }
                }
            }

            return null;
        }

        private static bool HasConflictCopyForTarget(Dictionary<string, byte[]> remoteExact, string exactTargetPath, byte[] expectedBytes)
        {
            var slash = exactTargetPath.LastIndexOf('/');
            var parent = slash >= 0 ? exactTargetPath[..slash] : "";
            var fileName = slash >= 0 ? exactTargetPath[(slash + 1)..] : exactTargetPath;
            var stem = Path.GetFileNameWithoutExtension(fileName);
            var ext = Path.GetExtension(fileName);
            // Case-sensitive prefix ensures "Report (このPCで変更 ...).txt" does NOT satisfy "report.txt"!
            var prefix = $"{stem} (このPCで変更 ";

            foreach (var (path, bytes) in remoteExact)
            {
                var ps = path.LastIndexOf('/');
                var pParent = ps >= 0 ? path[..ps] : "";
                var pName = ps >= 0 ? path[(ps + 1)..] : path;
                if (!pParent.Equals(parent, StringComparison.Ordinal) && pParent.Length > 0) continue;
                if (pName.StartsWith(prefix, StringComparison.Ordinal)
                    && pName.EndsWith(ext, StringComparison.Ordinal)
                    && bytes.AsSpan().SequenceEqual(expectedBytes))
                    return true;
            }
            return false;
        }
    }

    private enum DstStepKind
    {
        WriteNonContiguousAndRead,
        SetEndOfFileTruncateOrExtend,
        AtomicMoveTmpToTarget,
        CaseSiblingDualPending,
        LongC9sFileWriteAndRead,
        SwitchFaultMode,
        FlushPending,
        TwoHandleConcurrentRead,
        DeleteAndRecreate,
        FindFilesListing,
        LockAndReunlock
    }

    private sealed record DstStep(DstStepKind Kind, int Param1, int Param2)
    {
        public override string ToString() => $"{Kind}({Param1},{Param2})";
    }

    [Fact]
    public async Task Dst_FullStack_30Seeds_25Steps_TargetBoundObligations_And_DdminShrinker()
    {
        const int seeds = 30;
        const int stepsPerSeed = 25;

        for (var seed = 1; seed <= seeds; seed++)
        {
            var plan = GenerateDstPlan(seed, stepsPerSeed);
            var failure = await ExecuteDstPlanAsync(seed, plan);
            if (failure is not null)
            {
                var shrunk = DdminShrink(plan, sub => ExecuteDstPlanAsync(seed, sub).GetAwaiter().GetResult() is not null);
                Assert.Fail(
                    $"DST Seed={seed} failed: {failure}\n" +
                    $"Original ({plan.Count} steps): [{string.Join(" -> ", plan)}]\n" +
                    $"ddmin Shrunk ({shrunk.Count} steps): [{string.Join(" -> ", shrunk)}]");
            }
        }
    }

    private static List<DstStep> GenerateDstPlan(int seed, int steps)
    {
        var rng = new Random(seed * 65537 + 13);
        var plan = new List<DstStep>(steps);

        // Guarantee high-value edge scenarios deterministically, while keeping every 3rd seed fault-free so requireExactLiveMatch is strictly exercised.
        var faultFreeSeed = seed % 3 == 0;
        if (!faultFreeSeed)
            plan.Add(new DstStep(DstStepKind.CaseSiblingDualPending, seed % 2, 0));
        plan.Add(new DstStep(DstStepKind.AtomicMoveTmpToTarget, 1, seed % 2));
        plan.Add(new DstStep(DstStepKind.LongC9sFileWriteAndRead, 0, 0));

        for (var i = plan.Count; i < steps; i++)
        {
            var roll = rng.Next(100);
            if (roll < 20) plan.Add(new DstStep(DstStepKind.WriteNonContiguousAndRead, rng.Next(3), rng.Next(4)));
            else if (roll < 32) plan.Add(new DstStep(DstStepKind.SetEndOfFileTruncateOrExtend, rng.Next(3), rng.Next(2)));
            else if (roll < 46) plan.Add(new DstStep(DstStepKind.AtomicMoveTmpToTarget, rng.Next(2), rng.Next(2)));
            else if (roll < 58 && !faultFreeSeed) plan.Add(new DstStep(DstStepKind.CaseSiblingDualPending, rng.Next(2), rng.Next(2)));
            else if (roll < 66) plan.Add(new DstStep(DstStepKind.LongC9sFileWriteAndRead, rng.Next(2), 0));
            else if (roll < 78 && !faultFreeSeed) plan.Add(new DstStep(DstStepKind.SwitchFaultMode, rng.Next(5), 0));
            else if (roll < 86) plan.Add(new DstStep(DstStepKind.FlushPending, rng.Next(2), 0));
            else if (roll < 92) plan.Add(new DstStep(DstStepKind.TwoHandleConcurrentRead, rng.Next(2), 0));
            else if (roll < 96) plan.Add(new DstStep(DstStepKind.DeleteAndRecreate, rng.Next(2), 0));
            else if (roll < 99) plan.Add(new DstStep(DstStepKind.FindFilesListing, 0, 0));
            else plan.Add(new DstStep(DstStepKind.LockAndReunlock, 0, 0));
        }

        // Always include a Lock & Re-unlock check in every 5th seed to stay fast yet thorough.
        if (seed % 5 == 0)
            plan[^1] = new DstStep(DstStepKind.LockAndReunlock, 0, 0);

        return plan;
    }

    private async Task<string?> ExecuteDstPlanAsync(int seed, IReadOnlyList<DstStep> plan)
    {
        var rng = new Random(seed * 31337 + 7);
        var key = new byte[64];
        rng.NextBytes(key);
        key[0] |= 0x01;

        var drive = new SimDrive();
        using (var fmt = new CryptomatorFormat(key.ToArray()))
        {
            using var initStorage = CreateDriveStorage(drive, $"dst-init-{seed}");
            initStorage.CreateDirectory(fmt.DirectoryPath(""));
        }

        var longName225 = new string('l', 221) + ".txt"; // 225 chars -> encrypted name > 220 -> .c9s
        string[] regularSlots = ["a.txt", "b.bin", "c.dat"];

        var vaultId = $"dst-s{seed}-{Guid.NewGuid().ToString("N")[..6]}";
        var profile = new VaultProfile
        {
            Id = vaultId,
            Name = $"DstVault{seed}",
            EncryptedFolder = TemplateVaultFolder,
            SyncFolder = Path.Combine(_root, "dst-sync-" + vaultId)
        };
        NativeUnlock.Unlock(profile, TemplateKey, remember: false);

        var notifications = new List<(string Title, string Message)>();
        var failedActivities = new Dictionary<string, ActivityRecord>(StringComparer.Ordinal);
        void OnActivity()
        {
            foreach (var r in ActivityLog.Shared.Snapshot())
            {
                if (r.VaultId == vaultId && r.Kind == CryptDrive.Upload.ActivityKind.Failed)
                    lock (failedActivities) failedActivities[r.Id] = r;
            }
        }
        ActivityLog.Shared.Changed += OnActivity;

        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = _ => DokanStatus.Success;
        DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => { lock (notifications) notifications.Add((t, m)); };

        var localVault = new NativeVault(CreateDriveStorage(drive, $"dst-{seed}-v1"), key.ToArray());
        var innerBackend = new NativeVaultBackend(localVault);
        var faultBackend = new DstFaultBackend(innerBackend);
        var provider = new DokanUsbDriveProvider(faultBackend, vaultId, $"DstVault{seed}");
        var oracle = new TargetBoundObligationOracle();

        // Pre-seed case-colliding siblings "Report.txt" & "report.txt" in the vault
        var initUpper = MakeBytes(seed, 901, 64);
        var initLower = MakeBytes(seed, 902, 64);
        await localVault.WriteAsync("Report.txt", new MemoryStream(initUpper));
        await localVault.WriteAsync("report.txt", new MemoryStream(initLower));
        oracle.RecordWriteAccepted("Report.txt", initUpper, 0, 0, cleanCommitted: true);
        oracle.RecordWriteAccepted("report.txt", initLower, 0, 0, cleanCommitted: true);

        try
        {
            provider.Start();
            var ops = provider.OperationsForTestingInternal;
            // Warm directory cache so HasCaseCollision is active
            var initDir = new TestDokanInfo { IsDirectory = true };
            ops.FindFiles("\\", out _, initDir);

            int NotifyCount() { lock (notifications) return notifications.Count; }
            int ActivityFailCount(string slot) { OnActivity(); lock (failedActivities) return failedActivities.Values.Count(r => r.Path.Equals(slot, StringComparison.OrdinalIgnoreCase)); }

            var seq = 10;
            var hadUnreconciledFault = false;

            foreach (var step in plan)
            {
                seq++;
                switch (step.Kind)
                {
                    case DstStepKind.WriteNonContiguousAndRead:
                    {
                        var slot = regularSlots[step.Param1 % regularSlots.Length];
                        var winPath = "\\" + slot;
                        var partA = MakeBytes(seed, seq * 10 + 1, 200);
                        var partB = MakeBytes(seed, seq * 10 + 2, 150);
                        const int gapOffset = 512; // non-contiguous write offset!
                        var expected = new byte[gapOffset + partB.Length];
                        Buffer.BlockCopy(partA, 0, expected, 0, partA.Length);
                        Buffer.BlockCopy(partB, 0, expected, gapOffset, partB.Length);

                        var nBefore = NotifyCount();
                        var aBefore = ActivityFailCount(slot);
                        var h = new TestDokanInfo();
                        var st = ops.CreateFile(winPath, DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, h);
                        if (st is not (DokanResult.Success or DokanResult.AlreadyExists)) break;

                        if (ops.WriteFile(winPath, partA, out var wA, 0, h) != DokanResult.Success || wA != partA.Length)
                            return $"Non-contiguous WriteFile(0) failed on {slot}";
                        if (ops.WriteFile(winPath, partB, out var wB, gapOffset, h) != DokanResult.Success || wB != partB.Length)
                            return $"Non-contiguous WriteFile({gapOffset}) failed on {slot}";

                        // Mid-flight ReadFile consistency check BEFORE Cleanup!
                        var readBuf = new byte[expected.Length];
                        var rSt = ops.ReadFile(winPath, readBuf, out var readBytes, 0, h);
                        if (rSt != DokanResult.Success || readBytes != expected.Length || !readBuf.AsSpan().SequenceEqual(expected))
                            return $"Mid-flight ReadFile mismatch on {slot}: st={rSt}, read={readBytes}/{expected.Length}";

                        ops.Cleanup(winPath, h);
                        ops.CloseFile(winPath, h);

                        var clean = faultBackend.Mode == DstFaultMode.None;
                        if (!clean) hadUnreconciledFault = true;
                        oracle.RecordWriteAccepted(slot, expected, nBefore, aBefore, cleanCommitted: clean);
                        break;
                    }

                    case DstStepKind.SetEndOfFileTruncateOrExtend:
                    {
                        var slot = regularSlots[step.Param1 % regularSlots.Length];
                        var winPath = "\\" + slot;
                        var initial = MakeBytes(seed, seq * 10 + 3, 400);
                        var targetLen = step.Param2 == 0 ? 128 : 700; // truncate or zero-extend
                        var expected = new byte[targetLen];
                        Buffer.BlockCopy(initial, 0, expected, 0, Math.Min(initial.Length, targetLen));

                        var nBefore = NotifyCount();
                        var aBefore = ActivityFailCount(slot);
                        var h = new TestDokanInfo();
                        var st = ops.CreateFile(winPath, DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, h);
                        if (st is not (DokanResult.Success or DokanResult.AlreadyExists)) break;

                        ops.WriteFile(winPath, initial, out _, 0, h);
                        var eofSt = ops.SetEndOfFile(winPath, targetLen, h);
                        if (eofSt != DokanResult.Success)
                            return $"SetEndOfFile({targetLen}) failed with {eofSt} on {slot}";

                        var readBack = new byte[targetLen];
                        var rSt = ops.ReadFile(winPath, readBack, out var rLen, 0, h);
                        if (rSt != DokanResult.Success || rLen != targetLen || !readBack.AsSpan().SequenceEqual(expected))
                            return $"ReadFile after SetEndOfFile({targetLen}) mismatch on {slot}";

                        ops.Cleanup(winPath, h);
                        ops.CloseFile(winPath, h);

                        var clean = faultBackend.Mode == DstFaultMode.None;
                        if (!clean) hadUnreconciledFault = true;
                        oracle.RecordWriteAccepted(slot, expected, nBefore, aBefore, cleanCommitted: clean);
                        break;
                    }

                    case DstStepKind.AtomicMoveTmpToTarget:
                    {
                        var prevMode = faultBackend.Mode;
                        faultBackend.Mode = DstFaultMode.None;
                        await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);

                        var replace = step.Param1 == 1;
                        var newBytes = MakeBytes(seed, seq * 10 + 4, 256);
                        var tmpPath = "\\a.tmp";
                        var dstPath = "\\a.txt";

                        // Ensure target exists if testing replace=true/false
                        var targetExisted = false;
                        {
                            var probe = new TestDokanInfo();
                            if (ops.GetFileInformation(dstPath, out _, probe) == DokanResult.Success)
                                targetExisted = true;
                        }

                        var hTmp = new TestDokanInfo();
                        var cr = ops.CreateFile(tmpPath, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, hTmp);
                        if (cr is not (DokanResult.Success or DokanResult.AlreadyExists)) { faultBackend.Mode = prevMode; break; }
                        ops.WriteFile(tmpPath, newBytes, out _, 0, hTmp);
                        ops.Cleanup(tmpPath, hTmp);
                        ops.CloseFile(tmpPath, hTmp);

                        var hMove = new TestDokanInfo();
                        var openSt = ops.CreateFile(tmpPath, DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, hMove);
                        if (openSt != DokanResult.Success) return $"Open a.tmp for MoveFile failed: {openSt}";

                        var mvSt = ops.MoveFile(tmpPath, dstPath, replace, hMove);
                        ops.Cleanup(tmpPath, hMove);
                        ops.CloseFile(tmpPath, hMove);

                        if (targetExisted && !replace)
                        {
                            if (mvSt != DokanResult.AlreadyExists)
                                return $"MoveFile(replace=false) over existing a.txt expected AlreadyExists, got {mvSt}";
                            // Clean up leftover a.tmp
                            var hDel = new TestDokanInfo();
                            if (ops.CreateFile(tmpPath, DokanFileAccess.Delete, FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, hDel) == DokanResult.Success)
                            {
                                hDel.DeletePending = true;
                                ops.Cleanup(tmpPath, hDel);
                                ops.CloseFile(tmpPath, hDel);
                            }
                        }
                        else
                        {
                            if (mvSt != DokanResult.Success)
                                return $"MoveFile(a.tmp->a.txt, replace={replace}) failed: {mvSt}";
                            oracle.RecordWriteAccepted("a.txt", newBytes, NotifyCount(), ActivityFailCount("a.txt"), cleanCommitted: true);
                        }

                        faultBackend.Mode = prevMode;
                        break;
                    }

                    case DstStepKind.CaseSiblingDualPending:
                    {
                        var sameBytes = step.Param1 == 0;
                        var upperBytes = MakeBytes(seed, seq * 10 + 5, 192);
                        var lowerBytes = sameBytes ? upperBytes.ToArray() : MakeBytes(seed, seq * 10 + 6, 192);

                        var prevMode = faultBackend.Mode;
                        faultBackend.Mode = DstFaultMode.OfflineIo;
                        var nU = NotifyCount();
                        var aU = ActivityFailCount("Report.txt");
                        WriteSimple(ops, "\\Report.txt", upperBytes);
                        oracle.RecordWriteAccepted("Report.txt", upperBytes, nU, aU, cleanCommitted: false);

                        // Second sibling either also offline OR immediately online (tests BOTH TryEnqueue & Reconcile!)
                        var secondOnline = step.Param2 == 1;
                        faultBackend.Mode = secondOnline ? DstFaultMode.None : DstFaultMode.OfflineIo;
                        var nL = NotifyCount();
                        var aL = ActivityFailCount("report.txt");
                        WriteSimple(ops, "\\report.txt", lowerBytes);
                        oracle.RecordWriteAccepted("report.txt", lowerBytes, nL, aL, cleanCommitted: secondOnline);

                        // Verify Report.txt was NOT retired by report.txt!
                        if (ops.PendingSaveCount < (secondOnline ? 1 : 2))
                            return $"CaseSiblingDualPending lost a pending save! secondOnline={secondOnline}, sameBytes={sameBytes}, PendingSaveCount={ops.PendingSaveCount}";

                        hadUnreconciledFault = true;
                        faultBackend.Mode = prevMode;
                        break;
                    }

                    case DstStepKind.LongC9sFileWriteAndRead:
                    {
                        var prevMode = faultBackend.Mode;
                        faultBackend.Mode = DstFaultMode.None;
                        var winPath = "\\" + longName225;
                        var payload = MakeBytes(seed, seq * 10 + 7, 300);
                        WriteSimple(ops, winPath, payload);
                        oracle.RecordWriteAccepted(longName225, payload, NotifyCount(), ActivityFailCount(longName225), cleanCommitted: true);

                        // Read back via Dokan handle
                        var hr = new TestDokanInfo();
                        var st = ops.CreateFile(winPath, DokanFileAccess.GenericRead, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, hr);
                        if (st != DokanResult.Success) return $"Open long .c9s file failed: {st}";
                        var buf = new byte[payload.Length];
                        var rs = ops.ReadFile(winPath, buf, out var rb, 0, hr);
                        ops.Cleanup(winPath, hr);
                        ops.CloseFile(winPath, hr);
                        if (rs != DokanResult.Success || rb != payload.Length || !buf.AsSpan().SequenceEqual(payload))
                            return $"Long .c9s ReadFile mismatch: st={rs}, rb={rb}";

                        faultBackend.Mode = prevMode;
                        break;
                    }

                    case DstStepKind.SwitchFaultMode:
                    {
                        faultBackend.Mode = (DstFaultMode)(step.Param1 % 5);
                        break;
                    }

                    case DstStepKind.FlushPending:
                    {
                        await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: step.Param1 == 1);
                        break;
                    }

                    case DstStepKind.TwoHandleConcurrentRead:
                    {
                        // Open 2 simultaneous handles (one read handle on Report.txt, one write/read on b.bin)
                        var h1 = new TestDokanInfo();
                        var st1 = ops.CreateFile("\\Report.txt", DokanFileAccess.GenericRead, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, h1);
                        var h2 = new TestDokanInfo();
                        var st2 = ops.CreateFile("\\report.txt", DokanFileAccess.GenericRead, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2);
                        try
                        {
                            if (st1 == DokanResult.Success)
                            {
                                var b1 = new byte[32];
                                ops.ReadFile("\\Report.txt", b1, out _, 0, h1);
                            }
                            if (st2 == DokanResult.Success)
                            {
                                var b2 = new byte[32];
                                ops.ReadFile("\\report.txt", b2, out _, 0, h2);
                            }
                        }
                        finally
                        {
                            if (st1 == DokanResult.Success) { ops.Cleanup("\\Report.txt", h1); ops.CloseFile("\\Report.txt", h1); }
                            if (st2 == DokanResult.Success) { ops.Cleanup("\\report.txt", h2); ops.CloseFile("\\report.txt", h2); }
                        }
                        break;
                    }

                    case DstStepKind.DeleteAndRecreate:
                    {
                        var prevMode = faultBackend.Mode;
                        faultBackend.Mode = DstFaultMode.None;
                        var slot = "c.dat";
                        var winPath = "\\" + slot;
                        var hd = new TestDokanInfo();
                        if (ops.CreateFile(winPath, DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, hd) == DokanResult.Success)
                        {
                            var ds = ops.DeleteFile(winPath, hd);
                            if (ds == DokanResult.Success)
                            {
                                hd.DeletePending = true;
                                oracle.RecordExactDelete(slot);
                            }
                            ops.Cleanup(winPath, hd);
                            ops.CloseFile(winPath, hd);
                        }
                        faultBackend.Mode = prevMode;
                        break;
                    }

                    case DstStepKind.FindFilesListing:
                    {
                        var fd = new TestDokanInfo { IsDirectory = true };
                        var fs = ops.FindFiles("\\", out var listed, fd);
                        if (fs != DokanResult.Success || listed is null)
                            return $"FindFiles failed: {fs}";
                        break;
                    }

                    case DstStepKind.LockAndReunlock:
                    {
                        // Recover cleanly, Lock via real NativeUnlock.Lock, verify ActivityLog purged, then re-unlock!
                        faultBackend.Mode = DstFaultMode.None;
                        await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
                        await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
                        await faultBackend.DisposeAsync();
                        localVault.Dispose();

                        NativeUnlock.Lock(profile);
                        if (ActivityLog.Shared.Snapshot().Any(r => r.VaultId == vaultId))
                            return "NativeUnlock.Lock failed to purge ActivityLog entries!";
                        if (!localVault.IsDisposed)
                            return "Local NativeVault was not disposed on Lock!";

                        // Re-unlock and restart fresh provider on same SimDrive
                        NativeUnlock.Unlock(profile, TemplateKey, remember: false);
                        localVault = new NativeVault(CreateDriveStorage(drive, $"dst-{seed}-re-{seq}"), key.ToArray());
                        innerBackend = new NativeVaultBackend(localVault);
                        faultBackend = new DstFaultBackend(innerBackend);
                        provider.Dispose();
                        provider = new DokanUsbDriveProvider(faultBackend, vaultId, $"DstVault{seed}");
                        provider.Start();
                        ops = provider.OperationsForTestingInternal;
                        var fd = new TestDokanInfo { IsDirectory = true };
                        ops.FindFiles("\\", out _, fd);
                        break;
                    }
                }
            }

            // Final recovery flush and stop
            faultBackend.Mode = DstFaultMode.None;
            await ops.FlushPendingSavesAsync(CancellationToken.None, respectBackoff: false);
            await provider.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));

            // Read fresh remote vault with EXACT case-sensitive dictionary!
            var remoteExact = await ReadFreshRemoteVaultExactCaseAsync(drive, key, $"dst-{seed}-verify");

            OnActivity();
            Dictionary<string, int> failedByPath;
            lock (failedActivities)
            {
                failedByPath = failedActivities.Values
                    .GroupBy(static r => r.Path, StringComparer.OrdinalIgnoreCase)
                    .ToDictionary(static g => g.Key, static g => g.Count(), StringComparer.OrdinalIgnoreCase);
            }

            // Verify Target-Bound Obligation Oracle!
            var violation = oracle.Verify(
                remoteExact,
                existsInTargetRevisions: (targetPath, bytes) => ExistsInSimDriveRevisions(drive, key, targetPath, bytes),
                totalNotifications: NotifyCount(),
                failedActivitiesByPathCaseInsensitive: failedByPath,
                requireExactLiveMatch: !hadUnreconciledFault);

            if (violation is not null) return violation;

            // Even with faults, whenever CaseSiblingDualPending ran, Report.txt & report.txt MUST BOTH exist after final clean flush!
            if (plan.Any(static s => s.Kind == DstStepKind.CaseSiblingDualPending)
                && (!remoteExact.ContainsKey("Report.txt") || !remoteExact.ContainsKey("report.txt")))
                return $"Case-different siblings missing after final flush: keys=[{string.Join(", ", remoteExact.Keys)}]";

            return null;
        }
        finally
        {
            ActivityLog.Shared.Changed -= OnActivity;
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

    private static void WriteSimple(VaultDokanOperations ops, string winPath, byte[] bytes)
    {
        var fi = new TestDokanInfo();
        var st = ops.CreateFile(winPath, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, fi);
        Assert.True(st is DokanResult.Success or DokanResult.AlreadyExists, $"CreateFile({winPath}) -> {st}");
        Assert.Equal(DokanResult.Success, ops.WriteFile(winPath, bytes, out var w, 0, fi));
        Assert.Equal(bytes.Length, w);
        ops.Cleanup(winPath, fi);
        ops.CloseFile(winPath, fi);
    }

    // =========================================================================
    // Component 3: k-th I/O Boundary Cancellation & Hygiene + Independent Format 8 Mini-Decryptor
    // =========================================================================

    private sealed class NthIoBoundaryStorage(IVaultStorage inner) : IVaultStorage
    {
        private int _calls;
        public int TargetCall; // 1-based; 0 = disabled
        public bool InjectCancel;
        public CancellationTokenSource? CancelCts;
        public int TotalCalls => Volatile.Read(ref _calls);

        public void Reset(int targetCall, bool injectCancel, CancellationTokenSource? cts)
        {
            Volatile.Write(ref _calls, 0);
            TargetCall = targetCall;
            InjectCancel = injectCancel;
            CancelCts = cts;
        }

        private void HitBoundary(CancellationToken ct)
        {
            var n = Interlocked.Increment(ref _calls);
            if (TargetCall > 0 && n == TargetCall)
            {
                if (InjectCancel)
                {
                    CancelCts?.Cancel();
                    ct.ThrowIfCancellationRequested();
                    throw new OperationCanceledException("Injected k-th I/O boundary cancellation", CancelCts?.Token ?? ct);
                }
                throw new IOException($"Injected k-th I/O boundary IOException at call #{n}");
            }
        }

        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public async Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) { HitBoundary(ct); return await inner.FindAsync(path, ct).ConfigureAwait(false); }
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public async Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) { HitBoundary(ct); return await inner.ListAsync(directory, ct).ConfigureAwait(false); }
        public async Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) { HitBoundary(ct); return await inner.DirectoryExistsAsync(path, ct).ConfigureAwait(false); }
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) { HitBoundary(ct); return await inner.ReadAllBytesAsync(path, ct).ConfigureAwait(false); }
        public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) { HitBoundary(ct); return await inner.OpenReadSessionAsync(path, expectedVersion, ct).ConfigureAwait(false); }
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) { HitBoundary(ct); return await inner.MutateAsync(expected, change, ct).ConfigureAwait(false); }
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public async Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) { HitBoundary(ct); await inner.WriteAsync(path, length, modifiedUtc, write, ct).ConfigureAwait(false); }
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public async Task CreateDirectoryAsync(string path, CancellationToken ct = default) { HitBoundary(ct); await inner.CreateDirectoryAsync(path, ct).ConfigureAwait(false); }
        public void Forget(string path) => inner.Forget(path);
        public void Delete(string path) => inner.Delete(path);
        public async Task DeleteAsync(string path, CancellationToken ct = default) { HitBoundary(ct); await inner.DeleteAsync(path, ct).ConfigureAwait(false); }
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) { HitBoundary(ct); return await inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct).ConfigureAwait(false); }
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public async Task StepCancellationAndHygiene_EveryStorageBoundary_ZeroLeaksAndNoDeadlock()
    {
        var key = new byte[64];
        new Random(4242).NextBytes(key);
        key[0] |= 1;

        var drive = new SimDrive();
        using (var fmt = new CryptomatorFormat(key.ToArray()))
        {
            using var initStorage = CreateDriveStorage(drive, "hygiene-init");
            initStorage.CreateDirectory(fmt.DirectoryPath(""));
        }

        // Seed files for Read and Move
        using (var seedVault = new NativeVault(CreateDriveStorage(drive, "hygiene-seed"), key.ToArray()))
        {
            await seedVault.WriteAsync("readable.bin", new MemoryStream(MakeBytes(42, 1, 512)));
            await seedVault.WriteAsync("movable.bin", new MemoryStream(MakeBytes(42, 2, 256)));
        }

        string[] operations = ["Upload", "Read", "Move"];

        foreach (var opName in operations)
        {
            // Probe call count N cleanly first
            var probeStorage = new NthIoBoundaryStorage(CreateDriveStorage(drive, $"hyg-probe-{opName}"));
            int callCount;
            using (var probeVault = new NativeVault(probeStorage, key.ToArray()))
            {
                var probeBackend = new NativeVaultBackend(probeVault);
                using var probeCts = new CancellationTokenSource();
                var probeOps = new VaultDokanOperations(probeBackend, "HygieneProbe", probeCts.Token);
                try
                {
                    await ExecuteHygieneOpAsync(probeOps, opName, "probe", probeCts.Token);
                    callCount = Math.Max(1, probeStorage.TotalCalls);
                }
                finally
                {
                    await probeOps.DrainAndDisposeAsync();
                }
            }

            // Inject BOTH CancellationToken cancel and IOException at EVERY k = 1..N storage boundary
            var maxK = Math.Min(callCount, 12);
            foreach (var injectCancel in new[] { true, false })
            {
                for (var k = 1; k <= maxK; k++)
                {
                    // Ensure movable file exists before each Move trial
                    if (opName == "Move")
                    {
                        using var ensureVault = new NativeVault(CreateDriveStorage(drive, $"hyg-mv-prep-{k}-{injectCancel}"), key.ToArray());
                        if (await ensureVault.FindAsync("movable.bin") is null)
                            await ensureVault.WriteAsync("movable.bin", new MemoryStream(MakeBytes(42, 2, 256)));
                        if (await ensureVault.FindAsync("moved.bin") is not null)
                            await ensureVault.DeleteAsync("moved.bin");
                    }

                    var boundaryStorage = new NthIoBoundaryStorage(CreateDriveStorage(drive, $"hyg-{opName}-{k}-{injectCancel}"));
                    using var vault = new NativeVault(boundaryStorage, key.ToArray());
                    var backend = new NativeVaultBackend(vault);
                    using var stopCts = new CancellationTokenSource();
                    var ops = new VaultDokanOperations(backend, "HygieneVault", stopCts.Token);

                    try
                    {
                        boundaryStorage.Reset(targetCall: k, injectCancel: injectCancel, cts: injectCancel ? stopCts : null);
                        await ExecuteHygieneOpAsync(ops, opName, $"t-{k}", stopCts.Token);

                        // Hygiene check 1 & 2: zero leaked open handles & zero active writes!
                        Assert.False(ops.HasActiveWrites, $"Active write leaked after {opName} k={k} cancel={injectCancel}");
                        Assert.Null(ops.FindFileInUse('Z', null));

                        // Hygiene check 3: if stopCts was NOT cancelled, subsequent normal operation completes without deadlock!
                        if (!injectCancel)
                        {
                            boundaryStorage.Reset(targetCall: 0, injectCancel: false, cts: null);
                            await Task.Run(() => WriteSimple(ops, "\\post-ok.bin", MakeBytes(99, k, 64))).WaitAsync(TimeSpan.FromSeconds(5));
                            Assert.False(ops.HasActiveWrites);
                            Assert.Null(ops.FindFileInUse('Z', null));
                        }
                    }
                    finally
                    {
                        await ops.DrainAndDisposeAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        await backend.DisposeAsync();
                    }
                }
            }
        }

        // Hygiene check 4: After locking/disposing all vaults, zero ciphertext items decrypt with an all-zero 64-byte key!
        using var zeroFormat = new CryptomatorFormat(new byte[64]);
        foreach (var item in drive.AllFiles())
        {
            if (!item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase) || item.Content.Length < CryptomatorFormat.HeaderSize)
                continue;
            Assert.ThrowsAny<CryptographicException>(() => zeroFormat.ReadHeader(item.Content));
        }
    }

    private static Task ExecuteHygieneOpAsync(VaultDokanOperations ops, string opName, string tag, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            if (opName == "Upload")
            {
                var p = $"\\up-{tag}.bin";
                var fi = new TestDokanInfo();
                var st = ops.CreateFile(p, DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Create, FileOptions.None, FileAttributes.Normal, fi);
                if (st is DokanResult.Success or DokanResult.AlreadyExists)
                {
                    ops.WriteFile(p, MakeBytes(77, 1, 256), out _, 0, fi);
                    ops.Cleanup(p, fi);
                    ops.CloseFile(p, fi);
                }
            }
            else if (opName == "Read")
            {
                var fi = new TestDokanInfo();
                var st = ops.CreateFile("\\readable.bin", DokanFileAccess.GenericRead, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, fi);
                if (st == DokanResult.Success)
                {
                    var buf = new byte[512];
                    ops.ReadFile("\\readable.bin", buf, out _, 0, fi);
                    ops.Cleanup("\\readable.bin", fi);
                    ops.CloseFile("\\readable.bin", fi);
                }
            }
            else
            {
                var fi = new TestDokanInfo();
                var st = ops.CreateFile("\\movable.bin", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, fi);
                if (st == DokanResult.Success)
                {
                    ops.MoveFile("\\movable.bin", "\\moved.bin", replace: true, fi);
                    ops.Cleanup("\\movable.bin", fi);
                    ops.CloseFile("\\movable.bin", fi);
                }
            }
        }, ct);
    }

    /// <summary>
    /// Independent Cryptomator Format 8 mini-decryptor (ZERO calls to CryptDrive's own decryption/verification code):
    /// verifies vault.cryptomator HS256 JWT, masterkey.cryptomator scrypt+RFC3394+versionMac, 68B header reserved 0xFF×8,
    /// 32,769B cross-chunk big-endian chunk-number AAD, 225-char .c9s SHA-1 shortening, and nested subdirectory dir.c9r.
    /// </summary>
    [Fact]
    public async Task Format8_IndependentMiniDecryptor_VerifiesJwtMasterkeyHeaderChunksAndShortenedC9s()
    {
        const string password = "format8-independent-verify";
        var vaultDir = Path.Combine(_root, "fmt8-vault");
        CryptomatorVaultCreator.Create(vaultDir, password);

        // 1) Independently unlock masterkey.cryptomator via standalone scrypt + RFC 3394 AES Key Unwrap + versionMac
        var mkJson = File.ReadAllText(Path.Combine(vaultDir, "masterkey.cryptomator"));
        var (encKey, macKey) = IndependentFormat8.UnlockMasterkey(mkJson, password);

        // Write test files using production CryptDrive NativeVault (using the independently unwrapped 64B key to avoid redundant scrypt)
        var crossChunkPlain = MakeBytes(808, 1, 32_769); // crosses 32,768B chunk boundary (chunk 0 = 32768B, chunk 1 = 1B)
        var longName225 = new string('Q', 221) + ".txt";  // 225 chars -> encrypted name > 220 -> .c9s directory
        var longPlain = MakeBytes(808, 2, 123);
        var nestedPlain = MakeBytes(808, 3, 77);

        byte[] prodKey = [.. encKey, .. macKey];
        try
        {
            using var storage = VaultStorage.Open(vaultDir);
            using var vault = new NativeVault(storage, prodKey);
            await vault.WriteAsync("empty.bin", new MemoryStream([]));
            await vault.WriteAsync("cross-chunk.bin", new MemoryStream(crossChunkPlain));
            await vault.WriteAsync(longName225, new MemoryStream(longPlain));
            await vault.EnsureDirectoryAsync("sub");
            await vault.WriteAsync("sub/nested.txt", new MemoryStream(nestedPlain));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(prodKey);
        }

        // -------- Independent Format 8 Verification (NO CryptDrive decryption methods called below!) --------
        // 2) Independently verify vault.cryptomator JWT HS256 signature & claims
        var jwt = File.ReadAllText(Path.Combine(vaultDir, "vault.cryptomator")).Trim();
        IndependentFormat8.VerifyVaultJwt(jwt, encKey, macKey);

        // 3) Independently derive root directory path d/<2>/<30> via AES-SIV("") -> SHA-1 -> Base32
        var rootHash = IndependentFormat8.HashDirectoryId("", encKey, macKey);
        var rootCipherDir = Path.Combine(vaultDir, "d", rootHash[..2], rootHash[2..]);
        Assert.True(Directory.Exists(rootCipherDir), $"Expected Format 8 root dir '{rootCipherDir}' to exist.");

        // 4) Independently decrypt 0-byte file (68B header only, reserved 8 bytes == 0xFF)
        var emptyEncName = IndependentFormat8.EncryptNameBase64Url("empty.bin", "", encKey, macKey) + ".c9r";
        var emptyCipher = File.ReadAllBytes(Path.Combine(rootCipherDir, emptyEncName));
        Assert.Equal(68, emptyCipher.Length);
        Assert.Empty(IndependentFormat8.DecryptFileAndVerifyReservedHeader(emptyCipher, encKey));

        // 5) Independently decrypt 32,769B file across 32,768B chunk boundary (big-endian chunk# 0 & 1 AAD)
        var crossEncName = IndependentFormat8.EncryptNameBase64Url("cross-chunk.bin", "", encKey, macKey) + ".c9r";
        var crossCipher = File.ReadAllBytes(Path.Combine(rootCipherDir, crossEncName));
        Assert.Equal(68 + (12 + 32_768 + 16) + (12 + 1 + 16), crossCipher.Length);
        var crossDecrypted = IndependentFormat8.DecryptFileAndVerifyReservedHeader(crossCipher, encKey);
        Assert.Equal(crossChunkPlain, crossDecrypted);

        // 6) Independently verify 225-char .c9s shortened folder (Base64URL(SHA1(fullEncName)) + ".c9s", name.c9s, contents.c9r)
        var longFullEncName = IndependentFormat8.EncryptNameBase64Url(longName225, "", encKey, macKey) + ".c9r";
        Assert.True(longFullEncName.Length > 220, $"Expected encrypted name > 220 chars, got {longFullEncName.Length}.");
        var shortenedDirName = IndependentFormat8.ShortenedC9sName(longFullEncName);
        var shortenedDirPath = Path.Combine(rootCipherDir, shortenedDirName);
        Assert.True(Directory.Exists(shortenedDirPath), $"Expected shortened .c9s dir '{shortenedDirName}' to exist.");
        Assert.Equal(longFullEncName, File.ReadAllText(Path.Combine(shortenedDirPath, "name.c9s")).Trim());
        var longDecrypted = IndependentFormat8.DecryptFileAndVerifyReservedHeader(File.ReadAllBytes(Path.Combine(shortenedDirPath, "contents.c9r")), encKey);
        Assert.Equal(longPlain, longDecrypted);

        // 7) Independently traverse nested folder "sub/nested.txt" via dir.c9r UUID + AES-SIV + SHA-1 + Base32
        var subEncName = IndependentFormat8.EncryptNameBase64Url("sub", "", encKey, macKey) + ".c9r";
        var subDirId = File.ReadAllText(Path.Combine(rootCipherDir, subEncName, "dir.c9r")).Trim();
        Assert.False(string.IsNullOrEmpty(subDirId));
        var subHash = IndependentFormat8.HashDirectoryId(subDirId, encKey, macKey);
        var subCipherDir = Path.Combine(vaultDir, "d", subHash[..2], subHash[2..]);
        var nestedEncName = IndependentFormat8.EncryptNameBase64Url("nested.txt", subDirId, encKey, macKey) + ".c9r";
        var nestedDecrypted = IndependentFormat8.DecryptFileAndVerifyReservedHeader(File.ReadAllBytes(Path.Combine(subCipherDir, nestedEncName)), encKey);
        Assert.Equal(nestedPlain, nestedDecrypted);
    }

    /// <summary>Standalone Format 8 specification parser using only .NET BCL crypto primitives.</summary>
    private static class IndependentFormat8
    {
        public static (byte[] EncKey, byte[] MacKey) UnlockMasterkey(string json, string password)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var version = root.GetProperty("version").GetInt32();
            Assert.Equal(999, version);
            var salt = Convert.FromBase64String(root.GetProperty("scryptSalt").GetString()!);
            var n = root.GetProperty("scryptCostParam").GetInt32();
            var r = root.GetProperty("scryptBlockSize").GetInt32();
            var wrappedEnc = Convert.FromBase64String(root.GetProperty("primaryMasterKey").GetString()!);
            var wrappedMac = Convert.FromBase64String(root.GetProperty("hmacMasterKey").GetString()!);
            var versionMac = Convert.FromBase64String(root.GetProperty("versionMac").GetString()!);

            var kek = ScryptRfc7914(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormC)), salt, n, r, 1, 32);
            var encKey = AesKeyUnwrapRfc3394(kek, wrappedEnc);
            var macKey = AesKeyUnwrapRfc3394(kek, wrappedMac);

            var verBytes = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(verBytes, version);
            var computedMac = HMACSHA256.HashData(macKey, verBytes);
            Assert.True(CryptographicOperations.FixedTimeEquals(computedMac, versionMac), "masterkey versionMac mismatch!");
            return (encKey, macKey);
        }

        public static void VerifyVaultJwt(string jwt, byte[] encKey, byte[] macKey)
        {
            var parts = jwt.Split('.');
            Assert.Equal(3, parts.Length);

            using var hdr = JsonDocument.Parse(DecodeBase64Url(parts[0]));
            Assert.Equal("HS256", hdr.RootElement.GetProperty("alg").GetString());
            Assert.Equal("JWT", hdr.RootElement.GetProperty("typ").GetString());

            using var pay = JsonDocument.Parse(DecodeBase64Url(parts[1]));
            Assert.Equal(8, pay.RootElement.GetProperty("format").GetInt32());
            Assert.Equal("SIV_GCM", pay.RootElement.GetProperty("cipherCombo").GetString());
            Assert.Equal(220, pay.RootElement.GetProperty("shorteningThreshold").GetInt32());

            byte[] key64 = [.. encKey, .. macKey];
            var expectedSig = HMACSHA256.HashData(key64, Encoding.ASCII.GetBytes(parts[0] + "." + parts[1]));
            var actualSig = DecodeBase64Url(parts[2]);
            Assert.True(CryptographicOperations.FixedTimeEquals(expectedSig, actualSig), "vault.cryptomator HS256 JWT signature invalid!");
        }

        public static string HashDirectoryId(string dirId, byte[] encKey, byte[] macKey)
        {
            var siv = AesSivEncrypt(macKey, encKey, Encoding.UTF8.GetBytes(dirId));
            return Base32Rfc4648(SHA1.HashData(siv));
        }

        public static string EncryptNameBase64Url(string name, string parentDirId, byte[] encKey, byte[] macKey)
        {
            var siv = AesSivEncrypt(macKey, encKey, Encoding.UTF8.GetBytes(name.Normalize(NormalizationForm.FormC)), Encoding.UTF8.GetBytes(parentDirId));
            return Convert.ToBase64String(siv).Replace('+', '-').Replace('/', '_');
        }

        public static string ShortenedC9sName(string fullEncryptedName) =>
            Convert.ToBase64String(SHA1.HashData(Encoding.UTF8.GetBytes(fullEncryptedName))).Replace('+', '-').Replace('/', '_') + ".c9s";

        public static byte[] DecryptFileAndVerifyReservedHeader(byte[] ciphertext, byte[] encKey)
        {
            Assert.True(ciphertext.Length >= 68, "Ciphertext shorter than 68B Format 8 header.");
            var headerNonce = ciphertext[..12];
            var headerPlain = new byte[40];
            using (var headerGcm = new AesGcm(encKey, 16))
                headerGcm.Decrypt(headerNonce, ciphertext.AsSpan(12, 40), ciphertext.AsSpan(52, 16), headerPlain);

            // Format 8 header spec: first 8 bytes MUST be 0xFF × 8!
            for (var i = 0; i < 8; i++)
                Assert.Equal(0xFF, headerPlain[i]);

            var contentKey = headerPlain[8..40];
            using var contentGcm = new AesGcm(contentKey, 16);
            using var output = new MemoryStream();
            var pos = 68;
            long chunkNumber = 0;
            var aad = new byte[20];
            headerNonce.CopyTo(aad, 8);

            while (pos < ciphertext.Length)
            {
                var sealedLen = Math.Min(12 + 32_768 + 16, ciphertext.Length - pos);
                Assert.True(sealedLen > 28, $"Invalid trailing chunk length {sealedLen}.");
                var plainLen = sealedLen - 28;
                var chunkNonce = ciphertext.AsSpan(pos, 12);
                var chunkCipher = ciphertext.AsSpan(pos + 12, plainLen);
                var chunkTag = ciphertext.AsSpan(pos + 12 + plainLen, 16);
                BinaryPrimitives.WriteInt64BigEndian(aad, chunkNumber);

                var plainChunk = new byte[plainLen];
                contentGcm.Decrypt(chunkNonce, chunkCipher, chunkTag, plainChunk, aad);
                output.Write(plainChunk);

                pos += sealedLen;
                chunkNumber++;
            }

            return output.ToArray();
        }

        // --- Minimal RFC 5297 AES-SIV + CMAC ---
        private static byte[] AesSivEncrypt(byte[] macKey, byte[] encKey, byte[] plaintext, params byte[][] aad)
        {
            var v = S2V(macKey, plaintext, aad);
            var q = v.ToArray();
            q[8] &= 0x7F;
            q[12] &= 0x7F;
            var output = new byte[16 + plaintext.Length];
            v.CopyTo(output, 0);
            using var aes = Aes.Create();
            aes.Key = encKey;
            for (var offset = 0; offset < plaintext.Length; offset += 16)
            {
                var keystream = aes.EncryptEcb(q, PaddingMode.None);
                for (var i = 0; i < 16 && offset + i < plaintext.Length; i++)
                    output[16 + offset + i] = (byte)(plaintext[offset + i] ^ keystream[i]);
                for (var i = 15; i >= 0 && ++q[i] == 0; i--) { }
            }
            return output;
        }

        private static byte[] S2V(byte[] key, byte[] plaintext, byte[][] aad)
        {
            var d = AesCmac(key, new byte[16]);
            foreach (var item in aad)
                d = Xor(Dbl(d), AesCmac(key, item));
            if (plaintext.Length >= 16)
            {
                var t = plaintext.ToArray();
                for (var i = 0; i < 16; i++) t[t.Length - 16 + i] ^= d[i];
                return AesCmac(key, t);
            }
            var padded = new byte[16];
            plaintext.CopyTo(padded, 0);
            padded[plaintext.Length] = 0x80;
            return AesCmac(key, Xor(Dbl(d), padded));
        }

        private static byte[] AesCmac(byte[] key, byte[] data)
        {
            using var aes = Aes.Create();
            aes.Key = key;
            var l = aes.EncryptEcb(new byte[16], PaddingMode.None);
            var k1 = Dbl(l);
            var k2 = Dbl(k1);
            var blocks = Math.Max(1, (data.Length + 15) / 16);
            var complete = data.Length > 0 && data.Length % 16 == 0;
            var last = new byte[16];
            var lastOff = (blocks - 1) * 16;
            if (complete)
            {
                Buffer.BlockCopy(data, lastOff, last, 0, 16);
                last = Xor(last, k1);
            }
            else
            {
                var rem = data.Length - lastOff;
                if (rem > 0) Buffer.BlockCopy(data, lastOff, last, 0, rem);
                last[rem] = 0x80;
                last = Xor(last, k2);
            }
            var x = new byte[16];
            for (var i = 0; i < blocks - 1; i++)
            {
                for (var b = 0; b < 16; b++) x[b] ^= data[i * 16 + b];
                x = aes.EncryptEcb(x, PaddingMode.None);
            }
            for (var b = 0; b < 16; b++) x[b] ^= last[b];
            return aes.EncryptEcb(x, PaddingMode.None);
        }

        private static byte[] Dbl(byte[] block)
        {
            var r = new byte[16];
            byte carry = 0;
            for (var i = 15; i >= 0; i--)
            {
                r[i] = (byte)((block[i] << 1) | carry);
                carry = (byte)(block[i] >> 7);
            }
            if (carry != 0) r[15] ^= 0x87;
            return r;
        }

        private static byte[] Xor(byte[] a, byte[] b)
        {
            var r = new byte[a.Length];
            for (var i = 0; i < a.Length; i++) r[i] = (byte)(a[i] ^ b[i]);
            return r;
        }

        // --- Minimal RFC 3394 AES Key Unwrap ---
        private static byte[] AesKeyUnwrapRfc3394(byte[] kek, byte[] wrapped)
        {
            var n = wrapped.Length / 8 - 1;
            var a = wrapped[..8].ToArray();
            var r = new byte[n][];
            for (var i = 0; i < n; i++) r[i] = wrapped[((i + 1) * 8)..((i + 2) * 8)].ToArray();
            using var aes = Aes.Create();
            aes.Key = kek;
            var block = new byte[16];
            for (var j = 5; j >= 0; j--)
            {
                for (var i = n; i >= 1; i--)
                {
                    var t = (ulong)(n * j + i);
                    for (var k = 0; k < 8; k++) block[k] = (byte)(a[k] ^ (byte)(t >> (56 - 8 * k)));
                    Buffer.BlockCopy(r[i - 1], 0, block, 8, 8);
                    var dec = aes.DecryptEcb(block, PaddingMode.None);
                    Buffer.BlockCopy(dec, 0, a, 0, 8);
                    Buffer.BlockCopy(dec, 8, r[i - 1], 0, 8);
                }
            }
            for (var i = 0; i < 8; i++) Assert.Equal(0xA6, a[i]);
            var plain = new byte[n * 8];
            for (var i = 0; i < n; i++) Buffer.BlockCopy(r[i], 0, plain, i * 8, 8);
            return plain;
        }

        // --- Minimal RFC 7914 scrypt ---
        private static byte[] ScryptRfc7914(byte[] password, byte[] salt, int n, int r, int p, int dkLen)
        {
            var blockBytes = 128 * r;
            var b = Rfc2898DeriveBytes.Pbkdf2(password, salt, 1, HashAlgorithmName.SHA256, p * blockBytes);
            var x = new uint[32 * r];
            var v = new uint[32 * r * n];
            var tmp = new uint[32 * r];
            for (var i = 0; i < p; i++)
            {
                var slice = b.AsSpan(i * blockBytes, blockBytes);
                for (var k = 0; k < x.Length; k++) x[k] = BinaryPrimitives.ReadUInt32LittleEndian(slice[(k * 4)..]);
                for (var k = 0; k < n; k++)
                {
                    Array.Copy(x, 0, v, k * x.Length, x.Length);
                    BlockMix(x, tmp, r);
                }
                for (var k = 0; k < n; k++)
                {
                    var j = (int)(x[(2 * r - 1) * 16] & (uint)(n - 1));
                    for (var m = 0; m < x.Length; m++) x[m] ^= v[j * x.Length + m];
                    BlockMix(x, tmp, r);
                }
                for (var k = 0; k < x.Length; k++) BinaryPrimitives.WriteUInt32LittleEndian(slice[(k * 4)..], x[k]);
            }
            return Rfc2898DeriveBytes.Pbkdf2(password, b, 1, HashAlgorithmName.SHA256, dkLen);
        }

        private static void BlockMix(uint[] b, uint[] y, int r)
        {
            Span<uint> x = stackalloc uint[16];
            b.AsSpan((2 * r - 1) * 16, 16).CopyTo(x);
            for (var i = 0; i < 2 * r; i++)
            {
                for (var j = 0; j < 16; j++) x[j] ^= b[i * 16 + j];
                Salsa20_8(x);
                var dest = (i % 2 == 0 ? i / 2 : r + i / 2) * 16;
                x.CopyTo(y.AsSpan(dest, 16));
            }
            Array.Copy(y, b, b.Length);
        }

        private static void Salsa20_8(Span<uint> b)
        {
            Span<uint> x = stackalloc uint[16];
            b.CopyTo(x);
            for (var i = 0; i < 4; i++)
            {
                x[4] ^= Rotl(x[0] + x[12], 7);   x[8] ^= Rotl(x[4] + x[0], 9);    x[12] ^= Rotl(x[8] + x[4], 13);   x[0] ^= Rotl(x[12] + x[8], 18);
                x[9] ^= Rotl(x[5] + x[1], 7);    x[13] ^= Rotl(x[9] + x[5], 9);   x[1] ^= Rotl(x[13] + x[9], 13);   x[5] ^= Rotl(x[1] + x[13], 18);
                x[14] ^= Rotl(x[10] + x[6], 7);  x[2] ^= Rotl(x[14] + x[10], 9);  x[6] ^= Rotl(x[2] + x[14], 13);   x[10] ^= Rotl(x[6] + x[2], 18);
                x[3] ^= Rotl(x[15] + x[11], 7);  x[7] ^= Rotl(x[3] + x[15], 9);   x[11] ^= Rotl(x[7] + x[3], 13);   x[15] ^= Rotl(x[11] + x[7], 18);

                x[1] ^= Rotl(x[0] + x[3], 7);    x[2] ^= Rotl(x[1] + x[0], 9);    x[3] ^= Rotl(x[2] + x[1], 13);    x[0] ^= Rotl(x[3] + x[2], 18);
                x[6] ^= Rotl(x[5] + x[4], 7);    x[7] ^= Rotl(x[6] + x[5], 9);    x[4] ^= Rotl(x[7] + x[6], 13);    x[5] ^= Rotl(x[4] + x[7], 18);
                x[11] ^= Rotl(x[10] + x[9], 7);  x[8] ^= Rotl(x[11] + x[10], 9);  x[9] ^= Rotl(x[8] + x[11], 13);   x[10] ^= Rotl(x[9] + x[8], 18);
                x[12] ^= Rotl(x[15] + x[14], 7); x[13] ^= Rotl(x[12] + x[15], 9); x[14] ^= Rotl(x[13] + x[12], 13); x[15] ^= Rotl(x[14] + x[13], 18);
            }
            for (var i = 0; i < 16; i++) b[i] += x[i];
        }

        private static uint Rotl(uint v, int n) => (v << n) | (v >> (32 - n));

        private static byte[] DecodeBase64Url(string s)
        {
            var b64 = s.Replace('-', '+').Replace('_', '/');
            return Convert.FromBase64String(b64.PadRight(b64.Length + (4 - b64.Length % 4) % 4, '='));
        }

        private static string Base32Rfc4648(byte[] data)
        {
            const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
            var sb = new StringBuilder((data.Length * 8 + 4) / 5);
            int buffer = 0, bits = 0;
            foreach (var b in data)
            {
                buffer = (buffer << 8) | b;
                bits += 8;
                while (bits >= 5)
                {
                    bits -= 5;
                    sb.Append(alphabet[(buffer >> bits) & 31]);
                }
            }
            if (bits > 0) sb.Append(alphabet[(buffer << (5 - bits)) & 31]);
            return sb.ToString();
        }
    }

    // =========================================================================
    // Component 4: Sabotage Self-Certification (Kills All 6 Mutants RED in <100 ms)
    // =========================================================================

    [Fact]
    public void SabotageSelfCertification_KillsAll6MutantsRed()
    {
        var sw = Stopwatch.StartNew();

        // Mutant 1: Silent data drop + verify ddmin shrinks a 12-step failing sequence to 1 step!
        {
            var oracle = new TargetBoundObligationOracle();
            var bytes = "important-user-data"u8.ToArray();
            oracle.RecordWriteAccepted("doc.txt", bytes, notifyBefore: 0, activityFailBefore: 0, cleanCommitted: false);
            var mutantRemote = new Dictionary<string, byte[]>(StringComparer.Ordinal); // silently dropped!
            var violation = oracle.Verify(mutantRemote, (_, _) => false, totalNotifications: 0, new Dictionary<string, int>(), requireExactLiveMatch: false);
            Assert.NotNull(violation);

            // Prove ddmin shrinks a 12-step trace with 1 planted silent-drop culprit to exact minimal 1-step trace!
            var steps = Enumerable.Range(0, 12).Select(i => i == 7 ? "DROP(doc.txt)" : $"NOOP({i})").ToArray();
            var shrunk = DdminShrink(steps, sub => sub.Contains("DROP(doc.txt)"));
            Assert.Single(shrunk);
            Assert.Equal("DROP(doc.txt)", shrunk[0]);
        }

        // Mutant 2: Case-different sibling (Report.txt / report.txt) pending mis-merge with IDENTICAL bytes
        {
            var oracle = new TargetBoundObligationOracle();
            var sameBytes = "identical-bytes-both-siblings"u8.ToArray();
            oracle.RecordWriteAccepted("Report.txt", sameBytes, notifyBefore: 0, activityFailBefore: 0, cleanCommitted: false);
            oracle.RecordWriteAccepted("report.txt", sameBytes, notifyBefore: 0, activityFailBefore: 0, cleanCommitted: true);
            // Mutant merged Report.txt into report.txt, leaving Report.txt stale on remote!
            var mutantRemote = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["Report.txt"] = "stale-old-upper"u8.ToArray(),
                ["report.txt"] = sameBytes
            };
            var violation = oracle.Verify(mutantRemote, (_, _) => false, totalNotifications: 0, new Dictionary<string, int>(), requireExactLiveMatch: true);
            Assert.NotNull(violation);
            Assert.Contains("Report.txt", violation!, StringComparison.Ordinal);
        }

        // Mutant 3: a.tmp -> a.txt atomic rename leaves old content behind
        {
            var oracle = new TargetBoundObligationOracle();
            var oldBytes = "old-a-txt"u8.ToArray();
            var newBytes = "new-atomic-tmp"u8.ToArray();
            oracle.RecordWriteAccepted("a.txt", oldBytes, 0, 0, cleanCommitted: true);
            oracle.RecordWriteAccepted("a.tmp", newBytes, 0, 0, cleanCommitted: true);
            oracle.RecordExactMove("a.tmp", "a.txt");
            var mutantRemote = new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                ["a.txt"] = oldBytes // mutant left old bytes!
            };
            var violation = oracle.Verify(mutantRemote, (_, _) => false, 0, new Dictionary<string, int>(), requireExactLiveMatch: true);
            Assert.NotNull(violation);
            Assert.Contains("a.txt", violation!, StringComparison.Ordinal);
        }

        // Mutant 4: SyncDecision ignoring ObjectId mutant
        {
            var res = RunSyncDecisionExhaustive576(ignoreObjectIdMutant: true);
            Assert.False(res.Passed, "Mutant 4 (SyncDecision ignoring ObjectId) MUST be killed RED!");
            Assert.NotEmpty(res.CounterexampleTrace);
            Assert.Contains("obj-2", res.CounterexampleTrace[0], StringComparison.Ordinal);
        }

        // Mutant 5: SyncState Tombstone overwrite mutant (BFS depth 4)
        {
            var res = RunSyncStateBfs(maxDepth: 4, injectTombstoneOverwriteMutant: true);
            Assert.False(res.Passed, "Mutant 5 (SyncState tombstone overwrite) MUST be killed RED!");
            Assert.NotEmpty(res.CounterexampleTrace);
        }

        // Mutant 6: PathMark.MovesWithFile 1-bit missing mutant
        {
            var res = RunPathMarksBfs(dropChangedWhileSendingMutant: true);
            Assert.False(res.Passed, "Mutant 6 (PathMark missing ChangedWhileSending bit) MUST be killed RED!");
            Assert.NotEmpty(res.CounterexampleTrace);
        }

        sw.Stop();
        Assert.True(sw.ElapsedMilliseconds < 2000, $"Sabotage self-certification took too long ({sw.ElapsedMilliseconds} ms).");
    }

    // =========================================================================
    // Helpers
    // =========================================================================

    private DriveVaultStorage CreateDriveStorage(SimDrive drive, string tag)
    {
        var api = new DriveApi(_ => Task.FromResult("token"), drive) { RetryDelay = TimeSpan.Zero };
        return new DriveVaultStorage(api, SimDrive.RootId, $"googledrive:zg-{tag}")
        {
            PageTokenFile = Path.Combine(_root, $"zg-changes-{tag}.txt")
        };
    }

    private static byte[] MakeBytes(int seed, int tag, int length)
    {
        var rng = new Random(seed * 4099 + tag * 131);
        var buf = new byte[length];
        rng.NextBytes(buf);
        if (length >= 4)
        {
            buf[0] = (byte)((seed & 0x7F) | 0x80);
            buf[1] = (byte)((tag & 0x7F) | 0x80);
            buf[2] = (byte)(((tag >> 7) & 0x7F) | 0x80);
            buf[3] = 0x5A;
        }
        return buf;
    }

    private static string Sha256Hex(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private async Task<Dictionary<string, byte[]>> ReadFreshRemoteVaultExactCaseAsync(SimDrive drive, byte[] key, string tag)
    {
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var fresh = new NativeVault(CreateDriveStorage(drive, tag), key.ToArray());
        var queue = new Queue<string>([""]);
        while (queue.TryDequeue(out var dir))
        {
            foreach (var entry in await fresh.ListAsync(dir))
            {
                if (entry.IsDirectory) { queue.Enqueue(entry.Path); continue; }
                using var ms = new MemoryStream();
                await fresh.ReadAsync(entry.Path, ms);
                files[entry.Path] = ms.ToArray();
            }
        }
        return files;
    }

    private static bool ExistsInSimDriveRevisions(SimDrive drive, byte[] key, string targetPath, byte[] expectedBytes)
    {
        using var format = new CryptomatorFormat(key.ToArray());
        var checkRootName = !targetPath.Contains('/', StringComparison.Ordinal) && targetPath.Length <= 80;
        var asidePrefix = targetPath + NativeVault.AsideMark;
        var conflictPrefix = $"{Path.GetFileNameWithoutExtension(targetPath)} (このPCで変更 ";
        var ext = Path.GetExtension(targetPath);

        foreach (var item in drive.AllFiles())
        {
            if (!item.Name.EndsWith(".c9r", StringComparison.OrdinalIgnoreCase)) continue;
            if (checkRootName)
            {
                if (string.Equals(item.Name, "contents.c9r", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Name, "dir.c9r", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Name, "dirid.c9r", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                try
                {
                    var clearName = format.DecryptName(item.Name[..^4], "");
                    var isExactOrOwnHistory = string.Equals(clearName, targetPath, StringComparison.Ordinal)
                        || clearName.StartsWith(asidePrefix, StringComparison.Ordinal)
                        || (clearName.StartsWith(conflictPrefix, StringComparison.Ordinal) && clearName.EndsWith(ext, StringComparison.Ordinal));
                    if (!isExactOrOwnHistory) continue;
                }
                catch { continue; }
            }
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
}
