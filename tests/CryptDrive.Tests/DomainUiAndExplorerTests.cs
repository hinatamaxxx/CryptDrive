#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)

// ============================================================================
// Consolidated from: ActivityFeedTests.cs (15 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The notification-area flyout's "最近のアクティビティ": what is moving comes first (by what it does), what finished
/// follows newest first (<see cref="ActivityLog"/>: the uploads, downloads, saves, moves, copies, renames, deletions,
/// failures and transfers called off, each with its own line under the name), a large batch is one line, nothing of a
/// locked vault stays, and the transfer queue keeps only its last finished jobs.
/// </summary>
public sealed class ActivityFeedTests
{
    private static readonly TransferActivity Idle = new(0, 0, null, 0, 0, null);
    private static readonly DateTime Noon = new(2026, 12, 3, 12, 0, 0);

    private static TransferJob Job(string title, TransferState state, string vault = "v", TransferKind kind = TransferKind.Upload, string destination = "文書")
    {
        var job = new TransferJob(title, destination, (_, _) => Task.CompletedTask, vault) { Kind = kind };
        if (state != TransferState.Waiting) job.State = state;
        return job;
    }

    /// <summary>A log of the test's own, on a clock the test moves.</summary>
    private sealed class Clock
    {
        public DateTime Now = Noon;
        public ActivityLog Log() => new() { Clock = () => Now };
    }

    private static string? VaultName(string id) => id == "v" ? "保管庫" : null;

    private static IReadOnlyList<ActivityEntry> Feed(ActivityLog log, DateTime now, IEnumerable<TransferJob>? jobs = null, Func<string, bool>? visible = null) =>
        ActivityFeed.Build(jobs ?? [], Idle, log.Snapshot(), VaultName, visible ?? (_ => true), now);

    [Fact]
    public void OnlyTheLastFinishedJobsAreKeptAndActiveOnesAlwaysStay()
    {
        var jobs = new List<TransferJob>();
        var running = Job("送っている", TransferState.Running);
        var waiting = Job("待っている", TransferState.Waiting);
        jobs.Add(running);
        jobs.Add(waiting);
        var finished = Enumerable.Range(0, TransferQueue.KeptFinished + 5).Select(index =>
        {
            var job = Job($"終わった {index}", index % 3 == 0 ? TransferState.Failed : TransferState.Completed);
            Thread.Sleep(1);
            return job;
        }).ToList();
        jobs.AddRange(finished);

        TransferQueue.TrimFinished(jobs);

        Assert.Contains(running, jobs);
        Assert.Contains(waiting, jobs);
        Assert.Equal(TransferQueue.KeptFinished, jobs.Count(job => !job.IsActive));
        // The ones that ended last stay; the five oldest went.
        Assert.All(finished.Take(5), job => Assert.DoesNotContain(job, jobs));
        Assert.All(finished.Skip(5), job => Assert.Contains(job, jobs));
    }

    [Fact]
    public void AJobKnowsWhenItEnded()
    {
        var job = Job("x", TransferState.Running);
        Assert.Null(job.FinishedAt);
        job.State = TransferState.Completed;
        Assert.NotNull(job.FinishedAt);
        Assert.False(job.IsActive);
    }

    [Fact]
    public void NothingMovingAndNothingFinishedIsAnEmptyList()
    {
        Assert.Empty(ActivityFeed.Build([], Idle, [], VaultName, _ => true, DateTime.Now));
        Assert.Equal("すべて最新の状態", ActivityFeed.Status(Idle, signedIn: true, problems: 0));
        Assert.Equal("Google にログインしていません", ActivityFeed.Status(Idle, signedIn: false, problems: 0));
    }

    /// <summary>
    /// What moves comes first, each by what it does (an upload, a save to this PC, a move, a copy — never all "uploading"),
    /// a paused one says so; then Explorer's sending and fetching, and what finished, newest first.
    /// </summary>
    [Fact]
    public void WhatIsMovingComesFirstByWhatItDoesThenWhatFinishedNewestFirst()
    {
        var clock = new Clock();
        var log = clock.Log();
        log.AddItems("v", ActivityKind.Uploaded, "文書", [("文書/古い.txt", false)]);
        clock.Now = Noon.AddMinutes(1);
        log.Add(new ActivityRecord("v", ActivityKind.Failed, "a をアップロード", "文書", true, "文書", clock.Now, ErrorMessage: "容量不足"));
        var upload = Job("送信", TransferState.Running);
        upload.Progress = new TransferProgress("a.mp4", 734L << 20, 1210L << 20, 18.4 * (1 << 20), TimeSpan.FromSeconds(26), 0, 1);
        var save = Job("保存", TransferState.Running, kind: TransferKind.Download, destination: @"C:\Users\you\Downloads");
        var move = Job("移動", TransferState.Running, kind: TransferKind.Move);
        var copy = Job("コピー", TransferState.Running, kind: TransferKind.Copy);
        var paused = Job("止めた", TransferState.Running);
        Assert.True(paused.Pause());
        var waiting = Job("待機", TransferState.Waiting);
        var activity = new TransferActivity(2, 0, null, 2, 1024 * 1024, @"写真\旅行\a.jpg", ExplorerUploads: 1, CurrentExplorerUpload: "メモ/b.docx");

        var entries = ActivityFeed.Build([upload, save, move, copy, paused, waiting], activity, log.Snapshot(), VaultName, _ => true, Noon.AddMinutes(2));

        Assert.Equal([ActivityKind.Uploading, ActivityKind.SavingToPc, ActivityKind.Moving, ActivityKind.Copying, ActivityKind.Paused, ActivityKind.Waiting,
            ActivityKind.Uploading, ActivityKind.Downloading, ActivityKind.Failed, ActivityKind.Uploaded], entries.Select(entry => entry.Kind));
        Assert.Contains("一時停止中", entries[4].Detail);
        // A moving line says what is done and how fast first, then where it goes (Windows' copy dialog's units).
        Assert.Equal("734 MB / 1.18 GB  ·  18.4 MB/秒  ·  保管庫 / 文書", entries[0].Detail);
        Assert.Equal("保管庫 / 文書  ·  待機中", entries[5].Detail);
        Assert.Equal(("b.docx", "b.docx"), (entries[6].Title, entries[6].IconName));
        Assert.Equal("a.jpg", entries[7].Title);
        Assert.Contains("1.0 MB/秒", entries[7].Detail);
        Assert.Equal(ActivityEntry.Indeterminate, entries[7].Percent);
        Assert.Equal("できませんでした（1 分前）：容量不足", entries[8].Detail);
        Assert.Null(entries[8].IconName);
        Assert.Equal("古い.txt", entries[^1].Title);
        Assert.Equal("古い.txt", entries[^1].IconName);
        Assert.Null(entries[^1].Percent);
        Assert.Equal(entries.Count, entries.Select(entry => entry.Key).Distinct().Count());
        Assert.All(entries.Take(8), entry => Assert.True(entry.IsActive));
        // A line moving now shows a Windows icon too (a job of several items, or not naming one, a folder's).
        Assert.All(entries.Take(6), entry => Assert.Equal(("", true), (entry.IconName, entry.IconIsDirectory)));
        Assert.False(entries[^1].IsActive);
        Assert.True(entries[^1].IsOpenable);
        Assert.False(entries[8].IsOpenable);
    }

    /// <summary>
    /// A transfer about one item (OneDrive's "旅行の動画.mp4 をアップロード") shows that item's own Windows icon while it
    /// runs, waits or is paused, as the line it leaves once it is over; the paused and waiting ones carry a grey badge.
    /// </summary>
    [Fact]
    public void ATransferOfOneItemShowsThatItemsIconWhileItMoves()
    {
        var running = new TransferJob("旅行の動画.mp4 をアップロード", "動画", (_, _) => Task.CompletedTask, "v") { IconName = "旅行の動画.mp4", IconIsDirectory = false };
        running.State = TransferState.Running;
        var waiting = new TransferJob("写真 をアップロード", "", (_, _) => Task.CompletedTask, "v") { IconName = "写真", IconIsDirectory = true };
        var paused = new TransferJob("見積.xlsx をPCへ保存", @"C:\Users\you\Downloads", (_, _) => Task.CompletedTask, "v")
            { Kind = TransferKind.Download, IconName = "見積.xlsx", IconIsDirectory = false };
        paused.State = TransferState.Running;
        Assert.True(paused.Pause());
        var activity = new TransferActivity(0, 0, null, 0, 0, null);

        var entries = ActivityFeed.Build([running, waiting, paused], activity, [], VaultName, _ => true, Noon);

        Assert.Equal([ActivityKind.Uploading, ActivityKind.Paused, ActivityKind.Waiting], entries.Select(entry => entry.Kind));
        Assert.Equal(("旅行の動画.mp4", false), (entries[0].IconName, entries[0].IconIsDirectory));
        Assert.Equal(("見積.xlsx", false), (entries[1].IconName, entries[1].IconIsDirectory));
        Assert.Equal(("写真", true), (entries[2].IconName, entries[2].IconIsDirectory));
        Assert.Equal("AccentFillColorDefaultBrush", CryptDrive.Windows.TrayFlyoutWindow.ActivityRow.BadgeOf(entries[0])!.Value.Color);
        Assert.Equal("#6B7280", CryptDrive.Windows.TrayFlyoutWindow.ActivityRow.BadgeOf(entries[1])!.Value.Color);
        Assert.Equal("#6B7280", CryptDrive.Windows.TrayFlyoutWindow.ActivityRow.BadgeOf(entries[2])!.Value.Color);
    }

    /// <summary>Every kind of finished line reads as OneDrive's: the name above, what happened, where and when below.</summary>
    [Fact]
    public void EachFinishedOperationHasItsOwnLine()
    {
        var clock = new Clock();
        var log = clock.Log();
        log.AddItems("v", ActivityKind.Uploaded, "写真/旅行", [("写真/旅行/IMG_1.jpg", false)]);
        log.AddDownloaded("v", "契約書.pdf");
        log.AddItems("v", ActivityKind.SavedToPc, @"C:\Users\you\Downloads", [(@"C:\Users\you\Downloads\見積.xlsx", false)], onPc: true);
        log.AddItems("v", ActivityKind.Moved, "保管箱", [("保管箱/古いメモ.txt", false)]);
        log.AddItems("v", ActivityKind.Copied, "", [("報告書 - コピー.docx", false)]);
        log.Add(new ActivityRecord("v", ActivityKind.Renamed, "新しい名前.txt", "メモ/新しい名前.txt", false, "メモ", clock.Now, OldName: "古い名前.txt"));
        log.AddDeleted("v", "ごみ/不要.tmp", isDirectory: false);
        log.Add(new ActivityRecord("v", ActivityKind.Canceled, "大きい.zip をアップロード", "動画", true, "動画", clock.Now));

        var entries = Feed(log, Noon.AddMinutes(5));
        string Detail(ActivityKind kind) => entries.Single(entry => entry.Kind == kind).Detail;

        Assert.Equal("「旅行」にアップロードしました  ·  5 分前", Detail(ActivityKind.Uploaded));
        Assert.Equal("「保管庫」からダウンロードしました  ·  5 分前", Detail(ActivityKind.Downloaded));
        Assert.Equal("「Downloads」に保存しました  ·  5 分前", Detail(ActivityKind.SavedToPc));
        Assert.Equal("「保管箱」に移動しました  ·  5 分前", Detail(ActivityKind.Moved));
        Assert.Equal("「保管庫」にコピーしました  ·  5 分前", Detail(ActivityKind.Copied));
        Assert.Equal("「古い名前.txt」から名前を変更しました  ·  5 分前", Detail(ActivityKind.Renamed));
        Assert.Equal("新しい名前.txt", entries.Single(entry => entry.Kind == ActivityKind.Renamed).Title);
        Assert.Equal("「ごみ」から削除しました  ·  5 分前", Detail(ActivityKind.Deleted));
        Assert.Equal("動画  ·  中止しました  ·  5 分前", Detail(ActivityKind.Canceled));
        Assert.Equal("見積.xlsx", entries.Single(entry => entry.Kind == ActivityKind.SavedToPc).Title);
        // What opens: everything but the deleted and the called off (and the failures, which show their message).
        Assert.Equal([ActivityKind.Uploaded, ActivityKind.Downloaded, ActivityKind.SavedToPc, ActivityKind.Moved, ActivityKind.Copied, ActivityKind.Renamed],
            entries.Where(entry => entry.IsOpenable).Select(entry => entry.Kind).Reverse());
        // Newest first: the last one recorded is at the top.
        Assert.Equal(ActivityKind.Canceled, entries[0].Kind);
        // "たった今" turns into minutes as the flyout is drawn again later.
        Assert.EndsWith("たった今", Feed(log, Noon.AddSeconds(20))[0].Detail);
        Assert.EndsWith("2 時間前", Feed(log, Noon.AddHours(2))[0].Detail);
    }

    /// <summary>
    /// Up to five items done at once each get a line of their own; more are one line ("a ほか n 個の項目") that opens the
    /// folder they went to, so one large drop does not push the rest out. At most 30 lines are kept.
    /// </summary>
    [Fact]
    public void ABatchOfMoreThanFiveIsOneLineAndThirtyAreKept()
    {
        var log = new Clock().Log();
        log.AddItems("v", ActivityKind.Uploaded, "写真", Enumerable.Range(1, 5).Select(index => ($"写真/{index}.jpg", false)).ToList());
        Assert.Equal(["1.jpg", "2.jpg", "3.jpg", "4.jpg", "5.jpg"], log.Snapshot().Select(record => record.ItemName));

        log.AddItems("v", ActivityKind.Uploaded, "写真", Enumerable.Range(1, 12).Select(index => ($"写真/a{index}.jpg", index == 1)).ToList());
        var summary = log.Snapshot()[0];
        Assert.Equal(6, log.Snapshot().Count);
        Assert.Equal((11, "a1.jpg ほか 11 個の項目", "写真", true, true), (summary.ExtraCount, summary.Title, summary.Path, summary.IsSummary, summary.OpensFolder));

        // One folder dropped (one item): its own line, a folder's.
        log.AddItems("v", ActivityKind.Uploaded, "", [("旅行の写真", true)]);
        Assert.Equal(("旅行の写真", true, false), (log.Snapshot()[0].Title, log.Snapshot()[0].IsDirectory, log.Snapshot()[0].IsSummary));

        for (var index = 0; index < 40; index++) log.AddItems("v", ActivityKind.Uploaded, "", [($"f{index}.txt", false)]);
        Assert.Equal(ActivityLog.Capacity, log.Snapshot().Count);
        Assert.Equal("f39.txt", log.Snapshot()[0].ItemName);
    }

    /// <summary>A file Windows fetches in parts (or a player streams) is one "ダウンロードしました", not one line per part.</summary>
    [Fact]
    public void AFileFetchedAgainWithinSecondsIsOneDownload()
    {
        var clock = new Clock();
        var log = clock.Log();
        log.AddDownloaded("v", "動画/旅行.mp4");
        clock.Now = Noon.AddSeconds(4);
        log.AddDownloaded("v", "動画/旅行.mp4");
        clock.Now = Noon.AddSeconds(9);
        log.AddDownloaded("v", "動画/旅行.mp4");
        var only = Assert.Single(log.Snapshot());
        Assert.Equal(Noon.AddSeconds(9), only.Timestamp);
        // Another file, or the same one much later, is a line of its own.
        log.AddDownloaded("v", "動画/別.mp4");
        clock.Now = Noon.AddMinutes(5);
        log.AddDownloaded("v", "動画/旅行.mp4");
        Assert.Equal(["旅行.mp4", "別.mp4", "旅行.mp4"], log.Snapshot().Select(record => record.ItemName));
    }

    /// <summary>A folder deleted in Explorer (its items one by one, then itself) is the folder's one line.</summary>
    [Fact]
    public void AFolderDeletedItemByItemIsOneLine()
    {
        var log = new Clock().Log();
        log.AddDeleted("v", "旧/a.txt", false);
        log.AddDeleted("v", "旧/sub/b.txt", false);
        log.AddDeleted("v", "旧", true);
        log.AddDeleted("v", "旧/c.txt", false);
        var only = Assert.Single(log.Snapshot());
        Assert.Equal(("旧", true, ActivityKind.Deleted), (only.ItemName, only.IsDirectory, only.Kind));
    }

    /// <summary>
    /// The transfer queue writes what a job did once it is over: each item it made, its failure, or that it was called
    /// off — a move and a copy as such (never as uploads), a save with where it is on this PC.
    /// </summary>
    [Fact]
    public void TheQueueRecordsWhatEachJobDid()
    {
        var log = new Clock().Log();
        var queue = new TransferQueue(Dispatcher.CurrentDispatcher) { Activities = log };
        TransferJob Finished(TransferKind kind, TransferState state, params (string Path, bool IsDirectory)[] made)
        {
            var job = Job($"{kind} {state}", TransferState.Running, kind: kind, destination: kind == TransferKind.Download ? @"C:\Users\you\Downloads" : "先");
            foreach (var (path, isDirectory) in made) job.Made(path, isDirectory);
            job.State = state;
            if (state == TransferState.Failed) job.Detail = "ネットワークに接続できません";
            queue.Record(job);
            return job;
        }

        Finished(TransferKind.Upload, TransferState.Completed, ("先/a.txt", false), ("先/写真", true));
        Finished(TransferKind.Download, TransferState.Completed, (@"C:\Users\you\Downloads\b.pdf", false));
        Finished(TransferKind.Move, TransferState.Completed, ("先/c.txt", false));
        Finished(TransferKind.Copy, TransferState.Completed, ("先/d - コピー.txt", false));
        Finished(TransferKind.Upload, TransferState.Completed, Enumerable.Range(0, 8).Select(index => ($"先/{index}.png", false)).ToArray());
        Finished(TransferKind.Upload, TransferState.Failed);
        Finished(TransferKind.Download, TransferState.Canceled);

        var records = log.Snapshot().Reverse().ToList();
        Assert.Equal([ActivityKind.Uploaded, ActivityKind.Uploaded, ActivityKind.SavedToPc, ActivityKind.Moved, ActivityKind.Copied, ActivityKind.Uploaded, ActivityKind.Failed, ActivityKind.Canceled],
            records.Select(record => record.Kind));
        // (one job's items stay in their order at the top: read from the oldest, the job's last item comes first)
        Assert.Equal(("a.txt", "先/a.txt", "先"), (records[1].ItemName, records[1].Path, records[1].Folder));
        Assert.True(records[0].IsDirectory);
        Assert.Equal((@"C:\Users\you\Downloads\b.pdf", true, "b.pdf"), (records[2].Path, records[2].OnPc, records[2].ItemName));
        Assert.Equal("0.png ほか 7 個の項目", records[5].Title);
        Assert.Equal(("Upload Failed", "ネットワークに接続できません"), (records[6].Title, records[6].ErrorMessage));
        Assert.True(records[7].OnPc);
        var entries = Feed(log, Noon);
        Assert.Equal("Downloads  ·  中止しました  ·  たった今", entries[0].Detail);
        Assert.StartsWith("できませんでした（たった今）：ネットワークに接続できません", entries[1].Detail);
    }

    /// <summary>
    /// A vault being locked: everything it did leaves the log and its finished jobs leave the queue at once, and nothing
    /// of a vault that is not open is shown or taken afterwards (the log refuses it).
    /// </summary>
    [Fact]
    public async Task LockingAVaultForgetsItsActivityAtOnce()
    {
        var open = new HashSet<string> { "v", "w" };
        var log = new ActivityLog { Accepts = open.Contains };
        var queue = new TransferQueue(Dispatcher.CurrentDispatcher) { Activities = log };
        log.AddItems("v", ActivityKind.Uploaded, "", [("秘密.txt", false)]);
        log.AddItems("w", ActivityKind.Uploaded, "", [("公開.txt", false)]);
        var finished = Job("秘密.txt をアップロード", TransferState.Completed, vault: "v");
        var other = Job("公開.txt をアップロード", TransferState.Completed, vault: "w");
        var running = Job("動画 をアップロード", TransferState.Running, vault: "v");
        queue.Jobs.Add(finished);
        queue.Jobs.Add(other);
        queue.Jobs.Add(running);

        // Shown while it is open; hidden from the flyout the moment it is not, even before anything is forgotten.
        Assert.Contains(Feed(log, Noon), entry => entry.Title == "秘密.txt");
        Assert.DoesNotContain(Feed(log, Noon, visible: id => id != "v"), entry => entry.Title == "秘密.txt");
        Assert.DoesNotContain(Feed(log, Noon, [running], visible: id => id != "v"), entry => entry.Job == running);

        open.Remove("v");
        await queue.ForgetVaultAsync("v");

        Assert.Equal(["公開.txt"], log.Snapshot().Select(record => record.ItemName));
        Assert.DoesNotContain(finished, queue.Jobs);
        Assert.Contains(other, queue.Jobs);
        // (what still runs is called off by the lock, not forgotten here)
        Assert.Contains(running, queue.Jobs);
        // A record that comes late (an Explorer folder's last callback) is not taken.
        log.AddDownloaded("v", "秘密2.txt");
        Assert.DoesNotContain(log.Snapshot(), record => record.VaultId == "v");
        // CryptDrive's own log takes nothing of a vault that is not unlocked.
        var locked = "locked-" + Guid.NewGuid().ToString("N");
        ActivityLog.Shared.AddItems(locked, ActivityKind.Uploaded, "", [("x.txt", false)]);
        Assert.DoesNotContain(ActivityLog.Shared.Snapshot(), record => record.VaultId == locked);
    }

    [Fact]
    public void AgoReadsShort()
    {
        Assert.Equal("たった今", ActivityFeed.Ago(TimeSpan.FromSeconds(30)));
        Assert.Equal("5 分前", ActivityFeed.Ago(TimeSpan.FromMinutes(5.5)));
        Assert.Equal("2 時間前", ActivityFeed.Ago(TimeSpan.FromHours(2.2)));
        Assert.Equal("3 日前", ActivityFeed.Ago(TimeSpan.FromDays(3.1)));
    }

    [Fact]
    public void TheSpaceReadsLikeGooglesStoragePage()
    {
        const long gb = 1L << 30;
        const long tb = 1L << 40;
        Assert.Equal("2 TB", DriveSpace.Size(2 * tb));
        Assert.Equal("1.25 TB", DriveSpace.Size(tb + tb / 4));
        Assert.Equal("15 GB", DriveSpace.Size(15 * gb));
        Assert.Equal("1.5 GB", DriveSpace.Size(gb + gb / 2));
        Assert.Equal("512 MB", DriveSpace.Size(512L << 20));
        Assert.Equal("1.75 TB 空き / 2 TB", DriveSpace.Summary(2 * tb, tb / 4));
        Assert.Equal(0.125, DriveSpace.Used(2 * tb, tb / 4));
        // More used than the limit (Google allows a little over): nothing free, the meter full.
        Assert.Equal("0 KB 空き / 15 GB", DriveSpace.Summary(15 * gb, 16 * gb));
        Assert.Equal(1, DriveSpace.Used(15 * gb, 16 * gb));
        Assert.Equal("3 GB 使用（容量の上限なし）", DriveSpace.Summary(null, 3 * gb));
        Assert.Equal(0, DriveSpace.Used(null, 3 * gb));
    }

    [Fact]
    public void TheClickThatClosedTheFlyoutDoesNotOpenItAgain()
    {
        // Clicking the icon while the flyout is open: the flyout loses the focus and hides first, then the click arrives.
        Assert.False(FlyoutClicks.Opens(visible: false, sinceHidden: TimeSpan.FromMilliseconds(40)));
        Assert.True(FlyoutClicks.Opens(visible: false, sinceHidden: TimeSpan.FromSeconds(2)));
        Assert.False(FlyoutClicks.Opens(visible: true, sinceHidden: TimeSpan.FromSeconds(2)));
    }
}

