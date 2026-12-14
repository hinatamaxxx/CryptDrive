using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

public sealed class AstraMultiDeviceSimTests
{
    [Theory]
    [InlineData(7, "read")]
    [InlineData(71, "tail")]
    [InlineData(16, "feed")]
    [InlineData(16, "move")]
    [InlineData(16, "read")]
    [InlineData(71, "read")]
    public async Task Warm_reader_observes_complete_remote_write_and_move(int length, string operation)
    {
        var drive = new MemoryDrive();
        var timestamp = DateTime.UtcNow.AddDays(-1);
        drive.Add(MemoryDrive.RootId, "shared", false, new byte[16], timestamp);
        var tokenPath = Path.Combine(TestIsolation.Root, Guid.NewGuid().ToString("N"));
        var a = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = tokenPath };
        var b = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);

        try
        {
            Assert.Null(await a.ChangedFoldersAsync(default));
            Assert.Equal(new byte[16], await a.ReadAllBytesAsync("shared"));
            var expected = Enumerable.Repeat((byte)42, length).ToArray();
            await b.WriteAsync("shared", length, timestamp, s => s.WriteAsync(expected).AsTask(), default);
            var observer = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
            Assert.Equal(expected, await observer.ReadAllBytesAsync("shared"));
            if (operation == "feed") Assert.Contains("", (await a.ChangedFoldersAsync(default))!);
            if (operation == "tail")
            {
                // (contract B/C: b's write is a new file; a reads it once Drive's change feed has told a, through one opening)
                await a.ChangedFoldersAsync(default);
                var tail = new byte[1];
                await using var session = await a.OpenReadSessionAsync("shared", null, default);
                Assert.Equal(length, session.Length);
                Assert.Equal(1, await session.ReadAtAsync(length - 1, tail, default));
                Assert.Equal(expected[^1], tail[0]);
                return;
            }
            if (operation != "move")
            {
                Assert.Equal(expected, await a.ReadAllBytesAsync("shared"));
                return;
            }
            await a.MoveAsync("shared", "renamed");
            var fresh = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
            Assert.Null(await fresh.FindAsync("shared"));
            Assert.Equal(expected, await fresh.ReadAllBytesAsync("renamed"));
        }
        finally { File.Delete(tokenPath); }
    }
    [Fact]
    public async Task Both_children_of_concurrently_created_folders_are_discoverable()
    {
        var drive = new MemoryDrive();
        using var a = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        using var b = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        Assert.Null(await a.FindAsync("shared"));
        Assert.Null(await b.FindAsync("shared"));
        await a.CreateDirectoryAsync("shared");
        await b.CreateDirectoryAsync("shared");
        await a.WriteAllBytesAsync("shared/from-a", new byte[] { 1 });
        await b.WriteAllBytesAsync("shared/from-b", new byte[] { 2 });
        using var observer = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId);
        Assert.Equal(new[] { "from-a", "from-b" },
            (await observer.ListAsync("shared")).Select(item => item.Name).Order());
    }
}
