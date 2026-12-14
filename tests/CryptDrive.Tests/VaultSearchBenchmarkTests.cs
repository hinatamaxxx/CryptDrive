#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Diagnostics;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;
using Xunit.Abstractions;

namespace CryptDrive.Tests;

/// <summary>
/// A vault of 5,000 encrypted files in 120 folders, in a Google Drive in memory behind the real Drive API code
/// (<see cref="MemoryDrive"/>, <see cref="DriveApi"/>, <see cref="DriveVaultStorage"/>, <see cref="NativeVault"/>), made
/// once for the tests of this class: Japanese titles, deep folders, names long enough for .c9s, and a hidden folder.
/// </summary>
public sealed class SearchBenchmarkVault : IAsyncLifetime
{
    public const int FileCount = 5000;
    public const int FolderCount = 120;
    public const string Oniichan = "お兄ちゃんはおしまい！ (2023)";
    public const string ReZero = "Re：ゼロから始める異世界生活 (2016)";
    public const string ReZeroExtra = "Re：ゼロから始める異世界生活 S02E26 ノンクレジットED.mkv";
    /// <summary>A name whose encrypted form is longer than 220 characters (kept as a .c9s folder).</summary>
    public static readonly string LongFolder = "とても長い名前のフォルダー" + string.Concat(Enumerable.Repeat("長いフォルダー名前", 7));
    public static readonly string LongFile = "とても長い名前のファイル" + string.Concat(Enumerable.Repeat("長いファイルの名前", 7)) + " S02E26.txt";

    internal readonly MemoryDrive Drive = new();
    public readonly byte[] Key = Convert.FromHexString(new string('5', 64) + new string('a', 64));
    public readonly string Location = VaultStorage.GoogleDrivePrefix + "bench-" + Guid.NewGuid().ToString("N");
    public readonly string Root = Path.Combine(TestIsolation.Root, "search-bench-" + Guid.NewGuid().ToString("N"));
    public TimeSpan PopulateTime { get; private set; }
    public int Folders { get; private set; }
    public int Files { get; private set; }

    /// <summary>A storage of the vault that knows nothing yet (as after starting CryptDrive).</summary>
    public DriveVaultStorage NewStorage() =>
        new(Drive.Api(), MemoryDrive.RootId, Location) { PageTokenFile = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".txt") };

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(Root);
        var watch = Stopwatch.StartNew();
        var storage = NewStorage();
        await storage.WriteAllBytesAsync("vault.cryptomator", Encoding.ASCII.GetBytes(CryptomatorVaultCreator.VaultConfig(Key[..32], Key[32..], Guid.NewGuid().ToString())));
        await storage.CreateDirectoryAsync("d/" + CryptomatorVaultCreator.RootDirectory(Key[..32], Key[32..]).Insert(2, "/"));
        var vault = new NativeVault(storage, Key);
        var folders = new List<string>
        {
            Oniichan, Oniichan + "/Season 01",
            ReZero, ReZero + "/Season 01", ReZero + "/Season 02", ReZero + "/Extras",
            ".hidden", LongFolder, "Deep", "Deep/Level1", "Deep/Level1/Level2", "Deep/Level1/Level2/Level3"
        };
        for (var show = 1; folders.Count < FolderCount; show++)
        {
            folders.Add($"Show {show:000}");
            folders.Add($"Show {show:000}/Season 01");
            folders.Add($"Show {show:000}/Season 02");
        }
        folders = folders.Take(FolderCount).ToList();
        foreach (var folder in folders) await vault.CreateDirectoryAsync(folder);

        var files = new List<string>();
        for (var episode = 1; episode <= 12; episode++) files.Add($"{Oniichan}/Season 01/第{episode:00}話.mkv");
        for (var episode = 1; episode <= 25; episode++) files.Add($"{ReZero}/Season 01/S01E{episode:00}.mp4");
        for (var episode = 1; episode <= 26; episode++) files.Add($"{ReZero}/Season 02/S02E{episode:00}.mp4");
        files.Add($"{ReZero}/Extras/{ReZeroExtra}");
        files.Add(".hidden/secret S02E26.mkv");
        files.Add($"{LongFolder}/{LongFile}");
        files.Add("Deep/Level1/Level2/Level3/deep S02E26 note.txt");
        var generic = folders.Where(folder => folder.StartsWith("Show ", StringComparison.Ordinal) && folder.Contains('/')).ToList();
        for (var index = 0; files.Count < FileCount; index++)
            files.Add($"{generic[index % generic.Count]}/Episode {index / generic.Count + 1:000}.mkv");

        await Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = 16 }, async (file, token) =>
            await vault.WriteAsync(file, new MemoryStream(Encoding.UTF8.GetBytes(file.Length.ToString())), token));
        Folders = folders.Count;
        Files = files.Count;
        PopulateTime = watch.Elapsed;
        vault.Dispose();
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(Root, recursive: true); }
        catch (IOException) { }
        return Task.CompletedTask;
    }
}