/// <summary>
/// The flyout itself, on a WPF (STA) thread with a vault of the test's own: its upright OneDrive-like size, ⋯ holding
/// only "CryptDrive を終了", what a click on a line and its 📁 open (CryptDrive's explorer with the item selected), and a
/// locked vault's lines gone at once.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class TrayFlyoutTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "flyout", Guid.NewGuid().ToString("N"));

    private (VaultProfile Vault, byte[] Key) Setup()
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "flyout-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive",
            // (not shown in Windows Explorer: a file opens through CryptDrive's explorer)
            ExplorerSync = false
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        DriveSpace.SetForTesting((2L << 40, 200L << 30));
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private static void PumpUntil(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(20);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, what);
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }

    [Fact]
    public async Task TheFlyoutIsUprightItsMenuOnlyQuitsAndItsLinesOpenWhatTheyName()
    {
        var (vault, key) = Setup();
        NativeUnlock.Unlock(vault, key, remember: false);
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("写真");
            open.CreateDirectory("写真/旅行");
            for (var index = 0; index < 30; index++)
                await open.WriteAsync($"写真/IMG_{index:00}.jpg", new MemoryStream([1, 2, 3]));
        }
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = System.Windows.ThemeMode.Light };
                var log = new ActivityLog();
                window.Queue.Activities = log;
                var shown = new List<Explorer.VaultExplorerWindow>();
                window.ShowExplorerForTesting = explorer =>
                {
                    shown.Add(explorer);
                    explorer.ShowActivated = false;
                    explorer.Show();
                };
                var opened = new List<string>();
                var exited = 0;
                var flyout = new TrayFlyoutWindow(window, new TrayFlyoutActions(() => { }, page => opened.Add($"page:{page}"), () => exited++, () => { },
                    (id, path, select) => { opened.Add($"explorer:{id}:{path}:{select}"); window.OpenExplorer(id, path, selectItemPath: select); },
                    (id, path) => opened.Add($"file:{id}:{path}"))
                {
                    OpenOnPc = (path, select) => opened.Add($"pc:{path}:{select}"),
                    ShowMessage = (title, text) => opened.Add($"message:{title}:{text}")
                });
                try
                {
                    // 340 × 480 DIP, upright as OneDrive's.
                    Assert.Equal((340.0, 480.0), (flyout.Width, flyout.Height));
                    // ⋯ holds "CryptDrive を終了" alone.
                    var menu = flyout.BuildMenu();
                    var only = Assert.IsType<MenuItem>(Assert.Single(menu.Items));
                    Assert.Equal("CryptDrive を終了", ((TextBlock)only.Header).Text);
                    only.RaiseEvent(new System.Windows.RoutedEventArgs(MenuItem.ClickEvent));
                    Assert.Equal(1, exited);
                    // It opens under ⋯ with its right edge under the button's (inside the panel, not past its edge).
                    var placements = Windows.TrayFlyoutWindow.MenuPlacement(new System.Windows.Size(180, 48), new System.Windows.Size(32, 32), default);
                    Assert.Equal(new System.Windows.Point(-148, 32), placements[0].Point);
                    Assert.Equal(new System.Windows.Point(-148, -48), placements[1].Point);

                    // Nothing yet: the empty state's words say what comes here.
                    flyout.RefreshActivity();
                    Assert.Empty(flyout.Entries);

                    log.AddItems(vault.Id, ActivityKind.Uploaded, "写真", [("写真/IMG_07.jpg", false)]);
                    log.AddItems(vault.Id, ActivityKind.Uploaded, "写真", [("写真/旅行", true)]);
                    log.AddItems(vault.Id, ActivityKind.SavedToPc, @"C:\Users\you\Downloads", [(@"C:\Users\you\Downloads\IMG_01.jpg", false)], onPc: true);
                    log.AddDeleted(vault.Id, "写真/不要.jpg", false);
                    log.Add(new ActivityRecord(vault.Id, ActivityKind.Failed, "動画 をアップロード", "", true, "", log.Now, ErrorMessage: "容量が足りません"));
                    flyout.RefreshActivity();
                    ActivityEntry Line(Func<ActivityRecord, bool> which) => flyout.Entries.Single(entry => entry.Record is { } record && which(record));
                    var file = Line(record => record.ItemName == "IMG_07.jpg");
                    var folder = Line(record => record.ItemName == "旅行");
                    var saved = Line(record => record.OnPc);
                    var deleted = Line(record => record.Kind == ActivityKind.Deleted);
                    var failed = Line(record => record.Kind == ActivityKind.Failed);

                    // A click on a line: a file opens in its program, a folder in CryptDrive's explorer, a save's from this
                    // PC, a failure shows its message; a deleted line does nothing.
                    flyout.Open(file);
                    flyout.Open(saved);
                    flyout.Open(failed);
                    flyout.Open(deleted);
                    Assert.Equal([$"file:{vault.Id}:写真/IMG_07.jpg", @"pc:C:\Users\you\Downloads\IMG_01.jpg:False", "message:動画 をアップロード:容量が足りません"], opened);
                    opened.Clear();
                    // 📁: a save's in Windows Explorer with it selected.
                    flyout.OpenLocation(saved);
                    flyout.OpenLocation(deleted);
                    Assert.Equal([@"pc:C:\Users\you\Downloads\IMG_01.jpg:True"], opened);
                    opened.Clear();

                    // 📁 on a vault's file: CryptDrive's explorer on its folder, the file selected and scrolled into sight
                    // (among 30 others).
                    flyout.OpenLocation(file);
                    Assert.Equal([$"explorer:{vault.Id}:写真:写真/IMG_07.jpg"], opened);
                    var explorer = Assert.Single(shown);
                    PumpUntil(() => explorer.SelectedPathForTesting == "写真/IMG_07.jpg", "the explorer did not select the item");
                    // A click on a folder's line opens the folder itself; 📁 on it, its parent with it selected (same window).
                    opened.Clear();
                    flyout.Open(folder);
                    Assert.Equal([$"explorer:{vault.Id}:写真/旅行:"], opened);
                    flyout.OpenLocation(folder);
                    PumpUntil(() => explorer.SelectedPathForTesting == "写真/旅行", "the explorer did not select the folder");
                    Assert.Single(shown);

                    // Locked: every line of the vault is gone at once (and its finished jobs).
                    var job = new TransferJob("x をアップロード", "", (_, _) => Task.CompletedTask, vault.Id);
                    window.Queue.Jobs.Add(job);
                    job.State = TransferState.Completed;
                    NativeUnlock.Lock(vault);
                    Assert.Empty(log.Snapshot());
                    Assert.DoesNotContain(job, window.Queue.Jobs);
                    flyout.RefreshActivity();
                    Assert.Empty(flyout.Entries);
                }
                finally
                {
                    flyout.Close();
                    foreach (var explorer in window.ExplorerWindows.ToList()) explorer.Close();
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { NativeUnlock.Forget(vault); }
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: AstraUiExplorerFixesTests.cs (8 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

[Collection(LanguageCollection.Name)]
public sealed class AstraUiExplorerFixesTests
{
    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        var wait = task.WaitAsync(TimeSpan.FromSeconds(15));
        wait.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        wait.GetAwaiter().GetResult();
    }

    [Fact]
    public void AnimatedTitleUsesByteWeightsUnlessAnySizeIsUnknown() => WindowPagesTests.OnSta(() =>
    {
        var window = new TransferStatusWindow();
        try
        {
            TransferSection Section(long bytes)
            {
                var job = new TransferJob("test", "", (_, _) => Task.CompletedTask)
                {
                    Progress = new TransferProgress(null, 0, bytes, 0, null, 0, 1)
                };
                return new TransferSection(window, job, new TransferPlaces("a", "b"));
            }
            var small = Section(100);
            small.MarkCompleted();
            Assert.Equal(0.1, TransferStatusWindow.AnimatedProgress([small, Section(900)]), 6);
            Assert.Equal(0.5, TransferStatusWindow.AnimatedProgress([small, Section(0)]), 6);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SwitchingTabsCancelsPendingAddressLookup() => WindowPagesTests.OnSta(() =>
    {
        var root = Directory.CreateTempSubdirectory();
        var vault = new VaultProfile { Name = "Demo", EncryptedFolder = Path.Combine(root.FullName, "vault") };
        AppSettings.PathForTesting.Value = Path.Combine(root.FullName, "settings.json");
        try
        {
            CryptomatorVaultCreator.Create(vault.EncryptedFolder, "pw");
            new AppSettings { Vaults = [vault] }.Save();
            NativeUnlock.Unlock(vault, VaultKeys.UnlockWithPassword(vault.EncryptedFolder, "pw"), remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher), ShowTransfer = (_, _) => { },
                ProviderFor = _ => null, OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id);
            try
            {
                window.SetFileSystemForTesting(vault.Id, new ExplorerParityAndUxTests.TreeFakeFileSystem(vault.Id, vault.Name, []));
                Wait(window.LoadForTesting());
                var pending = new TaskCompletionSource();
                CancellationToken lookup = default;
                window.AddressLookupForTesting = token => { lookup = token; return pending.Task; };
                var first = window.GoToTypedForTesting(@"Demo\A");
                window.OpenLocation(vault.Id, "B");
                pending.SetResult();
                Wait(first);
                Assert.True(lookup.IsCancellationRequested);
                Assert.Equal(new ExplorerLocation(vault.Id, "B"), window.LocationForTesting);
            }
            finally { window.Close(); }
        }
        finally
        {
            NativeUnlock.Lock(vault);
            AppSettings.PathForTesting.Value = null;
            root.Delete(true);
        }
    });

    [Fact]
    public void UploadRejectsFolderBeyondDestinationDepthBeforeMovingAnySource() => WindowPagesTests.OnSta(() =>
    {
        var source = Directory.CreateTempSubdirectory();
        try
        {
            var fs = new ExplorerParityAndUxTests.TreeFakeFileSystem("v", "Vault", []);
            var destination = string.Join("/", Enumerable.Repeat("a", NativeVault.MaxDepth));
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var job = queue.Upload(fs, [new LocalTransferSource(source.FullName)], destination,
                ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true);
            Wait(job.Finished);
            Assert.Equal(TransferState.Failed, job.State);
            Assert.True(Directory.Exists(source.FullName));
        }
        finally { source.Delete(true); }
    });

    [Fact]
    public void SyncRootsStaySiblingsAndDoNotEncloseAnExistingRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var a = new VaultProfile { SyncFolder = Path.Combine(parent, "A") + Path.DirectorySeparatorChar };
        Assert.Equal(Path.Combine(parent, "B"), VaultCatalog.DefaultSyncFolder("B", [a]));
        var child = new VaultProfile { SyncFolder = Path.Combine(parent, "B", "C") };
        Assert.Equal(Path.Combine(parent, "B (2)"), VaultCatalog.DefaultSyncFolder("B", [a, child]));
        Assert.Equal(Path.Combine(parent, "D"), VaultCatalog.DefaultSyncFolder("D", [child, child with { SyncFolder = Path.Combine(parent, "B") }]));
    }

    [Fact]
    public void FolderPickerRestoresNestedSelectionById() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var work = new DriveFolder("work", root.PathOf("Work"));
        var project = new DriveFolder("project", work.PathOf("Project"));
        var calls = new List<string>();
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (parent, _) =>
        {
            calls.Add(parent.Id);
            return Task.FromResult<IReadOnlyList<DriveFolder>>(parent == root ? [work] : [project, project with { Id = "duplicate" }]);
        }, (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(project.Path, source, 280, currentId: project.Id);
        view.LoadAsync().GetAwaiter().GetResult();
        Assert.Equal(project, view.SelectedFolder());
        Assert.Equal(["root", "work"], calls);
    });

    [Fact]
    public void FolderPickerRestoresProjectUnderSecondSameNamedParent() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var first = new DriveFolder("work-1", root.PathOf("Work"));
        var second = first with { Id = "work-2" };
        var project = new DriveFolder("proj-2", second.PathOf("Project"));
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (parent, _) =>
            Task.FromResult<IReadOnlyList<DriveFolder>>(parent == root ? [first, second] :
                parent == first ? [project with { Id = "proj-1" }] : [project]),
            (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(project.Path, source, 280, currentId: project.Id);
        view.LoadAsync().GetAwaiter().GetResult();
        Assert.Equal(project, view.SelectedFolder());
        var top = Assert.IsType<TreeViewItem>(view.Tree.Items[0]);
        Assert.False(Assert.IsType<TreeViewItem>(top.Items[0]).IsExpanded);
        Assert.True(Assert.IsType<TreeViewItem>(top.Items[1]).IsExpanded);
    });

    [Fact]
    public void RootExpansionRetriesFailedListing() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var child = new DriveFolder("child", root.PathOf("Work"));
        var calls = 0;
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (_, _) =>
            ++calls == 1 ? throw new IOException() : Task.FromResult<IReadOnlyList<DriveFolder>>([child]),
            (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(root.Path, source, 280);
        view.LoadAsync().GetAwaiter().GetResult();
        var top = Assert.IsType<TreeViewItem>(view.Tree.Items[0]);
        top.IsExpanded = true;
        Assert.Equal(2, calls);
        Assert.Equal(child, Assert.IsType<TreeViewItem>(top.Items[0]).Tag);
    });

    [Fact]
    public void UploadOverwritesOnlyConfirmedRelativePaths() => WindowPagesTests.OnSta(() =>
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = CryptomatorVaultCreator.Create(Path.Combine(root.FullName, "vault"), "pw").Folder;
            using var vault = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "pw"));
            var fs = new NativeVaultFileSystem("v", "Vault", vault);
            vault.CreateDirectory("dest");
            vault.CreateDirectory("dest/Work");
            var work = root.CreateSubdirectory("Work");
            foreach (var name in new[] { "A.txt", "B.txt" })
            {
                vault.WriteAsync("dest/Work/" + name, new MemoryStream("old"u8.ToArray())).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(work.FullName, name), "new");
            }
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var job = queue.Upload(fs, [new LocalTransferSource(work.FullName)], "dest", ExistingFilePolicy.Overwrite,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Work/A.txt" }, deleteSources: false);
            Wait(job.Finished);
            Assert.Equal(TransferState.Completed, job.State);
            foreach (var name in new[] { "A.txt", "B.txt" })
            {
                using var data = new MemoryStream();
                vault.ReadAsync("dest/Work/" + name, data).GetAwaiter().GetResult();
                Assert.Equal(name == "A.txt" ? "new" : "old", System.Text.Encoding.UTF8.GetString(data.ToArray()));
            }
        }
        finally { root.Delete(true); }
    });
}
}

// ============================================================================
// Consolidated from: ConnectingButtonsTests.cs (6 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

/// <summary>
/// A vault's card opens it two ways, "CryptDriveで開く" and "エクスプローラーで開く", and the two follow one rule (owner
/// 2026-12-05: signed in again with an account whose vault was on the list, "Google ドライブに接続しています…" let
/// CryptDrive's explorer open while Windows Explorer's button was greyed out). Both are greyed out together while the
/// vault is locked, while no one or another account is signed in, and while its Explorer folder is still being connected
/// after unlocking; both say the same why under the pointer; both light up together once the bridge has connected (the
/// tray builds the page again then). The window reads a settings file of the test's own, a vault "in Google Drive" that
/// is a folder of the test, and a pretended Google account; it is never shown.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ConnectingButtonsTests : IDisposable
{
    private const string Preparing = "Google ドライブへの接続を準備しています。数秒で開けるようになります。";

    private readonly string _root = Path.Combine(TestIsolation.Root, "connecting", Guid.NewGuid().ToString("N"));

    private (VaultProfile Vault, byte[] Key) Setup(string accountEmail = "")
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "test-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile
        {
            Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive",
            ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive"), AccountEmail = accountEmail
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        // (signed out, the pages never read this PC's Google API client)
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-google-client.json");
        DriveSpace.SetForTesting((2L << 40, 200L << 30));
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private static void Reset()
    {
        AppSettings.PathForTesting.Value = null;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        Google.GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    private static string Words(Button button) => button.Content switch
    {
        string text => text,
        StackPanel panel => panel.Children.OfType<TextBlock>().LastOrDefault()?.Text ?? "",
        _ => ""
    };

    /// <summary>The card's two ways of opening the vault, as the page shows them now: "CryptDriveで開く", then "エクスプローラーで開く".</summary>
    private static (Button CryptDrive, Button Explorer) OpenButtons(DependencyObject page)
    {
        var buttons = All<Button>(page).ToList();
        return (buttons.Single(button => Words(button) == "CryptDriveで開く"), buttons.Single(button => Words(button) == "エクスプローラーで開く"));
    }

    /// <summary>Both greyed out (dimmed once, not in the accent colour), each saying <paramref name="why"/> under the pointer.</summary>
    private static void BothGreyedOut(CryptDriveWindow window, DependencyObject page, string why)
    {
        var (cryptDrive, explorer) = OpenButtons(page);
        foreach (var button in new[] { cryptDrive, explorer })
        {
            Assert.False(button.IsEnabled, $"{Words(button)} can be pressed");
            Assert.Equal(CryptDriveWindow.DisabledOpacity, button.Opacity);
            Assert.NotSame(window.TryFindResource("AccentButtonStyle"), button.Style);
            Assert.True(ToolTipService.GetShowOnDisabled(button));
            Assert.Equal(why, button.ToolTip);
        }
    }

    /// <summary>
    /// Locked, then unlocked while the bridge is connecting the Explorer folder, then connected, then disconnected again:
    /// the two buttons are greyed out and light up together, on the same page built again (as the tray builds it when the
    /// bridge reports its provider), and while connecting both say Gemini 4 Neon's words, not "お待ちください".
    /// </summary>
    [Fact]
    public void BothWaysOfOpeningWaitTogetherWhileGoogleDriveIsBeingConnected()
    {
        var (vault, key) = Setup();
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                // (the bridge's provider, as the tray keeps it: none until the bridge has connected the Explorer folder)
                Windows.CloudFilesProvider? connected = null;
                var window = new CryptDriveWindow(id => id == vault.Id ? connected : null, () => connected is null ? [] : [connected]) { ThemeMode = ThemeMode.Light };
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    // Locked: both say to unlock first.
                    BothGreyedOut(window, page, "先に「解錠する」を押すと開けます");

                    // Unlocked, the Explorer folder not connected yet (the state line says it is connecting): both wait,
                    // CryptDrive's explorer too.
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    Assert.Contains(All<TextBlock>(page), block => block.Text == "解錠済み　Google ドライブに接続しています…");
                    BothGreyedOut(window, page, Preparing);
                    Assert.Equal(Preparing, CryptDriveWindow.PreparingConnection);
                    Assert.DoesNotContain("お待ちください", (string)OpenButtons(page).Explorer.ToolTip);
                    // (a provider reported, but its folder not there yet: still connecting)
                    using var provider = new Windows.CloudFilesProvider(vault.SyncFolder, new NativeVaultBackend(new NativeVault(vault.EncryptedFolder, key)));
                    connected = provider;
                    if (Directory.Exists(vault.SyncFolder)) Directory.Delete(vault.SyncFolder);
                    window.Refresh();
                    BothGreyedOut(window, page, Preparing);

                    // Connected (the provider reported, its folder there; never started: nothing is registered with
                    // Windows): the page built again, both can be pressed, "CryptDriveで開く" in the accent colour.
                    Directory.CreateDirectory(vault.SyncFolder);
                    window.Refresh();
                    Assert.Contains(All<TextBlock>(page), block => block.Text.StartsWith("使用中", StringComparison.Ordinal));
                    var (cryptDrive, explorer) = OpenButtons(page);
                    Assert.True(cryptDrive.IsEnabled);
                    Assert.True(explorer.IsEnabled);
                    Assert.Equal(1.0, cryptDrive.Opacity);
                    Assert.Equal(1.0, explorer.Opacity);
                    Assert.Same(window.TryFindResource("AccentButtonStyle"), cryptDrive.Style);
                    Assert.Null(cryptDrive.ToolTip);
                    Assert.Null(explorer.ToolTip);

                    // The bridge gone again (its provider no longer reported): both wait again, together.
                    connected = null;
                    window.Refresh();
                    BothGreyedOut(window, page, Preparing);
                }
                finally
                {
                    NativeUnlock.Forget(vault);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// Signed out (locked or still unlocked), the two buttons say the same: sign in to open it (not "解錠できます" on one
    /// and "開けます" on the other, nor "お待ちください" for a vault whose bridge cannot connect without a sign-in).
    /// </summary>
    [Fact]
    public void SignedOutBothSayToSignIn()
    {
        var (vault, key) = Setup();
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                Google.GoogleAccount.SignedInForTesting.Value = null;
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    Assert.False(Google.GoogleAccount.IsSignedIn);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    BothGreyedOut(window, page, "Google アカウントにログインすると開けます");
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    BothGreyedOut(window, page, "Google アカウントにログインすると開けます");
                }
                finally
                {
                    NativeUnlock.Forget(vault);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// Another Google account's vault (its bridge never runs for the account signed in now): both buttons say whose vault
    /// it is, unlocked too (never "Google ドライブに接続しています" for a connection that will not come).
    /// </summary>
    [Fact]
    public void AnotherAccountsVaultSaysWhoseItIsOnBoth()
    {
        var (vault, key) = Setup(accountEmail: "other@example.com");
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    Assert.True(CryptDriveWindow.IsOtherAccounts(vault));
                    // (案A: the vault's own account, signed out on this PC, is named: signing in to it makes it usable)
                    var why = Loc.F("{0} にログインすると使えます", "other@example.com");
                    Assert.Contains("other@example.com", why);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                    BothGreyedOut(window, page, why);
                    NativeUnlock.Unlock(vault, key, remember: false);
                    window.Refresh();
                    BothGreyedOut(window, page, why);
                }
                finally
                {
                    NativeUnlock.Forget(vault);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally { Reset(); }
    }

    /// <summary>
    /// The rule itself: locked says to unlock first; unlocked, a vault with a folder of its own in Windows Explorer waits
    /// for it to be connected; a vault without one (Explorer not used for it) is never waited for, so CryptDrive's explorer
    /// is not greyed out for good by a connection that never comes.
    /// </summary>
    [Fact]
    public void OnlyAVaultShownInExplorerWaitsForItsConnection()
    {
        Loc.SetForTesting(Loc.Source);
        var shown = new VaultProfile { Name = "Shown", EncryptedFolder = VaultStorage.GoogleDrivePrefix + "x", ExplorerSync = true, SyncFolder = Path.Combine(_root, "Shown") };
        Assert.True(CryptDriveWindow.ShownInExplorer(shown));
        Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(shown, unlocked: false, usable: true, explorerReady: false));
        Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(shown, unlocked: false, usable: true, explorerReady: true));
        Assert.Equal(Preparing, CryptDriveWindow.OpenProblem(shown, unlocked: true, usable: true, explorerReady: false));
        Assert.Null(CryptDriveWindow.OpenProblem(shown, unlocked: true, usable: true, explorerReady: true));

        foreach (var notShown in new[] { shown with { ExplorerSync = false }, shown with { SyncFolder = "" } })
        {
            Assert.False(CryptDriveWindow.ShownInExplorer(notShown));
            Assert.Null(CryptDriveWindow.OpenProblem(notShown, unlocked: true, usable: true, explorerReady: false));
            Assert.Equal("先に「解錠する」を押すと開けます", CryptDriveWindow.OpenProblem(notShown, unlocked: false, usable: true, explorerReady: false));
        }
    }

    /// <summary>The words while connecting are Gemini 4 Neon's, in every language of the app, letter for letter.</summary>
    [Fact]
    public void TheWordsWhileConnectingAreNeonsInEveryLanguage()
    {
        var expected = new Dictionary<string, string>
        {
            [Loc.Source] = Preparing,
            ["en"] = "Preparing connection to Google Drive. You'll be able to open it in a few seconds.",
            ["de"] = "Verbindung zu Google Drive wird vorbereitet. Das Öffnen ist in wenigen Sekunden möglich.",
            ["ko"] = "Google 드라이브 연결을 준비하고 있습니다. 몇 초 후에 열 수 있습니다.",
            ["zh-Hans"] = "正在准备连接到 Google 云端硬盘，几秒后即可打开。",
            ["zh-Hant"] = "正在準備連線至 Google 雲端硬碟，幾秒後即可開啟。"
        };
        try
        {
            foreach (var (language, words) in expected)
            {
                Loc.SetForTesting(language);
                Assert.Equal(words, CryptDriveWindow.PreparingConnection);
            }
        }
        finally { Loc.SetForTesting(Loc.Source); }
    }

    /// <summary>
    /// The buttons light up by themselves: when a vault's bridge reports its provider (or that it stopped), the tray builds
    /// the window's page again (on the window's thread), and building it again in the background covers "保管庫".
    /// </summary>
    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "FullStackGuiAndGlueVerificationTests", reason: "Reads TrayApplication.cs as raw text outside Z5 static suite")]
    public void TheBridgeConnectingBuildsTheVaultsPageAgain()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var source = Path.Combine(folder!.FullName, "src", "CryptDrive");

        var tray = File.ReadAllText(Path.Combine(source, "Windows", "TrayApplication.cs"));
        var start = tray.IndexOf("await _bridge(vault, virtualUsb, stop.Token, provider =>", StringComparison.Ordinal);
        Assert.True(start >= 0, "the tray no longer hands its bridges a callback for their provider");
        var callback = tray[start..tray.IndexOf("catch (OperationCanceledException)", start, StringComparison.Ordinal)];
        Assert.Contains("_providers[vault.Id] = provider;", callback);
        Assert.Contains("Dispatcher.BeginInvoke", callback);
        Assert.Contains("_window.RefreshInBackground();", callback);

        var window = File.ReadAllText(Path.Combine(source, "Upload", "CryptDriveWindow.cs"));
        var refresh = window.IndexOf("public void RefreshInBackground()", StringComparison.Ordinal);
        Assert.True(refresh >= 0);
        var body = window[refresh..window.IndexOf("Refresh();", refresh, StringComparison.Ordinal)];
        Assert.Contains("Page.Vaults", body);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
}

