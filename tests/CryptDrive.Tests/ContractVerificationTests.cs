using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The round-3 counterexamples of contracts A–F (the private audit report round3-blueprint-astra.md), each run
/// against the real code paths: a generation that turns over while a path is resolved, a file changed elsewhere after
/// it was looked at, a file replaced in place between two ranges, an edit of the same length and time, a file replaced
/// after its check, and a replacing cut short after its first step. Plus the Explorer leftovers of round 2 (Opus 1–3).
/// </summary>
public sealed partial class ContractVerificationTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "contracts", Guid.NewGuid().ToString("N"));

    public ContractVerificationTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private (NativeVault Vault, string Folder) LocalVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..6]), "password");
        return (new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")), created.Folder);
    }

    private static byte[] Bytes(int seed, int length)
    {
        var bytes = new byte[length];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static async Task<byte[]> ReadAll(NativeVault vault, string path)
    {
        var output = new MemoryStream();
        await vault.ReadAsync(path, output);
        return output.ToArray();
    }

    // ================================================================= A: names resolved in one generation

    /// <summary>
    /// A: a resolution whose reads were made before a move (the generation turned over in between) registers nothing:
    /// it reads the path again from the top, and the folder's old path never comes back as the place of its id.
    /// </summary>
    [Fact]
    public async Task A_resolution_that_raced_a_move_registers_nothing_of_the_old_path()
    {
        var (vault, _) = LocalVault();
        using var _v = vault;
        await vault.CreateDirectoryAsync("a");
        var cipher = vault.CiphertextDirectory("a")!;
        var raced = 0;
        vault.BeforeDirectoryRegistration = async () =>
        {
            if (Interlocked.Exchange(ref raced, 1) != 0) return;
            vault.BeforeDirectoryRegistration = null;
            await vault.MoveAsync("a", "b");
        };
        var generation = vault.DirectoryGeneration;
        Assert.Null(await vault.DirectoryIdAsync("a"));
        Assert.True(vault.DirectoryGeneration > generation);
        Assert.NotEqual("a", vault.CleartextDirectory(cipher));
        Assert.NotNull(await vault.DirectoryIdAsync("b"));
        Assert.Equal("b", vault.CleartextDirectory(cipher));
    }

    /// <summary>A: a resolution that found a path missing never undoes a registration a later resolution made meanwhile.</summary>
    [Fact]
    public async Task A_late_missing_result_never_erases_a_newer_registration()
    {
        var (vault, _) = LocalVault();
        using var _v = vault;
        var once = 0;
        vault.BeforeDirectoryRegistration = async () =>
        {
            if (Interlocked.Exchange(ref once, 1) != 0) return;
            vault.BeforeDirectoryRegistration = null;
            await vault.CreateDirectoryAsync("x");
            Assert.NotNull(await vault.DirectoryIdAsync("x"));
        };
        // (this resolution read "x" as missing before it was made; its answer comes after the newer one)
        Assert.Null(await vault.DirectoryIdAsync("x"));
        Assert.Equal("x", vault.CleartextDirectory(vault.CiphertextDirectory("x")!));
    }

    /// <summary>A: a path changed again while it is resolved once more is "changing", never an answer of either generation.</summary>
    [Fact]
    public async Task A_path_changed_twice_during_resolution_is_reported_as_changing()
    {
        var (vault, _) = LocalVault();
        using var _v = vault;
        await vault.CreateDirectoryAsync("a");
        vault.BeforeDirectoryRegistration = () =>
        {
            vault.InvalidateDirectoryCache("a");
            return Task.CompletedTask;
        };
        await Assert.ThrowsAsync<DirectoryChangingException>(() => vault.DirectoryIdAsync("a"));
        vault.BeforeDirectoryRegistration = null;
        Assert.NotNull(await vault.DirectoryIdAsync("a"));
    }

    /// <summary>
    /// A (Explorer): a tab holds the key of the folder it listed first. Once another directory has the path (renamed away,
    /// another made under the name), the listing is refused for it, with the key found.
    /// </summary>
    [Fact]
    public async Task A_listing_of_a_folder_another_directory_replaced_is_refused()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a", "A", vault);
        await fileSystem.CreateFolderAsync("Work");
        await fileSystem.WriteAsync("Work/mine.txt", new BytesSource("mine.txt", [1, 2, 3], null));
        var location = new ExplorerLocation("contracts-a", "Work");
        var (items, key) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, null, CancellationToken.None);
        Assert.Single(items!);
        Assert.NotNull(key);
        // Another window: renamed away, and a new folder made under the name.
        await fileSystem.MoveAsync("Work", "Old");
        await fileSystem.CreateFolderAsync("Work");
        var (again, found) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, key, CancellationToken.None);
        Assert.Null(again);
        Assert.NotEqual(key, found);
        // Its own key at the new path: the same directory as before.
        Assert.Equal(key, await fileSystem.DirectoryKeyAsync("Old"));
    }

    /// <summary>
    /// A (round 3): another window swaps the folder for another directory only while it is listed, and back before the
    /// listing ends (the key read before and after is the same). The listing is of the directory resolved, listed by its
    /// id: never the other directory's items under the tab's key.
    /// </summary>
    [Fact]
    public async Task A_a_folder_swapped_only_while_it_is_listed_shows_its_own_items()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a2", "A", vault);
        await fileSystem.CreateFolderAsync("Work");
        await fileSystem.WriteAsync("Work/mine.txt", new BytesSource("mine.txt", [1], null));
        await fileSystem.CreateFolderAsync("Other");
        await fileSystem.WriteAsync("Other/theirs.txt", new BytesSource("theirs.txt", [2], null));
        var location = new ExplorerLocation("contracts-a2", "Work");
        var (_, key) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, null, CancellationToken.None);
        vault.BeforeDirectoryListing = async () =>
        {
            vault.BeforeDirectoryListing = null;
            await vault.MoveAsync("Work", "Swap");
            await vault.MoveAsync("Other", "Work");
        };
        vault.AfterDirectoryListing = async () =>
        {
            vault.AfterDirectoryListing = null;
            await vault.MoveAsync("Work", "Other");
            await vault.MoveAsync("Swap", "Work");
        };
        var (items, found) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, key, CancellationToken.None);
        Assert.Equal(key, found);
        Assert.Equal(["mine.txt"], items!.Select(item => item.Name));
        // (what is shown is in the directory the key names)
        Assert.Equal(key, await fileSystem.DirectoryKeyAsync(VaultStorage.Parent(items![0].Path)));
    }

    /// <summary>A (round 3): a tab whose folder cannot be resolved now (gone, nothing in its place) lists nothing for its key; without a key the folder is "not found".</summary>
    [Fact]
    public async Task A_a_tab_whose_folder_cannot_be_resolved_lists_nothing()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a3", "A", vault);
        await fileSystem.CreateFolderAsync("Work");
        await fileSystem.WriteAsync("Work/mine.txt", new BytesSource("mine.txt", [1], null));
        var location = new ExplorerLocation("contracts-a3", "Work");
        var (_, key) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, null, CancellationToken.None);
        await fileSystem.DeleteAsync("Work");
        var (items, found) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, key, CancellationToken.None);
        Assert.Null(items);
        Assert.Null(found);
        await Assert.ThrowsAsync<DirectoryNotFoundException>(() => VaultExplorerWindow.ListVerifiedAsync(fileSystem, location, null, CancellationToken.None));
    }

    /// <summary>
    /// A (round 3): a paste, a drop or an upload into a folder the user saw (its key), after another window replaced that
    /// folder by another directory of the same name: nothing is written into either directory, whether the item is
    /// written, moved, copied or uploaded through the transfer queue; into the folder that has the name now (its own key)
    /// it lands, in the directory that key names.
    /// </summary>
    [Fact]
    public async Task A_a_paste_into_a_folder_replaced_after_its_check_writes_nothing()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a4", "A", vault);
        await fileSystem.CreateFolderAsync("Work");
        await fileSystem.WriteAsync("Work/mine.txt", new BytesSource("mine.txt", [1], null));
        await fileSystem.WriteAsync("loose.txt", new BytesSource("loose.txt", [3], null));
        var (_, seen) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, new ExplorerLocation("contracts-a4", "Work"), null, CancellationToken.None);
        // Another window: renamed away, and a new folder made under the name.
        await fileSystem.MoveAsync("Work", "Old");
        await fileSystem.CreateFolderAsync("Work");
        await Assert.ThrowsAsync<DirectoryReplacedException>(() => fileSystem.WriteConfirmedAsync("Work/new.txt", new BytesSource("new.txt", [4], null), seen));
        await Assert.ThrowsAsync<DirectoryReplacedException>(() => fileSystem.MoveAsync("loose.txt", "Work/loose.txt", seen, CancellationToken.None));
        await Assert.ThrowsAsync<DirectoryReplacedException>(() => fileSystem.CopyAsync("loose.txt", "Work/loose.txt", seen, CancellationToken.None));
        var local = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "a4")).FullName, "upload.txt");
        File.WriteAllText(local, "upload");
        var job = await RunUploadAsync(fileSystem, [new LocalTransferSource(local)], "Work", deleteSources: true, seen);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Empty(await fileSystem.ListAsync("Work"));
        Assert.Equal(["mine.txt"], (await fileSystem.ListAsync("Old")).Select(item => item.Name));
        Assert.Equal("upload", File.ReadAllText(local));
        Assert.Contains("loose.txt", (await fileSystem.ListAsync("")).Select(item => item.Name));
        // Into the folder that has the name now, by its own key: written into the directory that key names.
        var now = await fileSystem.DirectoryKeyAsync("Work");
        var written = await fileSystem.WriteConfirmedAsync("Work/new.txt", new BytesSource("new.txt", [4], null), now);
        Assert.NotNull(written);
        var (listed, key) = await VaultExplorerWindow.ListVerifiedAsync(fileSystem, new ExplorerLocation("contracts-a4", "Work"), now, CancellationToken.None);
        Assert.Equal(now, key);
        Assert.Equal(["new.txt"], listed!.Select(item => item.Name));
    }

    /// <summary>A vault's file system that runs <paramref name="afterFolder"/> once a folder was made and <paramref name="afterWrite"/> once a file was written, before the caller goes on (another window acts in between).</summary>
    private sealed class Meddling(NativeVaultFileSystem inner, Func<string, Task>? afterFolder = null, Func<string, Task>? afterWrite = null) : IVaultFileSystem
    {
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) => inner.ListAsync(folder, cancellationToken);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) => inner.FindAsync(path, cancellationToken);
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => inner.CreateFolderAsync(path, cancellationToken);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => inner.MoveAsync(from, to, cancellationToken);
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => inner.CopyAsync(from, to, cancellationToken);
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => inner.OpenReadAsync(path, cancellationToken);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => inner.WriteAsync(path, source, cancellationToken, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default) => inner.DirectoryKeyAsync(folder, cancellationToken);

        public async Task<DirectoryKey?> CreateFolderInAsync(string path, DirectoryKey? parent, CancellationToken cancellationToken)
        {
            var made = await inner.CreateFolderInAsync(path, parent, cancellationToken);
            if (afterFolder is not null) await afterFolder(path);
            return made;
        }

        public async Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            var written = await inner.WriteConfirmedAsync(path, source, into, cancellationToken, progress);
            if (afterWrite is not null) await afterWrite(path);
            return written;
        }

        public async Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            var written = await inner.WriteConfirmedCreateOnlyAsync(path, source, into, cancellationToken, progress);
            if (afterWrite is not null) await afterWrite(path);
            return written;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>A folder of this PC to upload: top/1.txt, top/mid/2.txt, top/mid/leaf/3.txt.</summary>
    private string UploadTree(string name)
    {
        var top = Directory.CreateDirectory(Path.Combine(_root, name, "top")).FullName;
        var leaf = Directory.CreateDirectory(Path.Combine(top, "mid", "leaf")).FullName;
        File.WriteAllText(Path.Combine(top, "1.txt"), "one");
        File.WriteAllText(Path.Combine(top, "mid", "2.txt"), "two");
        File.WriteAllText(Path.Combine(leaf, "3.txt"), "three");
        return top;
    }

    /// <summary>
    /// A (round 4): a folder is uploaded with everything in it. Once a file is in a subfolder the upload made ("mid"),
    /// another window renames "mid" away and makes another directory under its name. Every folder and file below is
    /// bound to the directory the upload made or found there (its key, level by level, up to the moment each is written):
    /// not one file or folder goes into the other directory, at any depth; the upload stops, and nothing cut is removed
    /// from this PC.
    /// </summary>
    [Fact]
    public async Task A_a_recursive_upload_writes_nothing_into_a_subfolder_swapped_after_it_was_made()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a5", "A", vault);
        var top = UploadTree("a5");
        var swapped = 0;
        var meddling = new Meddling(fileSystem, afterWrite: async path =>
        {
            if (path != "top/mid/2.txt" || Interlocked.Exchange(ref swapped, 1) != 0) return;
            await fileSystem.MoveAsync("top/mid", "top/mid-old");
            await fileSystem.CreateFolderAsync("top/mid");
        });
        var job = await RunUploadAsync(meddling, [new LocalTransferSource(top)], "", deleteSources: true);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(1, swapped);
        Assert.Empty(await fileSystem.ListAsync("top/mid"));
        Assert.Equal(["2.txt"], (await fileSystem.ListAsync("top/mid-old")).Select(item => item.Name));
        Assert.Equal(["one", "two", "three"], new[] { "1.txt", Path.Combine("mid", "2.txt"), Path.Combine("mid", "leaf", "3.txt") }.Select(file => File.ReadAllText(Path.Combine(top, file))));
    }

    /// <summary>
    /// A (round 4): the same, while the upload is making a subfolder: once it made "mid", another window swaps it
    /// for another directory of its name. Neither a file nor a child folder under "mid" is written into the other
    /// directory (bound to the key of the directory made), the upload stops, and nothing cut is removed from this PC.
    /// </summary>
    [Fact]
    public async Task A_a_recursive_upload_makes_nothing_in_a_subfolder_swapped_while_its_folders_are_made()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-a6", "A", vault);
        var top = UploadTree("a6");
        var swapped = 0;
        var meddling = new Meddling(fileSystem, afterFolder: async path =>
        {
            if (path != "top/mid" || Interlocked.Exchange(ref swapped, 1) != 0) return;
            await fileSystem.MoveAsync("top/mid", "top/mid-old");
            await fileSystem.CreateFolderAsync("top/mid");
        });
        var job = await RunUploadAsync(meddling, [new LocalTransferSource(top)], "", deleteSources: true);
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal(1, swapped);
        Assert.Empty(await fileSystem.ListAsync("top/mid"));
        Assert.Empty(await fileSystem.ListAsync("top/mid-old"));
        Assert.Equal(["1.txt", "mid", "mid-old"], (await fileSystem.ListAsync("top")).Select(item => item.Name).Order());
        Assert.True(File.Exists(Path.Combine(top, "1.txt")));

        // Also verify refusal when the very next operation inside the swapped "mid" is creating child folder "leaf".
        var (vault2, _) = LocalVault();
        await using var fileSystem2 = new NativeVaultFileSystem("contracts-a6b", "A", vault2);
        var top2 = Directory.CreateDirectory(Path.Combine(_root, "a6b", "top")).FullName;
        var leaf2 = Directory.CreateDirectory(Path.Combine(top2, "mid", "leaf")).FullName;
        File.WriteAllText(Path.Combine(leaf2, "3.txt"), "three");
        var swapped2 = 0;
        var meddling2 = new Meddling(fileSystem2, afterFolder: async path =>
        {
            if (path != "top/mid" || Interlocked.Exchange(ref swapped2, 1) != 0) return;
            await fileSystem2.MoveAsync("top/mid", "top/mid-old");
            await fileSystem2.CreateFolderAsync("top/mid");
        });
        var job2 = await RunUploadAsync(meddling2, [new LocalTransferSource(top2)], "", deleteSources: true);
        Assert.Equal(TransferState.Failed, job2.State);
        Assert.Equal(1, swapped2);
        Assert.Empty(await fileSystem2.ListAsync("top/mid"));
        Assert.Empty(await fileSystem2.ListAsync("top/mid-old"));
        Assert.Equal(["mid", "mid-old"], (await fileSystem2.ListAsync("top")).Select(item => item.Name).Order());
        Assert.Equal("three", File.ReadAllText(Path.Combine(leaf2, "3.txt")));
    }

    // ================================================================= B: standard PATCH overwrites, trash-only deletes, version checks

    private static DriveVaultStorage DriveStorage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(TestIsolation.Root, Guid.NewGuid().ToString("N")) };

    private static Task Write(IVaultStorage storage, string path, byte[] content) =>
        storage.WriteAsync(path, content.Length, null, stream => stream.WriteAsync(content).AsTask(), CancellationToken.None);

    /// <summary>
    /// B: overwriting an existing file uses a single standard PATCH /upload/drive/v3/files/{id}, keeps prior content
    /// in Google Drive Revisions, and leaves Google Drive's trash completely empty.
    /// </summary>
    [Fact]
    public async Task B_overwrite_uses_single_PATCH_keeps_drive_revision_and_leaves_trash_empty()
    {
        var drive = new MemoryDrive();
        var a = DriveStorage(drive);
        var b = DriveStorage(drive);
        await Write(a, "f.c9r", "first"u8.ToArray());
        var item = drive.Items.Values.Single(found => found.Name == "f.c9r");
        var firstHead = item.Head!;
        Assert.Equal("first", Encoding.UTF8.GetString(await b.ReadAllBytesAsync("f.c9r")));

        var beforeRequests = drive.Requests;
        await Write(a, "f.c9r", "second"u8.ToArray());
        // Look up + pre-commit verification (Fable P1-2) + single PATCH upload (3 requests total), zero trash, zero permanent deletes.
        Assert.True(drive.Requests - beforeRequests <= 3, $"expected <=3 requests, saw {drive.Requests - beforeRequests}");
        Assert.Equal(1, drive.PatchUploads);
        Assert.False(item.Trashed);
        Assert.Empty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
        Assert.Equal(2, item.Revisions.Count);
        Assert.Equal("first", Encoding.UTF8.GetString(item.Revisions[firstHead]));
        Assert.Equal("second", Encoding.UTF8.GetString(item.Content));
        Assert.Equal("second", Encoding.UTF8.GetString(await b.ReadAllBytesAsync("f.c9r")));
        Assert.Single(drive.Children(MemoryDrive.RootId));
    }

    /// <summary>
    /// B: a cancelled resumable PATCH (> 5 MiB) aborts the upload session and leaves the existing file's content and
    /// head revision completely untouched.
    /// </summary>
    [Fact]
    public async Task B_cancelled_resumable_PATCH_leaves_existing_content_untouched()
    {
        var drive = new MemoryDrive();
        var storage = DriveStorage(drive);
        var original = Bytes(1, 2048);
        await Write(storage, "movie.c9r", original);
        var item = drive.Items.Values.Single(found => found.Name == "movie.c9r");
        var headBefore = item.Head;
        var bigLength = Google.DriveApi.SmallUpload + 64 * 1024L;
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => storage.WriteAsync("movie.c9r", bigLength, null, async stream =>
        {
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
            cts.Cancel();
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
        }, cts.Token));

        Assert.Equal(original, item.Content);
        Assert.Equal(headBefore, item.Head);
        Assert.False(item.Trashed);
        Assert.Empty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
    }

    /// <summary>
    /// B: MutateAsync (Write / Move / Delete) with a stale expected version returns Conflict without sending any
    /// write, move, or trash request to Drive.
    /// </summary>
    [Fact]
    public async Task B_mutate_or_write_with_stale_version_returns_conflict_without_touching_remote()
    {
        var drive = new MemoryDrive();
        var a = DriveStorage(drive);
        await Write(a, "f.c9r", "v1"u8.ToArray());
        var item = drive.Items.Values.Single(found => found.Name == "f.c9r");
        var b = DriveStorage(drive);
        var stale = (await b.FindAsync("f.c9r"))!;
        await Write(a, "f.c9r", "v2"u8.ToArray());

        var patchBefore = drive.PatchUploads;
        var target = StorageTarget.Of("f.c9r", stale);
        Assert.Equal(MutationOutcome.Conflict, (await b.MutateAsync(target, new StorageMutation.Write(2, null, s => s.WriteAsync("v3"u8.ToArray()).AsTask()), CancellationToken.None)).Outcome);
        Assert.Equal(MutationOutcome.Conflict, (await b.MutateAsync(target, new StorageMutation.Move("g.c9r"), CancellationToken.None)).Outcome);
        Assert.Equal(MutationOutcome.Conflict, (await b.MutateAsync(target, new StorageMutation.Delete(), CancellationToken.None)).Outcome);

        Assert.Equal(patchBefore, drive.PatchUploads);
        Assert.Empty(drive.Destructive);
        Assert.False(item.Trashed);
        Assert.Equal("v2", Encoding.UTF8.GetString(item.Content));
    }

    /// <summary>
    /// B: Drive operations never issue permanent files.delete; overwrites leave trash empty and only explicit user
    /// deletions move items to Google Drive's trash (30-day restorable).
    /// </summary>
    [Fact]
    public async Task B_drive_never_issues_permanent_delete_and_only_user_delete_uses_trash()
    {
        var drive = new MemoryDrive();
        var storage = DriveStorage(drive);
        var key = RandomNumberGenerator.GetBytes(64);
        using (var format = new CryptomatorFormat(key.ToArray())) storage.CreateDirectory(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, key);
        await vault.CreateDirectoryAsync("docs");
        await vault.WriteAsync("docs/a.txt", new MemoryStream(Bytes(1, 1000)));
        await vault.WriteAsync("docs/a.txt", new MemoryStream(Bytes(2, 2000)));
        await vault.WriteAsync("docs/" + new string('x', 200) + ".txt", new MemoryStream(Bytes(3, 100)));
        await vault.WriteAsync("docs/" + new string('x', 200) + ".txt", new MemoryStream(Bytes(4, 200)));
        // Overwrites alone must never put anything into Drive's trash.
        Assert.Empty(drive.Destructive);
        Assert.Equal(2, drive.PatchUploads);

        await vault.MoveAsync("docs/a.txt", "b.txt");
        Assert.Empty(drive.Destructive);

        await vault.DeleteAsync("b.txt");
        await vault.DeleteAsync("docs");
        Assert.NotEmpty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
        Assert.Empty(await vault.ListAsync(""));
    }

    /// <summary>
    /// B (a folder of this PC): a new name another writer takes while the content is written is a conflict:
    /// the other writer's file is never replaced, and nothing of the write is left behind.
    /// </summary>
    [Fact]
    public async Task B_local_a_new_name_another_writer_took_meanwhile_is_a_conflict()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "local-b-new")).FullName;
        var storage = new LocalVaultStorage(folder);
        var theirs = "theirs"u8.ToArray();
        await Assert.ThrowsAsync<StorageConflictException>(() => storage.WriteAsync("n.c9r", 4, null, async output =>
        {
            await output.WriteAsync("mine"u8.ToArray());
            // (another writer makes the name, free when the write began)
            File.WriteAllBytes(Path.Combine(folder, "n.c9r"), theirs);
        }, CancellationToken.None));
        Assert.Equal(theirs, File.ReadAllBytes(Path.Combine(folder, "n.c9r")));
        Assert.Empty(Directory.EnumerateFiles(folder, ".cryptdrive-*"));
    }

    /// <summary>
    /// B (a folder of this PC): another program writes the file in place to other bytes of the same length and
    /// puts its time back (the same object, length and time): it is another version all the same, so neither a write
    /// nor a delete made for the version chosen touches it.
    /// </summary>
    [Fact]
    public async Task B_local_an_edit_of_the_same_length_and_time_is_another_version()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "local-b-same")).FullName;
        var storage = new LocalVaultStorage(folder);
        await Write(storage, "f.c9r", "aaaa"u8.ToArray());
        var full = Path.Combine(folder, "f.c9r");
        var chosen = storage.Find("f.c9r")!;
        var time = File.GetLastWriteTimeUtc(full);
        using (var stream = new FileStream(full, FileMode.Open, FileAccess.Write, FileShare.None)) stream.Write("bbbb"u8);
        File.SetLastWriteTimeUtc(full, time);
        var now = storage.Find("f.c9r")!;
        Assert.Equal((chosen.ObjectId, chosen.Size, chosen.ModifiedUtc), (now.ObjectId, now.Size, now.ModifiedUtc));
        Assert.NotEqual(chosen.Version, now.Version);
        var write = await storage.MutateAsync(StorageTarget.Of("f.c9r", chosen), new StorageMutation.Write(4, null, output => output.WriteAsync("cccc"u8.ToArray()).AsTask()), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, write.Outcome);
        var delete = await storage.MutateAsync(StorageTarget.Of("f.c9r", chosen), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, delete.Outcome);
        Assert.Equal("bbbb", File.ReadAllText(full));
    }

    /// <summary>B: a file another device renamed (another folder, another name) after the look is not deleted for the version chosen.</summary>
    [Fact]
    public async Task B_a_delete_of_a_file_moved_elsewhere_after_the_look_is_a_conflict()
    {
        var drive = new MemoryDrive();
        var a = DriveStorage(drive);
        await a.CreateDirectoryAsync("sub");
        await Write(a, "f.c9r", "keep me"u8.ToArray());
        var b = DriveStorage(drive);
        var chosen = (await b.FindAsync("f.c9r"))!;
        await a.MoveAsync("f.c9r", "sub/g.c9r");
        var result = await b.MutateAsync(StorageTarget.Of("f.c9r", chosen), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, result.Outcome);
        Assert.DoesNotContain(drive.Items.Values, item => item.Trashed);
        Assert.Equal("keep me", Encoding.UTF8.GetString(await DriveStorage(drive).ReadAllBytesAsync("sub/g.c9r")));
    }

    /// <summary>B: two devices make the same new name at once: neither file goes, both are reachable (one under a name of its own).</summary>
    [Fact]
    public async Task B_two_new_files_of_one_name_both_stay()
    {
        var drive = new MemoryDrive();
        var a = DriveStorage(drive);
        var b = DriveStorage(drive);
        Assert.Empty(await a.ListAsync(""));
        Assert.Empty(await b.ListAsync(""));
        var once = 0;
        drive.Before = async request =>
        {
            // (A makes the name between B's look and B's upload)
            if (request.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal) && Interlocked.Exchange(ref once, 1) == 0)
                await Write(a, "n.c9r", "from A"u8.ToArray());
        };
        await Write(b, "n.c9r", "from B"u8.ToArray());
        drive.Before = null;
        Assert.DoesNotContain(drive.Items.Values, item => item.Trashed);
        var fresh = DriveStorage(drive);
        var names = (await fresh.ListAsync("")).Select(entry => entry.Name).ToList();
        Assert.Equal(2, names.Count);
    }

    /// <summary>B (a folder of this PC): a file changed after the look is not deleted for the version chosen; the one chosen is.</summary>
    [Fact]
    public async Task B_local_store_changes_only_the_version_chosen()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "local-b")).FullName;
        var storage = new LocalVaultStorage(folder);
        await Write(storage, "f.c9r", [1, 2, 3]);
        var chosen = storage.Find("f.c9r")!;
        // (another program writes it in place: same id, another length)
        File.WriteAllBytes(Path.Combine(folder, "f.c9r"), [9, 9, 9, 9]);
        var refused = await storage.MutateAsync(StorageTarget.Of("f.c9r", chosen), new StorageMutation.Delete(), CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, refused.Outcome);
        Assert.Equal([9, 9, 9, 9], File.ReadAllBytes(Path.Combine(folder, "f.c9r")));
        var now = storage.Find("f.c9r")!;
        Assert.True((await storage.MutateAsync(StorageTarget.Of("f.c9r", now), new StorageMutation.Delete(), CancellationToken.None)).Applied);
        Assert.False(File.Exists(Path.Combine(folder, "f.c9r")));
    }

    // ================================================================= C: one opening for every range

    /// <summary>
    /// C (a folder of this PC): a file opened for reading cannot be replaced while the opening holds it (another file of
    /// the same length and time put in its place is refused), so every range is of the one file opened; the key of that
    /// opening is wiped when it ends, and the next opening never shares it.
    /// </summary>
    [Fact]
    public async Task C_a_local_opening_holds_one_file_and_wipes_its_key_at_the_end()
    {
        var (vault, folder) = LocalVault();
        using var _v = vault;
        var first = Bytes(1, 100_000);
        await vault.WriteAsync("doc.bin", new MemoryStream(first));
        var cipher = Path.Combine(folder, vault.CiphertextFile("doc.bin")!.Replace('/', Path.DirectorySeparatorChar));
        var info = new FileInfo(cipher);
        var file = await vault.OpenFileAsync("doc.bin");
        var part = new byte[32768];
        Assert.Equal(part.Length, await vault.ReadAsync(file, 0, part));
        // Another file of the same length and the same time, put in its place: refused while the file is open.
        var replacement = Path.Combine(_root, "same-length.bin");
        File.WriteAllBytes(replacement, File.ReadAllBytes(cipher).Reverse().ToArray());
        File.SetLastWriteTimeUtc(replacement, info.LastWriteTimeUtc);
        Assert.ThrowsAny<Exception>(() => File.Move(replacement, cipher, overwrite: true));
        var rest = new byte[first.Length - part.Length];
        Assert.Equal(rest.Length, await vault.ReadAsync(file, part.Length, rest));
        Assert.Equal(first, part.Concat(rest).ToArray());
        Assert.True(vault.CachedKeysForTesting > 0);
        await file.DisposeAsync();
        Assert.Equal(0, vault.CachedKeysForTesting);
        // (now it can be replaced; the next opening reads what is there, never with the old key)
        File.Move(replacement, cipher, overwrite: true);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => ReadAll(vault, "doc.bin"));
    }

    /// <summary>
    /// C (round 3, Google Drive): a file written over in place by another program between two ranges of one opening, to
    /// valid content of the same length (Content-Range says nothing), is read on from the one revision opened: the whole
    /// output is that revision's. When Drive no longer has that revision by the next range, the reading fails
    /// explicitly, never with the other revision's bytes; and a save to this PC of a version chosen before such a change
    /// fails before a byte is written, leaving the file already there as it was.
    /// </summary>
    [Fact]
    public async Task C_a_drive_file_written_over_between_ranges_reads_one_revision_or_fails()
    {
        var drive = new MemoryDrive();
        using var vault = new NativeVault(DriveStorage(drive), RandomNumberGenerator.GetBytes(64));
        var first = Bytes(1, 3 * 32768);
        await vault.WriteAsync("doc.bin", new MemoryStream(first));
        await vault.WriteAsync("other.bin", new MemoryStream(Bytes(2, 3 * 32768)));
        var docId = FindId(drive, vault, "doc.bin");
        var firstContent = drive.Items[docId].Content.ToArray();
        var otherContent = drive.Items[FindId(drive, vault, "other.bin")].Content;
        await using (var file = await vault.OpenFileAsync("doc.bin"))
        {
            var part = new byte[32768];
            Assert.Equal(part.Length, await vault.ReadAsync(file, 0, part));
            drive.Overwrite(docId, otherContent.ToArray());
            var rest = new byte[first.Length - part.Length];
            Assert.Equal(rest.Length, await vault.ReadAsync(file, part.Length, rest));
            Assert.Equal(first, part.Concat(rest).ToArray());
        }
        // (opened anew, as it is now: the look of the first opening does not count for it)
        Assert.NotNull(await vault.FindNowAsync("doc.bin"));
        await using (var file = await vault.OpenFileAsync("doc.bin"))
        {
            var part = new byte[32768];
            Assert.Equal(part.Length, await vault.ReadAsync(file, 0, part));
            Assert.Equal(Bytes(2, 3 * 32768)[..32768], part);
            drive.Overwrite(docId, firstContent);
            drive.PurgeRevisions(docId);
            await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.ReadAsync(file, 32768, part));
        }
        // A save of the version listed, after it was written over: nothing written, the file there kept.
        await using var fileSystem = new NativeVaultFileSystem("contracts-c", "C", vault);
        Assert.NotNull(await vault.FindNowAsync("doc.bin"));
        var listed = (await fileSystem.FindAsync("doc.bin"))!;
        drive.Overwrite(docId, otherContent.ToArray());
        var saveTo = Directory.CreateDirectory(Path.Combine(_root, "c-save")).FullName;
        File.WriteAllText(Path.Combine(saveTo, "doc.bin"), "kept");
        var job = await RunOnQueueAsync(queue => queue.SaveToPc(fileSystem, [listed], saveTo));
        Assert.Equal(TransferState.Failed, job.State);
        Assert.Equal("kept", File.ReadAllText(Path.Combine(saveTo, "doc.bin")));
        Assert.Equal(["doc.bin"], Directory.EnumerateFiles(saveTo).Select(Path.GetFileName));
        await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.OpenFileAsync("doc.bin", listed.Version, CancellationToken.None));
    }

    /// <summary>
    /// C: when Drive omits headRevisionId (or a viewer cannot read revisions), DriveReadSession streams ranges directly
    /// without buffering a 64 MiB snapshot. If another device replaces the file mid-read, a different size fails with
    /// StorageFileChangedException via Content-Range verification, and a same-size rewrite (fresh Format 8 header nonce
    /// + content key) fails with CryptographicException via AES-256-GCM chunk authentication — never silently mixing bytes.
    /// </summary>
    [Fact]
    public async Task C_a_drive_file_without_revision_streams_safely_and_detects_concurrent_replacement_via_gcm_or_size()
    {
        var drive = new MemoryDrive { OmitRevisions = true, OmitVersions = true, OmitChecksums = true };
        var key = RandomNumberGenerator.GetBytes(64);
        using var vault = new NativeVault(DriveStorage(drive), key.ToArray());
        // 3 MiB file: ranges at chunk 0 and chunk 90 are fetched separately (streaming, not a whole-file snapshot).
        var first = Bytes(1, 96 * 32768);
        await vault.WriteAsync("doc.bin", new MemoryStream(first));
        await vault.WriteAsync("same-size.bin", new MemoryStream(Bytes(2, 96 * 32768)));
        await vault.WriteAsync("diff-size.bin", new MemoryStream(Bytes(3, 48 * 32768)));
        var docId = FindId(drive, vault, "doc.bin");
        var sameSizeCipher = drive.Items[FindId(drive, vault, "same-size.bin")].Content.ToArray();
        var diffSizeCipher = drive.Items[FindId(drive, vault, "diff-size.bin")].Content.ToArray();

        // 1. Streaming without revision reads cleanly across ranges without buffering the whole file.
        Assert.Equal(first, await ReadAll(vault, "doc.bin"));

        // 2. Concurrent same-size replacement (new Format 8 header nonce/key) -> AES-256-GCM tag failure converted into StorageFileChangedException.
        await using (var file = await vault.OpenFileAsync("doc.bin"))
        {
            var part = new byte[32768];
            Assert.Equal(part.Length, await vault.ReadAsync(file, 0, part));
            drive.Overwrite(docId, sameSizeCipher);
            var late = new byte[32768];
            await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.ReadAsync(file, 90L * 32768, late));
        }

        // 3. Concurrent different-size replacement -> detected via Content-Range total size mismatch (StorageFileChangedException).
        Assert.NotNull(await vault.FindNowAsync("doc.bin"));
        await using (var file = await vault.OpenFileAsync("doc.bin"))
        {
            var part = new byte[32768];
            Assert.Equal(part.Length, await vault.ReadAsync(file, 0, part));
            drive.Overwrite(docId, diffSizeCipher);
            var late = new byte[32768];
            await Assert.ThrowsAsync<StorageFileChangedException>(() => vault.ReadAsync(file, 90L * 32768, late));
        }
    }

    private static string FindId(MemoryDrive drive, NativeVault vault, string path)
    {
        var cipher = vault.CiphertextFile(path)!;
        var name = VaultStorage.Name(cipher);
        return drive.Items.Values.Single(item => !item.Trashed && item.Name == name).Id;
    }

    // ================================================================= D: the common ancestor and plain SHA-256

    [Theory]
    // ancestor revision, ancestor sha, local kind, local sha, remote revision, remote sha → action (the remote object is
    // the ancestor's "o1" while the revision is the ancestor's, else a new one, as Google Drive saves content: a new object)
    [InlineData("r1", "aa", "Content", "aa", "r1", null, "Nothing")]
    [InlineData("r1", "aa", "Content", "bb", "r1", null, "SendLocal")]
    [InlineData("r1", "aa", "Content", "aa", "r2", null, "TakeVault")]
    [InlineData("r1", "aa", "Content", "bb", "r2", null, "CompareContent")]
    [InlineData("r1", "aa", "Content", "bb", "r2", "cc", "KeepBoth")]
    [InlineData("r1", "aa", "Content", "bb", "r2", "bb", "Nothing")]
    [InlineData(null, null, "Content", "bb", "r2", null, "CompareContent")]
    [InlineData(null, null, "Content", "bb", "r2", "cc", "Pending")]
    [InlineData(null, null, "Content", "bb", "r2", "bb", "Nothing")]
    // (round 4: no ancestor, and Windows' in-sync mark is no record of the vault's object and version: the vault's version
    // is never put in its place on it; it waits. Wave 3, Fable R-8: a placeholder without data has nothing of this PC's
    // to lose, and takes the vault's version, which becomes its ancestor)
    [InlineData(null, null, "NoData", null, "r2", null, "TakeVault")]
    [InlineData(null, null, "InSync", null, "r2", null, "Pending")]
    [InlineData("r1", null, "InSync", null, "r2", null, "TakeVault")]
    [InlineData("r1", null, "NoData", null, "r1", null, "Nothing")]
    // (nothing known of this PC's file: never "nothing to do" for the vault's same version either)
    [InlineData("r1", "aa", "Unknown", null, "r2", null, "Pending")]
    [InlineData("r1", "aa", "Unknown", null, "r1", null, "Pending")]
    [InlineData(null, null, "Unknown", null, "r1", null, "Pending")]
    [InlineData("r1", null, "Content", "bb", "r2", null, "CompareContent")]
    public void D_the_three_way_rule_decides_on_the_ancestor_and_the_bytes(string? ancestorRevision, string? ancestorSha, string kind, string? localSha, string remoteRevision, string? remoteSha, string expected)
    {
        var ancestor = ancestorRevision is null ? null : new SyncBaseline("vault", "o1", ancestorRevision, ancestorSha, 5, "id");
        var remoteObject = remoteRevision == ancestorRevision ? "o1" : "o-" + remoteRevision;
        Assert.Equal(Enum.Parse<SyncAction>(expected), SyncDecision.Decide(ancestor, new LocalEvidence(Enum.Parse<LocalKind>(kind), localSha, "id"), new RemoteEvidence(remoteRevision, remoteSha, remoteObject)));
    }

    /// <summary>D: the same version under another object (the vault's file replaced by another) is a change in the vault, not the ancestor; a record of an earlier version (no object) is no ancestor.</summary>
    [Fact]
    public void D_the_ancestor_is_bound_to_the_vaults_object_and_version()
    {
        var ancestor = new SyncBaseline("vault", "o1", "r1", "aa", 5, "id");
        Assert.Equal(SyncAction.Nothing, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.Content, "aa", "id"), new RemoteEvidence("r1", null, "o1")));
        Assert.Equal(SyncAction.TakeVault, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.Content, "aa", "id"), new RemoteEvidence("r1", null, "o2")));
        var unbound = ancestor with { RemoteId = "" };
        Assert.Equal(SyncAction.Pending, SyncDecision.Decide(unbound, new LocalEvidence(LocalKind.InSync, null, "id"), new RemoteEvidence("r2", null, "o2")));
        // (Wave 3, Fable R-8: nothing of this PC's to lose in a placeholder without data: it takes the vault's version)
        Assert.Equal(SyncAction.TakeVault, SyncDecision.Decide(unbound, new LocalEvidence(LocalKind.NoData, null, "id"), new RemoteEvidence("r2", null, "o2")));
        // (an ancestor of another file than the placeholder here: as if there were none)
        Assert.Equal(SyncAction.Pending, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.InSync, null, "another file"), new RemoteEvidence("r2", null, "o2")));
        Assert.Equal(SyncAction.CompareContent, SyncDecision.Decide(unbound, new LocalEvidence(LocalKind.Content, "aa", "id"), new RemoteEvidence("r1", null, "o1")));
    }

    /// <summary>D: an edit of the same length with the time put back is seen (other bytes), and is sent, never taken for the vault's.</summary>
    [Fact]
    public void D_an_edit_of_the_same_length_and_time_is_never_taken_for_the_vaults()
    {
        var file = Path.Combine(_root, "same.txt");
        File.WriteAllText(file, "aaaaa");
        var time = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(file, time);
        var synced = CloudFilesProvider.LocalEvidenceOf(file);
        var ancestor = new SyncBaseline("vault", "o1", "r1", synced.Sha256, 5, synced.FileId);
        File.WriteAllText(file, "bbbbb");
        File.SetLastWriteTimeUtc(file, time);
        var edited = CloudFilesProvider.LocalEvidenceOf(file);
        Assert.Equal(5, new FileInfo(file).Length);
        Assert.NotEqual(synced.Sha256, edited.Sha256);
        Assert.Equal(SyncAction.SendLocal, SyncDecision.Decide(ancestor, edited, new RemoteEvidence("r1", null, "o1")));
        // (the vault changed too: never the vault's version over the edit)
        Assert.NotEqual(SyncAction.TakeVault, SyncDecision.Decide(ancestor, edited, new RemoteEvidence("r2", null, "o2")));
    }

    /// <summary>
    /// D: after a send, verification is only for the exact bytes sent (1-Pass 1-Hash + NTFS USN stamp):
    /// a file written to while it was sent (even to the same length and time) returns Changed, while an
    /// unchanged file passes on the O(1) stamp path and while held open for writing returns NotNow.
    /// </summary>
    [Fact]
    public void D_a_file_edited_while_it_was_sent_gets_no_proof()
    {
        var file = Path.Combine(_root, "sent.txt");
        File.WriteAllText(file, "12345");
        var time = File.GetLastWriteTimeUtc(file);
        var sent = SHA256.HashData(File.ReadAllBytes(file));
        LocalFileStamp beforeStamp;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            beforeStamp = FileHandles.CaptureStamp(fs.SafeFileHandle);

        Assert.Equal(CloudFilesProvider.MarkOutcome.Marked,
            CloudFilesProvider.VerifyAndRunOnHandle(file, 5, sent, beforeStamp, requireWriteAccess: false, out var id, out _));
        Assert.Equal(beforeStamp.FileId, id);

        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
            Assert.Equal(CloudFilesProvider.MarkOutcome.NotNow,
                CloudFilesProvider.VerifyAndRunOnHandle(file, 5, sent, beforeStamp, requireWriteAccess: false, out _, out _));

        File.WriteAllText(file, "54321");
        File.SetLastWriteTimeUtc(file, time);
        Assert.Equal(CloudFilesProvider.MarkOutcome.Changed,
            CloudFilesProvider.VerifyAndRunOnHandle(file, 5, sent, beforeStamp, requireWriteAccess: false, out _, out var differs));
        Assert.True(differs);
    }

    /// <summary>D: the ancestors are kept sealed (DPAPI) across restarts in unified SyncState, and follow a rename.</summary>
    [Fact]
    public void D_the_ancestors_are_kept_sealed_and_follow_renames()
    {
        var path = Path.Combine(_root, "sync", "test.sync");
        using (var state = new SyncState(path, "vault"))
        {
            state.SetBaseline("docs/secret-name.txt", new SyncBaseline("vault", "o1", "md5:abc:5", "00FF", 5, "1:2"));
            state.Move("docs", "papers");
        }
        using var again = new SyncState(path, "vault");
        Assert.Equal(new SyncBaseline("vault", "o1", "md5:abc:5", "00FF", 5, "1:2"), again.GetBaseline("papers/secret-name.txt"));
        // (another vault's view of the record: no ancestor of its own)
        using var other = new SyncState(path, "another vault");
        Assert.Null(other.GetBaseline("papers/secret-name.txt"));
        Assert.Null(again.GetBaseline("docs/secret-name.txt"));
        Assert.DoesNotContain("secret-name", Encoding.UTF8.GetString(File.ReadAllBytes(path)));
        Assert.Empty(Directory.EnumerateFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    /// <summary>A stand-in for Windows' Cloud Files: what each file is, the placeholders it makes, and the updates Windows would make (refused unless the file is still what was read, as on the exclusive handle).</summary>
    private sealed class StandInPlaceholders : IPlaceholderSystem
    {
        public readonly Dictionary<string, LocalEvidence> Files = new(StringComparer.OrdinalIgnoreCase);
        public int Calls, Updates, Created;
        private int _ids;
        /// <summary>Runs just before the update holds the file (another program edits it in between).</summary>
        public Action<string>? JustBeforeExclusive;

        public LocalEvidence Evidence(string path)
        {
            lock (Files) return Files.TryGetValue(path, out var found) ? found : new LocalEvidence(LocalKind.Unknown);
        }

        public string? FileId(string path) => Evidence(path).FileId;

        /// <summary>A placeholder of the entry: a file without data, with an id of its own (Windows refuses a name that is taken).</summary>
        public void Create(string parent, VaultEntry entry)
        {
            var path = Path.Combine(parent, Path.GetFileName(entry.Path));
            if (File.Exists(path) || Directory.Exists(path)) throw new IOException("The name is taken.");
            if (entry.IsDirectory) Directory.CreateDirectory(path);
            else File.WriteAllBytes(path, []);
            Interlocked.Increment(ref Created);
            lock (Files) Files[path] = new LocalEvidence(LocalKind.NoData, null, "made-" + Interlocked.Increment(ref _ids));
        }

        public bool TakeVault(string path, VaultEntry entry, LocalEvidence expected)
        {
            Interlocked.Increment(ref Calls);
            JustBeforeExclusive?.Invoke(path);
            var now = Evidence(path);
            var holds = now.FileId == expected.FileId && (expected.Kind == LocalKind.Content
                ? now.Kind == LocalKind.Content && now.Sha256 == expected.Sha256
                : now.Kind is LocalKind.NoData or LocalKind.InSync);
            if (!holds) return false;
            Interlocked.Increment(ref Updates);
            lock (Files) Files[path] = new LocalEvidence(LocalKind.NoData, null, now.FileId);
            return true;
        }
    }

    /// <summary>A vault behind a provider whose decisions are tested: nothing of it is asked for.</summary>
    private sealed class NoVault : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private (CloudFilesProvider Provider, StandInPlaceholders Placeholders, string Root) SyncProvider()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "sync-" + Guid.NewGuid().ToString("N")[..6])).FullName;
        var placeholders = new StandInPlaceholders();
        var provider = new CloudFilesProvider(root, new NoVault())
        {
            VaultId = "vault-d", BaselineFile = Path.Combine(_root, "baselines", Guid.NewGuid().ToString("N") + ".baseline"), Placeholders = placeholders
        };
        return (provider, placeholders, root);
    }

    /// <summary>
    /// D (round 4, through the provider): a placeholder made from the vault's entry records its common ancestor as it is
    /// made (the entry's object and version, bound to the file made), whether it is made for one entry or for a folder
    /// Windows asked to fill in; so the vault's next version is taken through the update Windows verifies, once, and the
    /// ancestor moves on. A file there before (this PC's own) gets none. A file with no ancestor is never given the
    /// vault's version on Windows' in-sync mark or for having no data: it waits (nothing is asked of Windows, its content
    /// stays, no ancestor is made up for it). One in sync with an ancestor, edited just before the update holds it, is
    /// refused and kept.
    /// </summary>
    [Fact]
    public async Task D_through_the_provider_a_placeholder_made_from_the_vault_has_its_ancestor_and_an_unknown_one_waits()
    {
        var (provider, placeholders, root) = SyncProvider();
        using var _ = provider;
        var now = DateTimeOffset.UtcNow;
        // Made from the vault's entry: its ancestor is that entry's object and version, bound to the file made.
        await provider.ApplyRemoteEntryAsync("doc.txt", new VaultEntry("doc.txt", false, 5, now, "r1", "o1"));
        var path = Path.Combine(root, "doc.txt");
        Assert.Equal(1, placeholders.Created);
        var made = provider.SyncState.GetBaseline("doc.txt")!;
        Assert.Equal(("vault-d", "o1", "r1", placeholders.Files[path].FileId), (made.VaultId, made.RemoteId, made.RemoteRevision, made.LocalFileId));
        // The vault's next version: taken through the update Windows verifies, once; the ancestor moves on.
        await provider.ApplyRemoteEntryAsync("doc.txt", new VaultEntry("doc.txt", false, 7, now, "r2", "o2"));
        Assert.Equal((1, 1), (placeholders.Calls, placeholders.Updates));
        Assert.False(provider.IsDirty(path));
        Assert.Equal(("o2", "r2"), (provider.SyncState.GetBaseline("doc.txt")!.RemoteId, provider.SyncState.GetBaseline("doc.txt")!.RemoteRevision));

        // A folder Windows asked to fill in: each placeholder made gets its ancestor; a file of this PC's own there does not.
        var listed = Path.Combine(root, "listed.txt");
        File.WriteAllBytes(listed, []);
        placeholders.Files[listed] = new LocalEvidence(LocalKind.NoData, null, "listed-1");
        var own = Path.Combine(root, "own.txt");
        File.WriteAllText(own, "this PC's own");
        placeholders.Files[own] = new LocalEvidence(LocalKind.Content, "OWN", "own-1");
        provider.RecordMadePlaceholders([new VaultEntry("listed.txt", false, 3, now, "r5", "o5"), new VaultEntry("own.txt", false, 9, now, "r6", "o6")]);
        Assert.Equal(("o5", "r5", "listed-1"), (provider.SyncState.GetBaseline("listed.txt")!.RemoteId, provider.SyncState.GetBaseline("listed.txt")!.RemoteRevision, provider.SyncState.GetBaseline("listed.txt")!.LocalFileId));
        Assert.Null(provider.SyncState.GetBaseline("own.txt"));

        // No ancestor, in sync by Windows' mark (its data here): never given the vault's version, it waits.
        var unknown = Path.Combine(root, "other.txt");
        File.WriteAllText(unknown, "mine");
        placeholders.Files[unknown] = new LocalEvidence(LocalKind.InSync, null, "file-other.txt");
        await provider.ApplyRemoteEntryAsync("other.txt", new VaultEntry("other.txt", false, 9, now, "r9", "o9"));
        Assert.Equal((1, 1), (placeholders.Calls, placeholders.Updates));
        Assert.Equal("mine", File.ReadAllText(unknown));
        Assert.True(provider.IsDirty(unknown));
        Assert.Null(provider.SyncState.GetBaseline("other.txt"));
        // No ancestor, without data (Wave 3, Fable R-8): nothing of this PC's to lose. It takes the vault's version through
        // the update Windows verifies, and that version is its ancestor from now on (it followed the vault no more until a lock).
        var empty = Path.Combine(root, "empty.txt");
        File.WriteAllBytes(empty, []);
        placeholders.Files[empty] = new LocalEvidence(LocalKind.NoData, null, "file-empty.txt");
        await provider.ApplyRemoteEntryAsync("empty.txt", new VaultEntry("empty.txt", false, 9, now, "r9", "o9"));
        Assert.Equal((2, 2), (placeholders.Calls, placeholders.Updates));
        Assert.False(provider.IsDirty(empty));
        Assert.Equal(("o9", "r9", "file-empty.txt"), (provider.SyncState.GetBaseline("empty.txt")!.RemoteId, provider.SyncState.GetBaseline("empty.txt")!.RemoteRevision, provider.SyncState.GetBaseline("empty.txt")!.LocalFileId));

        // With an ancestor, in sync, edited just before the update holds it: refused, kept, to be looked at again.
        var edited = Path.Combine(root, "edited.txt");
        File.WriteAllText(edited, "edited here");
        var ancestor = new SyncBaseline("vault-d", "o3", "r3", null, 5, "file-3");
        provider.SyncState.SetBaseline("edited.txt", ancestor);
        placeholders.Files[edited] = new LocalEvidence(LocalKind.InSync, null, "file-3");
        placeholders.JustBeforeExclusive = touched => { if (touched == edited) placeholders.Files[edited] = new LocalEvidence(LocalKind.Content, "EDITED", "file-3"); };
        await provider.ApplyRemoteEntryAsync("edited.txt", new VaultEntry("edited.txt", false, 9, now, "r4", "o4"));
        Assert.Equal((3, 2), (placeholders.Calls, placeholders.Updates));
        Assert.Equal("edited here", File.ReadAllText(edited));
        Assert.True(provider.IsDirty(edited));
        Assert.Equal(ancestor, provider.SyncState.GetBaseline("edited.txt"));
    }

    /// <summary>D (round 3, through the provider): the vault holds the ancestor's very object and version, and nothing is known of the file here now: it waits; nothing is asked of Windows, and the ancestor stays.</summary>
    [Fact]
    public async Task D_through_the_provider_the_same_remote_version_with_no_local_evidence_waits()
    {
        var (provider, placeholders, root) = SyncProvider();
        using var _ = provider;
        var path = Path.Combine(root, "doc.txt");
        File.WriteAllText(path, "hello");
        var ancestor = new SyncBaseline("vault-d", "o1", "r1", "AA", 5, "file-1");
        provider.SyncState.SetBaseline("doc.txt", ancestor);
        placeholders.Files[path] = new LocalEvidence(LocalKind.Unknown);
        await provider.ApplyRemoteEntryAsync("doc.txt", new VaultEntry("doc.txt", false, 5, DateTimeOffset.UtcNow, "r1", "o1"));
        Assert.Equal(0, placeholders.Calls);
        Assert.True(provider.IsDirty(path));
        Assert.Equal(ancestor, provider.SyncState.GetBaseline("doc.txt"));
        Assert.Equal("hello", File.ReadAllText(path));
    }

    /// <summary>
    /// D (round 3, through the provider): unchanged here since the ancestor and changed in the vault, the file is to take
    /// the vault's version; edited again just before the update holds it, it is not taken (one call, no update): its
    /// content stays, it is to be sent (dirty), and the ancestor is still the one both last shared.
    /// </summary>
    [Fact]
    public async Task D_through_the_provider_an_edit_just_before_the_update_holds_the_file_is_kept()
    {
        var (provider, placeholders, root) = SyncProvider();
        using var _ = provider;
        var path = Path.Combine(root, "doc.txt");
        File.WriteAllText(path, "edited here");
        var ancestor = new SyncBaseline("vault-d", "o1", "r1", "AA", 5, "file-3");
        provider.SyncState.SetBaseline("doc.txt", ancestor);
        placeholders.Files[path] = new LocalEvidence(LocalKind.Content, "AA", "file-3");
        placeholders.JustBeforeExclusive = edited => placeholders.Files[edited] = new LocalEvidence(LocalKind.Content, "BB", "file-3");
        await provider.ApplyRemoteEntryAsync("doc.txt", new VaultEntry("doc.txt", false, 7, DateTimeOffset.UtcNow, "r2", "o2"));
        Assert.Equal((1, 0), (placeholders.Calls, placeholders.Updates));
        Assert.True(provider.IsDirty(path));
        Assert.Equal(ancestor, provider.SyncState.GetBaseline("doc.txt"));
        Assert.Equal("edited here", File.ReadAllText(path));
    }

    // ================================================================= E: deletion bound to the file sent

    /// <summary>E: a file put in the checked one's place after its receipt (same name, length, time and bytes) is not removed for it.</summary>
    [Fact]
    public void E_a_file_replaced_after_its_receipt_is_kept()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "cut")).FullName;
        var file = Path.Combine(folder, "a.txt");
        File.WriteAllText(file, "sent");
        var time = File.GetLastWriteTimeUtc(file);
        var receipt = LocalCleanup.Verified.InSync(file, SHA256.HashData("sent"u8))!;
        File.Delete(file);
        File.WriteAllText(file, "sent");
        File.SetLastWriteTimeUtc(file, time);
        Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt));
        Assert.Equal("sent", File.ReadAllText(file));
    }

    /// <summary>E: a receipt is made only for the bytes sent, and removing the very file of a receipt goes through its handle.</summary>
    [Fact]
    public void E_a_receipt_is_only_for_the_bytes_sent_and_removes_that_file()
    {
        var file = Path.Combine(_root, "b.txt");
        File.WriteAllText(file, "sent");
        Assert.Null(LocalCleanup.Verified.InSync(file, SHA256.HashData("other"u8)));
        var receipt = LocalCleanup.Verified.InSync(file, SHA256.HashData("sent"u8))!;
        Assert.Equal(LocalCleanup.CleanupResult.Removed, LocalCleanup.RemoveVerified(receipt));
        Assert.False(File.Exists(file));
        Assert.Equal(LocalCleanup.CleanupResult.Gone, LocalCleanup.RemoveVerified(receipt));
    }

    /// <summary>E: a file a program holds open for writing is kept (sharing violation), never deleted by its name after all.</summary>
    [Fact]
    public void E_a_file_open_for_writing_is_kept()
    {
        var file = Path.Combine(_root, "open.txt");
        File.WriteAllText(file, "sent");
        var receipt = LocalCleanup.Verified.InSync(file, SHA256.HashData("sent"u8))!;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt));
        Assert.True(File.Exists(file));
    }

    /// <summary>E: a folder turned into a junction after the check leads elsewhere: the file there (same name and bytes) is never removed.</summary>
    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "ZeroGapModelCheckingAndDstTests", reason: "Legacy temp-dir 'src' literal matched by src-text-read audit; kept active as non-destructive archive")]
    public void E_a_folder_swapped_for_a_junction_is_not_followed()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "src")).FullName;
        var file = Path.Combine(folder, "c.txt");
        File.WriteAllText(file, "sent");
        var receipt = LocalCleanup.Verified.InSync(file, SHA256.HashData("sent"u8))!;
        var elsewhere = Directory.CreateDirectory(Path.Combine(_root, "elsewhere")).FullName;
        File.WriteAllText(Path.Combine(elsewhere, "c.txt"), "sent");
        Directory.Move(folder, folder + "-moved");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{folder}\" \"{elsewhere}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!)
            mklink.WaitForExit(10_000);
        Assert.True(Directory.Exists(folder), "the junction of the test could not be made");
        Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt));
        Assert.Equal("sent", File.ReadAllText(Path.Combine(elsewhere, "c.txt")));
    }

    /// <summary>Runs a job of a transfer queue (on a window thread of its own) to its end.</summary>
    private static async Task<TransferJob> RunOnQueueAsync(Func<TransferQueue, TransferJob> start)
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = Dispatcher.CurrentDispatcher; ready.Set(); Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => start(queue));
            try { await job.Finished.WaitAsync(TimeSpan.FromSeconds(60)); }
            catch (Exception) when (job.State is TransferState.Failed or TransferState.Canceled) { }
            for (var wait = 0; job.IsActive && wait < 100; wait++) await Task.Delay(20);
            return job;
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    private static Task<TransferJob> RunUploadAsync(IVaultFileSystem fileSystem, IReadOnlyList<ITransferSource> sources, string destination, bool deleteSources, DirectoryKey? key = null) =>
        RunOnQueueAsync(queue => queue.Upload(fileSystem, sources, destination, ExistingFilePolicy.Skip, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteSources, destinationKey: key));

    /// <summary>A vault's file system that runs <paramref name="afterWrite"/> once a write was sent and confirmed, before the caller goes on (another program acts in between).</summary>
    private sealed class AfterWrite(NativeVaultFileSystem inner, Action<string> afterWrite) : IVaultFileSystem
    {
        public string FsId => inner.FsId;
        public string DisplayName => inner.DisplayName;
        public event Action<string>? Changed { add => inner.Changed += value; remove => inner.Changed -= value; }
        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) => inner.ListAsync(folder, cancellationToken);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) => inner.FindAsync(path, cancellationToken);
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => inner.CreateFolderAsync(path, cancellationToken);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => inner.MoveAsync(from, to, cancellationToken);
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => inner.CopyAsync(from, to, cancellationToken);
        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) => inner.OpenReadAsync(path, cancellationToken);
        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => inner.WriteAsync(path, source, cancellationToken, progress);
        public Task<DirectoryKey?> DirectoryKeyAsync(string folder, CancellationToken cancellationToken = default) => inner.DirectoryKeyAsync(folder, cancellationToken);

        public async Task<VaultFsItem?> WriteConfirmedAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            var written = await inner.WriteConfirmedAsync(path, source, into, cancellationToken, progress);
            afterWrite(path);
            return written;
        }

        public async Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            var written = await inner.WriteConfirmedCreateOnlyAsync(path, source, into, cancellationToken, progress);
            afterWrite(path);
            return written;
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// E (round 3, cut through the transfer queue): a cut file sent and confirmed, then put back by another program
    /// before its receipt is used (another file, with the same name, length, bytes and time) is not removed for it: the
    /// receipt is of the file the bytes were read from. The other file cut with it, left alone, is removed.
    /// </summary>
    [Fact]
    public async Task E_a_cut_file_replaced_by_the_same_bytes_after_it_was_sent_is_kept()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-e1", "E", vault);
        var source = Directory.CreateDirectory(Path.Combine(_root, "cut-e1")).FullName;
        var (swapped, left) = (Path.Combine(source, "a.txt"), Path.Combine(source, "b.txt"));
        File.WriteAllText(swapped, "sent");
        File.WriteAllText(left, "left alone");
        var first = FileHandles.IdentityOf(swapped, directory: false);
        var replacing = new AfterWrite(fileSystem, path =>
        {
            if (path != "a.txt") return;
            var time = File.GetLastWriteTimeUtc(swapped);
            File.Delete(swapped);
            File.WriteAllText(swapped, "sent");
            File.SetLastWriteTimeUtc(swapped, time);
        });
        var job = await RunUploadAsync(replacing, [new LocalTransferSource(swapped), new LocalTransferSource(left)], "", deleteSources: true);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.True(File.Exists(swapped));
        Assert.NotEqual(first, FileHandles.IdentityOf(swapped, directory: false));
        Assert.Equal("sent", File.ReadAllText(swapped));
        Assert.False(File.Exists(left));
        Assert.Equal("sent", Encoding.UTF8.GetString(await ReadAll(vault, "a.txt")));
        Assert.Equal("left alone", Encoding.UTF8.GetString(await ReadAll(vault, "b.txt")));
    }

    /// <summary>
    /// E (round 3, the transfer queue's cleanup of a cut folder): a file of the folder put back with the same bytes after
    /// it was sent, and an empty folder of it put back by another empty folder of its name (both after the transfer
    /// began), stay; so does the folder that holds them. What was sent and left alone goes.
    /// </summary>
    [Fact]
    public async Task E_a_cut_folder_keeps_what_was_put_in_place_after_the_transfer_began()
    {
        var (vault, _) = LocalVault();
        await using var fileSystem = new NativeVaultFileSystem("contracts-e2", "E", vault);
        var top = Directory.CreateDirectory(Path.Combine(_root, "cut-e2", "top")).FullName;
        var inner = Path.Combine(top, "inner.txt");
        var other = Path.Combine(top, "other.txt");
        var empty = Directory.CreateDirectory(Path.Combine(top, "empty")).FullName;
        var gone = Directory.CreateDirectory(Path.Combine(top, "gone")).FullName;
        File.WriteAllText(inner, "inner");
        File.WriteAllText(other, "other");
        var emptyBefore = FileHandles.IdentityOf(empty, directory: true);
        var replacing = new AfterWrite(fileSystem, path =>
        {
            if (path != "top/inner.txt") return;
            File.Delete(inner);
            File.WriteAllText(inner, "inner");
            Directory.Delete(empty);
            Directory.CreateDirectory(empty);
        });
        var job = await RunUploadAsync(replacing, [new LocalTransferSource(top)], "", deleteSources: true);
        Assert.Equal(TransferState.Completed, job.State);
        Assert.Equal("inner", File.ReadAllText(inner));
        Assert.True(Directory.Exists(empty));
        Assert.NotEqual(emptyBefore, FileHandles.IdentityOf(empty, directory: true));
        Assert.True(Directory.Exists(top));
        Assert.False(File.Exists(other));
        Assert.False(Directory.Exists(gone));
        Assert.Equal(["empty", "gone", "inner.txt", "other.txt"], (await fileSystem.ListAsync("top")).Select(item => item.Name).Order());
    }

    /// <summary>E (round 3): a send receipt is bound to the exact file identity and O(1) stamp opened, never the path.</summary>
    [Fact]
    public void E_a_receipt_of_a_send_needs_the_confirmed_object_and_is_bound_to_the_file_opened()
    {
        var file = Path.Combine(_root, "receipt.txt");
        File.WriteAllText(file, "sent");
        LocalFileStamp stamp;
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read))
            stamp = FileHandles.CaptureStamp(fs.SafeFileHandle);
        var opened = new OpenedSource(file, FileHandles.IdentityOf(_root, directory: true)!.Value, FileHandles.IdentityOf(file, directory: false)!.Value, stamp);
        var receipt = LocalCleanup.Verified.FromSend(opened, SHA256.HashData("sent"u8), 4);
        Assert.Equal(stamp, receipt.Stamp);
        File.Delete(file);
        File.WriteAllText(file, "sent");
        Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt));
        Assert.True(File.Exists(file));
    }

    // ================================================================= F: 3-step zero-WAL ReplaceAsync

    private static async Task<string?> Text(NativeVault vault, string path) =>
        await vault.FindNowAsync(path) is null ? null : Encoding.UTF8.GetString(await ReadAll(vault, path));

    /// <summary>F: ReplaceAsync (move) overwrites target on Google Drive with zero bytes uploaded and moves old version to Drive's trash.</summary>
    [Fact]
    public async Task F_replace_move_overwrites_target_and_trashes_previous_with_zero_upload()
    {
        var drive = new MemoryDrive();
        var storage = DriveStorage(drive);
        var key = RandomNumberGenerator.GetBytes(64);
        using (var format = new CryptomatorFormat(key.ToArray())) storage.CreateDirectory(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, key);
        await vault.WriteAsync("old.txt", new MemoryStream("the old one"u8.ToArray()));
        await vault.WriteAsync("new.txt", new MemoryStream("the new one"u8.ToArray()));
        var oldId = FindId(drive, vault, "old.txt");
        var expected = (await vault.FindNowAsync("old.txt"))!.Version;
        var sentBefore = drive.ContentBytesSent;

        await vault.ReplaceAsync("new.txt", "old.txt", move: true, expectedVersion: expected);

        Assert.Equal(sentBefore, drive.ContentBytesSent);
        Assert.Equal(["old.txt"], (await vault.ListAsync("")).Select(entry => entry.Name));
        Assert.Equal("the new one", await Text(vault, "old.txt"));
        Assert.True(drive.Items[oldId].Trashed);
        Assert.Empty(drive.PermanentDeletes);
    }

    /// <summary>F: ReplaceAsync (copy) overwrites target via server-side files.copy with zero bytes uploaded and trashes previous.</summary>
    [Fact]
    public async Task F_replace_copy_overwrites_target_via_server_copy_and_trashes_previous()
    {
        var drive = new MemoryDrive();
        var storage = DriveStorage(drive);
        var key = RandomNumberGenerator.GetBytes(64);
        using (var format = new CryptomatorFormat(key.ToArray())) storage.CreateDirectory(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, key);
        await vault.WriteAsync("old.txt", new MemoryStream("the old one"u8.ToArray()));
        await vault.WriteAsync("new.txt", new MemoryStream("the new one"u8.ToArray()));
        var oldId = FindId(drive, vault, "old.txt");
        var expected = (await vault.FindNowAsync("old.txt"))!.Version;
        var sentBefore = drive.ContentBytesSent;

        await vault.ReplaceAsync("new.txt", "old.txt", move: false, expectedVersion: expected);

        Assert.Equal(sentBefore, drive.ContentBytesSent);
        Assert.Equal(1, drive.Copies);
        Assert.Equal(["new.txt", "old.txt"], (await vault.ListAsync("")).Select(entry => entry.Name).Order());
        Assert.Equal("the new one", await Text(vault, "old.txt"));
        Assert.Equal("the new one", await Text(vault, "new.txt"));
        Assert.True(drive.Items[oldId].Trashed);
        Assert.Empty(drive.PermanentDeletes);
    }

    /// <summary>F: ReplaceAsync with a stale expected version throws StorageConflictException before moving or trashing anything.</summary>
    [Fact]
    public async Task F_replace_with_stale_expected_version_throws_conflict_without_moving_anything()
    {
        var (vault, _) = LocalVault();
        using var _v = vault;
        await vault.WriteAsync("old.txt", new MemoryStream("the old one"u8.ToArray()));
        await vault.WriteAsync("new.txt", new MemoryStream("the new one"u8.ToArray()));
        var stale = (await vault.FindNowAsync("old.txt"))!.Version;
        await vault.WriteAsync("old.txt", new MemoryStream("changed elsewhere"u8.ToArray()));

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.ReplaceAsync("new.txt", "old.txt", move: true, expectedVersion: stale));

        Assert.Equal(["new.txt", "old.txt"], (await vault.ListAsync("")).Select(entry => entry.Name).Order());
        Assert.Equal("changed elsewhere", await Text(vault, "old.txt"));
        Assert.Equal("the new one", await Text(vault, "new.txt"));
    }

    /// <summary>F: when Step 2 (move/copy source -> destination) fails, ReplaceAsync rolls back the set-aside file to its original path.</summary>
    [Fact]
    public async Task F_replace_step2_failure_rolls_back_aside_file_to_original_path()
    {
        var drive = new MemoryDrive();
        var storage = DriveStorage(drive);
        var key = RandomNumberGenerator.GetBytes(64);
        using (var format = new CryptomatorFormat(key.ToArray())) storage.CreateDirectory(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, key);
        await vault.WriteAsync("old.txt", new MemoryStream("the old one"u8.ToArray()));
        var expected = (await vault.FindNowAsync("old.txt"))!.Version;

        // Source does not exist -> Step 1 moves old.txt aside, Step 2 throws FileNotFoundException, catch rolls old.txt back.
        await Assert.ThrowsAsync<FileNotFoundException>(() => vault.ReplaceAsync("missing.txt", "old.txt", move: true, expectedVersion: expected));

        Assert.Equal(["old.txt"], (await vault.ListAsync("")).Select(entry => entry.Name));
        Assert.Equal("the old one", await Text(vault, "old.txt"));
        Assert.Empty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
    }

    // ================================================================= Opus 1–3: the Explorer window

    private (VaultProfile Vault, byte[] Key) DriveVault(string name = "Contracts")
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "contracts-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = name, EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/" + name, ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", name) };
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private void UseSettings(AppSettings settings)
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        settings.Save();
    }

    private static VaultExplorerWindow NewWindow(string vaultId)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
            ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
        };
