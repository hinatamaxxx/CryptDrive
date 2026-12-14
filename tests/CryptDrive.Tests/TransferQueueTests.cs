using CryptDrive.Crypto;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The direct upload's preparation that runs without a window (the destination folder in the vault), and pausing a
/// transfer: <see cref="TransferJob.Pause"/>, <see cref="TransferJob.Resume"/> and <see cref="TransferJob.Cancel"/> on the
/// streams the queue reads through.
/// </summary>
public sealed class TransferQueueTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveTransferQueueTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void SizesReadLikeExplorers()
    {
        Assert.Equal("0 KB", FileSizes.Format(0));
        Assert.Equal("1 KB", FileSizes.Format(1));
        Assert.Equal("2 KB", FileSizes.Format(1025));
        Assert.Equal("10.0 GB", FileSizes.Format(10L * 1024 * 1024 * 1024));
    }

    /// <summary>What moves (the flyout's lines, the transfer window's items left) reads as Windows' copy dialog: three figures.</summary>
    [Fact]
    public void AmountsMovingReadInThreeFigures()
    {
        Assert.Equal("0 B", FileSizes.Short(0));
        Assert.Equal("500 B", FileSizes.Short(500));
        Assert.Equal("1.00 KB", FileSizes.Short(1024));
        Assert.Equal("12.5 KB", FileSizes.Short(12_800));
        Assert.Equal("734 MB", FileSizes.Short(734L << 20));
        Assert.Equal("1.18 GB", FileSizes.Short(1210L << 20));
        Assert.Equal("0.98 MB", FileSizes.Short(1000 * 1024));
        Assert.Equal("2.00 TB", FileSizes.Short(2L << 40));
        // The flyout's line under "CryptDrive" leaves the speed to the lines below (the tooltip has it).
        var busy = new TransferActivity(1, 58, "18.4 MB/秒", 0, 0, null);
        Assert.Equal("↑ アップロード 1 件 58% 18.4 MB/秒", busy.Summary);
        Assert.Equal("↑ アップロード 1 件 58%", busy.BriefSummary);
        Assert.Equal(busy.BriefSummary, ActivityFeed.Status(busy, signedIn: true, problems: 0));
    }

    // ---------------------------------------------------------------- pausing (the transfer window's ⏸ / ▶ / ✕)

    private static TransferJob RunningJob()
    {
        var job = new TransferJob("a.txt をアップロード", "文書", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Upload };
        job.State = TransferState.Running;
        return job;
    }

    [Fact]
    public async Task APausedJobWaitsUntilItIsResumed()
    {
        var job = RunningJob();
        Assert.False(job.IsPaused);
        Assert.True(job.WaitIfPausedAsync(job.Token).IsCompletedSuccessfully);

        var changed = new List<string?>();
        job.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        Assert.True(job.Pause());
        Assert.False(job.Pause());
        Assert.True(job.IsPaused);
        Assert.Contains(nameof(TransferJob.IsPaused), changed);
        Assert.Equal("一時停止中", job.StateText);

        var waiting = job.WaitIfPausedAsync(job.Token);
        await Task.Delay(150);
        Assert.False(waiting.IsCompleted);
        Assert.True(job.PausedTime >= TimeSpan.FromMilliseconds(100));

        Assert.True(job.Resume());
        Assert.False(job.Resume());
        await waiting.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(job.IsPaused);
        Assert.Equal("実行中", job.StateText);
        // (the time paused stays counted, and stops growing)
        var paused = job.PausedTime;
        await Task.Delay(50);
        Assert.Equal(paused, job.PausedTime);
    }

    [Fact]
    public async Task CancelEndsAPausedJobAtOnce()
    {
        var job = RunningJob();
        job.Pause();
        var waiting = job.WaitIfPausedAsync(job.Token);
        Assert.False(waiting.IsCompleted);
        job.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.False(job.IsPaused);
        // Called off: it cannot be paused again, and whatever waits throws.
        Assert.False(job.Pause());
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.WaitIfPausedAsync(job.Token));
    }

    [Fact]
    public async Task ALockedVaultEndsAPausedTransferThroughItsToken()
    {
        // (a vault locked cancels its jobs' tokens: a paused stream stops at once, it is not left waiting)
        var job = RunningJob();
        using var locked = new CancellationTokenSource();
        job.Pause();
        var waiting = job.WaitIfPausedAsync(locked.Token);
        locked.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.True(job.IsPaused);
    }

    [Fact]
    public void AJobThatEndedIsNeverLeftPausedNorPausedAgain()
    {
        var waitingJob = new TransferJob("b", "", (_, _) => Task.CompletedTask);
        Assert.True(waitingJob.Pause());
        Assert.Equal("一時停止中", waitingJob.StateText);
        waitingJob.State = TransferState.Running;
        waitingJob.State = TransferState.Completed;
        Assert.False(waitingJob.IsPaused);
        Assert.False(waitingJob.Pause());
    }

    [Fact]
    public async Task TheUploadStreamStopsBetweenChunksWhilePausedAndGoesOnWhereItStopped()
    {
        var job = RunningJob();
        var data = Enumerable.Range(0, 64).Select(index => (byte)index).ToArray();
        await using var stream = new TransferQueue.PausingStream(new MemoryStream(data), job, job.Token);
        var buffer = new byte[16];
        Assert.Equal(16, await stream.ReadAsync(buffer));
        Assert.Equal(data[..16], buffer);

        job.Pause();
        var next = stream.ReadAsync(buffer).AsTask();
        await Task.Delay(150);
        Assert.False(next.IsCompleted);
        job.Resume();
        Assert.Equal(16, await next.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(data[16..32], buffer);

        // A synchronous read waits as well (on its own thread), and a cancel ends it.
        job.Pause();
        var blocked = Task.Run(() => stream.Read(buffer, 0, 16));
        await Task.Delay(150);
        Assert.False(blocked.IsCompleted);
        job.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => blocked.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task ThePausableSourceIsTheFileItselfReadThroughThePausingStream()
    {
        var file = Path.Combine(_root, "a.txt");
        Directory.CreateDirectory(_root);
        await File.WriteAllTextAsync(file, "hello");
        var job = RunningJob();
        var inner = new CryptDrive.Explorer.LocalTransferSource(file);
        var source = new TransferQueue.PausableSource(inner, job, job.Token);
        Assert.Equal(("a.txt", false, 5L, file), (source.Name, source.IsDirectory, source.Length, source.LocalPath));
        await using var stream = await source.OpenReadAsync(CancellationToken.None);
        Assert.IsType<TransferQueue.PausingStream>(stream);
        using var reader = new StreamReader(stream);
        Assert.Equal("hello", await reader.ReadToEndAsync());
    }

    /// <summary>
    /// A move or copy inside a vault (CryptDrive's explorer's paste) is a job of its own: one item after the other, the
    /// item being moved and the items done shown as it goes, paused between two items, never waiting behind an upload,
    /// and the items that failed told once it is over (the others still done).
    /// </summary>
    [Fact]
    public async Task AMoveRunsItemByItemPausesBetweenItemsAndTellsWhatFailed()
    {
        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            // (an upload that never ends holds the queue: the move does not wait behind it)
            var blocker = queue.Enqueue(new TransferJob("big をアップロード", "", (_, token) => Task.Delay(Timeout.Infinite, token), "vault"));
            var done = new List<string>();
            var second = new TaskCompletionSource();
            IReadOnlyList<string>? failed = null;
            var told = new TaskCompletionSource();
            var job = dispatcher!.Invoke(() => queue.VaultItems(TransferKind.Move, "vault", "to",
            [
                new VaultItemStep("a.txt", _ => { lock (done) done.Add("a.txt"); return Task.CompletedTask; }),
                new VaultItemStep("b.txt", async _ => { await second.Task; lock (done) done.Add("b.txt"); }),
                new VaultItemStep("c.txt", _ => throw new IOException("gone")),
            ], failures => { failed = failures; told.TrySetResult(); }));
            Assert.Equal(TransferKind.Move, job.Kind);
            Assert.False(job.Queued);
            Assert.Equal("3 個の項目 を移動", job.Title);
            for (var wait = 0; job.Progress?.CurrentFile != "b.txt" && wait < 200; wait++) await Task.Delay(20);
            Assert.Equal(("b.txt", 1, 3), (job.Progress!.CurrentFile, job.Progress.ItemsDone, job.Progress.ItemsTotal));
            // Paused while "b.txt" moves: it ends, and nothing more starts until resumed.
            Assert.True(dispatcher.Invoke(job.Pause));
            second.SetResult();
            await Task.Delay(200);
            Assert.Equal(["a.txt", "b.txt"], done);
            Assert.True(job.IsActive);
            dispatcher.Invoke(() => job.Resume());
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
            await told.Task.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["c.txt: gone"], failed);
            Assert.Equal((3, 3), (job.Progress!.ItemsDone, job.Progress.ItemsTotal));
            Assert.True(blocker.IsActive);
            blocker.Cancel();
            await blocker.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