// ============================================================================
// Consolidated from: ExplorerDeleteOpenSafetyTests.cs (9 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Unit tests covering Explorer delete confirmation + settings toggle, Explorer-style delete/download progress
/// headings and open-when-done CheckBox, OS-standard write-handle safety checks, and 6-language web deep-links.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ExplorerDeleteOpenSafetyTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "del-open-safety-" + Guid.NewGuid().ToString("N")[..8]);

    public ExplorerDeleteOpenSafetyTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        Dialogs.ShowForTesting = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
                if (FindByAutomationId<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var frame = new DispatcherFrame();
        var check = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Background, (_, _) =>
        {
            if (condition()) frame.Continue = false;
        }, Dispatcher.CurrentDispatcher);
        var limit = new DispatcherTimer(timeout, DispatcherPriority.Normal, (_, _) => frame.Continue = false, Dispatcher.CurrentDispatcher);
        Dispatcher.PushFrame(frame);
        check.Stop();
        limit.Stop();
    }

    private static void Click(ButtonBase button) =>
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    // ---------------------------------------------------------------- P2-1: 6-language web deep-links

    [Theory]
    [InlineData("ja", "?lang=ja")]
    [InlineData("en", "?lang=en")]
    [InlineData("zh-Hans", "?lang=zh-Hans")]
    [InlineData("zh-Hant", "?lang=zh-Hant")]
    [InlineData("ko", "?lang=ko")]
    [InlineData("de", "?lang=de")]
    public void Localized_web_deep_links_pass_all_six_language_codes(string lang, string expectedQuery)
    {
        Loc.SetForTesting(lang);
        Assert.EndsWith(expectedQuery, GoogleApiSetupGuide.LocalizedOnlineUrl, StringComparison.Ordinal);
        Assert.EndsWith(expectedQuery, CryptDriveWindow.LocalizedSupportUrl, StringComparison.Ordinal);
        Assert.EndsWith(expectedQuery, CryptDriveWindow.LocalizedContactUrl, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- Delete confirmation + skip + General toggle

    [Fact]
    public void Explorer_delete_confirmation_skips_when_checked_and_general_toggle_controls_setting()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "del-confirm-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-del-cfg", Name = "DelCfg", EncryptedFolder = vaultDir };
        var settingsPath = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        Assert.True(AppSettings.Load().ConfirmExplorerDelete);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var shownJobs = new List<TransferJob>();
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => shownJobs.Add(job),
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var settingsWindow = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            var confirmCount = 0;
            var checkSkip = true;
            Dialogs.ShowForTesting = dialog =>
            {
                if (FindByAutomationId<CheckBox>(dialog, "DontShowAgainCheckBox") is { } skip)
                {
                    confirmCount++;
                    Assert.False(skip.IsChecked);
                    if (checkSkip) skip.IsChecked = true;
                }
                if (FindByAutomationId<Button>(dialog, "ConfirmOkButton") is { } ok) Click(ok);
            };
            try
            {
                var items = new List<VaultFsItem>
                {
                    new("one.txt", "one.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("two.txt", "two.txt", false, 5, DateTime.UtcNow, Version: "v1")
                };
                var fakeFs = new SimpleDeleteFileSystem(vault.Id, vault.Name, items);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));

                // First delete: ConfirmExplorerDelete is true -> dialog shows, user checks "次回から表示しない" -> persists false.
                explorer.SelectForTesting([explorer.RowsForTesting.Single(r => r.Name == "one.txt")]);
                var firstDelete = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => firstDelete.IsCompleted, TimeSpan.FromSeconds(5));
                firstDelete.GetAwaiter().GetResult();

                Assert.Equal(1, confirmCount);
                Assert.False(AppSettings.Load().ConfirmExplorerDelete);
                Assert.Contains(shownJobs, j => j.Kind == TransferKind.Delete);

                // Second delete: ConfirmExplorerDelete is false -> dialog is skipped completely.
                explorer.SelectForTesting([explorer.RowsForTesting.Single(r => r.Name == "two.txt")]);
                var secondDelete = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => secondDelete.IsCompleted, TimeSpan.FromSeconds(5));
                secondDelete.GetAwaiter().GetResult();

                Assert.Equal(1, confirmCount);

                // General settings toggle reads false and clicking turns ConfirmExplorerDelete back to true.
                var generalPage = settingsWindow.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                var toggle = FindByAutomationId<ToggleButton>(generalPage, "ConfirmExplorerDeleteToggle");
                Assert.NotNull(toggle);
                Assert.False(toggle!.IsChecked);
                toggle.IsChecked = true;
                Click(toggle);
                Assert.True(AppSettings.Load().ConfirmExplorerDelete);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                settingsWindow.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- TransferStatusWindow Delete & Download headings + OpenWhenDone CheckBox

    [Fact]
    public void Transfer_window_shows_delete_and_download_headings_and_open_when_done_checkbox()
    {
        var places = new TransferPlaces(@"C:\Users\me\写真", @"C:\Users\me\Downloads");

        var deleteJob = new TransferJob("a.txt を削除", "", (_, _) => Task.CompletedTask, "vault") { Kind = TransferKind.Delete };
        deleteJob.State = TransferState.Running;
        Assert.Equal("削除の準備中…", TransferStatusWindow.PreparingText(deleteJob));
        Assert.Equal("削除中: 写真", TransferSection.HeadingFor(deleteJob, places));
        deleteJob.Progress = new TransferProgress("a.txt", 0, 0, 0, null, 1, 5);
        Assert.Equal("5 個の項目を削除中: 写真", TransferSection.HeadingFor(deleteJob, places));
        Assert.Equal([("5 個の項目を削除中: ", false), ("写真", true)], TransferSection.HeadingParts(deleteJob, places));

        var downloadJob = new TransferJob("clip.mp4 をダウンロード", "", (_, _) => Task.CompletedTask, "vault")
        {
            Kind = TransferKind.Download,
            HasOpenWhenDoneOption = true
        };
        downloadJob.State = TransferState.Running;
        Assert.True(downloadJob.OpenWhenDone);
        Assert.Equal("ダウンロードの準備中…", TransferStatusWindow.PreparingText(downloadJob));
        Assert.Equal("ダウンロード中: 写真 から Downloads", TransferSection.HeadingFor(downloadJob, places));
        downloadJob.Progress = new TransferProgress("clip.mp4", 512, 1024, 1024, TimeSpan.FromSeconds(1), 0, 1);
        Assert.Equal("1 個の項目をダウンロード中: 写真 から Downloads", TransferSection.HeadingFor(downloadJob, places));

        WindowPagesTests.OnSta(() =>
        {
            var window = new TransferStatusWindow();
            try
            {
                window.Add(downloadJob, places);
                window.Refresh();
                var section = window.SectionOf(downloadJob)!;
                Assert.NotNull(section.OpenWhenDoneCheckBox);
                Assert.Equal("TransferOpenWhenDone", AutomationProperties.GetAutomationId(section.OpenWhenDoneCheckBox!));
                Assert.True(section.OpenWhenDoneCheckBox.IsChecked);

                section.OpenWhenDoneCheckBox.IsChecked = false;
                Assert.False(downloadJob.OpenWhenDone);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public async Task Unchecking_open_when_done_skips_launching_file_after_download_completes()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "open-dl-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("report.txt", new MemoryStream("hello world"u8.ToArray()));
        }
        var vault = new VaultProfile { Id = "vlt-open-dl", Name = "OpenDl", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "open-dl-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            TransferJob? capturedJob = null;
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) =>
                {
                    capturedJob = job;
                    // User unchecks "ダウンロード完了後に既定のアプリで開く" before completion.
                    job.OpenWhenDone = false;
                },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == "report.txt");

                var openTask = explorer.OpenForTesting(row);
                PumpUntil(() => openTask.IsCompleted, TimeSpan.FromSeconds(5));
                openTask.GetAwaiter().GetResult();

                Assert.NotNull(capturedJob);
                Assert.Equal(TransferKind.Download, capturedJob!.Kind);
                Assert.True(capturedJob.HasOpenWhenDoneOption);
                Assert.False(capturedJob.OpenWhenDone);
                Assert.Empty(started);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- OS-standard write-handle safety boundary

    [Fact]
    public async Task HasFilesOpenForWriting_detects_write_handles_and_ignores_read_only_viewers()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "sync-root")).FullName;
        var doc = Path.Combine(folder, "draft.docx");
        var video = Path.Combine(folder, "movie.mp4");
        File.WriteAllText(doc, "draft");
        File.WriteAllText(video, "movie");

        // Idle: false.
        Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));

        // Read-only viewer handle (FileAccess.Read, FileShare.Read): must NOT false-positive.
        using (new FileStream(video, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Write handle with FileShare.Read (Word/Excel/editor writing): MUST return true.
        using (new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.Read))
        {
            Assert.True(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Exclusive write handle (FileShare.None): MUST return true.
        using (new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.None))
        {
            Assert.True(CloudFilesProvider.HasFilesOpenForWriting(folder, []));
        }

        // Closed again: back to false.
        Assert.False(CloudFilesProvider.HasFilesOpenForWriting(folder, []));

        // TransferBlockAsync blocks removal when a file inside SyncFolder is open for writing.
        var vault = new VaultProfile { Id = "vlt-write-block", Name = "WriteBlock", EncryptedFolder = _root, SyncFolder = folder };
        (string Title, string Message)? block = null;
        bool syncAccountBusy = true;
        bool asyncAccountBusy = false;
        var session = new GoogleAccountSession(new GoogleAccountRegistry(null, null), GoogleAccountKey.New());
        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var window = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                using var writer = new FileStream(doc, FileMode.Open, FileAccess.Write, FileShare.Read);
                // P1-2: AccountBusy is O(1) in-memory (zero UI-thread disk walk), while IsAccountBusyAsync runs HasFilesOpenForWriting off-thread.
                syncAccountBusy = window.AccountBusy(session, [vault]);
                var busyTask = window.IsAccountBusyAsync(session, [vault]);
                PumpUntil(() => busyTask.IsCompleted, TimeSpan.FromSeconds(5));
                asyncAccountBusy = busyTask.GetAwaiter().GetResult();

                var task = window.TransferBlockAsync(vault);
                PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(5));
                block = task.GetAwaiter().GetResult();
            }
            finally { window.Close(); }
        });
        await Task.CompletedTask;
        Assert.False(syncAccountBusy);
        Assert.True(asyncAccountBusy);
        Assert.NotNull(block);
        Assert.Equal("編集中のファイルがあります", block!.Value.Title);
    }

    // ---------------------------------------------------------------- P1-1: Never cancel an individual delete mid-flight

    [Fact]
    public void Cancelling_delete_job_mid_flight_does_not_cancel_already_started_item()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "del-cancel-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-del-cancel", Name = "DelCancel", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "del-cancel-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            TransferJob? capturedJob = null;
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => capturedJob = job,
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                var items = new List<VaultFsItem>
                {
                    new("folder", "folder", true, 0, DateTime.UtcNow),
                    new("a.txt", "a.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("b.txt", "b.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("c.txt", "c.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("d.txt", "d.txt", false, 5, DateTime.UtcNow, Version: "v1"),
                    new("e.txt", "e.txt", false, 5, DateTime.UtcNow, Version: "v1")
                };
                var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var fakeFs = new GatedDeleteFileSystem(vault.Id, vault.Name, items, entered, release);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                explorer.SelectForTesting(explorer.RowsForTesting.ToList());

                var deleteTask = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => entered.Task.IsCompleted && capturedJob is not null, TimeSpan.FromSeconds(5));
                Assert.True(entered.Task.IsCompleted);

                // Cancel while both the directory and at least one single file are mid-flight inside DeleteAsync.
                capturedJob!.Cancel();
                release.TrySetResult();
                PumpUntil(() => deleteTask.IsCompleted, TimeSpan.FromSeconds(5));
                deleteTask.GetAwaiter().GetResult();

                // Directory deletes forward the job's cancellable token so recursive NativeVault deletes can stop between children.
                var folderCall = Assert.Single(fakeFs.ObservedCalls, c => c.Path == "folder");
                Assert.True(folderCall.Token.CanBeCanceled);
                Assert.True(folderCall.Token.IsCancellationRequested);

                // Every already-started single-file delete must have received CancellationToken.None and completed cleanly.
                var fileCalls = fakeFs.ObservedCalls.Where(c => c.Path != "folder").ToList();
                Assert.NotEmpty(fileCalls);
                Assert.All(fileCalls, c =>
                {
                    Assert.False(c.Token.CanBeCanceled);
                    Assert.False(c.Token.IsCancellationRequested);
                    Assert.Contains(c.Path, fakeFs.CompletedDeletes);
                });
                Assert.Equal(TransferState.Canceled, capturedJob.State);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    [Fact]
    public async Task NativeVault_recursive_folder_delete_cancels_between_children_and_finishes_final_folder_removal_atomically()
    {
        // (a) Cancelling mid-way through a multi-file folder delete stops promptly after the in-flight child
        //     without deleting remaining children, and the partially-emptied folder remains a valid browsable folder.
        var midDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "native-cancel-mid"), "pw").Folder;
        var midKey = VaultKeys.UnlockWithPassword(midDir, "pw");
        using (var setup = new NativeVault(midDir, midKey))
        {
            await setup.CreateDirectoryAsync("big");
            for (var i = 1; i <= 5; i++)
                await setup.WriteAsync($"big/file-{i}.txt", new MemoryStream(System.Text.Encoding.UTF8.GetBytes($"payload-{i}")));
        }

        using (var cts = new CancellationTokenSource())
        {
            var midStorage = new InterceptingDeleteStorage(
                new LocalVaultStorage(midDir),
                onDelete: (_, _) => cts.Cancel());
            using var vault = new NativeVault(midStorage, midKey);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => vault.DeleteAsync("big", cts.Token));

            // Stopped promptly after the single in-flight child; that leaf delete ran with CancellationToken.None.
            var onlyDelete = Assert.Single(midStorage.DeleteCalls);
            Assert.False(onlyDelete.Token.CanBeCanceled);
        }

        using (var fresh = new NativeVault(midDir, midKey))
        {
            var rootEntries = await fresh.ListAsync("");
            var big = Assert.Single(rootEntries, e => e.Name == "big");
            Assert.True(big.IsDirectory);

            var remaining = await fresh.ListAsync("big");
            Assert.Equal(4, remaining.Count);
            Assert.All(remaining, e => Assert.False(e.IsDirectory));
            // Verify the remaining files inside the partially-emptied folder are still readable (not an orphan .c9r).
            var sample = remaining[0];
            using var ms = new MemoryStream();
            await fresh.ReadAsync(sample.Path, ms);
            Assert.StartsWith("payload-", System.Text.Encoding.UTF8.GetString(ms.ToArray()), StringComparison.Ordinal);
        }

        // (b) Cancelling right as the final empty-folder removal (_storage.DeleteAsync(folder) -> _storage.DeleteAsync(node))
        //     runs completes both _storage.DeleteAsync calls atomically with CancellationToken.None (never leaving an orphan .c9r).
        var atomicDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "native-cancel-atomic"), "pw").Folder;
        var atomicKey = VaultKeys.UnlockWithPassword(atomicDir, "pw");
        using (var setup = new NativeVault(atomicDir, atomicKey))
        {
            await setup.CreateDirectoryAsync("pair");
            await setup.WriteAsync("pair/only.txt", new MemoryStream("one"u8.ToArray()));
        }

        using (var cts = new CancellationTokenSource())
        {
            var atomicStorage = new InterceptingDeleteStorage(
                new LocalVaultStorage(atomicDir),
                onDelete: (path, _) =>
                {
                    // Cancel right as the cipher directory d/XX/YYYY... is being removed (before .c9r node removal).
                    if (path.StartsWith("d/", StringComparison.Ordinal) && !path.EndsWith(".c9r", StringComparison.Ordinal) && !path.EndsWith(".c9s", StringComparison.Ordinal))
                        cts.Cancel();
                });
            using var vault = new NativeVault(atomicStorage, atomicKey);

            await vault.DeleteAsync("pair", cts.Token);

            Assert.True(cts.IsCancellationRequested);
            var existsCall = Assert.Single(atomicStorage.DirectoryExistsCalls);
            Assert.False(existsCall.Token.CanBeCanceled);

            // Expect 1 DeleteAsync call (child file .c9r), MutateAsync deleting dir.c9r, plus 2 safe DeleteEmptyDirectoryAsync calls (cipher folder d/... with "dirid.c9r" and empty folder node .c9r with null allowedFile), all with CancellationToken.None.
            var childDelete = Assert.Single(atomicStorage.DeleteCalls);
            Assert.False(childDelete.Token.CanBeCanceled);
            Assert.Equal(2, atomicStorage.DeleteEmptyDirectoryCalls.Count);
            Assert.All(atomicStorage.DeleteEmptyDirectoryCalls, c => Assert.False(c.Token.CanBeCanceled));
            Assert.Equal(existsCall.Path, atomicStorage.DeleteEmptyDirectoryCalls[0].Path);
            Assert.Equal("dirid.c9r", atomicStorage.DeleteEmptyDirectoryCalls[0].AllowedFile);
            Assert.EndsWith(".c9r", atomicStorage.DeleteEmptyDirectoryCalls[1].Path, StringComparison.Ordinal);
            Assert.Null(atomicStorage.DeleteEmptyDirectoryCalls[1].AllowedFile);
        }

        using (var fresh = new NativeVault(atomicDir, atomicKey))
        {
            Assert.Empty(await fresh.ListAsync(""));
            var leftoverDirMarkers = Directory.EnumerateFiles(Path.Combine(atomicDir, "d"), "dir.c9r", SearchOption.AllDirectories).ToList();
            Assert.Empty(leftoverDirMarkers);
        }
    }

    // ---------------------------------------------------------------- P2-1: Clean up decrypted temp copy on window close mid-download

    [Fact]
    public void Closing_explorer_mid_download_cleans_up_temp_copy_and_skips_launch()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "close-dl-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var localVault = new VaultProfile { Id = "vlt-close-dl", Name = "CloseDl", EncryptedFolder = vaultDir };
        // Save a Google Drive URI while GoogleAccount.SignedInForTesting is "" (signed out) so TransferFileSystemAsync returns null
        // and OpenWithDefaultAppAsync deterministically uses the injected GatedReadFileSystem via FileSystemAsync.
        var vault = localVault with { EncryptedFolder = "googledrive://test-close-dl" };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "close-dl-settings.json");
        GoogleAccount.SignedInForTesting.Value = "";
        new AppSettings { Vaults = [vault] }.Save();

        var uniqueName = $"mid-close-{Guid.NewGuid():N}.txt";
        var readEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(localVault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var items = new List<VaultFsItem>
                {
                    new(uniqueName, uniqueName, false, 11, DateTime.UtcNow, Version: "v1")
                };
                var fakeFs = new GatedReadFileSystem(vault.Id, vault.Name, items, readEntered, releaseRead);
                explorer.SetFileSystemForTesting(vault.Id, fakeFs);

                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == uniqueName);

                var openTask = explorer.OpenForTesting(row);
                PumpUntil(() => readEntered.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.True(readEntered.Task.IsCompleted);

                // Close the explorer window while ExtractAsync is still in flight (its Closed cleanup runs before extraction finishes).
                explorer.Close();
                releaseRead.TrySetResult();

                PumpUntil(() => openTask.IsCompleted, TimeSpan.FromSeconds(5));
                openTask.GetAwaiter().GetResult();

                Assert.Empty(started);
                var leftovers = Directory.Exists(OpenedFiles.Folder)
                    ? Directory.EnumerateFiles(OpenedFiles.Folder, uniqueName, SearchOption.AllDirectories).ToList()
                    : [];
                Assert.Empty(leftovers);
            }
            finally
            {
                releaseRead.TrySetResult();
                try { explorer.Close(); } catch { }
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- P2-2: Double-click race guard before first await

    [Fact]
    public async Task Rapid_double_open_before_job_enqueues_starts_only_one_download()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "dbl-open-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var open = new NativeVault(vaultDir, key))
        {
            await open.WriteAsync("notes.txt", new MemoryStream("hello notes"u8.ToArray()));
        }
        var vault = new VaultProfile { Id = "vlt-dbl-open", Name = "DblOpen", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "dbl-open-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var shownJobs = new List<TransferJob>();
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => shownJobs.Add(job),
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            var started = new List<string>();
            explorer.StartFile = started.Add;
            try
            {
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var row = explorer.RowsForTesting.Single(r => r.Name == "notes.txt");

                // Hold TransferFileSystemAsync open BEFORE any TransferJob is enqueued.
                var openingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseOpening = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                explorer.WhileOpeningForTesting = () =>
                {
                    openingEntered.TrySetResult();
                    return releaseOpening.Task;
                };

                var firstOpen = explorer.OpenForTesting(row);
                PumpUntil(() => openingEntered.Task.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.True(openingEntered.Task.IsCompleted);
                Assert.Empty(shownJobs);

                // Second rapid open while the first is still awaiting pre-job setup must be ignored synchronously.
                var secondOpen = explorer.OpenForTesting(row);
                Assert.True(secondOpen.IsCompleted);

                releaseOpening.TrySetResult();
                PumpUntil(() => firstOpen.IsCompleted, TimeSpan.FromSeconds(5));
                firstOpen.GetAwaiter().GetResult();

                Assert.Single(shownJobs);
                Assert.Single(started);

                // Once completed, opening the same file again is allowed.
                explorer.WhileOpeningForTesting = null;
                var thirdOpen = explorer.OpenForTesting(row);
                PumpUntil(() => thirdOpen.IsCompleted, TimeSpan.FromSeconds(5));
                thirdOpen.GetAwaiter().GetResult();
                Assert.Equal(2, shownJobs.Count);
            }
            finally
            {
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    private sealed class GatedDeleteFileSystem(string fsId, string name, List<VaultFsItem> items, TaskCompletionSource entered, TaskCompletionSource release) : IVaultFileSystem
    {
        private readonly object _gate = new();
        public List<(string Path, CancellationToken Token)> ObservedCalls { get; } = [];
        public List<string> CompletedDeletes { get; } = [];
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken token = default) => Task.FromResult<Stream>(new MemoryStream());
        public async Task DeleteAsync(string path, CancellationToken token = default)
        {
            bool bothEntered;
            lock (_gate)
            {
                ObservedCalls.Add((path, token));
                bothEntered = ObservedCalls.Any(c => c.Path == "folder") && ObservedCalls.Any(c => c.Path != "folder");
            }
            if (bothEntered) entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            lock (_gate)
            {
                items.RemoveAll(i => i.Path == path);
                CompletedDeletes.Add(path);
            }
        }
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken token = default)
        {
            await DeleteAsync(path, token);
            return true;
        }
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => DeleteAsync(path, token);
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class InterceptingDeleteStorage(IVaultStorage inner, Action<string, CancellationToken> onDelete) : IVaultStorage
    {
        public List<(string Path, CancellationToken Token)> DeleteCalls { get; } = [];
        public List<(string Path, string? AllowedFile, CancellationToken Token)> DeleteEmptyDirectoryCalls { get; } = [];
        public List<(string Path, CancellationToken Token)> DirectoryExistsCalls { get; } = [];
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default)
        {
            DirectoryExistsCalls.Add((path, ct));
            ct.ThrowIfCancellationRequested();
            return inner.DirectoryExistsAsync(path, ct);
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
        public Task DeleteAsync(string path, CancellationToken ct = default)
        {
            DeleteCalls.Add((path, ct));
            onDelete(path, ct);
            ct.ThrowIfCancellationRequested();
            return inner.DeleteAsync(path, ct);
        }
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default)
        {
            DeleteEmptyDirectoryCalls.Add((path, allowedFile, ct));
            onDelete(path, ct);
            ct.ThrowIfCancellationRequested();
            return inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
        }
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
        public void Dispose() => inner.Dispose();
    }

    private sealed class GatedReadFileSystem(string fsId, string name, List<VaultFsItem> items, TaskCompletionSource entered, TaskCompletionSource release) : IVaultFileSystem
    {
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public async Task<Stream> OpenReadAsync(string path, CancellationToken token = default)
        {
            entered.TrySetResult();
            await release.Task.ConfigureAwait(false);
            return new MemoryStream("hello world"u8.ToArray());
        }
        public Task<Stream> OpenReadAsync(string path, string? expectedVersion, CancellationToken token = default) => OpenReadAsync(path, token);
        public Task DeleteAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class SimpleDeleteFileSystem(string fsId, string name, List<VaultFsItem> items) : IVaultFileSystem
    {
        public string FsId => fsId;
        public string DisplayName => name;
#pragma warning disable CS0067
        public event Action<string>? Changed;
#pragma warning restore CS0067
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(items.ToList());
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken token = default) =>
            Task.FromResult(items.FirstOrDefault(i => i.Path == path));
        public Task CreateFolderAsync(string path, CancellationToken token = default) => Task.CompletedTask;
        public Task WriteAsync(string path, ITransferSource source, CancellationToken token = default, Action<long>? copied = null) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken token = default) => Task.FromResult<Stream>(new MemoryStream());
        public Task DeleteAsync(string path, CancellationToken token = default)
        {
            items.RemoveAll(i => i.Path == path);
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken token = default) => DeleteAsync(path, token);
        public Task MoveAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken token = default) => Task.CompletedTask;
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string folder, string query, CancellationToken token = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
}

