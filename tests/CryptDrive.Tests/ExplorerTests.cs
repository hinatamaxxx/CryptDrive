#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using CryptDrive.Localization;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// CryptDrive's explorer without its window: a vault used straight through <see cref="NativeVaultFileSystem"/>, uploads
/// and saves to this PC through the transfer queue (as the explorer starts them), and a pane's order and history.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ExplorerTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "explorer-" + Guid.NewGuid().ToString("N"));

    public ExplorerTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    private NativeVaultFileSystem OpenVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        return new NativeVaultFileSystem("vault-id", "Vault", new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")));
    }

    /// <summary>A dispatcher on a thread of its own (the transfer queue reports through one), shut down at the end.</summary>
    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, () => dispatcher!.InvokeShutdown());
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var wait = 0; job.IsActive && wait < 600; wait++) await Task.Delay(50);
        Assert.False(job.IsActive, "the transfer did not end");
        return job;
    }

    [Fact]
    public async Task Folders_are_made_with_their_parents_renamed_moved_and_deleted()
    {
        await using var fileSystem = OpenVault();
        var changed = new List<string>();
        fileSystem.Changed += changed.Add;
        await fileSystem.CreateFolderAsync("a/b/c");
        Assert.Equal(["b"], (await fileSystem.ListAsync("a")).Select(item => item.Name));
        await fileSystem.MoveAsync("a/b", "a/renamed");
        await fileSystem.MoveAsync("a/renamed/c", "c");
        Assert.Equal(["renamed"], (await fileSystem.ListAsync("a")).Select(item => item.Name));
        Assert.True((await fileSystem.FindAsync("c"))!.IsDirectory);
        await fileSystem.DeleteAsync("a");
        Assert.Null(await fileSystem.FindAsync("a"));
        await Assert.ThrowsAsync<FileNotFoundException>(() => fileSystem.DeleteAsync("a"));
        // A folder cannot go into itself.
        await Assert.ThrowsAsync<IOException>(() => fileSystem.MoveAsync("c", "c/inside"));
        Assert.Contains("", changed);
        Assert.Contains("a", changed);
    }

    [Fact]
    public async Task An_upload_makes_its_items_and_saving_them_to_this_pc_gives_the_same_bytes()
    {
        await using var fileSystem = OpenVault();
        var source = Directory.CreateDirectory(Path.Combine(_root, "source", "写真"));
        File.WriteAllText(Path.Combine(source.FullName, "a.txt"), "あいう");
        Directory.CreateDirectory(Path.Combine(source.FullName, "inner"));
        var big = new byte[300_000];
        Random.Shared.NextBytes(big);
        File.WriteAllBytes(Path.Combine(source.FullName, "inner", "big.bin"), big);
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = queue.Upload(fileSystem, [new LocalTransferSource(source.FullName)], "Docs", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: false);
            // The explorer shows what is coming in "Docs" before it is there.
            Assert.Equal([new TransferTarget("Docs/写真", true, 0)], job.Targets);
            Assert.Equal(TransferState.Completed, (await Finished(job)).State);
            Assert.Equal(["a.txt", "inner"], (await fileSystem.ListAsync("Docs/写真")).Select(item => item.Name).Order());
            Assert.Equal(big.Length, (await fileSystem.FindAsync("Docs/写真/inner/big.bin"))!.Size);

            // Saved to this PC (decrypted), next to a folder of the same name: it gets a number, nothing is replaced.
            var target = Directory.CreateDirectory(Path.Combine(_root, "saved"));
            Directory.CreateDirectory(Path.Combine(target.FullName, "写真"));
            var save = queue.SaveToPc(fileSystem, [(await fileSystem.FindAsync("Docs/写真"))!], target.FullName);
            Assert.Equal(TransferKind.Download, save.Kind);
            Assert.Equal(TransferState.Completed, (await Finished(save)).State);
            var copy = Path.Combine(target.FullName, "写真 (2)");
            Assert.Equal("あいう", File.ReadAllText(Path.Combine(copy, "a.txt")));
            Assert.Equal(big, File.ReadAllBytes(Path.Combine(copy, "inner", "big.bin")));
            Assert.Empty(Directory.GetFiles(target.FullName, "*.cryptdrive-partial", SearchOption.AllDirectories));
        }
        finally { stop(); }
    }

    [Fact]
    public async Task Keeping_both_gives_the_upload_a_number()
    {
        await using var fileSystem = OpenVault();
        var file = Path.Combine(_root, "same.txt");
        File.WriteAllText(file, "first");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(file)], "", ExistingFilePolicy.Skip, new HashSet<string>(), false));
            File.WriteAllText(file, "second");
            await Finished(queue.Upload(fileSystem, [new LocalTransferSource(file)], "", ExistingFilePolicy.KeepBoth, new HashSet<string> { "same.txt" }, false));
            Assert.Equal(["same (2).txt", "same.txt"], (await fileSystem.ListAsync("")).Select(item => item.Name).Order());
        }
        finally { stop(); }
    }

    [Fact]
    public void A_pane_lists_folders_first_in_explorers_order_and_remembers_where_it_was()
    {
        var pane = new ExplorerPane(new ExplorerLocation("v", ""));
        var items = new[]
        {
            new VaultFsItem("file10.txt", "file10.txt", false, 10, DateTime.UtcNow),
            new VaultFsItem("file2.txt", "file2.txt", false, 300, DateTime.UtcNow.AddDays(-1)),
            new VaultFsItem("Zeta", "Zeta", true, 0, DateTime.UtcNow),
            new VaultFsItem("alpha", "alpha", true, 0, DateTime.UtcNow)
        };
        Assert.Equal(["alpha", "Zeta", "file2.txt", "file10.txt"], pane.Sorted(items).Select(item => item.Name));
        pane.SortColumn = "Size";
        pane.SortDescending = true;
        Assert.Equal(["alpha", "Zeta", "file2.txt", "file10.txt"], pane.Sorted(items).Select(item => item.Name));
        pane.SortDescending = false;
        Assert.Equal(["file10.txt", "file2.txt"], pane.Sorted(items).Where(item => !item.IsDirectory).Select(item => item.Name));
        pane.Filter = "FILE1";
        Assert.Equal(["file10.txt"], pane.Sorted(items).Select(item => item.Name));

        pane.Go(new ExplorerLocation("v", "alpha"));
        pane.Go(new ExplorerLocation("v", "alpha/beta"));
        Assert.True(pane.GoBack());
        Assert.Equal("alpha", pane.Path);
        Assert.True(pane.GoForward());
        Assert.Equal("alpha/beta", pane.Path);
        pane.Go(new ExplorerLocation("other", ""));
        Assert.Equal("other", pane.FsId);
        Assert.False(pane.GoForward());
        Assert.Equal("", pane.Filter);
    }

    [Fact]
    public void A_name_taken_on_this_pc_gets_a_number()
    {
        File.WriteAllText(Path.Combine(_root, "doc.txt"), "");
        File.WriteAllText(Path.Combine(_root, "doc (2).txt"), "");
        Assert.Equal(Path.Combine(_root, "doc (3).txt"), TransferQueue.FreeLocalName(_root, "doc.txt"));
        Assert.Equal(Path.Combine(_root, "new.txt"), TransferQueue.FreeLocalName(_root, "new.txt"));
    }

    /// <summary>
    /// "エクスプローラーで開く" opens the folder the explorer shows, however deep: the folders on the way that Windows
    /// Explorer has not shown yet (no placeholder on this PC) are asked of the vault one step at a time from the top, as
    /// the provider makes a folder's placeholders. A folder the vault does not have (yet) opens its nearest folder above,
    /// and a vault that does not answer never keeps the button waiting.
    /// </summary>
    [Fact]
    public async Task Opening_in_explorer_makes_the_way_down_to_the_folder_shown()
    {
        var root = Path.Combine(_root, "CryptDrive", "Vault");
        Directory.CreateDirectory(root);
        // The vault's folders, as the provider knows them (each folder's subfolders).
        var vault = new Dictionary<string, string[]>
        {
            [""] = ["仕事", "写真"], ["仕事"] = ["2026"], ["仕事/2026"] = ["資料"], ["仕事/2026/資料"] = [],
        };
        var asked = new List<string>();
        Task Refresh(string directory)
        {
            lock (asked) asked.Add(directory);
            var local = Path.Combine(root, directory.Replace('/', '\\'));
            if (Directory.Exists(local) && vault.TryGetValue(directory, out var children))
                foreach (var child in children) Directory.CreateDirectory(Path.Combine(local, child));
            return Task.CompletedTask;
        }

        // Deep down, never shown in Windows Explorer: made step by step from the top, and opened itself.
        var deep = await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "仕事/2026/資料", Refresh);
        Assert.Equal(Path.Combine(root, "仕事", "2026", "資料"), deep);
        Assert.True(Directory.Exists(deep));
        Assert.Equal(["", "仕事", "仕事/2026"], asked);

        // There already: nothing is asked.
        asked.Clear();
        Assert.Equal(Path.Combine(root, "仕事", "2026"), await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "仕事/2026", Refresh));
        Assert.Empty(asked);
        Assert.Equal(root, await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "", Refresh));

        // Made in CryptDrive's explorer a moment ago and not in the provider's list yet: the nearest folder above.
        Assert.Equal(Path.Combine(root, "仕事", "2026"), await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "仕事/2026/新しいフォルダー", Refresh));
        // Never outside the vault's folder.
        Assert.Equal(root, await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "../仕事", Refresh));

        // A vault that does not answer: what was reached, within the time given.
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var stuck = await VaultExplorerWindow.PrepareExplorerFolderAsync(root, "写真/旅行", directory => directory == "写真" ? Task.Delay(TimeSpan.FromSeconds(30)) : Refresh(directory), TimeSpan.FromMilliseconds(500));
        Assert.Equal(Path.Combine(root, "写真"), stuck);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10));
    }

    // ---------------------------------------------------------------- the window, as Windows 11's File Explorer

    /// <summary>A vault made in a folder of the test, as the explorer sees one in Google Drive, with its Windows Explorer folder (never connected).</summary>
    private (VaultProfile Vault, byte[] Key) DriveVault(string name = "CryptDrive")
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "explorer-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = name, EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/" + name, ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", name) };
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    /// <summary>The test's own settings file, with these settings.</summary>
    private void UseSettings(AppSettings settings)
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        settings.Save();
    }

    private static VaultExplorerWindow NewWindow(string? vaultId = null, Action<TransferJob, Windows.TransferPlaces>? showTransfer = null, Action<ExplorerLocation>? openNewWindow = null)
    {
        // (awaits in the window go on on its thread, as they do while it is shown)
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
            ShowTransfer = showTransfer ?? ((_, _) => { }), ProviderFor = _ => null, OpenSettings = _ => { },
            OpenNewWindow = openNewWindow
        };
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
    }

    /// <summary>Lets the window's thread work until <paramref name="done"/> (or fails after a while).</summary>
    private static void Pump(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
        // (and what it set off: the tree's listings, the states read in the background)
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    private static T? FindVisual<T>(System.Windows.DependencyObject parent, string name) where T : System.Windows.FrameworkElement
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is T found && found.Name == name) return found;
            if (FindVisual<T>(child, name) is { } deeper) return deeper;
        }
        return null;
    }

    /// <summary>The window laid out at its first size, as if shown (its list's items get their containers), without showing it.</summary>
    private static void Layout(VaultExplorerWindow window)
    {
        var content = (System.Windows.FrameworkElement)window.Content;
        content.Measure(new System.Windows.Size(VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
        content.Arrange(new System.Windows.Rect(0, 0, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
        content.UpdateLayout();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>
    /// The details' columns have Windows' narrowest widths (名前 140 DIP, 164 with the item check boxes; 状態 56; 更新日時
    /// 100; 種類 80; サイズ 75): dragged narrower, a column stops there and never goes out of sight. The columns cannot be
    /// dragged into another order (GridView's reordering drew a blue line over the headers' parting lines), the headers
    /// and their edges are never focused, and a press on the header row never starts the blue selection rectangle.
    /// </summary>
    [Fact]
    public void The_columns_keep_windows_narrowest_widths_and_are_never_reordered_nor_focused()
    {
        var column = new ExplorerColumn { MinWidth = 140, Width = 380 };
        column.Width = 12;
        Assert.Equal(140, column.Width);
        column.Width = 200;
        Assert.Equal(200, column.Width);
        column.MinWidth = 250;
        Assert.Equal(250, column.Width);
        Assert.True(double.IsNaN(ExplorerColumn.Clamp(double.NaN, 100)));

        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                var view = Assert.IsType<System.Windows.Controls.GridView>(window.ListForTesting.View);
                Assert.False(view.AllowsColumnReorder);
                var columns = view.Columns.Cast<ExplorerColumn>().ToList();
                var headers = columns.Select(item => (System.Windows.Controls.GridViewColumnHeader)item.Header).ToList();
                Assert.Equal(["Name", "Status", "Modified", "Type", "Size"], headers.Select(header => (string)header.Tag));
                Assert.Equal([140.0, 56, 100, 80, 75], columns.Select(item => item.MinWidth));
                foreach (var (item, header) in columns.Zip(headers))
                {
                    Assert.False(header.Focusable);
                    Assert.Null(header.FocusVisualStyle);
                    item.Width = 1;
                    Assert.Equal(item.MinWidth, item.Width);
                }
                Assert.Contains(view.ColumnHeaderContainerStyle.Setters.OfType<System.Windows.Setter>(), setter => setter.Property == System.Windows.UIElement.FocusableProperty && Equals(setter.Value, false));
                Assert.True(VaultExplorerWindow.StartsNoBand(new System.Windows.Controls.GridViewHeaderRowPresenter()));
                Assert.True(VaultExplorerWindow.StartsNoBand(new System.Windows.Controls.Primitives.Thumb()));
                Assert.False(VaultExplorerWindow.StartsNoBand(new System.Windows.Controls.Border()));

                // With the item check boxes, "名前" keeps room for them.
                window.SetViewForTesting(settings => settings with { ExplorerItemCheckBoxes = true });
                view = Assert.IsType<System.Windows.Controls.GridView>(window.ListForTesting.View);
                Assert.Equal(VaultExplorerWindow.NameMinWidth(checkBoxes: true), ((ExplorerColumn)view.Columns[0]).MinWidth);
                Assert.False(view.AllowsColumnReorder);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The tabs share the title bar between 100 and 240 DIP each, and never reach "+", the strip that drags the window or
    /// the caption buttons: more than fit at 100 DIP scroll sideways between two small arrows.
    /// </summary>
    [Fact]
    public void The_tabs_keep_a_narrowest_width_and_scroll_rather_than_cover_the_buttons()
    {
        var room = VaultExplorerWindow.DefaultWidth - 8 - 36 - 48 - 46 * 3;
        Assert.Equal((VaultExplorerWindow.MaxTabWidth, false), (VaultExplorerWindow.TabLayout(VaultExplorerWindow.DefaultWidth, 2).TabWidth, VaultExplorerWindow.TabLayout(VaultExplorerWindow.DefaultWidth, 2).Overflow));
        var many = VaultExplorerWindow.TabLayout(VaultExplorerWindow.DefaultWidth, 30);
        Assert.Equal(VaultExplorerWindow.MinTabWidth, many.TabWidth);
        Assert.True(many.Overflow);
        Assert.True(many.Viewport + 2 * VaultExplorerWindow.TabArrowWidth <= room + 0.01);
        foreach (var count in Enumerable.Range(1, 40))
        foreach (var width in new[] { 640.0, 900, 1120, 1920 })
        {
            var (tab, overflow, viewport) = VaultExplorerWindow.TabLayout(width, count);
            Assert.InRange(tab, VaultExplorerWindow.MinTabWidth, VaultExplorerWindow.MaxTabWidth);
            // (what the strip shows, with its arrows, always leaves "+", the drag strip and the caption buttons their room)
            Assert.True(viewport + (overflow ? 2 * VaultExplorerWindow.TabArrowWidth : 0) <= Math.Max(VaultExplorerWindow.MinTabWidth + 2 + 2 * VaultExplorerWindow.TabArrowWidth, width - 8 - 36 - 48 - 46 * 3) + 0.01, $"{count} tabs in {width}");
        }

        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                // (the first one turns the empty tab to the vault; each other opens a tab)
                for (var index = 0; index < 15; index++) window.OpenLocation("v", "folder " + index);
                Assert.Equal(15, window.PanesForTesting.Count);
                Assert.All(window.TabHeadersForTesting, header => Assert.True(header.Width >= VaultExplorerWindow.MinTabWidth));
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The folders' pane works as Windows 11's: nothing opens by itself (the vault stays closed while a folder deep in it is
    /// shown, and the vault is marked as the deepest node in sight); a node the user opens marks the folder shown inside it
    /// once its folders are listed; the nodes the user opened stay open when the tree is built again, and only those. The
    /// address bar shows the folder's real place in Windows, and a place typed or pasted there (quoted, too) goes to it.
    /// </summary>
    [Fact]
    public async Task The_folders_pane_opens_only_what_the_user_opens_and_marks_the_deepest_folder_in_sight()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("Season 01");
            open.CreateDirectory("Season 01/Disc 1");
            open.CreateDirectory("Other");
            await open.WriteAsync("Other/clip.mp4", new MemoryStream(new byte[100]));
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                var top = new ExplorerLocation(vault.Id, "");
                var season = new ExplorerLocation(vault.Id, "Season 01");
                var disc = new ExplorerLocation(vault.Id, "Season 01/Disc 1");
                Wait(window.LoadForTesting());
                Assert.False(window.TreeExpandedForTesting(top));
                Assert.Equal(top, window.TreeSelectedForTesting);

                // Deep down, from the list: the tree stays as it is, the vault marked.
                Wait(window.NavigateForTesting(disc));
                Assert.False(window.TreeExpandedForTesting(top));
                Assert.Equal(top, window.TreeSelectedForTesting);
                Assert.Equal(Path.Combine(vault.SyncFolder, "Season 01", "Disc 1"), window.AddressTextForTesting);

                // The user opens the vault: the mark goes down as far as the tree is open ("Season 01", itself closed).
                Wait(window.ExpandInTreeForTesting(top));
                Pump(() => window.TreeSelectedForTesting == season, "the mark on Season 01");
                Assert.False(window.TreeExpandedForTesting(season));
                Wait(window.ExpandInTreeForTesting(season));
                Pump(() => window.TreeSelectedForTesting == disc, "the mark on Disc 1");
                Assert.False(window.TreeExpandedForTesting(new ExplorerLocation(vault.Id, "Other")));

                // Elsewhere, typed as Windows Explorer's address bar takes it (the real place, quoted).
                Wait(window.GoToTypedForTesting($"\"{Path.Combine(vault.SyncFolder, "Other")}\""));
                Assert.Equal(new ExplorerLocation(vault.Id, "Other"), window.LocationForTesting);
                Assert.Equal(new ExplorerLocation(vault.Id, "Other"), window.TreeSelectedForTesting);
                // A file's place: its folder, with the file selected.
                Wait(window.GoToTypedForTesting(Path.Combine(vault.SyncFolder, "Other", "clip.mp4")));
                Assert.Equal(new ExplorerLocation(vault.Id, "Other"), window.LocationForTesting);
                Assert.Equal("Other/clip.mp4", Assert.IsType<ExplorerRow>(window.ListForTesting.SelectedItem).Path);
                Assert.Equal(Path.Combine(vault.SyncFolder, "Other", "clip.mp4"), window.PathsTextForTesting);

                // Built again (the vaults changed): what the user opened is open again, nothing more.
                window.ApplySettings();
                Pump(() => window.TreeExpandedForTesting(season) == true, "Season 01 opened again");
                Assert.True(window.TreeExpandedForTesting(top));
                Assert.False(window.TreeExpandedForTesting(new ExplorerLocation(vault.Id, "Other")));
                Pump(() => window.TreeSelectedForTesting == new ExplorerLocation(vault.Id, "Other"), "the mark on Other");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// Re-expanding a collapsed ancestor in the folders' pane always moves the selection back down to the shown
    /// subfolder (1-level and 2-level), and collapsing/expanding via Left/Right keys never navigates away from it.
    /// </summary>
    [Fact]
    public void Reexpanding_a_collapsed_tree_node_restores_selection_and_arrow_expand_collapse_stays_in_place()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("Season 01");
            open.CreateDirectory("Season 01/Disc 1");
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                var top = new ExplorerLocation(vault.Id, "");
                var season = new ExplorerLocation(vault.Id, "Season 01");
                var disc = new ExplorerLocation(vault.Id, "Season 01/Disc 1");
                Wait(window.LoadForTesting());
                Layout(window);
                var tree = window.TreeForTesting;
                System.Windows.Controls.TreeViewItem Node(ExplorerLocation location) =>
                    WindowItems(tree).Single(item => item.Tag is not null && item.Tag.GetType().GetProperty("Location")!.GetValue(item.Tag) is ExplorerLocation at && at == location);

                // 1-level subfolder: expand -> collapse -> re-expand -> re-collapse -> 3rd expand on vault root.
                Wait(window.NavigateForTesting(season));
                Wait(window.ExpandInTreeForTesting(top));
                Pump(() => window.TreeSelectedForTesting == season, "1st expand selects Season 01");
                var topNode = Node(top);
                var seasonNode = Node(season);
                Assert.True(seasonNode.IsSelected);
                Assert.False(topNode.IsSelected);

                for (var round = 0; round < 2; round++)
                {
                    topNode.IsExpanded = false;
                    Assert.Equal(top, window.TreeSelectedForTesting);
                    Assert.True(topNode.IsSelected);
                    Assert.False(seasonNode.IsSelected);

                    Wait(window.ExpandInTreeForTesting(top));
                    Assert.Equal(season, window.TreeSelectedForTesting);
                    Assert.True(seasonNode.IsSelected);
                    Assert.False(topNode.IsSelected);
                }

                // 2-level subfolder: repeat collapse/re-expand on both vault root and intermediate folder.
                Wait(window.NavigateForTesting(disc));
                Wait(window.ExpandInTreeForTesting(season));
                Pump(() => window.TreeSelectedForTesting == disc, "1st expand selects Disc 1");
                var discNode = Node(disc);
                Assert.True(discNode.IsSelected);

                for (var round = 0; round < 2; round++)
                {
                    topNode.IsExpanded = false;
                    Assert.Equal(top, window.TreeSelectedForTesting);
                    Assert.True(topNode.IsSelected);
                    Assert.False(discNode.IsSelected);

                    Wait(window.ExpandInTreeForTesting(top));
                    Assert.Equal(disc, window.TreeSelectedForTesting);
                    Assert.True(discNode.IsSelected);
                    Assert.False(topNode.IsSelected);

                    seasonNode.IsExpanded = false;
                    Assert.Equal(season, window.TreeSelectedForTesting);
                    Assert.True(seasonNode.IsSelected);
                    Assert.False(discNode.IsSelected);

                    Wait(window.ExpandInTreeForTesting(season));
                    Assert.Equal(disc, window.TreeSelectedForTesting);
                    Assert.True(discNode.IsSelected);
                    Assert.False(seasonNode.IsSelected);
                }

                // Keyboard Right/Left expand & collapse on a collapsed ancestor must not trigger NavigateAsync.
                using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("tree-key-test"));
                void SendKey(System.Windows.RoutedEvent routedEvent, System.Windows.Input.Key key) =>
                    tree.RaiseEvent(new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routedEvent });

                seasonNode.IsExpanded = false;
                topNode.IsExpanded = false;
                Assert.Equal(top, window.TreeSelectedForTesting);

                // Key.Right expands top: selection moves to Season 01 (deepest visible), location stays Disc 1.
                SendKey(System.Windows.UIElement.PreviewKeyDownEvent, System.Windows.Input.Key.Right);
                topNode.IsExpanded = true;
                SendKey(System.Windows.UIElement.KeyUpEvent, System.Windows.Input.Key.Right);
                Pump(() => window.TreeSelectedForTesting == season, "Right key expands top and selects Season 01");
                Assert.Equal(disc, window.LocationForTesting);

                // Key.Left collapses top: selection moves back to top, location still stays Disc 1.
                SendKey(System.Windows.UIElement.PreviewKeyDownEvent, System.Windows.Input.Key.Left);
                topNode.IsExpanded = false;
                SendKey(System.Windows.UIElement.KeyUpEvent, System.Windows.Input.Key.Left);
                Pump(() => window.TreeSelectedForTesting == top, "Left key collapses top and selects top");
                Assert.Equal(disc, window.LocationForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// The address bar and "パスをコピー" give the real place in Windows (the vault's Windows Explorer folder), as Windows
    /// Explorer does; a typed or pasted place in Windows (quoted, with %VARIABLES%, in any case) goes to that vault's
    /// folder, and "保管庫名\フォルダー" and a folder of the vault shown still do.
    /// </summary>
    [Fact]
    public void Addresses_are_the_real_places_in_windows_and_typed_ones_are_found()
    {
        var vault = new VaultProfile { Id = "v1", Name = "CryptDrive", ExplorerSync = true, SyncFolder = @"C:\Users\someone\CryptDrive\CryptDrive" };
        var photos = new VaultProfile { Id = "v2", Name = "写真", ExplorerSync = true, SyncFolder = @"C:\Users\someone\CryptDrive\写真\" };
        var bare = new VaultProfile { Id = "v3", Name = "Local" };
        VaultProfile[] vaults = [vault, photos, bare];
        Assert.Equal(@"C:\Users\someone\CryptDrive\CryptDrive\Season 01\file.mp4", VaultExplorerWindow.RealPath(vault, "Season 01/file.mp4"));
        Assert.Equal(@"C:\Users\someone\CryptDrive\CryptDrive", VaultExplorerWindow.RealPath(vault, ""));
        Assert.Equal(@"C:\Users\someone\CryptDrive\写真", VaultExplorerWindow.RealPath(photos, ""));
        Assert.Equal(@"Local\a\b", VaultExplorerWindow.RealPath(bare, "a/b"));

        Assert.Equal(new ExplorerLocation("v1", "Season 01/Disc 1"), VaultExplorerWindow.ResolveTypedPath(vaults, @"""c:\users\SOMEONE\CryptDrive\CryptDrive\Season 01\Disc 1\""", "v3"));
        Assert.Equal(new ExplorerLocation("v2", ""), VaultExplorerWindow.ResolveTypedPath(vaults, @"C:\Users\someone\CryptDrive\写真", "v1"));
        Assert.Null(VaultExplorerWindow.ResolveTypedPath(vaults, @"C:\Windows\System32", "v1"));
        Assert.Null(VaultExplorerWindow.ResolveTypedPath(vaults, @"C:\Users\someone\CryptDrive\CryptDrive2\x", "v1"));
        Assert.Equal(new ExplorerLocation("v2", "2024/夏"), VaultExplorerWindow.ResolveTypedPath(vaults, @"写真\2024\夏", "v1"));
        Assert.Equal(new ExplorerLocation("v1", "Season 01"), VaultExplorerWindow.ResolveTypedPath(vaults, "Season 01", "v1"));
        Assert.Null(VaultExplorerWindow.ResolveTypedPath(vaults, " \"\" ", "v1"));
        Environment.SetEnvironmentVariable("CRYPTDRIVE_TEST_PLACES", @"C:\Users\someone\CryptDrive");
        Assert.Equal(new ExplorerLocation("v1", "a"), VaultExplorerWindow.ResolveTypedPath(vaults, @"%CRYPTDRIVE_TEST_PLACES%\CryptDrive\a", "v3"));
    }

    /// <summary>
    /// "表示 ▾" switches the list between Windows 11's views (the details' columns, icons that wrap, "一覧" in columns),
    /// keeps the choice for the next start, and its "表示 ›" toggles show the files' extensions or not (folders, and
    /// names that are all extension, keep their names) and list the hidden items (".name") or not.
    /// </summary>
    [Fact]
    public void The_view_menu_switches_views_keeps_them_and_hides_extensions_and_hidden_items()
    {
        Assert.Equal("movie", ExplorerRow.DisplayNameOf("movie.mp4", isDirectory: false, showExtension: false));
        Assert.Equal("movie.mp4", ExplorerRow.DisplayNameOf("movie.mp4", isDirectory: false, showExtension: true));
        Assert.Equal("v1.2", ExplorerRow.DisplayNameOf("v1.2", isDirectory: true, showExtension: false));
        Assert.Equal(".env", ExplorerRow.DisplayNameOf(".env", isDirectory: false, showExtension: false));
        Assert.Equal("Details", VaultExplorerWindow.NormalizeView("Thumbnails"));
        Assert.Equal("Tiles", VaultExplorerWindow.NormalizeView("Tiles"));

        UseSettings(new AppSettings { ExplorerViewMode = "LargeIcons" });
        // (the defaults, as Windows': extensions shown, hidden items not, no check boxes, the details)
        Assert.Equal(("Details", true, false, false), (new AppSettings().ExplorerViewMode, new AppSettings().ExplorerFileExtensions, new AppSettings().ExplorerHiddenItems, new AppSettings().ExplorerItemCheckBoxes));
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                var list = window.ListForTesting;
                Assert.Equal("LargeIcons", window.ViewModeForTesting);
                Assert.Null(list.View);
                Assert.NotNull(list.ItemTemplate);
                Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled, System.Windows.Controls.ScrollViewer.GetHorizontalScrollBarVisibility(list));
                window.ShowItemsForTesting(
                [
                    new VaultFsItem("Docs", "Docs", true, 0, DateTime.UtcNow), new VaultFsItem(".config", ".config", true, 0, DateTime.UtcNow),
                    new VaultFsItem("movie.mp4", "movie.mp4", false, 10, DateTime.UtcNow), new VaultFsItem(".hidden.txt", ".hidden.txt", false, 1, DateTime.UtcNow)
                ]);
                Assert.Equal(["Docs", "movie.mp4"], window.RowsForTesting.Select(row => row.DisplayName));

                window.SetViewForTesting(settings => settings with { ExplorerFileExtensions = false, ExplorerHiddenItems = true });
                Assert.Equal([".config", "Docs", ".hidden", "movie"], window.RowsForTesting.Select(row => row.DisplayName));
                // (the real names stay: renaming starts from them)
                Assert.Equal([".config", "Docs", ".hidden.txt", "movie.mp4"], window.RowsForTesting.Select(row => row.Name));

                window.SetViewForTesting(settings => settings with { ExplorerViewMode = "List" });
                Assert.Null(list.View);
                Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled, System.Windows.Controls.ScrollViewer.GetVerticalScrollBarVisibility(list));
                foreach (var (mode, _) in VaultExplorerWindow.ViewModes)
                {
                    window.SetViewForTesting(settings => settings with { ExplorerViewMode = mode });
                    Assert.Equal(mode, window.ViewModeForTesting);
                    Assert.Equal(mode == "Details", list.View is System.Windows.Controls.GridView);
                    Layout(window);
                }
                var saved = AppSettings.Load();
                Assert.Equal(("Tiles", false, true), (saved.ExplorerViewMode, saved.ExplorerFileExtensions, saved.ExplorerHiddenItems));
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// With "項目チェック ボックス", each item has a check box (and the details' header one for all): ticking an item's box
    /// selects it and keeps the others selected, no Ctrl needed, as in Windows 11; the header's box selects all, and shows
    /// a dash while only some are selected. The icon views have the box too.
    /// </summary>
    [Fact]
    public void An_items_check_box_selects_it_and_keeps_the_others_selected()
    {
        UseSettings(new AppSettings { ExplorerItemCheckBoxes = true });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                window.ShowItemsForTesting(new[] { "a.txt", "b.txt", "c.txt" }.Select(name => new VaultFsItem(name, name, false, 1, DateTime.UtcNow)));
                Layout(window);
                var list = window.ListForTesting;
                var rows = window.RowsForTesting;
                list.SelectedItem = rows[0];
                var container = Assert.IsType<System.Windows.Controls.ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(rows[2]));
                var box = Assert.IsType<System.Windows.Controls.CheckBox>(FindVisual<System.Windows.Controls.CheckBox>(container, "Check"));
                box.IsChecked = true;
                Assert.Equal(["a.txt", "c.txt"], list.SelectedItems.Cast<ExplorerRow>().Select(row => row.Name).Order());
                Assert.Null(window.SelectAllForTesting!.IsChecked);
                box.IsChecked = false;
                Assert.Equal(["a.txt"], list.SelectedItems.Cast<ExplorerRow>().Select(row => row.Name));

                window.SelectAllForTesting!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal(3, list.SelectedItems.Count);
                Assert.True(window.SelectAllForTesting!.IsChecked);
                window.SelectAllForTesting!.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Empty(list.SelectedItems);

                window.SetViewForTesting(settings => settings with { ExplorerViewMode = "LargeIcons" });
                Layout(window);
                container = Assert.IsType<System.Windows.Controls.ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(window.RowsForTesting[1]));
                Assert.NotNull(FindVisual<System.Windows.Controls.CheckBox>(container, "Check"));
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The "状態" of an item, as Windows 11's File Explorer reads it from its place in the vault's Windows Explorer folder:
    /// online only (no placeholder, or one whose data is fetched when read, or a folder not pinned), on this PC, kept on
    /// this PC (pinned), or being uploaded; nothing for a vault not shown in Windows Explorer.
    /// </summary>
    [Fact]
    public void The_state_icons_say_whether_items_are_on_this_pc()
    {
        Assert.Equal(LocalState.None, ExplorerRow.ReadLocalState(null, isDirectory: false));
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.ReadLocalState(Path.Combine(_root, "nothing.mp4"), isDirectory: false));
        var file = Path.Combine(_root, "here.txt");
        File.WriteAllText(file, "here");
        Assert.Equal(LocalState.Available, ExplorerRow.ReadLocalState(file, isDirectory: false));
        File.SetAttributes(file, FileAttributes.Offline);
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.ReadLocalState(file, isDirectory: false));
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.ReadLocalState(_root, isDirectory: true));
        const FileAttributes pinned = (FileAttributes)0x00080000, unpinned = (FileAttributes)0x00100000, recall = (FileAttributes)0x00400000;
        Assert.Equal(LocalState.AlwaysAvailable, ExplorerRow.StateOf(pinned | FileAttributes.Archive, isDirectory: false));
        Assert.Equal(LocalState.AlwaysAvailable, ExplorerRow.StateOf(pinned | FileAttributes.Directory, isDirectory: true));
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.StateOf(pinned | recall, isDirectory: false));
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.StateOf(recall | unpinned, isDirectory: false));
        Assert.Equal(LocalState.Available, ExplorerRow.StateOf(unpinned | FileAttributes.Archive, isDirectory: false));
        Assert.Equal(LocalState.OnlineOnly, ExplorerRow.StateOf(FileAttributes.Directory, isDirectory: true));

        var ghost = new ExplorerRow(new VaultFsItem("up.bin", "up.bin", false, 1, DateTime.MinValue), isGhost: true);
        Assert.Equal(LocalState.Uploading, ghost.LocalState);
        Assert.Equal(ExplorerRow.LocalStateText(LocalState.Uploading), ghost.LocalStateTip);
        Assert.Null(ExplorerRow.LocalStateText(LocalState.None));
        Assert.All(new[] { LocalState.OnlineOnly, LocalState.Available, LocalState.AlwaysAvailable }, state => Assert.False(string.IsNullOrEmpty(ExplorerRow.LocalStateText(state))));
    }

    /// <summary>
    /// Every file opened in the explorer (a double click, Enter, "開く"), videos included, opens in Windows' program for it,
    /// as Windows Explorer opens it: the right click's first item is a bold "開く" alone (CryptDrive's player is not offered
    /// for now). A vault not connected to Windows Explorer opens a decrypted read-only copy, removed when the explorer
    /// closes. Meanwhile the rows show whether they are on this PC.
    /// </summary>
    [Fact]
    public async Task Every_file_opens_in_windows_program_for_it_and_the_menu_has_one_open()
    {
        var (vault, key) = DriveVault();
        var video = System.Security.Cryptography.RandomNumberGenerator.GetBytes(70_000);
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("動画");
            await open.WriteAsync("動画/clip.mp4", new MemoryStream(video));
            await open.WriteAsync("動画/memo.txt", new MemoryStream(new byte[10]));
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            var started = new List<string>();
            window.StartFile = started.Add;
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "動画")));
                ExplorerRow Clip() => window.RowsForTesting.Single(row => row.Name == "clip.mp4");
                Pump(() => Clip().LocalState == LocalState.OnlineOnly, "the clip online only");

                // The menu, as Windows 11 24H2's: the tiles 切り取り / コピー / 名前の変更 / 削除 at the top, then one "開く"
                // (normal weight, the item's own icon, Enter), for a video as for any file; "パスのコピー" (Ctrl+Shift+C); "PCへ保存…".
                var menu = window.ListMenuForTesting(Clip());
                Assert.Equal(VaultExplorerWindow.ListMenuMinWidth, menu.MinWidth);
                Assert.Equal(["切り取り", "コピー", "名前の変更", "削除"], VaultExplorerWindow.CommandTilesForTesting(menu).Select(tile => (string)tile.Tag));
                Assert.Equal(["切り取り (Ctrl+X)", "コピー (Ctrl+C)", "名前の変更 (F2)", "削除 (Delete)"], VaultExplorerWindow.CommandTilesForTesting(menu).Select(tile => (string)tile.ToolTip));
                // The tiles, their glyphs and their words in the menu's own foreground (light on the dark menu), never a
                // button style's (UI spec 19.6).
                var menuForeground = ((System.Windows.Media.SolidColorBrush)menu.Resources["CryptDriveMenuForeground"]).Color;
                foreach (var tile in VaultExplorerWindow.CommandTilesForTesting(menu))
                {
                    Assert.Equal(menuForeground, ((System.Windows.Media.SolidColorBrush)tile.Foreground).Color);
                    foreach (var text in ((System.Windows.Controls.StackPanel)tile.Content).Children.OfType<System.Windows.Controls.TextBlock>().Skip(1))
                        Assert.Equal(menuForeground, ((System.Windows.Media.SolidColorBrush)text.Foreground).Color);
                }
                Assert.IsType<System.Windows.Controls.Separator>(menu.Items[1]);
                var first = Assert.IsType<System.Windows.Controls.MenuItem>(menu.Items[2]);
                Assert.Equal("開く", first.Header);
                Assert.Equal(System.Windows.FontWeights.Normal, first.FontWeight);
                Assert.Equal("Enter", first.InputGestureText);
                Assert.IsType<System.Windows.Controls.Image>(first.Icon);
                var headers = menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header as string).ToList();
                Assert.Equal([null, "開く", "パスのコピー", "PCへ保存…"], headers);
                Assert.Equal("Ctrl+Shift+C", menu.Items.OfType<System.Windows.Controls.MenuItem>().Single(item => item.Header as string == "パスのコピー").InputGestureText);
                Assert.DoesNotContain("パスをコピー", headers);
                Assert.DoesNotContain("開く（ストリーミング再生）", headers);
                Assert.DoesNotContain("既定のアプリで開く", headers);
                Assert.Single(headers, header => header == "開く");

                // Opened (not connected to Windows Explorer here): the decrypted read-only copy, in Windows' program.
                Wait(window.OpenForTesting(Clip()));
                var file = Assert.Single(started);
                Assert.Equal("clip.mp4", Path.GetFileName(file));
                Assert.Equal(video, File.ReadAllBytes(file));
                Assert.True(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly));

                // A file put in the vault's Windows Explorer folder is on this PC.
                Directory.CreateDirectory(Path.Combine(vault.SyncFolder, "動画"));
                File.WriteAllBytes(Path.Combine(vault.SyncFolder, "動画", "memo.txt"), new byte[10]);
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "動画")));
                Pump(() => window.RowsForTesting.Single(row => row.Name == "memo.txt").LocalState == LocalState.Available, "the memo on this PC");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// A folder gone back to (or opened again) is drawn at once from what was listed of it, without "読み込んでいます…",
    /// and listed again behind it; a folder changed here is forgotten at once. The tree's background checks keep what
    /// they listed too, so opening a node or going into its folder needs no second listing.
    /// </summary>
    [Fact]
    public async Task A_folder_seen_before_is_drawn_at_once_and_listed_again_behind_it()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("A");
            open.CreateDirectory("B");
            await open.WriteAsync("A/a.txt", new MemoryStream(new byte[3]));
            await open.WriteAsync("B/b.txt", new MemoryStream(new byte[3]));
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                var a = new ExplorerLocation(vault.Id, "A");
                var b = new ExplorerLocation(vault.Id, "B");
                Wait(window.LoadForTesting());
                Wait(window.NavigateForTesting(a));
                Assert.Equal(["a.txt"], window.ListingForTesting(a)!.Select(item => item.Name));
                Wait(window.NavigateForTesting(b));

                // Back to "A": its rows are there before anything is listed (no spinner), then listed again.
                var going = window.NavigateForTesting(a);
                Assert.Equal(["a.txt"], window.RowsForTesting.Select(row => row.Name));
                Assert.False(window.ShowsLoadingForTesting);
                Wait(going);
                Assert.Equal(["a.txt"], window.RowsForTesting.Select(row => row.Name));

                // A folder not seen yet shows the spinner, never the folder the pane was on.
                var top = new ExplorerLocation(vault.Id, "");
                Wait(window.NavigateForTesting(top));
                var c = new ExplorerLocation(vault.Id, "C-none");
                var missing = window.NavigateForTesting(c);
                Assert.Empty(window.RowsForTesting);
                Wait(missing);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// Cut and pasted (or copied and pasted) inside a vault, the items move (or are copied) in the transfer window, as
    /// Windows Explorer's: a job of its own ("移動" / "コピー") shown at once with the folders it goes from and to, one item
    /// after the other, without waiting behind the uploads.
    /// </summary>
    [Fact]
    public async Task Moves_and_copies_inside_a_vault_run_in_the_transfer_window()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("from");
            open.CreateDirectory("to");
            await open.WriteAsync("from/1.txt", new MemoryStream(new byte[3]));
            await open.WriteAsync("from/2.txt", new MemoryStream(new byte[5]));
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var shown = new List<(TransferJob Job, Windows.TransferPlaces Places)>();
            var window = NewWindow(vault.Id, showTransfer: (job, places) => shown.Add((job, places)));
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "from")));
                window.SelectForTesting(window.RowsForTesting);
                window.CutForTesting();
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "to")));
                var paste = window.PasteForTesting();
                Pump(() => paste.IsCompleted, "the paste");
                var move = Assert.IsType<TransferJob>(paste.Result);
                Assert.Equal(TransferKind.Move, move.Kind);
                Assert.False(move.Queued);
                var (job, places) = Assert.Single(shown);
                Assert.Same(move, job);
                Assert.Equal("from", Windows.TransferSection.PlaceName(places.Source));
                Assert.Equal("to", Windows.TransferSection.PlaceName(places.Target));
                Pump(() => move.Finished.IsCompleted, "the move");
                Assert.Equal(TransferState.Completed, move.State);
                Assert.Equal((2, 2), (move.Progress!.ItemsDone, move.Progress.ItemsTotal));
                Pump(() => window.RowsForTesting.Count == 2, "the moved rows");
                Assert.Equal(["1.txt", "2.txt"], window.RowsForTesting.Select(row => row.Name));
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
        using var check = new NativeVault(vault.EncryptedFolder, key);
        Assert.Empty(check.List("from"));
        Assert.Equal(["1.txt", "2.txt"], check.List("to").Select(entry => entry.Name).Order());
    }

    // ---------------------------------------------------------------- the folders' pane, the views, the selection

    /// <summary>
    /// A node of the folders' pane has its own row (apart from the nodes inside it): only the folder selected and the
    /// folder pointed at are lit, never the nodes above or inside them; the "›" has its own fixed place, hidden only for a
    /// node with nothing to open, and "⌄" while it is open; the pane never scrolls sideways (long names end in "…"). A
    /// right click opens "新しいタブで開く" and "新しいウィンドウで開く" without going anywhere; Ctrl+N opens a new window too.
    /// </summary>
    [Fact]
    public async Task The_folders_pane_lights_only_its_rows_never_scrolls_sideways_and_opens_new_windows()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("Season 01");
            open.CreateDirectory("Season 01/Disc 1 with a name far too long to be shown whole in the folders pane of the window");
            open.CreateDirectory("Other");
        }
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var opened = new List<ExplorerLocation>();
            var window = NewWindow(vault.Id, openNewWindow: opened.Add);
            try
            {
                var top = new ExplorerLocation(vault.Id, "");
                var season = new ExplorerLocation(vault.Id, "Season 01");
                Wait(window.LoadForTesting());
                var tree = window.TreeForTesting;
                Assert.Equal(System.Windows.Controls.ScrollBarVisibility.Disabled, System.Windows.Controls.ScrollViewer.GetHorizontalScrollBarVisibility(tree));
                Pump(() => window.TreeChevronForTesting(top) == true, "the vault's ›");
                Wait(window.ExpandInTreeForTesting(top));
                Wait(window.ExpandInTreeForTesting(season));
                Wait(window.NavigateForTesting(season));
                Pump(() => window.TreeSelectedForTesting == season, "the mark on Season 01");
                Layout(window);

                System.Windows.Controls.TreeViewItem Node(ExplorerLocation location) =>
                    WindowItems(tree).Single(item => item.Tag is not null && item.Tag.GetType().GetProperty("Location")!.GetValue(item.Tag) is ExplorerLocation at && at == location);
                System.Windows.Controls.Border Row(System.Windows.Controls.TreeViewItem item) => (System.Windows.Controls.Border)item.Template.FindName("HeaderRow", item);
                var vaultNode = Node(top);
                var seasonNode = Node(season);
                var disc = seasonNode.Items.OfType<System.Windows.Controls.TreeViewItem>().Single();

                // Selected: its row alone is lit (with the pill); the vault above it and the folder inside it are not.
                // (the theme's brushes come with the window on the screen: given here, as the theme gives them)
                window.Resources["SubtleFillColorSecondaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x09, 0, 0, 0));
                window.Resources["SubtleFillColorTertiaryBrush"] = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(0x06, 0, 0, 0));
                static bool Lit(System.Windows.Media.Brush brush) => brush is System.Windows.Media.SolidColorBrush { Color.A: > 0 };
                Assert.True(Lit(Row(seasonNode).Background));
                Assert.Equal(System.Windows.Visibility.Visible, ((System.Windows.FrameworkElement)seasonNode.Template.FindName("Pill", seasonNode)).Visibility);
                Assert.False(Lit(Row(vaultNode).Background));
                Assert.False(Lit(Row(disc).Background));
                // (the row of a node holds its own header only: the nodes inside it are below the row, not in it)
                Assert.True(Row(vaultNode).ActualHeight <= 31, $"the vault's row is {Row(vaultNode).ActualHeight} high");

                // The "›" has its place; "⌄" while open; hidden only with nothing inside.
                var expander = (System.Windows.Controls.Primitives.ToggleButton)vaultNode.Template.FindName("Expander", vaultNode);
                Assert.Equal(System.Windows.Visibility.Visible, expander.Visibility);
                Assert.True(expander.IsChecked);
                Assert.Equal(System.Windows.Visibility.Hidden, ((System.Windows.Controls.Primitives.ToggleButton)disc.Template.FindName("Expander", disc)).Visibility);

                // A long name ends in "…" inside the pane: nothing reaches past the pane's width.
                var discRow = Row(disc);
                var right = discRow.TranslatePoint(new System.Windows.Point(discRow.ActualWidth, 0), tree).X;
                Assert.True(right <= tree.ActualWidth + 0.5, $"the row reaches {right} in a pane {tree.ActualWidth} wide");

                // The list and the folders' pane hold a (placeholder) menu from the start: WPF opens a menu only for an
                // element that has one when the right click comes, before ContextMenuOpening builds the real one, so
                // without it the first right click in a new window opened nothing (found on screen, live E2E).
                Assert.NotNull(System.Windows.Controls.ContextMenuService.GetContextMenu(window.ListForTesting));
                Assert.NotNull(System.Windows.Controls.ContextMenuService.GetContextMenu(window.TreeForTesting));

                // The right click's menu: new tab, new window; the folder shown stays.
                var menu = window.TreeMenuForTesting(new ExplorerLocation(vault.Id, "Other"))!;
                Assert.Equal(["新しいタブで開く", "新しいウィンドウで開く"], menu.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => (string)item.Header));
                menu.Items.OfType<System.Windows.Controls.MenuItem>().Last().RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Assert.Equal([new ExplorerLocation(vault.Id, "Other")], opened);
                Assert.Equal(season, window.LocationForTesting);
                menu.Items.OfType<System.Windows.Controls.MenuItem>().First().RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Assert.Equal(2, window.PanesForTesting.Count);

                // The list's menu on a folder has "新しいウィンドウで開く" right under "新しいタブで開く".
                window.ShowItemsForTesting([new VaultFsItem("Season 01/x", "x", true, 0, DateTime.UtcNow)]);
                var listMenu = window.ListMenuForTesting(window.RowsForTesting[0]).Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header as string).ToList();
                Assert.Equal(listMenu.IndexOf("新しいタブで開く") + 1, listMenu.IndexOf("新しいウィンドウで開く"));
                Assert.Equal(listMenu.IndexOf("開く") + 1, listMenu.IndexOf("新しいタブで開く"));
                Assert.Equal(listMenu.IndexOf("新しいウィンドウで開く") + 1, listMenu.IndexOf("パスのコピー"));

                // On no item (Windows 11's): the tile 貼り付け (nothing to paste: greyed out); 表示 ›, 並べ替え ›,
                // 最新の情報に更新 (F5); 新規作成 › (as "新規作成 ▾"); パスのコピー and すべて選択 (Ctrl+A).
                var cleared = true;
                try { System.Windows.Clipboard.Clear(); }
                catch (System.Runtime.InteropServices.ExternalException) { cleared = false; }
                var blank = window.ListMenuForTesting(null);
                var paste = Assert.Single(VaultExplorerWindow.CommandTilesForTesting(blank));
                Assert.Equal(("貼り付け", "貼り付け (Ctrl+V)"), ((string)paste.Tag, (string)paste.ToolTip));
                if (cleared) Assert.False(paste.IsEnabled);
                var rows = blank.Items.OfType<System.Windows.Controls.MenuItem>().ToList();
                Assert.Equal([null, "表示", "並べ替え", "最新の情報に更新", "新規作成", "パスのコピー", "すべて選択"], rows.Select(item => item.Header as string));
                Assert.Equal(["", "", "", "F5", "", "Ctrl+Shift+C", "Ctrl+A"], rows.Select(item => item.InputGestureText));
                Assert.Equal(["フォルダー", "ファイルを追加…", "フォルダーを追加…"], rows[4].Items.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header as string));
                Assert.Equal(window.ViewMenuItems().Count, rows[1].Items.Count);
                Assert.Equal(window.SortMenuItems().Count, rows[2].Items.Count);
                Assert.Equal(3, blank.Items.OfType<System.Windows.Controls.Separator>().Count());
                // CryptDrive's surface and colours, not Windows' blue.
                var colors = VaultExplorerWindow.MenuColors(ModernChrome.IsDark());
                Assert.Equal(colors.Background, ((System.Windows.Media.SolidColorBrush)blank.Resources["CryptDriveMenuBackground"]).Color);
                Assert.Equal(colors.Accent, ((System.Windows.Media.SolidColorBrush)blank.Resources["CryptDriveMenuAccent"]).Color);
                Assert.Contains(colors.Accent, new[] { System.Windows.Media.Color.FromRgb(0x4F, 0x46, 0xE5), System.Windows.Media.Color.FromRgb(0x81, 0x8C, 0xF8) });
                Assert.False(blank.HasDropShadow);
                Assert.NotNull(blank.Template);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// "表示 ›" marks each setting that is on with a tick (Segoe Fluent Icons' \uE73E, 11 DIP, centred: the Fluent theme
    /// draws its own check mark only for a checkable item, so nothing showed before) and leaves the place empty for one
    /// that is off; IsChecked still says the state. Every item that is a choice of several (the views, the sort) has a
    /// dot instead. The menus are in Explorer's 12 DIP text.
    /// </summary>
    [Fact]
    public void The_view_submenu_ticks_the_settings_that_are_on()
    {
        UseSettings(new AppSettings { ExplorerNavigationPane = true, ExplorerCompactView = false, ExplorerItemCheckBoxes = true, ExplorerFileExtensions = false, ExplorerHiddenItems = true });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                System.Windows.Controls.MenuItem Show() => window.ViewMenuItems().OfType<System.Windows.Controls.MenuItem>().Single(item => item.Tag is null);
                void Expect(params bool[] on)
                {
                    var items = Show().Items.OfType<System.Windows.Controls.MenuItem>().ToList();
                    Assert.Equal(["ナビゲーション ウィンドウ", "コンパクト ビュー", "項目チェック ボックス", "ファイル名拡張子", "隠しファイル"], items.Select(item => (string)item.Header));
                    Assert.Equal(on, items.Select(item => item.IsChecked));
                    Assert.Equal(on, items.Select(item => (bool)item.Tag));
                    foreach (var (item, ticked) in items.Zip(on))
                    {
                        var tick = Assert.IsType<System.Windows.Controls.TextBlock>(item.Icon);
                        Assert.Equal(ticked ? "\uE73E" : "", tick.Text);
                        Assert.Equal(CryptDriveWindow.IconFont, tick.FontFamily);
                        Assert.Equal(11, tick.FontSize);
                        Assert.Equal((System.Windows.HorizontalAlignment.Center, System.Windows.VerticalAlignment.Center), (tick.HorizontalAlignment, tick.VerticalAlignment));
                    }
                }
                Expect(true, false, true, false, true);
                window.SetViewForTesting(settings => settings with { ExplorerCompactView = true, ExplorerHiddenItems = false });
                Expect(true, true, true, false, false);
                // (a click saves the setting, and the menu opened next shows it ticked)
                Show().Items.OfType<System.Windows.Controls.MenuItem>().Single(item => (string)item.Header == "ファイル名拡張子")
                    .RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent));
                Expect(true, true, true, true, false);

                // The views are marked with a dot (a choice of several), not a tick.
                var views = window.ViewMenuItems().OfType<System.Windows.Controls.MenuItem>().Where(item => item.Tag is string).ToList();
                Assert.Equal(["●"], views.Select(item => ((System.Windows.Controls.TextBlock)item.Icon).Text).Where(text => text.Length > 0));

                // The menus are in the explorer's 12 DIP text, their submenus too.
                var menu = new System.Windows.Controls.ContextMenu();
                foreach (var item in window.ViewMenuItems()) menu.Items.Add(item);
                VaultExplorerWindow.Compact(menu);
                Assert.Equal(VaultExplorerWindow.ExplorerFontSize, menu.FontSize);
                Assert.All(menu.Items.OfType<System.Windows.Controls.MenuItem>().SelectMany(item => item.Items.OfType<System.Windows.Controls.MenuItem>().Prepend(item)),
                    item => Assert.Equal(VaultExplorerWindow.ExplorerFontSize, item.FontSize));
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The explorer is drawn at Windows 11 24H2's File Explorer's sizes (measured on the owner's side-by-side screenshot,
    /// 2026-12-05): 12 DIP text, a 36 DIP title bar with 30 DIP tabs, a 44 DIP address row with ← → ↑ ↻ 40 × 32 DIP (one
    /// every 44) and 32 DIP boxes 12 DIP apart, a 44 DIP command bar with 32 DIP buttons (40 wide at least), 28 DIP rows
    /// (22 compact) and headers, a 26 DIP status bar, and 13 DIP check boxes in an 18 DIP place that never make a row taller.
    /// </summary>
    [Fact]
    public void The_explorer_is_drawn_at_windows_11_file_explorers_sizes()
    {
        Assert.Equal(12, VaultExplorerWindow.ExplorerFontSize);
        Assert.Equal(36, VaultExplorerWindow.TabStripHeight);
        Assert.Equal((30.0, 22.0, 28.0), (VaultExplorerWindow.TabHeight, VaultExplorerWindow.TabCloseSize, VaultExplorerWindow.NewTabButtonSize));
        Assert.Equal((40.0, 32.0, 4.0, 12.0), (VaultExplorerWindow.NavigationButtonSize, VaultExplorerWindow.NavigationButtonHeight, VaultExplorerWindow.NavigationButtonGap, VaultExplorerWindow.NavigationGlyphSize));
        Assert.Equal((44.0, 32.0, 12.0), (VaultExplorerWindow.AddressRowHeight, VaultExplorerWindow.AddressBoxHeight, VaultExplorerWindow.AddressSearchGap));
        Assert.Equal((44.0, 32.0, 40.0, 14.0), (VaultExplorerWindow.CommandBarHeight, VaultExplorerWindow.CommandButtonHeight, VaultExplorerWindow.CommandButtonMinWidth, VaultExplorerWindow.CommandGlyphSize));
        Assert.Equal((28.0, 22.0, 28.0, 26.0), (VaultExplorerWindow.RowHeight, VaultExplorerWindow.CompactRowHeight, VaultExplorerWindow.ColumnHeaderHeight, VaultExplorerWindow.StatusBarHeight));
        Assert.Equal(12, VaultExplorerWindow.TreeIndent);
        Assert.Equal((13.0, 18.0), (VaultExplorerWindow.CheckBoxSize, VaultExplorerWindow.CheckBoxHitSize));
        Assert.Equal(System.Windows.Media.Color.FromRgb(0x19, 0x19, 0x19), VaultExplorerWindow.ContentBrush(dark: true).Color);
        Assert.Equal(System.Windows.Media.Colors.White, VaultExplorerWindow.ContentBrush(dark: false).Color);

        UseSettings(new AppSettings { ExplorerItemCheckBoxes = true });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                Assert.Equal(VaultExplorerWindow.ExplorerFontSize, window.FontSize);
                window.ShowItemsForTesting(Enumerable.Range(1, 4).Select(index => new VaultFsItem($"f{index}.txt", $"f{index}.txt", false, index, DateTime.UtcNow)));
                Layout(window);
                var list = window.ListForTesting;
                var rows = Enumerable.Range(0, list.Items.Count).Select(index => (System.Windows.Controls.ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(index)).ToList();
                Assert.All(rows, row => Assert.NotNull(row));
                // (28 DIP rows with half a DIP above and below: a row every 29 DIP, never taller for their check boxes)
                Assert.All(rows, row => Assert.Equal(VaultExplorerWindow.RowHeight + 1, row.ActualHeight, 0.01));
                Assert.All(rows, row => Assert.Equal(VaultExplorerWindow.RowHeight, ((System.Windows.FrameworkElement)row.Template.FindName("Back", row)).ActualHeight, 0.01));
                Assert.All(rows, row => Assert.Equal(VaultExplorerWindow.ExplorerFontSize, row.FontSize));
                var boxes = rows.Select(row => FindVisual<System.Windows.Controls.CheckBox>(row, "Check")!).ToList();
                Assert.All(boxes, box =>
                {
                    Assert.Equal((18.0, 18.0), (box.ActualWidth, box.ActualHeight));
                    var square = (System.Windows.Controls.Border)box.Template.FindName("Box", box);
                    Assert.Equal((13.0, 13.0, 2.5), (square.ActualWidth, square.ActualHeight, square.CornerRadius.TopLeft));
                });
                // "すべて選択" is the same small box.
                var all = window.SelectAllForTesting!;
                Assert.Same(VaultExplorerWindow.ExplorerCheckBoxStyle, all.Style);
                all.IsChecked = null;
                all.ApplyTemplate();
                Assert.Equal("\uE738", ((System.Windows.Controls.TextBlock)all.Template.FindName("Mark", all)).Text);
                all.IsChecked = true;
                Assert.Equal("\uE73E", ((System.Windows.Controls.TextBlock)all.Template.FindName("Mark", all)).Text);

                // The compact view packs the rows to 22 DIP.
                window.SetViewForTesting(settings => settings with { ExplorerCompactView = true });
                Layout(window);
                rows = Enumerable.Range(0, list.Items.Count).Select(index => (System.Windows.Controls.ListViewItem)list.ItemContainerGenerator.ContainerFromIndex(index)).ToList();
                Assert.All(rows, row => Assert.Equal(VaultExplorerWindow.CompactRowHeight, row.ActualHeight, 0.01));

                // The search box's right edge still lines up with ⚙ of the command bar under it.
                var (search, settingsButton) = window.SearchBoxForTesting;
                var content = (System.Windows.FrameworkElement)window.Content;
                var searchRight = search!.TranslatePoint(new System.Windows.Point(search.ActualWidth + search.Margin.Right, 0), content).X;
                var settingsRight = settingsButton!.TranslatePoint(new System.Windows.Point(settingsButton.ActualWidth + settingsButton.Margin.Right, 0), content).X;
                Assert.Equal(settingsRight, searchRight, 0.5);
                Assert.Equal(VaultExplorerWindow.AddressBoxHeight, search.ActualHeight, 0.5);
                Assert.Equal(VaultExplorerWindow.CommandButtonHeight, settingsButton.ActualHeight, 0.5);
                // ⚙ shows the list of the vaults (not one vault's settings).
                Assert.Equal("保管庫の一覧を開く", settingsButton.ToolTip);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// Tabs open and close as Chromium's (TabContainer's BoundsAnimator): 200 ms, quick at first and slowing down
    /// (a quadratic ease-out, gfx::Tween::EASE_OUT). Off the screen (and with Windows' animations off) the strip is drawn
    /// at once, so a closed tab is gone and the tabs have their widths with nothing to wait for. Animated, a closed tab's
    /// header slides shut in its place, out of the tabs (never clicked nor counted), and leaves the strip when it is shut;
    /// the strip built again mid-way takes it away at once.
    /// </summary>
    [Fact]
    public void Tabs_slide_open_and_shut_as_chromiums_and_snap_when_not_animated()
    {
        var animation = VaultExplorerWindow.TabAnimation(0, 240);
        Assert.Equal(TimeSpan.FromMilliseconds(200), VaultExplorerWindow.TabAnimationDuration);
        Assert.Equal(new System.Windows.Duration(TimeSpan.FromMilliseconds(200)), animation.Duration);
        Assert.Equal((0.0, 240.0), (animation.From!.Value, animation.To!.Value));
        var ease = Assert.IsType<System.Windows.Media.Animation.QuadraticEase>(animation.EasingFunction);
        Assert.Equal(System.Windows.Media.Animation.EasingMode.EaseOut, ease.EasingMode);
        // (1 − (1 − t)²: three quarters of the way at half the time)
        Assert.Equal(0.75, ease.Ease(0.5), 3);

        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                Wait(window.LoadForTesting());
                Assert.Single(window.TabHeadersForTesting);
                // Not on the screen: drawn at once, no header left sliding. (the first turns the empty tab to the vault)
                window.OpenLocation("v", "a");
                window.OpenLocation("v", "b");
                window.OpenLocation("v", "c");
                Assert.Equal(3, window.PanesForTesting.Count);
                var (width, _, _) = VaultExplorerWindow.TabLayout(VaultExplorerWindow.DefaultWidth, 3);
                Assert.Equal(3, window.TabHeadersForTesting.Count);
                Assert.All(window.TabHeadersForTesting, header => Assert.Equal(width, header.Width));
                Assert.All(window.TabHeadersForTesting, header => Assert.False(header.HasAnimatedProperties));
                window.SetTabForTesting(1);
                window.CloseTabForTesting(1);
                Assert.Equal(2, window.PanesForTesting.Count);
                Assert.Equal(2, window.TabHeadersForTesting.Count);
                Assert.Empty(window.ClosingTabsForTesting);

                // Animated: the closed tab's header stays in the strip, out of the tabs, until it has slid shut.
                window.AnimateTabsForTesting = true;
                Layout(window);
                window.CloseTabForTesting(0);
                Assert.Single(window.PanesForTesting);
                Assert.Single(window.TabHeadersForTesting);
                var closing = Assert.Single(window.ClosingTabsForTesting);
                Assert.False(closing.IsHitTestVisible);
                Assert.True(closing.ClipToBounds);
                Assert.True(closing.HasAnimatedProperties);
                Pump(() => window.ClosingTabsForTesting.Count == 0, "the closed tab sliding shut");
                Assert.Single(window.TabHeadersForTesting);

                // A new tab grows from nothing to its width (its contents at their final width, clipped).
                window.OpenLocation("v", "d");
                var opened = (System.Windows.Controls.Border)window.TabHeadersForTesting[1];
                Assert.True(opened.HasAnimatedProperties);
                Assert.True(opened.ClipToBounds);
                (width, _, _) = VaultExplorerWindow.TabLayout(VaultExplorerWindow.DefaultWidth, 2);
                Assert.Equal(width - opened.Padding.Left - opened.Padding.Right, ((System.Windows.FrameworkElement)opened.Child).Width, 0.01);

                // Built again while one slides shut: the closed header goes at once.
                Layout(window);
                window.CloseTabForTesting(1);
                Assert.Single(window.ClosingTabsForTesting);
                window.OpenLocation("v", "e");
                Assert.Empty(window.ClosingTabsForTesting);
                Assert.Equal(window.PanesForTesting.Count, window.TabHeadersForTesting.Count);
            }
            finally { window.Close(); }
        });
    }

    private static IEnumerable<System.Windows.Controls.TreeViewItem> WindowItems(System.Windows.Controls.ItemsControl parent)
    {
        foreach (var item in parent.Items.OfType<System.Windows.Controls.TreeViewItem>())
        {
            yield return item;
            foreach (var inner in WindowItems(item)) yield return inner;
        }
    }

    /// <summary>
    /// "表示 ▾" is Windows 11's with only what is needed: the seven views with a dot on the one shown (no keys written),
    /// and "表示 ›" with the navigation pane, the compact view, the check boxes, the extensions and the hidden items.
    /// Ctrl + the mouse wheel goes through the views one size at a time.
    /// </summary>
    [Fact]
    public void The_view_menu_marks_the_view_with_a_dot_and_the_wheel_zooms_through_the_views()
    {
        Assert.Equal("List", VaultExplorerWindow.ZoomView("Details", larger: true));
        Assert.Equal("ExtraLargeIcons", VaultExplorerWindow.ZoomView("ExtraLargeIcons", larger: true));
        Assert.Equal("Details", VaultExplorerWindow.ZoomView("Details", larger: false));
        Assert.Equal("LargeIcons", VaultExplorerWindow.ZoomView("ExtraLargeIcons", larger: false));
        Assert.Equal("SmallIcons", VaultExplorerWindow.ZoomView("Tiles", larger: true));
        Assert.Equal("Details", VaultExplorerWindow.ZoomView("Tiles", larger: false));
        // (the defaults: the navigation pane shown, the compact view off)
        Assert.Equal((true, false), (new AppSettings().ExplorerNavigationPane, new AppSettings().ExplorerCompactView));

        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                var items = window.ViewMenuItems();
                var views = items.OfType<System.Windows.Controls.MenuItem>().Where(item => item.Tag is string).ToList();
                Assert.Equal(VaultExplorerWindow.ViewModes.Select(view => view.Mode), views.Select(item => (string)item.Tag));
                Assert.All(views, item => Assert.True(string.IsNullOrEmpty(item.InputGestureText)));
                Assert.Equal(["Details"], views.Where(item => ((System.Windows.Controls.TextBlock)item.Icon).Text.Length > 0).Select(item => (string)item.Tag));
                var show = items.OfType<System.Windows.Controls.MenuItem>().Single(item => item.Tag is null);
                Assert.Equal("表示項目", show.Header);
                Assert.Equal(["ナビゲーション ウィンドウ", "コンパクト ビュー", "項目チェック ボックス", "ファイル名拡張子", "隠しファイル"],
                    show.Items.OfType<System.Windows.Controls.MenuItem>().Select(item => (string)item.Header));

                window.ZoomForTesting(larger: true);
                Assert.Equal("List", window.ViewModeForTesting);
                window.ZoomForTesting(larger: true);
                Assert.Equal("SmallIcons", window.ViewModeForTesting);
                window.ZoomForTesting(larger: false);
                window.ZoomForTesting(larger: false);
                window.ZoomForTesting(larger: false);
                Assert.Equal("Details", window.ViewModeForTesting);

                // (Windows 11's navigation pane: rows 28 DIP high, 22 in the compact view)
                Assert.Equal((true, 28.0), window.NavigationPaneForTesting);
                window.SetViewForTesting(settings => settings with { ExplorerNavigationPane = false, ExplorerCompactView = true });
                Assert.Equal((false, 22.0), window.NavigationPaneForTesting);
                window.SetViewForTesting(settings => settings with { ExplorerNavigationPane = true });
                Assert.True(window.NavigationPaneForTesting.Shown);
                Assert.Equal((true, true), (AppSettings.Load().ExplorerNavigationPane, AppSettings.Load().ExplorerCompactView));
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// The selection works in every view, however often the view was changed (laid out as shown): a press on the list's
    /// empty space starts the selection rectangle, the rectangle selects the items it meets where they are drawn, and
    /// Ctrl+A selects all; the list keeps the extended selection (Shift / Ctrl + click).
    /// </summary>
    [Fact]
    public void The_selection_rectangle_and_select_all_work_in_every_view_after_any_switch()
    {
        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                window.ShowItemsForTesting(Enumerable.Range(1, 6).Select(index => new VaultFsItem($"f{index}.txt", $"f{index}.txt", false, index, DateTime.UtcNow)));
                var list = window.ListForTesting;
                string[] modes = ["Details", "LargeIcons", "MediumIcons", "SmallIcons", "List", "Tiles", "ExtraLargeIcons", "Details", "Tiles", "List", "Details"];
                foreach (var mode in modes)
                {
                    window.SetViewForTesting(settings => settings with { ExplorerViewMode = mode });
                    Layout(window);
                    Assert.Equal(System.Windows.Controls.SelectionMode.Extended, list.SelectionMode);
                    Assert.Same(window.RowsForTesting, list.ItemsSource);
                    Assert.All(window.RowsForTesting, row => Assert.IsType<System.Windows.Controls.ListViewItem>(list.ItemContainerGenerator.ContainerFromItem(row)));

                    // The empty space below the items starts the rectangle; an item does not.
                    Assert.True(window.BandStartsAtForTesting(new System.Windows.Point(list.ActualWidth - 30, list.ActualHeight - 10)), $"{mode}: the empty space");
                    var first = (System.Windows.Controls.ListViewItem)list.ItemContainerGenerator.ContainerFromItem(window.RowsForTesting[0]);
                    var inFirst = first.TranslatePoint(new System.Windows.Point(first.ActualWidth / 2, first.ActualHeight / 2), list);
                    Assert.False(window.BandStartsAtForTesting(inFirst), $"{mode}: an item");

                    // The rectangle over the whole list selects every item; over the first item alone, that item.
                    window.BandForTesting(new System.Windows.Rect(0, 0, list.ActualWidth, list.ActualHeight));
                    Assert.Equal(6, list.SelectedItems.Count);
                    var bounds = first.TransformToVisual(list).TransformBounds(new System.Windows.Rect(0, 0, first.ActualWidth, first.ActualHeight));
                    window.BandForTesting(new System.Windows.Rect(bounds.X + 2, bounds.Y + 2, 2, 2));
                    Assert.Equal(["f1.txt"], list.SelectedItems.Cast<ExplorerRow>().Select(row => row.Name));

                    // Ctrl+A.
                    list.SelectAll();
                    Assert.Equal(6, list.SelectedItems.Count);
                    list.UnselectAll();
                }
                // The selection is kept across a change of view.
                window.SelectForTesting(window.RowsForTesting.Take(2));
                window.SetViewForTesting(settings => settings with { ExplorerViewMode = "LargeIcons" });
                Assert.Equal(["f1.txt", "f2.txt"], list.SelectedItems.Cast<ExplorerRow>().Select(row => row.Name).Order());
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// A selected item of the list (the details' rows and the icons alike) is lit as in Windows 11's File Explorer: a
    /// rounded grey back with a faint frame, and no blue bar at its left (the theme's ListViewItem draws one; Explorer has
    /// that bar only in the folders' pane).
    /// </summary>
    [Fact]
    public void Selected_items_of_the_list_have_a_rounded_back_and_no_blue_bar()
    {
        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                // (the Windows 11 theme as a shown window has it: its ListViewItem, the base of the list's items, draws the blue bar)
                window.Resources.MergedDictionaries.Add(new System.Windows.ResourceDictionary { Source = new Uri("pack://application:,,,/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml") });
                window.ShowItemsForTesting([
                    new VaultFsItem("Season 01", "Season 01", true, 0, DateTime.UtcNow),
                    new VaultFsItem("Season 02", "Season 02", true, 0, DateTime.UtcNow),
                    new VaultFsItem("clip.mp4", "clip.mp4", false, 1234, DateTime.UtcNow)]);
                foreach (var mode in new[] { "Details", "LargeIcons", "Tiles" })
                {
                    window.SetViewForTesting(settings => settings with { ExplorerViewMode = mode });
                    window.SelectForTesting(window.RowsForTesting.Take(2));
                    Layout(window);
                    // (the Windows 11 theme's colours, once the window is laid out)
                    var accent = ((System.Windows.Media.SolidColorBrush)window.ListForTesting.FindResource("AccentFillColorDefaultBrush")).Color;
                    var selectedBack = ((System.Windows.Media.SolidColorBrush)window.ListForTesting.FindResource("CryptDriveRowSelectedBrush")).Color;
                    foreach (var row in window.RowsForTesting.Take(2))
                    {
                        var item = Assert.IsType<System.Windows.Controls.ListViewItem>(window.ListForTesting.ItemContainerGenerator.ContainerFromItem(row));
                        Assert.True(item.IsSelected);
                        Assert.Null(item.FocusVisualStyle);
                        // Nothing narrow in the accent colour anywhere in the item: no bar, pill or line at its left.
                        Assert.DoesNotContain(Descendants(item), element => Shown(element) && element.ActualWidth <= 6 && element.ActualHeight > 0 && Paint(element) == accent);
                        Assert.DoesNotContain(Descendants(item), element => Shown(element) && Paint(element) == accent);
                        var back = FindVisual<System.Windows.Controls.Border>(item, "Back");
                        Assert.NotNull(back);
                        Assert.Equal(new System.Windows.CornerRadius(4), back!.CornerRadius);
                        Assert.Equal(selectedBack, Assert.IsType<System.Windows.Media.SolidColorBrush>(back.Background).Color);
                        Assert.NotEqual(System.Windows.Media.Colors.Transparent, ((System.Windows.Media.SolidColorBrush)back.BorderBrush).Color);
                    }
                }
            }
            finally { window.Close(); }
        });

        // (drawn: not hidden or transparent, itself or above it in the item; IsVisible is false in a window never shown)
        static bool Shown(System.Windows.FrameworkElement element)
        {
            for (System.Windows.DependencyObject? at = element; at is System.Windows.UIElement shown; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
            {
                if (shown.Visibility != System.Windows.Visibility.Visible || shown.Opacity <= 0) return false;
                if (shown is System.Windows.Controls.ListViewItem) break;
            }
            return true;
        }

        static System.Windows.Media.Color? Paint(System.Windows.FrameworkElement element) => element switch
        {
            System.Windows.Controls.Border { Background: System.Windows.Media.SolidColorBrush brush } => brush.Color,
            System.Windows.Shapes.Shape { Fill: System.Windows.Media.SolidColorBrush brush } => brush.Color,
            _ => null
        };
    }

    private static IEnumerable<System.Windows.FrameworkElement> Descendants(System.Windows.DependencyObject parent)
    {
        for (var index = 0; index < System.Windows.Media.VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(parent, index);
            if (child is System.Windows.FrameworkElement element) yield return element;
            foreach (var deeper in Descendants(child)) yield return deeper;
        }
    }

    /// <summary>
    /// The search box keeps its 240 DIP whatever the folder's name ("… の検索" is cut short with "…" inside it), and its
    /// right edge lines up with ⚙ of the command bar above it (10 DIP from the window's edge), as in Windows 11's Explorer.
    /// </summary>
    [Fact]
    public async Task The_search_box_keeps_its_width_for_a_long_folder_name_and_lines_up_with_the_settings_button()
    {
        const string longName = "お兄ちゃんはおしまい！ (2023) — 第1期 Blu-ray BOX";
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key)) await open.CreateDirectoryAsync(longName);
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                window.Width = VaultExplorerWindow.DefaultWidth;
                window.FitToWidthForTesting(VaultExplorerWindow.DefaultWidth);
                Wait(window.LoadForTesting());
                foreach (var path in new[] { "", longName })
                {
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, path)));
                    window.FitToWidthForTesting(VaultExplorerWindow.DefaultWidth);
                    Layout(window);
                    var (box, settings) = window.SearchBoxForTesting;
                    var content = (System.Windows.FrameworkElement)window.Content;
                    Assert.InRange(box!.ActualWidth, VaultExplorerWindow.SearchBoxWidth - 0.5, VaultExplorerWindow.SearchBoxWidth + 0.5);
                    var boxRight = box.TranslatePoint(new System.Windows.Point(box.ActualWidth, 0), content).X;
                    var settingsRight = settings!.TranslatePoint(new System.Windows.Point(settings.ActualWidth, 0), content).X;
                    Assert.InRange(boxRight - settingsRight, -1, 1);
                    Assert.InRange(content.ActualWidth - boxRight, 9, 11);
                    // The words inside never go past the box: cut short with "…".
                    var placeholder = Descendants(box).OfType<System.Windows.Controls.TextBlock>().First(text => text.Text.EndsWith(" の検索", StringComparison.Ordinal));
                    Assert.Equal(System.Windows.TextTrimming.CharacterEllipsis, placeholder.TextTrimming);
                    Assert.True(placeholder.ActualWidth <= box.ActualWidth - 13 - 36 + 0.5, $"{placeholder.ActualWidth}");
                    if (path.Length > 0) Assert.Contains(longName, placeholder.Text);
                }
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// The search box's caret sits exactly where its placeholder's words are (owner, 2026-12-05: it blinked above and
    /// right of "… の検索"): its own template puts the typed text at the placeholder's left edge, in the middle of the
    /// box's height as the placeholder is; the box is Windows 11's 32 DIP with 4 DIP corners, the accent's line along its
    /// bottom only while it is typed in, and the placeholder stays while nothing is typed.
    /// </summary>
    [Fact]
    public void The_search_boxs_caret_starts_where_its_placeholders_words_do()
    {
        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                Layout(window);
                var (box, _) = window.SearchBoxForTesting;
                var text = window.SearchTextBoxForTesting;
                Assert.Same(VaultExplorerWindow.SearchBoxTemplate, text.Template);
                var host = Assert.IsAssignableFrom<System.Windows.FrameworkElement>(text.Template.FindName("PART_ContentHost", text));
                var frame = Assert.IsType<System.Windows.Controls.Border>(text.Template.FindName("Frame", text));
                Assert.Equal(4, frame.CornerRadius.TopLeft);
                var placeholder = Descendants(box!).OfType<System.Windows.Controls.TextBlock>().First(block => block.Text.EndsWith(" の検索", StringComparison.Ordinal));
                var hostAt = host.TranslatePoint(new System.Windows.Point(0, 0), box);
                var placeholderAt = placeholder.TranslatePoint(new System.Windows.Point(0, 0), box);
                // The same left edge, and the same middle of the height.
                Assert.Equal(placeholderAt.X, hostAt.X, 0.01);
                Assert.Equal(VaultExplorerWindow.SearchTextLeft, hostAt.X, 0.01);
                Assert.Equal(placeholderAt.Y + placeholder.ActualHeight / 2, hostAt.Y + host.ActualHeight / 2, 0.6);
                Assert.Equal(box!.ActualHeight / 2, hostAt.Y + host.ActualHeight / 2, 0.6);
                Assert.Equal(System.Windows.VerticalAlignment.Center, host.VerticalAlignment);
                Assert.Equal(System.Windows.Visibility.Collapsed, ((System.Windows.UIElement)text.Template.FindName("Underline", text)).Visibility);
                Assert.Equal(System.Windows.Visibility.Visible, placeholder.Visibility);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// Narrowed as Windows 11's File Explorer is (owner, 2026-12-05): the command bar stays one line, its commands going
    /// one by one into "⋯" (表示, 並べ替え, PCへ保存…, エクスプローラーで開く, then the icons for the selection), "新規作成" and
    /// ⚙ always staying; "⋯" opens them (表示 and 並べ替え as their own submenus); the search box narrows from 240 to 120
    /// DIP; and the window can be made 500 × 340 DIP. Widened again, everything comes back.
    /// </summary>
    [Fact]
    public void A_narrow_window_puts_the_commands_that_do_not_fit_into_more_and_narrows_the_search_box()
    {
        Assert.Equal((500.0, 340.0), (VaultExplorerWindow.ExplorerMinWidth, VaultExplorerWindow.ExplorerMinHeight));
        Assert.Equal(240, VaultExplorerWindow.SearchBoxWidthFor(1400));
        Assert.Equal(240, VaultExplorerWindow.SearchBoxWidthFor(VaultExplorerWindow.DefaultWidth));
        Assert.InRange(VaultExplorerWindow.SearchBoxWidthFor(735), 150, 160);
        Assert.Equal(120, VaultExplorerWindow.SearchBoxWidthFor(500));
        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                Assert.Equal((500.0, 340.0), (window.MinWidth, window.MinHeight));
                Layout(window);
                window.FitToWidthForTesting(VaultExplorerWindow.DefaultWidth);
                var wide = window.CommandBarForTesting;
                Assert.False(wide.MoreShown);
                Assert.DoesNotContain(wide.InMore, name => name.Length > 0);
                Assert.Contains("表示", wide.Shown);
                Assert.Contains("エクスプローラーで開く", wide.Shown);

                // (at every width: a separator only between two commands in sight, never two in a row nor one first)
                foreach (var width in new[] { 1120.0, 1000, 900, 800, 760, 700, 640, 600, 560, 520, 500 })
                {
                    window.FitToWidthForTesting(width);
                    var shown = window.CommandBarForTesting.Shown;
                    Assert.NotEqual("", shown[0]);
                    Assert.DoesNotContain(Enumerable.Range(0, shown.Count - 1), index => shown[index].Length == 0 && shown[index + 1].Length == 0);
                }
                window.FitToWidthForTesting(VaultExplorerWindow.ExplorerMinWidth);
                var narrow = window.CommandBarForTesting;
                Assert.True(narrow.MoreShown);
                Assert.Contains("新規作成", narrow.Shown);
                Assert.Contains("保管庫の一覧を開く", narrow.Shown);
                // (in their order: the view and the sort first, then saving and Windows Explorer)
                foreach (var name in new[] { "表示", "並べ替え", "PCへ保存…", "エクスプローラーで開く" }) Assert.Contains(name, narrow.InMore);
                Assert.Equal(VaultExplorerWindow.SearchBoxMinWidth, window.SearchBoxForTesting.SearchBox!.Width);
                var more = window.MoreMenuItemsForTesting.OfType<System.Windows.Controls.MenuItem>().Select(item => item.Header as string).ToList();
                Assert.Contains("表示", more);
                Assert.Contains("並べ替え", more);
                Assert.Contains("エクスプローラーで開く", more);
                Assert.True(window.MoreMenuItemsForTesting.OfType<System.Windows.Controls.MenuItem>().Single(item => (string)item.Header == "表示").HasItems);

                // A little wider: fewer in "⋯", given back in the reverse order.
                window.FitToWidthForTesting(760);
                var middle = window.CommandBarForTesting;
                Assert.True(middle.InMore.Count(name => name.Length > 0) < narrow.InMore.Count(name => name.Length > 0));
                Assert.Contains("表示", middle.InMore);

                window.FitToWidthForTesting(VaultExplorerWindow.DefaultWidth);
                Assert.False(window.CommandBarForTesting.MoreShown);
                Assert.Equal(VaultExplorerWindow.SearchBoxWidth, window.SearchBoxForTesting.SearchBox!.Width);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// A corner or an edge dragged: the tabs' headers get their new width in place,
    /// none is made again (no header, no icon decoded at each step of the drag), and their widths are TabLayout's.
    /// </summary>
    [Fact]
    public void Resizing_keeps_the_tabs_headers_and_never_copies_the_old_content()
    {
        UseSettings(new AppSettings());
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            var window = NewWindow();
            try
            {
                window.AnimateTabsForTesting = false;
                Wait(window.LoadForTesting());
                window.OpenLocation(null);
                window.OpenLocation(null, "other");
                Layout(window);
                var headers = window.TabHeadersForTesting.ToList();
                var made = window.TabHeadersMadeForTesting;
                foreach (var width in new[] { 1000.0, 900, 760, 640, 520, 1300, VaultExplorerWindow.DefaultWidth })
                {
                    window.FitToWidthForTesting(width);
                    Assert.Equal(made, window.TabHeadersMadeForTesting);
                    Assert.Equal(headers, window.TabHeadersForTesting);
                    var (tab, _, _) = VaultExplorerWindow.TabLayout(width, headers.Count);
                    Assert.All(headers, header => Assert.Equal(tab, header.Width, 0.01));
                }
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void Search_clear_button_toggles_with_magnifier_and_clears_query_on_click()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Layout(window);
                var (box, _) = window.SearchBoxForTesting;
                var search = window.SearchTextBoxForTesting;
                var magnifier = Descendants(box!).OfType<System.Windows.Controls.TextBlock>().Single(tb => tb.Text == "\uE721");
                var clearButton = Descendants(box!).OfType<System.Windows.Controls.Button>()
                    .Single(btn => System.Windows.Automation.AutomationProperties.GetAutomationId(btn) == "SearchClearButton");

                // Empty: magnifier visible, clear button collapsed.
                Assert.Equal("", search.Text);
                Assert.Equal(System.Windows.Visibility.Visible, magnifier.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, clearButton.Visibility);
                Assert.Equal("検索をクリア", clearButton.ToolTip as string);

                // Typed query: magnifier collapsed, clear button visible.
                search.Text = "hello";
                Assert.Equal(System.Windows.Visibility.Collapsed, magnifier.Visibility);
                Assert.Equal(System.Windows.Visibility.Visible, clearButton.Visibility);

                // Click clear button: clears text, restores magnifier, collapses clear button.
                clearButton.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Assert.Equal("", search.Text);
                Assert.Equal(System.Windows.Visibility.Visible, magnifier.Visibility);
                Assert.Equal(System.Windows.Visibility.Collapsed, clearButton.Visibility);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        Google.GoogleAccount.SignedInForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}
