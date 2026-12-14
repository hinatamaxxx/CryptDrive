using System.Text;
using CryptDrive.Google;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// A vault folder in Google Drive through the Drive API (<see cref="DriveVaultStorage"/>), over a Drive in memory: items of
/// one name (Drive allows them) are sorted out by what they are (copies of one file are one file; a file of another
/// content is another file, kept and shown; folders of one name are one folder), moves keep what is remembered right,
/// the change feed starts over by itself when its place is too old, and moving inside a vault sends no file bytes.
/// </summary>
public sealed class DriveVaultStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "drive-storage-" + Guid.NewGuid().ToString("N"));

    public DriveVaultStorageTests() => Directory.CreateDirectory(_root);

    private DriveVaultStorage Storage(MemoryDrive drive) =>
        new(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt") };

    [Fact]
    public async Task Copies_of_one_file_show_once_and_all_go_when_it_is_deleted()
    {
        var drive = new MemoryDrive();
        // The same bytes twice (an upload sent again): Drive's checksum says they are one file.
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var storage = Storage(drive);
        var listed = await storage.ListAsync("");
        Assert.Single(listed);
        Assert.Null(listed[0].ConflictOf);

        await storage.DeleteAsync("a.c9r");
        // Asked again from scratch: the copy does not come back.
        var fresh = Storage(drive);
        Assert.Empty(await fresh.ListAsync(""));
        Assert.All(drive.Items.Values.Where(item => item.Name == "a.c9r"), item => Assert.True(item.Trashed));
    }

    /// <summary>
    /// Two files of one name with different contents are two files (two PCs saved the name at the same moment): both are
    /// listed, the older under a name of the storage's making, and neither is thrown away because of its name. A write
    /// updates the chosen file via standard PATCH (keeping its previous content in Drive Revisions and leaving Drive's
    /// trash empty), and the other rival stays untouched.
    /// </summary>
    [Fact]
    public async Task Different_files_of_one_name_are_both_shown_and_none_goes_for_its_name()
    {
        var drive = new MemoryDrive();
        var older = drive.Add(MemoryDrive.RootId, "a.c9r", false, "old"u8.ToArray(), DateTime.UtcNow.AddDays(-2));
        var newer = drive.Add(MemoryDrive.RootId, "a.c9r", false, "new"u8.ToArray(), DateTime.UtcNow.AddDays(-1));
        var previousHead = newer.Head!;
        var storage = Storage(drive);
        var listed = await storage.ListAsync("");
        Assert.Equal(2, listed.Count);
        Assert.Equal("new", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
        var rival = Assert.Single(listed, entry => entry.ConflictOf == "a.c9r");
        Assert.Equal("old", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync(rival.Name)));
        Assert.Equal(rival.Name, Assert.Single(storage.Rivals("a.c9r")).Name);

        // Overwrite updates newer in place via standard PATCH: old content stays in Drive Revisions, trash stays empty, older rival stays untouched.
        var content = "written"u8.ToArray();
        await storage.WriteAsync("a.c9r", content.Length, DateTime.UtcNow.AddDays(-30), stream => stream.WriteAsync(content).AsTask(), CancellationToken.None);
        Assert.Equal("written", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
        Assert.Equal("written", Encoding.UTF8.GetString(newer.Content));
        Assert.Equal("new", Encoding.UTF8.GetString(newer.Revisions[previousHead]));
        Assert.False(newer.Trashed);
        Assert.Equal("old", Encoding.UTF8.GetString(older.Content));
        Assert.False(older.Trashed);
        Assert.Equal(1, drive.PatchUploads);
        Assert.Empty(drive.Destructive);
        Assert.Empty(drive.PermanentDeletes);
        Assert.Equal(["old", "written"], (await Task.WhenAll((await Storage(drive).ListAsync("")).Select(entry => Storage(drive).ReadAllBytesAsync(entry.Name))))
            .Select(Encoding.UTF8.GetString).Order());

        // Deleting the name trashes the file that has it; the other one becomes the name's from then on.
        await storage.DeleteAsync("a.c9r");
        Assert.True(newer.Trashed);
        Assert.False(older.Trashed);
        var left = Assert.Single(await Storage(drive).ListAsync(""));
        Assert.Equal(("a.c9r", null), (left.Name, left.ConflictOf));
        Assert.Equal("old", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("a.c9r")));
    }

    /// <summary>
    /// A write over a file with legacy identical-content duplicate copies updates the primary file via PATCH and moves
    /// only the redundant identical-content copy to Drive's trash.
    /// </summary>
    [Fact]
    public async Task Replacing_a_file_leaves_none_of_its_identical_copies_shown()
    {
        var drive = new MemoryDrive();
        var copy = drive.Add(MemoryDrive.RootId, "b.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddMinutes(-5));
        var primary = drive.Add(MemoryDrive.RootId, "b.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddMinutes(-1));
        var storage = Storage(drive);
        _ = await storage.ListAsync("");
        // Written with an older time than the copy: without cleaning up the redundant copy, the copy would win by time.
        var content = "written"u8.ToArray();
        await storage.WriteAsync("b.c9r", content.Length, DateTime.UtcNow.AddDays(-30), stream => stream.WriteAsync(content).AsTask(), CancellationToken.None);
        Assert.False(primary.Trashed);
        Assert.True(copy.Trashed);
        Assert.Equal(1, drive.PatchUploads);
        Assert.Empty(drive.PermanentDeletes);
        var fresh = Storage(drive);
        Assert.Single(await fresh.ListAsync(""));
        Assert.Single(drive.Children(MemoryDrive.RootId));
        Assert.Equal("written", Encoding.UTF8.GetString(await fresh.ReadAllBytesAsync("b.c9r")));
    }

    /// <summary>Folders of one name are one folder: their children are listed together, and a child of either is reached by its path.</summary>
    [Fact]
    public async Task Folders_of_one_name_are_one_folder_with_the_children_of_both()
    {
        var drive = new MemoryDrive();
        var first = drive.Add(MemoryDrive.RootId, "AB", true, modified: DateTime.UtcNow.AddHours(-2));
        var second = drive.Add(MemoryDrive.RootId, "AB", true, modified: DateTime.UtcNow.AddHours(-1));
        drive.Add(first.Id, "one.c9r", false, "1"u8.ToArray());
        drive.Add(second.Id, "two.c9r", false, "2"u8.ToArray());
        var storage = Storage(drive);
        Assert.Single(await storage.ListAsync(""));
        Assert.Equal(["one.c9r", "two.c9r"], (await storage.ListAsync("AB")).Select(entry => entry.Name).Order());
        Assert.Equal("1", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("AB/one.c9r")));
        Assert.Equal("2", Encoding.UTF8.GetString(await Storage(drive).ReadAllBytesAsync("AB/two.c9r")));
        // Moved: both go along (they are the one folder), and nothing is left or lost.
        await storage.MoveAsync("AB", "CD");
        Assert.Equal(["one.c9r", "two.c9r"], (await Storage(drive).ListAsync("CD")).Select(entry => entry.Name).Order());
        Assert.Null(await Storage(drive).FindAsync("AB"));
        Assert.DoesNotContain(drive.Items.Values, item => item.Trashed);
    }

    /// <summary>
    /// A move of a file with a redundant identical-content copy leaves nothing at the old place: the redundant copy goes to
    /// Drive's trash and the moved file lands cleanly at the destination.
    /// </summary>
    [Fact]
    public async Task A_move_keeps_what_is_remembered_right_and_leaves_no_copy_behind()
    {
        var drive = new MemoryDrive();
        var folder = drive.Add(MemoryDrive.RootId, "d", true);
        var copy = drive.Add(folder.Id, "x.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddHours(-2));
        var moved = drive.Add(folder.Id, "x.c9r", false, "same"u8.ToArray(), DateTime.UtcNow.AddHours(-1));
        var target = drive.Add(MemoryDrive.RootId, "e", true);
        // A storage that has looked at nothing yet: the move finds the parent itself.
        var storage = Storage(drive);
        await storage.MoveAsync("d/x.c9r", "e/y.c9r");
        Assert.Null(await storage.FindAsync("d/x.c9r"));
        Assert.Equal("same", Encoding.UTF8.GetString(await storage.ReadAllBytesAsync("e/y.c9r")));
        // Nothing comes back at the old place: the redundant copy went to Drive's trash.
        var fresh = Storage(drive);
        Assert.Empty(await fresh.ListAsync("d"));
        Assert.Single(await fresh.ListAsync("e"));
        Assert.True(copy.Trashed);
        Assert.Single(drive.Children(target.Id));

        // The moved item's id belongs to its new place: a change to it is a change of "e".
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None)); // (the feed starts here)
        drive.Changes.Add(moved.Id);
        Assert.Contains("e", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
    }

    [Fact]
    public async Task A_change_feed_too_old_starts_over_by_itself()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        _ = await storage.ListAsync("");
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));
        drive.Add(MemoryDrive.RootId, "new.c9r", false);
        Assert.Contains("", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
        // Drive no longer knows where the feed was read up to (410): every folder is looked at again (null), and it goes on.
        drive.ExpiredToken = File.ReadAllText(storage.PageTokenFile).Trim();
        drive.Add(MemoryDrive.RootId, "meanwhile.c9r", false);
        Assert.Null(await storage.ChangedFoldersAsync(CancellationToken.None));
        Assert.NotEqual(drive.ExpiredToken, File.ReadAllText(storage.PageTokenFile).Trim());
        drive.Add(MemoryDrive.RootId, "later.c9r", false);
        Assert.Contains("", (await storage.ChangedFoldersAsync(CancellationToken.None))!);
        Assert.Empty(Directory.GetFiles(_root, "*.tmp"));
    }

    [Fact]
    public async Task Listings_asked_at_the_same_time_share_one_request()
    {
        var drive = new MemoryDrive();
        for (var index = 0; index < 20; index++) drive.Add(MemoryDrive.RootId, $"f{index}.c9r", false);
        var storage = Storage(drive);
        _ = await storage.FindAsync(""); // the root itself
        var before = drive.Requests;
        await Task.WhenAll(Enumerable.Range(0, 20).Select(index => storage.FindAsync($"f{index}.c9r")));
        Assert.Equal(1, drive.Requests - before);
    }

    [Fact]
    public async Task Moving_inside_a_vault_in_the_cloud_sends_no_file_bytes()
    {
        var drive = new MemoryDrive();
        var storage = Storage(drive);
        var key = Convert.FromHexString(new string('7', 128));
        // A vault in the Drive in memory: its files made the way CryptDrive makes them.
        await storage.WriteAllBytesAsync("vault.cryptomator", "x"u8.ToArray());
        await storage.CreateDirectoryAsync("d/" + CryptomatorVaultCreator.RootDirectory(key[..32], key[32..]).Insert(2, "/"));
        await using var fileSystem = new NativeVaultFileSystem("v", "Vault", new NativeVault(storage, key));
        await fileSystem.CreateFolderAsync("写真/2026");
        var data = new byte[3 * 1024 * 1024 + 17];
        Random.Shared.NextBytes(data);
        var file = Path.Combine(_root, "big.bin");
        await File.WriteAllBytesAsync(file, data);
        await fileSystem.WriteAsync("big.bin", new LocalTransferSource(file));
        var sent = drive.ContentBytesSent;
        var read = drive.ContentBytesRead;
        Assert.True(sent > data.Length);

        await fileSystem.MoveAsync("big.bin", "写真/2026/big.bin");
        await fileSystem.MoveAsync("写真", "Photos");
        // Nothing sent, and nothing of the file read: at most a folder's id (dir.c9r, a few dozen bytes).
        Assert.Equal(sent, drive.ContentBytesSent);
        Assert.True(drive.ContentBytesRead - read < 1024, $"{drive.ContentBytesRead - read} bytes read by the moves");
        Assert.Equal(["2026"], (await fileSystem.ListAsync("Photos")).Select(item => item.Name));
        Assert.Equal(data.Length, (await fileSystem.FindAsync("Photos/2026/big.bin"))!.Size);

        // Read back (decrypted) as a stream that seeks.
        await using var stream = await fileSystem.OpenReadAsync("Photos/2026/big.bin");
        stream.Position = data.Length - 100;
        var tail = new byte[100];
        Assert.Equal(100, await stream.ReadAsync(tail));
        Assert.Equal(data[^100..], tail);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
    }
}