// ============================================================================
// Consolidated from: ExplorerParityAndUxTests.cs (8 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Regression &amp; parity tests covering all 7 owner-requested UX and Windows Explorer-aligned improvements:
/// 1. Non-optimistic delete with per-file folder progress.
/// 2. Smooth 60fps progress bar glide in TransferStatusWindow (and instant snap when headless).
/// 3. Immediate 1-click lock without auto-unlock key deletion popup.
/// 4. Windows Explorer-parity file-in-use blocking (read + write handles, e.g. video playback) across Lock, Lock All,
///    Sign-Out, Remove/Delete, Delete, and Rename.
/// 5. Account tab "保管庫の一覧を開く" unfolding &amp; scrolling to the account's vault group.
/// 6. Copyright notice without year 2026 in LICENSE.txt and About page.
/// 7. Google Sign-In pre-launch modal with anonymized 2-step guide + detail popup + non-greyed-out Account tab.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ExplorerParityAndUxTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "ux7-" + Guid.NewGuid().ToString("N")[..8]);

    public ExplorerParityAndUxTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        Dialogs.ShowForTesting = null;
        CryptDriveWindow.OpenBrowserForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }

    // ---------------------------------------------------------------- Item 1: Folder delete reports per-child progress

    [Fact]
    public void Item1_Folder_delete_advances_progress_per_child_item_and_removes_folder_after_completion()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "folder-del-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var vault = new VaultProfile { Id = "vlt-fdel-" + Guid.NewGuid().ToString("N")[..6], Name = "FolderDel", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "fdel-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            TransferJob? capturedJob = null;
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (job, _) => capturedJob = job,
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                var deletedOrder = new List<string>();
                var observedTotals = new List<int>();
                var fs = new TreeFakeFileSystem(vault.Id, vault.Name, new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
                {
                    [""] = [new("album", "album", true, 0, DateTime.UtcNow)],
                    ["album"] =
                    [
                        new("album/p1.jpg", "p1.jpg", false, 100, DateTime.UtcNow, Version: "v1"),
                        new("album/p2.jpg", "p2.jpg", false, 100, DateTime.UtcNow, Version: "v2"),
                        new("album/p3.jpg", "p3.jpg", false, 100, DateTime.UtcNow, Version: "v3")
                    ]
                }, onDeleted: path =>
                {
                    lock (deletedOrder) deletedOrder.Add(path);
                });
                window.SetFileSystemForTesting(vault.Id, fs);

                var load = window.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(["album"], window.RowsForTesting.Select(r => r.Name).ToArray());

                window.SelectForTesting([window.RowsForTesting[0]]);
                var delTask = window.DeleteSelectionForTestingAsync();
                PumpUntil(() =>
                {
                    if (capturedJob?.Progress is { ItemsTotal: > 0 } p) observedTotals.Add(p.ItemsTotal);
                    return delTask.IsCompleted;
                }, TimeSpan.FromSeconds(5));
                delTask.GetAwaiter().GetResult();

                // 3 child files + 1 parent folder = 4 progress items; children deleted before parent folder.
                Assert.NotNull(capturedJob);
                Assert.Contains(4, observedTotals);
                Assert.Equal(4, deletedOrder.Count);
                Assert.Equal("album", deletedOrder[^1]);
                PumpUntil(() => window.RowsForTesting.Count == 0, TimeSpan.FromSeconds(5));
                Assert.Empty(window.RowsForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ---------------------------------------------------------------- Item 2: Smooth 60fps progress bar glide

    [Fact]
    public void Item2_TransferStatusWindow_glides_smoothly_when_visible_and_snaps_when_hidden()
    {
        WindowPagesTests.OnSta(() =>
        {
            // Headless (not visible): snaps immediately for 100% test compatibility.
            var hidden = new TransferStatusWindow { ShowActivated = false };
            var job1 = new TransferJob("Snap test", "", (_, _) => Task.CompletedTask);
            job1.Progress = new TransferProgress("a.bin", 500, 1000, 100, TimeSpan.FromSeconds(5), 0, 1);
            hidden.Add(job1, new TransferPlaces(@"C:\src", @"C:\dst"));
            var sec1 = hidden.SectionOf(job1)!;
            Assert.Equal(0.5, sec1.DisplayProgress, 3);
            Assert.Equal(0.5, sec1.Bar.Value, 3);
            hidden.Close();

            // Visible: glides smoothly when client-area animation is enabled.
            var visible = new TransferStatusWindow { WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000, ShowInTaskbar = false, ShowActivated = false };
            try
            {
                var job2 = new TransferJob("Glide test", "", (_, _) => Task.CompletedTask);
                visible.Add(job2, new TransferPlaces(@"C:\src", @"C:\dst"));
                visible.Show();
                var sec2 = visible.SectionOf(job2)!;
                Assert.Equal(0.0, sec2.DisplayProgress, 3);

                job2.Progress = new TransferProgress("b.bin", 1000, 1000, 1000, TimeSpan.Zero, 1, 1);
                visible.Refresh();
                if (SystemParameters.ClientAreaAnimation)
                {
                    // On the very first refresh, display progress has not teleported straight to 1.0 yet.
                    Assert.True(sec2.DisplayProgress < 0.99, $"Expected smooth glide start, got {sec2.DisplayProgress}");
                    PumpUntil(() => sec2.DisplayProgress >= 0.999, TimeSpan.FromSeconds(3));
                    Assert.True(sec2.DisplayProgress >= 0.999);
                }
                else
                {
                    Assert.Equal(1.0, sec2.DisplayProgress, 3);
                }
            }
            finally
            {
                if (visible.IsVisible) visible.Close();
            }
        });
    }

    // ---------------------------------------------------------------- Item 3 & 4: Immediate 1-click lock + file-in-use blocking

    [Fact]
    public void Item3_and_Item4_Immediate_1click_lock_and_video_playback_blocks_lock_remove_delete_and_rename()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "lock-vault"), "pw").Folder;
        var syncFolder = Directory.CreateDirectory(Path.Combine(_root, "sync-folder")).FullName;
        var movie = Path.Combine(syncFolder, "movie.mp4");
        File.WriteAllText(movie, "video-bytes");
        var vault = new VaultProfile
        {
            Id = "vlt-lock-" + Guid.NewGuid().ToString("N")[..6],
            Name = "MediaVault",
            EncryptedFolder = vaultDir,
            SyncFolder = syncFolder,
            ExplorerSync = true
        };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "lock-settings.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        try
        {
            // Unlock with auto-unlock enabled (remember: true).
            NativeUnlock.UnlockWithPassword(vault, "pw", remember: true);
            Assert.True(NativeUnlock.IsUnlocked(vault));
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(vault));
            Assert.True(CryptDriveWindow.AnyToLock([vault]));

            // Simulating VLC / Media Player playing movie.mp4 (Read-only handle with FileShare.ReadWrite | FileShare.Delete).
            using (new FileStream(movie, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                Assert.True(VaultFilesInUse.IsFileInUse(movie));
                var found = VaultFilesInUse.FindInVault(vault);
                Assert.NotNull(found);
                Assert.Equal("movie.mp4", found!.Value.FileName);

                var shownDialogs = new List<string>();
                WindowPagesTests.OnSta(() =>
                {
                    SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                    Dialogs.ShowForTesting = dialog =>
                    {
                        shownDialogs.Add(string.Join(" ", Texts(dialog)));
                        if (FindByAutomationId<Button>(dialog, "MessageDialogOkButton") is { } ok)
                            ok.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    };
                    var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                    try
                    {
                        // LockVaultAsync MUST block with Windows Explorer-style message.
                        var lockTask = win.LockVaultAsync(vault);
                        PumpUntil(() => lockTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(lockTask.GetAwaiter().GetResult());
                        Assert.True(NativeUnlock.IsUnlocked(vault));
                        Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中のためロックできません") && text.Contains("movie.mp4"));

                        // ConfirmAndLockAllAsync MUST also block.
                        shownDialogs.Clear();
                        var lockAllTask = win.ConfirmAndLockAllAsync(null);
                        PumpUntil(() => lockAllTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(lockAllTask.GetAwaiter().GetResult());
                        Assert.True(NativeUnlock.IsUnlocked(vault));
                        Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中のためロックできません"));

                        // TransferBlockAsync MUST block even for read-only media playback.
                        var tbTask = win.TransferBlockAsync(vault);
                        PumpUntil(() => tbTask.IsCompleted, TimeSpan.FromSeconds(5));
                        var tb = tbTask.GetAwaiter().GetResult();
                        Assert.NotNull(tb);
                        Assert.Equal("ファイルが使用中です", tb!.Value.Title);

                        // VaultExplorerWindow Delete & Rename MUST block before touching cloud FS.
                        var cloudTouched = false;
                        var host = new ExplorerHost
                        {
                            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                            ShowTransfer = (_, _) => { },
                            ProviderFor = _ => null,
                            OpenSettings = _ => { }
                        };
                        var explorer = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
                        try
                        {
                            var fakeFs = new TreeFakeFileSystem(vault.Id, vault.Name, new Dictionary<string, List<VaultFsItem>>(StringComparer.Ordinal)
                            {
                                [""] = [new("movie.mp4", "movie.mp4", false, 11, DateTime.UtcNow, Version: "v1")]
                            }, onDeleted: _ => cloudTouched = true, onMoved: (_, _) => cloudTouched = true);
                            explorer.SetFileSystemForTesting(vault.Id, fakeFs);
                            var load = explorer.LoadForTesting();
                            PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                            explorer.SelectForTesting([explorer.RowsForTesting[0]]);

                            shownDialogs.Clear();
                            var del = explorer.DeleteSelectionForTestingAsync();
                            PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                            del.GetAwaiter().GetResult();
                            Assert.False(cloudTouched);
                            Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中です") && text.Contains("movie.mp4"));

                            shownDialogs.Clear();
                            var ren = explorer.RenameForTestingAsync("movie.mp4", "renamed.mp4");
                            PumpUntil(() => ren.IsCompleted, TimeSpan.FromSeconds(5));
                            ren.GetAwaiter().GetResult();
                            Assert.False(cloudTouched);
                            Assert.Equal(["movie.mp4"], explorer.RowsForTesting.Select(r => r.Name).ToArray());
                            Assert.Contains(shownDialogs, text => text.Contains("ファイルが使用中です") && text.Contains("movie.mp4"));
                        }
                        finally { explorer.Close(); }
                    }
                    finally { win.Close(); }
                });
            }

            // Once the video player closes the file, LockVaultAsync locks IMMEDIATELY in 1 click with ZERO popup (even with AutoUnlock ON)!
            Assert.False(VaultFilesInUse.IsFileInUse(movie));
            var popupCount = 0;
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Dialogs.ShowForTesting = _ => popupCount++;
                var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                try
                {
                    var lockTask = win.LockVaultAsync(vault);
                    PumpUntil(() => lockTask.IsCompleted, TimeSpan.FromSeconds(5));
                    Assert.True(lockTask.GetAwaiter().GetResult());
                }
                finally { win.Close(); }
            });
            Assert.Equal(0, popupCount);
            Assert.False(NativeUnlock.IsUnlocked(vault));
            // Auto-unlock key stays intact, AND AnyToLock is now false because no vault is unlocked!
            Assert.True(NativeUnlock.IsAutoUnlockEnabled(vault));
            Assert.False(CryptDriveWindow.AnyToLock([vault]));
        }
        finally
        {
            NativeUnlock.Forget(vault);
        }
    }

    // ---------------------------------------------------------------- Item 5: Account tab "保管庫の一覧を開く" unfolds & scrolls

    [Fact]
    public async Task Item5_OpenAccountVaults_unfolds_collapsed_account_group_and_scrolls_to_it()
    {
        var accountsFolder = Path.Combine(_root, "accounts");
        var clientFile = Path.Combine(_root, "google-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c1","client_secret":"s1","project_id":"p1"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var s1 = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("first@example.com", "sub-1", "c1", "a1", "r1", 3600), CancellationToken.None)).Session;
        var s2 = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("second@example.com", "sub-2", "c1", "a2", "r2", 3600), CancellationToken.None)).Session;
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));

        var settingsPath = Path.Combine(_root, "scroll-settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        var v1 = Enumerable.Range(1, 5).Select(i => new VaultProfile { Id = $"v1-{i}", Name = $"First {i}", EncryptedFolder = $"googledrive:f{i}", AccountEmail = s1.Email, AccountSub = "sub-1" });
        var v2 = new VaultProfile { Id = "v2-1", Name = "Second Target", EncryptedFolder = "googledrive:s1", AccountEmail = s2.Email, AccountSub = "sub-2" };
        var targetKey = CryptDriveWindow.AccountKey(s2.Email);
        new AppSettings { Vaults = [.. v1, v2], CollapsedAccounts = [targetKey] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            var win = new CryptDriveWindow(_ => null, () => [])
            {
                AllowClose = true,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                Width = 820,
                Height = 420,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                win.Show(CryptDriveWindow.Page.Account);
                PumpFor(TimeSpan.FromMilliseconds(50));

                // Verify OpenAccountVaults standard Button exists on the Account tab.
                var buttons = AllLogical<Button>(win).Where(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "OpenAccountVaults").ToList();
                Assert.Equal(2, buttons.Count);

                win.OpenAccountVaults(targetKey);
                PumpUntil(() => win.ContentScrollViewer.VerticalOffset > 0, TimeSpan.FromSeconds(3));

                // Target account was unfolded in settings and scrolled down into view!
                Assert.DoesNotContain(targetKey, AppSettings.Load().CollapsedAccounts ?? []);
                Assert.True(win.ContentScrollViewer.VerticalOffset > 0, $"Expected VerticalOffset > 0 after scrolling to second account group, got {win.ContentScrollViewer.VerticalOffset}");
            }
            finally { win.Close(); }
        });
    }

    // ---------------------------------------------------------------- Item 6: Copyright without 2026

    [Fact]
    public void Item6_Copyright_contains_hinatamaxxx_without_year_2026()
    {
        var license = CryptDriveWindow.EmbeddedText("LICENSE.txt");
        Assert.Contains("Copyright (c) hinatamaxxx. All rights reserved.", license);
        Assert.DoesNotContain("2026 hinatamaxxx", license);

        var assemblyCopyright = typeof(CryptDriveWindow).Assembly
            .GetCustomAttributes(typeof(System.Reflection.AssemblyCopyrightAttribute), inherit: false)
            .OfType<System.Reflection.AssemblyCopyrightAttribute>()
            .FirstOrDefault()?.Copyright;
        Assert.Equal("© hinatamaxxx", assemblyCopyright);
    }

    // ---------------------------------------------------------------- Item 7: Google Sign-In dialog & non-greyed-out Account tab

    [Fact]
    public async Task Item7_Google_signin_dialog_shows_3step_slides_hl_sync_and_0dip_busy_transition_in_all_6_languages()
    {
        var accountsFolder = Path.Combine(_root, "acc7");
        var clientFile = Path.Combine(_root, "client7.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c7","client_secret":"s7","project_id":"proj7"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask,
            FlowForTesting = () => new GoogleAuth
            {
                OfficialPageCheckForTesting = _ => Task.FromResult(false),
                AcceptForTesting = async ct =>
                {
                    await Task.Delay(Timeout.Infinite, ct);
                    return Stream.Null;
                }
            }
        };
        await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("user7@example.com", "sub-7", "c7", "a7", "r7", 3600), CancellationToken.None);
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings7.json");
        new AppSettings().Save();

        // All 24 localized OAuth guide PNGs (6 languages x 4 slides: step1, step2, step2b, step3) exist directly as embedded resources and load cleanly with uniform 920x540 dimensions.
        WindowPagesTests.OnSta(() =>
        {
            string[] stepKeys = ["step1", "step2", "step2b", "step3"];
            foreach (var lang in CryptDriveWindow.SupportedGuideLanguages)
            {
                foreach (var stepKey in stepKeys)
                {
                    var uri = new Uri($"pack://application:,,,/CryptDrive;component/Assets/oauth-guide/{stepKey}.{lang}.png");
                    var streamInfo = Application.GetResourceStream(uri);
                    Assert.NotNull(streamInfo);
                    streamInfo!.Stream.Dispose();

                    var img = CryptDriveWindow.LoadGuideImage(stepKey, lang);
                    Assert.NotNull(img);
                    Assert.Equal(920, img!.PixelWidth);
                    Assert.Equal(540, img.PixelHeight);
                }
            }
        });

        var expectedHl = new Dictionary<string, string>
        {
            ["ja"] = "ja",
            ["en"] = "en",
            ["zh-Hans"] = "zh-CN",
            ["zh-Hant"] = "zh-TW",
            ["ko"] = "ko",
            ["de"] = "de",
        };

        foreach (var lang in CryptDriveWindow.SupportedGuideLanguages)
        {
            Assert.Equal(expectedHl[lang], GoogleAuth.GoogleLanguageCode(lang));
            Loc.SetForTesting(lang);
            var openedUrls = new List<string>();
            CryptDriveWindow.OpenBrowserForTesting.Value = url =>
            {
                lock (openedUrls) openedUrls.Add(url);
            };

            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                var sawSignInDialog = false;
                var sawDetailDialog = false;
                Dialogs.ShowForTesting = dialog =>
                {
                    if (FindByAutomationId<Button>(dialog, "StartBrowserSignInButton") is { } startBtn)
                    {
                        sawSignInDialog = true;
                        dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                        dialog.Left = -20000;
                        dialog.Top = -20000;
                        dialog.ShowActivated = false;
                        dialog.Show();
                        try
                        {
                            dialog.UpdateLayout();
                            var nextBtn = FindByAutomationId<Button>(dialog, "NextOAuthSlideButton");
                            var prevBtn = FindByAutomationId<Button>(dialog, "PrevOAuthSlideButton");
                            var slideImg = FindByAutomationId<Image>(dialog, "OAuthGuideSlideImage");
                            var caption = FindByAutomationId<TextBlock>(dialog, "OAuthSlideCaption");
                            var dot1 = FindByAutomationId<Button>(dialog, "OAuthSlideDot1");
                            var dot2 = FindByAutomationId<Button>(dialog, "OAuthSlideDot2");
                            var dotAlt = FindByAutomationId<Button>(dialog, "OAuthSlideDotAlt");
                            var dot3 = FindByAutomationId<Button>(dialog, "OAuthSlideDot3");
                            var prevArrow = FindByAutomationId<Button>(dialog, "PrevOAuthSlideArrow");
                            var nextArrow = FindByAutomationId<Button>(dialog, "NextOAuthSlideArrow");
                            var reopenBtn = FindByAutomationId<Button>(dialog, "ReopenBrowserSignInButton");
                            var copyUrlBtn = FindByAutomationId<Button>(dialog, "CopyBrowserSignInUrlButton");

                            Assert.NotNull(nextBtn);
                            Assert.NotNull(prevBtn);
                            Assert.Null(FindByAutomationId<Button>(dialog, "CancelBrowserSignInButton"));
                            Assert.NotNull(slideImg);
                            Assert.NotNull(caption);
                            Assert.NotNull(dot1);
                            Assert.NotNull(dot2);
                            Assert.NotNull(dotAlt);
                            Assert.NotNull(dot3);
                            Assert.NotNull(prevArrow);
                            Assert.NotNull(nextArrow);
                            Assert.NotNull(reopenBtn);
                            Assert.NotNull(copyUrlBtn);

                            // Side nav zones stretch vertically like the Muse setup wizard and hide at bounds.
                            Assert.Equal(VerticalAlignment.Stretch, prevArrow!.VerticalAlignment);
                            Assert.Equal(VerticalAlignment.Stretch, nextArrow!.VerticalAlignment);

                            // Slide 0 (Step 1/3): Next (accent, IsDefault) at far right, gray Start shortcut immediately to its left, Back at far left, waiting links collapsed.
                            Assert.Equal(Loc.T("次へ"), nextBtn!.Content?.ToString());
                            Assert.Equal(Loc.T("既定のブラウザーでログインする"), startBtn.Content?.ToString());
                            Assert.Equal(Loc.T("戻る"), prevBtn!.Content?.ToString());
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.Equal(DependencyProperty.UnsetValue, dot2!.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(dot2.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Hidden, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.False(reopenBtn!.IsVisible);
                            Assert.False(copyUrlBtn!.IsVisible);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X,
                                $"[{lang}] Slide 0 prevBtn overlaps startBtn");
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X,
                                $"[{lang}] Slide 0 startBtn does not sit left of nextBtn");
                            Assert.NotNull(slideImg!.Source);
                            Assert.Equal(Loc.T("手順 1/3：「確認されていません」と表示されたら、左下の「詳細」をクリックします（「詳細」がなく赤い枠が出た場合は「別パターン」へ）。"), caption!.Text);

                            var heightSlide0 = dialog.ActualHeight;
                            Assert.True(heightSlide0 > 0);

                            // Clicking "なぜこの画面が出るのですか？" opens detail popup (verify in Japanese).
                            if (lang == "ja")
                            {
                                var guideBtn = FindByAutomationId<Button>(dialog, "GoogleUnverifiedGuideButton");
                                Assert.NotNull(guideBtn);
                                guideBtn!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            }

                            // Slide 0 -> Slide 1 (Step 2/3): both side arrows visible, gray Start shortcut left of accent Next, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("手順 2/3：下に表示される「CryptDrive（安全ではないページ）に移動」をクリックします。"), caption.Text);
                            Assert.NotNull(slideImg.Source);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Slide 1 -> Slide 2 (Alt pattern / 別パターン): both side arrows visible, gray Start shortcut left of accent Next, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.True(prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X
                                < startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.True(startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X
                                < nextBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("別パターン（別アカウント追加時など）：「詳細」がなく最初から赤い枠が出た場合は、赤枠内の「CryptDrive に移動（安全でないサイト）」をクリックします。"), caption.Text);
                            Assert.NotNull(slideImg.Source);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Slide 2 -> Slide 3 (Step 3/3): Next collapses, Start promotes to AccentButtonStyle & IsDefault, Next arrow hidden, 0.0 DIP height delta.
                            nextBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.False(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                            Assert.True(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Hidden, nextArrow.Visibility);
                            Assert.Equal(Loc.T("既定のブラウザーでログインする"), startBtn.Content?.ToString());
                            Assert.Equal(Loc.T("手順 3/3：「Google ドライブのすべてのファイルの参照、編集、作成、削除」に必ずチェックを入れて「次へ」を押します。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Back link on Slide 3 -> Slide 2 (Alt), then Dot 3 -> Slide 3 (both 0.0 DIP height delta).
                            prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                            Assert.True(nextBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                            Assert.NotNull(startBtn.Template);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(Visibility.Visible, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.Equal(Loc.T("別パターン（別アカウント追加時など）：「詳細」がなく最初から赤い枠が出た場合は、赤枠内の「CryptDrive に移動（安全でないサイト）」をクリックします。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            dot3!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                            Assert.True(startBtn.IsDefault);
                            Assert.Equal(Visibility.Hidden, nextArrow.Visibility);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Clicking primary sign-in button transitions in-place to busy state with 0.0 DIP height shift.
                            startBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.False(startBtn.IsHitTestVisible);
                            Assert.False(startBtn.Focusable);
                            Assert.False(startBtn.IsDefault);
                            Assert.Equal(0.85, startBtn.Opacity, 2);
                            var busyContent = Assert.IsType<StackPanel>(startBtn.Content);
                            Assert.Contains(Loc.T("ブラウザーでログイン中…"), Texts(busyContent));

                            PumpUntil(() =>
                            {
                                lock (openedUrls) return openedUrls.Count >= 1 && reopenBtn.IsVisible && copyUrlBtn.IsVisible;
                            }, TimeSpan.FromSeconds(5));
                            dialog.UpdateLayout();

                            Assert.True(reopenBtn.IsVisible);
                            Assert.True(copyUrlBtn.IsVisible);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Flipping back to Slide 0 while busy keeps Start button in busy mode with 0.0 DIP height delta.
                            dot1!.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            dialog.UpdateLayout();
                            Assert.Equal(Visibility.Visible, startBtn.Visibility);
                            Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                            Assert.Equal(Visibility.Hidden, prevArrow.Visibility);
                            Assert.Equal(Visibility.Visible, nextArrow.Visibility);
                            Assert.False(startBtn.IsHitTestVisible);
                            Assert.Equal(Loc.T("手順 1/3：「確認されていません」と表示されたら、左下の「詳細」をクリックします（「詳細」がなく赤い枠が出た場合は「別パターン」へ）。"), caption.Text);
                            Assert.Equal(heightSlide0, dialog.ActualHeight, 1);

                            // Footer left Back button + links must not overlap right-side primary button or clip outside the 640 DIP dialog.
                            Assert.Equal(Visibility.Visible, prevBtn.Visibility);
                            var prevRight = prevBtn.TransformToAncestor(dialog).Transform(new Point(prevBtn.ActualWidth, 0)).X;
                            var reopenLeft = reopenBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X;
                            var copyRight = copyUrlBtn.TransformToAncestor(dialog).Transform(new Point(copyUrlBtn.ActualWidth, 0)).X;
                            var startLeft = startBtn.TransformToAncestor(dialog).Transform(new Point(0, 0)).X;
                            var startRight = startBtn.TransformToAncestor(dialog).Transform(new Point(startBtn.ActualWidth, 0)).X;
                            Assert.True(prevRight < reopenLeft, $"[{lang}] Footer backButton overlaps reopenLink ({prevRight:F1} >= {reopenLeft:F1})");
                            Assert.True(copyRight < startLeft, $"[{lang}] Footer links overlap startButton ({copyRight:F1} >= {startLeft:F1})");
                            Assert.True(startRight <= dialog.ActualWidth, $"[{lang}] Footer startButton clips dialog ({startRight:F1} > {dialog.ActualWidth:F1})");

                            // Emitted OAuth URL includes the matching hl=<GoogleLanguageCode> parameter.
                            string emittedUrl;
                            lock (openedUrls) emittedUrl = openedUrls[0];
                            Assert.StartsWith("https://accounts.google.com/o/oauth2/v2/auth?", emittedUrl);
                            Assert.Contains($"hl={expectedHl[lang]}", emittedUrl);
                            reopenBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            lock (openedUrls)
                            {
                                Assert.Equal(2, openedUrls.Count);
                                Assert.Equal(emittedUrl, openedUrls[1]);
                            }

                            // Copy URL link copies the OAuth URL to the clipboard (via Dialogs.CopySecret) and flashes "コピーしました".
                            if (lang == "ja")
                            {
                                var copiedText = Loc.T("コピーしました");
                                for (var attempt = 0; attempt < 5; attempt++)
                                {
                                    copyUrlBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                    if (Assert.IsType<TextBlock>(copyUrlBtn.Content).Text == copiedText) break;
                                    Thread.Sleep(25);
                                }
                                Assert.Equal(copiedText, Assert.IsType<TextBlock>(copyUrlBtn.Content).Text);
                                Assert.Equal(emittedUrl, GetClipboardTextWithRetry());
                            }

                            // Clicking "戻る" after browser sign-in starts cancels cleanly and closes the dialog.
                            prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                        }
                        finally
                        {
                            if (dialog.IsVisible) dialog.Close();
                        }
                    }
                    else if (FindByAutomationId<Button>(dialog, "GoogleUnverifiedGuideCloseButton") is { } closeGuide)
                    {
                        sawDetailDialog = true;
                        Assert.Equal(Loc.T("前の画面へ戻る"), closeGuide.Content?.ToString());
                        Assert.All(AllLogical<Image>(dialog), img => Assert.Equal(16, img.Width));
                        Assert.Equal(520, dialog.Width);
                        var allText = string.Join(" ", Texts(dialog));
                        Assert.Contains("このアプリは Google で確認されていません", allText);
                        Assert.Contains("自分専用の Google 接続キー", allText);
                        closeGuide.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    }
                };
                try
                {
                    var task = win.SignInToGoogleAsync(new GoogleSignInRequest());
                    PumpUntil(() => task.IsCompleted, TimeSpan.FromSeconds(5));
                    Assert.False(task.GetAwaiter().GetResult());
                    Assert.True(sawSignInDialog);
                    if (lang == "ja")
                    {
                        Assert.True(sawDetailDialog);

                        // Clicking the gray Start shortcut directly on Slide 0 immediately starts browser sign-in.
                        var sawSlide0Shortcut = false;
                        Dialogs.ShowForTesting = dialog =>
                        {
                            if (FindByAutomationId<Button>(dialog, "StartBrowserSignInButton") is not { } startBtn) return;
                            sawSlide0Shortcut = true;
                            dialog.WindowStartupLocation = WindowStartupLocation.Manual;
                            dialog.Left = -20000;
                            dialog.Top = -20000;
                            dialog.ShowActivated = false;
                            dialog.Show();
                            try
                            {
                                dialog.UpdateLayout();
                                var nextBtn = FindByAutomationId<Button>(dialog, "NextOAuthSlideButton")!;
                                var prevBtn = FindByAutomationId<Button>(dialog, "PrevOAuthSlideButton")!;
                                Assert.Equal(Visibility.Visible, nextBtn.Visibility);
                                Assert.Equal(DependencyProperty.UnsetValue, startBtn.ReadLocalValue(FrameworkElement.StyleProperty));
                                Assert.NotNull(startBtn.Template);
                                startBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                                dialog.UpdateLayout();
                                Assert.Equal(Visibility.Collapsed, nextBtn.Visibility);
                                Assert.Equal(Visibility.Visible, startBtn.Visibility);
                                Assert.Equal((Style?)Application.Current?.TryFindResource("AccentButtonStyle"), startBtn.Style);
                                Assert.False(startBtn.IsHitTestVisible);
                                Assert.IsType<StackPanel>(startBtn.Content);
                                prevBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                            }
                            finally
                            {
                                if (dialog.IsVisible) dialog.Close();
                            }
                        };
                        var shortcutTask = win.SignInToGoogleAsync(new GoogleSignInRequest());
                        PumpUntil(() => shortcutTask.IsCompleted, TimeSpan.FromSeconds(5));
                        Assert.False(shortcutTask.GetAwaiter().GetResult());
                        Assert.True(sawSlide0Shortcut);
                    }

                    // Account tab buttons remain enabled (never greyed out) and no SignInBanner exists.
                    if (lang == "ja")
                    {
                        var page = win.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                        Assert.Null(FindByAutomationId<StackPanel>(page, "SignInBanner"));
                        Assert.True(FindByAutomationId<Button>(page, "AddGoogleAccount")!.IsEnabled);
                        var moreBtn = FindByAutomationId<Button>(page, "AccountMoreButton");
                        Assert.NotNull(moreBtn);
                        Assert.True(moreBtn!.IsEnabled);
                        var moreMenuItems = moreBtn.ContextMenu!.Items.OfType<MenuItem>().ToList();
                        Assert.True(moreMenuItems.Single(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) == "SignOutGoogle").IsEnabled);
                        Assert.True(moreMenuItems.Single(m => System.Windows.Automation.AutomationProperties.GetAutomationId(m) == "RemoveGoogleAccount").IsEnabled);
                        Assert.True(FindByAutomationId<Button>(page, "ReplaceGoogleClient")!.IsEnabled);
                    }
                }
                finally { win.Close(); }
            });
        }
    }

    [Fact]
    public async Task Account_page_has_no_sign_in_banner_groups_needs_reauth_under_signed_out_and_never_coexists_sign_in_and_sign_out()
    {
        var accountsFolder = Path.Combine(_root, "acc-cleanup");
        var clientFile = Path.Combine(_root, "client-cleanup.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-clean","client_secret":"s-clean","project_id":"proj-clean"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        var registry = new GoogleAccountRegistry(accountsFolder, null)
        {
            DriveCheckForTesting = (_, _) => Task.CompletedTask
        };
        await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("active@example.com", "sub-active", "c-clean", "a1", "r1", 3600), CancellationToken.None);
        var reauthWithVault = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("reauth-vault@example.com", "sub-rv", "c-clean", "a2", "r2", 3600), CancellationToken.None)).Session;
        var reauthEmpty = (await registry.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("reauth-empty@example.com", "sub-re", "c-clean", "a3", "r3", 3600), CancellationToken.None)).Session;
        reauthWithVault.Demote(NeedsReauthReason.ClientChanged);
        reauthEmpty.Demote(NeedsReauthReason.GrantRevoked);
        GoogleAccounts.ForTesting.Value = registry;
        DriveSpace.SetForTesting((100L << 30, 10L << 30));
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-cleanup.json");
        new AppSettings
        {
            Vaults =
            [
                new VaultProfile { Id = "v1", Name = "V1", EncryptedFolder = "googledrive:v1", AccountEmail = "reauth-vault@example.com", AccountSub = "sub-rv" },
                new VaultProfile { Id = "v2", Name = "V2", EncryptedFolder = "googledrive:v2", AccountEmail = "signedout@example.com" }
            ]
        }.Save();

        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                var page = win.BuildPageForTesting(CryptDriveWindow.Page.Account, CryptDriveWindow.DefaultWidth);
                Assert.Null(FindByAutomationId<StackPanel>(page, "SignInBanner"));
                Assert.Null(FindByAutomationId<TextBlock>(page, "GoogleStatus"));

                var items = page.Children.OfType<FrameworkElement>().ToList();
                var signedInIdx = items.FindIndex(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SignedInAccountsTitle");
                var signedOutIdx = items.FindIndex(e => System.Windows.Automation.AutomationProperties.GetAutomationId(e) == "SignedOutAccountsTitle");
                Assert.True(signedInIdx >= 0 && signedOutIdx > signedInIdx);

                int CardIndex(string email) => items.FindIndex(e =>
                    e is Border { Child: StackPanel p } && System.Windows.Automation.AutomationProperties.GetName(p) == email);
                StackPanel CardPanel(string email) => (StackPanel)((Border)items[CardIndex(email)]).Child;

                static List<string> MoreMenuIds(StackPanel panel)
                {
                    var more = AllLogical<Button>(panel)
                        .Single(b => System.Windows.Automation.AutomationProperties.GetAutomationId(b) == "AccountMoreButton");
                    return more.ContextMenu!.Items.OfType<MenuItem>()
                        .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                }

                // Active card is under "ログイン中のアカウント" and has top-right AccountMoreButton + OpenAccountVaults (no bottom SignOutGoogle button).
                var activeIdx = CardIndex("active@example.com");
                Assert.InRange(activeIdx, signedInIdx + 1, signedOutIdx - 1);
                var activePanel = CardPanel("active@example.com");
                var activeButtons = AllLogical<Button>(activePanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults"], activeButtons);
                Assert.Equal(["SignOutGoogle", "RemoveGoogleAccount"], MoreMenuIds(activePanel));

                // Both NeedsReauth cards are under "未ログインのアカウント" and NEVER have SignOutGoogle.
                var reauthVaultIdx = CardIndex("reauth-vault@example.com");
                var reauthEmptyIdx = CardIndex("reauth-empty@example.com");
                var signedOutCardIdx = CardIndex("signedout@example.com");
                Assert.True(reauthVaultIdx > signedOutIdx);
                Assert.True(reauthEmptyIdx > signedOutIdx);
                Assert.True(signedOutCardIdx > signedOutIdx);

                var rvPanel = CardPanel("reauth-vault@example.com");
                Assert.NotNull(FindByAutomationId<TextBlock>(rvPanel, "AccountNeedsReauthReason"));
                Assert.Contains(Loc.T("再ログインが必要"), Texts(rvPanel));
                var rvButtons = AllLogical<Button>(rvPanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults", "SignInGoogleAccount"], rvButtons);
                Assert.Equal(["RemoveGoogleAccount"], MoreMenuIds(rvPanel));

                var rePanel = CardPanel("reauth-empty@example.com");
                Assert.Contains(Loc.T("再ログインが必要"), Texts(rePanel));
                var reButtons = AllLogical<Button>(rePanel)
                    .Select(System.Windows.Automation.AutomationProperties.GetAutomationId).ToList();
                Assert.Equal(["AccountMoreButton", "OpenAccountVaults", "SignInGoogleAccount"], reButtons);
                Assert.Equal(["RemoveGoogleAccount"], MoreMenuIds(rePanel));

                // Invariant across ALL cards on the Account page: SignInGoogleAccount and SignOutGoogle NEVER coexist.
                foreach (var card in AllLogical<StackPanel>(page)
                    .Where(p => System.Windows.Automation.AutomationProperties.GetAutomationId(p) is "GoogleAccountCard" or "SignedOutAccountCard"))
                {
                    var ids = AllLogical<Button>(card)
                        .Select(System.Windows.Automation.AutomationProperties.GetAutomationId)
                        .Concat(MoreMenuIds(card))
                        .ToHashSet();
                    Assert.False(ids.Contains("SignInGoogleAccount") && ids.Contains("SignOutGoogle"),
                        $"Card {System.Windows.Automation.AutomationProperties.GetName(card)} must never show both sign-in and sign-out.");
                }
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void SignedOutPrompt_offers_direct_google_sign_in_when_client_exists()
    {
        var accountsFolder = Path.Combine(_root, "signed-out-prompt-acc");
        var clientFile = Path.Combine(_root, "signed-out-prompt-client.json");
        var missingClientFile = Path.Combine(_root, "signed-out-prompt-missing.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"c-prompt","client_secret":"s-prompt","project_id":"proj-prompt"}}""");
        GoogleAccounts.ForTesting.Value = new GoogleAccountRegistry(accountsFolder, null);
        GoogleAccount.SignedInForTesting.Value = null;
        Loc.SetForTesting("ja");

        WindowPagesTests.OnSta(() =>
        {
            var win = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                GoogleAuth.ClientFileForTesting.Value = clientFile;
                Assert.True(GoogleAuth.HasClient);
                var vaultsWithKey = win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var btnWithKey = FindByAutomationId<Button>(vaultsWithKey, "OpenAccountSettings");
                Assert.NotNull(btnWithKey);
                Assert.Contains(Loc.T("Google にログイン"), Texts(btnWithKey!));

                GoogleAuth.ClientFileForTesting.Value = missingClientFile;
                Assert.False(GoogleAuth.HasClient);
                var vaultsWithoutKey = win.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                var promptWithoutKey = FindByAutomationId<Border>(vaultsWithoutKey, "SignedOutPrompt");
                Assert.NotNull(promptWithoutKey);
                Assert.Contains(Loc.T("Google ドライブの接続設定が必要です"), Texts(promptWithoutKey!));
                var btnWithoutKey = FindByAutomationId<Button>(vaultsWithoutKey, "OpenAccountSettings");
                Assert.NotNull(btnWithoutKey);
                Assert.Contains(Loc.T("接続設定ウィザードを開く…"), Texts(btnWithoutKey!));
                var prevShow = Dialogs.ShowForTesting;
                var openedChoiceView = false;
                Dialogs.ShowForTesting = dlg =>
                {
                    try
                    {
                        Assert.NotNull(FindByAutomationId<Grid>(dlg, "GoogleSetupWizardChoiceView"));
                        openedChoiceView = true;
                    }
                    finally { dlg.Close(); }
                };
                try
                {
                    btnWithoutKey!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                }
                finally { Dialogs.ShowForTesting = prevShow; }
                Assert.True(openedChoiceView);
                Assert.Equal(CryptDriveWindow.Page.Vaults, win.CurrentPageForTesting);
            }
            finally { win.Close(); }
        });
    }

    // ---------------------------------------------------------------- Helpers

    internal sealed class TreeFakeFileSystem(
        string fsId,
        string displayName,
        Dictionary<string, List<VaultFsItem>> folders,
        Action<string>? onDeleted = null,
        Action<string, string>? onMoved = null) : IVaultFileSystem
    {
        public string FsId { get; } = fsId;
        public string DisplayName { get; } = displayName;
        public event Action<string>? Changed { add { } remove { } }

        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(folders.TryGetValue(folder, out var list) ? list.ToList() : []);

        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult(folders.Values.SelectMany(l => l).FirstOrDefault(i => i.Path == path));

        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeleteAsync(string path, CancellationToken cancellationToken = default)
        {
            RemovePath(path);
            onDeleted?.Invoke(path);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
        {
            lock (folders)
                Assert.Equal(folders.Values.SelectMany(items => items).Single(item => item.Path == path).Version, expectedVersion);
            return DeleteAsync(path, cancellationToken);
        }

        public async Task<bool> DeleteEmptyDirectoryAsync(string path, DirectoryKey? expectedKey, CancellationToken cancellationToken = default)
        {
            if (folders.TryGetValue(path, out var children) && children.Count != 0) return false;
            await DeleteAsync(path, cancellationToken);
            return true;
        }

        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default)
        {
            onMoved?.Invoke(from, to);
            return Task.CompletedTask;
        }

        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;

        private void RemovePath(string path)
        {
            lock (folders)
            {
                foreach (var list in folders.Values) list.RemoveAll(i => i.Path == path);
                folders.Remove(path);
            }
        }
    }

    private static void PumpUntil(Func<bool> predicate, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!predicate() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    private static void PumpFor(TimeSpan duration)
    {
        var deadline = DateTime.UtcNow + duration;
        while (DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new DispatcherOperationCallback(_ => { frame.Continue = false; return null; }), null);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(15);
        }
    }

    private static IEnumerable<T> AllLogical<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in AllLogical<T>(child)) yield return inner;
        }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && System.Windows.Automation.AutomationProperties.GetAutomationId(root) == id) return match;
        var visualCount = root is Visual ? VisualTreeHelper.GetChildrenCount(root) : 0;
        for (var i = 0; i < visualCount; i++)
            if (FindByAutomationId<T>(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static string GetClipboardTextWithRetry()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var text = Clipboard.GetText();
                if (text.Length > 0 || attempt >= 10) return text;
                Thread.Sleep(25);
            }
            catch (System.Runtime.InteropServices.ExternalException) when (attempt < 10) { Thread.Sleep(25); }
        }
    }

    private static List<string> Texts(DependencyObject root)
    {
        var list = new List<string>();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) list.Add(tb.Text);
            else if (node is ContentControl cc && cc.Content is string s && !string.IsNullOrEmpty(s)) list.Add(s);
            var visualCount = node is Visual ? VisualTreeHelper.GetChildrenCount(node) : 0;
            if (visualCount > 0)
            {
                for (var i = 0; i < visualCount; i++) Walk(VisualTreeHelper.GetChild(node, i));
            }
            else
            {
                foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>()) Walk(child);
            }
        }
        Walk(root);
        return list;
    }
}
}