/// <summary>
/// The search of a whole vault: a cold search lists the vault's encrypted tree in a handful of bulk requests, a warm one
/// answers from memory within milliseconds, the index kept on this PC is encrypted (not a byte of a name in it) and
/// serves the next unlock without a download, changes made through the vault show at once, and the explorer searches
/// off its thread and opens a result's folder with it selected.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class VaultSearchBenchmarkTests(SearchBenchmarkVault bench, ITestOutputHelper output) : IClassFixture<SearchBenchmarkVault>
{
    private static readonly string S02E26 = SearchBenchmarkVault.ReZero + "/Season 02/S02E26.mp4";

    [Fact]
    public async Task Listing_many_folders_at_once_asks_fifty_per_request_and_reads_every_page()
    {
        var drive = new MemoryDrive { PageSize = 7 };
        var parents = Enumerable.Range(0, 60).Select(index => drive.Add(MemoryDrive.RootId, $"p{index}", true)).ToList();
        for (var index = 0; index < 60; index++)
            for (var child = 0; child < index % 4; child++) drive.Add(parents[index].Id, $"c{child}", false);
        var before = drive.ListRequests;
        var listed = await drive.Api().ListParentsAsync([.. parents.Select(parent => parent.Id), parents[0].Id], CancellationToken.None);
        Assert.Equal(60, listed.Count);
        for (var index = 0; index < 60; index++) Assert.Equal(index % 4, listed[parents[index].Id].Count);
        // The first 50 folders hold 73 children (11 pages of 7), the other 10 hold 17 (3 pages).
        Assert.Equal(11 + 3, drive.ListRequests - before);
        Assert.Empty(await drive.Api().ListParentsAsync([], CancellationToken.None));
    }

    [Fact]
    public async Task A_vault_of_5000_files_is_searched_in_a_few_bulk_requests_then_from_memory_and_from_its_encrypted_copy()
    {
        output.WriteLine($"vault: {bench.Files} files in {bench.Folders} folders, uploaded (encrypted) in {bench.PopulateTime.TotalSeconds:0.0} s");
        Assert.Equal(SearchBenchmarkVault.FileCount, bench.Files);
        Assert.Equal(SearchBenchmarkVault.FolderCount, bench.Folders);
        var drive = bench.Drive;

        // ---- cold: a storage that knows nothing, no copy on this PC
        var vault = new NativeVault(bench.NewStorage(), bench.Key);
        var fileSystem = new NativeVaultFileSystem("bench", "Bench", vault);
        if (vault.SearchIndexFile is { } stale && File.Exists(stale)) File.Delete(stale);
        var (lists, media) = (drive.ListRequests, drive.MediaRequests);
        var watch = Stopwatch.StartNew();
        var found = await fileSystem.SearchAsync("", "S02E26");
        var cold = watch.Elapsed;
        var coldLists = drive.ListRequests - lists;
        var coldMedia = drive.MediaRequests - media;
        output.WriteLine($"cold search: {cold.TotalMilliseconds:0} ms, {coldLists} files.list requests, {coldMedia} small files read (dir.c9r, name.c9s), {vault.SearchIndexFoldersForTesting} folders indexed");
        // (one folder at a time would be over 120 listings of the encrypted folders, and as many of their entries)
        Assert.True(coldLists <= 25, $"{coldLists} files.list requests");
        Assert.Equal(bench.Folders + 1, vault.SearchIndexFoldersForTesting);
        string[] expected = [".hidden/secret S02E26.mkv", "Deep/Level1/Level2/Level3/deep S02E26 note.txt", $"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}", S02E26,
            $"{SearchBenchmarkVault.LongFolder}/{SearchBenchmarkVault.LongFile}"];
        Assert.Equal(expected.Order(StringComparer.Ordinal), found.Select(item => item.Path).Order(StringComparer.Ordinal));
        Assert.All(found, item => Assert.False(item.IsDirectory));

        // The folder and below it only; every word; any case; hidden items left out by the explorer's pane.
        var inside = await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "話");
        Assert.Equal(12, inside.Count);
        Assert.All(inside, item => Assert.StartsWith(SearchBenchmarkVault.Oniichan + "/Season 01/第", item.Path));
        Assert.Equal([SearchBenchmarkVault.Oniichan + "/Season 01"], (await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "season")).Select(item => item.Path));
        Assert.Empty(await fileSystem.SearchAsync(SearchBenchmarkVault.Oniichan, "お兄ちゃん"));
        Assert.Single(await fileSystem.SearchAsync("", "お兄ちゃん"));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}"], (await fileSystem.SearchAsync("", "ゼロ S02E26")).Select(item => item.Path));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}"], (await fileSystem.SearchAsync("", "s02e26　ノンクレジット")).Select(item => item.Path));
        Assert.Equal(found.Count, (await fileSystem.SearchAsync("", "s02e26")).Count);
        Assert.Single(await fileSystem.SearchAsync("", "長いファイルの名前"));
        Assert.Equal([SearchBenchmarkVault.LongFolder], (await fileSystem.SearchAsync("", "長いフォルダー名前")).Select(item => item.Path));
        var pane = new ExplorerPane(new ExplorerLocation("bench", "")) { ShowHidden = false };
        Assert.DoesNotContain(pane.Sorted(found, alreadyFiltered: true), item => item.Path.StartsWith(".hidden/", StringComparison.Ordinal));
        Assert.Equal(found.Count - 1, pane.Sorted(found, alreadyFiltered: true).Count());

        // ---- warm: 10 searches of all 5,000 files, from memory
        lists = drive.ListRequests;
        string[] queries = ["S02E26", "第05話", "episode 042", "season", "ゼロ", "mkv", "Show 017", "長い", "deep note", "zzz nothing"];
        watch.Restart();
        foreach (var query in queries) _ = await fileSystem.SearchAsync("", query);
        var warm = watch.Elapsed.TotalMilliseconds / queries.Length;
        output.WriteLine($"warm search (in memory): {warm:0.00} ms on average over {queries.Length} searches of {bench.Files} files");
        Assert.True(warm < 20, $"{warm} ms");
        Assert.Equal(lists, drive.ListRequests);

        // ---- locked: nothing of the index stays, and its copy on this PC holds no name in the clear
        var file = vault.SearchIndexFile!;
        await fileSystem.DisposeAsync();
        Assert.Equal(0, vault.SearchIndexFoldersForTesting);
        Assert.True(vault.SearchIndexKeyWipedForTesting);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => vault.SearchAsync("", "S02E26"));
        var sealedIndex = await File.ReadAllBytesAsync(file);
        output.WriteLine($"encrypted index on this PC: {sealedIndex.Length:N0} bytes ({Path.GetFileName(file)})");
        Assert.Equal("CDSI"u8.ToArray(), sealedIndex[..4]);
        foreach (var plain in new[] { "お兄ちゃん", "S02E26", "Season", "Episode", "ゼロ", "secret", "Deep", "とても長い名前" })
        {
            Assert.Equal(-1, sealedIndex.AsSpan().IndexOf(Encoding.UTF8.GetBytes(plain)));
            Assert.Equal(-1, sealedIndex.AsSpan().IndexOf(Encoding.Unicode.GetBytes(plain)));
        }
        Assert.DoesNotContain("S02E26", Path.GetFileName(file));

        // ---- unlocked again (a fresh start: a storage that knows nothing): answered from the encrypted copy
        var again = new NativeVault(bench.NewStorage(), bench.Key);
        await using var reopened = new NativeVaultFileSystem("bench", "Bench", again);
        (lists, media) = (drive.ListRequests, drive.MediaRequests);
        watch.Restart();
        var fromCopy = await reopened.SearchAsync("", "S02E26");
        var copyTime = watch.Elapsed.TotalMilliseconds;
        output.WriteLine($"search from the encrypted copy after unlocking: {copyTime:0.0} ms, {drive.MediaRequests - media} downloads");
        Assert.Equal(found.Select(item => item.Path).Order(), fromCopy.Select(item => item.Path).Order());
        Assert.True(copyTime < 100, $"{copyTime} ms");
        // (no dir.c9r nor anything else downloaded; the look behind the copy below has begun meanwhile, and lists only)
        Assert.Equal(media, drive.MediaRequests);
        // The vault is looked at again behind it: in bulk, and no folder's id downloaded again (unchanged: taken over).
        await again.SearchIndexIdleForTesting();
        output.WriteLine($"look behind the copy: {drive.ListRequests - lists} files.list requests, {drive.MediaRequests - media} downloads");
        Assert.True(drive.ListRequests - lists <= 25);
        Assert.Equal(media, drive.MediaRequests);

        // ---- changes made through the vault show in the next search at once
        var upload = Path.Combine(bench.Root, "新作.mp4");
        await File.WriteAllTextAsync(upload, "new");
        await reopened.WriteAsync($"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4", new LocalTransferSource(upload));
        Assert.Equal([$"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4"], (await reopened.SearchAsync("", "S02E27")).Select(item => item.Path));

        await reopened.MoveAsync("Show 001/Season 01/Episode 001.mkv", "Deep/Level1/Moved ZZZ.mkv");
        Assert.Equal(["Deep/Level1/Moved ZZZ.mkv"], (await reopened.SearchAsync("", "ZZZ")).Select(item => item.Path));
        Assert.Empty(await reopened.SearchAsync("Show 001/Season 01", "Episode 001"));
        await reopened.MoveAsync("Deep/Level1", "Level1 moved");
        Assert.Equal(["Level1 moved/Moved ZZZ.mkv"], (await reopened.SearchAsync("", "ZZZ")).Select(item => item.Path));
        Assert.Equal(["Level1 moved/Level2/Level3/deep S02E26 note.txt"], (await reopened.SearchAsync("", "deep note")).Select(item => item.Path));

        await reopened.CopyAsync($"{SearchBenchmarkVault.Oniichan}/Season 01/第01話.mkv", "Deep/第01話 コピー.mkv");
        Assert.Equal(["Deep/第01話 コピー.mkv", $"{SearchBenchmarkVault.Oniichan}/Season 01/第01話.mkv"], (await reopened.SearchAsync("", "第01話")).Select(item => item.Path).Order(StringComparer.Ordinal));

        await reopened.DeleteAsync($"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}");
        Assert.Empty(await reopened.SearchAsync("", "ノンクレジット"));
        await reopened.DeleteAsync("Level1 moved");
        Assert.Empty(await reopened.SearchAsync("", "ZZZ"));

        // (the changes are back where they were for the other tests of the vault)
        await reopened.CopyAsync("Deep/第01話 コピー.mkv", $"{SearchBenchmarkVault.ReZero}/Extras/{SearchBenchmarkVault.ReZeroExtra}");
        await reopened.DeleteAsync("Deep/第01話 コピー.mkv");
        await reopened.DeleteAsync($"{SearchBenchmarkVault.ReZero}/Season 02/S02E27 新作.mp4");
    }

    // ---------------------------------------------------------------- the explorer

    private static void Pump(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(50);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(2);
        }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
    }

    [Fact]
    public void The_explorer_searches_the_5000_files_off_its_thread_and_opens_a_results_folder_with_it_selected()
    {
        var storage = bench.NewStorage();
        VaultStorage.Register(storage);
        var vault = new VaultProfile { Name = "Anime", EncryptedFolder = bench.Location, DrivePath = "/My Drive/CryptDrive/Anime" };
        AppSettings.PathForTesting.Value = Path.Combine(bench.Root, "settings-" + Guid.NewGuid().ToString("N") + ".json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, bench.Key.ToArray(), remember: false);
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
            try
            {
                Wait(window.LoadForTesting());
                var watch = Stopwatch.StartNew();
                Wait(window.SearchForTesting("S02E26"));
                output.WriteLine($"explorer: \"S02E26\" typed to results drawn {watch.Elapsed.TotalMilliseconds:0} ms (of which {VaultExplorerWindow.SearchDelay.TotalMilliseconds:0} ms waiting for typing to pause; vault search to rows drawn {window.LastSearchMillisecondsForTesting:0.0} ms)");
                var paths = window.RowsForTesting.Select(row => row.Path).ToList();
                Assert.Contains(S02E26, paths);
                // (hidden items are off: the one in ".hidden" is not shown)
                Assert.DoesNotContain(paths, path => path.StartsWith(".hidden/", StringComparison.Ordinal));
                Assert.Equal(4, paths.Count);
                var row = window.RowsForTesting.Single(shown => shown.Path == S02E26);
                Assert.EndsWith(@"Season 02", row.FolderTip);
                Assert.Equal(Loc.F("{0} 個の項目", 4), window.NoticeForTesting.Status);

                // Typed again: the second search is warm.
                watch.Restart();
                Wait(window.SearchForTesting("Episode 0"));
                output.WriteLine($"explorer: \"Episode 0\" ({window.RowsForTesting.Count} results) vault search to rows drawn {window.LastSearchMillisecondsForTesting:0.0} ms");
                Assert.True(window.RowsForTesting.Count > 1000);
                Wait(window.SearchForTesting("S02E26"));

                // "ファイルの場所を開く": its folder, with it selected.
                var menu = window.ListMenuForTesting(window.RowsForTesting.Single(shown => shown.Path == S02E26));
                var open = menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => item.Header as string == "ファイルの場所を開く");
                // (right under "開く", below the tiles and their line)
                Assert.Equal(3, menu.Items.IndexOf(open));
                open.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Wait(window.MenuActionForTesting);
                Assert.Equal(new ExplorerLocation(vault.Id, SearchBenchmarkVault.ReZero + "/Season 02"), window.LocationForTesting);
                Assert.Equal("S02E26.mp4", Assert.IsType<ExplorerRow>(window.ListForTesting.SelectedItem).Name);
                Assert.Equal(26, window.RowsForTesting.Count);
                Assert.Null(window.RowsForTesting[0].FolderTip);
                // (no such item on the menu outside search results)
                Assert.DoesNotContain(window.ListMenuForTesting(window.RowsForTesting[0]).Items.OfType<System.Windows.Controls.MenuItem>(), item => item.Header as string == "ファイルの場所を開く");

                // Nothing found; the box emptied shows the folder again at once.
                Wait(window.SearchForTesting("zzz-nothing"));
                Assert.Empty(window.RowsForTesting);
                Assert.Contains(Loc.T("条件に一致する項目はありません。"), window.NoticeForTesting.Notice);
                Wait(window.SearchForTesting(""));
                Assert.Equal(26, window.RowsForTesting.Count);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}