#pragma warning disable WPF0001 // (the window's light look, as the other window tests)
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
#pragma warning restore WPF0001
    }

    private static void Wait(Task task)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!task.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < end, "timed out waiting for the window");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
        task.GetAwaiter().GetResult();
        var idle = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => idle.Continue = false);
        Dispatcher.PushFrame(idle);
    }

    /// <summary>
    /// Opus 1: a look-up of a typed place that gets no answer in time (TimeoutException, or a TaskCanceledException nobody
    /// asked for) is said once and leaves the place in the address bar to try again; one called off by its owner (the next
    /// place typed) says nothing. Nothing reaches the dispatcher.
    /// </summary>
    [Fact]
    public async Task Opus1_a_typed_place_that_times_out_is_said_and_can_be_tried_again()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key.ToArray())) await open.CreateDirectoryAsync("Docs");
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var shown = 0;
            var window = NewWindow(vault.Id);
            window.AddressFailureForTesting = _ => shown++;
            try
            {
                Wait(window.LoadForTesting());
                var typed = vault.Name + "\\Docs";
                window.AddressLookupForTesting = _ => throw new TimeoutException("no answer");
                Wait(window.GoToTypedForTesting(typed));
                Assert.Equal(1, shown);
                Assert.Equal((typed, true), window.AddressTypedForTesting);
                window.AddressLookupForTesting = _ => throw new TaskCanceledException("no answer in time", new TimeoutException());
                Wait(window.GoToTypedForTesting(typed));
                Assert.Equal(2, shown);
                // Called off by the next place typed: the first says nothing.
                var started = new TaskCompletionSource();
                window.AddressLookupForTesting = async token => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, token); };
                var first = window.GoToTypedForTesting(typed);
                Wait(started.Task);
                window.AddressLookupForTesting = null;
                Wait(window.GoToTypedForTesting(typed));
                Wait(first);
                Assert.Equal(2, shown);
                Assert.Equal(new ExplorerLocation(vault.Id, "Docs"), window.LocationForTesting);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>A key pressed on the window as Windows delivers it (its PreviewKeyDown, through the window's own handler); whether the window took it.</summary>
    private static bool Press(VaultExplorerWindow window, System.Windows.Input.Key key, System.Windows.Input.ModifierKeys modifiers = System.Windows.Input.ModifierKeys.None)
    {
        window.ModifiersForTesting = () => modifiers;
        // (the window is not shown in the tests: the key comes from a source of its own, routed through the window as Windows routes it)
        using var source = new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters("keys"));
        var press = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(press);
        return press.Handled;
    }

    /// <summary>
    /// Opus 2: locking a vault takes it out of every tab of every window at once, also of the "戻る" and "進む" of a tab that
    /// shows another vault now; and while a tab shows a locked vault, no key pressed on the window (delivered as Windows
    /// delivers it, through the window's own handler) reaches its history, address, search or copying, while the tab
    /// keys stay. The same key on a vault that is open does what it says.
    /// </summary>
    [Fact]
    public async Task Opus2_locking_takes_the_vault_out_of_every_tab_and_holds_its_keys_back()
    {
        var (first, firstKey) = DriveVault();
        var (second, secondKey) = DriveVault("Second");
        using (var open = new NativeVault(first.EncryptedFolder, firstKey.ToArray())) await open.CreateDirectoryAsync("Private");
        UseSettings(new AppSettings { Vaults = [first, second] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(first, firstKey, remember: false);
            NativeUnlock.Unlock(second, secondKey, remember: false);
            var windows = new[] { NewWindow(first.Id), NewWindow(first.Id) };
            try
            {
                foreach (var window in windows)
                {
                    new System.Windows.Interop.WindowInteropHelper(window).EnsureHandle();
                    Wait(window.LoadForTesting());
                    Wait(window.NavigateForTesting(new ExplorerLocation(first.Id, "Private")));
                    // The same tab goes on to the other vault: its "戻る" holds the first vault's folders.
                    Wait(window.NavigateForTesting(new ExplorerLocation(second.Id, "")));
                    Assert.Contains(window.PaneForTesting.Back, location => location.FsId == first.Id);
                }
                // An open vault: Ctrl+L, pressed on the window, edits the address.
                Assert.True(Press(windows[0], System.Windows.Input.Key.L, System.Windows.Input.ModifierKeys.Control));
                Assert.True(windows[0].AddressTypedForTesting.Editing);
                Press(windows[0], System.Windows.Input.Key.Escape);
                NativeUnlock.Lock(first);
                Wait(Task.Delay(100));
                // Every window at once: no tab keeps the locked vault in its history.
                foreach (var window in windows)
                    Assert.DoesNotContain(window.PanesForTesting.SelectMany(tab => tab.Back.Concat(tab.Forward)), location => location.FsId == first.Id);
                // A tab of the locked vault: the keys, pressed on the window, are taken and do nothing; the tab keys stay.
                var locked = windows[1];
                Wait(locked.NavigateForTesting(new ExplorerLocation(first.Id, "")));
                var tabs = locked.PanesForTesting.Count;
                Assert.True(Press(locked, System.Windows.Input.Key.L, System.Windows.Input.ModifierKeys.Control));
                Assert.False(locked.AddressTypedForTesting.Editing);
                Assert.True(Press(locked, System.Windows.Input.Key.Left, System.Windows.Input.ModifierKeys.Alt));
                Assert.Equal(new ExplorerLocation(first.Id, ""), locked.LocationForTesting);
                Assert.True(Press(locked, System.Windows.Input.Key.F, System.Windows.Input.ModifierKeys.Control));
                Assert.True(Press(locked, System.Windows.Input.Key.C, System.Windows.Input.ModifierKeys.Control | System.Windows.Input.ModifierKeys.Shift));
                Assert.True(locked.KeyIsHeldBackForTesting(System.Windows.Input.Key.F, ctrl: true));
                Assert.False(locked.KeyIsHeldBackForTesting(System.Windows.Input.Key.F5));
                Assert.True(Press(locked, System.Windows.Input.Key.T, System.Windows.Input.ModifierKeys.Control));
                Assert.Equal(tabs + 1, locked.PanesForTesting.Count);
            }
            finally
            {
                foreach (var window in windows) window.Close();
                NativeUnlock.Lock(first);
                NativeUnlock.Lock(second);
            }
        });
    }

    /// <summary>
    /// Opus 3: a closed window leaves no handler on the file systems it opened (opened and closed again and again), and the
    /// file system it had, raising its events after the window closed, calls it not once.
    /// </summary>
    [Fact]
    public void Opus3_a_closed_window_leaves_no_handler_on_its_file_systems()
    {
        var (vault, key) = DriveVault();
        UseSettings(new AppSettings { Vaults = [vault] });
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            try
            {
                for (var round = 0; round < 3; round++)
                {
                    var window = NewWindow(vault.Id);
                    Wait(window.LoadForTesting());
                    Assert.Equal(1, window.ListeningForTesting);
                    var publisher = window.FileSystemForTesting(vault.Id);
                    Assert.NotNull(publisher);
                    publisher!.RaiseEventsForTesting("");
                    Assert.Equal(2, window.FileSystemCallbacksForTesting);
                    window.Close();
                    Assert.Equal(0, window.ListeningForTesting);
                    // (the publisher outlives the window, as one a transfer still uses does: its events reach no closed window)
                    publisher.RaiseEventsForTesting("");
                    publisher.RaiseEventsForTesting("folder");
                    Wait(Task.Delay(50));
                    Assert.Equal(2, window.FileSystemCallbacksForTesting);
                    Assert.Equal(0, publisher.Listeners);
                }
            }
            finally { NativeUnlock.Lock(vault); }
        });
    }
}