// ============================================================================
// Consolidated from: SearchBoxCaretTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// The search box's caret, typed words and placeholder where Windows 11's File Explorer has them (owner, 2026-12-05: "the
/// | of the search box is in the wrong place"; it blinked 27 DIP in, in the placeholder's second character). Measured on
/// Windows 11 26H2 at 300 % (its search box 96 px high): the caret is 1 × 19 DIP from 11 DIP in and 6 DIP down (its
/// pixels the 34th to 36th columns, the 19th to 75th rows); the typed words start there ("H" from 36.57 px, its rows 33
/// to 62); the placeholder stays while the box has the focus, its words one space further in (UI Automation reads
/// " CryptDriveの検索"), on the same baseline; the words are 14 DIP. The drawing is checked off screen (as the other
/// window tests); the caret itself only shows in a window with the focus, which <see cref="Screen_captures_match_windows_11"/>
/// draws on the screen when <c>CRYPTDRIVE_SEARCH_CARET_PNG</c> names a folder for its enlarged pictures.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class SearchBoxCaretTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "search-caret-" + Guid.NewGuid().ToString("N"));

    /// <summary>Windows 11's search box at 300 % (pixels from the box's top left corner): the caret's columns and rows, the typed "H"'s rows and left edge.</summary>
    private const int CaretLeftPx = 33, CaretRightPx = 36, CaretTopPx = 18, CaretBottomPx = 75, InkTopPx = 33, InkBottomPx = 63;
    private const double TypedHLeftPx = 36.57;

    private readonly ITestOutputHelper _output;

    public SearchBoxCaretTests(ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private void UseSettings()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings().Save();
    }

    private static VaultExplorerWindow NewWindow(ThemeMode theme, bool shown = false)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
            ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
        };
        return new VaultExplorerWindow(host) { ThemeMode = theme, ShowActivated = shown };
    }

    /// <summary>
    /// The window laid out at its first size, without showing it (as <see cref="ExplorerTests"/> does), with its handle
    /// made (never shown): WPF puts its Windows 11 theme's brushes on a window then.
    /// </summary>
    private static void Layout(VaultExplorerWindow window)
    {
        new WindowInteropHelper(window).EnsureHandle();
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
        content.Arrange(new Rect(0, 0, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
        content.UpdateLayout();
        Pump(0);
    }

    private static void Pump(int milliseconds)
    {
        var end = DateTime.UtcNow.AddMilliseconds(milliseconds);
        do
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            if (milliseconds > 0) Thread.Sleep(10);
        } while (DateTime.UtcNow < end);
    }

    private static (Grid Box, TextBox Text, TextBlock Placeholder, ScrollViewer Host) Parts(VaultExplorerWindow window)
    {
        var box = (Grid)window.SearchBoxForTesting.SearchBox!;
        var text = window.SearchTextBoxForTesting;
        var placeholder = box.Children.OfType<TextBlock>().First(block => block.Text.EndsWith(" の検索", StringComparison.Ordinal));
        var host = (ScrollViewer)text.Template.FindName("PART_ContentHost", text);
        return (box, text, placeholder, host);
    }

    /// <summary>
    /// The caret and the typed words start 11 DIP in (WPF's own 2 DIP inside a text box taken back, the box's Padding not
    /// put there twice), on a 19 DIP line 6 DIP down: where Windows 11's are. WPF draws its caret across the insertion
    /// point, so its layer is moved on by half the caret's width (Windows 11's starts at it).
    /// </summary>
    [Fact]
    public void The_caret_starts_11_DIP_in_on_a_19_DIP_line_6_DIP_down()
    {
        UseSettings();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow(ThemeMode.Light);
            try
            {
                Layout(window);
                var (box, text, _, host) = Parts(window);
                Assert.Equal(11, VaultExplorerWindow.SearchTextLeft);
                Assert.Equal((19.0, 6.0, 14.0), (VaultExplorerWindow.SearchLineHeight, VaultExplorerWindow.SearchLineTop, VaultExplorerWindow.SearchFontSize));
                Assert.Equal(VaultExplorerWindow.AddressBoxHeight, box.ActualHeight, 0.01);
                Assert.Equal(VaultExplorerWindow.SearchBoxPadding, text.Padding);
                Assert.Equal(VaultExplorerWindow.SearchFontSize, text.FontSize);

                foreach (var typed in new[] { "", "H", "保管庫" })
                {
                    text.Text = typed;
                    text.UpdateLayout();
                    var caret = text.GetRectFromCharacterIndex(0);
                    var at = text.TranslatePoint(caret.TopLeft, box);
                    Assert.Equal(VaultExplorerWindow.SearchTextLeft, at.X, 0.01);
                    Assert.Equal(VaultExplorerWindow.SearchLineTop, at.Y, 0.01);
                    Assert.Equal(VaultExplorerWindow.SearchLineHeight, caret.Height, 0.01);
                }
                // (the content host is the line itself: the words start at its left edge)
                var hostAt = host.TranslatePoint(new Point(0, 0), box);
                Assert.Equal(new Point(VaultExplorerWindow.SearchTextLeft, VaultExplorerWindow.SearchLineTop), hostAt);
                Assert.Equal(VaultExplorerWindow.SearchLineHeight, host.ActualHeight, 0.01);

                // The caret's layer: on by half the caret's width (WPF centres its caret on the insertion point).
                var layer = AdornerLayer.GetAdornerLayer((Visual)host.Content);
                Assert.NotNull(layer);
                var shift = Assert.IsType<TranslateTransform>(layer.RenderTransform);
                Assert.Equal((SystemParameters.CaretWidth / 2, 0.0), (shift.X, shift.Y));
                // (only the search box's: the window's own layer is not moved)
                var windowLayer = AdornerLayer.GetAdornerLayer(box);
                Assert.NotSame(layer, windowLayer);
                Assert.True(windowLayer is null || windowLayer.RenderTransform is not TranslateTransform { X: > 0 });
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The placeholder's block starts where the typed words do, on their line (the same font, size and line: its top 6
    /// DIP down, 19 high), its words one space of Segoe UI further in, in the words' secondary colour (Windows 11's
    /// placeholder grey); it stays while the box has the focus and nothing is typed, and goes when something is.
    /// </summary>
    [Fact]
    public void The_placeholder_starts_one_space_after_the_caret_on_its_line()
    {
        UseSettings();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            foreach (var dark in new[] { false, true })
            {
                var look = AppTheme.Current;
                AppTheme.Start(dark ? AppTheme.Dark : AppTheme.Light);
                var window = NewWindow(dark ? ThemeMode.Dark : ThemeMode.Light);
                try
                {
                    Layout(window);
                    var (box, text, placeholder, _) = Parts(window);
                    Assert.EndsWith(" の検索", placeholder.Text, StringComparison.Ordinal);
                    var at = placeholder.TranslatePoint(new Point(0, 0), box);
                    Assert.Equal(new Point(VaultExplorerWindow.SearchTextLeft, VaultExplorerWindow.SearchLineTop), at);
                    Assert.Equal(VaultExplorerWindow.SearchLineHeight, placeholder.ActualHeight, 0.01);
                    // (cut short where Windows 11's is cut: 45 DIP before the box's right edge, with "…")
                    Assert.Equal(box.ActualWidth - VaultExplorerWindow.SearchPlaceholderRight, at.X + placeholder.ActualWidth, 0.01);
                    Assert.Equal(TextTrimming.CharacterEllipsis, placeholder.TextTrimming);
                    Assert.Equal(14 * 0.27392578125, VaultExplorerWindow.SearchPlaceholderIndent, 1e-9);
                    Assert.Equal(VaultExplorerWindow.SearchPlaceholderIndent, placeholder.Padding.Left);
                    Assert.Same(text.FontFamily, placeholder.FontFamily);
                    Assert.Equal(text.FontSize, placeholder.FontSize);
                    // (the line is Windows 11's, whatever the language's font: 19 DIP, the baseline 15.1 DIP down it)
                    Assert.Equal(VaultExplorerWindow.SearchLineHeight / VaultExplorerWindow.SearchFontSize, text.FontFamily.LineSpacing, 1e-9);
                    Assert.Equal(2210.0 / 2048, text.FontFamily.Baseline, 1e-9);
                    Assert.Equal(UiFonts.Font.Source, Assert.Single(text.FontFamily.FamilyMaps).Target);

                    // Windows 11's placeholder grey (the theme's TextFillColorSecondary) as an opaque colour at its
                    // opacity (WPF draws words in a see-through colour more opaque than it is).
                    var secondary = ((SolidColorBrush)window.FindResource("TextFillColorSecondaryBrush")).Color;
                    var (ink, inkOpacity) = VaultExplorerWindow.SearchPlaceholderInk(dark);
                    Assert.Equal(Color.FromRgb(secondary.R, secondary.G, secondary.B), ink);
                    Assert.Equal(secondary.A / 255.0, inkOpacity, 1e-9);
                    Assert.Equal(ink, ((SolidColorBrush)placeholder.Foreground).Color);
                    Assert.Equal(inkOpacity, placeholder.Opacity);
                    // The caret: Windows 11's measured colour in the dark look, the words' in the light one.
                    var caret = ((SolidColorBrush)text.CaretBrush).Color;
                    Assert.Equal(dark ? VaultExplorerWindow.SearchCaretDark : ((SolidColorBrush)window.FindResource("TextFillColorPrimaryBrush")).Color, caret);

                    Assert.Equal(Visibility.Visible, placeholder.Visibility);
                    text.Text = "H";
                    Assert.Equal(Visibility.Hidden, placeholder.Visibility);
                    text.Text = "";
                    Assert.Equal(Visibility.Visible, placeholder.Visibility);
                }
                finally
                {
                    window.Close();
                    AppTheme.Start(look);
                }
            }
        });
    }

    /// <summary>
    /// Drawn at 300 % (off screen), the typed "H" is where Windows 11's is (its left edge 36.57 px in, its rows 33 to 62),
    /// and the placeholder's "H" one space (11.5 px) further in on the same rows; the accent line along the bottom while
    /// the box is typed in is the rounded box's bottom 2 DIP (6 rows, its corners rounded as the box's).
    /// </summary>
    [Fact]
    public void Drawn_at_300_percent_the_words_are_where_windows_11s_are()
    {
        UseSettings();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var look = AppTheme.Current;
            AppTheme.Start(AppTheme.Light);
            var window = NewWindow(ThemeMode.Light);
            // (shown far off the screen, as StoreScreenshots draws the windows: a window never shown draws no words)
            window.ShowInTaskbar = false;
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            (window.Left, window.Top, window.Width, window.Height) = (-20000, -20000, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight);
            try
            {
                window.Show();
                Pump(300);
                var (box, text, placeholder, _) = Parts(window);
                text.Text = "H";
                Pump(0);
                var typed = Ink(Render(box, 3));
                text.Text = "";
                placeholder.Text = "H";
                Pump(0);
                var shown = Ink(Render(box, 3));
                _output.WriteLine($"typed H: left {typed.Left:F2} px, rows {typed.Top}..{typed.Bottom - 1}; placeholder H: left {shown.Left:F2} px, rows {shown.Top}..{shown.Bottom - 1}");

                Assert.Equal(TypedHLeftPx, typed.Left, 0.5);
                Assert.Equal((InkTopPx, InkBottomPx), (typed.Top, typed.Bottom));
                Assert.Equal((InkTopPx, InkBottomPx), (shown.Top, shown.Bottom));
                Assert.Equal(VaultExplorerWindow.SearchPlaceholderIndent * 3, shown.Left - typed.Left, 0.5);

                // The accent line: the bottom 6 rows of the rounded box (its corners too), nothing above them.
                var underline = (FrameworkElement)text.Template.FindName("Underline", text);
                underline.Visibility = Visibility.Visible;
                Pump(0);
                var (pixels, width, height) = Render(box, 3);
                var accent = ((SolidColorBrush)window.FindResource("AccentFillColorDefaultBrush")).Color;
                bool IsAccent(int x, int y) => Near(pixels, width, x, y, accent);
                Assert.Equal(96, height);
                for (var y = 0; y < 90; y++) Assert.False(IsAccent(width / 2, y), $"row {y} is the accent's");
                for (var y = 90; y < 96; y++) Assert.True(IsAccent(width / 2, y), $"row {y} is not the accent's");
                // (Windows 11's first accent pixel of each of those rows, from the left edge: 3, 4, 5, 6, 8, 10 for its
                // corner of 4 DIP; WPF draws the same corner, its antialiasing up to a pixel further out)
                int[] windows11 = [3, 4, 5, 6, 8, 10];
                _output.WriteLine("underline's first accent pixels: " + string.Join(", ", Enumerable.Range(90, 6).Select(y => Enumerable.Range(0, 20).FirstOrDefault(x => IsAccent(x, y), -1))));
                for (var row = 0; row < 6; row++)
                {
                    var first = Enumerable.Range(0, 20).First(x => IsAccent(x, 90 + row));
                    Assert.InRange(first, windows11[row] - 1, windows11[row] + 1);
                }
            }
            finally { window.Close(); AppTheme.Start(look); }
        });
    }

    /// <summary>
    /// <paramref name="element"/> as its window draws it at <paramref name="scale"/> times its size (premultiplied BGRA):
    /// the window's content drawn whole (as StoreScreenshots does), the element's part of it cut out.
    /// </summary>
    private static (byte[] Pixels, int Width, int Height) Render(FrameworkElement element, int scale)
    {
        var root = (FrameworkElement)Window.GetWindow(element)!.Content;
        var whole = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * scale), (int)Math.Ceiling(root.ActualHeight * scale), 96.0 * scale, 96.0 * scale, PixelFormats.Pbgra32);
        whole.Render(root);
        var at = element.TranslatePoint(new Point(0, 0), root);
        int x = (int)Math.Round(at.X * scale), y = (int)Math.Round(at.Y * scale);
        int width = (int)Math.Round(element.ActualWidth * scale), height = (int)Math.Round(element.ActualHeight * scale);
        var pixels = new byte[width * height * 4];
        new CroppedBitmap(whole, new Int32Rect(x, y, width, height)).CopyPixels(pixels, width * 4, 0);
        return (pixels, width, height);
    }

    private static bool Near(byte[] pixels, int width, int x, int y, Color color)
    {
        var at = (y * width + x) * 4;
        return Math.Abs(pixels[at + 2] - color.R) < 40 && Math.Abs(pixels[at + 1] - color.G) < 40 && Math.Abs(pixels[at] - color.B) < 40 && pixels[at + 3] > 200;
    }

    /// <summary>
    /// The words' ink in the box's left part (the magnifier and the border left out): its left edge to a fraction of a
    /// pixel (by how much of the first column it covers), its first row and the row after its last.
    /// </summary>
    private static (double Left, int Top, int Bottom) Ink((byte[] Pixels, int Width, int Height) picture)
    {
        var (pixels, width, height) = picture;
        // (the box's fill: the colour in the middle of its right half, away from words and the magnifier)
        int Gray(int x, int y) { var at = (y * width + x) * 4; return (pixels[at] + pixels[at + 1] + pixels[at + 2]) / 3; }
        var fill = Gray(width / 2 + 40, height / 2);
        int Depth(int x, int y) => Math.Max(0, fill - Gray(x, y));
        var full = 0;
        for (var y = 6; y < height - 9; y++) for (var x = 6; x < width / 2; x++) full = Math.Max(full, Depth(x, y));
        Assert.True(full > 80, "no words drawn");
        var columns = Enumerable.Range(6, width / 2 - 6).Where(x => Enumerable.Range(6, height - 15).Any(y => Depth(x, y) > full / 8)).ToList();
        var rows = Enumerable.Range(6, height - 15).Where(y => columns.Any(x => Depth(x, y) > full / 2)).ToList();
        var first = columns[0];
        var cover = Enumerable.Range(6, height - 15).Max(y => Depth(first, y)) / (double)full;
        return (first + 1 - cover, rows[0], rows[^1] + 1);
    }

    // ---- On the screen: the caret itself, and the pictures ----

    [DllImport("user32.dll")] private static extern nint GetDC(nint hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hwnd, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int w, int h);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint dst, int x, int y, int w, int h, nint src, int sx, int sy, uint rop);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool on);

    private sealed record Shot(byte[] Pixels, int Width, int Height)
    {
        public int Gray(int x, int y) { var at = (y * Width + x) * 4; return (Pixels[at] + Pixels[at + 1] + Pixels[at + 2]) / 3; }

        public BitmapSource Enlarged(int times)
        {
            var big = new byte[Width * times * Height * times * 4];
            for (var y = 0; y < Height * times; y++)
                for (var x = 0; x < Width * times; x++)
                    Array.Copy(Pixels, ((y / times) * Width + x / times) * 4, big, (y * Width * times + x) * 4, 4);
            for (var at = 3; at < big.Length; at += 4) big[at] = 255;
            var source = BitmapSource.Create(Width * times, Height * times, 96, 96, PixelFormats.Bgra32, null, big, Width * times * 4);
            source.Freeze();
            return source;
        }
    }

    private static Shot Grab(Int32Rect r)
    {
        var screen = GetDC(0);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, r.Width, r.Height);
        var old = SelectObject(memory, bitmap);
        BitBlt(memory, 0, 0, r.Width, r.Height, screen, r.X, r.Y, 0x00CC0020 | 0x40000000);
        SelectObject(memory, old);
        var source = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
        DeleteObject(bitmap);
        DeleteDC(memory);
        ReleaseDC(0, screen);
        var pixels = new byte[r.Width * r.Height * 4];
        new FormatConvertedBitmap(source, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, r.Width * 4, 0);
        return new Shot(pixels, r.Width, r.Height);
    }

    private static void SavePng(BitmapSource source, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    /// <summary>The caret's columns and rows in a picture of the box from <paramref name="margin"/> pixels out: the one tall bright (or dark) line.</summary>
    private static (int Left, int Right, int Top, int Bottom)? Caret(Shot shot, Shot without, int marginX, int marginY)
    {
        var changed = new List<(int X, int Y)>();
        for (var y = 0; y < shot.Height; y++)
            for (var x = 0; x < shot.Width; x++)
                if (Math.Abs(shot.Gray(x, y) - without.Gray(x, y)) > 60) changed.Add((x, y));
        if (changed.Count == 0) return null;
        return (changed.Min(p => p.X) - marginX, changed.Max(p => p.X) + 1 - marginX, changed.Min(p => p.Y) - marginY, changed.Max(p => p.Y) + 1 - marginY);
    }

    /// <summary>
    /// The search box on the screen (in CryptDrive's dark look, as this PC's Windows), unfocused, with the focus and its
    /// caret, and with "C" typed: the caret's pixels are Windows 11's (at a whole scale), and the three pictures are
    /// written enlarged four times to the folder <c>CRYPTDRIVE_SEARCH_CARET_PNG</c> names (with Windows 11's own beside
    /// them when <c>CRYPTDRIVE_SEARCH_CARET_REFERENCE</c> names a folder of them: 1-unfocused.png, 2-focused.png,
    /// 3-typed.png, the box from 24 × 18 px out). Otherwise nothing is drawn.
    /// </summary>
    [Fact]
    public void Screen_captures_match_windows_11()
    {
        var folder = Environment.GetEnvironmentVariable("CRYPTDRIVE_SEARCH_CARET_PNG");
        if (string.IsNullOrEmpty(folder)) return;
        var reference = Environment.GetEnvironmentVariable("CRYPTDRIVE_SEARCH_CARET_REFERENCE");
        Directory.CreateDirectory(folder);
        UseSettings();
        var log = new System.Text.StringBuilder();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            AppTheme.Start(AppTheme.Dark);
            var previous = GetForegroundWindow();
            var window = NewWindow(ThemeMode.Dark, shown: true);
            try
            {
                window.Left = 40; window.Top = 40; window.Width = 1200; window.Height = 700;
                window.Topmost = true;
                window.Show();
                var handle = new WindowInteropHelper(window).Handle;
                var foreground = GetWindowThreadProcessId(GetForegroundWindow(), out _);
                AttachThreadInput(GetCurrentThreadId(), foreground, true);
                SetForegroundWindow(handle);
                AttachThreadInput(GetCurrentThreadId(), foreground, false);
                window.Activate();
                Pump(1000);
                var (box, text, placeholder, _) = Parts(window);
                // (what a vault named "CryptDrive" shows, as the folder Windows 11's pictures were taken in)
                placeholder.Text = Loc.F("{0} の検索", "CryptDrive");
                Pump(200);
                var scale = VisualTreeHelper.GetDpi(box).PixelsPerDip;
                var topLeft = box.PointToScreen(new Point(0, 0));
                const int marginX = 24, marginY = 18;
                var area = new Int32Rect((int)Math.Round(topLeft.X) - marginX, (int)Math.Round(topLeft.Y) - marginY,
                    (int)Math.Round(box.ActualWidth * scale) + 2 * marginX, (int)Math.Round(box.ActualHeight * scale) + 2 * marginY);
                log.AppendLine($"scale {scale}, box at {topLeft}, {box.ActualWidth} x {box.ActualHeight} DIP, window active {window.IsActive}");
                var unfocused = Grab(area);

                text.Focus();
                Keyboard.Focus(text);
                // (the caret blinks: the pictures with it and without it)
                Shot? on = null, off = null;
                for (var i = 0; i < 40 && (on is null || off is null); i++)
                {
                    Pump(40);
                    var frame = Grab(area);
                    var bright = Enumerable.Range(marginY + 10, (int)(box.ActualHeight * scale) - 20).Count(y => frame.Gray(marginX + (int)(11.5 * scale), y) > 150);
                    if (bright > 10 * scale) on ??= frame; else off ??= frame;
                }
                log.AppendLine($"keyboard focus {text.IsKeyboardFocused}, caret seen {on is not null}, without {off is not null}");
                log.AppendLine($"placeholder {placeholder.Foreground} opacity {placeholder.Opacity}, words {text.Foreground}, caret {text.CaretBrush}, fill {text.Background}");
                text.Text = "C";
                text.CaretIndex = 1;
                Shot? typedOn = null, typedOff = null;
                for (var i = 0; i < 40 && (typedOn is null || typedOff is null); i++)
                {
                    Pump(40);
                    var frame = Grab(area);
                    var caretX = marginX + (int)Math.Round((text.TranslatePoint(text.GetRectFromCharacterIndex(1).TopLeft, box).X + 0.5) * scale);
                    var bright = Enumerable.Range(marginY + 10, (int)(box.ActualHeight * scale) - 20).Count(y => frame.Gray(caretX, y) > 150);
                    if (bright > 10 * scale) typedOn ??= frame; else typedOff ??= frame;
                }

                SavePng(unfocused.Enlarged(4), Path.Combine(folder, "1-unfocused-x4.png"));
                if (on is not null) SavePng(on.Enlarged(4), Path.Combine(folder, "2-focused-caret-x4.png"));
                if (typedOn is not null) SavePng(typedOn.Enlarged(4), Path.Combine(folder, "3-typed-x4.png"));
                if (on is not null && off is not null && Caret(on, off, marginX, marginY) is { } caret)
                {
                    log.AppendLine($"caret (empty box): columns {caret.Left}..{caret.Right - 1}, rows {caret.Top}..{caret.Bottom - 1}");
                    if (scale == 3)
                    {
                        Assert.Equal((CaretLeftPx, CaretRightPx, CaretTopPx, CaretBottomPx), caret);
                    }
                }
                if (typedOn is not null && typedOff is not null && Caret(typedOn, typedOff, marginX, marginY) is { } after)
                    log.AppendLine($"caret (after \"C\"): columns {after.Left}..{after.Right - 1}, rows {after.Top}..{after.Bottom - 1}");

                if (!string.IsNullOrEmpty(reference))
                {
                    foreach (var (name, ours) in new[] { ("1-unfocused", unfocused), ("2-focused", on), ("3-typed", typedOn) })
                    {
                        var path = Path.Combine(reference, name + ".png");
                        if (ours is null || !File.Exists(path)) continue;
                        var theirs = new FormatConvertedBitmap(new BitmapImage(new Uri(path)), PixelFormats.Bgra32, null, 0);
                        // Windows 11's above, CryptDrive's below, both from the box's left edge, 4 times.
                        int width = Math.Min(theirs.PixelWidth, ours.Width), height = theirs.PixelHeight + 6 + ours.Height;
                        var pixels = new byte[width * height * 4];
                        var top = new byte[theirs.PixelWidth * theirs.PixelHeight * 4];
                        theirs.CopyPixels(top, theirs.PixelWidth * 4, 0);
                        for (var y = 0; y < theirs.PixelHeight; y++) Array.Copy(top, y * theirs.PixelWidth * 4, pixels, y * width * 4, width * 4);
                        for (var y = theirs.PixelHeight; y < theirs.PixelHeight + 6; y++) for (var x = 0; x < width; x++) { var at = (y * width + x) * 4; pixels[at] = 0; pixels[at + 1] = 0; pixels[at + 2] = 200; pixels[at + 3] = 255; }
                        for (var y = 0; y < ours.Height; y++) Array.Copy(ours.Pixels, y * ours.Width * 4, pixels, (theirs.PixelHeight + 6 + y) * width * 4, width * 4);
                        SavePng(new Shot(pixels, width, height).Enlarged(4), Path.Combine(folder, $"{name}-windows11-above-cryptdrive-below-x4.png"));
                    }
                }
            }
            finally
            {
                window.Close();
                AppTheme.Start(null);
                if (previous != 0) SetForegroundWindow(previous);
            }
        });
        File.WriteAllText(Path.Combine(folder, "measured.txt"), log.ToString());
        _output.WriteLine(log.ToString());
    }
}
}

// ============================================================================
// Consolidated from: SteadyDialogTests.cs (3 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using CryptDrive.Localization;
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// A check box, a switch or the eye of a password never changes the size of the window it is in: the lock dialog's
/// words under "このPCに保存した自動解錠キーも削除する" keep room for the longer of their two texts in every language, and
/// a password input is as tall shown as hidden.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class SteadyDialogTests
{
    private static T Find<T>(DependencyObject parent, Func<T, bool> which) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if (child is T found && which(found)) return found;
            if (Find(child, which) is { } deeper) return deeper;
        }
        return null!;
    }

    [Fact]
    public void TheLockDialogKeepsItsSizeWhenItsBoxIsCheckedInEveryLanguage()
    {
        WindowPagesTests.OnSta(() =>
        {
            try
            {
                foreach (var (code, _) in Loc.Languages.Where(language => language.Code.Length > 0))
                {
                    Loc.SetForTesting(code);
                    var sizes = new List<(double Width, double Height)>();
                    string? first = null, checkedText = null;
                    Dialogs.ShowForTesting = window =>
                    {
                        // (the app's icon is made once, on another test's thread)
                        window.Icon = null;
                        window.ShowActivated = false;
                        window.Left = -20000;
                        window.Top = -20000;
                        window.Show();
                        window.UpdateLayout();
                        var box = Find<CheckBox>(window, check => System.Windows.Automation.AutomationProperties.GetAutomationId(check) == "ConfirmOption");
                        var note = Find<TextBlock>(window, text => System.Windows.Automation.AutomationProperties.GetAutomationId(text) == "ConfirmOptionNote");
                        first = note.Text;
                        sizes.Add((window.ActualWidth, window.ActualHeight));
                        foreach (var on in new[] { true, false, true })
                        {
                            box.IsChecked = on;
                            window.UpdateLayout();
                            if (on) checkedText = note.Text;
                            sizes.Add((window.ActualWidth, window.ActualHeight));
                        }
                        window.Close();
                    };
                    const string shortNote = "Option is off: current settings stay unchanged.";
                    const string longNote = "Option is on: this longer explanatory note wraps across multiple lines to verify that Dialogs.ConfirmWithCheck reserves enough vertical room up front so toggling the checkbox never resizes the dialog window.";
                    string NoteFor(bool on) => on ? longNote : shortNote;
                    Dialogs.ConfirmWithCheck(null, "Confirm action?", "Verify steady height when toggling an option.", "Enable additional option", NoteFor, Loc.T("ロックする"), cancelText: Loc.T("しない"));
                    Assert.Equal(4, sizes.Count);
                    // The words do change; the window does not, not by a fraction of a DIP.
                    Assert.Equal(shortNote, first);
                    Assert.Equal(longNote, checkedText);
                    Assert.All(sizes, size => Assert.Equal(sizes[0], size));
                }
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                Loc.SetForTesting(Loc.Source);
            }
        });
    }

    [Fact]
    public void ThePasswordInputIsAsTallShownAsHidden()
    {
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var box = new SecretBox { Width = 400 };
            var window = new Window { Content = box, SizeToContent = SizeToContent.Height, Width = 440, ShowActivated = false, Left = -20000, Top = -20000 };
            try
            {
                window.Show();
                box.Password = "pa ss 日本語!";
                window.UpdateLayout();
                var heights = new List<double> { window.ActualHeight };
                foreach (var show in new[] { true, false, true, false })
                {
                    box.Reveal(show);
                    window.UpdateLayout();
                    heights.Add(window.ActualHeight);
                }
                Assert.All(heights, height => Assert.Equal(heights[0], height));
                Assert.Equal("pa ss 日本語!", box.Password);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>The room kept for words that change: the longest of them, whichever is shown.</summary>
    [Fact]
    public void ASteadyNoteIsAsTallAsItsLongestText()
    {
        WindowPagesTests.OnSta(() =>
        {
            var (area, said) = Dialogs.SteadyNote(["短い", string.Concat(Enumerable.Repeat("長い文章です。", 30))], () => new TextBlock { TextWrapping = TextWrapping.Wrap });
            said.Text = "短い";
            area.Measure(new Size(300, double.PositiveInfinity));
            var tall = area.DesiredSize.Height;
            said.Text = string.Concat(Enumerable.Repeat("長い文章です。", 30));
            area.Measure(new Size(300, double.PositiveInfinity));
            Assert.Equal(tall, area.DesiredSize.Height);
            Assert.True(tall > 40);
            Assert.All(area.Children.OfType<TextBlock>().Where(text => !ReferenceEquals(text, said)), sizer =>
            {
                Assert.Equal(Visibility.Hidden, sizer.Visibility);
                Assert.False(sizer.IsHitTestVisible);
                Assert.False(sizer.Focusable);
            });
        });
    }
}
}

// ============================================================================
// Consolidated from: ThemeTests.cs (4 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using CryptDrive.Localization;
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// The look chosen in "全般" ("外観（テーマ）"): saved in settings.json ("" follows Windows, "Light", "Dark"), mapped to
/// WPF's theme and to the dark frame Windows draws, and changed from the list on "全般" at once. The settings are a file of
/// the test's own; nothing of this PC's is read or written.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ThemeTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "theme", Guid.NewGuid().ToString("N"));

    public ThemeTests() => AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");

    public void Dispose()
    {
        AppTheme.Start(AppTheme.FollowWindows);
        AppSettings.PathForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); } catch (DirectoryNotFoundException) { }
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("System", "")]
    [InlineData("Light", "Light")]
    [InlineData("Dark", "Dark")]
    [InlineData("dark", "Dark")]
    [InlineData("Sepia", "")]
    public void The_theme_is_saved_and_an_unknown_one_follows_Windows(string saved, string expected)
    {
        Directory.CreateDirectory(_root);
        // (as an older or newer version, or a hand edit, may have left it in the file)
        File.WriteAllText(AppSettings.SettingsPath, $$"""{ "Theme": "{{saved}}", "Language": "en" }""");
        var read = AppSettings.Load();
        Assert.Equal(expected, read.Theme);
        Assert.Equal("en", read.Language);
        // Round trip: what is saved is read back as it is.
        (read with { Theme = AppTheme.Dark }).Save();
        Assert.Equal(AppTheme.Dark, AppSettings.Load().Theme);
        (AppSettings.Load() with { Theme = AppTheme.FollowWindows }).Save();
        Assert.Equal(AppTheme.FollowWindows, AppSettings.Load().Theme);
    }

    [Fact]
    public void A_new_settings_file_follows_Windows() => Assert.Equal(AppTheme.FollowWindows, new AppSettings().Theme);

    [Fact]
    public void Each_choice_maps_to_WPFs_theme_and_to_the_dark_frame()
    {
        Assert.Equal(ThemeMode.System, AppTheme.ToThemeMode(""));
        Assert.Equal(ThemeMode.System, AppTheme.ToThemeMode("System"));
        Assert.Equal(ThemeMode.System, AppTheme.ToThemeMode(null));
        Assert.Equal(ThemeMode.Light, AppTheme.ToThemeMode("Light"));
        Assert.Equal(ThemeMode.Dark, AppTheme.ToThemeMode("Dark"));
        Assert.True(ModernChrome.IsDark("Dark"));
        Assert.False(ModernChrome.IsDark("Light"));
        // Following Windows: as Windows' own setting for apps says.
        Assert.Equal(ModernChrome.WindowsIsDark(), ModernChrome.IsDark(""));
        Assert.Equal(ModernChrome.WindowsIsDark(), ModernChrome.IsDark("System"));
        // The look in use is the one IsDark() answers for.
        Assert.Equal(ThemeMode.Dark, AppTheme.Start("Dark"));
        Assert.True(ModernChrome.IsDark());
        Assert.Equal(ThemeMode.Light, AppTheme.Start("Light"));
        Assert.False(ModernChrome.IsDark());
        Assert.Equal(ThemeMode.System, AppTheme.Start(""));
        Assert.Equal(ModernChrome.WindowsIsDark(), ModernChrome.IsDark());
    }

    [Fact]
    public void Choosing_a_look_on_General_saves_it_and_uses_it_at_once()
    {
        var changes = 0;
        void Count() => changes++;
        AppTheme.Changed += Count;
        try
        {
            new AppSettings().Save();
            WindowPagesTests.OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
                Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    // Not a list of words: a bar of three icons, as websites switch their look (☀, ☾, the PC's screen).
                    Assert.DoesNotContain(All<ComboBox>(page), box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "ThemePicker");
                    var picker = ThemeButtons(page);
                    Assert.Equal(["ライト", "ダーク", "自動（Windows の設定）"], picker.Select(button => System.Windows.Automation.AutomationProperties.GetName(button)));
                    Assert.Equal(["ライト", "ダーク", "自動（Windows の設定）"], picker.Select(button => (string)button.ToolTip));
                    Assert.Equal(["\uE706", "\uE708", "\uE7F4"], picker.Select(button => ((TextBlock)button.Content).Text));
                    Assert.Equal(["ThemeLight", "ThemeDark", "ThemeAuto"], picker.Select(System.Windows.Automation.AutomationProperties.GetAutomationId));
                    Assert.All(picker, button => Assert.Equal(CryptDriveWindow.IconFont, ((TextBlock)button.Content).FontFamily));
                    // (Windows' look is the one in use: only its icon is chosen)
                    Assert.Equal([false, false, true], picker.Select(button => button.IsChecked == true));
                    // A small bar of its own width (not stretched to the list of languages under it), at the right of its
                    // row as the list is: three 34 × 24 segments that fill it top to bottom, 114 wide in all.
                    var bar = All<Border>(page).Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "ThemePicker");
                    Assert.Equal(32, bar.Height);
                    var languages = All<ComboBox>(page).Single(box => box.Items.Cast<ComboBoxItem>().Any(item => (string)item.Content == "自動（Windows の設定）"));
                    // (the list of languages as wide as its own choices: FittedComboBox; the bar its own 114 DIP)
                    Assert.IsType<FittedComboBox>(languages);
                    Assert.Equal(HorizontalAlignment.Right, bar.HorizontalAlignment);
                    bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    var barWidth = bar.DesiredSize.Width - bar.Margin.Left - bar.Margin.Right;
                    Assert.Equal(114, barWidth, 0.5);
                    Assert.Equal(1, Grid.GetColumn(bar));
                    Assert.Equal(1, Grid.GetColumn(languages));
                    Assert.All(picker, button =>
                    {
                        Assert.Null(button.Style);
                        Assert.Equal((CryptDriveWindow.ThemeSegmentWidth, CryptDriveWindow.ThemeSegmentHeight), (button.Width, button.Height));
                        Assert.Equal(VerticalAlignment.Stretch, button.VerticalAlignment);
                    });
                    Assert.Equal([0.0, 2.0, 2.0], picker.Select(button => button.Margin.Left));
                    // (32 high: the 1 px outline and 3 px of room around the 24 px segments, top and bottom)
                    Assert.Equal(32, bar.BorderThickness.Top + bar.Padding.Top + CryptDriveWindow.ThemeSegmentHeight + bar.Padding.Bottom + bar.BorderThickness.Bottom);
                    // The chosen one is a raised pill (white with a faint outline when light), not a flat accent fill;
                    // the others are clear.
                    var (lightPill, lightEdge) = CryptDriveWindow.ThemePill(dark: false);
                    Assert.Equal(Colors.White, lightPill.Color);
                    Assert.Equal(Color.FromArgb(0x1F, 0, 0, 0), lightEdge.Color);
                    var (darkPill, darkEdge) = CryptDriveWindow.ThemePill(dark: true);
                    Assert.Equal(Color.FromRgb(0x3B, 0x3B, 0x3B), darkPill.Color);
                    Assert.Equal(Color.FromArgb(0x29, 0xFF, 0xFF, 0xFF), darkEdge.Color);
                    // (the app's look decides: Windows' here) One pill behind the icons, under the chosen one (no face of
                    // its own on the buttons, so no square ever covers it).
                    var chosen = picker[2];
                    var (pill, edge) = ModernChrome.IsDark() ? (darkPill, darkEdge) : (lightPill, lightEdge);
                    var selection = Pill(page);
                    Assert.Equal(pill.Color, ((SolidColorBrush)selection.Background).Color);
                    Assert.Equal(edge.Color, ((SolidColorBrush)selection.BorderBrush).Color);
                    Assert.Equal((CryptDriveWindow.ThemeSegmentWidth, CryptDriveWindow.ThemeSegmentHeight, new Thickness(1), false), (selection.Width, selection.Height, selection.BorderThickness, selection.IsHitTestVisible));
                    Assert.Equal(72, ((TranslateTransform)selection.RenderTransform).X);
                    Assert.Equal(((SolidColorBrush)chosen.FindResource("AccentTextFillColorPrimaryBrush")).Color, ((SolidColorBrush)chosen.Foreground).Color);
                    Assert.All(picker, button => Assert.Equal(Colors.Transparent, ((SolidColorBrush)button.Background).Color));
                    Assert.Equal([0.0, 36.0, 72.0], CryptDriveWindow.ThemeOrder.Select(CryptDriveWindow.ThemeSegmentX));
                    // "表示と言語" holds the look and the language, in one card.
                    Assert.Contains(All<TextBlock>(page), block => block.Text == "表示と言語");
                    Assert.DoesNotContain(All<TextBlock>(page), block => block.Text == "言語");
                    var size = Measured(page);
                    var from = 72.0;
                    foreach (var (index, theme, dark) in new[] { (1, AppTheme.Dark, (bool?)true), (0, AppTheme.Light, false), (2, AppTheme.FollowWindows, null) })
                    {
                        // One click on its icon: chosen, saved and used at once; the others are not chosen. The pill slides
                        // at once from where it was to the icon chosen (the page may stay: the look need not change).
                        picker[index].IsChecked = true;
                        Assert.Equal(Enumerable.Range(0, 3).Select(other => other == index), picker.Select(button => button.IsChecked == true));
                        Assert.Equal(theme, AppSettings.Load().Theme);
                        Assert.Equal(theme, AppTheme.Current);
                        Assert.Equal(dark ?? ModernChrome.WindowsIsDark(), ModernChrome.IsDark());
                        Assert.Equal((from, index * 36.0), window.LastThemeSlideForTesting);
                        Assert.Equal(index * 36.0, (double)((TranslateTransform)selection.RenderTransform).GetAnimationBaseValue(TranslateTransform.XProperty));
                        // (the switch keeps its size: only the pill moves)
                        Assert.Equal(size, Measured(page));
                        // Built again in the new look just after the click: the new switch's pill slides from the look before.
                        var rebuilt = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                        Assert.Equal((from, index * 36.0), window.LastThemeSlideForTesting);
                        Assert.Equal(index * 36.0, (double)((TranslateTransform)Pill(rebuilt).RenderTransform).GetAnimationBaseValue(TranslateTransform.XProperty));
                        Assert.Equal(size, Measured(rebuilt));
                        from = index * 36.0;
                    }
                    // A page built later (not just after a click) places the pill at once, without a slide.
                    var slides = window.LastThemeSlideForTesting;
                    window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    Assert.Equal(slides, window.LastThemeSlideForTesting);
                    // Built again, the page shows the saved look.
                    (AppSettings.Load() with { Theme = AppTheme.Dark }).Save();
                    var again = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    Assert.Equal([false, true, false], ThemeButtons(again).Select(button => button.IsChecked == true));
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                    Google.GoogleAccount.SignedInForTesting.Value = null;
                }
            });
            // Auto → dark → light → auto: the look changes twice (once of auto → dark and light → auto is the look
            // Windows has already); a choice that looks the same leaves the pages as they are.
            Assert.Equal(2, changes);
        }
        finally { AppTheme.Changed -= Count; }
    }

    /// <summary>The pill under the chosen icon of "外観（テーマ）".</summary>
    private static Border Pill(DependencyObject page) =>
        All<Border>(All<Border>(page).Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "ThemePicker"))
            .Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "ThemeSelectionPill");

    /// <summary>The switch's size as laid out.</summary>
    private static Size Measured(DependencyObject page)
    {
        var bar = All<Border>(page).Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "ThemePicker");
        bar.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return bar.DesiredSize;
    }

    /// <summary>The three icons of "外観（テーマ）" on a page, in their order.</summary>
    private static List<RadioButton> ThemeButtons(DependencyObject page) =>
        All<RadioButton>(All<Border>(page).Single(border => System.Windows.Automation.AutomationProperties.GetAutomationId(border) == "ThemePicker")).ToList();

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }
}
}

