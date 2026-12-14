using System.Collections.Concurrent;
using System.Windows.Input;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The final release audit (the private audit report final-master-audit-fable52.md) through the real paths:
/// T0-4 (another PC's changes reach every folder shown, through the provider and the vault's change feed), T1-1 (deletes
/// bound to the version seen, in CryptDrive's explorer, Windows Explorer's folder and Google Drive's storage), T1-3 (the
/// status bar's notices and a replacing stopped half way), T1-4 (the list's keys), T1-6 (a lock while a transfer's vault
/// is opened) and T1-7 (Windows' light and dark).
/// </summary>
public sealed partial class ContractVerificationTests
{
    // ================================================================= T0-4: another PC's changes, every folder shown

    /// <summary>
    /// A vault folder of this PC that a vault takes for one in Google Drive, with a change feed the test fills as Drive's
    /// does (the encrypted folders whose items changed, "d/XX/YYYY"; null the first time: look at everything).
    /// </summary>
    private sealed class FeedFolder(string location, string folder) : IVaultStorage
    {
        private readonly LocalVaultStorage _local = new(folder);
        private bool _asked;
        public readonly ConcurrentQueue<string> Changes = new();
        public string Location => location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => _local.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => _local.List(directory);
        public byte[] ReadAllBytes(string path) => _local.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            _local.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => _local.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            _local.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => _local.CreateDirectory(path);
        public void Delete(string path) => _local.Delete(path);
        public void Move(string oldPath, string newPath) => _local.Move(oldPath, newPath);
        public Task<IReadOnlyCollection<string>?> ChangedFoldersAsync(CancellationToken cancellationToken)
        {
            if (!_asked)
            {
                _asked = true;
                return Task.FromResult<IReadOnlyCollection<string>?>(null);
            }
            var changed = new List<string>();
            while (Changes.TryDequeue(out var changedFolder)) changed.Add(changedFolder);
            return Task.FromResult<IReadOnlyCollection<string>?>(changed);
        }
        public void Dispose() { }
    }