// ============================================================================
// Consolidated from: TrayClickTests.cs (11 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// The notification-area icon's clicks (<see cref="TrayClickGate"/>): a left click acts at once when the double-click
/// does nothing; with a double-click action, a double-click never shows the single click's action, and a single click
/// acts only once Windows' double-click time is over.
/// </summary>
public sealed class TrayClickTests
{
    private static TrayClickGate Gate(TrayClickAction left, TrayClickAction right, TrayClickAction @double) =>
        new(() => new TrayClickSettings(left, right, @double));

    [Fact]
    public void A_new_installation_opens_the_progress_on_a_click_and_the_explorer_on_a_double_click()
    {
        Assert.Equal(new TrayClickSettings(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Explorer), TrayClickSettings.From(new AppSettings()));
        Assert.Equal(TrayClickSettings.Default, TrayClickSettings.From(new AppSettings()));
    }

    [Fact]
    public void Unknown_or_unsuitable_values_fall_back_to_the_defaults()
    {
        var read = TrayClickSettings.From(new AppSettings { TrayLeftClick = "Menu", TrayRightClick = "explorer", TrayDoubleClick = "nonsense" });
        Assert.Equal(TrayClickSettings.Default, read);
        var chosen = TrayClickSettings.From(new AppSettings { TrayLeftClick = "Flyout", TrayRightClick = "Menu", TrayDoubleClick = "Settings" });
        Assert.Equal(new TrayClickSettings(TrayClickAction.Flyout, TrayClickAction.Menu, TrayClickAction.Settings), chosen);
    }

    [Fact]
    public void Without_a_double_click_action_a_left_click_acts_at_once()
    {
        var gate = Gate(TrayClickAction.Explorer, TrayClickAction.Flyout, TrayClickAction.None);
        var click = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Explorer, click.Run);
        Assert.False(click.StartWait);
        Assert.False(gate.Waiting);
        // The second click of a quick double-click does nothing (it does not undo the first).
        Assert.Equal(TrayClickAction.None, gate.LeftDoubleClick(flyoutOpen: false).Run);
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void With_a_double_click_action_the_first_click_waits_and_a_double_click_shows_nothing_else()
    {
        var gate = Gate(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Explorer);
        var first = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.None, first.Run);
        Assert.True(first.StartWait);
        Assert.True(gate.Waiting);

        var second = gate.LeftDoubleClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Explorer, second.Run);
        Assert.True(second.StopWait);
        Assert.False(gate.Waiting);
        // The wait was stopped: even if its tick came late, the single click's flyout never shows.
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void With_a_double_click_action_a_single_click_acts_once_the_wait_is_over()
    {
        var gate = Gate(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Settings);
        Assert.True(gate.LeftClick(flyoutOpen: false).StartWait);
        var over = gate.WaitOver();
        Assert.Equal(TrayClickAction.Flyout, over.Run);
        Assert.True(over.StopWait);
        Assert.False(gate.Waiting);
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void A_click_on_the_open_flyout_closes_it_at_once()
    {
        var gate = Gate(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Explorer);
        var left = gate.LeftClick(flyoutOpen: true);
        Assert.True(left.CloseFlyout);
        Assert.Equal(TrayClickAction.None, left.Run);
        Assert.False(left.StartWait);
        var right = gate.RightClick(flyoutOpen: true);
        Assert.True(right.CloseFlyout);
        Assert.Equal(TrayClickAction.None, right.Run);
    }

    [Fact]
    public void A_right_click_acts_at_once_and_drops_a_waiting_left_click()
    {
        var gate = Gate(TrayClickAction.Flyout, TrayClickAction.Menu, TrayClickAction.Explorer);
        Assert.True(gate.LeftClick(flyoutOpen: false).StartWait);
        var right = gate.RightClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Menu, right.Run);
        Assert.True(right.StopWait);
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void A_changed_setting_applies_to_the_next_click()
    {
        var settings = new TrayClickSettings(TrayClickAction.Explorer, TrayClickAction.Flyout, TrayClickAction.None);
        var gate = new TrayClickGate(() => settings);
        Assert.Equal(TrayClickAction.Explorer, gate.LeftClick(false).Run);
        settings = settings with { Left = TrayClickAction.Settings, Double = TrayClickAction.Explorer };
        Assert.True(gate.LeftClick(false).StartWait);
        Assert.Equal(TrayClickAction.Settings, gate.WaitOver().Run);
    }

    [Fact]
    public void Two_left_clicks_within_double_click_wait_run_the_double_click_action_only()
    {
        var now = 1000L;
        var gate = new TrayClickGate(() => new TrayClickSettings(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Explorer), () => now, () => 500);
        var first = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.None, first.Run);
        Assert.True(first.StartWait);
        Assert.True(gate.Waiting);

        now += 120;
        var second = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Explorer, second.Run);
        Assert.True(second.StopWait);
        Assert.False(second.StartWait);
        Assert.False(gate.Waiting);
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void Trailing_left_click_right_after_double_click_is_ignored()
    {
        var now = 2000L;
        var gate = new TrayClickGate(() => new TrayClickSettings(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Explorer), () => now, () => 500);
        Assert.True(gate.LeftClick(flyoutOpen: false).StartWait);

        now += 100;
        var dbl = gate.LeftDoubleClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Explorer, dbl.Run);
        Assert.True(dbl.StopWait);
        Assert.False(gate.Waiting);

        now += 20;
        var trailing = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickDecision.Nothing, trailing);
        Assert.False(gate.Waiting);
        Assert.Equal(TrayClickDecision.Nothing, gate.WaitOver());
    }

    [Fact]
    public void Duplicate_double_click_after_two_left_clicks_runs_once_and_recovers_after_window()
    {
        var now = 3000L;
        var gate = new TrayClickGate(() => new TrayClickSettings(TrayClickAction.Flyout, TrayClickAction.Flyout, TrayClickAction.Settings), () => now, () => 500);
        Assert.True(gate.LeftClick(flyoutOpen: false).StartWait);

        now += 100;
        var second = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.Settings, second.Run);
        Assert.True(second.StopWait);

        now += 10;
        var duplicate = gate.LeftDoubleClick(flyoutOpen: false);
        Assert.Equal(TrayClickDecision.Nothing, duplicate);
        Assert.False(gate.Waiting);

        // Once the double-click window passes, a normal single click waits and runs Left as usual.
        now += 600;
        var nextSingle = gate.LeftClick(flyoutOpen: false);
        Assert.Equal(TrayClickAction.None, nextSingle.Run);
        Assert.True(nextSingle.StartWait);
        Assert.True(gate.Waiting);
        Assert.Equal(TrayClickAction.Flyout, gate.WaitOver().Run);
    }
}
}

// ============================================================================
// Consolidated from: UiInteractionTests.cs (20 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Localization;
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// The window's controls as a user drives them, on a WPF (STA) thread of their own: the password box with its eye
/// button, the on/off switch that waits for its change to be saved, the drop-down list that the mouse wheel does not
/// switch, and the progress ring. Nothing is shown on screen and no setting is read or written.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class UiInteractionTests
{
    /// <summary>Runs <paramref name="test"/> on a new STA thread (WPF's controls need one), rethrowing what it threw.</summary>
    private static void OnSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA test did not finish");
        failure?.Throw();
    }

    private static PasswordBox HiddenBox(SecretBox box) => box.Children.OfType<PasswordBox>().Single();
    private static TextBox ShownBox(SecretBox box) => box.Children.OfType<TextBox>().Single();
    private static Button Eye(SecretBox box) => box.Children.OfType<Button>().Single();
    private static void Click(ButtonBase button) => typeof(ButtonBase).GetMethod("OnClick", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(button, null);

    // ---------------------------------------------------------------- the password box

    [Fact]
    public void ThePasswordTypedHiddenIsShownExactlyByTheEyeAndHiddenAgain()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            var changes = 0;
            box.PasswordChanged += () => changes++;
            HiddenBox(box).Password = "pa ss 日本語!";
            Assert.Equal("pa ss 日本語!", box.Password);
            Assert.False(box.IsRevealed);
            Assert.Equal(1, changes);

            // The eye: the same text in plain sight, and the hidden box emptied (never kept in both).
            Click(Eye(box));
            Assert.True(box.IsRevealed);
            Assert.Equal(Visibility.Visible, ShownBox(box).Visibility);
            // (hidden, not taken away: the input keeps its height)
            Assert.Equal(Visibility.Hidden, HiddenBox(box).Visibility);
            Assert.Equal("pa ss 日本語!", ShownBox(box).Text);
            Assert.Equal("", HiddenBox(box).Password);
            // Moving between the boxes is not a change.
            Assert.Equal(1, changes);

            // Typed while shown: the password follows, and says so (the hint under it follows the same event).
            ShownBox(box).Text = "longer password";
            Assert.Equal("longer password", box.Password);
            Assert.Equal(2, changes);

            // Hidden again: in the password box only.
            Click(Eye(box));
            Assert.False(box.IsRevealed);
            Assert.Equal("longer password", HiddenBox(box).Password);
            Assert.Equal("", ShownBox(box).Text);
            Assert.Equal("longer password", box.Password);
            Assert.Equal(2, changes);
        });
    }

    [Fact]
    public void ClearingThePasswordEmptiesBothBoxes()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            var changes = 0;
            box.PasswordChanged += () => changes++;
            box.Password = "secret";
            box.Reveal(true);
            Assert.Equal("secret", ShownBox(box).Text);
            box.Clear();
            Assert.Equal("", box.Password);
            Assert.Equal("", ShownBox(box).Text);
            Assert.Equal("", HiddenBox(box).Password);
            Assert.Equal(2, changes);
            // Shown or hidden, nothing comes back.
            box.Reveal(false);
            Assert.Equal("", box.Password);
        });
    }

    [Fact]
    public void TheEyeSitsInsideTheBoxAtItsRightEnd()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            // One cell: the eye over the input, at its right end, the text kept clear of it by the input's padding.
            Assert.Empty(box.ColumnDefinitions);
            var eye = Eye(box);
            Assert.Equal(HorizontalAlignment.Right, eye.HorizontalAlignment);
            Assert.Equal(VerticalAlignment.Center, eye.VerticalAlignment);
            Assert.True(eye.Width + eye.Margin.Right <= SecretBox.InputPadding.Right);
            Assert.Equal(SecretBox.InputPadding, HiddenBox(box).Padding);
            Assert.Equal(SecretBox.InputPadding, ShownBox(box).Padding);
            box.Measure(new Size(300, 100));
            box.Arrange(new Rect(0, 0, 300, 40));
            Assert.Equal(300, HiddenBox(box).ActualWidth);
        });
    }

    [Fact]
    public void ThePasswordSetWhileShownGoesToTheShownBox()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            box.Reveal(true);
            box.Password = "abc";
            Assert.Equal("abc", ShownBox(box).Text);
            Assert.Equal("", HiddenBox(box).Password);
        });
    }

    // ---------------------------------------------------------------- the on/off switch

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheSwitchDoesNotTurnOverBeforeItsChangeIsSaved(bool on)
    {
        OnSta(() =>
        {
            var asked = new List<bool>();
            var toggle = CryptDriveWindow.ToggleSwitch(on, asked.Add);
            Assert.Equal(on, toggle.IsChecked);
            // A click (the mouse, or Space): the change asked for is the other state, but the switch still shows the
            // state in effect (the page is built again with the new one once it is saved).
            Click(toggle);
            Assert.Equal(new[] { !on }, asked);
            Assert.Equal(on, toggle.IsChecked);
            Click(toggle);
            Assert.Equal(new[] { !on, !on }, asked);
            Assert.Equal(on, toggle.IsChecked);
        });
    }

    // ---------------------------------------------------------------- the drop-down list

    private static bool Wheel(UIElement target, int delta)
    {
        var preview = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent };
        target.RaiseEvent(preview);
        if (preview.Handled) return true;
        var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.MouseWheelEvent };
        target.RaiseEvent(wheel);
        return wheel.Handled;
    }

    private static ComboBox Languages()
    {
        var box = new ComboBox();
        foreach (var name in new[] { "自動", "日本語", "English", "Deutsch", "한국어" }) box.Items.Add(new ComboBoxItem { Content = name });
        box.SelectedIndex = 1;
        return box;
    }

    [Fact]
    public void TheWheelOverAClosedListDoesNotChangeWhatIsChosen()
    {
        OnSta(() =>
        {
            var box = CryptDriveWindow.GuardDropDown(Languages());
            var changed = 0;
            box.SelectionChanged += (_, _) => changed++;
            box.Focus();
            for (var turn = 0; turn < 3; turn++)
            {
                Assert.True(Wheel(box, -120));
                Assert.True(Wheel(box, 120));
            }
            Assert.Equal(1, box.SelectedIndex);
            Assert.Equal(0, changed);
        });
    }

    [Fact]
    public void AClosedListIsNotTakenForAnOpenOne()
    {
        OnSta(() =>
        {
            var box = CryptDriveWindow.GuardDropDown(Languages());
            var item = (ComboBoxItem)box.Items[2];
            Assert.Equal(360, box.MaxDropDownHeight);
            // Neither the box nor what is in it says a list is open (so the page scrolls as usual).
            Assert.Null(CryptDriveWindow.OpenDropDown(box));
            Assert.Null(CryptDriveWindow.OpenDropDown(item));
            Assert.Null(CryptDriveWindow.OpenDropDown(null));
        });
    }

    [Fact]
    public void GuardDropDownAlignsSelectedItemCenterOverComboBoxCenter()
    {
        OnSta(() =>
        {
            var box = CryptDriveWindow.GuardDropDown(Languages());
            var window = new Window
            {
                Width = 420,
                Height = 300,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = new StackPanel
                {
                    Margin = new Thickness(40, 80, 40, 40),
                    Children = { box }
                }
            };
            window.Show();
            try
            {
                window.UpdateLayout();
                foreach (var index in new[] { 0, 2, 4 })
                {
                    box.SelectedIndex = index;
                    box.IsDropDownOpen = true;
                    window.UpdateLayout();
                    // Pump DispatcherPriority.Loaded so DropDownOpened reposition completes.
                    var frame = new System.Windows.Threading.DispatcherFrame();
                    box.Dispatcher.BeginInvoke(() => frame.Continue = false, System.Windows.Threading.DispatcherPriority.Background);
                    System.Windows.Threading.Dispatcher.PushFrame(frame);

                    var popup = Assert.IsType<System.Windows.Controls.Primitives.Popup>(box.Template.FindName("PART_Popup", box));
                    Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Custom, popup.Placement);
                    Assert.NotNull(popup.CustomPopupPlacementCallback);

                    var popupRoot = Assert.IsAssignableFrom<FrameworkElement>(popup.Child);
                    popupRoot.UpdateLayout();
                    var item = Assert.IsType<ComboBoxItem>(box.ItemContainerGenerator.ContainerFromIndex(index));
                    Assert.True(item.ActualHeight > 0, $"Expected ComboBoxItem {index} to have positive height.");

                    var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(box);
                    var targetSize = new Size(box.ActualWidth * dpi.DpiScaleX, box.ActualHeight * dpi.DpiScaleY);
                    var popupSize = new Size(popupRoot.ActualWidth * dpi.DpiScaleX, popupRoot.ActualHeight * dpi.DpiScaleY);
                    var placements = CryptDriveWindow.ComputeComboBoxPlacements(box, popup, popupSize, targetSize);

                    var itemCenterInPopupDip = item.TranslatePoint(new Point(0, item.ActualHeight / 2.0), popupRoot);
                    var placedItemCenterYPx = placements[0].Point.Y + itemCenterInPopupDip.Y * dpi.DpiScaleY;
                    var targetCenterYPx = targetSize.Height / 2.0;
                    Assert.True(Math.Abs(placedItemCenterYPx - targetCenterYPx) <= 1.0,
                        $"Index {index}: expected placed item center {placedItemCenterYPx:F2}px to align with target center {targetCenterYPx:F2}px");

                    if ((box.Template.FindName("DropDownBorder", box) ?? box.Template.FindName("dropDownBorder", box)) is FrameworkElement dropBorder)
                    {
                        if (SystemParameters.ClientAreaAnimation)
                            Assert.IsType<System.Windows.Media.ScaleTransform>(dropBorder.RenderTransform);
                        else
                            Assert.Same(System.Windows.Media.Transform.Identity, dropBorder.RenderTransform);
                    }

                    box.IsDropDownOpen = false;
                    var closeFrame = new System.Windows.Threading.DispatcherFrame();
                    box.Dispatcher.BeginInvoke(() => closeFrame.Continue = false, System.Windows.Threading.DispatcherPriority.Background);
                    System.Windows.Threading.Dispatcher.PushFrame(closeFrame);
                    if ((box.Template.FindName("DropDownBorder", box) ?? box.Template.FindName("dropDownBorder", box)) is FrameworkElement closedBorder)
                    {
                        Assert.Same(System.Windows.Media.Transform.Identity, closedBorder.RenderTransform);
                        Assert.Equal(1.0, closedBorder.Opacity);
                    }
                }
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void DialogsCreateRecentersOnHeightChangeUnlessMovedByUser()
    {
        OnSta(() =>
        {
            static void Pump()
            {
                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.Background);
                Dispatcher.PushFrame(frame);
            }
            var area = SystemParameters.WorkArea;
            var owner = new Window
            {
                Width = 520,
                Height = 420,
                Left = area.Left + 80,
                Top = area.Top + 60,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = new Grid()
            };
            Window? dialog = null;
            owner.Show();
            try
            {
                dialog = Dialogs.Create(owner, "テスト", 360);
                dialog.ShowActivated = false;
                var spacer = new Border { Height = 120 };
                var body = Dialogs.Content(dialog, Dialogs.Footer(Dialogs.Action("閉じる", resourceHost: dialog)));
                body.Children.Add(spacer);
                dialog.Show();
                Pump();

                var initialTop = dialog.Top;
                var initialHeight = dialog.ActualHeight;
                var ownerCenterY = owner.Top + owner.ActualHeight / 2.0;
                Assert.True(Math.Abs((initialTop + initialHeight / 2.0) - ownerCenterY) <= 2.0);

                // Growing dialog height re-centers vertically on owner automatically.
                spacer.Height = 240;
                Pump();
                Assert.True(dialog.ActualHeight > initialHeight + 80);
                Assert.True(Math.Abs((dialog.Top + dialog.ActualHeight / 2.0) - ownerCenterY) <= 2.0,
                    $"Expected dialog center {dialog.Top + dialog.ActualHeight / 2.0:F1} to stay aligned with owner center {ownerCenterY:F1}");

                // Once moved by the user, subsequent height changes preserve the user's Top position.
                var manualTop = area.Top + 20;
                dialog.Top = manualTop;
                Pump();
                spacer.Height = 140;
                Pump();
                Assert.True(Math.Abs(dialog.Top - manualTop) <= 2.0,
                    $"Expected user-moved dialog to stay at Top={manualTop:F1}, got {dialog.Top:F1}");
            }
            finally
            {
                dialog?.Close();
                owner.Close();
            }
        });
    }

    [Fact]
    public void VaultUnlockDialogsDefaultAutoUnlockToChecked()
    {
        var prevLicensed = CryptDrive.Windows.StoreLicense.LicensedForTesting.Value;
        CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = true;
        try
        {
            OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                Loc.SetForTesting(Loc.Source);
                var prevShow = Dialogs.ShowForTesting;
                var checkedStates = new List<bool?>();
                try
                {
                    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
                    {
                        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                        {
                            yield return child;
                            foreach (var nested in Descendants(child)) yield return nested;
                        }
                    }
                    Dialogs.ShowForTesting = dlg =>
                    {
                        var check = Descendants(dlg).OfType<CheckBox>().Single();
                        checkedStates.Add(check.IsChecked);
                        // On the first dialog (password), click "回復キーを使う" to also inspect the recovery-key dialog.
                        if (checkedStates.Count == 1)
                        {
                            var recoveryLink = Descendants(dlg).OfType<Button>()
                                .First(b => b.Content is TextBlock tb && tb.Text == VaultUnlocking.ForgotPassword);
                            recoveryLink.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        }
                        else
                        {
                            dlg.Close();
                        }
                    };
                    var vault = new VaultProfile { Id = "test-auto-unlock-default", Name = "DefaultCheck", EncryptedFolder = "gdrive:v1" };
                    var dispatcher = Dispatcher.CurrentDispatcher;
                    var frame = new DispatcherFrame();
                    var task = VaultUnlocking.UnlockAsync(vault, null, allowRecoveryKey: true);
                    task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                    if (!task.IsCompleted) Dispatcher.PushFrame(frame);
                    Assert.False(task.GetAwaiter().GetResult());
                    Assert.Equal([true, true], checkedStates);
                }
                finally
                {
                    Dialogs.ShowForTesting = prevShow;
                }
            });
        }
        finally
        {
            CryptDrive.Windows.StoreLicense.LicensedForTesting.Value = prevLicensed;
        }
    }

    // ---------------------------------------------------------------- the progress ring

    [Fact]
    public void TheProgressRingTurnsFromTheStartAndStopsWhenItLeavesTheWindow()
    {
        OnSta(() =>
        {
            foreach (var size in new[] { 10.0, 12, 14, 24 })
            {
                var ring = CryptDriveWindow.Spinner(size);
                Assert.Equal(size, ring.Width);
                Assert.Equal(size, ring.Height);
                Assert.False(ring.IsHitTestVisible);
                var rotation = Assert.IsType<RotateTransform>(ring.RenderTransform);
                Assert.Equal(new Point(0.5, 0.5), ring.RenderTransformOrigin);
                // Turning from the moment it is made (put in a button, a dialog, anywhere), with Windows' animations off
                // too: it never looks stuck.
                Assert.True(rotation.HasAnimatedProperties);
                ring.Measure(new Size(100, 100));
                ring.Arrange(new Rect(0, 0, size, size));
                // Gone from the page (built again): the turning stops, so no clock is left running behind it.
                ring.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                Assert.False(rotation.HasAnimatedProperties);
                // Back in a window: it turns again.
                ring.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                Assert.True(rotation.HasAnimatedProperties);
                ring.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            }
        });
    }

    [Fact]
    public void ABusyAccentButtonShowsTheRingInItsTextColourAndAShortWord()
    {
        OnSta(() =>
        {
            var busy = Dialogs.BusyContent("解錠中…");
            var ring = Assert.IsAssignableFrom<FrameworkElement>(busy.Children[0]);
            Assert.True(((RotateTransform)ring.RenderTransform).HasAnimatedProperties);
            Assert.Equal("解錠中…", Assert.IsType<TextBlock>(busy.Children[1]).Text);
            ring.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        });
    }

    // ---------------------------------------------------------------- standard ToolTipService placement

    [Fact]
    public void DisabledControlsUseStandardToolTipPlacementAbove()
    {
        OnSta(() =>
        {
            var greyed = CryptDriveWindow.ConfigureEnabled(new Button { Content = "解錠する" }, false, "先にログインしてください");
            Assert.Equal(PlacementMode.Top, ToolTipService.GetPlacement(greyed));
            Assert.True(ToolTipService.GetShowOnDisabled(greyed));
            Assert.Equal("先にログインしてください", greyed.ToolTip);

            var menuItem = CryptDriveWindow.ConfigureEnabled(new MenuItem(), false, "理由");
            Assert.NotEqual(PlacementMode.Top, ToolTipService.GetPlacement(menuItem));
        });
    }

    [Fact]
    public void TheSettingsAndTheExplorerHaveTaskbarButtonsOfTheirOwn()
    {
        Assert.NotEqual(WindowIdentity.Settings, WindowIdentity.Explorer);
        Assert.StartsWith("hinatamaxxx.CryptDrive.", WindowIdentity.Settings);
        Assert.StartsWith("hinatamaxxx.CryptDrive.", WindowIdentity.Explorer);
        // (no window yet: nothing is set, and nothing fails)
        Assert.False(WindowIdentity.Set(IntPtr.Zero, WindowIdentity.Explorer));
        // The explorer's own icon (a folder with CryptDrive's badge) is in the app, every size up to 256.
        Assert.NotNull(CryptDriveWindow.ExplorerIconImage);
        Assert.Equal(256, ((System.Windows.Media.Imaging.BitmapSource)CryptDriveWindow.ExplorerIconImage!).PixelWidth);
        using var stream = typeof(CryptDriveWindow).Assembly.GetManifestResourceStream("CryptDrive.Assets.CryptDrive-explorer.ico");
        Assert.NotNull(stream);
        var sizes = new System.Windows.Media.Imaging.IconBitmapDecoder(stream!, System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad).Frames.Select(frame => frame.PixelWidth).ToHashSet();
        Assert.Superset(new HashSet<int> { 16, 24, 32, 48, 64, 128, 256 }, sizes);
    }

    [Fact]
    public void AWorkingLineHasTheRingAndTheWords()
    {
        OnSta(() =>
        {
            var line = CryptDriveWindow.Working("確認しています…", 12);
            Assert.Equal(2, line.Children.Count);
            Assert.IsType<Grid>(line.Children[0]);
            var words = Assert.IsType<TextBlock>(line.Children[1]);
            Assert.Equal("確認しています…", words.Text);
            Assert.Equal(TextWrapping.Wrap, words.TextWrapping);
            line.Measure(new Size(300, 200));
            Assert.True(line.DesiredSize.Height > 0);
        });
    }

    // ---------------------------------------------------------------- the password hint

    [Fact]
    public void AShortPasswordGetsAHintThatDoesNotStopIt()
    {
        Assert.Null(CryptDriveWindow.PasswordAdvice(""));
        Assert.NotNull(CryptDriveWindow.PasswordAdvice("a"));
        Assert.NotNull(CryptDriveWindow.PasswordAdvice(new string('x', Crypto.VaultKeys.RecommendedPasswordLength - 1)));
        Assert.Null(CryptDriveWindow.PasswordAdvice(new string('x', Crypto.VaultKeys.RecommendedPasswordLength)));
    }

    // ---------------------------------------------------------------- the dialogs that wait for typing

    /// <summary>
    /// A dialog's main button ("表示する", "解錠する", "次へ") is not there until something is typed: a blue button that
    /// cannot be pressed reads as one to press. It comes, able to take Enter, with the first character (asked twice:
    /// once both inputs have one), and goes again when the input is emptied.
    /// </summary>
    [Fact]
    public void TheMainButtonShowsOnlyOnceSomethingIsTyped()
    {
        Assert.False(Dialogs.SecretTyped("", null, trim: false));
        Assert.True(Dialogs.SecretTyped("a", null, trim: false));
        // (a password is taken as typed, spaces too; a recovery key without the spaces around it)
        Assert.True(Dialogs.SecretTyped(" ", null, trim: false));
        Assert.False(Dialogs.SecretTyped("   ", null, trim: true));
        Assert.False(Dialogs.SecretTyped("a", "", trim: false));
        Assert.True(Dialogs.SecretTyped("a", "b", trim: false));
        OnSta(() =>
        {
            var button = new Button { IsDefault = true };
            Dialogs.ShowWhenReady(button, false);
            Assert.Equal(Visibility.Collapsed, button.Visibility);
            Assert.False(button.IsEnabled);
            Dialogs.ShowWhenReady(button, true);
            Assert.Equal(Visibility.Visible, button.Visibility);
            Assert.True(button.IsEnabled);
            Assert.True(button.IsDefault);
        });
    }

    /// <summary>
    /// The password box itself can be given the focus (by a window, by a password manager) and hands it on to its input at
    /// once; it is no stop of its own for Tab (auto-type presses Tab from input to input).
    /// </summary>
    [Fact]
    public void ThePasswordBoxHandsItsFocusToItsInput()
    {
        OnSta(() =>
        {
            var box = new SecretBox();
            var window = new Window { Content = box };
            Assert.True(box.Focusable);
            Assert.False(KeyboardNavigation.GetIsTabStop(box));
            box.RaiseEvent(new RoutedEventArgs(UIElement.GotFocusEvent, box));
            Assert.Same(HiddenBox(box), FocusManager.GetFocusedElement(window));
            // (the focus coming up from the input itself is not handed on again)
            HiddenBox(box).RaiseEvent(new RoutedEventArgs(UIElement.GotFocusEvent, HiddenBox(box)));
            Assert.Same(HiddenBox(box), FocusManager.GetFocusedElement(window));
            window.Close();
        });
    }

    /// <summary>
    /// Nothing of the app names a particular password manager or its shortcuts (1Password's Quick Access was taken out
    /// in 1.0, kept for a later update): not the password dialogs, not "新しい保管庫を作成", not the recovery key, in no
    /// language.
    /// </summary>
    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "DocsCodeTruthInvariantTests", reason: "Scans src/*.cs as raw text outside Z5 static suite")]
    public void NoPasswordManagerIsNamedAnywhereInTheApp()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        var source = Path.Combine(folder!.FullName, "src", "CryptDrive");
        var files = Directory.EnumerateFiles(source, "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(source, "Localization"), "*.json"))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"));
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.False(text.Contains("1Password", StringComparison.OrdinalIgnoreCase), $"{file} names 1Password");
            Assert.False(text.Contains("クイックアクセス", StringComparison.Ordinal), $"{file} names a password manager's Quick Access");
            Assert.False(text.Contains("Ctrl+Shift+Space", StringComparison.Ordinal), $"{file} names a password manager's keys");
        }
        Assert.Equal("パスワード管理アプリや紙に控え、他人に見られない場所に保管してください。",
            Loc.T("パスワード管理アプリや紙に控え、他人に見られない場所に保管してください。"));
    }

    /// <summary>
    /// A dialog opened from CryptDrive's explorer takes the explorer's icon (its window's and its strip's), as Windows'
    /// own dialogs take their program's; any other takes CryptDrive's. Only those two icons are ever shown.
    /// </summary>
    [Fact]
    public void ADialogOfTheExplorerHasTheExplorersIcon()
    {
        OnSta(() =>
        {
            Assert.False(Dialogs.IsExplorerWindow(null));
            var settings = new Window { Icon = CryptDriveWindow.AppIconImage };
            Assert.False(Dialogs.IsExplorerWindow(settings));
            Assert.Same(CryptDriveWindow.AppIconImage, Dialogs.StripIcon(settings));
            if (CryptDriveWindow.ExplorerIconImage is { } explorerIcon)
            {
                var explorer = new Window { Icon = explorerIcon };
                Assert.True(Dialogs.IsExplorerWindow(explorer));
                // (a dialog of the explorer's has its icon: its strip shows it too)
                Assert.Same(explorerIcon, Dialogs.StripIcon(explorer));
                explorer.Close();
            }
            settings.Close();
        });
    }
}
}

// ============================================================================
// Consolidated from: V1SlimmingAndFixesTests.cs (16 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

/// <summary>
/// Regression tests for the 2026-12-06 v1.0 slimming &amp; real-device bug-fix overhaul:
/// all Windows filesystems (exFAT/FAT32/ReFS/SMB/WSL/UDF), Explorer-identical automatic folder merge,
/// Explorer locked unlock hit-testing, command-bar dropdown placement, 1-step vault import,
/// SessionEnding deadlock removal, 3-valued SealedRecords, and backend fixes.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class V1SlimmingAndFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveV1Fixes", Guid.NewGuid().ToString("N"));

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        var ready = new TaskCompletionSource<Dispatcher>();
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            ready.SetResult(dispatcher);
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        var d = ready.Task.GetAwaiter().GetResult();
        return (d, () => { d.InvokeShutdown(); thread.Join(TimeSpan.FromSeconds(5)); });
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        await job.Finished.WaitAsync(TimeSpan.FromSeconds(30));
        return job;
    }

    private NativeVaultFileSystem OpenVault(string name = "vault", string password = "password")
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, name), password);
        var key = VaultKeys.UnlockWithPassword(created.Folder, password);
        return new NativeVaultFileSystem(name, "Vault", new NativeVault(created.Folder, key));
    }

    // ---------------------------------------------------------------- 1. All Windows Filesystems

    [Theory]
    [InlineData(1)]   // ERROR_INVALID_FUNCTION
    [InlineData(50)]  // ERROR_NOT_SUPPORTED (exFAT / SMB / WebDAV)
    [InlineData(87)]  // ERROR_INVALID_PARAMETER (FAT32 / UDF)
    [InlineData(120)] // ERROR_CALL_NOT_IMPLEMENTED
    [InlineData(124)] // ERROR_INVALID_LEVEL (WSL / redirectors)
    public void FileHandles_AttributeTag_falls_back_to_GetFileInformationByHandle_on_non_NTFS(int win32Error)
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, $"usb-{win32Error}.txt");
        File.WriteAllText(file, "from non-NTFS");
        FileHandles.AttributeTagExForTesting.Value = _ => (false, win32Error, 0, 0);
        try
        {
            using var handle = FileHandles.Open(file, FileHandles.GenericRead, FileShare.ReadWrite | FileShare.Delete);
            var (attributes, tag) = FileHandles.AttributeTag(handle);
            Assert.Equal(0u, tag);
            Assert.Equal(0u, attributes & FileHandles.AttributeDirectory);
        }
        finally { FileHandles.AttributeTagExForTesting.Value = null; }
    }

    [Fact]
    public async Task Normal_copy_LocalTransferSource_reads_via_FileStream_even_when_file_open_for_write_and_non_NTFS()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "shared-exfat.txt");
        File.WriteAllText(file, "hello exFAT");
        FileHandles.AttributeTagExForTesting.Value = _ => (false, 50, 0, 0);
        try
        {
            // Another program holds the file open for writing (sharing read/write/delete)
            using var writer = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            var source = new LocalTransferSource(file, requireReceipt: false);
            await using var stream = await source.OpenReadAsync(CancellationToken.None);
            using var reader = new StreamReader(stream);
            Assert.Equal("hello exFAT", await reader.ReadToEndAsync());
            Assert.Null(source.Opened);
        }
        finally { FileHandles.AttributeTagExForTesting.Value = null; }
    }

    [Fact]
    public void FreeLocalName_preserves_dots_in_folder_names()
    {
        Directory.CreateDirectory(Path.Combine(_root, "v1.0"));
        var nextDir = TransferQueue.FreeLocalName(_root, "v1.0", isDirectory: true);
        Assert.Equal("v1.0 (2)", Path.GetFileName(nextDir));

        File.WriteAllText(Path.Combine(_root, "report.v1.pdf"), "x");
        var nextFile = TransferQueue.FreeLocalName(_root, "report.v1.pdf", isDirectory: false);
        Assert.Equal("report.v1 (2).pdf", Path.GetFileName(nextFile));
    }

    // ---------------------------------------------------------------- 2. Explorer-Identical Automatic Folder Merge

    [Fact]
    public async Task Empty_or_disjoint_destination_folder_reports_zero_conflicts_and_auto_merges()
    {
        await using var fs = OpenVault("merge-auto");
        await fs.CreateFolderAsync("Docs");
        await fs.CreateFolderAsync("Docs/Sub");

        var src = Directory.CreateDirectory(Path.Combine(_root, "src-auto", "Docs")).FullName;
        Directory.CreateDirectory(Path.Combine(src, "Sub"));
        File.WriteAllText(Path.Combine(src, "a.txt"), "alpha");
        File.WriteAllText(Path.Combine(src, "Sub", "b.txt"), "beta");

        // Destination Docs is empty -> zero conflicts (no AskConflict prompt).
        var emptyConflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Empty(emptyConflicts);

        // Add disjoint file to vault Docs/old.txt -> still zero conflicts!
        var oldFile = Path.Combine(_root, "old.txt");
        File.WriteAllText(oldFile, "old");
        await fs.WriteAsync("Docs/old.txt", new LocalTransferSource(oldFile, requireReceipt: false), CancellationToken.None);
        var disjointConflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Empty(disjointConflicts);

        // Upload merges cleanly into existing Docs (no "Docs (2)").
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(src, requireReceipt: false)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["Docs"], (await fs.ListAsync("")).Select(i => i.Name));
            Assert.Equal(["Sub", "a.txt", "old.txt"], (await fs.ListAsync("Docs")).Select(i => i.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["b.txt"], (await fs.ListAsync("Docs/Sub")).Select(i => i.Name));
        }
        finally { stop(); }
    }

    [Fact]
    public async Task Folder_merge_with_leaf_collision_KeepBoth_suffixes_only_colliding_leaf_never_parent_folder()
    {
        await using var fs = OpenVault("merge-keepboth");
        await fs.CreateFolderAsync("Photos");
        var seed = Path.Combine(_root, "seed.txt");
        File.WriteAllText(seed, "v1");
        await fs.WriteAsync("Photos/same.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);
        await fs.WriteAsync("Photos/stay.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);

        var src = Directory.CreateDirectory(Path.Combine(_root, "src-kb", "Photos")).FullName;
        File.WriteAllText(Path.Combine(src, "same.txt"), "v2");
        File.WriteAllText(Path.Combine(src, "added.txt"), "new");

        // Conflict scan reports ONLY the colliding leaf path, not the folder itself.
        var conflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [src], "", []);
        Assert.Equal(["Photos/same.txt"], conflicts);

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(src, requireReceipt: false)], "", ExistingFilePolicy.KeepBoth,
                conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            // Parent folder is still just "Photos" (NO "Photos (2)"!).
            Assert.Equal(["Photos"], (await fs.ListAsync("")).Select(i => i.Name));
            var children = (await fs.ListAsync("Photos")).Select(i => i.Name).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(["added.txt", "same (2).txt", "same.txt", "stay.txt"], children);
        }
        finally { stop(); }
    }

    [Fact]
    public async Task File_folder_type_mismatch_is_detected_as_conflict_and_never_clobbers_existing_item()
    {
        await using var fs = OpenVault("merge-mismatch");
        var seed = Path.Combine(_root, "seed-m.txt");
        File.WriteAllText(seed, "existing file");
        await fs.WriteAsync("Item", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);
        await fs.CreateFolderAsync("Dir");

        var incomingDir = Directory.CreateDirectory(Path.Combine(_root, "src-m", "Item")).FullName;
        File.WriteAllText(Path.Combine(incomingDir, "inside.txt"), "x");
        var incomingFile = Path.Combine(_root, "src-m", "Dir");
        File.WriteAllText(incomingFile, "file vs folder");

        var conflicts = await VaultExplorerWindow.FindLocalUploadConflictsAsync(fs, [incomingDir, incomingFile], "", []);
        Assert.Equal(["Item", "Dir"], conflicts);

        // Vault-to-vault conflict scan follows the same recursive Explorer rule.
        await fs.CreateFolderAsync("Src");
        await fs.CreateFolderAsync("Src/Box");
        await fs.CreateFolderAsync("Dst");
        await fs.CreateFolderAsync("Dst/Box");
        await fs.WriteAsync("Src/Box/a.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        await fs.WriteAsync("Dst/Box/b.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        var dstMap = VaultExplorerWindow.ByName(await fs.ListAsync("Dst"));
        Assert.Empty(await VaultExplorerWindow.FindVaultItemConflictsAsync(fs, [("Src/Box", true)], dstMap));
        await fs.WriteAsync("Dst/Box/a.txt", new LocalTransferSource(seed, false), CancellationToken.None);
        Assert.Equal(["Box/a.txt"], await VaultExplorerWindow.FindVaultItemConflictsAsync(fs, [("Src/Box", true)], dstMap));

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fs, [new LocalTransferSource(incomingDir, false), new LocalTransferSource(incomingFile, false)], "",
                ExistingFilePolicy.Overwrite, conflicts.ToHashSet(StringComparer.OrdinalIgnoreCase), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            var rootItems = (await fs.ListAsync("")).ToDictionary(i => i.Name, i => i.IsDirectory, StringComparer.Ordinal);
            Assert.False(rootItems["Item"]);      // existing file kept intact
            Assert.True(rootItems["Item (2)"]);   // incoming folder uniquified
            Assert.True(rootItems["Dir"]);        // existing folder kept intact
            Assert.False(rootItems["Dir (2)"]);   // incoming file uniquified
        }
        finally { stop(); }
    }

    // ---------------------------------------------------------------- 3. Explorer Locked Unlock & Command Dropdowns

    [Fact]
    public void Explorer_locked_notice_unlock_button_is_hit_test_visible_and_command_menus_align_bottom()
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "exp-vault"), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "exp-" + Guid.NewGuid().ToString("N");
        var vault = new VaultProfile { Name = "LockedVault", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/LockedVault" };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "exp-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = "owner@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id);
                try
                {
                    // Transition through loading -> locked problem notice (exact repro of WPF CoerceIsHitTestVisible deadlock).
                    window.PaneForTesting.Loading = true;
                    window.PaneForTesting.Problem = null;
                    window.RenderAllForTesting();
                    Assert.False(window.NoticeScrollerForTesting.IsHitTestVisible);
                    Assert.False(window.NoticeBorderForTesting.IsHitTestVisible);

                    window.PaneForTesting.Loading = false;
                    window.PaneForTesting.Problem = "ロックされています";
                    window.RenderAllForTesting();

                    Assert.Equal(Visibility.Visible, window.NoticeScrollerForTesting.Visibility);
                    Assert.True(window.NoticeScrollerForTesting.IsHitTestVisible);
                    Assert.True(window.NoticeBorderForTesting.IsHitTestVisible);
                    var unlockButton = FindByAutomationId<Button>(window.NoticeBorderForTesting, "ExplorerUnlockButton");
                    Assert.NotNull(unlockButton);
                    Assert.True(unlockButton!.IsHitTestVisible);

                    // Command bar dropdown menu uses bottom placement without mutating anchor.ContextMenu.
                    var anchor = new Button { Content = "表示" };
                    var menu = new ContextMenu();
                    foreach (var item in window.ViewMenuItems()) menu.Items.Add(item);
                    var showSubmenu = menu.Items.OfType<MenuItem>().Single(i => i.Header is string h && h == Loc.T("表示項目"));
                    Assert.NotNull(showSubmenu.Icon);

                    window.OpenMenu(anchor, menu);
                    Assert.Null(anchor.ContextMenu);
                    Assert.Equal(PlacementMode.Bottom, menu.Placement);
                    Assert.Same(anchor, menu.PlacementTarget);
                    Assert.Equal(-VaultExplorerWindow.MenuShadowRoom.Left, menu.HorizontalOffset);
                    menu.IsOpen = false;
                }
                finally { window.Close(); }
            });
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
        }
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    // ---------------------------------------------------------------- 4. 1-Step Vault Import

    [Fact]
    public async Task One_step_import_verifies_key_registers_and_unlocks_atomically_and_cancel_adds_nothing()
    {
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "imp-vault"), "secret123").Folder;
        var clientFile = Path.Combine(_root, "client_secret.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"client-1","client_secret":"secret-1","project_id":"test"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "imp-settings.json");
        new AppSettings().Save();
        var accountFolder = Directory.CreateDirectory(Path.Combine(_root, "accounts")).FullName;
        try
        {
            var registry = new GoogleAccountRegistry(accountFolder, null, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
            var session = (await registry.CommitSignInAsync(new GoogleSignInRequest(),
                new GoogleSignInCandidate("imp@example.com", "sub-imp", "client-1", "access-1", "refresh-1", 3600),
                CancellationToken.None)).Session;

            var provisional = new VaultProfile
            {
                Name = "MyDriveVault",
                EncryptedFolder = vaultFolder,
                DrivePath = "/My Drive/MyDriveVault",
                AccountEmail = session.Email,
                AccountSub = session.Identity.Sub ?? ""
            };
            // Wrong password throws CryptographicException and leaves AppSettings empty!
            Assert.Throws<CryptographicException>(() =>
                NativeUnlock.ImportAndUnlock(provisional, session, "wrong", isRecoveryKey: false, remember: false, CryptDriveWindow.AddNewProfile));
            Assert.Empty(AppSettings.Load().Vaults);
            Assert.False(NativeUnlock.IsUnlocked(provisional));

            // Valid password registers + unlocks atomically in one step.
            var imported = NativeUnlock.ImportAndUnlock(provisional, session, "secret123", isRecoveryKey: false, remember: false, CryptDriveWindow.AddNewProfile);
            Assert.Null(imported.CredentialError);
            Assert.Equal("MyDriveVault", imported.Profile.Name);
            Assert.Single(AppSettings.Load().Vaults);
            Assert.True(NativeUnlock.IsUnlocked(imported.Profile));
            NativeUnlock.Lock(imported.Profile, forgetRemembered: true);
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- 5. Backend, Tray & Security Fixes

    [Fact]
    public void StopAllForSessionEnding_cancels_running_job_without_deadlocking_UI_dispatcher()
    {
        WindowPagesTests.OnSta(() =>
        {
            var previousContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            try
            {
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var started = new TaskCompletionSource();
                var job = queue.Enqueue(new TransferJob("test", "", async (_, token) =>
                {
                    started.SetResult();
                    await Task.Delay(Timeout.Infinite, token);
                }, "v"));
                Assert.True(started.Task.Wait(TimeSpan.FromSeconds(5)));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                queue.StopAllForSessionEnding(TimeSpan.FromSeconds(3));
                sw.Stop();

                Assert.True(job.WorkStopped.IsCompleted);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"StopAllForSessionEnding took {sw.Elapsed}, indicating UI dispatcher stall");
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previousContext);
            }
        });
    }

    [Fact]
    public void SyncState_TryGetKnownBaseline_distinguishes_unread_from_genuinely_absent()
    {
        Directory.CreateDirectory(_root);
        var absentFile = Path.Combine(_root, "absent.sync");
        using var absent = new SyncState(absentFile, "v1");
        Assert.True(absent.TryGetKnownBaseline("a.txt", out var missingValue));
        Assert.Null(missingValue);

        // Corrupt/unreadable file -> RecordRead.Unread -> TryGetKnownBaseline MUST return false (M-11).
        var corruptFile = Path.Combine(_root, "corrupt.sync");
        File.WriteAllBytes(corruptFile, [1, 2, 3, 4, 5]);
        using var unread = new SyncState(corruptFile, "v1");
        Assert.Equal(RecordRead.Unread, unread.State);
        Assert.False(unread.TryGetKnownBaseline("a.txt", out var unknownValue));
        Assert.Null(unknownValue);
    }

    [Fact]
    public void VerifyVaultConfig_returns_false_on_malformed_base64_and_json_instead_of_throwing()
    {
        var key = RandomNumberGenerator.GetBytes(64);
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("not.a.jwt", key));
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("!!!.@@@.###", key));
        Assert.False(CryptomatorVaultCreator.VerifyVaultConfig("", key));
    }

    [Fact]
    public void SourceModifiedUtc_unwraps_HashingReadStream_to_underlying_FileStream()
    {
        Directory.CreateDirectory(_root);
        var file = Path.Combine(_root, "mtime.txt");
        File.WriteAllText(file, "content");
        var expected = new DateTime(2025, 6, 15, 10, 20, 30, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, expected);

        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var hashed = new HashingReadStream(fs);
        Assert.Equal(expected, NativeVaultBackend.SourceModifiedUtc(hashed));
    }

    // ---------------------------------------------------------------- 5. Modal Owner Fallback & Single-Pass Upload Preflight

    [Fact]
    public void Dialogs_Create_with_hidden_owner_falls_back_to_visible_window_and_shows_in_taskbar_when_none_visible()
    {
        WindowPagesTests.OnSta(() =>
        {
            var hiddenOwner = new Window { Width = 200, Height = 120, ShowInTaskbar = false, ShowActivated = false };
            var visibleFallback = new Window
            {
                Width = 300,
                Height = 200,
                Left = -20000,
                Top = -20000,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false,
                Opacity = 0
            };
            Window? dlgWithFallback = null;
            Window? dlgWithoutFallback = null;
            visibleFallback.Show();
            try
            {
                // Hidden owner + visible app window -> falls back to visibleFallback so modal is never stranded behind it.
                Dialogs.CandidateOwnersForTesting = [hiddenOwner, visibleFallback];
                dlgWithFallback = Dialogs.Create(hiddenOwner, "フォールバック確認", 360);
                Assert.Same(visibleFallback, dlgWithFallback.Owner);
                Assert.False(dlgWithFallback.ShowInTaskbar);
                Assert.Equal(WindowStartupLocation.CenterOwner, dlgWithFallback.WindowStartupLocation);

                // Hidden owner + no visible windows at all -> ownerless modal gets ShowInTaskbar = true so it stays reachable.
                Dialogs.CandidateOwnersForTesting = [hiddenOwner];
                dlgWithoutFallback = Dialogs.Create(hiddenOwner, "オーナーなし確認", 360);
                Assert.Null(dlgWithoutFallback.Owner);
                Assert.True(dlgWithoutFallback.ShowInTaskbar);
                Assert.Equal(WindowStartupLocation.CenterScreen, dlgWithoutFallback.WindowStartupLocation);
            }
            finally
            {
                Dialogs.CandidateOwnersForTesting = null;
                dlgWithFallback?.Close();
                dlgWithoutFallback?.Close();
                visibleFallback.Close();
                hiddenOwner.Close();
            }
        });
    }

    [Fact]
    public async Task Upload_with_resolveConflicts_lists_each_existing_folder_once_and_prompts_leaf_conflicts()
    {
        await using var innerFs = OpenVault("upload-single-pass");
        await innerFs.CreateFolderAsync("Root/A/Sub1");
        await innerFs.CreateFolderAsync("Root/B/Sub2");
        var seed = Path.Combine(_root, "seed-single.txt");
        File.WriteAllText(seed, "old-bytes");
        await innerFs.WriteAsync("Root/A/Sub1/dup.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);

        var localRoot = Directory.CreateDirectory(Path.Combine(_root, "src-single", "Root")).FullName;
        Directory.CreateDirectory(Path.Combine(localRoot, "A", "Sub1"));
        Directory.CreateDirectory(Path.Combine(localRoot, "B", "Sub2"));
        Directory.CreateDirectory(Path.Combine(localRoot, "C"));
        File.WriteAllText(Path.Combine(localRoot, "A", "Sub1", "dup.txt"), "new-bytes");
        File.WriteAllText(Path.Combine(localRoot, "A", "Sub1", "added1.txt"), "one");
        File.WriteAllText(Path.Combine(localRoot, "B", "Sub2", "added2.txt"), "two");
        File.WriteAllText(Path.Combine(localRoot, "C", "brandnew.txt"), "three");

        var countingFs = new CountingListFileSystem(innerFs);
        IReadOnlyList<string>? reportedConflicts = null;
        var rootCListedDuringPreflight = -1;
        var acceptedCalls = 0;

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = queue.Upload(
                countingFs,
                [new LocalTransferSource(localRoot, requireReceipt: false)],
                "",
                ExistingFilePolicy.Skip,
                conflictingNames: null,
                deleteSources: false,
                resolveConflicts: (conflicts, _) =>
                {
                    reportedConflicts = conflicts.ToList();
                    rootCListedDuringPreflight = countingFs.ListCounts.GetValueOrDefault("Root/C");
                    return Task.FromResult<ExistingFilePolicy?>(ExistingFilePolicy.Overwrite);
                },
                onAccepted: () => Interlocked.Increment(ref acceptedCalls));

            await Finished(job);
            Assert.Equal(TransferState.Completed, job.State);
            Assert.Equal(["Root/A/Sub1/dup.txt"], reportedConflicts);
            Assert.Equal(1, acceptedCalls);

            // Each existing directory in the overlapping tree must be listed EXACTLY ONCE across preflight + CollectAsync.
            foreach (var folder in new[] { "", "Root", "Root/A", "Root/A/Sub1", "Root/B", "Root/B/Sub2" })
                Assert.Equal(1, countingFs.ListCounts.GetValueOrDefault(folder));
            // Brand-new folder Root/C does not exist remotely during preflight (0 preflight listings; at most 1 after creation).
            Assert.Equal(0, rootCListedDuringPreflight);
            Assert.True(countingFs.ListCounts.GetValueOrDefault("Root/C") <= 1);

            await using var read = await innerFs.OpenReadAsync("Root/A/Sub1/dup.txt");
            using var reader = new StreamReader(read);
            Assert.Equal("new-bytes", await reader.ReadToEndAsync());
            Assert.NotNull(await innerFs.FindAsync("Root/A/Sub1/added1.txt"));
            Assert.NotNull(await innerFs.FindAsync("Root/B/Sub2/added2.txt"));
            Assert.NotNull(await innerFs.FindAsync("Root/C/brandnew.txt"));
        }
        finally { stop(); }
    }

    [Fact]
    public async Task Upload_cancels_cleanly_when_resolveConflicts_returns_null_or_canceled_during_preflight()
    {
        await using var innerFs = OpenVault("upload-preflight-cancel");
        await innerFs.CreateFolderAsync("Docs/Sub");
        var seed = Path.Combine(_root, "seed-cancel.txt");
        File.WriteAllText(seed, "keep-me");
        await innerFs.WriteAsync("Docs/Sub/dup.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);

        var localDocs = Directory.CreateDirectory(Path.Combine(_root, "src-cancel", "Docs")).FullName;
        Directory.CreateDirectory(Path.Combine(localDocs, "Sub"));
        File.WriteAllText(Path.Combine(localDocs, "Sub", "dup.txt"), "overwrite-attempt");
        File.WriteAllText(Path.Combine(localDocs, "Sub", "extra.txt"), "should-not-upload");

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);

            // 1) User cancels the conflict dialog (resolveConflicts returns null) -> TransferState.Canceled, never Failed.
            var acceptedOnDecline = 0;
            var declined = await Finished(queue.Upload(
                innerFs,
                [new LocalTransferSource(localDocs, requireReceipt: false)],
                "",
                ExistingFilePolicy.Skip,
                conflictingNames: null,
                deleteSources: false,
                resolveConflicts: (_, _) => Task.FromResult<ExistingFilePolicy?>(null),
                onAccepted: () => Interlocked.Increment(ref acceptedOnDecline)));
            Assert.Equal(TransferState.Canceled, declined.State);
            Assert.Equal(0, acceptedOnDecline);
            Assert.Null(await innerFs.FindAsync("Docs/Sub/extra.txt"));

            // 2) User clicks Cancel on TransferStatusWindow mid-preflight -> cancels promptly without error or prompt.
            var enteredPreflight = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var slowFs = new CountingListFileSystem(innerFs, async (folder, ct) =>
            {
                if (folder == "Docs")
                {
                    enteredPreflight.TrySetResult();
                    await Task.Delay(TimeSpan.FromSeconds(30), ct);
                }
            });
            var resolveCalled = 0;
            var acceptedOnCancel = 0;
            var canceled = queue.Upload(
                slowFs,
                [new LocalTransferSource(localDocs, requireReceipt: false)],
                "",
                ExistingFilePolicy.Skip,
                conflictingNames: null,
                deleteSources: false,
                resolveConflicts: (_, _) =>
                {
                    Interlocked.Increment(ref resolveCalled);
                    return Task.FromResult<ExistingFilePolicy?>(ExistingFilePolicy.Overwrite);
                },
                onAccepted: () => Interlocked.Increment(ref acceptedOnCancel));

            await enteredPreflight.Task.WaitAsync(TimeSpan.FromSeconds(5));
            canceled.Cancel();
            await Finished(canceled);
            Assert.Equal(TransferState.Canceled, canceled.State);
            Assert.Equal(0, resolveCalled);
            Assert.Equal(0, acceptedOnCancel);
        }
        finally { stop(); }
    }

    [Fact]
    public async Task AskConflict_closes_immediately_and_cancels_upload_when_token_is_canceled()
    {
        await using var fs = OpenVault("askconflict-cancel");
        var seed = Path.Combine(_root, "seed-conflict.txt");
        File.WriteAllText(seed, "existing");
        await fs.WriteAsync("same.txt", new LocalTransferSource(seed, requireReceipt: false), CancellationToken.None);

        var incoming = Path.Combine(_root, "same.txt");
        File.WriteAllText(incoming, "incoming");

        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var dialogOpened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialogClosed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var queue = new TransferQueue(dispatcher);

            var job = queue.Upload(
                fs,
                [new LocalTransferSource(incoming, requireReceipt: false)],
                "",
                ExistingFilePolicy.Skip,
                conflictingNames: null,
                deleteSources: false,
                resolveConflicts: async (conflicts, ct) =>
                {
                    try
                    {
                        return await dispatcher.InvokeAsync(() =>
                        {
                            Dialogs.ShowForTesting = window =>
                            {
                                var frame = new System.Windows.Threading.DispatcherFrame();
                                window.Closed += (_, _) =>
                                {
                                    dialogClosed.TrySetResult();
                                    frame.Continue = false;
                                };
                                window.Show();
                                dialogOpened.TrySetResult();
                                System.Windows.Threading.Dispatcher.PushFrame(frame);
                            };
                            try
                            {
                                return Dialogs.AskConflict(null, conflicts, "Vault", upload: true, cancellationToken: ct);
                            }
                            finally
                            {
                                Dialogs.ShowForTesting = null;
                            }
                        }, System.Windows.Threading.DispatcherPriority.Normal, ct).Task;
                    }
                    catch (TaskCanceledException)
                    {
                        return null;
                    }
                });

            await dialogOpened.Task.WaitAsync(TimeSpan.FromSeconds(5));
            job.Cancel();
            await dialogClosed.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Finished(job);
            Assert.Equal(TransferState.Canceled, job.State);
        }
        finally { stop(); }
    }

    private sealed class CountingListFileSystem(IVaultFileSystem inner, Func<string, CancellationToken, Task>? beforeList = null) : IVaultFileSystem
    {
        public System.Collections.Concurrent.ConcurrentDictionary<string, int> ListCounts { get; } = new(StringComparer.Ordinal);
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public async Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default)
        {
            var normalized = NativeVault.Normalize(folder);
            ListCounts.AddOrUpdate(normalized, 1, (_, count) => count + 1);
            if (beforeList is not null) await beforeList(normalized, cancellationToken);
            return await inner.ListAsync(folder, cancellationToken);
        }
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) => inner.FindAsync(path, cancellationToken);
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => inner.CreateFolderAsync(path, cancellationToken);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => inner.MoveAsync(from, to, cancellationToken);
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => inner.CopyAsync(from, to, cancellationToken);
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => inner.OpenReadAsync(path, cancellationToken);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => inner.WriteAsync(path, source, cancellationToken, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default) => inner.DirectoryKeyAsync(folder, cancellationToken);
        public Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? into, CancellationToken cancellationToken = default) => inner.CreateFolderInAsync(path, into, cancellationToken);
        public Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null) => inner.WriteConfirmedAsync(path, source, into, cancellationToken, progress);
        public Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null) => inner.WriteConfirmedCreateOnlyAsync(path, source, into, cancellationToken, progress);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
}