    /// <summary>A vault behind a provider whose look at one folder fails once (no connection for a moment).</summary>
    private sealed class FailingOnce(IVaultBackend inner, string folder) : IVaultBackend
    {
        private int _failed;
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            directory == folder && Interlocked.Exchange(ref _failed, 1) == 0 ? throw new IOException("no answer for a moment (test)") : inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => inner.ChangedDirectoriesAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    /// <summary>
    /// A vault whose items another PC changes (<c>Other</c>, writing to its folder), shown in a folder of this PC by a
    /// provider that reads it through a change feed the test fills (<c>Feed</c>), with the given folders opened here.
    /// </summary>
    private async Task<(CloudFilesProvider Provider, NativeVault Other, FeedFolder Feed, string Root)> FeedProvider(string[] opened, Func<IVaultBackend, IVaultBackend>? wrap = null)
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "feed-" + Guid.NewGuid().ToString("N")[..8]), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var other = new NativeVault(created.Folder, key.ToArray());
        foreach (var folder in opened) await other.CreateDirectoryAsync(folder);
        var location = VaultStorage.GoogleDrivePrefix + "feed-" + Guid.NewGuid().ToString("N");
        var feed = new FeedFolder(location, created.Folder);
        VaultStorage.Register(feed);
        IVaultBackend backend = new NativeVaultBackend(new NativeVault(location, key));
        if (wrap is not null) backend = wrap(backend);
        var root = Directory.CreateDirectory(Path.Combine(_root, "feed-explorer-" + Guid.NewGuid().ToString("N")[..8])).FullName;
        // (folders Windows populated here before: they hold no RECALL_ON_OPEN mark)
        foreach (var folder in opened) Directory.CreateDirectory(Path.Combine(root, folder.Replace('/', '\\')));
        var provider = new CloudFilesProvider(root, backend)
        {
            VaultId = "vault-feed", BaselineFile = Path.Combine(_root, "baselines", Guid.NewGuid().ToString("N") + ".baseline"), Placeholders = new StandInPlaceholders()
        };
        return (provider, other, feed, root);
    }

    private static Task Written(NativeVault vault, string path) => vault.WriteAsync(path, new MemoryStream(System.Text.Encoding.UTF8.GetBytes("written by another PC: " + path)));

    private static string Shown(string root, string path) => Path.Combine(root, path.Replace('/', '\\'));

    /// <summary>
    /// T0-4 (path B): a change in folder A makes the vault forget where it saw A and everything below it. The provider
    /// looked at A alone, so a change in A/B afterwards could no longer be placed, and was lost for good. Now the folders
    /// shown below a changed one are looked at with it (which reads them again), and A/B's change reaches this PC.
    /// </summary>
    [Fact]
    public async Task T0_4_a_change_below_a_folder_that_changed_still_reaches_this_pc()
    {
        var (provider, other, feed, root) = await FeedProvider(["A", "A/B"]);
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/first.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.True(File.Exists(Shown(root, "A/B/first.txt")));
        await Written(other, "A/new-in-a.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/new-in-a.txt")));
        await Written(other, "A/B/new-in-b.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A/B")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/new-in-b.txt")), "a change in A/B after A changed was lost");
    }

    /// <summary>T0-4 (path B at the top): a change at the vault's top made it forget every folder; every folder shown is looked at with it, and a deep change later still reaches this PC.</summary>
    [Fact]
    public async Task T0_4_a_change_at_the_top_then_deep_down_reaches_this_pc()
    {
        var (provider, other, feed, root) = await FeedProvider(["A", "A/B", "A/B/C"]);
        using var _p = provider;
        using var _o = other;
        Assert.True(await provider.FirstRefreshAsync());
        await Written(other, "top.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "top.txt")));
        await Written(other, "A/B/C/deep.txt");
        feed.Changes.Enqueue(other.CiphertextDirectory("A/B/C")!);
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/C/deep.txt")), "a deep change after a change at the top was lost");
    }

    /// <summary>
    /// T0-4 (path A, with T0-5): right after start, before the pinned scan has found anything, the feed's first answer
    /// ("look at everything") reaches every folder Windows populated here: they are remembered before the first look.
    /// </summary>
    [Fact]
    public async Task T0_4_the_first_look_after_start_reaches_every_folder_shown()
    {
        var (provider, other, _, root) = await FeedProvider(["A", "A/B"]);
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/while-closed.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.True(File.Exists(Shown(root, "A/B/while-closed.txt")));
    }

    /// <summary>T0-4 (Astra S3 H06): a folder whose look failed once is looked at again with the next round, though the feed names it no more.</summary>
    [Fact]
    public async Task T0_4_a_folder_whose_look_failed_is_looked_at_again()
    {
        var (provider, other, _, root) = await FeedProvider(["A", "A/B"], backend => new FailingOnce(backend, "A/B"));
        using var _p = provider;
        using var _o = other;
        await Written(other, "A/B/late.txt");
        Assert.True(await provider.FirstRefreshAsync());
        Assert.False(File.Exists(Shown(root, "A/B/late.txt")));
        Assert.True(await provider.RefreshRoundAsync());
        Assert.True(File.Exists(Shown(root, "A/B/late.txt")), "a folder whose look failed was never looked at again");
    }

    /// <summary>T0-4: which folders a round looks at (shallowest first): a changed folder with every shown folder below it, all of them for the top, and those that failed.</summary>
    [Fact]
    public void T0_4_a_round_looks_at_the_folders_below_a_changed_one()
    {
        string[] known = ["", "A", "A/B", "A/B/C", "AB", "X"];
        Assert.Equal(["A", "A/B", "A/B/C"], CloudFilesProvider.FoldersToLookAt(["A"], known, []));
        Assert.Equal(["", "A", "AB", "X", "A/B", "A/B/C"], CloudFilesProvider.FoldersToLookAt([""], known, []));
        Assert.Equal(["X", "A/B/C"], CloudFilesProvider.FoldersToLookAt(["unknown", "A/B/C"], known, ["X", "gone"]));
        Assert.Equal(known.Length, CloudFilesProvider.FoldersToLookAt(null, known, []).Count);
    }

    // ================================================================= T1-1: deletes bound to the version seen

    /// <summary>
    /// T1-1: a file deleted from a listing older than another PC's change (CryptDrive's explorer) is a conflict: the newer
    /// version stays. A search result (no version) is looked up again: deleted at its version now while it is as shown,
    /// not at all once it changed. Windows Explorer's delete is bound to the ancestor's version the same way: the newer
    /// version stays (and comes back in Explorer's folder), the ancestor's version is deleted, and its ancestor forgotten.
    /// </summary>
    [Fact]
    public async Task T1_1_a_delete_from_an_old_listing_is_a_conflict_and_the_newer_version_stays()
    {
        var (mine, folder) = LocalVault();
        await mine.WriteAsync("doc.txt", new MemoryStream("first"u8.ToArray()));
        await using var fileSystem = new NativeVaultFileSystem("contracts-t11", "V", mine);
        var shown = (await fileSystem.ListAsync("")).Single(item => item.Name == "doc.txt");
        Assert.NotNull(shown.Version);
        using (var other = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "password")))
            await other.WriteAsync("doc.txt", new MemoryStream("newer, from another PC"u8.ToArray()));
        await Assert.ThrowsAsync<StorageConflictException>(() => VaultExplorerWindow.DeleteShownFileAsync(fileSystem, shown));
        Assert.Equal("newer, from another PC", System.Text.Encoding.UTF8.GetString(await ReadAll(mine, "doc.txt")));
        var now = (await fileSystem.FindAsync("doc.txt"))!;
        Assert.False(await VaultExplorerWindow.DeleteShownFileAsync(fileSystem, now with { Version = null, Size = now.Size + 1 }));
        Assert.NotNull(await fileSystem.FindAsync("doc.txt"));
        Assert.True(await VaultExplorerWindow.DeleteShownFileAsync(fileSystem, now with { Version = null }));
        Assert.Null(await fileSystem.FindAsync("doc.txt"));

        // Windows Explorer's folder: its delete is bound to the version this PC last shared (the ancestor).
        var key = VaultKeys.UnlockWithPassword(folder, "password");
        using var check = new NativeVault(folder, key.ToArray());
        await check.WriteAsync("report.txt", new MemoryStream("as this PC had it"u8.ToArray()));
        var shared = (await check.FindNowAsync("report.txt"))!;
        using var provider = new CloudFilesProvider(Directory.CreateDirectory(Path.Combine(_root, "t11-explorer")).FullName, new NativeVaultBackend(new NativeVault(folder, key)))
        {
            VaultId = "vault-t11", BaselineFile = Path.Combine(_root, "baselines", "t11.baseline"), Placeholders = new StandInPlaceholders()
        };
        provider.SyncState.SetBaseline("report.txt", new SyncBaseline("vault-t11", shared.ObjectId ?? "", shared.Version!, null, shared.Size, "file-1"), flushNow: true);
        await check.WriteAsync("report.txt", new MemoryStream("changed on another PC"u8.ToArray()));
        Assert.False(await provider.DeleteFromVaultAsync("report.txt", isDirectory: false));
        Assert.Equal("changed on another PC", System.Text.Encoding.UTF8.GetString(await ReadAll(check, "report.txt")));
        var current = (await check.FindNowAsync("report.txt"))!;
        provider.SyncState.SetBaseline("report.txt", new SyncBaseline("vault-t11", current.ObjectId ?? "", current.Version!, null, current.Size, "file-2"), flushNow: true);
        Assert.True(await provider.DeleteFromVaultAsync("report.txt", isDirectory: false));
        Assert.Null(await check.FindNowAsync("report.txt"));
        Assert.Null(provider.SyncState.GetBaseline("report.txt"));
    }

    /// <summary>
    /// T1-1 (Neon C-01, interference 7): the object chosen was moved away (another PC renamed it) and another item took its
    /// path: deleting the path's item bound to the object chosen is a conflict, and neither of them goes to the trash.
    /// The id chosen is never followed to where it is now.
    /// </summary>
    [Fact]
    public async Task T1_1_an_object_moved_away_is_never_deleted_for_the_item_now_at_its_path()
    {
        var drive = new MemoryDrive();
        var chosen = drive.Add(MemoryDrive.RootId, "a.c9r", false, "the file chosen"u8.ToArray());
        var looked = (await DriveStorage(drive).FindAsync("a.c9r"))!;
        Assert.Equal(chosen.Id, looked.ObjectId);
        lock (drive.Items) chosen.Name = "moved.c9r";
        var taken = drive.Add(MemoryDrive.RootId, "a.c9r", false, "another item at the path"u8.ToArray());
        var result = await DriveStorage(drive).MutateAsync(new StorageTarget("a.c9r", looked.ObjectId, looked.ParentId, "a.c9r", looked.Version), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, result.Outcome);
        Assert.False(chosen.Trashed, "the object chosen was followed to where it was moved, and trashed");
        Assert.False(taken.Trashed);
        Assert.Empty(drive.Destructive);
    }

    /// <summary>T1-1 (interference 8): a file shown under a name of the storage's making (two files of one name in Drive) is deleted bound to its object and version as before (no name of the path is compared).</summary>
    [Fact]
    public async Task T1_1_a_file_shown_under_a_name_of_the_storage_s_making_is_still_deleted()
    {
        var drive = new MemoryDrive();
        var older = drive.Add(MemoryDrive.RootId, "a.c9r", false, "old"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        var newer = drive.Add(MemoryDrive.RootId, "a.c9r", false, "new"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var storage = DriveStorage(drive);
        var rival = (await storage.ListAsync("")).Single(entry => entry.ConflictOf == "a.c9r");
        Assert.NotEqual("a.c9r", rival.Name);
        var result = await storage.MutateAsync(new StorageTarget(rival.Name, rival.ObjectId, rival.ParentId, rival.Name, rival.Version), new StorageMutation.Delete(), CancellationToken.None);
        Assert.True(result.Applied);
        Assert.True(older.Trashed);
        Assert.False(newer.Trashed);
    }

    // ================================================================= T1-3: status bar notices

    /// <summary>
    /// T1-3: a notice of the status bar (a folder replaced, or a leftover .cryptdrive-replaced- file) stays when the list
    /// is drawn again, and goes once another folder is shown.
    /// </summary>
    [Fact]
    public async Task T1_3_the_status_bar_s_notices_stay_until_another_folder_is_shown()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key.ToArray())) await open.CreateDirectoryAsync("Docs");
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                var here = window.LocationForTesting;
                window.ShowAttentionForTesting(here, "a notice of the test");
                Wait(window.LoadForTesting());
                Assert.Contains("a notice of the test", window.StatusTextForTesting);
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                Assert.DoesNotContain("a notice of the test", window.StatusTextForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ================================================================= T1-4: the list's keys

    /// <summary>
    /// T1-4: Enter, Delete, F2 and Ctrl+X/C/A act on what the list has selected only while the list has the keys: with a
    /// button of the command bar focused, Enter is the button's (it never opened, decrypted, the file selected in the list),
    /// and the others do nothing to the list. The folder's own keys (Ctrl+V, Backspace, Escape) act on the folder shown
    /// wherever the keys are (post-fix R-1: a folder chosen in the folders' pane, then Ctrl+V, pastes there). With the
    /// list's keys (or none focused), they all act as before.
    /// </summary>
    [Fact]
    public async Task T1_4_the_list_s_keys_act_only_while_the_list_has_them()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key.ToArray())) await open.WriteAsync("secret.txt", new MemoryStream("a file"u8.ToArray()));
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                window.ListForTesting.SelectedItem = window.RowsForTesting.Single(row => row.Name == "secret.txt");
                var button = new System.Windows.Controls.Button();
                window.FocusedElementForTesting = () => button;
                Assert.False(Press(window, Key.Enter));
                Assert.False(Press(window, Key.Delete));
                Assert.False(Press(window, Key.F2));
                Assert.False(Press(window, Key.X, ModifierKeys.Control));
                Assert.False(Press(window, Key.C, ModifierKeys.Control));
                Assert.False(Press(window, Key.A, ModifierKeys.Control));
                Assert.Null(window.ClipboardForTesting.Cut);
                Assert.Null(window.ClipboardForTesting.Copy);
                // (the window's own keys stay wherever the focus is)
                Assert.True(Press(window, Key.F5));
                // The folder's own keys act on the folder shown wherever the keys are (R-1): Backspace goes up (at the
                // vault's root: nothing to go up to, and nothing else is done).
                Assert.True(Press(window, Key.Back));
                // The list's keys: they act (Ctrl+A selects every item).
                window.ListForTesting.SelectedItems.Clear();
                window.FocusedElementForTesting = () => window.ListForTesting;
                Assert.True(Press(window, Key.A, ModifierKeys.Control));
                Assert.Equal(window.RowsForTesting.Count, window.ListForTesting.SelectedItems.Count);
                window.FocusedElementForTesting = () => null;
                Assert.True(Press(window, Key.F2));
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    // ================================================================= T1-6: a lock while a transfer's vault is opened

    /// <summary>
    /// T1-6: the vault opened for a transfer (an upload, a save to this PC) takes a moment (its replacings are settled over
    /// the network first). Locked meanwhile, or locked and unlocked again, nothing is handed to a job: the transfer never
    /// starts after the lock. Not locked, it is opened as before.
    /// </summary>
    [Fact]
    public void T1_6_a_lock_while_a_transfer_s_vault_is_opened_starts_nothing()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                // (once: the window's own look at the vault opens it the same way, and must not lock it again)
                window.WhileOpeningForTesting = async () =>
                {
                    window.WhileOpeningForTesting = null;
                    NativeUnlock.Lock(vault);
                    await Task.Delay(50);
                };
                Assert.Null(Result(window.TransferFileSystemForTestingAsync(vault.Id)));
                NativeUnlock.Unlock(vault, key, remember: false);
                Wait(Task.Delay(50));
                window.WhileOpeningForTesting = async () =>
                {
                    window.WhileOpeningForTesting = null;
                    NativeUnlock.Lock(vault);
                    await Task.Delay(50);
                    NativeUnlock.Unlock(vault, key, remember: false);
                    await Task.Delay(50);
                };
                Assert.Null(Result(window.TransferFileSystemForTestingAsync(vault.Id)));
                Wait(Task.Delay(50));
                Assert.True(NativeUnlock.HasKeyInMemory(vault));
                var opened = Result(window.TransferFileSystemForTestingAsync(vault.Id));
                Assert.NotNull(opened);
                Wait(opened!.DisposeAsync().AsTask());
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    private static T Result<T>(Task<T> task)
    {
        Wait(task);
        return task.Result;
    }

    // ================================================================= T1-7: Windows' light and dark

    /// <summary>
    /// T1-7 (interference 10): Windows' light or dark changes while the explorer is open (the look following Windows): its
    /// layout is built again with the new look's brushes. Windows says "a setting changed" for many other settings too:
    /// with the same look, nothing is built again (a name being typed, what is selected, stay).
    /// </summary>
    [Fact]
    public void T1_7_the_explorer_follows_windows_light_and_dark_only_when_it_changes()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                var dark = false;
                window.IsDarkForTesting = () => dark;
                window.FollowWindowsTheme();
                var before = window.LayoutForTesting;
                Assert.False(window.FollowWindowsTheme());
                Assert.Same(before, window.LayoutForTesting);
                dark = true;
                Assert.True(window.FollowWindowsTheme());
                Assert.NotSame(before, window.LayoutForTesting);
                var after = window.LayoutForTesting;
                Assert.False(window.FollowWindowsTheme());
                Assert.Same(after, window.LayoutForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}