// ============================================================================
// Consolidated from: Wave1TrialRemovalAndBugFixesTests.cs (11 tests)
// ============================================================================
namespace CryptDrive.Tests
{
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
}

// ============================================================================
// Consolidated from: Win11ComboBoxTests.cs (1 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// Real-HWND tests for CryptDrive's standard WPF Fluent <see cref="FittedComboBox"/> +
/// <see cref="CryptDriveWindow.GuardDropDown"/> (replacing the deleted 901-line Win11ComboBox).
/// </summary>
public sealed class Win11ComboBoxTests
{
    [Fact]
    public void Standard_fitted_combobox_opens_selects_blocks_closed_wheel_and_closes_on_host_move()
    {
        WindowPagesTests.OnSta(() =>
        {
            var box = new FittedComboBox();
            box.Items.Add(new ComboBoxItem { Content = "短" });
            box.Items.Add(new ComboBoxItem { Content = "とても長い選択肢の名前 (Deutsch / 日本語)" });
            box.Items.Add(new ComboBoxItem { Content = "English" });
            box.SelectedIndex = 0;
            CryptDriveWindow.GuardDropDown(box);

            var window = new Window
            {
                Width = 420,
                Height = 260,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = new StackPanel { Children = { box } }
            };
            window.Show();
            try
            {
                // Real HWND exists and FittedComboBox sizes to widest item even when shortest is selected.
                Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                window.UpdateLayout();
                Assert.Equal(360, box.MaxDropDownHeight);
                var shortWidth = box.ActualWidth;
                box.SelectedIndex = 1;
                window.UpdateLayout();
                Assert.True(Math.Abs(box.ActualWidth - shortWidth) < 2, $"Width shifted from {shortWidth} to {box.ActualWidth}");

                // Closed wheel must be swallowed so scrolling a settings page never silently flips a dropdown.
                box.SelectedIndex = 0;
                var wheel = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, -120)
                {
                    RoutedEvent = UIElement.PreviewMouseWheelEvent,
                    Source = box
                };
                box.RaiseEvent(wheel);
                Assert.True(wheel.Handled);
                Assert.Equal(0, box.SelectedIndex);

                // Opening with real HWND works cleanly, changing selection works, and moving host window closes it.
                box.IsDropDownOpen = true;
                window.UpdateLayout();
                Assert.True(box.IsDropDownOpen);

                box.SelectedIndex = 2;
                Assert.Equal(2, box.SelectedIndex);

                box.IsDropDownOpen = true;
                window.Left += 10;
                Assert.False(box.IsDropDownOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }
}
}

// ============================================================================
// Consolidated from: WindowSizingTests.cs (12 tests)
// ============================================================================
namespace CryptDrive.Tests
{
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using Xunit;

/// <summary>
/// What the live desktop check on small and common screens found: the size the windows open with on a small work
/// area, the bar at the top of "保管庫" in a narrow window, and the rows of CryptDrive's explorer.
/// </summary>
public sealed class WindowSizingTests
{
    /// <summary>
    /// The window opens 924 × 612, low enough for 16:9 screens with generous room to spare: a 1920 × 1080 screen at
    /// 150 % / 3840 × 2160 at 300 % (1280 × 720, 672 px under the taskbar, the most common laptop in Japan), a 1920 ×
    /// 1080 screen at 125 % (816 px) and a 1366 × 768 laptop (720 px) all get it whole, with at least
    /// <see cref="CryptDriveWindow.ScreenMargin"/> free above and below (30 px each on 672 px); an even shorter screen
    /// gets the work area less a smaller margin (never under <see cref="CryptDriveWindow.SmallScreenMargin"/>):
    /// the window never touches the screen's edges nor reaches under the taskbar.
    /// </summary>
    [Theory]
    // (3840 × 2400 at 300 %: 1280 × 752)
    [InlineData(1280, 752, 924, 612)]
    // (1920 × 1080 at 125 %: 1536 × 816)
    [InlineData(1536, 816, 924, 612)]
    // (1920 × 1080 at 150 %, 3840 × 2160 at 300 %: 1280 × 672 — fits whole with 30 px free above and below)
    [InlineData(1280, 672, 924, 612)]
    // (1366 × 768 at 100 %)
    [InlineData(1366, 720, 924, 612)]
    // (1024 × 768 at 100 %)
    [InlineData(1024, 720, 924, 612)]
    // (1920 × 1200 at 100 %, 16:10)
    [InlineData(1920, 1152, 924, 612)]
    // (shorter work area where SmallScreenMargin clamping applies: 600 - 2 * 8 = 584)
    [InlineData(1024, 600, 924, 584)]
    public void TheWindowOpensAsLargeAsTheWorkAreaAllows(double areaWidth, double areaHeight, double width, double height)
    {
        Assert.Equal((924.0, 612.0), (CryptDriveWindow.DefaultWidth, CryptDriveWindow.DefaultHeight));
        var (fittedWidth, fittedHeight, minWidth, minHeight) =
            CryptDriveWindow.FittedSize(CryptDriveWindow.DefaultWidth, CryptDriveWindow.DefaultHeight, 680, 480, areaWidth, areaHeight);
        Assert.Equal(width, fittedWidth);
        Assert.Equal(height, fittedHeight);
        Assert.Equal(680, minWidth);
        Assert.Equal(480, minHeight);
        Assert.True(fittedHeight <= areaHeight - 2 * CryptDriveWindow.SmallScreenMargin);
        Assert.True(fittedWidth <= areaWidth - 2 * CryptDriveWindow.SmallScreenMargin);
        // (a screen with room keeps the whole margin free above and below)
        if (areaHeight >= CryptDriveWindow.DefaultHeight + 2 * CryptDriveWindow.ScreenMargin)
            Assert.True(fittedHeight <= areaHeight - 2 * CryptDriveWindow.ScreenMargin);
    }

    /// <summary>
    /// Where the window goes in its monitor's work area: left where it is while it lies inside; moved in just enough when
    /// it reaches under the taskbar or off the screen (a 16:10 screen changed to 16:9 while it was hidden, a monitor that
    /// is gone); in the middle the first time; and a window larger than the work area at its top left.
    /// </summary>
    [Fact]
    public void TheWindowIsKeptInsideTheWorkArea()
    {
        var laptop = new Rect(0, 0, 1280, 672);
        // (inside: stays)
        Assert.Equal(new Rect(100, 30, 924, 612), ModernChrome.Placement(new Rect(100, 30, 924, 612), laptop, 16, center: false));
        // (left at Top 300 on a 16:10 screen, now 16:9: its bottom was under the taskbar)
        var moved = ModernChrome.Placement(new Rect(100, 300, 924, 612), laptop, 16, center: false);
        Assert.Equal(new Rect(100, 44, 924, 612), moved);
        Assert.True(moved.Bottom <= laptop.Bottom && moved.Right <= laptop.Right);
        // (on a monitor at the right that is gone)
        var desk = new Rect(0, 0, 1920, 1040);
        Assert.Equal(new Rect(1920 - 924 - 16, 200, 924, 612), ModernChrome.Placement(new Rect(3000, 200, 924, 612), desk, 16, center: false));
        // (a monitor at the left, with negative coordinates)
        var left = new Rect(-1536, 0, 1536, 816);
        Assert.Equal(new Rect(-1536 + 16, 16, 924, 612), ModernChrome.Placement(new Rect(-2000, -50, 924, 612), left, 16, center: false));
        // (the first time: in the middle of the monitor's work area)
        var second = new Rect(1920, 0, 1536, 816);
        Assert.Equal(new Rect(1920 + 306, 102, 924, 612), ModernChrome.Placement(new Rect(0, 0, 924, 612), second, 16, center: true));
        // (larger than the work area: at its top left, the caption strip on the screen)
        Assert.Equal(new Rect(0, 0, 924, 612), ModernChrome.Placement(new Rect(-300, 400, 924, 612), new Rect(0, 0, 800, 600), 16, center: false));
    }

    /// <summary>
    /// A window with a handle (not shown) far off every screen is brought into the work area of its nearest monitor,
    /// in the window's own units (<see cref="ModernChrome.WorkAreaOf"/>), and a window larger than that work area shrinks
    /// to fit it.
    /// </summary>
    [Fact]
    public void AWindowOffTheScreenIsBroughtBack()
    {
        WindowPagesTests.OnSta(() =>
        {
            var window = new Window
            {
                Width = 420, Height = 300, Left = -20000, Top = -20000, WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false, ShowActivated = false
            };
            try
            {
                _ = new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                ModernChrome.KeepInWorkArea(window);
                var area = ModernChrome.WorkAreaOf(window);
                Assert.True(area.Width > 0 && area.Height > 0);
                var bounds = new Rect(window.Left, window.Top, window.Width, window.Height);
                Assert.True(bounds.Left >= area.Left - 1 && bounds.Top >= area.Top - 1 && bounds.Right <= area.Right + 1 && bounds.Bottom <= area.Bottom + 1, $"{bounds} in {area}");

                window.Height = area.Height + 400;
                ModernChrome.KeepInWorkArea(window);
                Assert.True(window.Height <= area.Height - 2 * CryptDriveWindow.SmallScreenMargin + 0.5, $"{window.Height} in {area.Height}");
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The windows have a flat, opaque background of Fluent's base neutral (#202020 dark, #F3F3F3 light) and no Mica:
    /// the desktop's wallpaper (green, blue) never shows through a window or a dialog.
    /// </summary>
    [Fact]
    public void TheWindowsShowNoWallpaperThroughThem()
    {
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20), ModernChrome.SolidBackground(dark: true));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3), ModernChrome.SolidBackground(dark: false));
        WindowPagesTests.OnSta(() =>
        {
            var window = new Window();
            ModernChrome.UseMica(window);
            var brush = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.Background);
            Assert.Equal(ModernChrome.SolidBackground(ModernChrome.IsDark()), brush.Color);
            Assert.Equal(0xFF, brush.Color.A);
            window.Close();
        });
    }

    [Fact]
    public void AWorkAreaSmallerThanTheSmallestSizeShrinksTheSmallestSize()
    {
        // (1280 × 720 at 150 %: 853 × 432; and an extreme 640 × 336)
        foreach (var (areaWidth, areaHeight) in new[] { (853.0, 432.0), (640.0, 336.0) })
        {
            var (width, height, minWidth, minHeight) = CryptDriveWindow.FittedSize(1000, 740, 680, 480, areaWidth, areaHeight);
            Assert.True(minWidth <= areaWidth && minHeight <= areaHeight);
            Assert.True(width <= areaWidth && height <= areaHeight, $"{width} × {height} on {areaWidth} × {areaHeight}");
        }
    }

    /// <summary>
    /// The rows of CryptDrive's explorer are the theme's rows of a GridView (their template draws the columns' cells):
    /// based on the plain ListViewItem style, every row showed "CryptDrive.Explorer.ExplorerRow" and no name, date,
    /// type or size. A row is named by its file for UI Automation.
    /// </summary>
    [Fact]
    public void TheExplorersRowsDrawTheColumns()
    {
        WindowPagesTests.OnSta(() =>
        {
            foreach (var theme in new[] { ThemeMode.Light, ThemeMode.Dark })
            {
                var window = new Window { ThemeMode = theme };
                var style = VaultExplorerWindow.RowStyle(window);
                string? template = null;
                for (var current = style; current is not null && template is null; current = current.BasedOn)
                    foreach (var setter in current.Setters.OfType<Setter>())
                        if (setter.Property == Control.TemplateProperty && setter.Value is ControlTemplate value)
                            template = XamlWriter.Save(value);
                Assert.NotNull(template);
                Assert.Contains("GridViewRowPresenter", template);
                Assert.Contains(style.Setters.OfType<Setter>(), setter => setter.Property == System.Windows.Automation.AutomationProperties.NameProperty);
                window.Close();
            }
        });
    }

    /// <summary>
    /// The selection rectangle's layer lies over the list, beside it in the tree: a row is placed on it through their
    /// common ancestor. (Placed as on an ancestor, the first move of a drag on the list's empty space threw and showed
    /// "CryptDrive でエラーが発生しました" whenever the folder had rows.)
    /// </summary>
    [Fact]
    public void ARowIsPlacedOnTheSelectionLayerBesideTheList()
    {
        WindowPagesTests.OnSta(() =>
        {
            var root = new Grid();
            var list = new StackPanel { Margin = new Thickness(0, 40, 0, 0) };
            var row = new Border { Height = 30, Margin = new Thickness(10, 5, 0, 0) };
            list.Children.Add(row);
            var layer = new Canvas();
            root.Children.Add(list);
            root.Children.Add(layer);
            root.Measure(new Size(400, 300));
            root.Arrange(new Rect(0, 0, 400, 300));
            Assert.Throws<InvalidOperationException>(() => row.TransformToAncestor(layer));
            var bounds = VaultExplorerWindow.RowBounds(row, layer);
            Assert.NotNull(bounds);
            Assert.Equal(new Rect(10, 45, 390, 30), bounds.Value);
            // (a row not in the same window: none, rather than an error)
            Assert.Null(VaultExplorerWindow.RowBounds(new Border(), layer));
        });
    }

    /// <summary>
    /// A row of words and a wide list ("通知領域アイコンの動作" › "左クリック"): in a narrow window the list goes under the
    /// words, instead of squeezing them to nothing (live check at the window's smallest width: one letter a line).
    /// </summary>
    [Fact]
    public void AQuickSettingsListGoesUnderItsWordsWhenNarrow()
    {
        WindowPagesTests.OnSta(() =>
        {
            var list = new ComboBox { MinWidth = 280 };
            var row = CryptDriveWindow.QuickSetting("左ダブルクリック", null, list);
            CryptDriveWindow.PlaceQuickSettingControl(row, 700);
            Assert.Equal((0, 1), (Grid.GetRow(list), Grid.GetColumn(list)));
            // (300 px: the list's 280 and its 16 px of room leave the words 4 px)
            CryptDriveWindow.PlaceQuickSettingControl(row, 300);
            Assert.Equal((1, 0, 2), (Grid.GetRow(list), Grid.GetColumn(list), Grid.GetColumnSpan(list)));
            Assert.Equal(HorizontalAlignment.Left, list.HorizontalAlignment);
            CryptDriveWindow.PlaceQuickSettingControl(row, 700);
            Assert.Equal((0, 1, 1), (Grid.GetRow(list), Grid.GetColumn(list), Grid.GetColumnSpan(list)));
        });
    }

    /// <summary>
    /// A new explorer window ("新しいウィンドウで開く") opens 24 px down and to the right of the one before it, inside the
    /// work area of its screen: back to the area's left or top edge where it would go past the right or the bottom, and
    /// never larger than the area (a small screen, a monitor at the left of the primary one).
    /// </summary>
    [Fact]
    public void ANewExplorerWindowOpensALittleDownAndRightOfTheOneBeforeInsideTheScreen()
    {
        var area = new Rect(0, 0, 1920, 1032);
        Assert.Equal(new Rect(124, 124, 1120, 720), CryptDriveWindow.CascadedPlace(new Rect(100, 100, 1120, 720), area));
        // (past the right edge: back to the left; past the bottom: back to the top)
        Assert.Equal(new Rect(0, 124, 1120, 720), CryptDriveWindow.CascadedPlace(new Rect(790, 100, 1120, 720), area));
        Assert.Equal(new Rect(124, 0, 1120, 720), CryptDriveWindow.CascadedPlace(new Rect(100, 300, 1120, 720), area));
        // (larger than a small screen's work area: as large as it)
        Assert.Equal(new Rect(0, 0, 1280, 672), CryptDriveWindow.CascadedPlace(new Rect(0, 0, 1600, 900), new Rect(0, 0, 1280, 672)));
        // (a monitor at the left of the primary one)
        Assert.Equal(new Rect(-1896, 24, 1120, 720), CryptDriveWindow.CascadedPlace(new Rect(-1920, 0, 1120, 720), new Rect(-1920, 0, 1920, 1040)));
        Assert.Equal(24, CryptDriveWindow.ExplorerCascade);
    }

    /// <summary>
    /// The bar at the top of "保管庫": "すべての保管庫をロックする" at the left and the two buttons that add a vault at the
    /// right, on one row while they fit; in a narrow window the two stay at the top right and "すべての保管庫をロックする"
    /// goes to a row of its own below them (at the left), instead of cutting any button's words.
    /// </summary>
    [Fact]
    public void TheLockAllButtonIsAtTheLeftAndTheAddingButtonsAtTheRight()
    {
        WindowPagesTests.OnSta(() =>
        {
            var bar = new Grid();
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            bar.ColumnDefinitions.Add(new ColumnDefinition());
            var lockAll = new Button { Content = "すべての保管庫をロックする", Width = 200 };
            bar.Children.Add(lockAll);
            var adding = new WrapPanel();
            adding.Children.Add(new Button { Content = "既存の保管庫を取り込み", Width = 190, Margin = new Thickness(8, 0, 0, 0) });
            adding.Children.Add(new Button { Content = "保管庫を新規作成", Width = 160, Margin = new Thickness(8, 0, 0, 0) });
            bar.Children.Add(adding);

            CryptDriveWindow.PlaceTopButtons(bar, lockAll, adding, 700);
            Assert.Equal((0, 0, HorizontalAlignment.Left), (Grid.GetRow(lockAll), Grid.GetColumn(lockAll), lockAll.HorizontalAlignment));
            Assert.Equal((0, 1, HorizontalAlignment.Right), (Grid.GetRow(adding), Grid.GetColumn(adding), adding.HorizontalAlignment));
            // (narrower than all three side by side: 200 + 198 + 168 + 8)
            CryptDriveWindow.PlaceTopButtons(bar, lockAll, adding, 560);
            Assert.Equal((0, 0, 2, HorizontalAlignment.Right), (Grid.GetRow(adding), Grid.GetColumn(adding), Grid.GetColumnSpan(adding), adding.HorizontalAlignment));
            Assert.Equal((1, 0, HorizontalAlignment.Left), (Grid.GetRow(lockAll), Grid.GetColumn(lockAll), lockAll.HorizontalAlignment));
            // (wide again: one row)
            CryptDriveWindow.PlaceTopButtons(bar, lockAll, adding, 700);
            Assert.Equal((0, 0, 1), (Grid.GetRow(lockAll), Grid.GetRow(adding), Grid.GetColumnSpan(adding)));
        });
    }

    /// <summary>
    /// <see cref="ModernChrome.CenterOnOwner"/> places a dialog with a real Win32 handle at the exact center of its
    /// visible owner window (clamped to the monitor work area).
    /// </summary>
    [Fact]
    public void DialogIsCenteredExactlyOnItsVisibleOwner()
    {
        WindowPagesTests.OnSta(() =>
        {
            var area = SystemParameters.WorkArea;
            var ownerWidth = Math.Min(700, Math.Max(400, area.Width - 120));
            var ownerHeight = Math.Min(500, Math.Max(340, area.Height - 120));
            var owner = new Window
            {
                Width = ownerWidth,
                Height = ownerHeight,
                Left = area.Left + 60,
                Top = area.Top + 60,
                WindowStartupLocation = WindowStartupLocation.Manual,
                ShowInTaskbar = false,
                ShowActivated = false,
                Opacity = 0
            };
            Window? dlg = null;
            try
            {
                owner.Show();
                dlg = Dialogs.Create(owner, "CenterTest", 460);
                dlg.ShowActivated = false;
                dlg.Opacity = 0;
                var ok = Dialogs.Action("閉じる", accent: true);
                var body = Dialogs.Content(dlg, Dialogs.Footer(ok));
                body.Children.Add(Dialogs.Heading("見出し"));
                body.Children.Add(Dialogs.Body("本文テスト"));

                dlg.Show();
                // Offset deliberately, then invoke CenterOnOwner directly to verify exact centering.
                dlg.Left = owner.Left;
                dlg.Top = owner.Top;
                ModernChrome.CenterOnOwner(dlg);

                var expectedLeft = owner.Left + (owner.ActualWidth - dlg.ActualWidth) / 2.0;
                var expectedTop = owner.Top + (owner.ActualHeight - dlg.ActualHeight) / 2.0;
                Assert.InRange(Math.Abs(dlg.Left - expectedLeft), 0, 2.0);
                Assert.InRange(Math.Abs(dlg.Top - expectedTop), 0, 2.0);
            }
            finally
            {
                dlg?.Close();
                owner.Close();
            }
        });
    }

    /// <summary>
    /// WPF Fluent's default <c>AccentButtonBackgroundPointerOver</c> uses Opacity 0.9, which darkens slightly over dark
    /// cards instead of highlighting. <see cref="ModernChrome.UseSolidBackground"/> replaces it via standard public
    /// resource keys so hover is opaque and visibly brighter than the resting accent color, and pressed is darker.
    /// </summary>
    [Fact]
    public void AccentButtonHoverIsOpaqueAndBrighterThanDefaultInBothThemes()
    {
        static double Luminance(System.Windows.Media.Color c) => 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;

        WindowPagesTests.OnSta(() =>
        {
            foreach (var theme in new[] { ThemeMode.Dark, ThemeMode.Light })
            {
                var window = new Window { ThemeMode = theme };
                try
                {
                    ModernChrome.UseMica(window);

                    var normal = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.TryFindResource("AccentFillColorDefaultBrush"));
                    var hover = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.TryFindResource("AccentButtonBackgroundPointerOver"));
                    var hoverBorder = Assert.IsType<System.Windows.Media.LinearGradientBrush>(window.TryFindResource("AccentButtonBorderBrushPointerOver"));
                    var pressed = Assert.IsType<System.Windows.Media.SolidColorBrush>(window.TryFindResource("AccentButtonBackgroundPressed"));

                    Assert.Equal(1.0, hover.Opacity);
                    Assert.Equal(0xFF, hover.Color.A);
                    Assert.True(hover.IsFrozen);
                    Assert.True(hoverBorder.IsFrozen);
                    Assert.Equal(1.0, pressed.Opacity);
                    Assert.Equal(0xFF, pressed.Color.A);
                    Assert.True(pressed.IsFrozen);

                    var normalLum = Luminance(normal.Color);
                    var hoverLum = Luminance(hover.Color);
                    var pressedLum = Luminance(pressed.Color);
                    Assert.True(hoverLum > normalLum + 10.0, $"Theme={theme}: expected hover ({hover.Color}, lum={hoverLum:F1}) brighter than normal ({normal.Color}, lum={normalLum:F1})");
                    Assert.True(normalLum > pressedLum + 10.0, $"Theme={theme}: expected normal ({normal.Color}, lum={normalLum:F1}) brighter than pressed ({pressed.Color}, lum={pressedLum:F1})");
                }
                finally
                {
                    window.Close();
                }
            }
        });
    }

    [Fact]
    public async Task TrayApplication_WmEndSession_and_WmQueryEndSession_guard_transfers_and_clean_opened_files()
    {
        // 1. Verify ShellIcons lookup & VaultCloudStatus scoped state transitions (ledger-covered UI/Upload helpers).
        Assert.False(string.IsNullOrWhiteSpace(ShellIcons.TypeName("report.txt", isDirectory: false)));
        Assert.False(string.IsNullOrWhiteSpace(ShellIcons.TypeName("Docs", isDirectory: true)));
        var statusVault = new VaultProfile { Id = "v-status-" + Guid.NewGuid().ToString("N")[..8], Name = "S", EncryptedFolder = "gdrive:folder-1" };
        try
        {
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(statusVault, "acc-1"));
            VaultCloudStatus.Set(statusVault, "acc-1", VaultCloudPresence.InTrash);
            Assert.Equal(VaultCloudPresence.InTrash, VaultCloudStatus.For(statusVault, "acc-1"));
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(statusVault, "acc-2"));
            Assert.True(VaultCloudStatus.NeedsProbe(statusVault, "acc-2", TimeSpan.FromMinutes(1)));
            VaultCloudStatus.Clear(statusVault.Id);
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(statusVault, "acc-1"));
        }
        finally { VaultCloudStatus.Clear(statusVault.Id); }

        // 2. Extract a real decrypted temporary file via OpenedFiles and verify WM_QUERYENDSESSION / WM_ENDSESSION message handling.
        var tempRoot = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, "wm-endsession-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        try
        {
            var created = Crypto.CryptomatorVaultCreator.Create(Path.Combine(tempRoot, "vault"), "password");
            var key = Crypto.VaultKeys.UnlockWithPassword(created.Folder, "password");
            using var vault = new Vault.NativeVault(created.Folder, key);
            await vault.WriteAsync("secret.txt", new MemoryStream("session-secret"u8.ToArray()));
            await using var vfs = new NativeVaultFileSystem("v-wm", "WM", vault);
            var item = (await vfs.FindAsync("secret.txt"))!;

            var extractedPath = await OpenedFiles.ExtractAsync(vfs, item, "wm-owner");
            Assert.True(File.Exists(extractedPath));

            var hasTransfers = true;
            var isExiting = false;
            var endSessionCalls = 0;
            var restartCloseCalls = 0;
            var createdReasons = new List<(IntPtr Hwnd, string Reason)>();
            var destroyedReasons = new List<IntPtr>();
            var fakeHwnd = new IntPtr(0x1234);

            using var guard = new Windows.TransferShutdownGuard(
                () => hasTransfers,
                () => isExiting,
                () => [fakeHwnd],
                onEndSession: () =>
                {
                    Interlocked.Increment(ref endSessionCalls);
                    isExiting = true;
                    OpenedFiles.CleanUp();
                },
                createReason: (h, r) => { createdReasons.Add((h, r)); return true; },
                destroyReason: h => { destroyedReasons.Add(h); return true; },
                isApplyingUpdate: () => false,
                onCloseAppRestart: () => Interlocked.Increment(ref restartCloseCalls));

            // WM_QUERYENDSESSION (0x0011) with active transfer -> blocks shutdown, does NOT run EndSession or wipe opened files.
            var handled = false;
            var res = guard.HandleWindowMessage(fakeHwnd, Windows.TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
            Assert.True(handled);
            Assert.Equal(IntPtr.Zero, res);
            Assert.True(guard.IsBlocking);
            Assert.Equal(0, endSessionCalls);
            Assert.True(File.Exists(extractedPath));

            // WM_ENDSESSION (0x0016) with wParam == 0 (user clicked Cancel) -> keeps block reason & opened file intact.
            handled = false;
            guard.HandleWindowMessage(fakeHwnd, Windows.TransferShutdownGuard.WmEndSession, IntPtr.Zero, IntPtr.Zero, ref handled);
            Assert.Equal(0, endSessionCalls);
            Assert.True(File.Exists(extractedPath));

            // WM_ENDSESSION (0x0016) with wParam != 0 and ENDSESSION_CLOSEAPP -> releases block, invokes EndSession, cleans opened decrypted temp file, and requests restart close.
            guard.HandleWindowMessage(fakeHwnd, Windows.TransferShutdownGuard.WmEndSession, new IntPtr(1), new IntPtr(Windows.TransferShutdownGuard.EndSessionCloseApp), ref handled);
            Assert.Equal(1, endSessionCalls);
            Assert.Equal(1, restartCloseCalls);
            Assert.False(guard.IsBlocking);
            Assert.Contains(fakeHwnd, destroyedReasons);
            Assert.False(File.Exists(extractedPath), "WM_ENDSESSION must wipe opened decrypted temp copies.");

            // WM_QUERYENDSESSION with ENDSESSION_CRITICAL also cleans up immediately.
            var criticalPath = await OpenedFiles.ExtractAsync(vfs, item, "wm-critical");
            Assert.True(File.Exists(criticalPath));
            var criticalEnded = 0;
            using var criticalGuard = new Windows.TransferShutdownGuard(
                () => true, () => false, () => [fakeHwnd],
                onEndSession: () => { Interlocked.Increment(ref criticalEnded); OpenedFiles.CleanUp(); },
                createReason: (_, _) => true, destroyReason: _ => true);
            handled = false;
            criticalGuard.HandleWindowMessage(fakeHwnd, Windows.TransferShutdownGuard.WmQueryEndSession, IntPtr.Zero, new IntPtr(Windows.TransferShutdownGuard.EndSessionCritical), ref handled);
            Assert.Equal(1, criticalEnded);
            Assert.False(File.Exists(criticalPath));
        }
        finally
        {
            OpenedFiles.CleanUp();
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
}
