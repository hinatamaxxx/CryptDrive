#pragma warning disable WPF0001
using System.Net;
using System.Net.Http;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using DokanNet;
using Xunit;
using DokanFileAccess = DokanNet.FileAccess;

namespace CryptDrive.Tests;

[Collection(LanguageCollection.Name)]
public sealed class DokanUsbDriveTests(Xunit.Abstractions.ITestOutputHelper output) : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "dokan-usb", Guid.NewGuid().ToString("N"));

    private static uint MaskFor(params char[] letters)
    {
        uint mask = 0;
        foreach (var c in letters)
            mask |= 1u << (char.ToUpperInvariant(c) - 'A');
        return mask;
    }

    private sealed class FakeFileInfo : IDokanFileInfo
    {
        public object? Context { get; set; }
        public bool DeletePending { get; set; }
        public bool IsDirectory { get; set; }
        public bool NoCache { get; set; }
        public bool PagingIo { get; set; }
        public int ProcessId { get; set; } = Environment.ProcessId;
        public bool SynchronousIo { get; set; } = true;
        public bool WriteToEndOfFile { get; set; }
        public System.Security.Principal.WindowsIdentity GetRequestor() => System.Security.Principal.WindowsIdentity.GetCurrent();
        public bool TryResetTimeout(int milliseconds) => true;
    }

    private (NativeVaultBackend Backend, string VaultDir) CreateTestBackend()
    {
        var vaultDir = Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]);
        CryptomatorVaultCreator.Create(vaultDir, "test-pass");
        var key = VaultKeys.UnlockWithPassword(vaultDir, "test-pass");
        var vault = new NativeVault(vaultDir, key);
        CryptographicOperations.ZeroMemory(key);
        return (new NativeVaultBackend(vault), vaultDir);
    }

    // ---------------------------------------------------------------- 1. Drive-letter picker & VaultProfile equality

    [Fact]
    public void PickFreeDriveLetter_scans_Z_down_to_D_honors_preferred_and_fails_when_full()
    {
        // Auto-pick from Z down to D.
        Assert.Equal('Z', DokanUsbDriveProvider.PickFreeDriveLetter("", MaskFor('C')));
        Assert.Equal('Y', DokanUsbDriveProvider.PickFreeDriveLetter(null, MaskFor('C', 'Z')));
        Assert.Equal('D', DokanUsbDriveProvider.PickFreeDriveLetter("", MaskFor('C', 'E', 'F', 'G', 'H', 'I', 'J', 'K', 'L', 'M', 'N', 'O', 'P', 'Q', 'R', 'S', 'T', 'U', 'V', 'W', 'X', 'Y', 'Z')));

        // Honors preferred letter when valid and free (case-insensitive, tolerates trailing ':' or '\').
        Assert.Equal('M', DokanUsbDriveProvider.PickFreeDriveLetter("M", MaskFor('C')));
        Assert.Equal('K', DokanUsbDriveProvider.PickFreeDriveLetter("k:", MaskFor('C')));
        Assert.Equal('P', DokanUsbDriveProvider.PickFreeDriveLetter("p:\\", MaskFor('C')));

        // Falls back to Z..D when preferred is busy or outside D..Z.
        Assert.Equal('Z', DokanUsbDriveProvider.PickFreeDriveLetter("M", MaskFor('C', 'M')));
        Assert.Equal('Z', DokanUsbDriveProvider.PickFreeDriveLetter("C", MaskFor('C')));
        Assert.Equal('Z', DokanUsbDriveProvider.PickFreeDriveLetter("A", 0u));
        Assert.Equal('Z', DokanUsbDriveProvider.PickFreeDriveLetter("invalid", MaskFor('C')));

        // All D..Z occupied -> clean IOException.
        var allOccupied = 0x03FF_FFF8u; // bits 3 ('D') through 25 ('Z')
        var error = Assert.Throws<IOException>(() => DokanUsbDriveProvider.PickFreeDriveLetter("Z", allOccupied));
        Assert.Contains("D:", error.Message);
    }

    [Fact]
    public void VaultProfile_equality_tracks_UsbDriveMount_and_UsbDriveLetter()
    {
        var baseProfile = new VaultProfile
        {
            Id = "v1", Name = "Vault", EncryptedFolder = "googledrive:abc", DrivePath = "/My Drive/Vault",
            ExplorerSync = true, SyncFolder = @"C:\Vaults\Vault", UsbDriveMount = false, UsbDriveLetter = ""
        };
        var same = baseProfile with { };
        var mountToggled = baseProfile with { UsbDriveMount = true };
        var letterChanged = mountToggled with { UsbDriveLetter = "M" };

        Assert.Equal(baseProfile, same);
        Assert.Equal(baseProfile.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(baseProfile, mountToggled);
        Assert.NotEqual(mountToggled, letterChanged);
    }

    [Fact]
    public void ApplyDevLaunchFlags_dev_experimental_sets_env_only_in_non_store_dev_build()
    {
        var previousExp = Environment.GetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL");
        var previousDev = Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE");
        try
        {
            Environment.SetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL", null);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", null);
            var devFiltered = Program.ApplyDevLaunchFlags(["gui", "--dev-experimental"], hasStoreIdentity: false, storeBuild: false);
            Assert.Equal(["gui"], devFiltered);
            Assert.Equal("1", Environment.GetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL"));
            Assert.Equal("1", Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));

            Environment.SetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL", null);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", null);
            var storeIdFiltered = Program.ApplyDevLaunchFlags(["gui", "--dev-experimental"], hasStoreIdentity: true, storeBuild: false);
            Assert.Equal(["gui"], storeIdFiltered);
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL"));
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));

            Environment.SetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL", null);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", null);
            var storeBuildFiltered = Program.ApplyDevLaunchFlags(["gui", "--dev-experimental"], hasStoreIdentity: false, storeBuild: true);
            Assert.Equal(["gui"], storeBuildFiltered);
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL"));
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));
        }
        finally
        {
            Environment.SetEnvironmentVariable("CRYPTDRIVE_EXPERIMENTAL", previousExp);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", previousDev);
        }
    }

    [Fact]
    public void ApplyDevLaunchFlags_dev_sandbox_redirects_sandbox_dir_in_dev_build_and_strips_in_store_build()
    {
        var previousSandbox = Environment.GetEnvironmentVariable(Program.SandboxDirVariable);
        var previousDev = Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE");
        try
        {
            Environment.SetEnvironmentVariable(Program.SandboxDirVariable, null);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", null);

            // Store build strips --dev-sandbox without setting env vars.
            var storeFiltered = Program.ApplyDevLaunchFlags(["gui", "--dev-sandbox"], hasStoreIdentity: true, storeBuild: true);
            Assert.Equal(["gui"], storeFiltered);
            Assert.Null(Environment.GetEnvironmentVariable(Program.SandboxDirVariable));

            // Non-store dev build sets CRYPTDRIVE_SANDBOX_DIR to %LOCALAPPDATA%\CryptDrive-DevProfile.
            var devFiltered = Program.ApplyDevLaunchFlags(["gui", "--dev-sandbox"], hasStoreIdentity: false, storeBuild: false);
            Assert.Equal(["gui"], devFiltered);
            var expected = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CryptDrive-DevProfile");
            Assert.Equal(expected, Environment.GetEnvironmentVariable(Program.SandboxDirVariable));
            Assert.True(Directory.Exists(expected));
        }
        finally
        {
            Environment.SetEnvironmentVariable(Program.SandboxDirVariable, previousSandbox);
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", previousDev);
        }
    }

    [Fact]
    public async Task Synthetic_autorun_and_icon_are_readable_directly_but_hidden_from_wildcard_root_listings()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            await backend.PutFileAsync("readme.txt", new MemoryStream(Encoding.UTF8.GetBytes("hello")));
            using var ops = new VaultDokanOperations(backend, "IconVault", CancellationToken.None, "v-icon");

            // 1. Wildcard FindFiles(@"\") and FindFilesWithPattern(@"\", "*.*") list ONLY real user entries (0 synthetic files).
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.FindFiles(@"\", out var wildcardFiles, rootInfo));
            Assert.Single(wildcardFiles);
            Assert.Equal("readme.txt", wildcardFiles[0].FileName);
            Assert.Equal(DokanResult.Success, ops.FindFilesWithPattern(@"\", "*.*", out var starDotStar, rootInfo));
            Assert.Single(starDotStar);

            // 2. Exact-name FindFilesWithPattern finds synthetic autorun.inf and .cryptdrive-volume.ico with ReadOnly|Hidden|System.
            Assert.Equal(DokanResult.Success, ops.FindFilesWithPattern(@"\", "autorun.inf", out var autorunMatch, rootInfo));
            Assert.Single(autorunMatch);
            Assert.Equal("autorun.inf", autorunMatch[0].FileName);
            Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System, autorunMatch[0].Attributes);

            Assert.Equal(DokanResult.Success, ops.FindFilesWithPattern(@"\", ".cryptdrive-volume.ico", out var iconMatch, rootInfo));
            Assert.Single(iconMatch);
            Assert.True(iconMatch[0].Length > 0);
            Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System, iconMatch[0].Attributes);

            // 3. Direct CreateFile + GetFileInformation + ReadFile on \autorun.inf returns the exact autorun snippet.
            var autorunHandle = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile(@"\autorun.inf", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, autorunHandle));
            Assert.Equal(DokanResult.Success, ops.GetFileInformation(@"\autorun.inf", out var autorunStat, autorunHandle));
            Assert.Equal(FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System, autorunStat.Attributes);
            var buf = new byte[256];
            Assert.Equal(DokanResult.Success, ops.ReadFile(@"\autorun.inf", buf, out var autorunRead, 0, autorunHandle));
            Assert.Equal("[autorun]\r\nicon=.cryptdrive-volume.ico,0\r\n", Encoding.ASCII.GetString(buf, 0, autorunRead));
            ops.Cleanup(@"\autorun.inf", autorunHandle);
            ops.CloseFile(@"\autorun.inf", autorunHandle);

            // 4. Direct read on \.cryptdrive-volume.ico returns valid ICO header bytes (00 00 01 00).
            var iconHandle = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile(@"\.cryptdrive-volume.ico", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, iconHandle));
            var icoHeader = new byte[4];
            Assert.Equal(DokanResult.Success, ops.ReadFile(@"\.cryptdrive-volume.ico", icoHeader, out var icoRead, 0, iconHandle));
            Assert.Equal(4, icoRead);
            Assert.Equal(new byte[] { 0x00, 0x00, 0x01, 0x00 }, icoHeader);
            ops.Cleanup(@"\.cryptdrive-volume.ico", iconHandle);
            ops.CloseFile(@"\.cryptdrive-volume.ico", iconHandle);

            // 5. Write/create/delete on synthetic files returns AccessDenied.
            var writeAttempt = new FakeFileInfo();
            Assert.Equal(DokanResult.AccessDenied, ops.CreateFile(@"\autorun.inf", DokanFileAccess.WriteData, FileShare.None, FileMode.Open, FileOptions.None, FileAttributes.Normal, writeAttempt));
            Assert.Equal(DokanResult.AccessDenied, ops.CreateFile(@"\autorun.inf", DokanFileAccess.ReadData, FileShare.Read, FileMode.Create, FileOptions.None, FileAttributes.Normal, writeAttempt));
            Assert.Equal(DokanResult.AccessDenied, ops.DeleteFile(@"\autorun.inf", writeAttempt));
        }
    }

    // ---------------------------------------------------------------- 2. VaultDokanOperations in-memory against real NativeVaultBackend

    [Fact]
    public async Task Operations_cache_fast_reject_read_write_stream_over_16MB_move_and_delete()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var initialBytes = Encoding.UTF8.GetBytes("Hello CryptDrive Virtual USB!");
            using (var ms = new MemoryStream(initialBytes))
                await backend.PutFileAsync("hello.txt", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "My Test Vault", cts.Token);

            // Volume info & disk space.
            Assert.Equal(DokanResult.Success, ops.GetVolumeInformation(out var label, out var features, out var fsName, out var maxComp, new FakeFileInfo()));
            Assert.Equal("My Test Vault", label);
            Assert.Equal("CryptDrive", fsName);
            Assert.True(features.HasFlag(FileSystemFeatures.CasePreservedNames | FileSystemFeatures.UnicodeOnDisk));
            Assert.Equal(256u, maxComp);
            Assert.Equal(DokanResult.Success, ops.GetDiskFreeSpace(out var freeAvail, out var totalBytes, out var totalFree, new FakeFileInfo()));
            Assert.True(totalBytes > 0 && freeAvail > 0 && totalFree > 0);

            // Prime root cache and verify missing paths (desktop.ini, Thumbs.db, autorun.inf) are rejected with 0 extra Drive API calls.
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var rootEntries, rootInfo));
            Assert.Contains(rootEntries, e => e.FileName == "hello.txt" && e.Length == initialBytes.Length);
            ops.Cleanup("\\", rootInfo);
            ops.CloseFile("\\", rootInfo);

            var callsAfterRoot = ops.DirectoryListCalls;
            foreach (var missing in new[] { "\\desktop.ini", "\\Thumbs.db", "\\folder.jpg", "\\missing.txt" })
            {
                var probe = new FakeFileInfo();
                Assert.Equal(DokanResult.FileNotFound, ops.CreateFile(missing, DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, probe));
            }
            Assert.Equal(callsAfterRoot, ops.DirectoryListCalls);

            // Read & seek existing file via 256 KiB read-ahead buffer.
            var readInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\hello.txt", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, readInfo));
            var slice = new byte[10];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\hello.txt", slice, out var nRead, 6, readInfo));
            Assert.Equal(10, nRead);
            Assert.Equal("CryptDrive", Encoding.UTF8.GetString(slice));
            ops.Cleanup("\\hello.txt", readInfo);
            ops.CloseFile("\\hello.txt", readInfo);

            // In-place edit of existing <= 16 MiB file (Open + write at offset).
            var editInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\hello.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.Open, FileOptions.None, FileAttributes.Normal, editInfo));
            var patch = Encoding.UTF8.GetBytes("WORLD");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\hello.txt", patch, out var nWritten, 0, editInfo));
            Assert.Equal(5, nWritten);
            ops.Cleanup("\\hello.txt", editInfo);
            ops.CloseFile("\\hello.txt", editInfo);

            using (var checkMs = new MemoryStream())
            {
                await backend.ReadFileAsync("hello.txt", checkMs);
                Assert.Equal("WORLD CryptDrive Virtual USB!", Encoding.UTF8.GetString(checkMs.ToArray()));
            }

            // Directory create, non-empty delete blocked, rename/move, and delete.
            var dirInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Directory, dirInfo));
            ops.Cleanup("\\docs", dirInfo);
            ops.CloseFile("\\docs", dirInfo);

            var moveInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\hello.txt", DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, moveInfo));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\hello.txt", "\\docs\\renamed.txt", replace: false, moveInfo));
            ops.Cleanup("\\docs\\renamed.txt", moveInfo);
            ops.CloseFile("\\docs\\renamed.txt", moveInfo);

            // Non-empty directory delete must return DirectoryNotEmpty.
            var delDirInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs", DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, delDirInfo));
            Assert.Equal(DokanResult.DirectoryNotEmpty, ops.DeleteDirectory("\\docs", delDirInfo));
            ops.Cleanup("\\docs", delDirInfo);
            ops.CloseFile("\\docs", delDirInfo);

            // Streaming write crossing 16 MiB RAM threshold into bounded Pipe (17 MiB total).
            const int totalLarge = 17 * 1024 * 1024;
            const int chunkSize = 1024 * 1024;
            var largeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\large.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, largeInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\large.bin", totalLarge, largeInfo));
            using var expectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var chunk = new byte[chunkSize];
            for (var i = 0; i < totalLarge / chunkSize; i++)
            {
                Array.Fill(chunk, (byte)((i * 37 + 13) & 0xFF));
                expectedHash.AppendData(chunk);
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\large.bin", chunk, out var w, (long)i * chunkSize, largeInfo));
                Assert.Equal(chunkSize, w);
            }

            ops.Cleanup("\\large.bin", largeInfo);
            ops.CloseFile("\\large.bin", largeInfo);

            var expectedSha = Convert.ToHexString(expectedHash.GetHashAndReset());
            using var verifyStream = new MemoryStream();
            await backend.ReadFileAsync("large.bin", verifyStream);
            Assert.Equal(totalLarge, verifyStream.Length);
            Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(verifyStream.ToArray())));

            // Delete large.bin via DeleteFile + Cleanup(DeletePending = true).
            var delFileInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\large.bin", DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, delFileInfo));
            Assert.Equal(DokanResult.Success, ops.DeleteFile("\\large.bin", delFileInfo));
            delFileInfo.DeletePending = true;
            ops.Cleanup("\\large.bin", delFileInfo);
            ops.CloseFile("\\large.bin", delFileInfo);
            Assert.Null(await backend.CurrentFileAsync("large.bin"));
        }
    }

    [Fact]
    public async Task ReadFile_crossing_256KB_read_ahead_boundary_returns_full_requested_bytes()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var data = new byte[600 * 1024];
            RandomNumberGenerator.Fill(data);
            using (var ms = new MemoryStream(data))
                await backend.PutFileAsync("boundary.bin", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "BoundaryTest", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\boundary.bin", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));

            // Prime the 256 KiB read-ahead window starting at offset 0.
            var head = new byte[1024];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\boundary.bin", head, out var nHead, 0, info));
            Assert.Equal(1024, nHead);
            Assert.Equal(data.AsSpan(0, 1024).ToArray(), head);

            // Read 16 KiB straddling the 256 KiB read-ahead window boundary (250 KiB .. 266 KiB).
            const int straddleOffset = 250 * 1024;
            var straddleBuf = new byte[16 * 1024];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\boundary.bin", straddleBuf, out var nStraddle, straddleOffset, info));
            Assert.Equal(straddleBuf.Length, nStraddle);
            Assert.Equal(data.AsSpan(straddleOffset, straddleBuf.Length).ToArray(), straddleBuf);

            // Large direct read (>= 256 KiB) must also return the full requested length, not a single chunk.
            var largeBuf = new byte[300 * 1024];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\boundary.bin", largeBuf, out var nLarge, 100 * 1024, info));
            Assert.Equal(largeBuf.Length, nLarge);
            Assert.Equal(data.AsSpan(100 * 1024, largeBuf.Length).ToArray(), largeBuf);

            ops.Cleanup("\\boundary.bin", info);
            ops.CloseFile("\\boundary.bin", info);
        }
    }

    private sealed class FailingStreamUploadBackend(IVaultBackend inner, int failAfterBytes) : IVaultBackend
    {
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => PutVersionAsync(vaultPath, plaintext, null, cancellationToken);
        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default)
        {
            var buf = new byte[64 * 1024];
            var readTotal = 0;
            while (readTotal < failAfterBytes)
            {
                var n = await plaintext.ReadAsync(buf.AsMemory(0, Math.Min(buf.Length, failAfterBytes - readTotal)), cancellationToken);
                if (n == 0) break;
                readTotal += n;
            }
            throw new IOException("Simulated mid-stream upload failure.");
        }
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Streaming_upload_error_over_16MB_does_not_deadlock_WriteFile_or_Cleanup()
    {
        var (inner, _) = CreateTestBackend();
        var failingBackend = new FailingStreamUploadBackend(inner, failAfterBytes: 128 * 1024);
        await using (failingBackend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(failingBackend, "FailStreamTest", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\broken.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));

            // Write > 16 MiB + > 8 MiB pipe backpressure buffer; must fail promptly without deadlocking.
            var writeTask = Task.Run(() =>
            {
                var chunk = new byte[1024 * 1024];
                NtStatus lastStatus = DokanResult.Success;
                for (var i = 0; i < 30; i++)
                {
                    lastStatus = ops.WriteFile("\\broken.bin", chunk, out _, (long)i * chunk.Length, info);
                    if (lastStatus != DokanResult.Success) break;
                }
                return lastStatus;
            });

            var status = await writeTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.NotEqual(DokanResult.Success, status);

            await Task.Run(() =>
            {
                ops.Cleanup("\\broken.bin", info);
                ops.CloseFile("\\broken.bin", info);
            }).WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    [Fact]
    public async Task ContractB_overwriting_file_modified_remotely_after_open_does_not_clobber_remote_edit()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("v1-initial")))
                await backend.PutFileAsync("contract-b.txt", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ContractBTest", cts.Token);

            // 1. Open file for overwrite via Dokan (FileMode.Create captures v1 expectedEntry without preloading).
            var editInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\contract-b.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.Read, FileMode.Create, FileOptions.None, FileAttributes.Normal, editInfo));

            // 2. Concurrent remote edit updates the file to v2 directly in the vault.
            using (var remoteMs = new MemoryStream(Encoding.UTF8.GetBytes("v2-remote-edit-must-survive")))
                await backend.PutFileAsync("contract-b.txt", remoteMs);

            // 3. Local Dokan handle writes v1-derived edit and closes; PutVersionAsync must reject the stale version.
            var localBytes = Encoding.UTF8.GetBytes("v1-stale-overwrite");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\contract-b.txt", localBytes, out _, 0, editInfo));
            ops.Cleanup("\\contract-b.txt", editInfo);
            ops.CloseFile("\\contract-b.txt", editInfo);

            using var verifyMs = new MemoryStream();
            await backend.ReadFileAsync("contract-b.txt", verifyMs);
            Assert.Equal("v2-remote-edit-must-survive", Encoding.UTF8.GetString(verifyMs.ToArray()));
        }
    }

    [Fact]
    public async Task Uncommitted_new_file_renamed_while_open_commits_under_new_name()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "RenameNewTest", cts.Token);

            // CreateNew -> Write -> MoveFile -> Cleanup (never committed under old name).
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.tmp", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            var payload = Encoding.UTF8.GetBytes("saved-after-rename");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.tmp", payload, out var written, 0, info));
            Assert.Equal(payload.Length, written);

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\draft.tmp", "\\final.txt", replace: false, info));
            ops.Cleanup("\\final.txt", info);
            ops.CloseFile("\\final.txt", info);

            Assert.Null(await backend.CurrentFileAsync("draft.tmp"));
            using var readMs = new MemoryStream();
            await backend.ReadFileAsync("final.txt", readMs);
            Assert.Equal("saved-after-rename", Encoding.UTF8.GetString(readMs.ToArray()));
        }
    }

    // ---------------------------------------------------------------- 3. Real end-to-end dokan2 kernel mount smoke test (runs when dokan2 is installed)

    [Fact]
    public async Task Real_dokan2_mount_read_seek_stream_17MB_rename_delete_and_unmount()
    {
        if (!DokanUsbDriveProvider.IsDriverInstalled)
        {
            output.WriteLine("[DRIVER_ABSENT_ON_HOST] dokan2 kernel driver is not installed on this machine; skipping live kernel mount smoke test.");
            return;
        }

        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var seedBytes = new byte[600 * 1024]; // 600 KiB to test read-ahead + seek across 256 KiB windows
            RandomNumberGenerator.Fill(seedBytes);
            using (var seedMs = new MemoryStream(seedBytes))
                await backend.PutFileAsync("seed.bin", seedMs);

            var vaultId = "smoke-" + Guid.NewGuid().ToString("N")[..8];
            var changeEvents = 0;
            Action onChanged = () => Interlocked.Increment(ref changeEvents);
            DokanUsbDriveProvider.MountedDrivesChanged += onChanged;

            char mountedLetter;
            try
            {
                using var provider = new DokanUsbDriveProvider(backend, vaultId, "CryptDriveSmoke");
                provider.Start();
                Assert.NotNull(provider.MountedLetter);
                mountedLetter = provider.MountedLetter!.Value;
                Assert.Equal(mountedLetter, DokanUsbDriveProvider.MountedLetterFor(vaultId));
                Assert.True(changeEvents >= 1);

                var driveRoot = $"{mountedLetter}:\\";
                // Wait briefly for Windows to register the newly mounted drive letter.
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!Directory.Exists(driveRoot) && DateTime.UtcNow < deadline)
                    await Task.Delay(50);
                Assert.True(Directory.Exists(driveRoot), $"Mounted drive {driveRoot} did not become visible.");

                // 1. Read entire pre-existing file & verify byte-for-byte.
                var readBack = await File.ReadAllBytesAsync(Path.Combine(driveRoot, "seed.bin"));
                Assert.Equal(seedBytes, readBack);

                // 2. Seek & partial read across 256 KiB read-ahead boundary.
                using (var fs = File.OpenRead(Path.Combine(driveRoot, "seed.bin")))
                {
                    fs.Seek(300_000, SeekOrigin.Begin);
                    var slice = new byte[4096];
                    var count = await fs.ReadAsync(slice);
                    Assert.Equal(4096, count);
                    Assert.Equal(seedBytes.AsSpan(300_000, 4096).ToArray(), slice);
                }

                // 3. Small write, folder creation, rename, delete.
                var subDir = Path.Combine(driveRoot, "sub");
                Directory.CreateDirectory(subDir);
                var notePath = Path.Combine(subDir, "note.txt");
                await File.WriteAllTextAsync(notePath, "仮想USBドライブテスト", Encoding.UTF8);
                Assert.Equal("仮想USBドライブテスト", await File.ReadAllTextAsync(notePath, Encoding.UTF8));

                var renamedPath = Path.Combine(subDir, "note-renamed.txt");
                File.Move(notePath, renamedPath);
                Assert.False(File.Exists(notePath));
                Assert.True(File.Exists(renamedPath));
                File.Delete(renamedPath);
                Assert.False(File.Exists(renamedPath));
                Directory.Delete(subDir);
                Assert.False(Directory.Exists(subDir));

                // 4. Streaming large write > 16 MiB (17 MiB) with 0 local temp files created in temp dir.
                const int largeSize = 17 * 1024 * 1024;
                var largePath = Path.Combine(driveRoot, "streamed-17mb.bin");
                using var expectedHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var block = new byte[512 * 1024];
                using (var ws = new FileStream(largePath, FileMode.CreateNew, System.IO.FileAccess.Write, FileShare.None, 512 * 1024, FileOptions.SequentialScan))
                {
                    for (var i = 0; i < largeSize / block.Length; i++)
                    {
                        Array.Fill(block, (byte)((i * 19 + 7) & 0xFF));
                        expectedHash.AppendData(block);
                        await ws.WriteAsync(block);
                    }
                }
                var expectedSha = Convert.ToHexString(expectedHash.GetHashAndReset());
                var streamedReadBack = await File.ReadAllBytesAsync(largePath);
                Assert.Equal(largeSize, streamedReadBack.Length);
                Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(streamedReadBack)));

                File.Delete(largePath);
                Assert.False(File.Exists(largePath));
                output.WriteLine($"Live Dokan v2 smoke test passed on {driveRoot} (read, seek, 17 MiB zero-disk stream, rename, delete).");
            }
            finally
            {
                DokanUsbDriveProvider.MountedDrivesChanged -= onChanged;
            }

            // 5. Verify clean unmount on Dispose().
            Assert.Null(DokanUsbDriveProvider.MountedLetterFor(vaultId));
            var unmountDeadline = DateTime.UtcNow.AddSeconds(5);
            while (Directory.Exists($"{mountedLetter}:\\") && DateTime.UtcNow < unmountDeadline)
                await Task.Delay(50);
            Assert.False(Directory.Exists($"{mountedLetter}:\\"), $"Drive {mountedLetter}:\\ stayed mounted after Dispose.");
        }
    }

    // ---------------------------------------------------------------- 4. UI tests for VaultSettingsExperimental

    [Fact]
    public void VaultSettingsExperimental_toggle_disabled_without_driver_and_persists_with_driver()
    {
        var vaultDir = Path.Combine(_root, "ui-vault");
        CryptomatorVaultCreator.Create(vaultDir, "password");
        var location = VaultStorage.GoogleDrivePrefix + "dokan-ui-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultDir));
        var vault = new VaultProfile
        {
            Id = "dokan-ui-1",
            Name = "DokanUiVault",
            EncryptedFolder = location,
            DrivePath = "/My Drive/CryptDrive/DokanUiVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "DokanUiVault")
        };

        AppSettings.PathForTesting.Value = Path.Combine(_root, "ui-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        // Official feature: works even when ExperimentalFeatures is false (and in Store builds).
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;

        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);

                // Case 1: Driver NOT installed -> toggle exists in VaultSettingsExperimental, is disabled, and uses official copy without "（実験的）".
                DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
                var window1 = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var settingsWin = window1.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(settingsWin);
                    var expCard = FindByAutomationId<Border>(settingsWin!, "VaultSettingsExperimental");
                    Assert.NotNull(expCard);
                    var cardText = CollectText(expCard!);
                    Assert.Contains("仮想 USB ドライブとしてマウント", cardText);
                    Assert.DoesNotContain("（実験的）", cardText);
                    Assert.Contains("PC のローカル ストレージを一切使わず、Google ドライブを外付け USB メモリのように D ドライブや Z ドライブなどとして直接使えます。※この機能にはオープンソースの仮想ドライブ ライブラリ「Dokan」の別途インストールが必要です（標準のエクスプローラー連携はこのアプリ単体で使えます）。", cardText);
                    Assert.Contains("DokanSetup.exe", cardText);
                    Assert.Contains("Assets", cardText);
                    var toggle = FindByAutomationId<ToggleButton>(expCard!, "UsbDriveMountToggle");
                    Assert.NotNull(toggle);
                    Assert.False(toggle!.IsEnabled);
                    Assert.Equal("Dokan Library（v2）を別途インストールすると有効化できます", toggle.ToolTip as string);
                    Assert.Null(FindByAutomationId<ComboBox>(expCard!, "UsbDriveLetterCombo"));
                    var openDokanBtn = FindByAutomationId<Button>(expCard!, "OpenDokanDownloadButton");
                    Assert.NotNull(openDokanBtn);
                    Assert.True(openDokanBtn!.IsEnabled);
                    Assert.Equal(DokanUsbDriveProvider.OfficialReleasesUrl, openDokanBtn.ToolTip as string);
                    Assert.Equal(System.Windows.Controls.Primitives.PlacementMode.Top, ToolTipService.GetPlacement(openDokanBtn));
                    var btnPanel = Assert.IsType<StackPanel>(openDokanBtn.Content);
                    Assert.Equal(Orientation.Horizontal, btnPanel.Orientation);
                    Assert.Contains(btnPanel.Children.OfType<System.Windows.Shapes.Path>(), _ => true);
                    Assert.Contains(btnPanel.Children.OfType<TextBlock>(), tb => tb.Text == "Dokan 公式ページを開く");
                    Assert.Contains(btnPanel.Children.OfType<TextBlock>(), tb => tb.Text == "\uE8A7");
                    string? openedUrl = null;
                    var prevBrowser = CryptDriveWindow.OpenBrowserForTesting.Value;
                    CryptDriveWindow.OpenBrowserForTesting.Value = url => openedUrl = url;
                    try
                    {
                        openDokanBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Assert.Equal(DokanUsbDriveProvider.OfficialReleasesUrl, openedUrl);
                    }
                    finally
                    {
                        CryptDriveWindow.OpenBrowserForTesting.Value = prevBrowser;
                    }
                    window1.CloseVaultSettingsForTesting();
                }
                finally
                {
                    window1.AllowClose = true;
                    window1.Close();
                }

                // Case 2: Driver installed -> sub-options always visible (grayed out when OFF), pending edits discarded on cancel, and persisted only when clicking OK（設定を適用）.
                DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
                var window2 = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    // 2a. Discard pending changes when closed without clicking apply button.
                    var cancelWin = window2.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(cancelWin);
                    var cancelCard = FindByAutomationId<Border>(cancelWin!, "VaultSettingsExperimental");
                    Assert.NotNull(cancelCard);
                    var cancelCardText = CollectText(cancelCard!);
                    Assert.Contains("仮想ドライブ ライブラリ（Dokan）を使い、PC のローカル ストレージを一切消費せず Google ドライブを外付け USB メモリのように D ドライブや Z ドライブなどとして直接使えます（通常の同期フォルダーから切り替わります）。", cancelCardText);
                    Assert.DoesNotContain("（実験的）", cancelCardText);
                    var cancelToggle = FindByAutomationId<ToggleButton>(cancelCard!, "UsbDriveMountToggle");
                    var cancelSubOptions = FindByAutomationId<StackPanel>(cancelCard!, "UsbDriveSubOptions");
                    var cancelCombo = FindByAutomationId<ComboBox>(cancelCard!, "UsbDriveLetterCombo");
                    var cancelSharedToggle = FindByAutomationId<ToggleButton>(cancelCard!, "UsbAllowOtherSessionsToggle");
                    Assert.NotNull(cancelToggle);
                    Assert.NotNull(cancelSubOptions);
                    Assert.NotNull(cancelCombo);
                    Assert.NotNull(cancelSharedToggle);
                    Assert.Null(FindByAutomationId<Button>(cancelCard!, "OpenDokanDownloadButton"));
                    Assert.True(cancelToggle!.IsEnabled);
                    Assert.Equal(Visibility.Visible, cancelSubOptions!.Visibility);
                    Assert.False(cancelCombo!.IsEnabled);
                    Assert.False(cancelSharedToggle!.IsEnabled);
                    Assert.Equal("「仮想 USB ドライブとしてマウント」をオンにすると設定できます", cancelCombo.ToolTip as string);
                    Assert.Equal("「仮想 USB ドライブとしてマウント」をオンにすると設定できます", cancelSharedToggle.ToolTip as string);

                    var cancelRoot = (FrameworkElement)cancelWin!.Content;
                    cancelRoot.Measure(new Size(cancelWin.Width, double.PositiveInfinity));
                    var cancelHeightOff = cancelRoot.DesiredSize.Height;
                    Assert.True(cancelHeightOff <= 640, $"Vault settings height {cancelHeightOff:0.0} > 640 DIP");

                    cancelToggle.IsChecked = true;
                    cancelToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(Visibility.Visible, cancelSubOptions.Visibility);
                    Assert.True(cancelCombo.IsEnabled);
                    Assert.Null(cancelCombo.ToolTip);
                    Assert.True(cancelSharedToggle.IsEnabled);
                    Assert.Null(cancelSharedToggle.ToolTip);
                    cancelRoot.InvalidateMeasure();
                    cancelRoot.Measure(new Size(cancelWin.Width, double.PositiveInfinity));
                    Assert.Equal(cancelHeightOff, cancelRoot.DesiredSize.Height);

                    cancelCombo.SelectedItem = cancelCombo.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == "K");
                    // Not yet saved before pressing OK（設定を適用）.
                    Assert.False(Assert.Single(AppSettings.Load().Vaults).UsbDriveMount);
                    Assert.Equal("", Assert.Single(AppSettings.Load().Vaults).UsbDriveLetter);
                    window2.CloseVaultSettingsForTesting();
                    Assert.False(Assert.Single(AppSettings.Load().Vaults).UsbDriveMount);

                    // 2b. Apply pending changes by clicking VaultSettingsApplyButton ("OK（設定を適用）").
                    var settingsWin = window2.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(settingsWin);
                    var expCard = FindByAutomationId<Border>(settingsWin!, "VaultSettingsExperimental");
                    Assert.NotNull(expCard);
                    var toggle = FindByAutomationId<ToggleButton>(expCard!, "UsbDriveMountToggle");
                    var subOptions = FindByAutomationId<StackPanel>(expCard!, "UsbDriveSubOptions");
                    var combo = FindByAutomationId<ComboBox>(expCard!, "UsbDriveLetterCombo");
                    var applyBtn = FindByAutomationId<Button>(settingsWin!, "VaultSettingsApplyButton");
                    Assert.NotNull(toggle);
                    Assert.NotNull(subOptions);
                    Assert.NotNull(combo);
                    Assert.NotNull(applyBtn);
                    Assert.Equal("OK（設定を適用）", applyBtn!.Content as string);
                    Assert.Equal(Visibility.Visible, subOptions!.Visibility);
                    Assert.False(combo!.IsEnabled);

                    toggle!.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(Visibility.Visible, subOptions.Visibility);
                    Assert.True(combo.IsEnabled);
                    combo.SelectedItem = combo.Items.Cast<ComboBoxItem>().Single(item => (string)item.Tag == "M");
                    // Still pending until OK（設定を適用） is clicked.
                    Assert.False(Assert.Single(AppSettings.Load().Vaults).UsbDriveMount);

                    applyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitForDispatcherCondition(() => window2.OpenVaultSettingsIdForTesting is null, TimeSpan.FromSeconds(5));

                    var afterApply = Assert.Single(AppSettings.Load().Vaults);
                    Assert.True(afterApply.UsbDriveMount);
                    Assert.Equal("M", afterApply.UsbDriveLetter);

                    // 2c. Re-opening settings shows virtual USB metadata and enabled sub-options.
                    var usbWin = window2.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(usbWin);
                    var syncFolderText = FindByAutomationId<TextBlock>(usbWin!, "VaultInfoSyncFolder");
                    Assert.NotNull(syncFolderText);
                    Assert.Equal("仮想 USB ドライブ（解錠時にマウント）", syncFolderText!.Text);
                    Assert.Contains("PC のローカル ストレージを一切使わず、メモリ経由で外付け USB メモリのように直接読み書きします。",
                        System.Windows.Automation.AutomationProperties.GetHelpText(syncFolderText));
                    var usbSubOptions = FindByAutomationId<StackPanel>(usbWin!, "UsbDriveSubOptions");
                    var usbCombo = FindByAutomationId<ComboBox>(usbWin!, "UsbDriveLetterCombo");
                    Assert.NotNull(usbSubOptions);
                    Assert.NotNull(usbCombo);
                    Assert.Equal(Visibility.Visible, usbSubOptions!.Visibility);
                    Assert.True(usbCombo!.IsEnabled);
                    window2.CloseVaultSettingsForTesting();

                    // 2d. When driver becomes missing while vault.UsbDriveMount == true:
                    //     - VaultInfoSyncFolder falls back honestly to SyncFolder (not virtual USB text).
                    //     - UsbDriveMountToggle stays enabled so the user can turn it OFF (then disables & refuses turning back ON).
                    DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
                    var missingWin = window2.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(missingWin);
                    var fallbackSyncText = FindByAutomationId<TextBlock>(missingWin!, "VaultInfoSyncFolder");
                    Assert.NotNull(fallbackSyncText);
                    Assert.NotEqual("仮想 USB ドライブ（解錠時にマウント）", fallbackSyncText!.Text);
                    Assert.Contains("DokanUiVault", fallbackSyncText.Text);
                    Assert.Contains("開いたファイルと「常に保持する」にしたファイルだけがこのPCに保存されます。",
                        System.Windows.Automation.AutomationProperties.GetHelpText(fallbackSyncText));
                    var missingExpCard = FindByAutomationId<Border>(missingWin!, "VaultSettingsExperimental");
                    Assert.NotNull(missingExpCard);
                    var missingToggle = FindByAutomationId<ToggleButton>(missingExpCard!, "UsbDriveMountToggle");
                    Assert.NotNull(missingToggle);
                    Assert.True(missingToggle!.IsChecked);
                    Assert.True(missingToggle.IsEnabled);

                    // Turn OFF while Dokan is missing -> stays unchecked and becomes disabled with tooltip.
                    missingToggle.IsChecked = false;
                    missingToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(missingToggle.IsChecked);
                    Assert.False(missingToggle.IsEnabled);
                    Assert.Equal("Dokan Library（v2）を別途インストールすると有効化できます", missingToggle.ToolTip as string);

                    // Refuses turning back ON while Dokan is missing.
                    missingToggle.IsChecked = true;
                    missingToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(missingToggle.IsChecked);

                    // Applying persists UsbDriveMount = false.
                    var missingApplyBtn = FindByAutomationId<Button>(missingWin!, "VaultSettingsApplyButton");
                    Assert.NotNull(missingApplyBtn);
                    missingApplyBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitForDispatcherCondition(() => window2.OpenVaultSettingsIdForTesting is null, TimeSpan.FromSeconds(5));
                    Assert.False(Assert.Single(AppSettings.Load().Vaults).UsbDriveMount);
                }
                finally
                {
                    window2.AllowClose = true;
                    window2.Close();
                }
            });
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
            Google.GoogleAccount.SignedInForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public void Exclusive_mount_mode_helpers_and_drive_icon_registry_and_dev_icon_filenames()
    {
        // 1. Exclusive mount mode: UsesVirtualUsb and UsesExplorerSync are mutually exclusive without requiring ExperimentalFeatures.
        var vault = new VaultProfile
        {
            Id = "excl-1", Name = "Exclusive", EncryptedFolder = "googledrive:excl",
            ExplorerSync = true, SyncFolder = @"C:\Vaults\Exclusive", UsbDriveMount = true
        };
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        try
        {
            Assert.True(TrayApplication.UsesVirtualUsb(vault));
            Assert.False(TrayApplication.UsesExplorerSync(vault));

            var normalVault = vault with { UsbDriveMount = false };
            Assert.False(TrayApplication.UsesVirtualUsb(normalVault));
            Assert.True(TrayApplication.UsesExplorerSync(normalVault));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
        }

        // 2. Production uses official CryptDrive.ico / CryptDrive-explorer.ico; dev mode switches to isolated yellow -dev icon filenames.
        VaultCatalog.IsDevModeForTesting.Value = false;
        try
        {
            Assert.Equal("CryptDrive.ico", Path.GetFileName(AppIcon.IconFile));
            Assert.Equal("CryptDrive-explorer.ico", Path.GetFileName(AppIcon.ExplorerIconFile));
            VaultCatalog.IsDevModeForTesting.Value = true;
            Assert.Equal("CryptDrive-dev.ico", Path.GetFileName(AppIcon.IconFile));
            Assert.Equal("CryptDrive-dev-explorer.ico", Path.GetFileName(AppIcon.ExplorerIconFile));
        }
        finally
        {
            VaultCatalog.IsDevModeForTesting.Value = null;
        }

        // 3. Drive icon registry writes CryptDriveManaged=1 + DefaultIcon, never deletes user-owned keys, and cleans stale keys.
        var testRegBase = $@"Software\CryptDriveTests\Drives-{Guid.NewGuid():N}";
        DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = testRegBase;
        try
        {
            DokanUsbDriveProvider.RegisterDriveIcon('Z');
            using (var zKey = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Z"))
            {
                Assert.NotNull(zKey);
                Assert.Equal(1, zKey!.GetValue("CryptDriveManaged"));
                using var defIcon = zKey.OpenSubKey("DefaultIcon");
                Assert.Equal($"\"{AppIcon.IconFile}\",0", defIcon?.GetValue(""));
            }

            // User-customized key on Y (no CryptDriveManaged=1) must NEVER be touched by UnregisterDriveIcon or CleanupStaleDriveIcons.
            using (var yKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\Y"))
            using (var yIcon = yKey.CreateSubKey("DefaultIcon"))
                yIcon.SetValue("", @"C:\custom\my.ico,0");

            DokanUsbDriveProvider.UnregisterDriveIcon('Y');
            using (var yCheck = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Y"))
                Assert.NotNull(yCheck);

            // Stale cleanup removes Z when Z is not mounted in logicalDrivesMask, keeps X when X is mounted, keeps user key Y.
            DokanUsbDriveProvider.RegisterDriveIcon('X');
            DokanUsbDriveProvider.CleanupStaleDriveIcons(MaskFor('C', 'X'));

            using (var zAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Z"))
                Assert.Null(zAfter);
            using (var xAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\X"))
                Assert.NotNull(xAfter);
            using (var yAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Y"))
                Assert.NotNull(yAfter);

            DokanUsbDriveProvider.UnregisterDriveIcon('X');
            using (var xRemoved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\X"))
                Assert.Null(xRemoved);
        }
        finally
        {
            DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = null;
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRegBase, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task HasActiveWrites_tracks_open_dirty_write_sessions()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ActiveWritesTest", cts.Token);
            Assert.False(ops.HasActiveWrites);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\writing.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.True(ops.HasActiveWrites);

            var bytes = Encoding.UTF8.GetBytes("in-flight");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\writing.txt", bytes, out _, 0, info));
            Assert.True(ops.HasActiveWrites);

            ops.Cleanup("\\writing.txt", info);
            ops.CloseFile("\\writing.txt", info);
            Assert.False(ops.HasActiveWrites);
        }
    }

    [Fact]
    public async Task Concurrent_overlapping_ReadFile_on_single_handle_returns_exact_plaintext()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            const int chunkCount = 16;
            const int chunkSize = 512 * 1024;
            var plaintext = new byte[chunkCount * chunkSize];
            RandomNumberGenerator.Fill(plaintext);
            using (var ms = new MemoryStream(plaintext))
                await backend.PutFileAsync("parallel-read.bin", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ParallelReadTest", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\parallel-read.bin", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));

            using var startGate = new ManualResetEventSlim(false);
            var tasks = Enumerable.Range(0, chunkCount).Select(index => Task.Run(() =>
            {
                startGate.Wait(cts.Token);
                var buf = new byte[chunkSize];
                var offset = (long)index * chunkSize;
                var status = ops.ReadFile("\\parallel-read.bin", buf, out var read, offset, info);
                return (Index: index, Status: status, Read: read, Data: buf);
            })).ToArray();

            startGate.Set();
            var results = await Task.WhenAll(tasks);

            foreach (var r in results)
            {
                Assert.Equal(DokanResult.Success, r.Status);
                Assert.Equal(chunkSize, r.Read);
                Assert.Equal(plaintext.AsSpan(r.Index * chunkSize, chunkSize).ToArray(), r.Data);
            }

            ops.Cleanup("\\parallel-read.bin", info);
            ops.CloseFile("\\parallel-read.bin", info);
        }
    }

    [Fact]
    public async Task Out_of_order_overlapping_WriteFile_in_streaming_mode_reorders_and_aborts_unfilled_gap()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ReorderWriteTest", cts.Token);

            const int chunkSize = 4 * 1024 * 1024;
            const int totalSize = 20 * 1024 * 1024; // > 16 MiB RamBufferThreshold -> enters Pipe streaming immediately
            var expected = new byte[totalSize];
            RandomNumberGenerator.Fill(expected);
            var expectedSha = Convert.ToHexString(SHA256.HashData(expected));

            // 1. Pre-sized 20 MiB file (> 16 MiB threshold) starts Pipe streaming immediately even with out-of-order writes
            //    (0, 8 MiB, 4 MiB, 12 MiB, 16 MiB), and commits exact SHA-256.
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\reordered.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\reordered.bin", totalSize, info));

            foreach (var chunkIndex in new[] { 0, 2, 1, 3, 4 })
            {
                var slice = expected.AsSpan(chunkIndex * chunkSize, chunkSize).ToArray();
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\reordered.bin", slice, out var written, (long)chunkIndex * chunkSize, info));
                Assert.Equal(chunkSize, written);
            }
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\reordered.bin", info));
            ops.Cleanup("\\reordered.bin", info);
            ops.CloseFile("\\reordered.bin", info);

            using (var verifyMs = new MemoryStream())
            {
                await backend.ReadFileAsync("reordered.bin", verifyMs);
                Assert.Equal(totalSize, verifyMs.Length);
                Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(verifyMs.ToArray())));
            }

            // 2. Unfilled gap at Cleanup aborts without committing corrupt/truncated data.
            var gapInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\gapped.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, gapInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\gapped.bin", totalSize, gapInfo));

            // Write offsets 0 and 8 MiB, leaving 4 MiB..8 MiB unfilled.
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\gapped.bin", expected[..chunkSize], out _, 0, gapInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\gapped.bin", expected[(2 * chunkSize)..(3 * chunkSize)], out _, 2L * chunkSize, gapInfo));

            ops.Cleanup("\\gapped.bin", gapInfo);
            ops.CloseFile("\\gapped.bin", gapInfo);

            Assert.Null(await backend.CurrentFileAsync("gapped.bin"));
        }
    }

    [Fact]
    public void WindowIdentity_EffectiveId_and_relaunch_isolate_dev_experimental_taskbar_icon()
    {
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        VaultCatalog.IsDevModeForTesting.Value = false;
        try
        {
            Assert.Equal(WindowIdentity.Settings, WindowIdentity.EffectiveId(WindowIdentity.Settings));
            Assert.Equal(WindowIdentity.Explorer, WindowIdentity.EffectiveId(WindowIdentity.Explorer));

            // Dev mode without ExperimentalFeatures: Dev AUMID + (Dev) display name, no --dev-experimental flag.
            VaultCatalog.IsDevModeForTesting.Value = true;
            Assert.Equal("hinatamaxxx.CryptDrive.Dev.Settings", WindowIdentity.EffectiveId(WindowIdentity.Settings));
            Assert.Equal("hinatamaxxx.CryptDrive.Dev.Explorer", WindowIdentity.EffectiveId(WindowIdentity.Explorer));

            OnSta(() =>
            {
                var exe = Environment.ProcessPath!;
                var win = new Window { Width = 1, Height = 1, ShowInTaskbar = false };
                try
                {
                    var handle = new System.Windows.Interop.WindowInteropHelper(win).EnsureHandle();
                    Assert.True(WindowIdentity.Set(handle, WindowIdentity.Settings));
                    Assert.Equal("hinatamaxxx.CryptDrive.Dev.Settings", WindowIdentity.GetProperty(handle, 5));
                    Assert.Equal($"\"{exe}\" settings", WindowIdentity.GetProperty(handle, 2));
                    Assert.Equal($"{AppIcon.IconFile},0", WindowIdentity.GetProperty(handle, 3));
                    Assert.Equal("CryptDrive (Dev)", WindowIdentity.GetProperty(handle, 4));

                    // With ExperimentalFeatures active: also appends --dev-experimental to RelaunchCommand.
                    VaultCatalog.ExperimentalFeaturesForTesting.Value = true;
                    Assert.True(WindowIdentity.Set(handle, WindowIdentity.Settings));
                    Assert.Equal($"\"{exe}\" settings --dev-experimental", WindowIdentity.GetProperty(handle, 2));
                }
                finally { win.Close(); }
            });
        }
        finally
        {
            VaultCatalog.IsDevModeForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
        }
    }

    private sealed class CountingReadBackend(IVaultBackend inner) : IVaultBackend
    {
        private int _openReadCalls;
        private int _handleReadCalls;
        private int _listChildrenCalls;

        public int OpenReadCalls => Volatile.Read(ref _openReadCalls);
        public int HandleReadCalls => Volatile.Read(ref _handleReadCalls);
        public int ListChildrenCalls => Volatile.Read(ref _listChildrenCalls);

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _listChildrenCalls);
            return inner.ListChildrenAsync(directory, cancellationToken);
        }
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) =>
            OpenReadAsync(vaultPath, expectedSize, expectedVersion: null, cancellationToken);
        public async Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _openReadCalls);
            var handle = await inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
            return new VaultReadHandle((offset, destination, ct) =>
            {
                Interlocked.Increment(ref _handleReadCalls);
                return handle.ReadAsync(offset, destination, ct);
            }, handle);
        }
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    private sealed class CountingStorageForReadAhead(IVaultStorage inner) : IVaultStorage
    {
        private int _rangeReads;
        private long _rangeBytes;
        public int RangeReads => Volatile.Read(ref _rangeReads);
        public long RangeBytes => Volatile.Read(ref _rangeBytes);
        public Func<int, CancellationToken, ValueTask>? OnBeforeRangeRead { get; set; }
        public void Reset() { Interlocked.Exchange(ref _rangeReads, 0); Interlocked.Exchange(ref _rangeBytes, 0); }

        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();

        public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken cancellationToken)
        {
            var session = await inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
            return new CountingSession(this, session);
        }

        private sealed class CountingSession(CountingStorageForReadAhead owner, IStorageReadSession inner) : IStorageReadSession
        {
            public string ObjectId => inner.ObjectId;
            public string Revision => inner.Revision;
            public bool Shareable => inner.Shareable;
            public long Length => inner.Length;
            public async ValueTask<int> ReadAtAsync(long offset, Memory<byte> destination, CancellationToken cancellationToken, Action<int>? received = null)
            {
                if (offset > 0 || destination.Length > CryptomatorFormat.HeaderSize)
                {
                    var callNumber = Interlocked.Increment(ref owner._rangeReads);
                    if (owner.OnBeforeRangeRead is { } hook)
                        await hook(callNumber, cancellationToken).ConfigureAwait(false);
                }
                var n = await inner.ReadAtAsync(offset, destination, cancellationToken, received);
                Interlocked.Add(ref owner._rangeBytes, n);
                return n;
            }
            public ValueTask DisposeAsync() => inner.DisposeAsync();
        }
    }

    [Fact]
    public async Task Shared_8MiB_block_cache_coalesces_16_concurrent_1MiB_reads_and_handles_random_seek()
    {
        var vaultDir = Path.Combine(_root, "vault-ra-" + Guid.NewGuid().ToString("N")[..8]);
        CryptomatorVaultCreator.Create(vaultDir, "test-pass");
        var key = VaultKeys.UnlockWithPassword(vaultDir, "test-pass");
        var countingStorage = new CountingStorageForReadAhead(new LocalVaultStorage(vaultDir));
        var inner = new NativeVaultBackend(new NativeVault(countingStorage, key));
        CryptographicOperations.ZeroMemory(key);
        var backend = new CountingReadBackend(inner);
        await using (backend)
        {
            const int totalSize = 22 * 1024 * 1024;
            const int sliceSize = 1024 * 1024;
            const int concurrentSlices = 16; // 0..16 MiB
            var plaintext = new byte[totalSize];
            RandomNumberGenerator.Fill(plaintext);
            using (var ms = new MemoryStream(plaintext))
                await backend.PutFileAsync("video.mp4", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "BlockCacheTest", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\video.mp4", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));
            countingStorage.Reset();

            // 16 concurrent 1 MiB reads across 0..16 MiB must coalesce in NativeVault's single-layer read-ahead (far fewer than 16 storage reads).
            // Use 16 dedicated OS threads with a deterministic slice-0 head-start barrier so 2-vCPU CI runners never serialize
            // Task.Run items in LIFO reverse order (15..0) before concurrent readers overlap in NativeVault.Reads.
            using var ready = new CountdownEvent(concurrentSlices);
            using var slice0Gate = new ManualResetEventSlim(false);
            using var startGate = new ManualResetEventSlim(false);
            var secondReadEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            countingStorage.OnBeforeRangeRead = async (callNumber, ct) =>
            {
                if (callNumber == 1)
                {
                    startGate.Set();
                    try { await secondReadEntered.Task.WaitAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false); }
                    catch (TimeoutException) { }
                }
                else
                {
                    secondReadEntered.TrySetResult();
                }
            };

            var results = new (int Index, NtStatus Status, int Read, byte[] Data)[concurrentSlices];
            var errors = new Exception?[concurrentSlices];
            var threads = new Thread[concurrentSlices];
            for (var i = 0; i < concurrentSlices; i++)
            {
                var index = i;
                var thread = new Thread(() =>
                {
                    try
                    {
                        ready.Signal();
                        if (index == 0) slice0Gate.Wait(cts.Token);
                        else startGate.Wait(cts.Token);
                        var buf = new byte[sliceSize];
                        var offset = (long)index * sliceSize;
                        var status = ops.ReadFile("\\video.mp4", buf, out var read, offset, info);
                        results[index] = (Index: index, Status: status, Read: read, Data: buf);
                    }
                    catch (Exception ex)
                    {
                        errors[index] = ex;
                    }
                })
                {
                    IsBackground = true,
                    Name = $"DokanReadCoalesce-{index}"
                };
                threads[index] = thread;
                thread.Start();
            }

            try
            {
                ready.Wait(cts.Token);
                slice0Gate.Set();
                foreach (var thread in threads) thread.Join();
            }
            finally
            {
                startGate.Set();
                countingStorage.OnBeforeRangeRead = null;
            }

            foreach (var err in errors)
                if (err is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(err).Throw();

            foreach (var r in results)
            {
                Assert.Equal(DokanResult.Success, r.Status);
                Assert.Equal(sliceSize, r.Read);
                Assert.Equal(plaintext.AsSpan(r.Index * sliceSize, sliceSize).ToArray(), r.Data);
            }

            Assert.Equal(1, backend.OpenReadCalls);
            Assert.True(countingStorage.RangeReads < concurrentSlices, $"Expected 16 concurrent 1 MiB reads to coalesce in NativeVault.Reads (< 16 storage reads), got {countingStorage.RangeReads}.");

            // Random seek to near EOF (MP4 moov atom at 20 MiB) and back to 0 must return exact bytes.
            const int moovOffset = 20 * 1024 * 1024;
            var moovBuf = new byte[64 * 1024];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\video.mp4", moovBuf, out var moovRead, moovOffset, info));
            Assert.Equal(moovBuf.Length, moovRead);
            Assert.Equal(plaintext.AsSpan(moovOffset, moovBuf.Length).ToArray(), moovBuf);

            var headBuf = new byte[64 * 1024];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\video.mp4", headBuf, out var headRead, 0, info));
            Assert.Equal(headBuf.Length, headRead);
            Assert.Equal(plaintext.AsSpan(0, headBuf.Length).ToArray(), headBuf);

            ops.Cleanup("\\video.mp4", info);
            ops.CloseFile("\\video.mp4", info);
        }
    }

    [Fact]
    public async Task Incremental_dirCache_updates_avoid_relisting_parent_across_20_sequential_file_writes()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new CountingReadBackend(inner);
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "DirCacheTest", cts.Token);

            const int fileCount = 20;
            for (var i = 0; i < fileCount; i++)
            {
                var fileName = $"\\item-{i:D2}.txt";
                var payload = Encoding.UTF8.GetBytes($"payload-{i:D2}-content");
                var writeInfo = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile(fileName, DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, writeInfo));
                Assert.Equal(DokanResult.Success, ops.WriteFile(fileName, payload, out var written, 0, writeInfo));
                Assert.Equal(payload.Length, written);
                ops.Cleanup(fileName, writeInfo);
                ops.CloseFile(fileName, writeInfo);
            }

            // FindFiles on root must list all 20 newly written files accurately with at most 1 ListChildrenAsync call total.
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var entries, rootInfo));
            ops.Cleanup("\\", rootInfo);
            ops.CloseFile("\\", rootInfo);

            Assert.True(ops.DirectoryListCalls <= 1, $"Expected <= 1 directory list call for 20 writes, got {ops.DirectoryListCalls}.");
            Assert.True(backend.ListChildrenCalls <= 1, $"Expected <= 1 backend ListChildrenAsync call for 20 writes, got {backend.ListChildrenCalls}.");
            Assert.Equal(fileCount, entries.Count);
            for (var i = 0; i < fileCount; i++)
            {
                var expectedName = $"item-{i:D2}.txt";
                var expectedLen = Encoding.UTF8.GetByteCount($"payload-{i:D2}-content");
                Assert.Contains(entries, e => e.FileName == expectedName && e.Length == expectedLen);
            }
        }
    }

    private sealed class DoubleBufferTestDriveHandler : HttpMessageHandler
    {
        private readonly object _gate = new();
        private int _concurrentPuts;
        public int MaxConcurrentPuts;
        public List<(long From, long To, long? Total)> PutRanges { get; } = [];
        public MemoryStream Received { get; } = new();
        public long ExpectedTotal;
        public int? FailOnPutIndex;
        public TaskCompletionSource<bool>? FirstPutEntered;
        public TaskCompletionSource<bool>? AllowFirstPutToFinish;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri!.ToString();
            if (url.Contains("uploadType=resumable"))
            {
                ExpectedTotal = request.Headers.TryGetValues("X-Upload-Content-Length", out var vals) ? long.Parse(vals.Single()) : -1;
                var start = new HttpResponseMessage(HttpStatusCode.OK);
                start.Headers.Location = new Uri("https://double-buffer.example/session");
                return start;
            }
            if (request.Method == HttpMethod.Delete && url.StartsWith("https://double-buffer.example/session", StringComparison.Ordinal))
            {
                return new HttpResponseMessage((HttpStatusCode)499);
            }
            if (url.StartsWith("https://double-buffer.example/session", StringComparison.Ordinal))
            {
                var active = Interlocked.Increment(ref _concurrentPuts);
                lock (_gate)
                {
                    if (active > MaxConcurrentPuts) MaxConcurrentPuts = active;
                }
                try
                {
                    var range = request.Content!.Headers.ContentRange!;
                    var body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                    int putIndex;
                    lock (_gate)
                    {
                        putIndex = PutRanges.Count;
                        if (range.From != Received.Length)
                            throw new InvalidOperationException($"Out-of-order PUT: expected offset {Received.Length}, got {range.From}");
                        PutRanges.Add((range.From!.Value, range.To!.Value, range.Length));
                    }

                    if (putIndex == 0 && FirstPutEntered is not null && AllowFirstPutToFinish is not null)
                    {
                        FirstPutEntered.TrySetResult(true);
                        await AllowFirstPutToFinish.Task.WaitAsync(cancellationToken);
                    }

                    if (FailOnPutIndex == putIndex)
                    {
                        return new HttpResponseMessage(HttpStatusCode.Forbidden)
                        {
                            Content = new StringContent("""{"error":{"message":"Simulated permanent chunk error","errors":[{"reason":"forbidden"}]}}""", Encoding.UTF8, "application/json")
                        };
                    }

                    long totalReceived;
                    lock (_gate)
                    {
                        Received.Write(body, 0, body.Length);
                        totalReceived = Received.Length;
                    }

                    var finalTotal = range.Length ?? ExpectedTotal;
                    if (finalTotal >= 0 && totalReceived == finalTotal)
                    {
                        return new HttpResponseMessage(HttpStatusCode.OK)
                        {
                            Content = new StringContent($$"""{"id":"dbl1","name":"stream.c9r","mimeType":"application/octet-stream","size":"{{totalReceived}}","modifiedTime":"2026-10-27T00:00:00.000Z","parents":["folder"]}""", Encoding.UTF8, "application/json")
                        };
                    }

                    var partial = new HttpResponseMessage((HttpStatusCode)308);
                    partial.Headers.TryAddWithoutValidation("Range", $"bytes=0-{totalReceived - 1}");
                    return partial;
                }
                finally
                {
                    Interlocked.Decrement(ref _concurrentPuts);
                }
            }
            throw new InvalidOperationException("Unexpected request: " + url);
        }
    }

    [Fact]
    public async Task DoubleBuffered_ChunkedUploadStream_overlaps_fill_with_PUT_preserves_order_and_propagates_background_error()
    {
        // Use 2 MiB chunk size so 3.5x = 7 MiB exceeds DriveApi.SmallUpload (5 MiB) and exercises resumable ChunkedUploadStream.
        const int chunkSize = 2 * 1024 * 1024;
        const int payloadSize = (chunkSize * 3) + (chunkSize / 2); // 3.5 * ChunkSize (7 MiB)
        var payload = new byte[payloadSize];
        RandomNumberGenerator.Fill(payload);
        var expectedSha = Convert.ToHexString(SHA256.HashData(payload));
        var expectedMd5 = Convert.ToHexString(MD5.HashData(payload));

        // 1. Happy path: 3.5x chunk upload overlaps chunk 1 fill with chunk 0 PUT, keeps strict sequential PUT order, matches SHA-256 & MD5.
        var handler = new DoubleBufferTestDriveHandler
        {
            FirstPutEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            AllowFirstPutToFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var api = new DriveApi(_ => Task.FromResult("token"), handler)
        {
            RetryDelay = TimeSpan.FromMilliseconds(1),
            ChunkSize = chunkSize
        };

        var chunk1FilledWhilePut0InFlight = false;
        var item = await api.UploadAsync("folder", "stream.c9r", payload.Length, null, async stream =>
        {
            // Write chunk 0 -> launches PUT 0 in background without blocking.
            await stream.WriteAsync(payload.AsMemory(0, chunkSize));
            await handler.FirstPutEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Fill almost all of chunk 1 while PUT 0 is still blocked in flight (proves double-buffering overlap!).
            await stream.WriteAsync(payload.AsMemory(chunkSize, chunkSize - 1024));
            chunk1FilledWhilePut0InFlight = !handler.AllowFirstPutToFinish.Task.IsCompleted;

            // Release PUT 0 and finish writing the remaining bytes through 3.5x chunks.
            handler.AllowFirstPutToFinish.TrySetResult(true);
            var pos = (2 * chunkSize) - 1024;
            while (pos < payload.Length)
            {
                var step = Math.Min(65_537, payload.Length - pos);
                await stream.WriteAsync(payload.AsMemory(pos, step));
                pos += step;
            }
        }, CancellationToken.None);

        Assert.True(chunk1FilledWhilePut0InFlight, "Expected chunk 1 to be filled in RAM while chunk 0 PUT was still in flight.");
        Assert.Equal(1, handler.MaxConcurrentPuts);
        Assert.Equal(4, handler.PutRanges.Count);
        Assert.Equal((0L, chunkSize - 1L, (long?)payloadSize), handler.PutRanges[0]);
        Assert.Equal((chunkSize, (2L * chunkSize) - 1, (long?)payloadSize), handler.PutRanges[1]);
        Assert.Equal((2L * chunkSize, (3L * chunkSize) - 1, (long?)payloadSize), handler.PutRanges[2]);
        Assert.Equal((3L * chunkSize, payloadSize - 1L, (long?)payloadSize), handler.PutRanges[3]);
        Assert.Equal(payloadSize, item.Size);

        var uploaded = handler.Received.ToArray();
        Assert.Equal(expectedSha, Convert.ToHexString(SHA256.HashData(uploaded)));
        Assert.Equal(expectedMd5, Convert.ToHexString(MD5.HashData(uploaded)));

        // 2. Background _inFlightTask failure propagates cleanly without deadlock or unobserved task exception.
        var failingHandler = new DoubleBufferTestDriveHandler { FailOnPutIndex = 0 };
        var failingApi = new DriveApi(_ => Task.FromResult("token"), failingHandler)
        {
            RetryDelay = TimeSpan.FromMilliseconds(1),
            ChunkSize = chunkSize
        };

        var err = await Assert.ThrowsAsync<DriveApiException>(() =>
            failingApi.UploadAsync("folder", "fail.c9r", payload.Length, null, async stream =>
            {
                for (var pos = 0; pos < payload.Length; pos += 128 * 1024)
                    await stream.WriteAsync(payload.AsMemory(pos, Math.Min(128 * 1024, payload.Length - pos)));
            }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
        Assert.Equal(HttpStatusCode.Forbidden, err.StatusCode);

        // 3. Writer throws while chunk 0 PUT is still in flight -> DisposeAsync cancels & drains in-flight PUT cleanly without hanging.
        var abortHandler = new DoubleBufferTestDriveHandler
        {
            FirstPutEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously),
            AllowFirstPutToFinish = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously)
        };
        var abortApi = new DriveApi(_ => Task.FromResult("token"), abortHandler)
        {
            RetryDelay = TimeSpan.FromMilliseconds(1),
            ChunkSize = chunkSize
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            abortApi.UploadAsync("folder", "abort.c9r", payload.Length, null, async stream =>
            {
                await stream.WriteAsync(payload.AsMemory(0, chunkSize));
                await abortHandler.FirstPutEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                throw new InvalidOperationException("Simulated writer crash while PUT 0 is in flight.");
            }, CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(10)));
    }

    // ---------------------------------------------------------------- 5. Red-Team hardening & ★1 Cloud Status regression tests

    private sealed class DelayedFirstListBackend(IVaultBackend inner) : IVaultBackend
    {
        private int _listCount;
        public TaskCompletionSource<bool> FirstListEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> AllowFirstListToFinish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public VaultIndex Index => inner.Index;
        public async Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
        {
            var snapshot = await inner.ListChildrenAsync(directory, cancellationToken);
            if (directory == "" && Interlocked.Increment(ref _listCount) == 1)
            {
                FirstListEntered.TrySetResult(true);
                await AllowFirstListToFinish.Task.WaitAsync(cancellationToken);
            }
            return snapshot;
        }
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task GenerationStamped_dirCache_ignores_stale_concurrent_ListChildrenAsync_snapshot_after_commit()
    {
        var (inner, _) = CreateTestBackend();
        var delayed = new DelayedFirstListBackend(inner);
        await using (delayed)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(delayed, "DirGenAbaTest", cts.Token);

            // 1. Start a root listing that captures an empty snapshot and pauses before caching it.
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            var staleFindTask = Task.Run(() => ops.FindFiles("\\", out var staleEntries, rootInfo));
            await delayed.FirstListEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 2. While the stale snapshot is in flight, commit a new file directly into the vault & invalidate/upsert via Dokan.
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("fresh-commit")))
                await inner.PutFileAsync("fresh.txt", ms);
            ops.InvalidateDirectory("");

            // 3. Release the stale listing; generation mismatch must prevent it from poisoning _dirCache.
            delayed.AllowFirstListToFinish.TrySetResult(true);
            Assert.Equal(DokanResult.Success, await staleFindTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // 4. Subsequent FindFiles must NOT see the stale empty snapshot — it must relist and see fresh.txt.
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var afterEntries, rootInfo));
            Assert.Contains(afterEntries, e => e.FileName == "fresh.txt");
        }
    }

    [Fact]
    public async Task Rejected_seek_write_after_16MiB_streaming_poisons_session_and_does_not_overwrite_existing_file()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var originalContent = Encoding.UTF8.GetBytes("precious-original-file-content");
            using (var ms = new MemoryStream(originalContent))
                await backend.PutFileAsync("important.bin", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "PoisonTest", cts.Token);

            // Overwrite with FileMode.Create and stream > 16 MiB into Pipe mode.
            var writeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\important.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, writeInfo));

            const int chunkSize = 1024 * 1024;
            var chunk = new byte[chunkSize];
            Array.Fill(chunk, (byte)0xAB);
            for (var i = 0; i < 17; i++)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\important.bin", chunk, out var written, (long)i * chunkSize, writeInfo));
                Assert.Equal(chunkSize, written);
            }

            // Backward seek write in Pipe mode must fail AND poison the session.
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\important.bin", new byte[16], out _, 0, writeInfo));

            // Cleanup must abort without committing any corrupt partial file over the existing file.
            ops.Cleanup("\\important.bin", writeInfo);
            ops.CloseFile("\\important.bin", writeInfo);

            using var verifyMs = new MemoryStream();
            await backend.ReadFileAsync("important.bin", verifyMs);
            Assert.Equal(originalContent, verifyMs.ToArray());
        }
    }

    [Fact]
    public async Task PagingIo_write_past_EOF_does_not_extend_file_length_with_trailing_zeros()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var initial = Encoding.UTF8.GetBytes("exact-12-len");
            using (var ms = new MemoryStream(initial))
                await backend.PutFileAsync("paging.txt", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "PagingIoTest", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\paging.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));

            // Simulate a 4 KiB memory-mapped PagingIo flush starting at offset 0 (spanning past the 12-byte EOF).
            var page = new byte[4096];
            Encoding.UTF8.GetBytes("PATCH-12-len").CopyTo(page, 0);
            info.PagingIo = true;
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\paging.txt", page, out var written, 0, info));
            Assert.Equal(initial.Length, written);

            // A second PagingIo write completely past EOF must write 0 bytes and never grow the file.
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\paging.txt", new byte[4096], out var pastWritten, 4096, info));
            Assert.Equal(0, pastWritten);

            info.PagingIo = false;
            ops.Cleanup("\\paging.txt", info);
            ops.CloseFile("\\paging.txt", info);

            using var verifyMs = new MemoryStream();
            await backend.ReadFileAsync("paging.txt", verifyMs);
            Assert.Equal(initial.Length, verifyMs.Length);
            Assert.Equal("PATCH-12-len", Encoding.UTF8.GetString(verifyMs.ToArray()));
        }
    }

    [Fact]
    public async Task Nfd_japanese_filename_normalizes_to_nfc_and_SetFileTime_preserves_LastWriteTimeUtc()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "NfcTimeTest", cts.Token);

            var nfdName = "\\" + "が.txt".Normalize(NormalizationForm.FormD);
            var nfcName = "\\" + "が.txt".Normalize(NormalizationForm.FormC);
            var payload = Encoding.UTF8.GetBytes("日本語NFCテスト");
            var expectedTime = new DateTime(2024, 5, 17, 9, 30, 45, DateTimeKind.Utc);

            var writeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile(nfdName, DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, writeInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile(nfdName, payload, out var written, 0, writeInfo));
            Assert.Equal(payload.Length, written);
            Assert.Equal(DokanResult.Success, ops.SetFileTime(nfdName, expectedTime, expectedTime, expectedTime, writeInfo));
            ops.Cleanup(nfdName, writeInfo);
            ops.CloseFile(nfdName, writeInfo);

            // Immediately read back using NFC path.
            var readInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile(nfcName, DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, readInfo));
            var readBuf = new byte[payload.Length];
            Assert.Equal(DokanResult.Success, ops.ReadFile(nfcName, readBuf, out var read, 0, readInfo));
            Assert.Equal(payload.Length, read);
            Assert.Equal(payload, readBuf);
            ops.Cleanup(nfcName, readInfo);
            ops.CloseFile(nfcName, readInfo);

            // Verify vault entry preserved LastWriteTimeUtc (within 2s filesystem timestamp granularity).
            var entry = await backend.CurrentFileAsync("が.txt".Normalize(NormalizationForm.FormC));
            Assert.NotNull(entry);
            Assert.True(Math.Abs((entry!.ModifiedUtc.UtcDateTime - expectedTime).TotalSeconds) <= 2,
                $"Expected LastWriteTimeUtc ~{expectedTime:O}, got {entry.ModifiedUtc.UtcDateTime:O}");
        }
    }

    [Fact]
    public async Task Presized_CopyFileEx_write_returns_upload_error_directly_from_final_WriteFile()
    {
        var (inner, _) = CreateTestBackend();
        var failingBackend = new FailingStreamUploadBackend(inner, failAfterBytes: 1024);
        await using (failingBackend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(failingBackend, "CutPasteSafetyTest", cts.Token);

            const int fileSize = 64 * 1024;
            var payload = new byte[fileSize];
            RandomNumberGenerator.Fill(payload);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\cut-paste.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\cut-paste.bin", fileSize, info));

            // First half succeeds; final WriteFile reaches DeclaredEndOfFile -> eager commit runs and returns real error directly!
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\cut-paste.bin", payload[..(fileSize / 2)], out _, 0, info));
            var finalStatus = ops.WriteFile("\\cut-paste.bin", payload[(fileSize / 2)..], out _, fileSize / 2, info);
            Assert.NotEqual(DokanResult.Success, finalStatus);

            ops.Cleanup("\\cut-paste.bin", info);
            ops.CloseFile("\\cut-paste.bin", info);
        }
    }

    private sealed class CloudPresenceTestHandler : HttpMessageHandler
    {
        public bool ReturnNotFound;
        public bool Trashed;
        public bool HasVaultMarker = true;
        public bool FailTransiently;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (FailTransiently)
                throw new HttpRequestException("Simulated transient offline failure.");
            var url = request.RequestUri!.ToString();
            if (url.Contains("/files/vault-folder-id?", StringComparison.Ordinal))
            {
                if (ReturnNotFound)
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)
                    {
                        Content = new StringContent("""{"error":{"message":"File not found"}}""", Encoding.UTF8, "application/json")
                    });
                var json = $$"""{"id":"vault-folder-id","name":"MyVault","mimeType":"application/vnd.google-apps.folder","trashed":{{(Trashed ? "true" : "false")}}}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json")
                });
            }
            if (url.Contains("/files?q=", StringComparison.Ordinal))
            {
                var filesJson = HasVaultMarker
                    ? """{"files":[{"id":"m1","name":"vault.cryptomator","mimeType":"application/octet-stream","size":"128","trashed":false}]}"""
                    : """{"files":[]}""";
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(filesJson, Encoding.UTF8, "application/json")
                });
            }
            throw new InvalidOperationException("Unexpected Drive API request: " + url);
        }
    }

    [Fact]
    public async Task VaultCloudStatus_detects_trashed_and_missing_vaults_updates_VaultState_and_recovers_on_restore()
    {
        var handler = new CloudPresenceTestHandler { Trashed = true };
        var api = new DriveApi(_ => Task.FromResult("token"), handler) { RetryDelay = TimeSpan.FromMilliseconds(1) };

        VaultCloudStatus.ResetForTesting();
        try
        {
            // 1. Trashed folder -> InTrash
            Assert.Equal(VaultCloudPresence.InTrash, await VaultCloudStatus.ProbeAsync(api, "vault-folder-id"));
            // 2. Permanently deleted (404) -> Missing
            handler.ReturnNotFound = true;
            Assert.Equal(VaultCloudPresence.Missing, await VaultCloudStatus.ProbeAsync(api, "vault-folder-id"));
            // 3. Restored from Trash -> Available
            handler.ReturnNotFound = false;
            handler.Trashed = false;
            Assert.Equal(VaultCloudPresence.Available, await VaultCloudStatus.ProbeAsync(api, "vault-folder-id"));

            // 4. Verify VaultState UI exits infinite connecting spinner for InTrash & Missing, disables Unlock/Open,
            //    keeps Settings enabled, and recovers when Available.
            var vaultDir = Path.Combine(_root, "cloud-status-vault");
            CryptomatorVaultCreator.Create(vaultDir, "password");
            var location = VaultStorage.GoogleDrivePrefix + "cloud-status-" + Guid.NewGuid().ToString("N");
            VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultDir));
            var vault = new VaultProfile
            {
                Id = "cloud-status-1",
                Name = "TrashTestVault",
                EncryptedFolder = location,
                DrivePath = "/My Drive/TrashTestVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(_root, "explorer", "TrashTestVault")
            };

            AppSettings.PathForTesting.Value = Path.Combine(_root, "cloud-status-settings.json");
            new AppSettings { Vaults = [vault] }.Save();
            Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
            StoreLicense.LicensedForTesting.Value = true;

            try
            {
                OnSta(() =>
                {
                    Loc.SetForTesting(Loc.Source);
                    VaultCloudStatus.Set(vault.Id, VaultCloudPresence.InTrash);
                    var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                    try
                    {
                        var textInTrash = CollectText(window);
                        Assert.Contains("Google ドライブのごみ箱にあります", textInTrash);
                        Assert.DoesNotContain("Google ドライブに接続しています…", textInTrash);

                        var unlockBtn = FindButtonByText(window, Loc.T("解錠する"));
                        var openBtn = FindButtonByText(window, Loc.T("エクスプローラーで開く"));
                        var settingsBtn = FindButtonByText(window, Loc.T("設定"));
                        Assert.NotNull(unlockBtn);
                        Assert.NotNull(openBtn);
                        Assert.NotNull(settingsBtn);
                        Assert.False(unlockBtn!.IsEnabled);
                        Assert.False(openBtn!.IsEnabled);
                        Assert.True(settingsBtn!.IsEnabled);

                        // Missing -> red status message.
                        VaultCloudStatus.Set(vault.Id, VaultCloudPresence.Missing);
                        WaitForDispatcherCondition(() => CollectText(window).Contains("Google ドライブに保管庫が見つかりません"), TimeSpan.FromSeconds(5));

                        // Restored -> recovers back to normal locked state (not InTrash/Missing).
                        VaultCloudStatus.Set(vault.Id, VaultCloudPresence.Available);
                        WaitForDispatcherCondition(() => !CollectText(window).Contains("Google ドライブに保管庫が見つかりません"), TimeSpan.FromSeconds(5));
                    }
                    finally
                    {
                        window.AllowClose = true;
                        window.Close();
                    }
                });
            }
            finally
            {
                StoreLicense.LicensedForTesting.Value = null;
                Google.GoogleAccount.SignedInForTesting.Value = null;
                AppSettings.PathForTesting.Value = null;
                Loc.SetForTesting(Loc.Source);
            }
        }
        finally
        {
            VaultCloudStatus.ResetForTesting();
        }
    }

    // ---------------------------------------------------------------- Round-2 Red-Team regression tests

    private sealed class FailOncePutBackend(IVaultBackend inner) : IVaultBackend
    {
        private int _putCalls;
        public int PutCalls => Volatile.Read(ref _putCalls);
        public int FailCount { get; set; } = 1;

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => PutVersionAsync(vaultPath, plaintext, expected, null, cancellationToken);

        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            if (Interlocked.Increment(ref _putCalls) <= FailCount)
                throw new IOException("Simulated transient upload failure.");
            await inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken).ConfigureAwait(false);
        }

        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => inner.ChangedDirectoriesAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task SameHandle_MoveFile_after_FlushFileBuffers_and_EagerCommit_renames_in_vault()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveAfterCommit", cts.Token);

            // 1. FlushFileBuffers followed by same-handle MoveFile (.tmp -> final.txt)
            var payload1 = Encoding.UTF8.GetBytes("saved via flush then rename");
            var info1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.tmp", payload1, out var w1, 0, info1));
            Assert.Equal(payload1.Length, w1);
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\draft.tmp", info1));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\draft.tmp", "\\final.txt", replace: false, info1));
            ops.Cleanup("\\final.txt", info1);
            ops.CloseFile("\\final.txt", info1);

            Assert.Null(await backend.CurrentFileAsync("draft.tmp"));
            Assert.NotNull(await backend.CurrentFileAsync("final.txt"));
            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("final.txt", ms);
                Assert.Equal(payload1, ms.ToArray());
            }

            // 2. Eager Commit (SetEndOfFile + final WriteFile) followed by same-handle MoveFile replacing final.txt
            var payload2 = Encoding.UTF8.GetBytes("saved via eager commit then atomic replace!");
            var info2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\eager.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info2));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\eager.tmp", payload2.Length, info2));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\eager.tmp", payload2, out var w2, 0, info2));
            Assert.Equal(payload2.Length, w2);
            // Already committed eagerly into vault under eager.tmp -> MoveFile must perform server-side ReplaceAsync!
            Assert.NotNull(await backend.CurrentFileAsync("eager.tmp"));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\eager.tmp", "\\final.txt", replace: true, info2));
            ops.Cleanup("\\final.txt", info2);
            ops.CloseFile("\\final.txt", info2);

            Assert.Null(await backend.CurrentFileAsync("eager.tmp"));
            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("final.txt", ms);
                Assert.Equal(payload2, ms.ToArray());
            }
        }
    }

    [Fact]
    public async Task EagerCommit_followed_by_DeletePending_on_Cleanup_deletes_new_and_overwritten_files()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var seed = new MemoryStream("original content"u8.ToArray()))
                await backend.PutFileAsync("existing.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "DeleteAfterEager", cts.Token);

            // 1. Brand-new file eager-committed then cancelled with DeletePending = true
            var newData = Encoding.UTF8.GetBytes("brand new eager payload");
            var newInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\brandnew.txt", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, newInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\brandnew.txt", newData.Length, newInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\brandnew.txt", newData, out _, 0, newInfo));
            Assert.NotNull(await backend.CurrentFileAsync("brandnew.txt"));
            newInfo.DeletePending = true;
            ops.Cleanup("\\brandnew.txt", newInfo);
            ops.CloseFile("\\brandnew.txt", newInfo);
            Assert.Null(await backend.CurrentFileAsync("brandnew.txt"));

            // 2. Overwritten existing file eager-committed (new revision) then deleted with DeletePending = true
            var overwriteData = Encoding.UTF8.GetBytes("overwritten eager payload with different length");
            var overInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.AlreadyExists, ops.CreateFile("\\existing.txt", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, overInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\existing.txt", overwriteData.Length, overInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\existing.txt", overwriteData, out _, 0, overInfo));
            Assert.Equal(overwriteData.Length, (await backend.CurrentFileAsync("existing.txt"))!.PlaintextSize);
            overInfo.DeletePending = true;
            ops.Cleanup("\\existing.txt", overInfo);
            ops.CloseFile("\\existing.txt", overInfo);
            Assert.Null(await backend.CurrentFileAsync("existing.txt"));
        }
    }

    [Fact]
    public async Task FlushFileBuffers_transient_failure_allows_retry_supports_readback_and_clears_HasActiveWrites()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new FailOncePutBackend(inner) { FailCount = 1 };
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "FlushRetry", cts.Token);

            var data = Encoding.UTF8.GetBytes("retryable flushed content");
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\retry.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\retry.txt", data, out var written, 0, info));
            Assert.Equal(data.Length, written);
            Assert.True(ops.HasActiveWrites);

            // First FlushFileBuffers fails transiently -> must keep session dirty so retry works.
            Assert.Equal(DokanResult.Error, ops.FlushFileBuffers("\\retry.txt", info));
            Assert.Equal(1, backend.PutCalls);
            Assert.Null(await backend.CurrentFileAsync("retry.txt"));
            Assert.True(ops.HasActiveWrites);

            // Second FlushFileBuffers retries and succeeds -> HasActiveWrites drops to false while handle is still open.
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\retry.txt", info));
            Assert.Equal(2, backend.PutCalls);
            Assert.False(ops.HasActiveWrites);

            // Read-back on the same handle after FlushFileBuffers must return the written bytes (not 0-byte EOF).
            var readBuf = new byte[data.Length];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\retry.txt", readBuf, out var nRead, 0, info));
            Assert.Equal(data.Length, nRead);
            Assert.Equal(data, readBuf);

            ops.Cleanup("\\retry.txt", info);
            ops.CloseFile("\\retry.txt", info);

            using var verify = new MemoryStream();
            await backend.ReadFileAsync("retry.txt", verify);
            Assert.Equal(data, verify.ToArray());
        }
    }

    [Fact]
    public async Task EagerCommit_followed_by_SetFileTime_persists_timestamp_for_RAM_and_Streaming_files()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "SetFileTimeAfterEager", cts.Token);

            // 1. <= 16 MiB RAM file: SetEndOfFile -> WriteFile (eager commit) -> SetFileTime -> Cleanup
            var targetRamUtc = new DateTime(2023, 7, 14, 9, 25, 30, DateTimeKind.Utc);
            var ramBytes = RandomNumberGenerator.GetBytes(64 * 1024);
            var ramInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ram-ts.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, ramInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\ram-ts.bin", ramBytes.Length, ramInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ram-ts.bin", ramBytes, out _, 0, ramInfo));
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ram-ts.bin", null, null, targetRamUtc, ramInfo));
            ops.Cleanup("\\ram-ts.bin", ramInfo);
            ops.CloseFile("\\ram-ts.bin", ramInfo);

            var savedRam = await backend.CurrentFileAsync("ram-ts.bin");
            Assert.NotNull(savedRam);
            Assert.True(Math.Abs((savedRam!.ModifiedUtc.UtcDateTime - targetRamUtc).TotalSeconds) < 1.0,
                $"Expected RAM file timestamp {targetRamUtc:O}, got {savedRam.ModifiedUtc.UtcDateTime:O}");

            // 2. > 16 MiB streaming file: SetEndOfFile -> WriteFile chunks (eager commit on final chunk) -> SetFileTime -> Cleanup
            var targetStreamUtc = new DateTime(2022, 11, 3, 18, 42, 10, DateTimeKind.Utc);
            const int totalStreamLen = 17 * 1024 * 1024;
            var chunk = new byte[1024 * 1024];
            RandomNumberGenerator.Fill(chunk);
            var streamInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\stream-ts.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, streamInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\stream-ts.bin", totalStreamLen, streamInfo));
            for (long pos = 0; pos < totalStreamLen; pos += chunk.Length)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\stream-ts.bin", chunk, out var w, pos, streamInfo));
                Assert.Equal(chunk.Length, w);
            }
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\stream-ts.bin", null, null, targetStreamUtc, streamInfo));
            ops.Cleanup("\\stream-ts.bin", streamInfo);
            ops.CloseFile("\\stream-ts.bin", streamInfo);

            var savedStream = await backend.CurrentFileAsync("stream-ts.bin");
            Assert.NotNull(savedStream);
            Assert.Equal(totalStreamLen, savedStream!.PlaintextSize);
            Assert.True(Math.Abs((savedStream.ModifiedUtc.UtcDateTime - targetStreamUtc).TotalSeconds) < 1.0,
                $"Expected streaming file timestamp {targetStreamUtc:O}, got {savedStream.ModifiedUtc.UtcDateTime:O}");
        }
    }

    [Fact]
    public async Task SingleThread_five_concurrent_streaming_writes_fails_fast_with_InsufficientResources_instead_of_deadlocking()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "StreamingSlotStall", cts.Token)
            {
                StreamingStallTimeoutMs = 250
            };

            const long largeSize = 18L * 1024 * 1024;
            var firstChunk = new byte[64 * 1024];
            var infos = new List<(string Path, FakeFileInfo Info)>();
            try
            {
                // Claim all 4 streaming slots on a single thread and leave them open/idle.
                for (var i = 0; i < 4; i++)
                {
                    var path = $"\\stream-{i}.bin";
                    var info = new FakeFileInfo();
                    Assert.Equal(DokanResult.Success, ops.CreateFile(path, DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
                    infos.Add((path, info));
                    Assert.Equal(DokanResult.Success, ops.SetEndOfFile(path, largeSize, info));
                    Assert.Equal(DokanResult.Success, ops.WriteFile(path, firstChunk, out var written, 0, info));
                    Assert.Equal(firstChunk.Length, written);
                }

                // 5th streaming write must fail with STATUS_INSUFFICIENT_RESOURCES well within 2 seconds instead of hanging.
                var fifthPath = "\\stream-4.bin";
                var fifthInfo = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile(fifthPath, DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, fifthInfo));
                infos.Add((fifthPath, fifthInfo));
                Assert.Equal(DokanResult.Success, ops.SetEndOfFile(fifthPath, largeSize, fifthInfo));

                var sw = System.Diagnostics.Stopwatch.StartNew();
                var fifthStatus = ops.WriteFile(fifthPath, firstChunk, out _, 0, fifthInfo);
                sw.Stop();

                Assert.Equal(VaultDokanOperations.StatusInsufficientResources, fifthStatus);
                Assert.True(sw.Elapsed < TimeSpan.FromSeconds(2), $"Expected fast stall failure < 2s, took {sw.Elapsed.TotalMilliseconds:F0} ms.");
            }
            finally
            {
                foreach (var (path, info) in infos)
                {
                    info.DeletePending = true;
                    ops.Cleanup(path, info);
                    ops.CloseFile(path, info);
                }
            }
        }
    }

    [Fact]
    public async Task VaultCloudStatus_recovers_locked_trashed_vault_preserves_state_on_transient_error_and_isolates_scopes()
    {
        var handler = new CloudPresenceTestHandler { Trashed = true };
        var authDir = Path.Combine(_root, "cloud-scope-auth");
        Directory.CreateDirectory(authDir);
        var clientFile = Path.Combine(authDir, "google-client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"client-1","client_secret":"secret-1","project_id":"test"}}""");

        var prevClient = GoogleAuth.ClientFileForTesting.Value;
        var prevToken = GoogleAuth.TokenFileForTesting.Value;
        var prevSettings = AppSettings.PathForTesting.Value;
        GoogleAuth.ClientFileForTesting.Value = clientFile;
        GoogleAuth.TokenFileForTesting.Value = Path.Combine(authDir, "google-token.bin");
        AppSettings.PathForTesting.Value = Path.Combine(authDir, "settings.json");

        VaultCloudStatus.ResetForTesting();
        try
        {
            var registry = new GoogleAccountRegistry(Path.Combine(authDir, "accounts"), null, handler)
            {
                DriveCheckForTesting = (_, _) => Task.CompletedTask
            };
            var sessionA = (await registry.CommitSignInAsync(new GoogleSignInRequest(),
                new GoogleSignInCandidate("a@example.com", "sub-a", "client-1", "access-a", "refresh-a", 3600), CancellationToken.None)).Session;
            var sessionB = (await registry.CommitSignInAsync(new GoogleSignInRequest(),
                new GoogleSignInCandidate("b@example.com", "sub-b", "client-1", "access-b", "refresh-b", 3600), CancellationToken.None)).Session;

            var scopeA = VaultCloudStatus.AccountScope(sessionA);
            var scopeB = VaultCloudStatus.AccountScope(sessionB);

            var vault = new VaultProfile
            {
                Id = "scoped-vault-1",
                Name = "ScopedVault",
                EncryptedFolder = VaultStorage.GoogleDrivePrefix + "vault-folder-id",
                DrivePath = "/My Drive/ScopedVault",
                AccountEmail = "a@example.com",
                AccountSub = "sub-a"
            };
            new AppSettings { Vaults = [vault] }.Save();

            // 1. Trashed folder -> recorded as InTrash under scopeA.
            Assert.Equal(VaultCloudPresence.InTrash, await VaultCloudStatus.ProbeAndRecordAsync(vault, sessionA));
            Assert.Equal(VaultCloudPresence.InTrash, VaultCloudStatus.For(vault, scopeA));
            Assert.True(VaultCloudStatus.NeedsProbe(vault, scopeA, TimeSpan.Zero));

            // 2. Scope mismatch (different account or different EncryptedFolder) -> Unknown, never bleeds stale state.
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(vault, scopeB));
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(vault with { EncryptedFolder = VaultStorage.GoogleDrivePrefix + "other-folder" }, scopeA));

            // 3. Transient network error -> returns Unknown but MUST NOT clobber confirmed InTrash state!
            handler.FailTransiently = true;
            Assert.Equal(VaultCloudPresence.Unknown, await VaultCloudStatus.ProbeAndRecordAsync(vault, sessionA));
            Assert.Equal(VaultCloudPresence.InTrash, VaultCloudStatus.For(vault, scopeA));
            Assert.Equal(VaultCloudPresence.Unknown, await VaultCloudStatus.ProbeFolderAndRecordAsync(vault, sessionA));
            Assert.Equal(VaultCloudPresence.InTrash, VaultCloudStatus.For(vault, scopeA));

            // 4. Restored from Trash -> ProbeAndRecordAsync recovers to Available, NeedsProbe becomes false.
            handler.FailTransiently = false;
            handler.Trashed = false;
            Assert.Equal(VaultCloudPresence.Available, await VaultCloudStatus.ProbeAndRecordAsync(vault, sessionA));
            Assert.Equal(VaultCloudPresence.Available, VaultCloudStatus.For(vault, scopeA));
            Assert.False(VaultCloudStatus.NeedsProbe(vault, scopeA, TimeSpan.Zero));

            // 5. Vault removed from AppSettings -> subsequent stale probe does not record for removed vault.
            VaultCloudStatus.Clear(vault.Id);
            new AppSettings { Vaults = [] }.Save();
            handler.Trashed = true;
            Assert.Equal(VaultCloudPresence.InTrash, await VaultCloudStatus.ProbeAndRecordAsync(vault, sessionA));
            Assert.Equal(VaultCloudPresence.Unknown, VaultCloudStatus.For(vault, scopeA));
        }
        finally
        {
            VaultCloudStatus.ResetForTesting();
            GoogleAuth.ClientFileForTesting.Value = prevClient;
            GoogleAuth.TokenFileForTesting.Value = prevToken;
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    // ---------------------------------------------------------------- Round-3 Red-Team regression tests

    [Fact]
    public async Task PostCommit_SetEndOfFile_sameSize_and_unsupported_seek_never_delete_committed_files()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "PostCommitDurability", cts.Token);

            // 1. Brand-new > 16 MiB eager-committed file: SetEndOfFile(sameLength) -> Success; unsupported non-zero resize -> NotImplemented without faulting; Cleanup preserves file.
            const int largeLen = 17 * 1024 * 1024;
            var chunk = new byte[1024 * 1024];
            RandomNumberGenerator.Fill(chunk);
            var streamInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\large-eager.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, streamInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\large-eager.bin", largeLen, streamInfo));
            for (long pos = 0; pos < largeLen; pos += chunk.Length)
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\large-eager.bin", chunk, out _, pos, streamInfo));

            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\large-eager.bin", largeLen, streamInfo));
            // Unsupported non-zero resize on > 16 MiB clean handle returns NotImplemented without poisoning handle.
            Assert.Equal(DokanResult.NotImplemented, ops.SetEndOfFile("\\large-eager.bin", largeLen - 1024, streamInfo));
            // ReadFile on the same handle still works because the clean handle was NOT poisoned!
            var probeBuf = new byte[128];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\large-eager.bin", probeBuf, out var probeRead, 0, streamInfo));
            Assert.Equal(probeBuf.Length, probeRead);
            Assert.Equal(chunk[..probeBuf.Length], probeBuf);

            ops.Cleanup("\\large-eager.bin", streamInfo);
            ops.CloseFile("\\large-eager.bin", streamInfo);

            var savedLarge = await backend.CurrentFileAsync("large-eager.bin");
            Assert.NotNull(savedLarge);
            Assert.Equal(largeLen, savedLarge!.PlaintextSize);

            // 2. Brand-new FlushFileBuffers-committed file receiving unsupported > 16 MiB seek write must survive Cleanup.
            var flushPayload = Encoding.UTF8.GetBytes("committed before unsupported seek write");
            var flushInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\flushed.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, flushInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\flushed.txt", flushPayload, out _, 0, flushInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\flushed.txt", flushInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\flushed.txt", new byte[64], out _, 20L * 1024 * 1024, flushInfo));
            ops.Cleanup("\\flushed.txt", flushInfo);
            ops.CloseFile("\\flushed.txt", flushInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("flushed.txt", ms);
                Assert.Equal(flushPayload, ms.ToArray());
            }

            // 3. Brand-new file committed + MoveFile(replace: true) over existing target, then unsupported seek write -> target survives Cleanup!
            using (var seed = new MemoryStream("previous target"u8.ToArray()))
                await backend.PutFileAsync("replaced-target.txt", seed);
            ops.InvalidateDirectory("");
            var replacementPayload = Encoding.UTF8.GetBytes("newly replaced content");
            var replaceInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\replace.tmp", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, replaceInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\replace.tmp", replacementPayload, out _, 0, replaceInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\replace.tmp", replaceInfo));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\replace.tmp", "\\replaced-target.txt", replace: true, replaceInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\replaced-target.txt", new byte[64], out _, 20L * 1024 * 1024, replaceInfo));
            ops.Cleanup("\\replaced-target.txt", replaceInfo);
            ops.CloseFile("\\replaced-target.txt", replaceInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("replaced-target.txt", ms);
                Assert.Equal(replacementPayload, ms.ToArray());
            }
        }
    }

    [Fact]
    public async Task PostStreamingCommit_zero_length_truncation_via_SetEndOfFile_and_SetAllocationSize_commits_empty_file()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ZeroTruncateAfterStream", cts.Token);

            const int largeLen = 17 * 1024 * 1024;
            var chunk = new byte[1024 * 1024];
            RandomNumberGenerator.Fill(chunk);

            // 1. Streaming eager commit -> SetEndOfFile(0) -> Cleanup
            var eofInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\trunc-eof.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, eofInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\trunc-eof.bin", largeLen, eofInfo));
            for (long pos = 0; pos < largeLen; pos += chunk.Length)
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\trunc-eof.bin", chunk, out _, pos, eofInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\trunc-eof.bin", 0, eofInfo));
            ops.Cleanup("\\trunc-eof.bin", eofInfo);
            ops.CloseFile("\\trunc-eof.bin", eofInfo);

            var eofEntry = await backend.CurrentFileAsync("trunc-eof.bin");
            Assert.NotNull(eofEntry);
            Assert.Equal(0, eofEntry!.PlaintextSize);

            // 2. Streaming eager commit -> SetAllocationSize(0) -> Cleanup
            var allocInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\trunc-alloc.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, allocInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\trunc-alloc.bin", largeLen, allocInfo));
            for (long pos = 0; pos < largeLen; pos += chunk.Length)
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\trunc-alloc.bin", chunk, out _, pos, allocInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\trunc-alloc.bin", 0, allocInfo));
            ops.Cleanup("\\trunc-alloc.bin", allocInfo);
            ops.CloseFile("\\trunc-alloc.bin", allocInfo);

            var allocEntry = await backend.CurrentFileAsync("trunc-alloc.bin");
            Assert.NotNull(allocEntry);
            Assert.Equal(0, allocEntry!.PlaintextSize);
        }
    }

    [Fact]
    public async Task TwoStep_uncommitted_MoveFile_from_existing_replace_to_new_target_resets_expectedEntry()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var existingContent = Encoding.UTF8.GetBytes("untouched existing file");
            using (var seed = new MemoryStream(existingContent))
                await backend.PutFileAsync("existing.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "TwoStepMove", cts.Token);

            var newContent = Encoding.UTF8.GetBytes("brand new final content");
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.tmp", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\a.tmp", newContent, out _, 0, info));
            // Step 1: rename over existing.txt with replace: true immediately commits existing.txt in the vault.
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\a.tmp", "\\existing.txt", replace: true, info));
            // Step 2: rename to non-existent final.txt moves existing.txt -> final.txt on the server (old existing.txt does NOT resurrect).
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\existing.txt", "\\final.txt", replace: false, info));
            ops.Cleanup("\\final.txt", info);
            ops.CloseFile("\\final.txt", info);

            Assert.Null(await backend.CurrentFileAsync("a.tmp"));
            Assert.Null(await backend.CurrentFileAsync("existing.txt"));
            using (var msFinal = new MemoryStream())
            {
                await backend.ReadFileAsync("final.txt", msFinal);
                Assert.Equal(newContent, msFinal.ToArray());
            }
        }
    }

    [Fact]
    public async Task Remote_modification_causes_preload_WriteFile_and_SetFileTime_to_return_SharingViolation()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var v1 = Encoding.UTF8.GetBytes("version-1-payload");
            var v2 = Encoding.UTF8.GetBytes("version-2-payload-remote");
            using (var seed = new MemoryStream(v1))
                await backend.PutFileAsync("conflict.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "RemoteConflict", cts.Token);

            // Open handle 1 for in-place write (captures v1 revision, not preloaded yet).
            var writeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\conflict.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, writeInfo));
            // Open handle 2 for SetFileTime (captures v1 revision).
            var timeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\conflict.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, timeInfo));

            // Remote client updates conflict.txt to v2!
            using (var remoteUpdate = new MemoryStream(v2))
                await backend.PutFileAsync("conflict.txt", remoteUpdate);

            // Handle 1 preload write must fail with SharingViolation (Contract C) instead of stitching v1 + v2.
            Assert.Equal(DokanResult.SharingViolation, ops.WriteFile("\\conflict.txt", "PATCH"u8.ToArray(), out _, 0, writeInfo));
            ops.Cleanup("\\conflict.txt", writeInfo);
            ops.CloseFile("\\conflict.txt", writeInfo);

            // Handle 2 SetFileTime must explicitly report SharingViolation on remote version conflict!
            var wantTime = new DateTime(2023, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Assert.Equal(DokanResult.SharingViolation, ops.SetFileTime("\\conflict.txt", null, null, wantTime, timeInfo));
            ops.Cleanup("\\conflict.txt", timeInfo);
            ops.CloseFile("\\conflict.txt", timeInfo);

            // Remote v2 content must be completely intact.
            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("conflict.txt", ms);
                Assert.Equal(v2, ms.ToArray());
            }

            // SetFileTime on a file deleted remotely must return FileNotFound!
            var delTimeInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\conflict.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, delTimeInfo));
            await backend.DeleteAsync("conflict.txt");
            Assert.Equal(DokanResult.FileNotFound, ops.SetFileTime("\\conflict.txt", null, null, wantTime, delTimeInfo));
            ops.Cleanup("\\conflict.txt", delTimeInfo);
            ops.CloseFile("\\conflict.txt", delTimeInfo);
        }
    }

    private sealed class SlowStreamingPutBackend(IVaultBackend inner, int delayMs) : IVaultBackend
    {
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => PutVersionAsync(vaultPath, plaintext, expected, null, cancellationToken);

        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            await inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken).ConfigureAwait(false);
            await Task.Delay(delayMs, cancellationToken).ConfigureAwait(false);
        }

        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => inner.ChangedDirectoriesAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task SlowNetwork_five_concurrent_streaming_uploads_wait_for_active_pushers_without_false_stall_timeout()
    {
        var (inner, _) = CreateTestBackend();
        // Each streaming commit takes 600ms (> StreamingStallTimeoutMs = 150ms) after reading the pipe.
        var slowBackend = new SlowStreamingPutBackend(inner, delayMs: 600);
        await using (slowBackend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(slowBackend, "SlowNetworkStream", cts.Token)
            {
                StreamingStallTimeoutMs = 150
            };

            const int fileLen = 17 * 1024 * 1024;
            var chunk = new byte[1024 * 1024];
            RandomNumberGenerator.Fill(chunk);

            // Launch 5 parallel streaming uploads (> 4 slots) simultaneously.
            var tasks = Enumerable.Range(0, 5).Select(i => Task.Run(() =>
            {
                var path = $"\\slow-{i}.bin";
                var info = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile(path, DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
                Assert.Equal(DokanResult.Success, ops.SetEndOfFile(path, fileLen, info));
                for (long pos = 0; pos < fileLen; pos += chunk.Length)
                    Assert.Equal(DokanResult.Success, ops.WriteFile(path, chunk, out _, pos, info));
                ops.Cleanup(path, info);
                ops.CloseFile(path, info);
            })).ToArray();

            await Task.WhenAll(tasks);

            for (var i = 0; i < 5; i++)
            {
                var entry = await slowBackend.CurrentFileAsync($"slow-{i}.bin");
                Assert.NotNull(entry);
                Assert.Equal(fileLen, entry!.PlaintextSize);
            }
        }
    }

    [Fact]
    public async Task SetAllocationSize_over_16MiB_shrink_after_4GiB_SetEndOfFile_does_not_allocate_RAM_or_upload_zeros()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "AllocShrink4G", cts.Token);

            const long fourGiB = 4L * 1024 * 1024 * 1024;
            const long oneGiB = 1L * 1024 * 1024 * 1024;
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\huge-shrink.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\huge-shrink.bin", fourGiB, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\huge-shrink.bin", oneGiB, info));

            Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\huge-shrink.bin", out var fi, info));
            Assert.Equal(oneGiB, fi.Length);

            // Cleanup without writing the declared 1 GiB must abort cleanly instead of uploading 1 GiB of zeros.
            ops.Cleanup("\\huge-shrink.bin", info);
            ops.CloseFile("\\huge-shrink.bin", info);

            Assert.Null(await backend.CurrentFileAsync("huge-shrink.bin"));
        }
    }

    [Fact]
    public void VirtualUsb_root_integrates_with_ExplorerFolderOf_UploadChecks_and_ExplorerTargetOf()
    {
        var vault = new VaultProfile
        {
            Id = "usb-vault-1",
            Name = "USB Vault",
            EncryptedFolder = "googledrive:usb1",
            ExplorerSync = false,
            SyncFolder = "",
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        var prevMounts = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        try
        {
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = 'Z' };

            var rootMatch = VaultCatalog.ExplorerFolderOf([vault], @"Z:\");
            Assert.NotNull(rootMatch);
            Assert.Equal(vault.Id, rootMatch!.Value.Vault.Id);
            Assert.Equal("", rootMatch.Value.Destination);

            var nestedMatch = VaultCatalog.ExplorerFolderOf([vault], @"Z:\docs\a.pdf");
            Assert.NotNull(nestedMatch);
            Assert.Equal(vault.Id, nestedMatch!.Value.Vault.Id);
            Assert.Equal("docs/a.pdf", nestedMatch.Value.Destination);

            // Verify UploadChecks.SourceProblem and ExplorerTargetOf against a real drive root that exists on disk.
            var testDir = Path.Combine(_root, "usb-check", "docs");
            Directory.CreateDirectory(testDir);
            var testFile = Path.Combine(testDir, "a.pdf");
            File.WriteAllText(testFile, "secret");
            var driveLetter = Path.GetPathRoot(testFile)![0];

            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = driveLetter };

            var problem = UploadChecks.SourceProblem([testFile], [vault], out var provenOutside);
            Assert.NotNull(problem);
            Assert.False(provenOutside);
            Assert.Contains(vault.Name, problem!.Value.Message);

            var job = new TransferJob("upload", "", (_, _) => Task.CompletedTask, vaultId: vault.Id);
            var target = CryptDriveWindow.ExplorerTargetOf(job, [vault]);
            Assert.NotNull(target);
            Assert.Equal($"{char.ToUpperInvariant(driveLetter)}:\\", target!.Folder);
            Assert.Equal("", target.RelativePath);
        }
        finally
        {
            DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounts;
        }
    }

    [Fact]
    public async Task CleanHandle_rejected_over_16MiB_seek_and_SetEndOfFile_do_not_poison_or_hold_activeWrites()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "CleanHandleReject", cts.Token);

            // 1. Committed handle receiving a rejected > 16 MiB seek write must NOT poison: SetFileTime still persists!
            var flushedPayload = Encoding.UTF8.GetBytes("flushed clean content");
            var flushInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\clean-seek.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, flushInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\clean-seek.txt", flushedPayload, out _, 0, flushInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\clean-seek.txt", flushInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\clean-seek.txt", new byte[64], out _, 20L * 1024 * 1024, flushInfo));

            var expectedUtc1 = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\clean-seek.txt", null, null, expectedUtc1, flushInfo));
            ops.Cleanup("\\clean-seek.txt", flushInfo);
            ops.CloseFile("\\clean-seek.txt", flushInfo);

            var entry1 = await backend.CurrentFileAsync("clean-seek.txt");
            Assert.NotNull(entry1);
            Assert.True(Math.Abs((entry1!.ModifiedUtc.UtcDateTime - expectedUtc1).TotalSeconds) < 2.0);

            // 2. Newly opened existing > 16 MiB file: rejected SetEndOfFile releases _activeWrites immediately and does NOT poison.
            const int largeLen = 17 * 1024 * 1024;
            var largeBytes = new byte[largeLen];
            RandomNumberGenerator.Fill(largeBytes);
            using (var seed = new MemoryStream(largeBytes))
                await backend.PutFileAsync("existing-large.bin", seed);
            ops.InvalidateDirectory("");

            var openInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\existing-large.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, openInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.SetEndOfFile("\\existing-large.bin", largeLen - 4096, openInfo));

            // Concurrent reader must NOT get SharingViolation because _activeWrites was released immediately!
            var readerInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\existing-large.bin", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, readerInfo));
            var sample = new byte[64];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\existing-large.bin", sample, out var readCount, 0, readerInfo));
            Assert.Equal(64, readCount);
            Assert.Equal(largeBytes[..64], sample);
            ops.Cleanup("\\existing-large.bin", readerInfo);
            ops.CloseFile("\\existing-large.bin", readerInfo);

            // SetFileTime on the first handle still persists because it was never poisoned!
            var expectedUtc2 = new DateTime(2023, 11, 12, 13, 14, 15, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\existing-large.bin", null, null, expectedUtc2, openInfo));
            ops.Cleanup("\\existing-large.bin", openInfo);
            ops.CloseFile("\\existing-large.bin", openInfo);

            var entry2 = await backend.CurrentFileAsync("existing-large.bin");
            Assert.NotNull(entry2);
            Assert.True(Math.Abs((entry2!.ModifiedUtc.UtcDateTime - expectedUtc2).TotalSeconds) < 2.0);
        }
    }

    [Fact]
    public async Task MoveFile_blocks_directory_over_file_replace_and_succeeds_for_canonical_case_matching_path()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            await backend.AddDirectoryAsync("dir");
            var filePayload = Encoding.UTF8.GetBytes("precious file");
            using (var ms = new MemoryStream(filePayload))
                await backend.PutFileAsync("file.txt", ms);
            var helloPayload = Encoding.UTF8.GetBytes("canonical hello");
            using (var ms = new MemoryStream(helloPayload))
                await backend.PutFileAsync("hello.txt", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveGuards", cts.Token);

            // 1. Directory replacing an existing file must return AccessDenied and leave file.txt untouched.
            var dirInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\dir", DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, dirInfo));
            Assert.Equal(DokanResult.AccessDenied, ops.MoveFile("\\dir", "\\file.txt", replace: true, dirInfo));
            ops.Cleanup("\\dir", dirInfo);
            ops.CloseFile("\\dir", dirInfo);

            using (var checkMs = new MemoryStream())
            {
                await backend.ReadFileAsync("file.txt", checkMs);
                Assert.Equal(filePayload, checkMs.ToArray());
            }

            // 2. MoveFile("\HELLO.TXT", "\hello.txt", replace: false) when vault already holds "hello.txt" succeeds as a no-op.
            var caseInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\HELLO.TXT", DokanFileAccess.Delete, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, caseInfo));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\HELLO.TXT", "\\hello.txt", replace: false, caseInfo));
            ops.Cleanup("\\hello.txt", caseInfo);
            ops.CloseFile("\\hello.txt", caseInfo);

            using (var helloMs = new MemoryStream())
            {
                await backend.ReadFileAsync("hello.txt", helloMs);
                Assert.Equal(helloPayload, helloMs.ToArray());
            }
        }
    }

    [Fact]
    public async Task SetAllocationSize_streaming_shrink_and_preallocatedHint_hygiene()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "AllocHygiene", cts.Token);

            // 1. Streaming SetAllocationSize shrink updates _declaredEndOfFile so Cleanup commits cleanly.
            const int declaredLen = 20 * 1024 * 1024;
            const int actualLen = 17 * 1024 * 1024;
            var streamInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shrink-stream.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, streamInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\shrink-stream.bin", declaredLen, streamInfo));

            var chunk = new byte[1024 * 1024];
            for (var i = 0; i < chunk.Length; i++) chunk[i] = (byte)(i % 251);
            long writtenTotal = 0;
            while (writtenTotal < actualLen)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\shrink-stream.bin", chunk, out var n, writtenTotal, streamInfo));
                Assert.Equal(chunk.Length, n);
                writtenTotal += n;
            }

            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\shrink-stream.bin", actualLen, streamInfo));
            ops.Cleanup("\\shrink-stream.bin", streamInfo);
            ops.CloseFile("\\shrink-stream.bin", streamInfo);

            var shrunkEntry = await backend.CurrentFileAsync("shrink-stream.bin");
            Assert.NotNull(shrunkEntry);
            Assert.Equal(actualLen, shrunkEntry!.PlaintextSize);

            // 2. Rejected SetAllocationSize on existing > 16 MiB file never leaks _preallocatedHint; SetEndOfFile(0) + < 16 MiB seek write succeeds.
            var editInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shrink-stream.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, editInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.SetAllocationSize("\\shrink-stream.bin", actualLen - 4096, editInfo));

            // Concurrent reader succeeds immediately because _activeWrites was released and _preallocatedHint was NOT set.
            var readerInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shrink-stream.bin", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, readerInfo));
            ops.Cleanup("\\shrink-stream.bin", readerInfo);
            ops.CloseFile("\\shrink-stream.bin", readerInfo);

            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\shrink-stream.bin", 0, editInfo));
            var tail = Encoding.UTF8.GetBytes("TAIL");
            var head = Encoding.UTF8.GetBytes("HEAD");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\shrink-stream.bin", tail, out var tailN, 4096, editInfo));
            Assert.Equal(tail.Length, tailN);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\shrink-stream.bin", head, out var headN, 0, editInfo));
            Assert.Equal(head.Length, headN);
            ops.Cleanup("\\shrink-stream.bin", editInfo);
            ops.CloseFile("\\shrink-stream.bin", editInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("shrink-stream.bin", ms);
                var data = ms.ToArray();
                Assert.Equal(4096 + tail.Length, data.Length);
                Assert.Equal(head, data[..head.Length]);
                Assert.Equal(tail, data[4096..(4096 + tail.Length)]);
            }

            // 3. SetAllocationSize(> 16 MiB) on new empty file followed by SetEndOfFile(<= 16 MiB) clears _preallocatedHint.
            var resetHintInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\reset-hint.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, resetHintInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\reset-hint.bin", 20L * 1024 * 1024, resetHintInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\reset-hint.bin", 8192, resetHintInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\reset-hint.bin", tail, out _, 4096, resetHintInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\reset-hint.bin", head, out _, 0, resetHintInfo));
            ops.Cleanup("\\reset-hint.bin", resetHintInfo);
            ops.CloseFile("\\reset-hint.bin", resetHintInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("reset-hint.bin", ms);
                var data = ms.ToArray();
                Assert.Equal(8192, data.Length);
                Assert.Equal(head, data[..head.Length]);
                Assert.Equal(tail, data[4096..(4096 + tail.Length)]);
            }
        }
    }

    [Fact]
    public async Task Concurrent_SetFileTime_delegates_preSized_FlushFileBuffers_noop_and_nonEmpty_Ram_SetEndOfFile_rejected()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("initial-content")))
                await backend.PutFileAsync("shared.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ConcurrentAndPreSized", cts.Token);

            // 1. Concurrent attribute-only SetFileTime (H2) while H1 writes on local-folder vault must NOT cause StorageConflictException.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shared.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, h1));
            var updatedBytes = Encoding.UTF8.GetBytes("updated-from-H1-payload");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\shared.txt", updatedBytes, out var written, 0, h1));
            Assert.Equal(updatedBytes.Length, written);

            var h2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shared.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2));
            var targetUtc = new DateTime(2024, 3, 14, 15, 9, 26, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\shared.txt", null, null, targetUtc, h2));
            ops.Cleanup("\\shared.txt", h2);
            ops.CloseFile("\\shared.txt", h2);

            ops.Cleanup("\\shared.txt", h1);
            ops.CloseFile("\\shared.txt", h1);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("shared.txt", ms);
                Assert.Equal(updatedBytes, ms.ToArray());
            }
            var sharedEntry = await backend.CurrentFileAsync("shared.txt");
            Assert.NotNull(sharedEntry);
            Assert.True(Math.Abs((sharedEntry!.ModifiedUtc.UtcDateTime - targetUtc).TotalSeconds) < 2.0);

            // 2. No-op SetEndOfFile(sameLength) on a clean handle releases _activeWrites immediately.
            var noopHandle = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shared.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, noopHandle));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\shared.txt", updatedBytes.Length, noopHandle));
            var concurrentReader = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\shared.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, concurrentReader));
            ops.Cleanup("\\shared.txt", concurrentReader);
            ops.CloseFile("\\shared.txt", concurrentReader);
            ops.Cleanup("\\shared.txt", noopHandle);
            ops.CloseFile("\\shared.txt", noopHandle);

            // 3. Pre-sized 20 MiB FlushFileBuffers before writing bytes is a safe no-op returning Success without committing or poisoning.
            const int preSizedLen = 20 * 1024 * 1024;
            var preSizedInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\presized-flush.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, preSizedInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\presized-flush.bin", preSizedLen, preSizedInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\presized-flush.bin", preSizedInfo));
            Assert.Null(await backend.CurrentFileAsync("presized-flush.bin"));

            var oneMeg = new byte[1024 * 1024];
            for (var i = 0; i < oneMeg.Length; i++) oneMeg[i] = (byte)(i & 0xFF);
            for (long off = 0; off < preSizedLen; off += oneMeg.Length)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\presized-flush.bin", oneMeg, out var n, off, preSizedInfo));
                Assert.Equal(oneMeg.Length, n);
            }
            ops.Cleanup("\\presized-flush.bin", preSizedInfo);
            ops.CloseFile("\\presized-flush.bin", preSizedInfo);

            var preSizedEntry = await backend.CurrentFileAsync("presized-flush.bin");
            Assert.NotNull(preSizedEntry);
            Assert.Equal(preSizedLen, preSizedEntry!.PlaintextSize);

            // 4. SetEndOfFile(20 MiB) on non-empty RAM returns NotImplemented without poisoning, preserving the RAM edit.
            var ramInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ram-keep.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, ramInfo));
            var keepBytes = Encoding.UTF8.GetBytes("preserve-my-ram-edit");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ram-keep.txt", keepBytes, out _, 0, ramInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.SetEndOfFile("\\ram-keep.txt", preSizedLen, ramInfo));
            ops.Cleanup("\\ram-keep.txt", ramInfo);
            ops.CloseFile("\\ram-keep.txt", ramInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("ram-keep.txt", ms);
                Assert.Equal(keepBytes, ms.ToArray());
            }
        }
    }

    [Fact]
    public async Task VirtualUsb_FindFileInUse_VaultFilesInUse_and_VaultExplorerWindow_paths()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            await backend.AddDirectoryAsync("docs");
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("pdf-content")))
                await backend.PutFileAsync("docs/report.pdf", ms);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "UsbVault", cts.Token, vaultId: "v-usb-inuse");

            var vault = new VaultProfile
            {
                Id = "v-usb-inuse",
                Name = "UsbVault",
                EncryptedFolder = "googledrive:usb-inuse",
                DrivePath = "/My Drive/UsbVault",
                ExplorerSync = true,
                SyncFolder = "",
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };

            var prevExp = VaultCatalog.ExperimentalFeaturesForTesting.Value;
            var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
            var prevMounts = DokanUsbDriveProvider.MountedLettersForTesting.Value;
            var prevOps = DokanUsbDriveProvider.OperationsForTesting.Value;
            try
            {
                VaultCatalog.ExperimentalFeaturesForTesting.Value = true;
                DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
                DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = 'Z' };
                DokanUsbDriveProvider.OperationsForTesting.Value = new Dictionary<string, VaultDokanOperations> { [vault.Id] = ops };

                Assert.True(DokanUsbDriveProvider.IsMountedOrStopping(vault.Id));
                Assert.Null(VaultFilesInUse.FindInVault(vault));

                // Attribute-only probe handle must NOT trigger FindFileInUse.
                var attrInfo = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\report.pdf", DokanFileAccess.ReadAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, attrInfo));
                Assert.Null(VaultFilesInUse.FindInVault(vault));
                ops.Cleanup("\\docs\\report.pdf", attrInfo);
                ops.CloseFile("\\docs\\report.pdf", attrInfo);

                // ReadData handle triggers FindFileInUse, VaultFilesInUse.FindInVault, and FindInVaultTarget (file & ancestor dir).
                var readInfo = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\docs\\report.pdf", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, readInfo));

                var inVault = VaultFilesInUse.FindInVault(vault);
                Assert.NotNull(inVault);
                Assert.Equal(@"Z:\docs\report.pdf", inVault!.Value.FilePath);
                Assert.Equal("report.pdf", inVault.Value.FileName);
                Assert.Null(inVault.Value.AppName);

                var byDir = VaultFilesInUse.FindInVaultTarget(vault, "docs");
                Assert.NotNull(byDir);
                Assert.Equal(@"Z:\docs\report.pdf", byDir!.Value.FilePath);

                var byFile = VaultFilesInUse.FindInVaultTarget(vault, "docs/report.pdf");
                Assert.NotNull(byFile);
                Assert.Equal("report.pdf", byFile!.Value.FileName);

                Assert.Null(VaultFilesInUse.FindInVaultTarget(vault, "other"));

                ops.Cleanup("\\docs\\report.pdf", readInfo);
                ops.CloseFile("\\docs\\report.pdf", readInfo);
                Assert.Null(VaultFilesInUse.FindInVault(vault));

                // VaultExplorerWindow.RealPath and ResolveTypedPath resolve Z:\ and Z:\docs\sub.
                Assert.Equal(@"Z:\", VaultExplorerWindow.RealPath(vault, ""));
                Assert.Equal(@"Z:\docs\report.pdf", VaultExplorerWindow.RealPath(vault, "docs/report.pdf"));

                var rootLoc = VaultExplorerWindow.ResolveTypedPath([vault], @"Z:\", "other-vault");
                Assert.Equal(new ExplorerLocation(vault.Id, ""), rootLoc);

                var subLoc = VaultExplorerWindow.ResolveTypedPath([vault], @"Z:\docs\sub", "other-vault");
                Assert.Equal(new ExplorerLocation(vault.Id, "docs/sub"), subLoc);

                // Unmounted USB vault falls back to vault.Name (not stale SyncFolder) and IsMountedOrStopping is false.
                DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>();
                Assert.False(DokanUsbDriveProvider.IsMountedOrStopping(vault.Id));
                var vaultWithStaleSync = vault with { SyncFolder = @"C:\Stale\Sync" };
                Assert.Equal("UsbVault", VaultExplorerWindow.RealPath(vaultWithStaleSync, ""));
                Assert.Equal(@"UsbVault\docs\report.pdf", VaultExplorerWindow.RealPath(vaultWithStaleSync, "docs/report.pdf"));
            }
            finally
            {
                VaultCatalog.ExperimentalFeaturesForTesting.Value = prevExp;
                DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
                DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounts;
                DokanUsbDriveProvider.OperationsForTesting.Value = prevOps;
            }
        }
    }

    private sealed class ObservingTimestampBackend(IVaultBackend inner, bool ignorePutModifiedUtc) : IVaultBackend
    {
        public int OpenReadCalls;
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref OpenReadCalls);
            return inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        }
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref OpenReadCalls);
            return inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        }
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) =>
            ignorePutModifiedUtc
                ? inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken)
                : inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) =>
            inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) =>
            inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task MultiHandle_timestamp_sync_preserves_ContractB_ContractC_attribute_handles_and_delegated_T2()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new ObservingTimestampBackend(inner, ignorePutModifiedUtc: true);
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("rev1-original-content")))
                await backend.PutFileAsync("doc.txt", seed);
            using (var seedAttr = new MemoryStream(Encoding.UTF8.GetBytes("v1")))
                await backend.PutFileAsync("attr-sync.txt", seedAttr);
            using (var seedTs = new MemoryStream(Encoding.UTF8.GetBytes("seed")))
                await backend.PutFileAsync("ts-delegate.txt", seedTs);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MultiHandleTs", cts.Token);

            // 1. Stale data handle B opened at r1 must NOT be bumped to r2 when A commits r2 and runs SetFileTime;
            //    and active Contract-C read handle C on r2 must NOT have its read handle disposed when A runs SetFileTime.
            var handleB = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\doc.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleB));

            var handleA = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\doc.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleA));
            var rev2Bytes = Encoding.UTF8.GetBytes("rev2-updated-by-A-longer");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\doc.txt", rev2Bytes, out _, 0, handleA));
            ops.Cleanup("\\doc.txt", handleA);
            ops.CloseFile("\\doc.txt", handleA);

            // Open reader C on r2 and read first 4 bytes so C holds an active Contract-C read handle.
            var handleC = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\doc.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleC));
            var head = new byte[4];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\doc.txt", head, out var headRead, 0, handleC));
            Assert.Equal(4, headRead);
            Assert.Equal("rev2", Encoding.UTF8.GetString(head));
            var opensBeforeSetTime = Volatile.Read(ref backend.OpenReadCalls);

            // Another handle A2 on r2 runs ApplyPendingTimestampAsync on r2 while stale B (r1) and active reader C (r2) are open.
            var handleA2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\doc.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleA2));
            var tsA = new DateTime(2024, 7, 8, 9, 10, 11, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\doc.txt", null, null, tsA, handleA2));

            // Active reader C must keep using its already-open read handle (no extra OpenReadAsync) and read the remainder cleanly.
            var rest = new byte[rev2Bytes.Length - 4];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\doc.txt", rest, out var restRead, 4, handleC));
            Assert.Equal(rest.Length, restRead);
            Assert.Equal(Encoding.UTF8.GetString(rev2Bytes[4..]), Encoding.UTF8.GetString(rest));
            Assert.Equal(opensBeforeSetTime, Volatile.Read(ref backend.OpenReadCalls));

            // Stale handle B (still bound to r1) must fail Contract-B/C checks rather than silently advancing to r2.
            var staleReadBuf = new byte[8];
            Assert.Equal(DokanResult.SharingViolation, ops.ReadFile("\\doc.txt", staleReadBuf, out _, 0, handleB));
            Assert.Equal(DokanResult.SharingViolation, ops.SetFileTime("\\doc.txt", null, null, new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc), handleB));

            ops.Cleanup("\\doc.txt", handleC);
            ops.CloseFile("\\doc.txt", handleC);
            ops.Cleanup("\\doc.txt", handleB);
            ops.CloseFile("\\doc.txt", handleB);
            ops.Cleanup("\\doc.txt", handleA2);
            ops.CloseFile("\\doc.txt", handleA2);

            // 2. Attribute-only handle H2 opened at r1 CAN SetFileTime after H1 commits r2 without false SharingViolation.
            var attrH2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\attr-sync.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, attrH2));

            var writerH1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\attr-sync.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, writerH1));
            var v2Bytes = Encoding.UTF8.GetBytes("v2-updated");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\attr-sync.txt", v2Bytes, out _, 0, writerH1));
            ops.Cleanup("\\attr-sync.txt", writerH1);
            ops.CloseFile("\\attr-sync.txt", writerH1);

            var attrTargetUtc = new DateTime(2024, 9, 10, 11, 12, 13, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\attr-sync.txt", null, null, attrTargetUtc, attrH2));
            ops.Cleanup("\\attr-sync.txt", attrH2);
            ops.CloseFile("\\attr-sync.txt", attrH2);

            var attrEntry = await backend.CurrentFileAsync("attr-sync.txt");
            Assert.NotNull(attrEntry);
            Assert.True(Math.Abs((attrEntry!.ModifiedUtc.UtcDateTime - attrTargetUtc).TotalSeconds) < 2.0);

            // 3. H1.SetFileTime(T1) followed by delegated H2.SetFileTime(T2) commits T2 rather than reverting to T1.
            var delH1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-delegate.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, delH1));
            var delPayload = Encoding.UTF8.GetBytes("payload-from-h1");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-delegate.txt", delPayload, out _, 0, delH1));

            var t1 = new DateTime(2022, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var t2 = new DateTime(2025, 6, 7, 8, 9, 10, DateTimeKind.Utc);
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-delegate.txt", null, null, t1, delH1));

            var delH2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-delegate.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, delH2));
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-delegate.txt", null, null, t2, delH2));
            ops.Cleanup("\\ts-delegate.txt", delH2);
            ops.CloseFile("\\ts-delegate.txt", delH2);

            ops.Cleanup("\\ts-delegate.txt", delH1);
            ops.CloseFile("\\ts-delegate.txt", delH1);

            var delEntry = await backend.CurrentFileAsync("ts-delegate.txt");
            Assert.NotNull(delEntry);
            Assert.True(Math.Abs((delEntry!.ModifiedUtc.UtcDateTime - t2).TotalSeconds) < 2.0,
                $"Expected delegated timestamp {t2:O}, got {delEntry.ModifiedUtc.UtcDateTime:O}");
        }
    }

    [Fact]
    public async Task SetAllocationSize_shrink_on_empty_file_clears_preallocatedHint_and_releases_activeWrites()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var empty = new MemoryStream())
                await backend.PutFileAsync("empty-alloc.bin", empty);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "AllocShrinkClear", cts.Token);

            var tail = Encoding.UTF8.GetBytes("TAIL");
            var head = Encoding.UTF8.GetBytes("HEAD");

            // 1. Existing empty file: SetAllocationSize(64 MiB) -> SetAllocationSize(0) clears _preallocatedHint and releases _activeWrites.
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty-alloc.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\empty-alloc.bin", 64L * 1024 * 1024, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\empty-alloc.bin", 0, info));

            // Because _activeWrites was released, another handle can claim SetEndOfFile(0) cleanly (not SharingViolation).
            var peer = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty-alloc.bin", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, peer));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\empty-alloc.bin", 0, peer));
            ops.Cleanup("\\empty-alloc.bin", peer);
            ops.CloseFile("\\empty-alloc.bin", peer);

            // Subsequent < 16 MiB seek-back writes succeed in RAM (did NOT trigger > 16 MiB Pipe streaming).
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\empty-alloc.bin", tail, out var nTail, 4096, info));
            Assert.Equal(tail.Length, nTail);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\empty-alloc.bin", head, out var nHead, 0, info));
            Assert.Equal(head.Length, nHead);
            ops.Cleanup("\\empty-alloc.bin", info);
            ops.CloseFile("\\empty-alloc.bin", info);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("empty-alloc.bin", ms);
                var data = ms.ToArray();
                Assert.Equal(4096 + tail.Length, data.Length);
                Assert.Equal(head, data[..head.Length]);
                Assert.Equal(tail, data[4096..(4096 + tail.Length)]);
            }

            // 2. New empty file: SetAllocationSize(64 MiB) -> SetAllocationSize(8192) also clears _preallocatedHint so seek-back RAM writes succeed.
            var smallInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty-alloc-8k.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, smallInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\empty-alloc-8k.bin", 64L * 1024 * 1024, smallInfo));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\empty-alloc-8k.bin", 8192, smallInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\empty-alloc-8k.bin", tail, out _, 4096, smallInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\empty-alloc-8k.bin", head, out _, 0, smallInfo));
            ops.Cleanup("\\empty-alloc-8k.bin", smallInfo);
            ops.CloseFile("\\empty-alloc-8k.bin", smallInfo);

            using (var ms = new MemoryStream())
            {
                await backend.ReadFileAsync("empty-alloc-8k.bin", ms);
                var data = ms.ToArray();
                Assert.Equal(4096 + tail.Length, data.Length);
                Assert.Equal(head, data[..head.Length]);
                Assert.Equal(tail, data[4096..(4096 + tail.Length)]);
            }
        }
    }

    [Fact]
    public async Task Uncommitted_MoveFile_replace_then_DeletePending_deletes_replaced_target()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("original-target")))
                await backend.PutFileAsync("target.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveReplaceDelete", cts.Token);

            var tempInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\temp.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, tempInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\temp.tmp", Encoding.UTF8.GetBytes("uncommitted-temp"), out _, 0, tempInfo));

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\temp.tmp", "\\target.txt", replace: true, tempInfo));
            Assert.Equal(DokanResult.Success, ops.DeleteFile("\\target.txt", tempInfo));
            tempInfo.DeletePending = true;

            ops.Cleanup("\\target.txt", tempInfo);
            ops.CloseFile("\\target.txt", tempInfo);

            Assert.Null(await backend.CurrentFileAsync("target.txt"));
            Assert.Null(await backend.CurrentFileAsync("temp.tmp"));
        }
    }

    [Fact]
    public async Task ServerSide_MoveFile_updates_other_open_handles_VaultPath_for_FindFileInUse_and_lazy_ReadFile()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var payloadA = Encoding.UTF8.GetBytes("shared-reader-rename-payload");
            using (var ms = new MemoryStream(payloadA))
                await backend.PutFileAsync("a.txt", ms);
            using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("old-destination-c")))
                await backend.PutFileAsync("c.txt", ms);

            const string vaultId = "v-move-open-handles";
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveOpenHandles", cts.Token, vaultId: vaultId);

            var prevMounts = DokanUsbDriveProvider.MountedLettersForTesting.Value;
            var prevOps = DokanUsbDriveProvider.OperationsForTesting.Value;
            try
            {
                DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vaultId] = 'Z' };
                DokanUsbDriveProvider.OperationsForTesting.Value = new Dictionary<string, VaultDokanOperations> { [vaultId] = ops };

                // Open shared reader H1 on \a.txt without reading yet (lazy read handle).
                var h1 = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h1));
                Assert.NotNull(DokanUsbDriveProvider.FindFileInUse(vaultId, "a.txt"));
                Assert.Null(DokanUsbDriveProvider.FindFileInUse(vaultId, "b.txt"));

                // H2 renames \a.txt -> \b.txt while H1 stays open.
                var h2 = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2));
                Assert.Equal(DokanResult.Success, ops.MoveFile("\\a.txt", "\\b.txt", replace: false, h2));
                ops.Cleanup("\\b.txt", h2);
                ops.CloseFile("\\b.txt", h2);

                // H1's VaultPath must now be "b.txt": FindFileInUse("b.txt") detects H1 and lazy ReadFile succeeds.
                Assert.Null(DokanUsbDriveProvider.FindFileInUse(vaultId, "a.txt"));
                var inUseB = DokanUsbDriveProvider.FindFileInUse(vaultId, "b.txt");
                Assert.NotNull(inUseB);
                Assert.Equal(@"Z:\b.txt", inUseB!.Value.FilePath);
                Assert.Equal("b.txt", inUseB.Value.FileName);

                var readBuf = new byte[payloadA.Length];
                Assert.Equal(DokanResult.Success, ops.ReadFile("\\b.txt", readBuf, out var nRead, 0, h1));
                Assert.Equal(payloadA.Length, nRead);
                Assert.Equal(payloadA, readBuf);
                ops.Cleanup("\\b.txt", h1);
                ops.CloseFile("\\b.txt", h1);

                // Replace \c.txt with \b.txt while H1b is open on \b.txt and H3 is open on old \c.txt.
                var h1b = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\b.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h1b));
                var h3 = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\c.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h3));

                var h4 = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\b.txt", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h4));
                Assert.Equal(DokanResult.Success, ops.MoveFile("\\b.txt", "\\c.txt", replace: true, h4));
                ops.Cleanup("\\c.txt", h4);
                ops.CloseFile("\\c.txt", h4);

                // H1b updated to "c.txt" and reads payloadA cleanly; H3 (opened on old c.txt) is NOT bumped to b.txt's revision.
                Assert.Null(DokanUsbDriveProvider.FindFileInUse(vaultId, "b.txt"));
                Assert.NotNull(DokanUsbDriveProvider.FindFileInUse(vaultId, "c.txt"));
                var readAgain = new byte[payloadA.Length];
                Assert.Equal(DokanResult.Success, ops.ReadFile("\\c.txt", readAgain, out var nReadAgain, 0, h1b));
                Assert.Equal(payloadA.Length, nReadAgain);
                Assert.Equal(payloadA, readAgain);

                var staleC = new byte[8];
                Assert.Equal(DokanResult.SharingViolation, ops.ReadFile("\\c.txt", staleC, out _, 0, h3));

                ops.Cleanup("\\c.txt", h3);
                ops.CloseFile("\\c.txt", h3);
                ops.Cleanup("\\c.txt", h1b);
                ops.CloseFile("\\c.txt", h1b);
            }
            finally
            {
                DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounts;
                DokanUsbDriveProvider.OperationsForTesting.Value = prevOps;
            }
        }
    }

    private sealed class DelayedMoveBackend(IVaultBackend inner) : IVaultBackend
    {
        public TaskCompletionSource MoveStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseMove { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public async Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default)
        {
            MoveStarted.TrySetResult();
            await ReleaseMove.Task.WaitAsync(cancellationToken);
            return await inner.MoveAsync(oldPath, newPath, cancellationToken);
        }
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Flushed_activeWrite_resets_explicit_timestamp_preserves_revision_and_rolls_back_failed_SetFileTime()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "TimestampConvergence", cts.Token);

            // 1. H1 flushes with explicit T1 -> H2 sets T2 while H1 is clean in _activeWrites -> H1 writes & flushes again
            //    and must NOT revert to T1 (and must not hit StorageConflictException).
            var t1 = new DateTime(2021, 2, 3, 4, 5, 6, DateTimeKind.Utc);
            var t2 = new DateTime(2024, 6, 7, 8, 9, 10, DateTimeKind.Utc);

            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-reopen.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-reopen.txt", Encoding.UTF8.GetBytes("v1"), out _, 0, h1));
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-reopen.txt", null, null, t1, h1));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ts-reopen.txt", h1));

            var afterT1 = await backend.CurrentFileAsync("ts-reopen.txt");
            Assert.NotNull(afterT1);
            Assert.True(Math.Abs((afterT1!.ModifiedUtc.UtcDateTime - t1).TotalSeconds) < 2.0);

            var h2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-reopen.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2));
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\ts-reopen.txt", null, null, t2, h2));
            ops.Cleanup("\\ts-reopen.txt", h2);
            ops.CloseFile("\\ts-reopen.txt", h2);

            var afterT2 = await backend.CurrentFileAsync("ts-reopen.txt");
            Assert.NotNull(afterT2);
            Assert.True(Math.Abs((afterT2!.ModifiedUtc.UtcDateTime - t2).TotalSeconds) < 2.0);

            var beforeSecondWrite = DateTime.UtcNow.AddSeconds(-5);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-reopen.txt", Encoding.UTF8.GetBytes("v2-newer-write"), out _, 0, h1));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ts-reopen.txt", h1));
            ops.Cleanup("\\ts-reopen.txt", h1);
            ops.CloseFile("\\ts-reopen.txt", h1);

            var afterSecond = await backend.CurrentFileAsync("ts-reopen.txt");
            Assert.NotNull(afterSecond);
            Assert.True(afterSecond!.ModifiedUtc.UtcDateTime >= beforeSecondWrite,
                $"Expected second write to advance ModifiedUtc to ~UtcNow (>= {beforeSecondWrite:O}), not stick on T1; got {afterSecond.ModifiedUtc.UtcDateTime:O}");

            // 2. H2 opened while H1 is clean in _activeWrites preserves Revision; after remote update, H2.SetFileTime fails with
            //    SharingViolation and clears PendingTimestampSyncUtc so H2.Cleanup never overwrites remote timestamp.
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("seed-rev1")))
                await backend.PutFileAsync("ts-rev.txt", seed);
            ops.InvalidateAllDirectories();

            var writer = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-rev.txt", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, writer));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ts-rev.txt", Encoding.UTF8.GetBytes("writer-rev2"), out _, 0, writer));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ts-rev.txt", writer));

            var attrWhileActive = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ts-rev.txt", DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, attrWhileActive));
            ops.Cleanup("\\ts-rev.txt", writer);
            ops.CloseFile("\\ts-rev.txt", writer);

            var remoteUtc = new DateTime(2025, 11, 12, 13, 14, 15, DateTimeKind.Utc);
            using (var remoteMs = new MemoryStream(Encoding.UTF8.GetBytes("remote-rev3-longer")))
                await backend.PutFileAsync("ts-rev.txt", remoteMs);
            await backend.SetModifiedTimeAsync("ts-rev.txt", remoteUtc);

            var staleUtc = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            Assert.Equal(DokanResult.SharingViolation, ops.SetFileTime("\\ts-rev.txt", null, null, staleUtc, attrWhileActive));
            ops.Cleanup("\\ts-rev.txt", attrWhileActive);
            ops.CloseFile("\\ts-rev.txt", attrWhileActive);

            var finalEntry = await backend.CurrentFileAsync("ts-rev.txt");
            Assert.NotNull(finalEntry);
            Assert.True(Math.Abs((finalEntry!.ModifiedUtc.UtcDateTime - remoteUtc).TotalSeconds) < 2.0,
                $"Expected remote timestamp {remoteUtc:O} to survive failed SetFileTime + Cleanup, got {finalEntry.ModifiedUtc.UtcDateTime:O}");
        }
    }

    [Fact]
    public async Task Uncommitted_MoveFile_replace_commits_target_so_subsequent_MoveFile_does_not_resurrect_old_target()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("old-B-must-not-resurrect")))
                await backend.PutFileAsync("b.txt", seed);
            using (var seedConflict = new MemoryStream(Encoding.UTF8.GetBytes("conflict-r1")))
                await backend.PutFileAsync("conflict-b.txt", seedConflict);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveReplaceCommit", cts.Token);

            // 1. Uncommitted A -> MoveFile(A, B, replace: true) commits B immediately -> MoveFile(B, C, replace: false)
            //    moves B to C on the server so old B is gone and C has A's data.
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            var payload = Encoding.UTF8.GetBytes("new-content-from-A");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\a.txt", payload, out _, 0, info));

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\a.txt", "\\b.txt", replace: true, info));
            using (var checkB = new MemoryStream())
            {
                await backend.ReadFileAsync("b.txt", checkB);
                Assert.Equal(payload, checkB.ToArray());
            }

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\b.txt", "\\c.txt", replace: false, info));
            ops.Cleanup("\\c.txt", info);
            ops.CloseFile("\\c.txt", info);

            Assert.Null(await backend.CurrentFileAsync("a.txt"));
            Assert.Null(await backend.CurrentFileAsync("b.txt"));
            using (var checkC = new MemoryStream())
            {
                await backend.ReadFileAsync("c.txt", checkC);
                Assert.Equal(payload, checkC.ToArray());
            }

            // 2. If uncommitted MoveFile(replace: true) fails due to remote conflict on target, path & expectedEntry revert cleanly.
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out _, rootInfo));
            ops.Cleanup("\\", rootInfo);
            ops.CloseFile("\\", rootInfo);

            using (var remoteMs = new MemoryStream(Encoding.UTF8.GetBytes("conflict-r2-remote")))
                await backend.PutFileAsync("conflict-b.txt", remoteMs);

            var draft = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft-a.txt", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, draft));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft-a.txt", Encoding.UTF8.GetBytes("draft-payload"), out _, 0, draft));
            Assert.Equal(DokanResult.SharingViolation, ops.MoveFile("\\draft-a.txt", "\\conflict-b.txt", replace: true, draft));
            ops.Cleanup("\\draft-a.txt", draft);
            ops.CloseFile("\\draft-a.txt", draft);

            using (var checkConflict = new MemoryStream())
            {
                await backend.ReadFileAsync("conflict-b.txt", checkConflict);
                Assert.Equal("conflict-r2-remote", Encoding.UTF8.GetString(checkConflict.ToArray()));
            }
            using (var checkDraft = new MemoryStream())
            {
                await backend.ReadFileAsync("draft-a.txt", checkDraft);
                Assert.Equal("draft-payload", Encoding.UTF8.GetString(checkDraft.ToArray()));
            }
        }
    }

    [Fact]
    public async Task Concurrent_WriteFile_during_MoveFile_rekeys_activeWrites_and_cleanedUp_child_allows_dir_MoveFile()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new DelayedMoveBackend(inner);
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("initial-payload")))
                await inner.PutFileAsync("a.txt", seed);
            await inner.AddDirectoryAsync("folder");
            var childBytes = Encoding.UTF8.GetBytes("child-paging-data");
            using (var seedChild = new MemoryStream(childBytes))
                await inner.PutFileAsync("folder/child.txt", seedChild);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ConcurrentMoveRekey", cts.Token);

            // 1. Concurrent WriteFile on H1 while H2 is mid-flight in MoveFile("a.txt", "b.txt") is rejected with SharingViolation
            //    by the in-flight move reservation; once MoveFile finishes, H1's path is updated to "b.txt", WriteFile succeeds,
            //    and H1 Cleanup commits to "b.txt" leaving zero zombie "a.txt" entry.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h1));
            var h2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2));

            var moveTask = Task.Run(() => ops.MoveFile("\\a.txt", "\\b.txt", replace: false, h2));
            await backend.MoveStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var edited = Encoding.UTF8.GetBytes("edited-while-moving!");
            Assert.Equal(DokanResult.SharingViolation, ops.WriteFile("\\a.txt", edited, out var blockedWritten, 0, h1));
            Assert.Equal(0, blockedWritten);

            backend.ReleaseMove.TrySetResult();
            Assert.Equal(DokanResult.Success, await moveTask.WaitAsync(TimeSpan.FromSeconds(5)));
            ops.Cleanup("\\b.txt", h2);
            ops.CloseFile("\\b.txt", h2);

            Assert.Equal(DokanResult.Success, ops.WriteFile("\\a.txt", edited, out var written, 0, h1));
            Assert.Equal(edited.Length, written);

            ops.Cleanup("\\b.txt", h1);
            ops.CloseFile("\\b.txt", h1);

            Assert.False(ops.HasActiveWrites);
            using (var checkB = new MemoryStream())
            {
                await inner.ReadFileAsync("b.txt", checkB);
                Assert.Equal(edited, checkB.ToArray());
            }

            // Creating a brand-new \a.txt must succeed (proving no zombie "a.txt" entry remains in _activeWrites).
            var recreateA = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, recreateA));
            ops.Cleanup("\\a.txt", recreateA);
            ops.CloseFile("\\a.txt", recreateA);

            // 2. Cleaned-up child handle (IsCleanedUp == true, CloseFile not yet called) must NOT block directory MoveFile,
            //    and its VaultPath updates so a delayed paging read still hits the renamed path.
            var childInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\folder\\child.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, childInfo));
            ops.Cleanup("\\folder\\child.txt", childInfo);

            var dirInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\folder", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, dirInfo));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\folder", "\\folder-renamed", replace: false, dirInfo));
            ops.Cleanup("\\folder-renamed", dirInfo);
            ops.CloseFile("\\folder-renamed", dirInfo);

            var pagingBuf = new byte[childBytes.Length];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\folder\\child.txt", pagingBuf, out var pagingRead, 0, childInfo));
            Assert.Equal(childBytes.Length, pagingRead);
            Assert.Equal(childBytes, pagingBuf);
            ops.CloseFile("\\folder\\child.txt", childInfo);
        }
    }

    [Fact]
    public async Task ContractC_GetFileInformation_streaming_failure_poison_and_expired_dirCache_parent_check()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var initialBytes = Encoding.UTF8.GetBytes("12345");
            using (var seed = new MemoryStream(initialBytes))
                await backend.PutFileAsync("contract-c.txt", seed);
            await backend.AddDirectoryAsync("sub");
            await backend.AddDirectoryAsync("sub/nested");

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ContractCAndTtl", cts.Token) { CacheTtlMs = 25 };

            // 1. Open read handle GetFileInformation preserves Contract-C size & existence even after remote overwrite/delete.
            var readInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\contract-c.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, readInfo));

            using (var remoteMs = new MemoryStream(Encoding.UTF8.GetBytes("1234567890-much-longer")))
                await backend.PutFileAsync("contract-c.txt", remoteMs);
            ops.InvalidateAllDirectories();

            Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\contract-c.txt", out var fiAfterUpdate, readInfo));
            Assert.Equal(initialBytes.Length, fiAfterUpdate.Length);

            await backend.DeleteAsync("contract-c.txt");
            ops.InvalidateAllDirectories();

            Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\contract-c.txt", out var fiAfterDelete, readInfo));
            Assert.Equal(initialBytes.Length, fiAfterDelete.Length);
            ops.Cleanup("\\contract-c.txt", readInfo);
            ops.CloseFile("\\contract-c.txt", readInfo);

            // 2. Expired _dirCache of a remotely-deleted folder rejects CreateNew("\\sub\\new.txt") with PathNotFound.
            var subInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\sub", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, subInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\sub", out _, subInfo));
            ops.Cleanup("\\sub", subInfo);
            ops.CloseFile("\\sub", subInfo);

            var nestedInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\sub\\nested", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, nestedInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\sub\\nested", out _, nestedInfo));
            ops.Cleanup("\\sub\\nested", nestedInfo);
            ops.CloseFile("\\sub\\nested", nestedInfo);

            await backend.DeleteAsync("sub/nested");
            await backend.DeleteAsync("sub");
            await Task.Delay(50);

            var newChild = new FakeFileInfo();
            Assert.Equal(DokanResult.PathNotFound, ops.CreateFile("\\sub\\new.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, newChild));
            Assert.Null(await backend.CurrentFileAsync("sub"));

            // 3. InvalidateSubtree immediately clears nested child cache even before TTL expires.
            ops.CacheTtlMs = 60_000;
            await backend.AddDirectoryAsync("parent");
            await backend.AddDirectoryAsync("parent/child");
            ops.InvalidateAllDirectories();
            var parentChildInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\parent\\child", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, parentChildInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\parent\\child", out _, parentChildInfo));
            ops.Cleanup("\\parent\\child", parentChildInfo);
            ops.CloseFile("\\parent\\child", parentChildInfo);

            await backend.DeleteAsync("parent/child");
            await backend.DeleteAsync("parent");
            ops.InvalidateSubtree("");

            var afterSubtreeInv = new FakeFileInfo();
            Assert.Equal(DokanResult.PathNotFound, ops.CreateFile("\\parent\\child\\file.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, afterSubtreeInv));
        }

        // 4. Streaming pipe upload failure immediately poisons the session and clears HasActiveWrites before Cleanup.
        var (innerFail, _) = CreateTestBackend();
        var failingBackend = new FailingStreamUploadBackend(innerFail, failAfterBytes: 128 * 1024);
        await using (failingBackend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(failingBackend, "StreamPoisonTest", cts.Token);

            var streamInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\poison-stream.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, streamInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\poison-stream.bin", 20L * 1024 * 1024, streamInfo));
            Assert.True(ops.HasActiveWrites);

            var chunk = new byte[1024 * 1024];
            NtStatus lastStatus = DokanResult.Success;
            for (var i = 0; i < 20; i++)
            {
                lastStatus = ops.WriteFile("\\poison-stream.bin", chunk, out _, (long)i * chunk.Length, streamInfo);
                if (lastStatus != DokanResult.Success) break;
            }
            Assert.NotEqual(DokanResult.Success, lastStatus);
            Assert.False(ops.HasActiveWrites);
            Assert.Equal(DokanResult.NotImplemented, ops.FlushFileBuffers("\\poison-stream.bin", streamInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\poison-stream.bin", chunk, out _, 0, streamInfo));

            ops.Cleanup("\\poison-stream.bin", streamInfo);
            ops.CloseFile("\\poison-stream.bin", streamInfo);
        }
    }

    private sealed class DelayedFailingPutBackend(IVaultBackend inner, string failTargetPath) : IVaultBackend
    {
        public TaskCompletionSource PutStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePut { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) =>
            PutVersionAsync(vaultPath, plaintext, expected, null, cancellationToken);
        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            if (string.Equals(vaultPath, failTargetPath, StringComparison.OrdinalIgnoreCase))
            {
                PutStarted.TrySetResult();
                await ReleasePut.Task.WaitAsync(cancellationToken);
                throw new StorageConflictException(vaultPath, "simulated conflict during MoveFile replace");
            }
            await inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
        }
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task MoveFile_replace_dual_path_reservation_presized_guard_and_faulted_activeWrites_isolation()
    {
        // 1. Concurrent CreateNew(oldPath) during in-flight failing MoveFile(oldPath -> newPath, replace: true) returns SharingViolation
        //    and FindFiles does not emit duplicate entries while both paths are reserved.
        var (inner, _) = CreateTestBackend();
        var backend = new DelayedFailingPutBackend(inner, "target.txt");
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("existing-target-content")))
                await inner.PutFileAsync("target.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "DualReserveTest", cts.Token);

            var draft = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, draft));
            var draftPayload = Encoding.UTF8.GetBytes("draft-content");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.tmp", draftPayload, out _, 0, draft));

            var moveTask = Task.Run(() => ops.MoveFile("\\draft.tmp", "\\target.txt", replace: true, draft));
            await backend.PutStarted.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // Concurrent CreateNew on oldPath MUST be rejected with SharingViolation while MoveFile commit is in flight.
            var thief = new FakeFileInfo();
            Assert.Equal(DokanResult.SharingViolation, ops.CreateFile("\\draft.tmp", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, thief));

            // FindFiles during dual-key reservation must NOT list stale oldPath alongside newPath.
            var rootInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var midEntries, rootInfo));
            Assert.DoesNotContain(midEntries, e => e.FileName.Equals("draft.tmp", StringComparison.OrdinalIgnoreCase));
            Assert.Single(midEntries, e => e.FileName.Equals("target.txt", StringComparison.OrdinalIgnoreCase));
            ops.Cleanup("\\", rootInfo);
            ops.CloseFile("\\", rootInfo);

            // FindFileInUse reports both in-flight move endpoints as in-use so VaultFilesInUse protects them until the move finishes.
            Assert.NotNull(ops.FindFileInUse('Z', "draft.tmp"));
            Assert.NotNull(ops.FindFileInUse('Z', "target.txt"));

            // Release the failing PutVersionAsync -> MoveFile returns SharingViolation and reverts draft cleanly back to draft.tmp.
            backend.ReleasePut.TrySetResult();
            Assert.Equal(DokanResult.SharingViolation, await moveTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // After rollback, draft commits cleanly to draft.tmp and target.txt stays untouched.
            ops.Cleanup("\\draft.tmp", draft);
            ops.CloseFile("\\draft.tmp", draft);
            Assert.False(ops.HasActiveWrites);

            using (var checkDraft = new MemoryStream())
            {
                await inner.ReadFileAsync("draft.tmp", checkDraft);
                Assert.Equal(draftPayload, checkDraft.ToArray());
            }
            using (var checkTarget = new MemoryStream())
            {
                await inner.ReadFileAsync("target.txt", checkTarget);
                Assert.Equal("existing-target-content", Encoding.UTF8.GetString(checkTarget.ToArray()));
            }

            // 2. Pre-sized unwritten > 16 MiB MoveFile(replace: true) returns NotImplemented cleanly without poisoning or leaving a ghost file.
            var preSized = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\presized.tmp", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, preSized));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\presized.tmp", 20L * 1024 * 1024, preSized));
            Assert.Equal(DokanResult.NotImplemented, ops.MoveFile("\\presized.tmp", "\\target.txt", replace: true, preSized));

            // Target is untouched, and abandoning pre-sized handle leaves no ghost file in vault or _activeWrites.
            preSized.DeletePending = true;
            ops.Cleanup("\\presized.tmp", preSized);
            ops.CloseFile("\\presized.tmp", preSized);
            Assert.False(ops.HasActiveWrites);
            Assert.Null(await inner.CurrentFileAsync("presized.tmp"));
            using (var checkTarget2 = new MemoryStream())
            {
                await inner.ReadFileAsync("target.txt", checkTarget2);
                Assert.Equal("existing-target-content", Encoding.UTF8.GetString(checkTarget2.ToArray()));
            }
        }

        // 3. Faulted session calling WriteFile / SetEndOfFile / SetAllocationSize returns NotImplemented BEFORE TryClaimActiveWrite
        //    and never re-inserts into _activeWrites or appears in FindFiles / FindFileInUse.
        var (innerFail, _) = CreateTestBackend();
        var failingBackend = new FailingStreamUploadBackend(innerFail, failAfterBytes: 128 * 1024);
        await using (failingBackend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(failingBackend, "FaultedGuardTest", cts.Token);

            var faultInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\faulted.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, faultInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\faulted.bin", 20L * 1024 * 1024, faultInfo));

            var chunk = new byte[1024 * 1024];
            NtStatus lastStatus = DokanResult.Success;
            for (var i = 0; i < 20; i++)
            {
                lastStatus = ops.WriteFile("\\faulted.bin", chunk, out _, (long)i * chunk.Length, faultInfo);
                if (lastStatus != DokanResult.Success) break;
            }
            Assert.NotEqual(DokanResult.Success, lastStatus);

            // Subsequent mutating calls on the faulted session must return NotImplemented without re-claiming _activeWrites.
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\faulted.bin", chunk, out _, 0, faultInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.SetEndOfFile("\\faulted.bin", 1024, faultInfo));
            Assert.Equal(DokanResult.NotImplemented, ops.SetAllocationSize("\\faulted.bin", 1024, faultInfo));
            Assert.False(ops.HasActiveWrites);

            var rootCheck = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootCheck));
            Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var afterFaultEntries, rootCheck));
            Assert.DoesNotContain(afterFaultEntries, e => e.FileName.Equals("faulted.bin", StringComparison.OrdinalIgnoreCase));
            ops.Cleanup("\\", rootCheck);
            ops.CloseFile("\\", rootCheck);

            ops.Cleanup("\\faulted.bin", faultInfo);
            ops.CloseFile("\\faulted.bin", faultInfo);
        }
    }

    [Fact]
    public async Task SameHandle_MoveFile_after_remote_Rev2_update_preserves_ContractB_and_ContractC()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("rev2-move-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "rev2-move-page-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, rawKey);
        await using var backend = new NativeVaultBackend(vault);
        {
            using (var seedRead = new MemoryStream(Encoding.UTF8.GetBytes("read-rev1-initial")))
                await backend.PutFileAsync("read-a.txt", seedRead);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveRevBinding", cts.Token);

            // 1. Contract B: H1 writes & flushes Rev1 -> remote updates a.txt to Rev2 -> H1 calls MoveFile("a.txt", "b.txt")
            //    -> H1's subsequent WriteFile + FlushFileBuffers must fail with SharingViolation and never clobber Rev2.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\a.txt", Encoding.UTF8.GetBytes("rev1-local"), out _, 0, h1));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\a.txt", h1));

            var rev2Bytes = Encoding.UTF8.GetBytes("rev2-remote-must-survive");
            using (var remoteMs = new MemoryStream(rev2Bytes))
                await backend.PutFileAsync("a.txt", remoteMs);
            ops.InvalidateAllDirectories();

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\a.txt", "\\b.txt", replace: false, h1));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\b.txt", Encoding.UTF8.GetBytes("stale-rev1-clobber"), out _, 0, h1));
            Assert.Equal(DokanResult.SharingViolation, ops.FlushFileBuffers("\\b.txt", h1));
            ops.Cleanup("\\b.txt", h1);
            ops.CloseFile("\\b.txt", h1);

            using (var checkB = new MemoryStream())
            {
                await backend.ReadFileAsync("b.txt", checkB);
                Assert.Equal(rev2Bytes, checkB.ToArray());
            }

            // 2. Contract C: H2 opens read-a.txt at Rev1 -> remote updates read-a.txt to Rev2 -> H2 calls MoveFile("read-a.txt", "read-b.txt")
            //    -> H2's subsequent ReadFile must fail with SharingViolation instead of silently reading Rev2.
            var h2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\read-a.txt", DokanFileAccess.ReadData | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, h2));

            var remoteReadRev2 = Encoding.UTF8.GetBytes("read-rev2-remote-different-length");
            using (var remoteReadMs = new MemoryStream(remoteReadRev2))
                await backend.PutFileAsync("read-a.txt", remoteReadMs);
            ops.InvalidateAllDirectories();

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\read-a.txt", "\\read-b.txt", replace: false, h2));
            var buf = new byte[16];
            Assert.Equal(DokanResult.SharingViolation, ops.ReadFile("\\read-b.txt", buf, out var bytesRead, 0, h2));
            Assert.Equal(0, bytesRead);
            ops.Cleanup("\\read-b.txt", h2);
            ops.CloseFile("\\read-b.txt", h2);
        }
    }

    [Fact]
    public async Task SetFileTime_and_MoveFile_on_clean_readWrite_handle_do_not_pollute_HasCommittedOnHandle()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var payload = Encoding.UTF8.GetBytes("clean-metadata-only-payload");
            using (var ms1 = new MemoryStream(payload))
                await backend.PutFileAsync("meta-ts.txt", ms1);
            using (var ms2 = new MemoryStream(payload))
                await backend.PutFileAsync("meta-mv.txt", ms2);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "CleanMetaTest", cts.Token);

            // 1. Clean GenericRead | GenericWrite handle calling SetFileTime + no-op SetAllocationSize releases _activeWrites
            //    so a concurrent shared reader succeeds (not SharingViolation).
            var hTs = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\meta-ts.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, hTs));
            Assert.Equal(DokanResult.Success, ops.SetFileTime("\\meta-ts.txt", null, null, new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc), hTs));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\meta-ts.txt", payload.Length, hTs));

            var readerTs = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\meta-ts.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, readerTs));
            ops.Cleanup("\\meta-ts.txt", readerTs);
            ops.CloseFile("\\meta-ts.txt", readerTs);
            ops.Cleanup("\\meta-ts.txt", hTs);
            ops.CloseFile("\\meta-ts.txt", hTs);

            // 2. Clean GenericRead | GenericWrite | Delete handle calling MoveFile + no-op SetAllocationSize / SetEndOfFile releases _activeWrites
            //    so a concurrent shared reader on the moved path succeeds (not SharingViolation).
            var hMv = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\meta-mv.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, hMv));
            Assert.Equal(DokanResult.Success, ops.MoveFile("\\meta-mv.txt", "\\meta-mv-renamed.txt", replace: false, hMv));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\meta-mv-renamed.txt", payload.Length, hMv));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\meta-mv-renamed.txt", payload.Length, hMv));

            var readerMv = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\meta-mv-renamed.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, readerMv));
            var readBuf = new byte[payload.Length];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\meta-mv-renamed.txt", readBuf, out var nRead, 0, readerMv));
            Assert.Equal(payload.Length, nRead);
            Assert.Equal(payload, readBuf);

            ops.Cleanup("\\meta-mv-renamed.txt", readerMv);
            ops.CloseFile("\\meta-mv-renamed.txt", readerMv);
            ops.Cleanup("\\meta-mv-renamed.txt", hMv);
            ops.CloseFile("\\meta-mv-renamed.txt", hMv);
        }
    }

    private sealed class GatedVaultBackend(IVaultBackend inner) : IVaultBackend
    {
        private volatile bool _pauseListChildren;
        private string? _pausePutPath;
        private string? _pausePostPutPath;
        private volatile bool _pauseReplace;
        private volatile bool _pauseDeleteEmptyDir;

        public TaskCompletionSource ListChildrenEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseListChildren { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PutEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePut { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource PostPutEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePostPut { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReplaceEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseReplace { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource DeleteEmptyDirEntered { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleaseDeleteEmptyDir { get; private set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void ArmListChildrenPause()
        {
            ListChildrenEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseListChildren = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pauseListChildren = true;
        }

        public void ArmPutPause(string targetPath)
        {
            PutEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleasePut = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pausePutPath, targetPath);
        }

        public void ArmPostPutPause(string targetPath)
        {
            PostPutEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleasePostPut = new(TaskCreationOptions.RunContinuationsAsynchronously);
            Volatile.Write(ref _pausePostPutPath, targetPath);
        }

        public void ArmReplacePause()
        {
            ReplaceEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseReplace = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pauseReplace = true;
        }

        public void ArmDeleteEmptyDirPause()
        {
            DeleteEmptyDirEntered = new(TaskCreationOptions.RunContinuationsAsynchronously);
            ReleaseDeleteEmptyDir = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pauseDeleteEmptyDir = true;
        }

        public VaultIndex Index => inner.Index;

        public async Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default)
        {
            if (_pauseListChildren)
            {
                _pauseListChildren = false;
                ListChildrenEntered.TrySetResult();
                await ReleaseListChildren.Task.WaitAsync(cancellationToken);
            }
            return await inner.ListChildrenAsync(directory, cancellationToken);
        }

        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) =>
            PutVersionAsync(vaultPath, plaintext, expected, null, cancellationToken);

        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            var target = Volatile.Read(ref _pausePutPath);
            if (target is not null && string.Equals(vaultPath, target, StringComparison.OrdinalIgnoreCase))
            {
                Volatile.Write(ref _pausePutPath, null);
                PutEntered.TrySetResult();
                await ReleasePut.Task.WaitAsync(cancellationToken);
            }
            await inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
            var postTarget = Volatile.Read(ref _pausePostPutPath);
            if (postTarget is not null && string.Equals(vaultPath, postTarget, StringComparison.OrdinalIgnoreCase))
            {
                Volatile.Write(ref _pausePostPutPath, null);
                PostPutEntered.TrySetResult();
                await ReleasePostPut.Task.WaitAsync(cancellationToken);
            }
        }

        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);

        public async Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default)
        {
            if (_pauseReplace)
            {
                _pauseReplace = false;
                ReplaceEntered.TrySetResult();
                await ReleaseReplace.Task.WaitAsync(cancellationToken);
            }
            return await inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        }

        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public async Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default)
        {
            if (_pauseDeleteEmptyDir)
            {
                _pauseDeleteEmptyDir = false;
                DeleteEmptyDirEntered.TrySetResult();
                await ReleaseDeleteEmptyDir.Task.WaitAsync(cancellationToken);
            }
            return await inner.DeleteEmptyDirectoryAsync(vaultPath, cancellationToken);
        }
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Concurrent_FlushFileBuffers_and_MoveFile_replace_on_same_handle_never_skips_replacement()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new GatedVaultBackend(inner);
        await using (backend)
        {
            using (var seed1 = new MemoryStream(Encoding.UTF8.GetBytes("stale-dest-1")))
                await inner.PutFileAsync("dest1.txt", seed1);
            using (var seed2 = new MemoryStream(Encoding.UTF8.GetBytes("stale-dest-2")))
                await inner.PutFileAsync("dest2.txt", seed2);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ConcurrentFlushMove", cts.Token);

            // Ordering 1: MoveFile enters first and pauses inside LookupEntryAsync("dest1.txt") (ListChildrenAsync)
            // while FlushFileBuffers races on the same handle.
            var h1 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\src1.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h1));
            var payload1 = Encoding.UTF8.GetBytes("fresh-payload-order-1");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\src1.tmp", payload1, out _, 0, h1));

            ops.InvalidateAllDirectories();
            backend.ArmListChildrenPause();

            var moveTask1 = Task.Run(() => ops.MoveFile("\\src1.tmp", "\\dest1.txt", replace: true, h1));
            await backend.ListChildrenEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var flushTask1 = Task.Run(() => ops.FlushFileBuffers("\\src1.tmp", h1));
            await Task.Delay(50);
            Assert.False(flushTask1.IsCompleted);

            backend.ReleaseListChildren.TrySetResult();
            Assert.Equal(DokanResult.Success, await moveTask1.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(DokanResult.Success, await flushTask1.WaitAsync(TimeSpan.FromSeconds(5)));

            ops.Cleanup("\\dest1.txt", h1);
            ops.CloseFile("\\dest1.txt", h1);

            Assert.Null(await inner.CurrentFileAsync("src1.tmp"));
            using (var read1 = new MemoryStream())
            {
                await inner.ReadFileAsync("dest1.txt", read1);
                Assert.Equal(payload1, read1.ToArray());
            }

            // Ordering 2: FlushFileBuffers enters first and pauses inside PutVersionAsync("src2.tmp")
            // while MoveFile(replace: true) races on the same handle.
            var h2 = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\src2.tmp", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, h2));
            var payload2 = Encoding.UTF8.GetBytes("fresh-payload-order-2");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\src2.tmp", payload2, out _, 0, h2));

            backend.ArmPutPause("src2.tmp");

            var flushTask2 = Task.Run(() => ops.FlushFileBuffers("\\src2.tmp", h2));
            await backend.PutEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var moveTask2 = Task.Run(() => ops.MoveFile("\\src2.tmp", "\\dest2.txt", replace: true, h2));
            await Task.Delay(50);
            Assert.False(moveTask2.IsCompleted);

            backend.ReleasePut.TrySetResult();
            Assert.Equal(DokanResult.Success, await flushTask2.WaitAsync(TimeSpan.FromSeconds(5)));
            Assert.Equal(DokanResult.Success, await moveTask2.WaitAsync(TimeSpan.FromSeconds(5)));

            ops.Cleanup("\\dest2.txt", h2);
            ops.CloseFile("\\dest2.txt", h2);

            Assert.Null(await inner.CurrentFileAsync("src2.tmp"));
            using (var read2 = new MemoryStream())
            {
                await inner.ReadFileAsync("dest2.txt", read2);
                Assert.Equal(payload2, read2.ToArray());
            }
        }
    }

    [Fact]
    public async Task Concurrent_WriteFile_on_destination_during_server_side_MoveFile_replace_is_rejected_with_SharingViolation()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new GatedVaultBackend(inner);
        await using (backend)
        {
            using (var seedB = new MemoryStream(Encoding.UTF8.GetBytes("original-b-content")))
                await inner.PutFileAsync("b.txt", seedB);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MoveInFlightLock", cts.Token);

            // H_A creates and flushes a.txt so it holds a clean active write reservation on a.txt.
            var hA = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\a.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, hA));
            var payloadA = Encoding.UTF8.GetBytes("payload-from-a");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\a.txt", payloadA, out _, 0, hA));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\a.txt", hA));

            // H_B opens existing b.txt with read/write access (clean WriteSession, not yet in _activeWrites).
            var hB = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\b.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete | DokanFileAccess.WriteAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, hB));

            // Pause server-side ReplaceAsync while MoveFile(a.txt -> b.txt, replace: true) is in flight on H_A.
            backend.ArmReplacePause();
            var moveTask = Task.Run(() => ops.MoveFile("\\a.txt", "\\b.txt", replace: true, hA));
            await backend.ReplaceEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // While ReplaceAsync is in flight, every conflicting operation on b.txt must fail with SharingViolation.
            Assert.Equal(DokanResult.SharingViolation, ops.WriteFile("\\b.txt", Encoding.UTF8.GetBytes("hijack-b"), out var bytesWrittenDuringMove, 0, hB));
            Assert.Equal(0, bytesWrittenDuringMove);
            Assert.Equal(DokanResult.SharingViolation, ops.SetFileTime("\\b.txt", null, null, new DateTime(2025, 2, 3, 4, 5, 6, DateTimeKind.Utc), hB));
            Assert.Equal(DokanResult.SharingViolation, ops.DeleteFile("\\b.txt", hB));

            var openDuringMove = new FakeFileInfo();
            Assert.Equal(DokanResult.SharingViolation, ops.CreateFile("\\b.txt", DokanFileAccess.GenericRead, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, openDuringMove));

            // Both endpoints of the in-flight move are reported in-use.
            Assert.NotNull(ops.FindFileInUse('Z', "a.txt"));
            Assert.NotNull(ops.FindFileInUse('Z', "b.txt"));

            // Release ReplaceAsync -> MoveFile completes cleanly and transfers _activeWrites["b.txt"] to H_A.
            backend.ReleaseReplace.TrySetResult();
            Assert.Equal(DokanResult.Success, await moveTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // H_B still cannot claim _activeWrites["b.txt"] because H_A owns it.
            Assert.Equal(DokanResult.SharingViolation, ops.WriteFile("\\b.txt", Encoding.UTF8.GetBytes("post-move-hijack-b"), out var bytesWrittenAfterMove, 0, hB));
            Assert.Equal(0, bytesWrittenAfterMove);

            // H_A still owns b.txt and can write + flush a follow-up update cleanly.
            var payloadAv2 = Encoding.UTF8.GetBytes("payload-from-a-v2");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\b.txt", payloadAv2, out var writtenA, 0, hA));
            Assert.Equal(payloadAv2.Length, writtenA);
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\b.txt", hA));

            ops.Cleanup("\\b.txt", hB);
            ops.CloseFile("\\b.txt", hB);
            ops.Cleanup("\\b.txt", hA);
            ops.CloseFile("\\b.txt", hA);

            Assert.Null(await inner.CurrentFileAsync("a.txt"));
            using (var checkB = new MemoryStream())
            {
                await inner.ReadFileAsync("b.txt", checkB);
                Assert.Equal(payloadAv2, checkB.ToArray());
            }
        }
    }

    // ---------------------------------------------------------------- Round-10 final single-gate serialization & UsbAllowOtherSessions tests

    [Fact]
    public async Task UsbAllowOtherSessions_profile_equality_mount_options_and_brand_free_settings_toggle()
    {
        // 1. VaultProfile equality & GetHashCode track UsbAllowOtherSessions.
        var baseProfile = new VaultProfile
        {
            Id = "usb-shared-1",
            Name = "SharedUsbVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "usb-shared-" + Guid.NewGuid().ToString("N"),
            DrivePath = "/My Drive/CryptDrive/SharedUsbVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "SharedUsbVault"),
            UsbDriveMount = false,
            UsbDriveLetter = "",
            UsbAllowOtherSessions = false
        };
        var same = baseProfile with { };
        var toggled = baseProfile with { UsbAllowOtherSessions = true };
        Assert.Equal(baseProfile, same);
        Assert.Equal(baseProfile.GetHashCode(), same.GetHashCode());
        Assert.NotEqual(baseProfile, toggled);

        // 2. DokanUsbDriveProvider.EffectiveMountOptions switches between RemovableDrive|CurrentSession and RemovableDrive.
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var defaultProvider = new DokanUsbDriveProvider(backend, "opt-1", "OptDefault");
            Assert.Equal(DokanOptions.RemovableDrive | DokanOptions.CurrentSession, defaultProvider.EffectiveMountOptions);

            using var sharedProvider = new DokanUsbDriveProvider(backend, "opt-2", "OptShared", allowOtherSessions: true);
            Assert.Equal(DokanOptions.RemovableDrive, sharedProvider.EffectiveMountOptions);
        }

        // 3. VaultSettingsSheet renders UsbAllowOtherSessionsToggle brand-free, tracks UsbDriveMount enabled state, and persists on Apply.
        var vaultDir = Path.Combine(_root, "ui-shared-vault");
        CryptomatorVaultCreator.Create(vaultDir, "password");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(baseProfile.EncryptedFolder, vaultDir));

        AppSettings.PathForTesting.Value = Path.Combine(_root, "ui-shared-settings.json");
        new AppSettings { Vaults = [baseProfile] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        VaultCatalog.ExperimentalFeaturesForTesting.Value = false;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;

        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var settingsWin = window.BuildVaultSettingsWindow(baseProfile.Id);
                    Assert.NotNull(settingsWin);
                    var expCard = FindByAutomationId<Border>(settingsWin!, "VaultSettingsExperimental");
                    Assert.NotNull(expCard);

                    var cardText = CollectText(expCard!);
                    Assert.Contains("サンドボックス・バックグラウンド サービスからのアクセスを許可", cardText);
                    Assert.Contains("隔離された開発ツールや Windows サービスからもこのドライブ文字にアクセスできるようにします（共用 PC ではオフ推奨）", cardText);
                    Assert.DoesNotContain("Codex", cardText, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("Jellyfin", cardText, StringComparison.OrdinalIgnoreCase);

                    var usbToggle = FindByAutomationId<ToggleButton>(expCard!, "UsbDriveMountToggle");
                    var subOptions = FindByAutomationId<StackPanel>(expCard!, "UsbDriveSubOptions");
                    var letterCombo = FindByAutomationId<ComboBox>(expCard!, "UsbDriveLetterCombo");
                    var sharedToggle = FindByAutomationId<ToggleButton>(expCard!, "UsbAllowOtherSessionsToggle");
                    var applyBtn = FindByAutomationId<Button>(settingsWin!, "VaultSettingsApplyButton");
                    Assert.NotNull(usbToggle);
                    Assert.NotNull(subOptions);
                    Assert.NotNull(letterCombo);
                    Assert.NotNull(sharedToggle);
                    Assert.NotNull(applyBtn);

                    var letterRow = Assert.IsType<Grid>(((FrameworkElement)letterCombo!.Parent).Parent);
                    var sharedRow = Assert.IsType<Grid>(sharedToggle!.Parent);
                    const string disabledReason = "「仮想 USB ドライブとしてマウント」をオンにすると設定できます";

                    // Sub-options stay visible and grayed out while UsbDriveMount is off (no double-dimming on outer Grid or Fluent ComboBox).
                    Assert.Equal(Visibility.Visible, subOptions!.Visibility);
                    Assert.False(letterCombo.IsEnabled);
                    Assert.Equal(disabledReason, letterCombo.ToolTip as string);
                    Assert.Equal(1.0, letterCombo.Opacity);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, letterRow.Children[0].Opacity);
                    Assert.Equal(1.0, letterRow.Opacity);
                    Assert.False(sharedToggle.IsEnabled);
                    Assert.Equal(disabledReason, sharedToggle.ToolTip as string);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, sharedToggle.Opacity);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, sharedRow.Children[0].Opacity);
                    Assert.Equal(1.0, sharedRow.Opacity);

                    var contentRoot = (FrameworkElement)settingsWin!.Content;
                    contentRoot.Measure(new Size(settingsWin.Width, double.PositiveInfinity));
                    var heightOff = contentRoot.DesiredSize.Height;
                    Assert.True(heightOff <= 640, $"Vault settings height {heightOff:0.0} > 640 DIP");

                    // Turning UsbDriveMount on enables sub-options without changing visibility or height.
                    usbToggle!.IsChecked = true;
                    usbToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(Visibility.Visible, subOptions.Visibility);
                    Assert.True(letterCombo.IsEnabled);
                    Assert.Null(letterCombo.ToolTip);
                    Assert.Equal(1.0, letterRow.Children[0].Opacity);
                    Assert.True(sharedToggle.IsEnabled);
                    Assert.Null(sharedToggle.ToolTip);
                    Assert.Equal(1.0, sharedRow.Children[0].Opacity);
                    contentRoot.InvalidateMeasure();
                    contentRoot.Measure(new Size(settingsWin.Width, double.PositiveInfinity));
                    Assert.Equal(heightOff, contentRoot.DesiredSize.Height);

                    // Turning UsbDriveMount back off keeps sub-options visible, re-disables them, and preserves exact height.
                    usbToggle.IsChecked = false;
                    usbToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(Visibility.Visible, subOptions.Visibility);
                    Assert.False(letterCombo.IsEnabled);
                    Assert.Equal(disabledReason, letterCombo.ToolTip as string);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, letterRow.Children[0].Opacity);
                    Assert.False(sharedToggle.IsEnabled);
                    Assert.Equal(disabledReason, sharedToggle.ToolTip as string);
                    Assert.Equal(CryptDriveWindow.DisabledOpacity, sharedRow.Children[0].Opacity);
                    contentRoot.InvalidateMeasure();
                    contentRoot.Measure(new Size(settingsWin.Width, double.PositiveInfinity));
                    Assert.Equal(heightOff, contentRoot.DesiredSize.Height);

                    // Turn both on and click OK（設定を適用） -> persisted in settings.json.
                    usbToggle.IsChecked = true;
                    usbToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(Visibility.Visible, subOptions.Visibility);
                    sharedToggle.IsChecked = true;
                    sharedToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.False(Assert.Single(AppSettings.Load().Vaults).UsbAllowOtherSessions);

                    applyBtn!.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitForDispatcherCondition(() => window.OpenVaultSettingsIdForTesting is null, TimeSpan.FromSeconds(5));

                    var saved = Assert.Single(AppSettings.Load().Vaults);
                    Assert.True(saved.UsbDriveMount);
                    Assert.True(saved.UsbAllowOtherSessions);
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            VaultCatalog.ExperimentalFeaturesForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
            Google.GoogleAccount.SignedInForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public async Task Cleanup_DeletePending_on_directory_blocks_concurrent_MoveFile_and_never_recursively_deletes_children()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new GatedVaultBackend(inner);
        await using (backend)
        {
            await inner.AddDirectoryAsync("dir-empty");
            await inner.AddDirectoryAsync("dir-raced");
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("outsider-file")))
                await inner.PutFileAsync("outsider.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "DirDeleteGuard", cts.Token);

            // 1. In-flight directory Cleanup(DeletePending) reserves _movesInFlight and rejects concurrent MoveFile & CreateFile under it.
            var dirInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\dir-empty", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, dirInfo));
            Assert.Equal(DokanResult.Success, ops.DeleteDirectory("\\dir-empty", dirInfo));
            dirInfo.DeletePending = true;

            backend.ArmDeleteEmptyDirPause();
            var cleanupTask = Task.Run(() => ops.Cleanup("\\dir-empty", dirInfo));
            await backend.DeleteEmptyDirEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var moveHandle = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\outsider.txt", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, moveHandle));
            Assert.Equal(DokanResult.SharingViolation, ops.MoveFile("\\outsider.txt", "\\dir-empty\\moved.txt", replace: false, moveHandle));
            ops.Cleanup("\\outsider.txt", moveHandle);
            ops.CloseFile("\\outsider.txt", moveHandle);

            var createInDeleting = new FakeFileInfo();
            Assert.Equal(DokanResult.SharingViolation, ops.CreateFile("\\dir-empty\\new.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, createInDeleting));

            backend.ReleaseDeleteEmptyDir.TrySetResult();
            await cleanupTask.WaitAsync(TimeSpan.FromSeconds(5));
            ops.CloseFile("\\dir-empty", dirInfo);

            // dir-empty was genuinely empty and got deleted; outsider.txt survived.
            Assert.DoesNotContain(await inner.ListChildrenNowAsync(""), e => e.Path.Equals("dir-empty", StringComparison.OrdinalIgnoreCase));
            Assert.NotNull(await inner.CurrentFileAsync("outsider.txt"));

            // 2. Non-recursive safety: if a child appears in dir-raced after DeleteDirectory succeeded, Cleanup(DeletePending) MUST NOT delete dir-raced or its child.
            var racedInfo = new FakeFileInfo { IsDirectory = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\dir-raced", DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, racedInfo));
            Assert.Equal(DokanResult.Success, ops.DeleteDirectory("\\dir-raced", racedInfo));

            var survivorPayload = Encoding.UTF8.GetBytes("must-never-be-recursively-deleted");
            using (var childMs = new MemoryStream(survivorPayload))
                await inner.PutFileAsync("dir-raced/keep.txt", childMs);

            racedInfo.DeletePending = true;
            ops.Cleanup("\\dir-raced", racedInfo);
            ops.CloseFile("\\dir-raced", racedInfo);

            var survivor = await inner.CurrentFileAsync("dir-raced/keep.txt");
            Assert.NotNull(survivor);
            using (var verifyMs = new MemoryStream())
            {
                await inner.ReadFileAsync("dir-raced/keep.txt", verifyMs);
                Assert.Equal(survivorPayload, verifyMs.ToArray());
            }
        }
    }

    [Fact]
    public async Task Overlapped_ReadFile_waiting_on_streaming_eager_commit_reads_committed_bytes_and_SetFileTime_serializes_with_commit()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new GatedVaultBackend(inner);
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "SingleGateRace", cts.Token);

            // 1. Streaming > 16 MiB eager commit races with overlapped ReadFile and SetFileTime on the same handle.
            const int totalLen = 17 * 1024 * 1024;
            const int chunkSize = 1024 * 1024;
            var firstChunk = new byte[chunkSize];
            RandomNumberGenerator.Fill(firstChunk);
            var fillChunk = new byte[chunkSize];
            Array.Fill(fillChunk, (byte)0x5A);

            var streamInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\stream-race.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.WriteAttributes, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, streamInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\stream-race.bin", totalLen, streamInfo));

            // Write first 16 chunks (0..15 MiB).
            for (var i = 0; i < 16; i++)
            {
                var buf = i == 0 ? firstChunk : fillChunk;
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\stream-race.bin", buf, out var w, (long)i * chunkSize, streamInfo));
                Assert.Equal(chunkSize, w);
            }

            // Pause PutVersionAsync right before returning on the final eager-commit chunk (16..17 MiB).
            backend.ArmPostPutPause("stream-race.bin");
            var finalWriteTask = Task.Run(() => ops.WriteFile("\\stream-race.bin", fillChunk, out var w, 16L * chunkSize, streamInfo) == DokanResult.Success && w == chunkSize);
            await backend.PostPutEntered.Task.WaitAsync(TimeSpan.FromSeconds(10));

            // While WriteFile holds WriteSession._gate through CommitSessionAsync, start concurrent ReadFile and SetFileTime.
            var readBuf = new byte[4096];
            var targetUtc = new DateTime(2024, 9, 10, 11, 12, 13, DateTimeKind.Utc);
            var readTask = Task.Run(() =>
            {
                var st = ops.ReadFile("\\stream-race.bin", readBuf, out var nRead, 0, streamInfo);
                return (Status: st, BytesRead: nRead);
            });
            var timeTask = Task.Run(() => ops.SetFileTime("\\stream-race.bin", null, null, targetUtc, streamInfo));

            await Task.Delay(50);
            Assert.False(readTask.IsCompleted);
            Assert.False(timeTask.IsCompleted);

            // Release streaming commit -> ReadFile falls back cleanly to committed revision (never 0-byte EOF) and SetFileTime applies timestamp.
            backend.ReleasePostPut.TrySetResult();
            Assert.True(await finalWriteTask.WaitAsync(TimeSpan.FromSeconds(10)));
            var readResult = await readTask.WaitAsync(TimeSpan.FromSeconds(10));
            Assert.Equal(DokanResult.Success, readResult.Status);
            Assert.Equal(readBuf.Length, readResult.BytesRead);
            Assert.Equal(firstChunk[..readBuf.Length], readBuf);
            Assert.Equal(DokanResult.Success, await timeTask.WaitAsync(TimeSpan.FromSeconds(10)));

            ops.Cleanup("\\stream-race.bin", streamInfo);
            ops.CloseFile("\\stream-race.bin", streamInfo);

            var committed = await inner.CurrentFileAsync("stream-race.bin");
            Assert.NotNull(committed);
            Assert.Equal(totalLen, committed!.PlaintextSize);
            Assert.True(Math.Abs((committed.ModifiedUtc.UtcDateTime - targetUtc).TotalSeconds) < 1.0,
                $"Expected timestamp {targetUtc:O}, got {committed.ModifiedUtc.UtcDateTime:O}");

            // 2. LookupEntryAsync hides dual-reserved oldPath while MoveFile(replace: true) on an uncommitted file is committing newPath.
            using (var seedTarget = new MemoryStream(Encoding.UTF8.GetBytes("old-target-content")))
                await inner.PutFileAsync("replace-dest.txt", seedTarget);
            ops.InvalidateAllDirectories();

            var srcInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\dual-src.tmp", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, srcInfo));
            var srcPayload = Encoding.UTF8.GetBytes("new-replaced-payload");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\dual-src.tmp", srcPayload, out _, 0, srcInfo));

            backend.ArmPutPause("replace-dest.txt");
            var replaceMoveTask = Task.Run(() => ops.MoveFile("\\dual-src.tmp", "\\replace-dest.txt", replace: true, srcInfo));
            await backend.PutEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // LookupEntryAsync via GetFileInformation / Open(ReadAttributes) must NOT expose dual-reserved oldPath as a ghost file.
            Assert.Equal(DokanResult.FileNotFound, ops.GetFileInformation("\\dual-src.tmp", out _, new FakeFileInfo()));
            Assert.Equal(DokanResult.FileNotFound, ops.CreateFile("\\dual-src.tmp", DokanFileAccess.ReadAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, new FakeFileInfo()));
            // But creating a new file at oldPath mid-commit is still blocked with SharingViolation.
            Assert.Equal(DokanResult.SharingViolation, ops.CreateFile("\\dual-src.tmp", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, new FakeFileInfo()));

            backend.ReleasePut.TrySetResult();
            Assert.Equal(DokanResult.Success, await replaceMoveTask.WaitAsync(TimeSpan.FromSeconds(5)));

            ops.Cleanup("\\replace-dest.txt", srcInfo);
            ops.CloseFile("\\replace-dest.txt", srcInfo);

            Assert.Null(await inner.CurrentFileAsync("dual-src.tmp"));
            using (var checkDest = new MemoryStream())
            {
                await inner.ReadFileAsync("replace-dest.txt", checkDest);
                Assert.Equal(srcPayload, checkDest.ToArray());
            }
        }
    }

    private sealed class BlockingFailingPreloadBackend(IVaultBackend inner) : IVaultBackend
    {
        public TaskCompletionSource PreloadEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePreload { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);

        public async Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default)
        {
            PreloadEntered.TrySetResult();
            await ReleasePreload.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            throw new IOException("simulated preload failure");
        }

        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken cancellationToken = default) => inner.ChangedDirectoriesAsync(cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task Failed_WriteFile_preload_releases_activeWrite_inside_session_gate_without_stripping_next_write_reservation()
    {
        var (inner, _) = CreateTestBackend();
        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("existing preload payload")))
            await inner.PutFileAsync("preload-race.txt", seed);

        var backend = new BlockingFailingPreloadBackend(inner);
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "PreloadGateRace", cts.Token);

            var handleInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\preload-race.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleInfo));

            // 1. Start WriteFile which enters session._gate, claims _activeWrites, and blocks in preload OpenReadAsync.
            var writeTask = Task.Run(() => ops.WriteFile("\\preload-race.txt", "PATCH"u8.ToArray(), out _, 0, handleInfo));
            await backend.PreloadEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            // 2. Queue SetEndOfFile(0) on the same handle so it waits on session._gate.
            var truncateTask = Task.Run(() => ops.SetEndOfFile("\\preload-race.txt", 0, handleInfo));
            await Task.Delay(50);

            // 3. Release preload to throw IOException; WriteFile must release _activeWrites BEFORE ExitGate so SetEndOfFile(0)'s reservation stays intact.
            backend.ReleasePreload.TrySetResult();

            var writeStatus = await writeTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.NotEqual(DokanResult.Success, writeStatus);
            Assert.Equal(DokanResult.Success, await truncateTask.WaitAsync(TimeSpan.FromSeconds(5)));

            // 4. Verify _activeWrites reservation from SetEndOfFile(0) is still held: a second writer handle gets SharingViolation.
            var secondInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.SharingViolation, ops.CreateFile("\\preload-race.txt", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, secondInfo));

            ops.Cleanup("\\preload-race.txt", handleInfo);
            ops.CloseFile("\\preload-race.txt", handleInfo);

            var finalEntry = await inner.CurrentFileAsync("preload-race.txt");
            Assert.NotNull(finalEntry);
            Assert.Equal(0, finalEntry!.PlaintextSize);
        }
    }

    [Fact]
    public void TrayApplication_bridge_mode_tracking_handles_live_Dokan_install_and_missing_simulation()
    {
        var prevSim = DokanUsbDriveProvider.SimulateDriverMissing;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevKind = MsixPackage.KindForTesting.Value;
        try
        {
            MsixPackage.KindForTesting.Value = PackageKind.None;
            DokanUsbDriveProvider.SimulateDriverMissing = false;

            var vault = new VaultProfile
            {
                Id = "bridge-mode-1", Name = "ModeVault", EncryptedFolder = "googledrive:bm1",
                ExplorerSync = true, SyncFolder = @"C:\Vaults\ModeVault", UsbDriveMount = true
            };
            var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault };

            // Running in Explorer mode (VirtualUsb = false) while Dokan is NOT installed -> keep running, keep SyncRoot.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
            Assert.False(TrayApplication.ShouldStopBridge(vault, runningVirtualUsb: false, wanted));
            Assert.False(TrayApplication.ShouldHideFormerSyncRoot(vault, runningVirtualUsb: false, wanted));
            Assert.True(TrayApplication.BridgeOwnsExplorerSyncRoot(vault, virtualUsb: false));

            // Dokan gets installed live -> running Explorer bridge MUST stop & hide its former SyncRoot,
            // while BridgeOwnsExplorerSyncRoot still reflects the old bridge's ownership until it drains.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            Assert.True(TrayApplication.ShouldStopBridge(vault, runningVirtualUsb: false, wanted));
            Assert.True(TrayApplication.ShouldHideFormerSyncRoot(vault, runningVirtualUsb: false, wanted));
            Assert.True(TrayApplication.BridgeOwnsExplorerSyncRoot(vault, virtualUsb: false));
            Assert.False(TrayApplication.BridgeOwnsExplorerSyncRoot(vault, virtualUsb: true));

            // Replacement bridge starts in VirtualUsb = true -> steady state.
            Assert.False(TrayApplication.ShouldStopBridge(vault, runningVirtualUsb: true, wanted));
            Assert.False(TrayApplication.ShouldHideFormerSyncRoot(vault, runningVirtualUsb: true, wanted));

            // SimulateDriverMissing turns on (without DriverInstalledForTesting override) -> VirtualUsb bridge MUST stop & switch back to Explorer.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            DokanUsbDriveProvider.SimulateDriverMissing = true;
            Assert.False(DokanUsbDriveProvider.IsDriverInstalled);
            Assert.True(TrayApplication.ShouldStopBridge(vault, runningVirtualUsb: true, wanted));
            Assert.False(TrayApplication.ShouldHideFormerSyncRoot(vault, runningVirtualUsb: true, wanted));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            DokanUsbDriveProvider.SimulateDriverMissing = prevSim;
            MsixPackage.KindForTesting.Value = prevKind;
        }
    }

    [Fact]
    public void SimulateDriverMissing_and_dev_no_dokan_and_General_toggle_are_dev_only_and_ignored_in_Store()
    {
        var prevDevEnv = Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE");
        var prevSim = DokanUsbDriveProvider.SimulateDriverMissing;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevKind = MsixPackage.KindForTesting.Value;
        var prevDevMode = VaultCatalog.IsDevModeForTesting.Value;
        var prevSettingsPath = AppSettings.PathForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        try
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            DokanUsbDriveProvider.SimulateDriverMissing = false;
            MsixPackage.KindForTesting.Value = PackageKind.None;
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", null);

            // 1. --dev-no-dokan is stripped in all builds and ignored under Store identity or StoreBuild.
            Assert.Equal(["gui"], Program.ApplyDevLaunchFlags(["gui", "--dev-no-dokan"], hasStoreIdentity: true, storeBuild: false));
            Assert.False(DokanUsbDriveProvider.SimulateDriverMissing);
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));

            Assert.Equal(["gui"], Program.ApplyDevLaunchFlags(["gui", "--dev-no-dokan"], hasStoreIdentity: false, storeBuild: true));
            Assert.False(DokanUsbDriveProvider.SimulateDriverMissing);
            Assert.Null(Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));

            // 2. Non-Store dev run activates SimulateDriverMissing and CRYPTDRIVE_DEV_MODE=1.
            var mountedChangedCount = 0;
            Action onChanged = () => mountedChangedCount++;
            DokanUsbDriveProvider.MountedDrivesChanged += onChanged;
            try
            {
                Assert.Equal(["gui"], Program.ApplyDevLaunchFlags(["gui", "--dev-no-dokan"], hasStoreIdentity: false, storeBuild: false));
                Assert.True(DokanUsbDriveProvider.SimulateDriverMissing);
                Assert.False(DokanUsbDriveProvider.IsDriverInstalled);
                Assert.Equal("1", Environment.GetEnvironmentVariable("CRYPTDRIVE_DEV_MODE"));
                Assert.Equal(1, mountedChangedCount);
            }
            finally
            {
                DokanUsbDriveProvider.MountedDrivesChanged -= onChanged;
            }

            // 3. Store package identity forces SimulateDriverMissing getter to false and ignores setter writes.
            MsixPackage.KindForTesting.Value = PackageKind.Store;
            Assert.False(DokanUsbDriveProvider.SimulateDriverMissing);
            DokanUsbDriveProvider.SimulateDriverMissing = false;
            MsixPackage.KindForTesting.Value = PackageKind.None;
            // Setter was ignored while HasStoreIdentity == true, so underlying dev flag is unchanged until cleared in non-Store mode.
            Assert.True(DokanUsbDriveProvider.SimulateDriverMissing);
            DokanUsbDriveProvider.SimulateDriverMissing = false;
            Assert.False(DokanUsbDriveProvider.SimulateDriverMissing);

            // 4. BuildGeneral shows SimulateMissingDokanToggle ONLY when IsDevMode == true.
            AppSettings.PathForTesting.Value = Path.Combine(_root, "dev-general-settings.json");
            new AppSettings().Save();
            StoreLicense.LicensedForTesting.Value = true;

            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);

                VaultCatalog.IsDevModeForTesting.Value = false;
                var prodWin = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var prodPage = prodWin.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    Assert.Null(FindByAutomationId<ToggleButton>(prodPage, "SimulateMissingDokanToggle"));
                }
                finally
                {
                    prodWin.AllowClose = true;
                    prodWin.Close();
                }

                VaultCatalog.IsDevModeForTesting.Value = true;
                var devWin = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                var settingsChangedCount = 0;
                devWin.SettingsChanged += () => settingsChangedCount++;
                try
                {
                    var devPage = devWin.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    var simToggle = FindByAutomationId<ToggleButton>(devPage, "SimulateMissingDokanToggle");
                    Assert.NotNull(simToggle);
                    Assert.False(simToggle!.IsChecked);

                    simToggle.IsChecked = true;
                    simToggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(DokanUsbDriveProvider.SimulateDriverMissing);
                    Assert.False(DokanUsbDriveProvider.IsDriverInstalled);
                    Assert.Equal(1, settingsChangedCount);

                    // After Refresh(), the toggle reflects the updated state.
                    var refreshedPage = devWin.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                    var refreshedToggle = FindByAutomationId<ToggleButton>(refreshedPage, "SimulateMissingDokanToggle");
                    Assert.NotNull(refreshedToggle);
                    Assert.True(refreshedToggle!.IsChecked);
                }
                finally
                {
                    devWin.AllowClose = true;
                    devWin.Close();
                }
            });
        }
        finally
        {
            Environment.SetEnvironmentVariable("CRYPTDRIVE_DEV_MODE", prevDevEnv);
            DokanUsbDriveProvider.SimulateDriverMissing = prevSim;
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            MsixPackage.KindForTesting.Value = prevKind;
            VaultCatalog.IsDevModeForTesting.Value = prevDevMode;
            AppSettings.PathForTesting.Value = prevSettingsPath;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
            Loc.SetForTesting(Loc.Source);
        }
    }

    private static string CollectText(DependencyObject root)
    {
        var sb = new StringBuilder();
        void Walk(DependencyObject node)
        {
            if (node is TextBlock tb && !string.IsNullOrEmpty(tb.Text)) sb.AppendLine(tb.Text);
            foreach (var child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
                Walk(child);
        }
        Walk(root);
        return sb.ToString();
    }

    private static Button? FindButtonByText(DependencyObject root, string text)
    {
        if (root is Button btn)
        {
            if (btn.Content is string s && s == text) return btn;
            if (btn.Content is DependencyObject d && CollectText(d).Contains(text)) return btn;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (FindButtonByText(child, text) is { } found) return found;
        }
        return null;
    }

    private static void WaitForDispatcherCondition(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (!condition() && DateTime.UtcNow < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
            if (!condition()) Thread.Sleep(15);
        }
        Assert.True(condition(), "Timed out waiting for async UI action on STA dispatcher.");
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string automationId) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == automationId) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (FindByAutomationId<T>(child, automationId) is { } found) return found;
        }
        return null;
    }

    private static void OnSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                test();
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "the STA test did not finish");
        failure?.Throw();
    }

    [Fact]
    public void DriverAvailabilityChanged_fires_on_live_transitions_and_DokanNet_notice_matches_upstream()
    {
        var driverEvents = 0;
        var mountEvents = 0;
        Action onDriver = () => Interlocked.Increment(ref driverEvents);
        Action onMount = () => Interlocked.Increment(ref mountEvents);
        DokanUsbDriveProvider.DriverAvailabilityChanged += onDriver;
        DokanUsbDriveProvider.MountedDrivesChanged += onMount;
        try
        {
            // Establish known baseline (false), then reset counters.
            DokanUsbDriveProvider.ObserveDriverAvailability(false);
            Interlocked.Exchange(ref driverEvents, 0);
            Interlocked.Exchange(ref mountEvents, 0);

            Assert.False(DokanUsbDriveProvider.ObserveDriverAvailability(false));
            Assert.Equal(0, Volatile.Read(ref driverEvents));
            Assert.Equal(0, Volatile.Read(ref mountEvents));

            Assert.True(DokanUsbDriveProvider.ObserveDriverAvailability(true));
            Assert.Equal(1, Volatile.Read(ref driverEvents));
            Assert.Equal(1, Volatile.Read(ref mountEvents));

            Assert.False(DokanUsbDriveProvider.ObserveDriverAvailability(true));
            Assert.Equal(1, Volatile.Read(ref driverEvents));

            Assert.True(DokanUsbDriveProvider.ObserveDriverAvailability(false));
            Assert.Equal(2, Volatile.Read(ref driverEvents));
            Assert.Equal(2, Volatile.Read(ref mountEvents));
        }
        finally
        {
            DokanUsbDriveProvider.DriverAvailabilityChanged -= onDriver;
            DokanUsbDriveProvider.MountedDrivesChanged -= onMount;
        }

        // Verify verbatim upstream DokanNet copyright holders in THIRD-PARTY-NOTICES.txt and OpenSourceDocument().
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        string? noticesPath = null;
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "THIRD-PARTY-NOTICES.txt");
            if (File.Exists(candidate)) { noticesPath = candidate; break; }
            dir = dir.Parent;
        }
        Assert.NotNull(noticesPath);
        var notices = File.ReadAllText(noticesPath!);
        Assert.Contains("Adrien J.", notices);
        Assert.Contains("Maxime C.", notices);
        Assert.Contains("Hiroki Asakawa", notices);
        Assert.Contains("Copyright (C) 2025 Dokan-dev", notices);

        OnSta(() =>
        {
            var doc = CryptDriveWindow.OpenSourceDocument();
            var allText = string.Join("\n", CollectTextBlocks(doc));
            Assert.Contains("Adrien J.", allText);
            Assert.Contains("Maxime C.", allText);
            Assert.Contains("Hiroki Asakawa", allText);
            Assert.Contains("Copyright (C) 2025 Dokan-dev", allText);
        });
    }

    private static IEnumerable<string> CollectTextBlocks(DependencyObject root)
    {
        if (root is TextBlock tb) yield return tb.Text;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            foreach (var text in CollectTextBlocks(child)) yield return text;
        }
    }

    [Fact]
    public void TryResolveMountedUsbFilePath_resolves_mounted_virtual_usb_file_and_rejects_unmounted_or_standard()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMounted = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        try
        {
            var usbVault = new VaultProfile
            {
                Id = "usb-open-1",
                Name = "UsbVault",
                EncryptedFolder = "googledrive:usb-open-1",
                DrivePath = "/My Drive/UsbVault",
                ExplorerSync = true,
                SyncFolder = @"C:\Vaults\UsbVault",
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };
            var standardVault = usbVault with { Id = "std-open-1", UsbDriveMount = false };

            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>
            {
                [usbVault.Id] = 'z',
                [standardVault.Id] = 'Y'
            };

            Assert.Equal(@"Z:\folder\video.mp4", VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, "folder/video.mp4"));
            Assert.Equal(@"Z:\folder\video.mp4", VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, "/folder/video.mp4"));
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, ""));
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, "../escape.mp4"));
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(standardVault, "folder/video.mp4"));
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(null, "folder/video.mp4"));

            // Unmounted vault returns null.
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>();
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, "folder/video.mp4"));

            // Missing driver returns null even if mounted map has an entry.
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [usbVault.Id] = 'Z' };
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbFilePath(usbVault, "folder/video.mp4"));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounted;
        }
    }

    // ---------------------------------------------------------------- Release Audit Regression Tests (A-01..A-08, B-1..B-2, C-1..C-8)

    private sealed class NullCurrentFileAfterPutBackend(IVaultBackend inner) : IVaultBackend
    {
        public bool ReturnNullCurrentFile { get; set; }
        public bool ReturnEmptyChildren { get; set; }
        public List<VaultEntry?> PutExpectedEntries { get; } = [];
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            ReturnEmptyChildren ? Task.FromResult<IReadOnlyList<VaultEntry>>([]) : inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) =>
            ReturnEmptyChildren ? Task.FromResult<IReadOnlyList<VaultEntry>>([]) : inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default)
        {
            PutExpectedEntries.Add(expected);
            await inner.PutVersionAsync(vaultPath, plaintext, expected, cancellationToken).ConfigureAwait(false);
            if (ReturnNullCurrentFile) inner.Index.Entries.Clear();
        }
        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            PutExpectedEntries.Add(expected);
            await inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, cancellationToken).ConfigureAwait(false);
            if (ReturnNullCurrentFile) inner.Index.Entries.Clear();
        }
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
            ReturnNullCurrentFile ? Task.FromResult<VaultEntry?>(null) : inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task A01_Streaming_FlushFileBuffers_commits_durably_propagates_errors_and_preserves_committed_size()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new FailOncePutBackend(inner) { FailCount = 0 };
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "StreamFlush", cts.Token);

            const int chunkSize = 1024 * 1024;
            const int totalLen = 17 * chunkSize;
            var chunk = new byte[chunkSize];
            RandomNumberGenerator.Fill(chunk);

            // 1a. Pre-sized >16 MiB stream reaching declaredEndOfFile commits durably during FlushFileBuffers (before Cleanup).
            var preInfo = new FakeFileInfo { PagingIo = true };
            var preOpenInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\presized-complete.bin", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, preOpenInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\presized-complete.bin", totalLen, preOpenInfo));
            preInfo.Context = preOpenInfo.Context;
            for (var i = 0; i < 17; i++)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\presized-complete.bin", chunk, out var w, (long)i * chunkSize, preInfo));
                Assert.Equal(chunkSize, w);
            }
            Assert.Null(await inner.CurrentFileAsync("presized-complete.bin"));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\presized-complete.bin", preOpenInfo));

            var committed = await inner.CurrentFileAsync("presized-complete.bin");
            Assert.NotNull(committed);
            Assert.Equal(totalLen, committed!.PlaintextSize);

            // Subsequent WriteFile on the same open handle must see the committed 17 MiB size (reject >16 MiB preload with NotImplemented, never overwrite as 0-byte).
            Assert.Equal(DokanResult.NotImplemented, ops.WriteFile("\\presized-complete.bin", new byte[16], out _, 0, preOpenInfo));
            ops.Cleanup("\\presized-complete.bin", preOpenInfo);
            ops.CloseFile("\\presized-complete.bin", preOpenInfo);

            var stillIntact = await inner.CurrentFileAsync("presized-complete.bin");
            Assert.NotNull(stillIntact);
            Assert.Equal(totalLen, stillIntact!.PlaintextSize);

            // 1b. Backend upload failure during pre-sized >16 MiB streaming FlushFileBuffers propagates synchronously.
            backend.FailCount = backend.PutCalls + 1;
            var failOpenInfo = new FakeFileInfo();
            var failPagingInfo = new FakeFileInfo { PagingIo = true };
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\stream-flush-fail.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, failOpenInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\stream-flush-fail.bin", totalLen, failOpenInfo));
            failPagingInfo.Context = failOpenInfo.Context;
            NtStatus writeErr = DokanResult.Success;
            for (var i = 0; i < 17; i++)
            {
                writeErr = ops.WriteFile("\\stream-flush-fail.bin", chunk, out _, (long)i * chunkSize, failPagingInfo);
                if (writeErr != DokanResult.Success) break;
            }
            var flushStatus = ops.FlushFileBuffers("\\stream-flush-fail.bin", failOpenInfo);
            Assert.True(writeErr != DokanResult.Success || flushStatus != DokanResult.Success);
            Assert.NotEqual(DokanResult.Success, flushStatus);
            ops.Cleanup("\\stream-flush-fail.bin", failOpenInfo);
            ops.CloseFile("\\stream-flush-fail.bin", failOpenInfo);
            Assert.Null(await inner.CurrentFileAsync("stream-flush-fail.bin"));

            // 2. Undeclared-EOF >16 MiB stream calling FlushFileBuffers at 17 MiB keeps the pipe open; writing 4 MiB more + Cleanup commits full 21 MiB intact.
            backend.FailCount = 0;
            var openEndedInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\open-ended.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, openEndedInfo));
            for (var i = 0; i < 17; i++)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\open-ended.bin", chunk, out var w, (long)i * chunkSize, openEndedInfo));
                Assert.Equal(chunkSize, w);
            }
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\open-ended.bin", openEndedInfo));
            Assert.Null(await inner.CurrentFileAsync("open-ended.bin"));

            for (var i = 17; i < 21; i++)
            {
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\open-ended.bin", chunk, out var w, (long)i * chunkSize, openEndedInfo));
                Assert.Equal(chunkSize, w);
            }
            ops.Cleanup("\\open-ended.bin", openEndedInfo);
            ops.CloseFile("\\open-ended.bin", openEndedInfo);

            var openEndedEntry = await inner.CurrentFileAsync("open-ended.bin");
            Assert.NotNull(openEndedEntry);
            Assert.Equal(21L * chunkSize, openEndedEntry!.PlaintextSize);

            // 3. <=16 MiB pre-sized RAM file (SetEndOfFile(8 MiB) + Write(1 MiB) + FlushFileBuffers) must NOT prematurely publish half-written zeroes.
            const int ramPreSizedLen = 8 * chunkSize;
            var smallPreInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ram-presized.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, smallPreInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\ram-presized.bin", ramPreSizedLen, smallPreInfo));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ram-presized.bin", chunk, out _, 0, smallPreInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ram-presized.bin", smallPreInfo));
            Assert.Null(await inner.CurrentFileAsync("ram-presized.bin"));

            for (var i = 1; i < 8; i++)
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\ram-presized.bin", chunk, out _, (long)i * chunkSize, smallPreInfo));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ram-presized.bin", smallPreInfo));
            var smallPreEntry = await inner.CurrentFileAsync("ram-presized.bin");
            Assert.NotNull(smallPreEntry);
            Assert.Equal(ramPreSizedLen, smallPreEntry!.PlaintextSize);
            ops.Cleanup("\\ram-presized.bin", smallPreInfo);
            ops.CloseFile("\\ram-presized.bin", smallPreInfo);
        }

        // 4. Confirmed VaultEntry recovery: even when Index.Entries is cleared *after* PUT and CurrentFileAsync returns null,
        // CommitSessionAsync recovers the newly committed entry via ListChildrenNowAsync so subsequent same-handle edits keep confirmed revision binding.
        var (innerFallback, _) = CreateTestBackend();
        var fallbackBackend = new NullCurrentFileAfterPutBackend(innerFallback);
        await using (fallbackBackend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("rev1")))
                await innerFallback.PutFileAsync("fallback.txt", seed);
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(fallbackBackend, "FallbackCommit", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\fallback.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));
            fallbackBackend.ReturnNullCurrentFile = true;

            var v2 = Encoding.UTF8.GetBytes("rev2-first");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\fallback.txt", v2, out _, 0, info));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\fallback.txt", info));

            var v3 = Encoding.UTF8.GetBytes("rev3-second-edit");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\fallback.txt", v3, out _, 0, info));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\fallback.txt", info));
            ops.Cleanup("\\fallback.txt", info);
            ops.CloseFile("\\fallback.txt", info);

            Assert.Equal(2, fallbackBackend.PutExpectedEntries.Count);
            Assert.NotNull(fallbackBackend.PutExpectedEntries[0]);
            Assert.NotNull(fallbackBackend.PutExpectedEntries[1]);
            Assert.Equal(v2.Length, fallbackBackend.PutExpectedEntries[1]!.PlaintextSize);

            using var verify = new MemoryStream();
            await innerFallback.ReadFileAsync("fallback.txt", verify);
            Assert.Equal(v3, verify.ToArray());
        }
    }

    [Fact]
    public async Task A02_SetEndOfFile_mid_stream_extension_rejected_synchronously_without_discarding_written_data()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "MidStreamEof", cts.Token);

            const int chunkSize = 1024 * 1024;
            const int writtenLen = 17 * chunkSize;
            var chunk = new byte[chunkSize];
            Array.Fill(chunk, (byte)0x5A);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\extend-midstream.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            for (var i = 0; i < 17; i++)
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\extend-midstream.bin", chunk, out _, (long)i * chunkSize, info));

            // Extending EOF beyond written high-water mark mid-stream must fail synchronously instead of silently discarding on Cleanup.
            Assert.Equal(DokanResult.NotImplemented, ops.SetEndOfFile("\\extend-midstream.bin", writtenLen + chunkSize, info));

            // Closing the handle commits the already-written 17 MiB intact.
            ops.Cleanup("\\extend-midstream.bin", info);
            ops.CloseFile("\\extend-midstream.bin", info);

            var entry = await backend.CurrentFileAsync("extend-midstream.bin");
            Assert.NotNull(entry);
            Assert.Equal(writtenLen, entry!.PlaintextSize);
        }
    }

    private sealed class BlockingUploadBackend(IVaultBackend inner) : IVaultBackend
    {
        public TaskCompletionSource PutEntered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ReleasePut { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken cancellationToken = default) => PutVersionAsync(vaultPath, plaintext, expected, null, cancellationToken);
        public async Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken cancellationToken = default)
        {
            PutEntered.TrySetResult();
            await ReleasePut.Task.ConfigureAwait(false);
        }
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, cancellationToken);
        public Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken cancellationToken = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, cancellationToken);
        public Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken cancellationToken = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) => inner.CopyAsync(sourcePath, destinationPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    public async Task A04_Concurrent_DrainAndDisposeAsync_callers_share_single_drain_task()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new BlockingUploadBackend(inner);
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            var ops = new VaultDokanOperations(backend, "SharedDrain", cts.Token);

            const int chunkSize = 1024 * 1024;
            var chunk = new byte[chunkSize];
            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\draining.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
            Assert.Equal(DokanResult.Success, ops.SetAllocationSize("\\draining.bin", 17L * chunkSize, info));
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\draining.bin", chunk, out _, 0, info));
            await backend.PutEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

            var drain1 = ops.DrainAndDisposeAsync();
            var drain2 = ops.DrainAndDisposeAsync();
            Assert.Same(drain1, drain2);
            await Task.Delay(50);
            Assert.False(drain1.IsCompleted);
            Assert.False(drain2.IsCompleted);

            backend.ReleasePut.TrySetResult();
            await Task.WhenAll(drain1, drain2).WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    [Fact]
    public async Task A06_Zero_byte_encrypted_file_read_authenticates_header_MAC()
    {
        var (backend, vaultDir) = CreateTestBackend();
        await using (backend)
        {
            using (var empty = new MemoryStream())
                await backend.PutFileAsync("empty.txt", empty);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "ZeroByteMac", cts.Token);

            // 1. Valid 0-byte encrypted file succeeds.
            var okInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty.txt", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, okInfo));
            var buf = new byte[16];
            Assert.Equal(DokanResult.Success, ops.ReadFile("\\empty.txt", buf, out var readOk, 0, okInfo));
            Assert.Equal(0, readOk);
            ops.Cleanup("\\empty.txt", okInfo);
            ops.CloseFile("\\empty.txt", okInfo);

            // 2. Corrupt the ciphertext header MAC of the 0-byte .c9r file on disk -> ReadFile must fail authentication.
            var c9rFiles = Directory.GetFiles(Path.Combine(vaultDir, "d"), "*.c9r", SearchOption.AllDirectories)
                .Where(f => !Path.GetFileName(f).Equals("dirid.c9r", StringComparison.OrdinalIgnoreCase)
                            && !Path.GetFileName(f).Equals("dir.c9r", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            var targetC9r = Assert.Single(c9rFiles);
            var cipherBytes = await File.ReadAllBytesAsync(targetC9r);
            Assert.Equal(CryptomatorFormat.HeaderSize, cipherBytes.Length);
            cipherBytes[^1] ^= 0xFF;
            await File.WriteAllBytesAsync(targetC9r, cipherBytes);
            ops.InvalidateAllDirectories();

            var badInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty.txt", DokanFileAccess.ReadData, FileShare.Read, FileMode.Open, FileOptions.None, FileAttributes.Normal, badInfo));
            var badStatus = ops.ReadFile("\\empty.txt", buf, out _, 0, badInfo);
            Assert.NotEqual(DokanResult.Success, badStatus);
            ops.Cleanup("\\empty.txt", badInfo);
            ops.CloseFile("\\empty.txt", badInfo);

            // 3. Round-2 A-06: Writable open (GenericRead | GenericWrite + FileMode.Open) on corrupted 0-byte .c9r must ALSO authenticate header MAC on ReadFile and WriteFile.
            var rwReadInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, rwReadInfo));
            var rwReadStatus = ops.ReadFile("\\empty.txt", buf, out _, 0, rwReadInfo);
            Assert.NotEqual(DokanResult.Success, rwReadStatus);
            ops.Cleanup("\\empty.txt", rwReadInfo);
            ops.CloseFile("\\empty.txt", rwReadInfo);

            var rwWriteInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\empty.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, rwWriteInfo));
            var rwWriteStatus = ops.WriteFile("\\empty.txt", new byte[] { 1, 2, 3 }, out _, 0, rwWriteInfo);
            Assert.NotEqual(DokanResult.Success, rwWriteStatus);
            ops.Cleanup("\\empty.txt", rwWriteInfo);
            ops.CloseFile("\\empty.txt", rwWriteInfo);
        }
    }

    [Fact]
    public void A07_MemoryStream_wiping_zeros_full_backing_array_capacity_even_after_SetLength_zero()
    {
        var backing = new byte[4096];
        Array.Fill(backing, (byte)0xAB);
        var ms = new MemoryStream(backing, 0, backing.Length, writable: true, publiclyVisible: true);
        ms.Write(new byte[] { 1, 2, 3, 4 });

        // Shrinking via SetMemoryStreamLengthZeroingTail zeros the discarded tail immediately.
        VaultDokanOperations.SetMemoryStreamLengthZeroingTail(ms, 2);
        Assert.Equal(2, ms.Length);
        Assert.True(backing.AsSpan(2).ToArray().All(static b => b == 0));

        // Even when Length == 0, ZeroAndDisposeMemoryStream wipes the entire Capacity slice.
        Array.Fill(backing, (byte)0xCD);
        ms.SetLength(0);
        VaultDokanOperations.ZeroAndDisposeMemoryStream(ms);
        Assert.True(backing.All(static b => b == 0));
    }

    [Fact]
    public void A08_Dokan_DllImportResolver_ignores_non_dokan_libraries()
    {
        Assert.Equal(IntPtr.Zero, DokanUsbDriveProvider.ResolveDokanNativeLibrary("kernel32.dll", typeof(Dokan).Assembly, null));
        Assert.Equal(IntPtr.Zero, DokanUsbDriveProvider.ResolveDokanNativeLibrary("other.dll", typeof(Dokan).Assembly, null));
    }

    [Fact]
    public async Task B1_LocalVaultStorage_SetModifiedTime_uses_handle_and_detects_version_conflict()
    {
        var dir = Path.Combine(_root, "b1-local");
        Directory.CreateDirectory(dir);
        using var storage = new LocalVaultStorage(dir);
        var rel = "sample.bin";
        await File.WriteAllBytesAsync(Path.Combine(dir, rel), Encoding.UTF8.GetBytes("hello-b1"));
        var initial = storage.Find(rel);
        Assert.NotNull(initial);

        var targetUtc = new DateTime(2025, 3, 4, 5, 6, 7, DateTimeKind.Utc);
        var applied = await storage.MutateAsync(
            StorageTarget.Of(rel, initial!),
            new StorageMutation.SetModifiedTime(targetUtc),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Applied, applied.Outcome);
        Assert.NotNull(applied.Entry);
        Assert.True(Math.Abs((applied.Entry!.ModifiedUtc - targetUtc).TotalSeconds) < 1.0);

        // Stale version must return Conflict without updating timestamp.
        var conflict = await storage.MutateAsync(
            StorageTarget.Of(rel, initial!) with { Version = "stale-version" },
            new StorageMutation.SetModifiedTime(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)),
            CancellationToken.None);
        Assert.Equal(MutationOutcome.Conflict, conflict.Outcome);
    }

    private sealed class MinimalDummyBackend : IVaultBackend
    {
        public int DeleteCalls { get; private set; }
        public VaultIndex Index { get; } = new();
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<VaultEntry>>([]);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) { DeleteCalls++; return Task.CompletedTask; }
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.FromResult<VaultEntry?>(null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task B2_IVaultBackend_default_implementations_fail_safely()
    {
        var dummy = new MinimalDummyBackend();
        IVaultBackend iface = dummy;

        // Default DeleteEmptyDirectoryAsync returns false and NEVER calls recursive DeleteAsync.
        Assert.False(await iface.DeleteEmptyDirectoryAsync("folder"));
        Assert.Equal(0, dummy.DeleteCalls);

        // Default version-bound OpenReadAsync throws NotSupportedException when expectedVersion is non-null.
        await Assert.ThrowsAsync<NotSupportedException>(() => iface.OpenReadAsync("file.txt", 10, expectedVersion: "rev-1"));
    }

    [Fact]
    public void C1_and_C3_UsbTransitionOnly_and_TryResolveMountedUsbPlaces_work_as_specified()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMounted = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        try
        {
            var vault = new VaultProfile
            {
                Id = "c1-v1",
                Name = "Vault",
                EncryptedFolder = "googledrive:c1-v1",
                DrivePath = "/My Drive/Vault",
                ExplorerSync = true,
                SyncFolder = @"C:\Vaults\C1",
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char> { [vault.Id] = 'Z' };

            var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault };
            Assert.True(TrayApplication.IsUsbTransitionOnly(vault, runningVirtualUsb: false, wanted));
            Assert.False(TrayApplication.IsUsbTransitionOnly(vault, runningVirtualUsb: true, wanted));
            Assert.False(TrayApplication.IsUsbTransitionOnly(vault, runningVirtualUsb: false, new Dictionary<string, VaultProfile> { [vault.Id] = vault with { Name = "Renamed" } }));

            var places = VaultExplorerWindow.TryResolveMountedUsbPlaces(vault, ["a.txt", "sub/b.pdf"]);
            Assert.NotNull(places);
            Assert.Equal([@"Z:\a.txt", @"Z:\sub\b.pdf"], places);
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbPlaces(vault, ["a.txt", "../escape.txt"]));
            Assert.Null(VaultExplorerWindow.TryResolveMountedUsbPlaces(vault, []));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounted;
        }
    }

    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "DocsCodeTruthInvariantTests", reason: "Reads repository license and script text directly outside Z5 static suite")]
    public void C5_C8_Legal_Privacy_DiagUrl_and_SyncScript_hardening_invariants()
    {
        Assert.EndsWith("&diag=1", CryptDriveWindow.LocalizedContactUrlWithDiagnostic, StringComparison.Ordinal);

        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "CryptDrive.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);

        var license = File.ReadAllText(Path.Combine(repo!.FullName, "LICENSE.txt"));
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(license, "DokanNet").Count);
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(license, "LTRData\\.Extensions").Count);
        Assert.Contains("軽過失に基づく損害賠償責任", license);
        Assert.Contains("SLIGHT NEGLIGENCE", license);

        var notices = File.ReadAllText(Path.Combine(repo.FullName, "THIRD-PARTY-NOTICES.txt"));
        Assert.Contains("LGPL / MIT", notices);
        Assert.DoesNotContain("LGPL-2.1 / MIT", notices);

        var documentsCs = File.ReadAllText(Path.Combine(repo.FullName, "src", "CryptDrive", "Upload", "CryptDriveWindow.Documents.cs"));
        Assert.Contains("LGPL / MIT", documentsCs);
        Assert.DoesNotContain("LGPL-2.1 / MIT", documentsCs);

        var hasPrivateSpecsDir = Directory.Exists(Path.Combine(repo.FullName, "specs"));
        if (hasPrivateSpecsDir)
        {
            var backendSpec = File.ReadAllText(Path.Combine(repo.FullName, "specs", "CRYPTDRIVE-BACKEND-SPEC.md"));
            Assert.Contains("LGPL / MIT", backendSpec);
            Assert.DoesNotContain("LGPL-2.1 / MIT", backendSpec);
        }

        var privacy = File.ReadAllText(Path.Combine(repo.FullName, "docs", "privacy.html"));
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(privacy, "CurrentSession").Count);
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(privacy, "Limited Use").Count);
        Assert.Equal(12, System.Text.RegularExpressions.Regex.Matches(privacy, "https://developers\\.google\\.com/terms/api-services-user-data-policy").Count);
        Assert.Contains("use and transfer to any other app", privacy);
        Assert.Contains("サンドボックス・バックグラウンド サービスからのアクセスを許可", privacy);
        Assert.DoesNotContain("他のセッション／管理者アプリからのアクセスを許可", privacy);

        if (hasPrivateSpecsDir)
        {
            var syncScript = File.ReadAllText(Path.Combine(repo.FullName, "specs", "tools", "Sync-PublicRepository.ps1"));
            Assert.Contains("binlog|dmp", syncScript);
            Assert.Contains("GetFolderPath('UserProfile')", syncScript);
            Assert.Contains("/(?:mnt/)?[A-Za-z]", syncScript);
        }

        var userProfileRegex = new System.Text.RegularExpressions.Regex(
            @"(?i)(?:[A-Za-z]:|/(?:mnt/)?[A-Za-z])(?:\\|/)+Users(?:\\|/)+testuser(?:\\|/)");
        Assert.Matches(userProfileRegex, @"C:\Users\testuser\secret.txt");
        Assert.Matches(userProfileRegex, @"C:\\Users\\testuser\\secret.txt");
        Assert.Matches(userProfileRegex, "C:/Users/testuser/secret.txt");
        Assert.Matches(userProfileRegex, "/c/Users/testuser/secret.txt");
        Assert.Matches(userProfileRegex, "/mnt/c/Users/testuser/secret.txt");
        Assert.DoesNotMatch(userProfileRegex, "Users/testuser/secret.txt");
    }

    // ---------------------------------------------------------------- Round-2 Convergence Regression Tests (A-03, D-1..D-5)

    [Fact]
    public async Task Round2_A03_Unconfirmed_bridge_teardown_retries_actionably_disposes_backend_and_allows_replacement()
    {
        var vault = new VaultProfile
        {
            Id = "r2-a03",
            Name = "RetryVault",
            EncryptedFolder = "googledrive:r2-a03",
            DrivePath = "/My Drive/RetryVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "r2-a03-sync"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        var stopAttempts = 0;
        var backendDisposed = false;
        Func<Task> retryTeardown = () =>
        {
            var attempt = Interlocked.Increment(ref stopAttempts);
            if (attempt < 2)
                throw new BridgeTeardownException("Transient unmount failure.");
            backendDisposed = true;
            return Task.CompletedTask;
        };

        var stopCts = new CancellationTokenSource();
        var faultedTask = Task.Run(async () =>
        {
            try { await Task.Delay(Timeout.Infinite, stopCts.Token); }
            catch (OperationCanceledException) { }
            try { await retryTeardown(); }
            catch (BridgeTeardownException bte)
            {
                throw new BridgeTeardownException(bte.Message, bte, retryTeardown);
            }
        });

        var running = new TrayApplication.Bridge(vault, virtualUsb: true, stopCts, faultedTask);
        var bridges = new Dictionary<string, TrayApplication.Bridge> { [vault.Id] = running };
        var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault with { UsbDriveMount = false } };

        // Attempt 1: teardown fails transiently -> blocks replacement, keeps running in bridges and backend alive.
        var unsettled1 = await TrayApplication.StopBridgesAsync([running], bridges, wanted, _ => { }, _ => Task.CompletedTask);
        Assert.Single(unsettled1);
        Assert.IsType<BridgeTeardownException>(unsettled1[0]);
        Assert.True(bridges.ContainsKey(vault.Id));
        Assert.NotNull(running.RetryTeardown);
        Assert.Equal(1, stopAttempts);
        Assert.False(backendDisposed);

        // Attempt 2: retries via RetryTeardown (not dead running.Task) -> disposes backend, removes bridge, allows replacement.
        var unsettled2 = await TrayApplication.StopBridgesAsync([running], bridges, wanted, _ => { }, _ => Task.CompletedTask);
        Assert.Empty(unsettled2);
        Assert.False(bridges.ContainsKey(vault.Id));
        Assert.Null(running.RetryTeardown);
        Assert.Equal(2, stopAttempts);
        Assert.True(backendDisposed);
    }

    [Fact]
    [LegacyArchiveVerification(TestAntiPattern.AP1_SourceTextCoupling, replacedBy: "ArchitectureInvariantTests", reason: "Reads Program.cs as raw text outside Z5 static suite")]
    public async Task Round2_D1_D5_Deferred_usb_bridge_auto_transitions_after_unsent_files_clear_with_single_authority()
    {
        var repo = new DirectoryInfo(AppContext.BaseDirectory);
        while (repo is not null && !File.Exists(Path.Combine(repo.FullName, "CryptDrive.slnx"))) repo = repo.Parent;
        Assert.NotNull(repo);
        var programCs = File.ReadAllText(Path.Combine(repo!.FullName, "src", "CryptDrive", "Program.cs"));
        var bridgeIdx = programCs.IndexOf("static async Task RunVaultBridgeAsync", StringComparison.Ordinal);
        Assert.True(bridgeIdx >= 0);
        var bridgeBody = programCs[bridgeIdx..programCs.IndexOf("static CryptDrive.Google.GoogleAccountSession? AccountSession", bridgeIdx, StringComparison.Ordinal)];
        Assert.DoesNotContain("HasUnsentFiles", bridgeBody);

        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        try
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d1-sync")).FullName;
            var unsentFile = Path.Combine(syncRoot, "unsent.txt");
            await File.WriteAllTextAsync(unsentFile, "waiting-for-upload");

            var vault = new VaultProfile
            {
                Id = "r2-d1",
                Name = "DeferredVault",
                EncryptedFolder = "googledrive:r2-d1",
                DrivePath = "/My Drive/DeferredVault",
                ExplorerSync = true,
                SyncFolder = syncRoot,
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };
            var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault };
            var bridges = new Dictionary<string, TrayApplication.Bridge>
            {
                [vault.Id] = new TrayApplication.Bridge(vault, virtualUsb: false, new CancellationTokenSource(), Task.CompletedTask)
            };

            var transitioned = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var hideCalls = 0;
            var reconcileCalls = 0;
            using var stopCts = new CancellationTokenSource();
            TrayApplication.DeferredUsbRetryScheduler? scheduler = null;

            async Task ReconcileAsync()
            {
                Interlocked.Increment(ref reconcileCalls);
                var stopping = bridges.Values.Where(b => TrayApplication.ShouldStopBridge(b.Vault, b.VirtualUsb, wanted)).ToList();
                stopping.RemoveAll(b => TrayApplication.IsUsbTransitionOnly(b.Vault, b.VirtualUsb, wanted)
                    && Directory.Exists(b.Vault.SyncFolder)
                    && CloudFilesProvider.HasUnsentFiles(b.Vault.SyncFolder, [], b.Vault.Id));
                await TrayApplication.StopBridgesAsync(stopping, bridges, wanted, _ => { }, _ =>
                {
                    Interlocked.Increment(ref hideCalls);
                    return Task.CompletedTask;
                });
                if (!bridges.ContainsKey(vault.Id))
                {
                    bridges[vault.Id] = new TrayApplication.Bridge(vault, virtualUsb: true, new CancellationTokenSource(), Task.CompletedTask);
                    transitioned.TrySetResult();
                }
                scheduler!.ScheduleIfNeeded();
            }

            scheduler = new TrayApplication.DeferredUsbRetryScheduler(
                () => TimeSpan.FromMilliseconds(25),
                () => TrayApplication.HasDeferredVirtualUsbBridge(bridges.Values),
                ReconcileAsync,
                stopCts.Token);

            // Initial reconcile sees unsent file -> stays deferred in Explorer Sync mode and schedules retry.
            await ReconcileAsync();
            Assert.False(bridges[vault.Id].VirtualUsb);
            Assert.True(TrayApplication.HasDeferredVirtualUsbBridge(bridges.Values));
            Assert.Equal(0, hideCalls);

            // Clear unsent file (simulating CloudFilesProvider upload completion) -> scheduler auto-transitions to VirtualUsb.
            File.Delete(unsentFile);
            await transitioned.Task.WaitAsync(TimeSpan.FromSeconds(5));

            Assert.True(bridges[vault.Id].VirtualUsb);
            Assert.False(TrayApplication.HasDeferredVirtualUsbBridge(bridges.Values));
            Assert.Equal(1, hideCalls);

            // Once transitioned, scheduler stops firing further retries.
            var countAfter = Volatile.Read(ref reconcileCalls);
            await Task.Delay(120);
            Assert.Equal(countAfter, Volatile.Read(ref reconcileCalls));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
        }
    }

    [Fact]
    public async Task Round2_D2_Vault_card_and_OpenInWindowsExplorer_stay_live_during_virtual_usb_deferral()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d2-sync")).FullName;
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "d2-vault"), "pw-d2").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "d2-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultDir));

        var vault = new VaultProfile
        {
            Id = "r2-d2",
            Name = "DeferCardVault",
            EncryptedFolder = location,
            DrivePath = "/My Drive/DeferCardVault",
            ExplorerSync = true,
            SyncFolder = syncRoot,
            UsbDriveMount = true,
            UsbDriveLetter = "Z",
            AccountEmail = "defer@example.com"
        };

        var settingsPath = Path.Combine(_root, "d2-settings.json");
        var prevSettings = AppSettings.PathForTesting.Value;
        var prevSignedIn = Google.GoogleAccount.SignedInForTesting.Value;
        var prevClient = Google.GoogleAuth.ClientFileForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMounts = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "defer@example.com";
        Google.GoogleAuth.ClientFileForTesting.Value = Path.Combine(_root, "no-d2-client.json");
        StoreLicense.LicensedForTesting.Value = true;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>();
        NativeUnlock.UnlockWithPassword(vault, "pw-d2", remember: false);

        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var provider = new CloudFilesProvider(syncRoot, backend)
            {
                VaultId = vault.Id,
                BaselineFile = Path.Combine(_root, "d2.sync"),
                SyncStateFlushDelay = TimeSpan.Zero
            };

            try
            {
                // During deferral (UsesVirtualUsb == true, usbLetter == null, Explorer provider connected):
                Assert.False(VaultExplorerWindow.UsesVirtualUsbForOpen(vault, hasExplorerProvider: true));
                // Once Explorer provider disconnects (or USB letter mounts):
                Assert.True(VaultExplorerWindow.UsesVirtualUsbForOpen(vault, hasExplorerProvider: false));

                OnSta(() =>
                {
                    Loc.SetForTesting(Loc.Source);
                    var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { ThemeMode = ThemeMode.Light };
                    try
                    {
                        Assert.False(window.EffectivelyUsesVirtualUsb(vault));
                        Assert.True(window.EffectivelyUsesVirtualUsb(vault, 'Z'));

                        // Vault card renders live Explorer Sync state & keeps both open buttons enabled (not stuck on "接続しています…").
                        var page = window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth);
                        var pageText = CollectText(page);
                        Assert.Contains("使用中（エクスプローラーの左側に「DeferCardVault」として表示しています）", pageText);
                        Assert.DoesNotContain("Google ドライブに接続しています…", pageText);
                        static IEnumerable<Button> CollectButtons(DependencyObject root)
                        {
                            if (root is Button btn) yield return btn;
                            foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
                                foreach (var nested in CollectButtons(child)) yield return nested;
                        }
                        var buttons = CollectButtons(page).ToList();
                        var openCryptDrive = buttons.Single(b => CollectText(b).Contains("CryptDriveで開く"));
                        var openExplorer = buttons.Single(b => CollectText(b).Contains("エクスプローラーで開く"));
                        Assert.True(openCryptDrive.IsEnabled);
                        Assert.True(openExplorer.IsEnabled);

                        var settingsWin = window.BuildVaultSettingsWindow(vault.Id);
                        Assert.NotNull(settingsWin);
                        var syncFolderText = FindByAutomationId<TextBlock>(settingsWin!, "VaultInfoSyncFolder");
                        Assert.NotNull(syncFolderText);
                        Assert.Equal(syncRoot, syncFolderText!.Text);
                        settingsWin.Close();
                    }
                    finally
                    {
                        window.AllowClose = true;
                        window.Close();
                    }
                });
            }
            finally
            {
                NativeUnlock.Forget(vault);
                AppSettings.PathForTesting.Value = prevSettings;
                Google.GoogleAccount.SignedInForTesting.Value = prevSignedIn;
                Google.GoogleAuth.ClientFileForTesting.Value = prevClient;
                StoreLicense.LicensedForTesting.Value = prevLicensed;
                DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
                DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounts;
            }
        }
    }

    [Fact]
    public async Task Round2_D3_Turning_UsbDriveMount_off_is_not_blocked_by_CloudFilesProvider_IsTransferring()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "d3-sync")).FullName;
        var lockedDoc = Path.Combine(syncRoot, "locked-retry.docx");
        await File.WriteAllTextAsync(lockedDoc, "locked-content");

        var vault = new VaultProfile
        {
            Id = "r2-d3",
            Name = "OffNotBlockedVault",
            EncryptedFolder = "googledrive:r2-d3",
            DrivePath = "/My Drive/OffNotBlockedVault",
            ExplorerSync = true,
            SyncFolder = syncRoot,
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        var settingsPath = Path.Combine(_root, "d3-settings.json");
        var prevSettings = AppSettings.PathForTesting.Value;
        AppSettings.PathForTesting.Value = settingsPath;
        new AppSettings { Vaults = [vault] }.Save();

        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            using var provider = new CloudFilesProvider(syncRoot, backend)
            {
                VaultId = vault.Id,
                BaselineFile = Path.Combine(_root, "d3.sync"),
                SyncStateFlushDelay = TimeSpan.Zero
            };
            try
            {
                using (new FileStream(lockedDoc, FileMode.Open, System.IO.FileAccess.ReadWrite, FileShare.Read))
                {
                    await provider.UploadWhenReadyAsync(lockedDoc);
                    Assert.True(provider.IsTransferring);

                    OnSta(() =>
                    {
                        Loc.SetForTesting(Loc.Source);
                        var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { AllowClose = true };
                        try
                        {
                            // Default check (remove/rename/USB-ON) still blocks while Explorer provider has retries.
                            var fullTask = window.TransferBlockAsync(vault, checkUnsentSyncFolder: true);
                            WaitForDispatcherCondition(() => fullTask.IsCompleted, TimeSpan.FromSeconds(5));
                            Assert.NotNull(fullTask.GetAwaiter().GetResult());

                            // Turning UsbDriveMount OFF (checkUnsentSyncFolder: false) is NEVER blocked by CloudFilesProvider.IsTransferring.
                            var offTask = window.TransferBlockAsync(vault, checkUnsentSyncFolder: false);
                            WaitForDispatcherCondition(() => offTask.IsCompleted, TimeSpan.FromSeconds(5));
                            Assert.Null(offTask.GetAwaiter().GetResult());
                        }
                        finally
                        {
                            window.Close();
                        }
                    });
                }
            }
            finally
            {
                AppSettings.PathForTesting.Value = prevSettings;
            }
        }
    }

    [Fact]
    public void Round2_D4_Usb_drag_out_sets_CF_HDROP_without_synchronous_ShellIdList()
    {
        OnSta(() =>
        {
            var data = new DataObject();
            string[] usbPlaces = [@"Z:\docs\alpha.txt", @"Z:\docs\beta.pdf"];
            VaultExplorerWindow.AddDragExplorerPlaces(data, usbPlaces, isVirtualUsb: true);

            Assert.True(data.GetDataPresent(DataFormats.FileDrop));
            var dropList = data.GetFileDropList();
            Assert.Equal(2, dropList.Count);
            Assert.Equal(@"Z:\docs\alpha.txt", dropList[0]);
            Assert.Equal(@"Z:\docs\beta.pdf", dropList[1]);
            Assert.False(data.GetDataPresent("Shell IDList Array"));
        });
    }

    // ---------------------------------------------------------------- Round-3 Convergence Regression Tests (Fixes 1..7)

    [Fact]
    public async Task Round3_Fix1_OutOfOrder_PreSized_Ram_Coalesces_And_MoveFileReplace_Allows_Small_ZeroExtension()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new FailOncePutBackend(inner) { FailCount = 0 };
        await using (backend)
        {
            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "Round3Fix1", cts.Token);

            // Scenario 1 (Astra R3-H1): SetEndOfFile(8 MiB) -> write [4..8 MiB) -> FlushFileBuffers does NOT commit partial ->
            // write [0..4 MiB) -> FlushFileBuffers commits full 8 MiB durably and propagates backend errors.
            const int halfLen = 4 * 1024 * 1024;
            const int fullLen = 8 * 1024 * 1024;
            var firstHalf = new byte[halfLen];
            var secondHalf = new byte[halfLen];
            RandomNumberGenerator.Fill(firstHalf);
            RandomNumberGenerator.Fill(secondHalf);

            var oooInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\ooo-8m.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, oooInfo));
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\ooo-8m.bin", fullLen, oooInfo));

            // Use PagingIo = true so WriteFile itself does not eager-commit, exercising FlushFileBuffers directly.
            oooInfo.PagingIo = true;
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ooo-8m.bin", secondHalf, out var written2, halfLen, oooInfo));
            Assert.Equal(halfLen, written2);
            oooInfo.PagingIo = false;

            // Only [4..8 MiB) written so far: FlushFileBuffers must NOT commit partial zero-filled [0..4 MiB).
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ooo-8m.bin", oooInfo));
            Assert.Null(await inner.CurrentFileAsync("ooo-8m.bin"));

            oooInfo.PagingIo = true;
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\ooo-8m.bin", firstHalf, out var written1, 0, oooInfo));
            Assert.Equal(halfLen, written1);
            oooInfo.PagingIo = false;

            // [0..4 MiB) coalesced with [4..8 MiB) -> [0..8 MiB): FlushFileBuffers must commit and propagate transient error.
            backend.FailCount = 1;
            Assert.NotEqual(DokanResult.Success, ops.FlushFileBuffers("\\ooo-8m.bin", oooInfo));
            Assert.Null(await inner.CurrentFileAsync("ooo-8m.bin"));

            // Retry FlushFileBuffers succeeds durably before Cleanup.
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\ooo-8m.bin", oooInfo));
            var committed = await inner.CurrentFileAsync("ooo-8m.bin");
            Assert.NotNull(committed);
            Assert.Equal(fullLen, committed!.PlaintextSize);

            ops.Cleanup("\\ooo-8m.bin", oooInfo);
            ops.CloseFile("\\ooo-8m.bin", oooInfo);

            using (var ms = new MemoryStream())
            {
                await inner.ReadFileAsync("ooo-8m.bin", ms);
                var actual = ms.ToArray();
                Assert.Equal(fullLen, actual.Length);
                Assert.True(actual.AsSpan(0, halfLen).SequenceEqual(firstHalf));
                Assert.True(actual.AsSpan(halfLen, halfLen).SequenceEqual(secondHalf));
            }

            // Scenario 2 (Opus L-2): intentional <= 16 MiB zero-extension followed by MoveFile(replace: true) succeeds.
            using (var oldSeed = new MemoryStream(Encoding.UTF8.GetBytes("old-target")))
                await inner.PutFileAsync("target.bin", oldSeed);

            var tmpInfo = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\tmp.bin", DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, tmpInfo));
            var header = new byte[100];
            RandomNumberGenerator.Fill(header);
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\tmp.bin", header, out var headerWritten, 0, tmpInfo));
            Assert.Equal(100, headerWritten);
            Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\tmp.bin", 4096, tmpInfo));

            Assert.Equal(DokanResult.Success, ops.MoveFile("\\tmp.bin", "\\target.bin", replace: true, tmpInfo));
            ops.Cleanup("\\target.bin", tmpInfo);
            ops.CloseFile("\\target.bin", tmpInfo);

            using (var ms = new MemoryStream())
            {
                await inner.ReadFileAsync("target.bin", ms);
                var replaced = ms.ToArray();
                Assert.Equal(4096, replaced.Length);
                Assert.True(replaced.AsSpan(0, 100).SequenceEqual(header));
                Assert.True(replaced.AsSpan(100).IndexOfAnyExcept((byte)0) < 0);
            }
        }
    }

    [Fact]
    public async Task Round3_Fix2_Fallback_Never_Passes_CreateOnly_And_Recovers_Revision_On_Next_Commit()
    {
        var (inner, _) = CreateTestBackend();
        var backend = new NullCurrentFileAfterPutBackend(inner);
        await using (backend)
        {
            using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("v1")))
                await inner.PutFileAsync("SubDir/item.txt", seed);

            using var cts = new CancellationTokenSource();
            using var ops = new VaultDokanOperations(backend, "Round3Fix2", cts.Token);

            var info = new FakeFileInfo();
            Assert.Equal(DokanResult.Success, ops.CreateFile("\\subdir\\item.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.None, FileMode.Open, FileOptions.None, FileAttributes.Normal, info));

            // Suppress Index + CurrentFileAsync + ListChildrenNowAsync during commit 1 to force RecordCommittedFallback.
            backend.ReturnNullCurrentFile = true;
            backend.ReturnEmptyChildren = true;
            var v2 = Encoding.UTF8.GetBytes("v2-fallback");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\subdir\\item.txt", v2, out _, 0, info));
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\subdir\\item.txt", info));

            // While metadata remains completely unavailable, commit 2 must NOT call PutVersionAsync with expected: null (createOnly);
            // it must fail cleanly with SharingViolation (StorageFileChangedException).
            var v3 = Encoding.UTF8.GetBytes("v3-recovered");
            Assert.Equal(DokanResult.Success, ops.WriteFile("\\subdir\\item.txt", v3, out _, 0, info));
            var countBefore = backend.PutExpectedEntries.Count;
            Assert.Equal(DokanResult.SharingViolation, ops.FlushFileBuffers("\\subdir\\item.txt", info));
            Assert.Equal(countBefore, backend.PutExpectedEntries.Count);

            // Once ListChildrenNowAsync works again, WriteSession recovers the real VaultEntry and commits with confirmed revision binding.
            backend.ReturnEmptyChildren = false;
            Assert.Equal(DokanResult.Success, ops.FlushFileBuffers("\\subdir\\item.txt", info));
            Assert.Equal(countBefore + 1, backend.PutExpectedEntries.Count);
            Assert.NotNull(backend.PutExpectedEntries[^1]);
            Assert.Equal(v2.Length, backend.PutExpectedEntries[^1]!.PlaintextSize);

            ops.Cleanup("\\subdir\\item.txt", info);
            ops.CloseFile("\\subdir\\item.txt", info);

            using var ms = new MemoryStream();
            await inner.ReadFileAsync("SubDir/item.txt", ms);
            Assert.Equal(v3, ms.ToArray());
        }
    }

    [Fact]
    public async Task Round3_Fix3_Retained_Failed_Teardown_Bridge_Is_Always_Reconciled_Even_When_Settings_Match()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        try
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            var vault = new VaultProfile
            {
                Id = "r3-fix3",
                Name = "RetainedBridgeVault",
                EncryptedFolder = "googledrive:r3-fix3",
                DrivePath = "/My Drive/RetainedBridgeVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(_root, "r3-fix3-sync"),
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };

            var retryCalled = false;
            using var stopCts = new CancellationTokenSource();
            var running = new TrayApplication.Bridge(vault, virtualUsb: true, stopCts, Task.CompletedTask)
            {
                RetryTeardown = () =>
                {
                    retryCalled = true;
                    return Task.CompletedTask;
                }
            };

            // wanted matches running.Vault and running.VirtualUsb identically, yet RetryTeardown is pending.
            var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault };
            Assert.False(TrayApplication.ShouldStopBridge(running.Vault, running.VirtualUsb, wanted));
            Assert.True(TrayApplication.ShouldStopBridge(running, wanted));

            // Also holds when Stop was already cancelled (even without RetryTeardown yet).
            using var canceledCts = new CancellationTokenSource();
            canceledCts.Cancel();
            var canceledBridge = new TrayApplication.Bridge(vault, virtualUsb: true, canceledCts, Task.CompletedTask);
            Assert.True(TrayApplication.ShouldStopBridge(canceledBridge, wanted));

            var bridges = new Dictionary<string, TrayApplication.Bridge> { [vault.Id] = running };
            var stopping = bridges.Values.Where(b => TrayApplication.ShouldStopBridge(b, wanted)).ToList();
            Assert.Single(stopping);

            var unsettled = await TrayApplication.StopBridgesAsync(stopping, bridges, wanted, _ => { }, _ => Task.CompletedTask);
            Assert.Empty(unsettled);
            Assert.True(retryCalled);
            Assert.False(bridges.ContainsKey(vault.Id));
            Assert.Null(running.RetryTeardown);
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
        }
    }

    [Fact]
    public async Task Round3_Fix4_CloudFilesProvider_StopBridgeAsync_Retries_Disconnect_While_Connected()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "r3-fix4-sync")).FullName;
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var disconnectCalls = 0;
            var failDisconnect = true;
            using var provider = new CloudFilesProvider(syncRoot, backend)
            {
                VaultId = "r3-fix4",
                BaselineFile = Path.Combine(_root, "r3-fix4.sync"),
                SyncStateFlushDelay = TimeSpan.Zero,
                KeptNoteDeadline = TimeSpan.FromSeconds(1),
                DisconnectRetryDelay = TimeSpan.Zero,
                DisconnectSyncRootForTesting = () =>
                {
                    Interlocked.Increment(ref disconnectCalls);
                    return failDisconnect ? unchecked((int)0x80070020) : 0;
                }
            };
            provider.Connected = true;

            // 1st StopBridgeAsync: all 60 disconnect attempts fail -> throws BridgeTeardownException and IsConnected remains true.
            await Assert.ThrowsAsync<BridgeTeardownException>(() => provider.StopBridgeAsync());
            Assert.True(provider.IsConnected);
            Assert.Equal(60, Volatile.Read(ref disconnectCalls));

            // 2nd StopBridgeAsync (RetryTeardown): must genuinely invoke disconnect again (not early-return on _disposed == 1).
            failDisconnect = false;
            await provider.StopBridgeAsync();
            Assert.False(provider.IsConnected);
            Assert.Equal(61, Volatile.Read(ref disconnectCalls));

            // 3rd StopBridgeAsync after confirmed disconnect is an idempotent no-op.
            await provider.StopBridgeAsync();
            Assert.Equal(61, Volatile.Read(ref disconnectCalls));
        }
    }

    [Fact]
    public async Task Round3_Fix5_ShouldDeferVirtualUsbTransitionAsync_Defers_While_Synced_File_Is_Open()
    {
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "r3-fix5-sync")).FullName;
        var syncedFile = Path.Combine(syncRoot, "synced.docx");
        await File.WriteAllTextAsync(syncedFile, "already-synced-content");

        var vault = new VaultProfile
        {
            Id = "r3-fix5",
            Name = "OpenFileDeferVault",
            EncryptedFolder = "googledrive:r3-fix5",
            DrivePath = "/My Drive/OpenFileDeferVault",
            ExplorerSync = true,
            SyncFolder = syncRoot,
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        try
        {
            // Mark synced.docx as kept-in-sync so HasUnsentFiles returns false and ONLY the open handle triggers deferral.
            LockedExplorerFolder.RecordKeptInSync(syncRoot, vault.Name, isInSync: _ => true, attributesOf: _ => FileAttributes.ReparsePoint, vaultId: vault.Id);
            Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vault.Id));
            Assert.False(await TrayApplication.ShouldDeferVirtualUsbTransitionAsync(vault, activeProvider: null));

            // Hold synced.docx open for writing -> must defer transition.
            using (new FileStream(syncedFile, FileMode.Open, System.IO.FileAccess.ReadWrite, FileShare.Read))
            {
                Assert.False(CloudFilesProvider.HasUnsentFiles(syncRoot, [], vault.Id));
                Assert.True(await TrayApplication.ShouldDeferVirtualUsbTransitionAsync(vault, activeProvider: null));
            }

            // Once closed -> deferral clears immediately.
            Assert.False(await TrayApplication.ShouldDeferVirtualUsbTransitionAsync(vault, activeProvider: null));
        }
        finally
        {
            LockedExplorerFolder.ForgetKeptInSync(syncRoot);
        }
    }

    [Fact]
    public void Round3_Fix7_RealPath_And_ExplorerFolderOf_Resolve_SyncFolder_During_Deferred_Explorer_Sync()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMounted = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        try
        {
            var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "r3-fix7-sync")).FullName;
            var subDir = Directory.CreateDirectory(Path.Combine(syncRoot, "docs")).FullName;
            var vault = new VaultProfile
            {
                Id = "r3-fix7",
                Name = "DeferredPathVault",
                EncryptedFolder = "googledrive:r3-fix7",
                DrivePath = "/My Drive/DeferredPathVault",
                ExplorerSync = true,
                SyncFolder = syncRoot,
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };

            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>();

            // Deferred Explorer Sync active (MountedLetterFor == null, hasActiveExplorerProvider == true):
            Assert.False(TrayApplication.EffectivelyUsesVirtualUsb(vault, hasActiveExplorerProvider: true));
            Assert.Equal(Path.Combine(syncRoot, "docs", "note.txt"), VaultExplorerWindow.RealPath(vault, "docs/note.txt", hasActiveExplorerProvider: true));
            var matched = VaultCatalog.ExplorerFolderOf([vault], Path.Combine(subDir, "note.txt"), id => id == vault.Id);
            Assert.NotNull(matched);
            Assert.Equal(vault.Id, matched!.Value.Vault.Id);
            Assert.Equal("docs/note.txt", matched.Value.Destination);

            var resolvedTyped = VaultExplorerWindow.ResolveTypedPath([vault], subDir, "", id => id == vault.Id);
            Assert.Equal(new ExplorerLocation(vault.Id, "docs"), resolvedTyped);

            var uploadJob = new TransferJob("upload", "docs", (_, _) => Task.CompletedTask, vaultId: vault.Id);
            var target = CryptDriveWindow.ExplorerTargetOf(uploadJob, [vault], id => id == vault.Id);
            Assert.Equal(new ExplorerTarget(syncRoot, "docs", false), target);

            // Once Explorer provider is gone (not deferred, waiting for USB mount):
            Assert.True(TrayApplication.EffectivelyUsesVirtualUsb(vault, hasActiveExplorerProvider: false));
            Assert.Equal(@"DeferredPathVault\docs\note.txt", VaultExplorerWindow.RealPath(vault, "docs/note.txt", hasActiveExplorerProvider: false));
            Assert.Null(VaultCatalog.ExplorerFolderOf([vault], Path.Combine(subDir, "note.txt"), _ => false));
            Assert.Null(CryptDriveWindow.ExplorerTargetOf(uploadJob, [vault], _ => false));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounted;
        }
    }

    // ---------------------------------------------------------------- Round-4 Convergence Regression Tests (Fixes 1..2)

    [Fact]
    public async Task Round4_Fix1_CloudFilesProvider_StopBridgeAsync_Treats_Permanent_32Bit_HResult_As_Disconnected_Immediately()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            uint[] permanentHResults = [0x80070006u, 0x80070490u, 0x80070186u];
            foreach (var hr in permanentHResults)
            {
                var syncRoot = Directory.CreateDirectory(Path.Combine(_root, $"r4-fix1-{hr:x8}")).FullName;
                var attempts = 0;
                using var provider = new CloudFilesProvider(syncRoot, backend)
                {
                    VaultId = $"r4-fix1-{hr:x8}",
                    BaselineFile = Path.Combine(_root, $"r4-fix1-{hr:x8}.sync"),
                    SyncStateFlushDelay = TimeSpan.Zero,
                    KeptNoteDeadline = TimeSpan.FromSeconds(1),
                    DisconnectRetryDelay = TimeSpan.Zero,
                    DisconnectSyncRootForTesting = () =>
                    {
                        Interlocked.Increment(ref attempts);
                        return unchecked((int)hr);
                    }
                };
                provider.Connected = true;

                await provider.StopBridgeAsync();
                Assert.Equal(1, Volatile.Read(ref attempts));
                Assert.False(provider.IsConnected);
            }
        }
    }

    [Fact]
    public async Task Round4_Fix2_SelfFaulted_Bridge_With_Uncancelled_Token_And_Null_RetryTeardown_Is_Selected_And_Settled()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        try
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            var vault = new VaultProfile
            {
                Id = "r4-fix2",
                Name = "SelfFaultedBridgeVault",
                EncryptedFolder = "googledrive:r4-fix2",
                DrivePath = "/My Drive/SelfFaultedBridgeVault",
                ExplorerSync = true,
                SyncFolder = Path.Combine(_root, "r4-fix2-sync"),
                UsbDriveMount = true,
                UsbDriveLetter = "Z"
            };

            var retryCalls = 0;
            Func<Task> retryDelegate = () =>
            {
                Interlocked.Increment(ref retryCalls);
                return Task.CompletedTask;
            };

            using var stopCts = new CancellationTokenSource();
            var faultedTask = Task.FromException(new BridgeTeardownException("fault", new IOException("busy"), retryDelegate));
            var bridge = new TrayApplication.Bridge(vault, virtualUsb: true, stopCts, faultedTask);
            var wanted = new Dictionary<string, VaultProfile> { [vault.Id] = vault };

            Assert.Null(bridge.RetryTeardown);
            Assert.False(bridge.Stop.IsCancellationRequested);
            Assert.False(TrayApplication.ShouldStopBridge(bridge.Vault, bridge.VirtualUsb, wanted));
            Assert.True(TrayApplication.ShouldStopBridge(bridge, wanted));
            Assert.True(TrayApplication.HasDeferredVirtualUsbBridge([bridge]));
            Assert.Same(retryDelegate, TrayApplication.ExtractFaultedRetryTeardown(bridge.Task));

            var bridges = new Dictionary<string, TrayApplication.Bridge> { [vault.Id] = bridge };
            var stopping = bridges.Values.Where(b => TrayApplication.ShouldStopBridge(b, wanted)).ToList();
            Assert.Single(stopping);

            var unsettled = await TrayApplication.StopBridgesAsync(stopping, bridges, wanted, _ => { }, _ => Task.CompletedTask);
            Assert.Empty(unsettled);
            Assert.Equal(1, Volatile.Read(ref retryCalls));
            Assert.False(bridges.ContainsKey(vault.Id));
            Assert.Null(bridge.RetryTeardown);
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
        }
    }

    // ---------------------------------------------------------------- Round-5 Convergence Regression Tests (Fix 1)

    [Fact]
    public async Task Round5_Fix1_Overlapping_Settle_And_Shutdown_Share_Single_InFlight_Retry_Task_And_Permit_Retry_After_Failure()
    {
        var vault = new VaultProfile
        {
            Id = "r5-fix1",
            Name = "SharedRetryVault",
            EncryptedFolder = "googledrive:r5-fix1",
            DrivePath = "/My Drive/SharedRetryVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "r5-fix1-sync"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z"
        };

        // 1. Overlapping SettleStoppingBridgeAsync and shutdown GetOrStartRetryAsync share one in-flight retry task (invocations == 1).
        var invocations = 0;
        var entered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> gatedRetry = async () =>
        {
            Interlocked.Increment(ref invocations);
            entered.TrySetResult(true);
            await release.Task.ConfigureAwait(false);
        };

        using var stopCts1 = new CancellationTokenSource();
        var faultedTask1 = Task.FromException(new BridgeTeardownException("fault", new IOException("busy"), gatedRetry));
        var bridge1 = new TrayApplication.Bridge(vault, virtualUsb: true, stopCts1, faultedTask1);
        bridge1.AdoptRetryIfMissing(TrayApplication.ExtractFaultedRetryTeardown(bridge1.Task));

        var settleTask = TrayApplication.SettleStoppingBridgeAsync(bridge1);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var concurrentShutdownTask = bridge1.GetOrStartRetryAsync();
        Assert.NotNull(concurrentShutdownTask);
        Assert.False(concurrentShutdownTask!.IsCompleted);
        Assert.Equal(1, Volatile.Read(ref invocations));

        release.TrySetResult(true);
        Assert.Null(await settleTask.WaitAsync(TimeSpan.FromSeconds(5)));
        await concurrentShutdownTask.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(1, Volatile.Read(ref invocations));
        Assert.Null(bridge1.RetryTeardown);

        // Post-settlement AdoptRetryIfMissing + GetOrStartRetryAsync must not re-invoke the already-settled retry.
        bridge1.AdoptRetryIfMissing(TrayApplication.ExtractFaultedRetryTeardown(bridge1.Task));
        var postSettledTask = bridge1.GetOrStartRetryAsync();
        Assert.NotNull(postSettledTask);
        Assert.True(postSettledTask!.IsCompletedSuccessfully);
        Assert.Equal(1, Volatile.Read(ref invocations));
        Assert.Null(bridge1.RetryTeardown);

        // 2. When the first shared retry attempt faults with BridgeTeardownException, a subsequent settle starts attempt 2 and succeeds.
        var invocations2 = 0;
        var failEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var failRelease = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Func<Task> secondAttemptRetry = () =>
        {
            Interlocked.Increment(ref invocations2);
            return Task.CompletedTask;
        };
        Func<Task> firstAttemptRetry = async () =>
        {
            Interlocked.Increment(ref invocations2);
            failEntered.TrySetResult(true);
            await failRelease.Task.ConfigureAwait(false);
            throw new BridgeTeardownException("still busy", new IOException("still busy"), secondAttemptRetry);
        };

        using var stopCts2 = new CancellationTokenSource();
        var bridge2 = new TrayApplication.Bridge(vault, virtualUsb: true, stopCts2, Task.CompletedTask)
        {
            RetryTeardown = firstAttemptRetry
        };

        var attempt1 = bridge2.GetOrStartRetryAsync();
        Assert.NotNull(attempt1);
        await failEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));

        var overlappingAttempt1 = bridge2.GetOrStartRetryAsync();
        Assert.Same(attempt1, overlappingAttempt1);
        Assert.Equal(1, Volatile.Read(ref invocations2));

        failRelease.TrySetResult(true);
        await Assert.ThrowsAsync<BridgeTeardownException>(() => attempt1!.WaitAsync(TimeSpan.FromSeconds(5)));
        await Assert.ThrowsAsync<BridgeTeardownException>(() => overlappingAttempt1!.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(1, Volatile.Read(ref invocations2));
        Assert.Same(secondAttemptRetry, bridge2.RetryTeardown);

        Assert.Null(await TrayApplication.SettleStoppingBridgeAsync(bridge2).WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, Volatile.Read(ref invocations2));
        Assert.Null(bridge2.RetryTeardown);
    }

    // ---------------------------------------------------------------- Live Coexistence & Dehydrated Cloud-Only Stub Regression Tests

    [Fact]
    public void HasUnsentFiles_skips_dehydrated_cloud_only_placeholders_even_without_in_sync_bit_but_flags_hydrated_and_plain_files()
    {
        const FileAttributes recallOnDataAccess = (FileAttributes)0x00400000;
        const FileAttributes dehydratedStubAttrs =
            FileAttributes.Archive | FileAttributes.SparseFile | FileAttributes.ReparsePoint | FileAttributes.Offline | recallOnDataAccess; // 0x403620
        const FileAttributes hydratedPlaceholderAttrs = FileAttributes.Archive | FileAttributes.ReparsePoint;

        // 1. Clean IN_SYNC dehydrated placeholder returns false (not unsent), while partially hydrated dirty
        // placeholders carrying RecallOnDataAccess|Offline with IN_SYNC cleared MUST be reported as unsent.
        var inSyncChecked = 0;
        Assert.False(CloudFilesProvider.IsUnsentReparseFile(dehydratedStubAttrs, linkTarget: null, () => { inSyncChecked++; return true; }));
        Assert.True(CloudFilesProvider.IsUnsentReparseFile(dehydratedStubAttrs, linkTarget: null, () => { inSyncChecked++; return false; }));
        Assert.True(CloudFilesProvider.IsUnsentReparseFile(FileAttributes.ReparsePoint | FileAttributes.Offline, linkTarget: null, () => { inSyncChecked++; return false; }));
        Assert.True(CloudFilesProvider.IsUnsentReparseFile(FileAttributes.ReparsePoint | recallOnDataAccess, linkTarget: null, () => { inSyncChecked++; return false; }));
        Assert.Equal(4, inSyncChecked);

        // 2. Symbolic links (linkTarget != null) are skipped without probing IN_SYNC.
        Assert.False(CloudFilesProvider.IsUnsentReparseFile(hydratedPlaceholderAttrs, linkTarget: @"C:\somewhere", () => { inSyncChecked++; return false; }));
        Assert.Equal(4, inSyncChecked);

        // 3. Hydrated placeholder (neither Offline nor RecallOnDataAccess) MUST check IsInSyncPlaceholder.
        Assert.True(CloudFilesProvider.IsUnsentReparseFile(hydratedPlaceholderAttrs, linkTarget: null, () => { inSyncChecked++; return false; }));
        Assert.Equal(5, inSyncChecked);
        Assert.False(CloudFilesProvider.IsUnsentReparseFile(hydratedPlaceholderAttrs, linkTarget: null, () => { inSyncChecked++; return true; }));
        Assert.Equal(6, inSyncChecked);

        // 4. Plain local file (no ReparsePoint), even if manually marked FileAttributes.Offline, is STILL flagged as unsent by HasUnsentFiles.
        var syncRoot = Directory.CreateDirectory(Path.Combine(_root, "plain-offline-check")).FullName;
        var plainOffline = Path.Combine(syncRoot, "local.txt");
        File.WriteAllText(plainOffline, "unsent local bytes");
        File.SetAttributes(plainOffline, FileAttributes.Archive | FileAttributes.Offline);
        try
        {
            Assert.True(CloudFilesProvider.HasUnsentFiles(syncRoot, []));
        }
        finally
        {
            File.SetAttributes(plainOffline, FileAttributes.Normal);
        }
    }

    [Fact]
    public void LocalCleanup_InSyncPlaceholder_accepts_in_sync_dehydrated_cloud_only_stub_and_guards_in_sync_and_hydration_on_delete()
    {
        const uint inSyncCloudReparseTag = 0x9000601Au; // IO_REPARSE_TAG_CLOUD_6 (IN_SYNC | PARTIAL)
        const uint outOfSyncCloudReparseTag = 0x9000001Au; // IO_REPARSE_TAG_CLOUD (PARTIAL | PARTIALLY_ON_DISK, IN_SYNC cleared)
        const uint dehydratedAttrs = 0x00403620u; // Archive | SparseFile | ReparsePoint | Offline | RecallOnDataAccess
        const uint hydratedOutOfSyncAttrs = 0x00000420u; // Archive | ReparsePoint (no Offline/Recall, no IN_SYNC)
        const uint plainOfflineAttrs = 0x00001020u; // Archive | Offline (no cloud reparse tag)

        var dir = Directory.CreateDirectory(Path.Combine(_root, "cleanup-cloud-stub")).FullName;
        var stubPath = Path.Combine(dir, "stub.bin");
        File.WriteAllBytes(stubPath, []);
        var hydratedBeforeDeletePath = Path.Combine(dir, "hydrated-race.bin");
        File.WriteAllBytes(hydratedBeforeDeletePath, []);
        var partialDirtyPath = Path.Combine(dir, "partial-dirty.bin");
        File.WriteAllBytes(partialDirtyPath, Encoding.UTF8.GetBytes("partially hydrated edit"));
        var hydratedOutOfSyncPath = Path.Combine(dir, "hydrated-dirty.bin");
        File.WriteAllBytes(hydratedOutOfSyncPath, Encoding.UTF8.GetBytes("edited locally"));
        var plainOfflinePath = Path.Combine(dir, "plain-offline.bin");
        File.WriteAllBytes(plainOfflinePath, Encoding.UTF8.GetBytes("plain local"));

        var prevAttrOverride = FileHandles.AttributeTagExForTesting.Value;
        try
        {
            // 1. IN_SYNC dehydrated cloud-only stub -> produces CloudOnly receipt and RemoveVerified deletes it.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, dehydratedAttrs, inSyncCloudReparseTag);
            var stubReceipt = LocalCleanup.Verified.InSyncPlaceholder(stubPath);
            Assert.NotNull(stubReceipt);
            Assert.True(stubReceipt!.CloudOnly);
            Assert.Null(stubReceipt.Sha256);
            Assert.Equal(LocalCleanup.CleanupResult.Removed, LocalCleanup.RemoveVerified(stubReceipt));
            Assert.False(File.Exists(stubPath));

            // 2. If a cloud-only stub becomes hydrated between receipt creation and RemoveVerified, Matches() MUST reject deletion.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, dehydratedAttrs, inSyncCloudReparseTag);
            var raceReceipt = LocalCleanup.Verified.InSyncPlaceholder(hydratedBeforeDeletePath);
            Assert.NotNull(raceReceipt);
            Assert.True(raceReceipt!.CloudOnly);

            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, hydratedOutOfSyncAttrs, outOfSyncCloudReparseTag);
            Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(raceReceipt));
            Assert.True(File.Exists(hydratedBeforeDeletePath));

            // 3. Partially hydrated / out-of-sync placeholder without IN_SYNC bit -> InSyncPlaceholder MUST reject (M3-B01).
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, dehydratedAttrs, outOfSyncCloudReparseTag);
            Assert.Null(LocalCleanup.Verified.InSyncPlaceholder(partialDirtyPath));

            // 4. Hydrated placeholder without IN_SYNC bit -> InSyncPlaceholder MUST still return null.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, hydratedOutOfSyncAttrs, outOfSyncCloudReparseTag);
            Assert.Null(LocalCleanup.Verified.InSyncPlaceholder(hydratedOutOfSyncPath));

            // 5. Plain file with Offline attribute (no cloud tag) -> InSyncPlaceholder MUST return null.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, plainOfflineAttrs, 0u);
            Assert.Null(LocalCleanup.Verified.InSyncPlaceholder(plainOfflinePath));
        }
        finally
        {
            FileHandles.AttributeTagExForTesting.Value = prevAttrOverride;
        }
    }

    [Fact]
    public void DokanUsbDriveProvider_QueryDosDevice_detects_occupied_letters_including_insufficient_buffer()
    {
        // Real OS check: C: always has a kernel DOS device mapping on Windows.
        Assert.True(DokanUsbDriveProvider.IsDosDeviceOccupied('C'));

        // ERROR_INSUFFICIENT_BUFFER (122) with length 0 still counts as occupied; ERROR_FILE_NOT_FOUND (2) is free.
        Assert.True(DokanUsbDriveProvider.IsDosDeviceOccupiedResult(24u, 0));
        Assert.True(DokanUsbDriveProvider.IsDosDeviceOccupiedResult(0u, 122));
        Assert.False(DokanUsbDriveProvider.IsDosDeviceOccupiedResult(0u, 2));

        // When QueryDosDevice reports a letter occupied (e.g. PlainDrive / other-session Dokan / subst / empty card reader),
        // PickFreeDriveLetter(null) must skip it and pick the next free letter.
        var baselineFirstFree = DokanUsbDriveProvider.PickFreeDriveLetter(null);
        var prevProbe = DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value;
        try
        {
            DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value = c => c == baselineFirstFree;
            var picked = DokanUsbDriveProvider.PickFreeDriveLetter(null);
            Assert.NotEqual(baselineFirstFree, picked);
            Assert.NotEqual(baselineFirstFree, DokanUsbDriveProvider.PickFreeDriveLetter(baselineFirstFree.ToString()));
        }
        finally
        {
            DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value = prevProbe;
        }
    }

    [Fact]
    public async Task DokanUsbDriveProvider_Start_registers_icon_after_mount_retries_next_letter_on_contention_and_never_clobbers_other_app_icon()
    {
        var (backend, _) = CreateTestBackend();
        await using (backend)
        {
            var testRegBase = $@"Software\CryptDriveTests\Coexist-{Guid.NewGuid():N}";
            var prevRegBase = DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value;
            var prevSkipReg = DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value;
            var prevMount = DokanUsbDriveProvider.MountDriveForTesting.Value;
            DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = testRegBase;
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = false;

            try
            {
                // Pre-populate the first free letter with a simulated PlainDrive icon key (PlainDriveManaged = 1).
                var contendedLetter = DokanUsbDriveProvider.PickFreeDriveLetter(null);
                const string plainDriveIcon = @"C:\Program Files\PlainDrive\PlainDrive.ico,0";
                using (var pdKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\{contendedLetter}"))
                {
                    pdKey.SetValue("PlainDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                    using var pdIcon = pdKey.CreateSubKey("DefaultIcon");
                    pdIcon.SetValue("", plainDriveIcon, Microsoft.Win32.RegistryValueKind.String);
                }

                // 1. Contention on first free letter -> retries next letter, registers icon ONLY AFTER mount succeeds,
                // and leaves PlainDrive's key on the contended letter 100% untouched.
                var attempts = new List<char>();
                var iconExistedDuringSuccessfulMount = true;
                DokanUsbDriveProvider.MountDriveForTesting.Value = letter =>
                {
                    attempts.Add(letter);
                    if (letter == contendedLetter)
                        return DokanStatus.MountError;
                    using var checkDuringBuild = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{letter}");
                    iconExistedDuringSuccessfulMount = checkDuringBuild is not null;
                    return DokanStatus.Success;
                };

                using (var provider = new DokanUsbDriveProvider(backend, "coexist-retry-1", "CoexistVault", contendedLetter.ToString()))
                {
                    provider.Start();
                    try
                    {
                        Assert.Equal(2, attempts.Count);
                        Assert.Equal(contendedLetter, attempts[0]);
                        var mountedLetter = attempts[1];
                        Assert.NotEqual(contendedLetter, mountedLetter);
                        Assert.Equal(mountedLetter, provider.MountedLetter);
                        Assert.False(iconExistedDuringSuccessfulMount);

                        // PlainDrive's icon on contendedLetter was NEVER overwritten or removed.
                        using (var pdAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{contendedLetter}"))
                        {
                            Assert.NotNull(pdAfter);
                            Assert.Equal(1, pdAfter!.GetValue("PlainDriveManaged"));
                            Assert.Null(pdAfter.GetValue("CryptDriveManaged"));
                            using var pdIconAfter = pdAfter.OpenSubKey("DefaultIcon");
                            Assert.Equal(plainDriveIcon, pdIconAfter?.GetValue(""));
                        }

                        // CryptDrive's icon IS registered on the actually mounted letter.
                        using (var cdAfter = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{mountedLetter}"))
                        {
                            Assert.NotNull(cdAfter);
                            Assert.Equal(1, cdAfter!.GetValue("CryptDriveManaged"));
                        }
                    }
                    finally
                    {
                        await provider.StopAsync();
                    }

                    // After StopAsync, CryptDrive's letter icon is removed while PlainDrive's contended letter remains intact.
                    using (var cdRemoved = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{attempts[1]}"))
                        Assert.Null(cdRemoved);
                    using (var pdStillThere = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{contendedLetter}"))
                    {
                        Assert.NotNull(pdStillThere);
                        Assert.Equal(1, pdStillThere!.GetValue("PlainDriveManaged"));
                    }
                }

                // 2. Non-contention status (DriverInstallError / VersionError / Error) must NOT retry across all letters and must NOT clobber PlainDrive's key.
                //    DokanStatus.StartError IS retryable because real Dokany v2.3.1.1000 returns DOKAN_START_FAILED on simultaneous Z: mount collision.
                Assert.False(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.DriverInstallError));
                Assert.False(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.VersionError));
                Assert.True(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.StartError));
                Assert.False(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.Error));
                Assert.True(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.MountError));
                Assert.True(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.DriveLetterError));
                Assert.True(DokanUsbDriveProvider.IsRetryableMountStatus(DokanStatus.MountPointError));
                foreach (var fatalStatus in new[] { DokanStatus.DriverInstallError, DokanStatus.VersionError })
                {
                    var fatalAttempts = 0;
                    DokanUsbDriveProvider.MountDriveForTesting.Value = _ =>
                    {
                        fatalAttempts++;
                        return fatalStatus;
                    };
                    using var fatalProvider = new DokanUsbDriveProvider(backend, $"coexist-fatal-{fatalStatus}", "CoexistFatal", contendedLetter.ToString());
                    Assert.Throws<IOException>(() => fatalProvider.Start());
                    Assert.Equal(1, fatalAttempts);
                    Assert.Null(fatalProvider.MountedLetter);
                }

                // 3. When every remaining free letter hits MountError contention, Start exhausts all free letters and throws IOException cleanly.
                var exhaustedAttempts = new List<char>();
                DokanUsbDriveProvider.MountDriveForTesting.Value = letter =>
                {
                    exhaustedAttempts.Add(letter);
                    return DokanStatus.MountError;
                };
                using (var exhaustedProvider = new DokanUsbDriveProvider(backend, "coexist-exhausted-3", "CoexistExhausted"))
                {
                    Assert.Throws<IOException>(() => exhaustedProvider.Start());
                    Assert.NotEmpty(exhaustedAttempts);
                    Assert.Equal(exhaustedAttempts.Count, exhaustedAttempts.Distinct().Count());
                    Assert.Null(exhaustedProvider.MountedLetter);
                }

                // PlainDrive's key on contendedLetter survived all three scenarios untouched.
                using (var pdFinal = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\{contendedLetter}"))
                {
                    Assert.NotNull(pdFinal);
                    Assert.Equal(1, pdFinal!.GetValue("PlainDriveManaged"));
                    Assert.Null(pdFinal.GetValue("CryptDriveManaged"));
                }
            }
            finally
            {
                DokanUsbDriveProvider.MountDriveForTesting.Value = prevMount;
                DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = prevSkipReg;
                DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = prevRegBase;
                Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRegBase, throwOnMissingSubKey: false);
            }
        }
    }

    // ---------------------------------------------------------------- Wide-Angle OS-Boundary Regression Tests

    [Fact]
    public void LocalCleanup_CloudOnly_never_requests_GenericRead_on_Read_or_RemoveVerified_and_guards_hydration_TOCTOU()
    {
        const uint cloudReparseTag = 0x9000601Au; // IO_REPARSE_TAG_CLOUD_6 (IN_SYNC | PARTIAL)
        const uint dehydratedStubAttrs = 0x00403620u; // Archive | SparseFile | ReparsePoint | Offline | RecallOnDataAccess
        const uint hydratedPlainAttrs = 0x00000020u; // Archive (hydrated, no Offline/Recall)
        const uint foreignReparseTag = 0xA000000Cu; // IO_REPARSE_TAG_SYMLINK

        var dir = Directory.CreateDirectory(Path.Combine(_root, "cleanup-no-generic-read")).FullName;
        var stubPath = Path.Combine(dir, "stub.bin");
        var hydratedDeniedPath = Path.Combine(dir, "hydrated-denied.bin");
        var toctouCloudPath = Path.Combine(dir, "toctou-cloud.bin");
        var toctouForeignPath = Path.Combine(dir, "toctou-foreign.bin");
        File.WriteAllBytes(stubPath, []);
        File.WriteAllBytes(hydratedDeniedPath, Encoding.UTF8.GetBytes("local bytes"));
        File.WriteAllBytes(toctouCloudPath, Encoding.UTF8.GetBytes("hydrated then dehydrated"));
        File.WriteAllBytes(toctouForeignPath, Encoding.UTF8.GetBytes("hydrated then foreign"));

        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var denyReadData = new System.Security.AccessControl.FileSystemAccessRule(
            currentUser,
            System.Security.AccessControl.FileSystemRights.ReadData,
            System.Security.AccessControl.AccessControlType.Deny);

        static void SetRule(string path, System.Security.AccessControl.FileSystemAccessRule rule, bool add)
        {
            if (!File.Exists(path)) return;
            var info = new FileInfo(path);
            var acl = info.GetAccessControl();
            if (add) acl.AddAccessRule(rule);
            else acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }

        var prevAttrOverride = FileHandles.AttributeTagExForTesting.Value;
        SetRule(stubPath, denyReadData, add: true);
        SetRule(hydratedDeniedPath, denyReadData, add: true);
        try
        {
            // Sanity check: OS strictly rejects GenericRead (FILE_READ_DATA) on stubPath, while ReadAttributes succeeds.
            Assert.Throws<UnauthorizedAccessException>(() => FileHandles.Open(stubPath, FileHandles.GenericRead, FileShare.Read));
            using (var probeOnly = FileHandles.Open(stubPath, FileHandles.ReadAttributes, FileShare.Read))
                Assert.False(probeOnly.IsInvalid);

            // 1. CloudOnly stub: Verified.InSync, Verified.InSyncPlaceholder, and RemoveVerified all succeed without GenericRead.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, dehydratedStubAttrs, cloudReparseTag);
            var inSyncReceipt = LocalCleanup.Verified.InSync(stubPath);
            Assert.NotNull(inSyncReceipt);
            Assert.True(inSyncReceipt!.CloudOnly);
            Assert.Null(inSyncReceipt.Sha256);

            var placeholderReceipt = LocalCleanup.Verified.InSyncPlaceholder(stubPath);
            Assert.NotNull(placeholderReceipt);
            Assert.True(placeholderReceipt!.CloudOnly);
            Assert.Null(placeholderReceipt.Sha256);

            Assert.Equal(LocalCleanup.CleanupResult.Removed, LocalCleanup.RemoveVerified(placeholderReceipt));
            Assert.False(File.Exists(stubPath));

            // 2. Hydrated file with ReadData denied still requires GenericRead -> Verified.InSync returns null.
            FileHandles.AttributeTagExForTesting.Value = _ => (true, 0, hydratedPlainAttrs, 0u);
            Assert.Null(LocalCleanup.Verified.InSync(hydratedDeniedPath));

            // 3. TOCTOU guard: file appears hydrated on ReadAttributes probe, then turns cloud-only or foreign-reparse on GenericRead handle -> returns null.
            var calls = 0;
            FileHandles.AttributeTagExForTesting.Value = _ =>
                ++calls == 1 ? (true, 0, hydratedPlainAttrs, 0u) : (true, 0, dehydratedStubAttrs, cloudReparseTag);
            Assert.Null(LocalCleanup.Verified.InSync(toctouCloudPath));
            Assert.Equal(2, calls);

            calls = 0;
            FileHandles.AttributeTagExForTesting.Value = _ =>
                ++calls == 1 ? (true, 0, hydratedPlainAttrs, 0u) : (true, 0, hydratedPlainAttrs | FileHandles.AttributeReparsePoint, foreignReparseTag);
            Assert.Null(LocalCleanup.Verified.InSync(toctouForeignPath));
            Assert.Equal(2, calls);
        }
        finally
        {
            FileHandles.AttributeTagExForTesting.Value = prevAttrOverride;
            SetRule(stubPath, denyReadData, add: false);
            SetRule(hydratedDeniedPath, denyReadData, add: false);
        }
    }

    [Fact]
    public async Task UsbModeCleanup_preserves_KeptInSync_and_SyncState_when_SyncFolder_still_exists_and_forgets_when_removed()
    {
        var vaultDir = Path.Combine(_root, "usb-cleanup-vault");
        CryptomatorVaultCreator.Create(vaultDir, "password");
        var location = VaultStorage.GoogleDrivePrefix + "usb-cleanup-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultDir));

        var syncFolderKept = Directory.CreateDirectory(Path.Combine(_root, "explorer", "KeptFolder")).FullName;
        var syncFolderRemoved = Directory.CreateDirectory(Path.Combine(_root, "explorer", "RemovedFolder")).FullName;
        var keptFilePath = Path.Combine(syncFolderKept, "synced.txt");
        var removedFilePath = Path.Combine(syncFolderRemoved, "synced.txt");
        var payload = Encoding.UTF8.GetBytes("in-sync-payload");
        var shaHex = Convert.ToHexString(SHA256.HashData(payload));
        File.WriteAllBytes(keptFilePath, payload);
        File.WriteAllBytes(removedFilePath, payload);

        var vaultKept = new VaultProfile
        {
            Id = "usb-cleanup-kept",
            Name = "KeptVault",
            EncryptedFolder = location,
            DrivePath = "/My Drive/CryptDrive/KeptVault",
            ExplorerSync = true,
            SyncFolder = syncFolderKept,
            UsbDriveMount = false
        };
        var vaultRemoved = new VaultProfile
        {
            Id = "usb-cleanup-removed",
            Name = "RemovedVault",
            EncryptedFolder = location,
            DrivePath = "/My Drive/CryptDrive/RemovedVault",
            ExplorerSync = true,
            SyncFolder = syncFolderRemoved,
            UsbDriveMount = false
        };

        var prevMarkFolder = LockedExplorerFolder.MarkFolderForTesting;
        var prevSyncStateFolder = SyncState.Folder;
        var markDir = Directory.CreateDirectory(Path.Combine(_root, "marks")).FullName;
        var syncStateDir = Directory.CreateDirectory(Path.Combine(_root, "sync-state")).FullName;

        var currentUser = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var denyDelete = new System.Security.AccessControl.FileSystemAccessRule(
            currentUser,
            System.Security.AccessControl.FileSystemRights.Delete,
            System.Security.AccessControl.AccessControlType.Deny);
        var denyDeleteChild = new System.Security.AccessControl.FileSystemAccessRule(
            currentUser,
            System.Security.AccessControl.FileSystemRights.DeleteSubdirectoriesAndFiles,
            System.Security.AccessControl.AccessControlType.Deny);

        static void SetFileRule(string path, System.Security.AccessControl.FileSystemAccessRule rule, bool add)
        {
            if (!File.Exists(path)) return;
            var info = new FileInfo(path);
            var acl = info.GetAccessControl();
            if (add) acl.AddAccessRule(rule);
            else acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }

        static void SetDirRule(string path, System.Security.AccessControl.FileSystemAccessRule rule, bool add)
        {
            if (!Directory.Exists(path)) return;
            var info = new DirectoryInfo(path);
            var acl = info.GetAccessControl();
            if (add) acl.AddAccessRule(rule);
            else acl.RemoveAccessRule(rule);
            info.SetAccessControl(acl);
        }

        LockedExplorerFolder.MarkFolderForTesting = markDir;
        SyncState.Folder = syncStateDir;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "usb-cleanup-settings.json");
        new AppSettings { Vaults = [vaultKept, vaultRemoved] }.Save();
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;

        try
        {
            // Seed .in-sync.txt (KeptInSync) and SyncState (.sync) records for both vaults.
            foreach (var (v, folder, filePath) in new[] { (vaultKept, syncFolderKept, keptFilePath), (vaultRemoved, syncFolderRemoved, removedFilePath) })
            {
                var note = LockedExplorerFolder.RecordKeptInSync(
                    folder, v.Name,
                    isInSync: _ => true,
                    attributesOf: info => info.Attributes | FileAttributes.ReparsePoint,
                    vaultId: v.Id);
                Assert.NotNull(note);
                Assert.Equal(1, note!.Noted);
                Assert.True(LockedExplorerFolder.HasKeptNote(folder));

                var fileId = FileHandles.IdentityOf(filePath, directory: false)?.ToString();
                var syncFile = SyncState.FileFor(folder, v.Id);
                using (var state = new SyncState(syncFile, v.Id))
                    state.SetBaseline("synced.txt", new SyncBaseline(v.Id, "remote-1", "rev-1", shaHex, payload.Length, fileId), flushNow: true);
                Assert.True(File.Exists(syncFile));
            }

            // Case 1: Hydrated in-sync file fails deletion during RemoveRenamedLeftover (simulated via Deny Delete + Deny DeleteChild applied in BridgesSettled)
            // -> SyncFolder still exists -> KeptInSync (.in-sync.txt) and SyncState (.sync) MUST be preserved.
            Task? cleanupKeptTask = null;
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                window.BridgesSettled = () =>
                {
                    SetDirRule(syncFolderKept, denyDeleteChild, add: true);
                    SetFileRule(keptFilePath, denyDelete, add: true);
                    return Task.CompletedTask;
                };
                try
                {
                    var settingsWin = window.BuildVaultSettingsWindow(vaultKept.Id);
                    Assert.NotNull(settingsWin);
                    var toggle = FindByAutomationId<ToggleButton>(settingsWin!, "UsbDriveMountToggle")!;
                    var applyBtn = FindByAutomationId<Button>(settingsWin!, "VaultSettingsApplyButton")!;
                    toggle.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    applyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitForDispatcherCondition(() => window.OpenVaultSettingsIdForTesting is null, TimeSpan.FromSeconds(5));
                    cleanupKeptTask = window.LastUsbModeCleanup;
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });

            Assert.NotNull(cleanupKeptTask);
            await cleanupKeptTask!.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.True(Directory.Exists(syncFolderKept));
            Assert.True(File.Exists(keptFilePath));
            Assert.True(LockedExplorerFolder.HasKeptNote(syncFolderKept));
            var keptSyncFile = SyncState.FileFor(syncFolderKept, vaultKept.Id);
            Assert.True(File.Exists(keptSyncFile));
            using (var verifyState = new SyncState(keptSyncFile, vaultKept.Id))
                Assert.Equal("rev-1", verifyState.GetBaseline("synced.txt")?.RemoteRevision);

            // Case 2: All in-sync files and SyncFolder are cleanly removed by RemoveRenamedLeftover
            // -> !Directory.Exists(folder) -> KeptInSync (.in-sync.txt) and SyncState (.sync) ARE cleaned up.
            Task? cleanupRemovedTask = null;
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                window.BridgesSettled = () => Task.CompletedTask;
                try
                {
                    var settingsWin = window.BuildVaultSettingsWindow(vaultRemoved.Id);
                    Assert.NotNull(settingsWin);
                    var toggle = FindByAutomationId<ToggleButton>(settingsWin!, "UsbDriveMountToggle")!;
                    var applyBtn = FindByAutomationId<Button>(settingsWin!, "VaultSettingsApplyButton")!;
                    toggle.IsChecked = true;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    applyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    WaitForDispatcherCondition(() => window.OpenVaultSettingsIdForTesting is null, TimeSpan.FromSeconds(5));
                    cleanupRemovedTask = window.LastUsbModeCleanup;
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });

            Assert.NotNull(cleanupRemovedTask);
            await cleanupRemovedTask!.WaitAsync(TimeSpan.FromSeconds(10));

            Assert.False(Directory.Exists(syncFolderRemoved));
            Assert.False(LockedExplorerFolder.HasKeptNote(syncFolderRemoved));
            Assert.False(File.Exists(SyncState.FileFor(syncFolderRemoved, vaultRemoved.Id)));
        }
        finally
        {
            SetFileRule(keptFilePath, denyDelete, add: false);
            SetDirRule(syncFolderKept, denyDeleteChild, add: false);
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = null;
            StoreLicense.LicensedForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
            LockedExplorerFolder.MarkFolderForTesting = prevMarkFolder;
            SyncState.Folder = prevSyncStateFolder;
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public void DriveIconRegistry_preserves_foreign_keys_sibling_values_and_foreign_DefaultIcon()
    {
        var testRegBase = $@"Software\CryptDriveTests\DrivesOwn-{Guid.NewGuid():N}";
        var prevBase = DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value;
        var prevSkip = DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value;
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = false;
        DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = testRegBase;
        try
        {
            // 1. RegisterDriveIcon must skip pre-existing foreign keys (e.g. PlainDriveManaged=1 or user DefaultIcon/subkey).
            using (var foreign = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\P"))
            {
                foreign.SetValue("PlainDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var foreignIcon = foreign.CreateSubKey("DefaultIcon");
                foreignIcon.SetValue("", @"C:\PlainDrive\app.ico,0");
            }
            DokanUsbDriveProvider.RegisterDriveIcon('P');
            using (var pCheck = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\P"))
            {
                Assert.NotNull(pCheck);
                Assert.Null(pCheck!.GetValue("CryptDriveManaged"));
                Assert.Equal(1, pCheck.GetValue("PlainDriveManaged"));
                using var pIcon = pCheck.OpenSubKey("DefaultIcon");
                Assert.Equal(@"C:\PlainDrive\app.ico,0", pIcon?.GetValue(""));
            }

            // 2. UnregisterDriveIcon / CleanupStaleDriveIcons remove only owned CryptDriveManaged + matching DefaultIcon,
            //    never wiping sibling values, sibling subkeys, or a foreign DefaultIcon via DeleteSubKeyTree.
            using (var shared = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\Q"))
            {
                shared.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                shared.SetValue("PlainDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var sharedIcon = shared.CreateSubKey("DefaultIcon");
                sharedIcon.SetValue("", @"C:\PlainDrive\new.ico,0");
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('Q');
            using (var qCheck = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Q"))
            {
                Assert.NotNull(qCheck);
                Assert.Null(qCheck!.GetValue("CryptDriveManaged"));
                Assert.Equal(1, qCheck.GetValue("PlainDriveManaged"));
                using var qIcon = qCheck.OpenSubKey("DefaultIcon");
                Assert.Equal(@"C:\PlainDrive\new.ico,0", qIcon?.GetValue(""));
            }

            // 3. Key with owned DefaultIcon + sibling subkey: owned marker and DefaultIcon are deleted, sibling subkey stays.
            DokanUsbDriveProvider.RegisterDriveIcon('R');
            using (var rSibling = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\R\CustomShell"))
                rSibling.SetValue("Tag", "keep");
            DokanUsbDriveProvider.CleanupStaleDriveIcons(logicalDrivesMask: MaskFor('C'));
            using (var rCheck = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\R"))
            {
                Assert.NotNull(rCheck);
                Assert.Null(rCheck!.GetValue("CryptDriveManaged"));
                Assert.Null(rCheck.OpenSubKey("DefaultIcon"));
                using var sub = rCheck.OpenSubKey("CustomShell");
                Assert.Equal("keep", sub?.GetValue("Tag"));
            }

            // 4. Purely owned key is removed cleanly once its owned values/DefaultIcon are cleared.
            DokanUsbDriveProvider.RegisterDriveIcon('S');
            DokanUsbDriveProvider.UnregisterDriveIcon('S');
            using (var sCheck = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\S"))
                Assert.Null(sCheck);

            // 5. A-R2-01 & A-R2-03: stale CryptDriveManaged=1 with foreign DefaultIcon, sibling value, or sibling subkey
            //    must NOT be overwritten by RegisterDriveIcon, and UnregisterDriveIcon preserves the foreign DefaultIcon.
            using (var staleForeignIcon = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\T"))
            {
                staleForeignIcon.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var tIcon = staleForeignIcon.CreateSubKey("DefaultIcon");
                tIcon.SetValue("", @"C:\PlainDrive\other.ico,0");
            }
            DokanUsbDriveProvider.RegisterDriveIcon('T');
            using (var tAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\T"))
            {
                Assert.NotNull(tAfterReg);
                using var tIcon = tAfterReg!.OpenSubKey("DefaultIcon");
                Assert.Equal(@"C:\PlainDrive\other.ico,0", tIcon?.GetValue(""));
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('T');
            using (var tAfterUnreg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\T"))
            {
                Assert.NotNull(tAfterUnreg);
                Assert.Null(tAfterUnreg!.GetValue("CryptDriveManaged"));
                using var tIcon = tAfterUnreg.OpenSubKey("DefaultIcon");
                Assert.Equal(@"C:\PlainDrive\other.ico,0", tIcon?.GetValue(""));
            }

            // Stale CryptDriveManaged=1 + sibling value or subkey: RegisterDriveIcon skips without writing DefaultIcon.
            using (var staleSibling = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\U"))
            {
                staleSibling.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                staleSibling.SetValue("OtherApp", "keep");
            }
            DokanUsbDriveProvider.RegisterDriveIcon('U');
            using (var uAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\U"))
            {
                Assert.NotNull(uAfterReg);
                Assert.Equal("keep", uAfterReg!.GetValue("OtherApp"));
                Assert.Null(uAfterReg.OpenSubKey("DefaultIcon"));
            }

            // Owned Dev/Prod CryptDrive .ico in the same icon directory refreshes cleanly on RegisterDriveIcon and cleans up on UnregisterDriveIcon.
            var iconDir = Path.GetDirectoryName(AppIcon.IconFile)!;
            var siblingCryptDriveIcon = $"\"{Path.Combine(iconDir, "CryptDrive-dev.ico")}\",0";
            using (var devOwned = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\V"))
            {
                devOwned.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var vIcon = devOwned.CreateSubKey("DefaultIcon");
                vIcon.SetValue("", siblingCryptDriveIcon);
            }
            DokanUsbDriveProvider.RegisterDriveIcon('V');
            using (var vAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\V"))
            {
                Assert.NotNull(vAfterReg);
                using var vIcon = vAfterReg!.OpenSubKey("DefaultIcon");
                Assert.Equal(DokanUsbDriveProvider.ExpectedDriveIconValue, vIcon?.GetValue(""));
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('V');
            using (var vAfterUnreg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\V"))
                Assert.Null(vAfterUnreg);

            // 6. A-R3-01: explicit empty "" REG_SZ DefaultIcon value is treated as non-owned and preserved.
            using (var emptyIconKey = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\W"))
            {
                emptyIconKey.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var wIcon = emptyIconKey.CreateSubKey("DefaultIcon");
                wIcon.SetValue("", "", Microsoft.Win32.RegistryValueKind.String);
            }
            DokanUsbDriveProvider.RegisterDriveIcon('W');
            using (var wAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\W"))
            {
                Assert.NotNull(wAfterReg);
                using var wIcon = wAfterReg!.OpenSubKey("DefaultIcon");
                Assert.Equal("", wIcon?.GetValue(""));
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('W');
            using (var wAfterUnreg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\W"))
            {
                Assert.NotNull(wAfterUnreg);
                Assert.Null(wAfterUnreg!.GetValue("CryptDriveManaged"));
                using var wIcon = wAfterUnreg.OpenSubKey("DefaultIcon");
                Assert.Equal("", wIcon?.GetValue(""));
            }

            // 7. Older Store MSIX versioned WindowsApps path with CryptDriveManaged=1 is recognized as owned
            //    (updated by RegisterDriveIcon and cleaned by UnregisterDriveIcon without AppIcon.IconFile I/O),
            //    while a PlainDrive icon path is preserved as foreign.
            const string oldMsixIcon = "\"C:\\Program Files\\WindowsApps\\CryptDrive_1.0.3.0_x64__abc\\CryptDrive.exe\",0";
            const string foreignPlainDriveIcon = "\"C:\\Users\\x\\AppData\\Local\\PlainDrive\\PlainDrive.ico\",0";
            using (var msixOwned = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\X"))
            {
                msixOwned.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var xIcon = msixOwned.CreateSubKey("DefaultIcon");
                xIcon.SetValue("", oldMsixIcon);
            }
            DokanUsbDriveProvider.RegisterDriveIcon('X');
            using (var xAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\X"))
            {
                Assert.NotNull(xAfterReg);
                using var xIcon = xAfterReg!.OpenSubKey("DefaultIcon");
                Assert.Equal(DokanUsbDriveProvider.ExpectedDriveIconValue, xIcon?.GetValue(""));
            }
            using (var msixReseed = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\X"))
            {
                msixReseed.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var xIcon = msixReseed.CreateSubKey("DefaultIcon");
                xIcon.SetValue("", oldMsixIcon);
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('X');
            using (var xAfterUnreg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\X"))
                Assert.Null(xAfterUnreg);

            using (var foreignPlainDrive = Microsoft.Win32.Registry.CurrentUser.CreateSubKey($@"{testRegBase}\Y"))
            {
                foreignPlainDrive.SetValue("CryptDriveManaged", 1, Microsoft.Win32.RegistryValueKind.DWord);
                using var yIcon = foreignPlainDrive.CreateSubKey("DefaultIcon");
                yIcon.SetValue("", foreignPlainDriveIcon);
            }
            DokanUsbDriveProvider.RegisterDriveIcon('Y');
            using (var yAfterReg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Y"))
            {
                Assert.NotNull(yAfterReg);
                using var yIcon = yAfterReg!.OpenSubKey("DefaultIcon");
                Assert.Equal(foreignPlainDriveIcon, yIcon?.GetValue(""));
            }
            DokanUsbDriveProvider.UnregisterDriveIcon('Y');
            using (var yAfterUnreg = Microsoft.Win32.Registry.CurrentUser.OpenSubKey($@"{testRegBase}\Y"))
            {
                Assert.NotNull(yAfterUnreg);
                Assert.Null(yAfterUnreg!.GetValue("CryptDriveManaged"));
                using var yIcon = yAfterUnreg.OpenSubKey("DefaultIcon");
                Assert.Equal(foreignPlainDriveIcon, yIcon?.GetValue(""));
            }
        }
        finally
        {
            DokanUsbDriveProvider.DriveIconRegistryBaseForTesting.Value = prevBase;
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = prevSkip;
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(testRegBase, throwOnMissingSubKey: false);
        }
    }

    [Fact]
    public async Task TrayApplication_usb_settings_filtering_and_exclusive_sync_folder_cleanup_gate()
    {
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        try
        {
            var baseVault = new VaultProfile
            {
                Id = "gate-v1", Name = "GateVault", EncryptedFolder = "googledrive:gv1",
                ExplorerSync = true, SyncFolder = Path.Combine(_root, "GateVault"),
                UsbDriveMount = false, UsbDriveLetter = "", UsbAllowOtherSessions = false
            };

            // 1. B-2: While neither running nor wanted uses Virtual USB, editing unused USB sub-options does NOT stop Explorer bridge.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            var unusedUsbEdited = baseVault with { UsbDriveLetter = "Y", UsbAllowOtherSessions = true };
            Assert.False(TrayApplication.ShouldStopBridge(
                baseVault, runningVirtualUsb: false,
                new Dictionary<string, VaultProfile> { [baseVault.Id] = unusedUsbEdited }));

            // Even with Dokan absent and UsbDriveMount toggled, neither side uses Virtual USB -> Explorer bridge keeps running.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = false;
            var usbWantedNoDokan = baseVault with { UsbDriveMount = true, UsbDriveLetter = "X" };
            Assert.False(TrayApplication.ShouldStopBridge(
                baseVault, runningVirtualUsb: false,
                new Dictionary<string, VaultProfile> { [baseVault.Id] = usbWantedNoDokan }));

            // Active Virtual USB bridge STILL restarts when UsbDriveLetter or UsbAllowOtherSessions changes.
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
            var usbActive = baseVault with { UsbDriveMount = true, UsbDriveLetter = "Z" };
            Assert.True(TrayApplication.ShouldStopBridge(
                usbActive, runningVirtualUsb: true,
                new Dictionary<string, VaultProfile> { [usbActive.Id] = usbActive with { UsbDriveLetter = "Y" } }));

            // 2. IsUsbTransitionOnly recognizes turning UsbDriveMount ON + setting a letter on a live Explorer bridge,
            //    while still returning false when non-USB settings (e.g. Name) also change.
            var enableWithLetter = baseVault with { UsbDriveMount = true, UsbDriveLetter = "Y", UsbAllowOtherSessions = true };
            Assert.True(TrayApplication.IsUsbTransitionOnly(
                baseVault, runningVirtualUsb: false,
                new Dictionary<string, VaultProfile> { [baseVault.Id] = enableWithLetter }));
            Assert.False(TrayApplication.IsUsbTransitionOnly(
                baseVault, runningVirtualUsb: false,
                new Dictionary<string, VaultProfile> { [baseVault.Id] = enableWithLetter with { Name = "Renamed" } }));

            // HasDeferredVirtualUsbBridge recognizes an Explorer bridge deferred during false->true switch via DeferredVirtualUsb flag.
            using var deferStop = new CancellationTokenSource();
            var deferredBridge = new TrayApplication.Bridge(baseVault, virtualUsb: false, deferStop, new TaskCompletionSource().Task);
            Assert.False(TrayApplication.HasDeferredVirtualUsbBridge([deferredBridge]));
            deferredBridge.DeferredVirtualUsb = true;
            Assert.True(TrayApplication.HasDeferredVirtualUsbBridge([deferredBridge]));
            deferredBridge.DeferredVirtualUsb = false;
            Assert.False(TrayApplication.HasDeferredVirtualUsbBridge([deferredBridge]));

            // B2-R1: A bridge started with UsbDriveMount=true forced to Explorer (virtualUsb: false) initially keeps the retry
            // timer active (HasDeferredVirtualUsbBridge == true). Switching it back to Standard (UsbDriveMount=false) does NOT
            // stop the bridge (ShouldStopBridge == false), refreshes bridge.Vault to wanted[id], clears DeferredVirtualUsb, and
            // immediately stops the retry timer (HasDeferredVirtualUsbBridge == false).
            using var fallbackStop = new CancellationTokenSource();
            var fallbackBridge = new TrayApplication.Bridge(usbActive, virtualUsb: false, fallbackStop, new TaskCompletionSource().Task);
            Assert.True(TrayApplication.HasDeferredVirtualUsbBridge([fallbackBridge]));
            var backToStandard = new Dictionary<string, VaultProfile> { [baseVault.Id] = baseVault };
            Assert.False(TrayApplication.ShouldStopBridge(fallbackBridge, backToStandard));
            TrayApplication.RefreshSurvivingBridges(
                [fallbackBridge],
                stopping: new HashSet<TrayApplication.Bridge>(),
                deferred: new HashSet<TrayApplication.Bridge>(),
                backToStandard);
            Assert.Equal(baseVault, fallbackBridge.Vault);
            Assert.False(fallbackBridge.DeferredVirtualUsb);
            Assert.False(TrayApplication.HasDeferredVirtualUsbBridge([fallbackBridge]));

            // Conversely, while a false->true Explorer bridge is in deferred, RefreshSurvivingBridges preserves bridge.Vault
            // (UsbDriveMount=false) and sets DeferredVirtualUsb=true so IsUsbTransitionOnly & retry scheduling keep working.
            var wantUsb = new Dictionary<string, VaultProfile> { [baseVault.Id] = enableWithLetter };
            TrayApplication.RefreshSurvivingBridges(
                [deferredBridge],
                stopping: new HashSet<TrayApplication.Bridge>(),
                deferred: new HashSet<TrayApplication.Bridge> { deferredBridge },
                wantUsb);
            Assert.Equal(baseVault, deferredBridge.Vault);
            Assert.True(deferredBridge.DeferredVirtualUsb);
            Assert.True(TrayApplication.IsUsbTransitionOnly(deferredBridge.Vault, deferredBridge.VirtualUsb, wantUsb));
            Assert.True(TrayApplication.HasDeferredVirtualUsbBridge([deferredBridge]));
            deferredBridge.DeferredVirtualUsb = false;

            // 3. B-1 / C-01: RunExclusiveSyncFolderCleanupCoreAsync blocks cleanup when an Explorer bridge owns SyncFolder in bridges
            //    (even with _providers empty), and runs under applyGate when only a Virtual USB bridge is present.
            using var applyGate = new SemaphoreSlim(1, 1);
            var providersGate = new object();
            var providers = new System.Collections.Concurrent.ConcurrentDictionary<string, CloudFilesProvider>();
            var bridges = new Dictionary<string, TrayApplication.Bridge> { [baseVault.Id] = deferredBridge };

            var ranWhileExplorerOwned = false;
            await TrayApplication.RunExclusiveSyncFolderCleanupCoreAsync(
                applyGate, () => false, CancellationToken.None, bridges, providersGate, providers,
                baseVault.Id, baseVault.SyncFolder, _ => ranWhileExplorerOwned = true, isRegistered: _ => false);
            Assert.False(ranWhileExplorerOwned);

            using var usbStop = new CancellationTokenSource();
            bridges[baseVault.Id] = new TrayApplication.Bridge(usbActive, virtualUsb: true, usbStop, new TaskCompletionSource().Task);
            var ranUnderUsbBridge = false;
            var gateHeldInsideCleanup = false;
            await TrayApplication.RunExclusiveSyncFolderCleanupCoreAsync(
                applyGate, () => false, CancellationToken.None, bridges, providersGate, providers,
                baseVault.Id, baseVault.SyncFolder, _ =>
                {
                    ranUnderUsbBridge = true;
                    gateHeldInsideCleanup = applyGate.CurrentCount == 0;
                }, isRegistered: _ => false);
            Assert.True(ranUnderUsbBridge);
            Assert.True(gateHeldInsideCleanup);
            Assert.Equal(1, applyGate.CurrentCount);

            // 4. B-1a / B-3a: Cooperative cancellation stops LocalCleanup.Remove, RemoveVerified, Verified.InSync, and SnapshotRenamedFolder without deleting files.
            var cancelDir = Path.Combine(_root, "cancel-cleanup");
            Directory.CreateDirectory(cancelDir);
            var cancelFile = Path.Combine(cancelDir, "keep.txt");
            File.WriteAllText(cancelFile, "still-here");
            var receipt = LocalCleanup.Verified.InSync(cancelFile);
            Assert.NotNull(receipt);
            using var cancelled = new CancellationTokenSource();
            cancelled.Cancel();
            Assert.Null(LocalCleanup.Verified.InSync(cancelFile, stop: cancelled.Token));
            Assert.Empty(VaultCatalog.SnapshotRenamedFolder(cancelDir, [], isVaults: _ => true, stop: cancelled.Token).Files);
            Assert.Equal(LocalCleanup.CleanupResult.Kept, LocalCleanup.RemoveVerified(receipt!, cancelled.Token));
            var outcome = LocalCleanup.Remove([receipt!], [cancelDir], cancelled.Token);
            Assert.Equal(0, outcome.Files);
            Assert.Equal(0, outcome.Folders);
            Assert.True(File.Exists(cancelFile));
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
        }
    }

    [Fact]
    public void VirtualUsb_vault_card_enables_CryptDrive_explorer_before_mount_and_settings_height_is_invariant()
    {
        var syncDir = Directory.CreateDirectory(Path.Combine(_root, "c03-sync")).FullName;
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "c03-vault"), "pw-c03").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "c03-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, vaultDir));
        var vault = new VaultProfile
        {
            Id = "c03-vault-1", Name = "UsbFastExplore", EncryptedFolder = location,
            DrivePath = "/My Drive/UsbFastExplore", ExplorerSync = true, SyncFolder = syncDir,
            UsbDriveMount = true, UsbDriveLetter = "Z", AccountEmail = "c03@example.com"
        };

        var prevSettings = AppSettings.PathForTesting.Value;
        var prevSignedIn = Google.GoogleAccount.SignedInForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMounts = DokanUsbDriveProvider.MountedLettersForTesting.Value;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "c03-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        Google.GoogleAccount.SignedInForTesting.Value = "c03@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.MountedLettersForTesting.Value = new Dictionary<string, char>();

        try
        {
            // 1. Locked Virtual USB vault: both open buttons stay disabled.
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var exploreBtn = FindButtonByText(window, Loc.T("CryptDriveで開く"))!;
                    var openBtn = FindButtonByText(window, Loc.T("エクスプローラーで開く"))!;
                    Assert.False(exploreBtn.IsEnabled);
                    Assert.False(openBtn.IsEnabled);
                }
                finally { window.AllowClose = true; window.Close(); }
            });

            // 2. Unlocked Virtual USB vault BEFORE drive letter mounts: "CryptDriveで開く" is immediately usable,
            //    while "エクスプローラーで開く" stays disabled with PreparingConnection.
            NativeUnlock.UnlockWithPassword(vault, "pw-c03", remember: false);
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var exploreBtn = FindButtonByText(window, Loc.T("CryptDriveで開く"))!;
                    var openBtn = FindButtonByText(window, Loc.T("エクスプローラーで開く"))!;
                    Assert.True(exploreBtn.IsEnabled);
                    Assert.False(openBtn.IsEnabled);
                    Assert.Equal(CryptDriveWindow.PreparingConnection, openBtn.ToolTip);

                    // 3. Vault Settings uses standard SizeToContent.Height, reserves DangerTransferNote via Visibility.Hidden when idle,
                    //    fits <= 640 DIP, and keeps 0.0 DIP height delta across toggle ON/OFF and busy/idle transitions.
                    var idleDialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    Assert.Equal(SizeToContent.Height, idleDialog.SizeToContent);
                    var idleNote = FindByAutomationId<TextBlock>(idleDialog, "DangerTransferNote")!;
                    Assert.Equal(Visibility.Hidden, idleNote.Visibility);
                    var idleContent = (FrameworkElement)idleDialog.Content;
                    idleContent.Measure(new Size(idleDialog.Width, double.PositiveInfinity));
                    var idleOnHeight = idleContent.DesiredSize.Height;
                    Assert.True(idleOnHeight <= 640, $"Idle Virtual USB settings height {idleOnHeight:0.0} > 640 DIP");

                    var toggle = FindByAutomationId<ToggleButton>(idleDialog, "UsbDriveMountToggle")!;
                    toggle.IsChecked = false;
                    toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    idleContent.Measure(new Size(idleDialog.Width, double.PositiveInfinity));
                    var idleOffHeight = idleContent.DesiredSize.Height;
                    Assert.Equal(idleOnHeight, idleOffHeight, precision: 1);
                    window.CloseVaultSettingsForTesting();

                    var running = new TaskCompletionSource();
                    var job = window.Queue.Enqueue(new TransferJob("c03.bin", "", (_, _) => running.Task, vault.Id));
                    var busyDialog = window.BuildVaultSettingsWindow(vault.Id)!;
                    Assert.Equal(SizeToContent.Height, busyDialog.SizeToContent);
                    var busyNote = FindByAutomationId<TextBlock>(busyDialog, "DangerTransferNote")!;
                    Assert.Equal(Visibility.Visible, busyNote.Visibility);
                    var busyContent = (FrameworkElement)busyDialog.Content;
                    busyContent.Measure(new Size(busyDialog.Width, double.PositiveInfinity));
                    var busyHeight = busyContent.DesiredSize.Height;
                    Assert.True(busyHeight <= 640, $"Busy Virtual USB settings height {busyHeight:0.0} > 640 DIP");
                    Assert.Equal(idleOnHeight, busyHeight, precision: 1);
                    window.CloseVaultSettingsForTesting();
                    running.SetResult();
                    _ = job.Finished;
                }
                finally { window.AllowClose = true; window.Close(); }
            });
        }
        finally
        {
            NativeUnlock.Forget(vault);
            DokanUsbDriveProvider.MountedLettersForTesting.Value = prevMounts;
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
            Google.GoogleAccount.SignedInForTesting.Value = prevSignedIn;
            AppSettings.PathForTesting.Value = prevSettings;
            Loc.SetForTesting(Loc.Source);
        }
    }

    [Fact]
    public async Task FormerSyncRootCleanup_clears_metadata_when_already_deleted_and_retries_after_in_use_clears()
    {
        var prevSettings = AppSettings.PathForTesting.Value;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMarkFolder = LockedExplorerFolder.MarkFolderForTesting;
        var prevSyncStateFolder = SyncState.Folder;
        var prevRetryDelay = VaultFilesInUse.TransientRetryDelayMs;

        var markDir = Directory.CreateDirectory(Path.Combine(_root, "former-marks")).FullName;
        var syncStateDir = Directory.CreateDirectory(Path.Combine(_root, "former-sync-state")).FullName;
        var goneRoot = Path.Combine(_root, "former-gone");
        var busyRoot = Directory.CreateDirectory(Path.Combine(_root, "former-busy")).FullName;
        var busyFile = Path.Combine(busyRoot, "doc.txt");
        var payload = Encoding.UTF8.GetBytes("former-synced-payload");
        var shaHex = Convert.ToHexString(SHA256.HashData(payload));
        File.WriteAllBytes(busyFile, payload);

        var vaultGone = new VaultProfile
        {
            Id = "former-gone-v1", Name = "FormerGone", EncryptedFolder = "googledrive:fg1",
            ExplorerSync = true, SyncFolder = goneRoot, UsbDriveMount = true
        };
        var vaultBusy = new VaultProfile
        {
            Id = "former-busy-v2", Name = "FormerBusy", EncryptedFolder = "googledrive:fb2",
            ExplorerSync = true, SyncFolder = busyRoot, UsbDriveMount = true
        };
        var editedRoot = Directory.CreateDirectory(Path.Combine(_root, "former-edited")).FullName;
        var editedFile = Path.Combine(editedRoot, "user-edit.txt");
        File.WriteAllBytes(editedFile, payload);
        var vaultEdited = new VaultProfile
        {
            Id = "former-edited-v3", Name = "FormerEdited", EncryptedFolder = "googledrive:fe3",
            ExplorerSync = true, SyncFolder = editedRoot, UsbDriveMount = true
        };

        LockedExplorerFolder.MarkFolderForTesting = markDir;
        SyncState.Folder = syncStateDir;
        VaultFilesInUse.TransientRetryDelayMs = 0;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "former-settings.json");
        new AppSettings { Vaults = [vaultGone, vaultBusy, vaultEdited] }.Save();
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;

        try
        {
            var bridges = new Dictionary<string, TrayApplication.Bridge>();
            var providersGate = new object();
            var providers = new System.Collections.Concurrent.ConcurrentDictionary<string, CloudFilesProvider>();

            static string MarkFileFor(string marks, string folder) =>
                Path.Combine(marks, ShellSyncRootRegistration.SyncRootId(Path.GetFullPath(folder)).Replace('!', '_') + ".txt");

            // 1. B-3c: Empty/cloud-only formerRoot already deleted by HideWhileLocked still clears hidden mark & SyncState.
            File.WriteAllText(MarkFileFor(markDir, goneRoot), goneRoot);
            var goneSyncFile = SyncState.FileFor(goneRoot, vaultGone.Id);
            using (var state = new SyncState(goneSyncFile, vaultGone.Id))
                state.SetBaseline("a.txt", new SyncBaseline(vaultGone.Id, "r1", "rev1", shaHex, payload.Length, null), flushNow: true);
            Assert.False(Directory.Exists(goneRoot));
            Assert.True(LockedExplorerFolder.HasHiddenMark(goneRoot));
            Assert.True(File.Exists(goneSyncFile));

            var goneCleaned = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                vaultGone, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
            Assert.True(goneCleaned);
            Assert.False(LockedExplorerFolder.HasHiddenMark(goneRoot));
            Assert.False(File.Exists(goneSyncFile));

            // 2. B-3b: Open file handle in formerRoot defers cleanup (returns false so _pendingFormerRootCleanups retries);
            //    once handle closes, retry removes formerRoot and clears hidden mark + KeptInSync + SyncState.
            File.WriteAllText(MarkFileFor(markDir, busyRoot), busyRoot);
            var note = LockedExplorerFolder.RecordKeptInSync(
                busyRoot, vaultBusy.Name,
                isInSync: _ => true,
                attributesOf: info => info.Attributes | FileAttributes.ReparsePoint,
                vaultId: vaultBusy.Id);
            Assert.NotNull(note);
            Assert.True(LockedExplorerFolder.HasKeptNote(busyRoot));
            var busySyncFile = SyncState.FileFor(busyRoot, vaultBusy.Id);
            using (var state = new SyncState(busySyncFile, vaultBusy.Id))
                state.SetBaseline("doc.txt", new SyncBaseline(vaultBusy.Id, "r2", "rev2", shaHex, payload.Length, null), flushNow: true);

            using (var openHandle = new FileStream(busyFile, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite))
            {
                var whileBusy = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                    vaultBusy, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
                Assert.False(whileBusy);
                Assert.True(Directory.Exists(busyRoot));
                Assert.True(File.Exists(busyFile));
                Assert.True(LockedExplorerFolder.HasHiddenMark(busyRoot));
                Assert.True(LockedExplorerFolder.HasKeptNote(busyRoot));
                Assert.True(File.Exists(busySyncFile));
            }

            var afterClose = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                vaultBusy, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
            Assert.True(afterClose);
            Assert.False(Directory.Exists(busyRoot));
            Assert.False(LockedExplorerFolder.HasHiddenMark(busyRoot));
            Assert.False(LockedExplorerFolder.HasKeptNote(busyRoot));
            Assert.False(File.Exists(busySyncFile));

            // 3. B-3b: A synced file locked during RemoveRenamedLeftover sets retryableFailure == true (queues retry),
            //    and cleans up cleanly once released.
            var lockedDir = Directory.CreateDirectory(Path.Combine(_root, "former-locked-delete")).FullName;
            var lockedFile = Path.Combine(lockedDir, "synced.txt");
            File.WriteAllBytes(lockedFile, payload);
            var lockedSnap = VaultCatalog.SnapshotRenamedFolder(lockedDir, [], isVaults: _ => true);
            Assert.Single(lockedSnap.Files);
            using (var lockStream = new FileStream(lockedFile, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read))
            {
                Assert.False(VaultCatalog.RemoveRenamedLeftover(lockedDir, lockedSnap, out var lockedRetryable));
                Assert.True(lockedRetryable);
                Assert.True(File.Exists(lockedFile));
            }
            Assert.True(VaultCatalog.RemoveRenamedLeftover(lockedDir, lockedSnap, out var afterUnlockRetryable));
            Assert.False(afterUnlockRetryable);
            Assert.False(Directory.Exists(lockedDir));

            // 4. B-3b: An unsent user-edited file kept in place sets retryableFailure == false, so
            //    TryCleanUpFormerSyncRootCoreAsync returns true (no infinite retry loop) while preserving the file.
            File.WriteAllText(MarkFileFor(markDir, editedRoot), editedRoot);
            var editedSyncFile = SyncState.FileFor(editedRoot, vaultEdited.Id);
            using (var state = new SyncState(editedSyncFile, vaultEdited.Id))
                state.SetBaseline("user-edit.txt", new SyncBaseline(vaultEdited.Id, "r3", "rev3", shaHex, payload.Length, null), flushNow: true);
            var editedSnapBefore = VaultCatalog.SnapshotRenamedFolder(editedRoot, [], isVaults: _ => true);
            Assert.Single(editedSnapBefore.Files);
            File.WriteAllText(editedFile, "user-modified-unsent-content");
            Assert.False(VaultCatalog.RemoveRenamedLeftover(editedRoot, editedSnapBefore, out var editedRetryable));
            Assert.False(editedRetryable);
            Assert.True(File.Exists(editedFile));

            var editedCleaned = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                vaultEdited, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
            Assert.True(editedCleaned);
            Assert.True(File.Exists(editedFile));
            Assert.True(LockedExplorerFolder.HasHiddenMark(editedRoot));
            Assert.True(File.Exists(editedSyncFile));

            // 5. B-3c: Transient metadata lock on SyncState causes TryCleanUpFormerSyncRootCoreAsync to return false (retry)
            //    and succeed cleanly once the metadata file is released.
            using (var state = new SyncState(goneSyncFile, vaultGone.Id))
                state.SetBaseline("a.txt", new SyncBaseline(vaultGone.Id, "r1", "rev1", shaHex, payload.Length, null), flushNow: true);
            using (var lockMeta = new FileStream(goneSyncFile, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read))
            {
                var whileMetaLocked = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                    vaultGone, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
                Assert.False(whileMetaLocked);
                Assert.True(File.Exists(goneSyncFile));
            }
            var afterMetaUnlock = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                vaultGone, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
            Assert.True(afterMetaUnlock);
            Assert.False(File.Exists(goneSyncFile));

            // 6. B-3b: An empty formerRoot directory held open without FileShare.Delete reports retryableFailure == true
            //    in RemoveEmptyFolders and RemoveRenamedLeftover (while non-empty kept folders report false), and cleans up once closed.
            var emptyLockedRoot = Directory.CreateDirectory(Path.Combine(_root, "former-empty-locked")).FullName;
            var emptyLockedSnap = VaultCatalog.SnapshotRenamedFolder(emptyLockedRoot, [], isVaults: _ => true);
            using (var dirHold = FileHandles.Open(emptyLockedRoot, FileHandles.GenericRead, FileShare.Read | FileShare.Write, directory: true))
            {
                Assert.Equal(0, LocalCleanup.RemoveEmptyFolders([emptyLockedRoot], out var emptyDirRetryable));
                Assert.True(emptyDirRetryable);
                Assert.True(Directory.Exists(emptyLockedRoot));

                Assert.False(VaultCatalog.RemoveRenamedLeftover(emptyLockedRoot, emptyLockedSnap, out var leftoverEmptyRetryable));
                Assert.True(leftoverEmptyRetryable);
                Assert.True(Directory.Exists(emptyLockedRoot));
            }
            Assert.True(VaultCatalog.RemoveRenamedLeftover(emptyLockedRoot, emptyLockedSnap, out var afterDirCloseRetryable));
            Assert.False(afterDirCloseRetryable);
            Assert.False(Directory.Exists(emptyLockedRoot));

            // Non-empty directory with a kept user file keeps retryableFailure == false in RemoveEmptyFolders.
            Assert.Equal(0, LocalCleanup.RemoveEmptyFolders([editedRoot], out var nonEmptyRetryable));
            Assert.False(nonEmptyRetryable);
            Assert.True(Directory.Exists(editedRoot));

            // 7. B-3c: Renaming the Virtual USB vault (changing VaultProfile.SyncFolder to a new path) before a retry
            //    still cleans up the original formerRoot and its hidden mark + SyncState when keyed by (VaultId, FormerRoot).
            var renamedOldRoot = Directory.CreateDirectory(Path.Combine(_root, "former-renamed-old")).FullName;
            var renamedNewRoot = Path.Combine(_root, "former-renamed-new");
            var renamedVault = new VaultProfile
            {
                Id = "former-renamed-v4", Name = "RenamedNew", EncryptedFolder = "googledrive:fr4",
                ExplorerSync = true, SyncFolder = renamedNewRoot, UsbDriveMount = true
            };
            new AppSettings { Vaults = [vaultGone, vaultBusy, vaultEdited, renamedVault] }.Save();
            File.WriteAllText(MarkFileFor(markDir, renamedOldRoot), renamedOldRoot);
            var renamedSyncFile = SyncState.FileFor(renamedOldRoot, renamedVault.Id);
            using (var state = new SyncState(renamedSyncFile, renamedVault.Id))
                state.SetBaseline("old.txt", new SyncBaseline(renamedVault.Id, "r4", "rev4", shaHex, payload.Length, null), flushNow: true);
            var pendingRenamed = new TrayApplication.PendingFormerRoot(renamedVault.Id, renamedOldRoot, "RenamedOld");
            using (var lockRenamedMeta = new FileStream(renamedSyncFile, FileMode.Open, System.IO.FileAccess.Read, FileShare.Read))
            {
                var whileRenamedLocked = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                    pendingRenamed, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
                Assert.False(whileRenamedLocked);
                Assert.True(File.Exists(renamedSyncFile));
            }
            var afterRenamedUnlock = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                pendingRenamed, () => false, CancellationToken.None, bridges, providersGate, providers, isRegistered: _ => false);
            Assert.True(afterRenamedUnlock);
            Assert.False(Directory.Exists(renamedOldRoot));
            Assert.False(LockedExplorerFolder.HasHiddenMark(renamedOldRoot));
            Assert.False(File.Exists(renamedSyncFile));

            // 8. B-1a / B-3a: Shutdown hide takeover includes interrupted pending former roots that are still registered/existing
            //    and excludes any root still owned by an unsettled Explorer bridge (P-04).
            var interruptedRoot = Path.Combine(_root, "former-interrupted");
            var stillConnectedRoot = Path.Combine(_root, "former-still-connected");
            var stillConnectedVault = new VaultProfile
            {
                Id = "still-conn-v5", Name = "StillConn", EncryptedFolder = "googledrive:sc5",
                ExplorerSync = true, SyncFolder = stillConnectedRoot, UsbDriveMount = false
            };
            using var unsettledStop = new CancellationTokenSource();
            var unsettledBridge = new TrayApplication.Bridge(stillConnectedVault, virtualUsb: false, unsettledStop, new TaskCompletionSource().Task);
            var shutdownTargets = TrayApplication.CollectShutdownHideTargets(
                [unsettledBridge],
                [],
                [
                    new TrayApplication.PendingFormerRoot("interrupted-v6", interruptedRoot, "Interrupted"),
                    new TrayApplication.PendingFormerRoot("interrupted-v6", interruptedRoot + Path.DirectorySeparatorChar, "Interrupted"),
                    new TrayApplication.PendingFormerRoot(stillConnectedVault.Id, stillConnectedRoot, stillConnectedVault.Name)
                ],
                providersGate,
                providers,
                isRegistered: p => p.Equals(Path.GetFullPath(interruptedRoot), StringComparison.OrdinalIgnoreCase)
                    || p.Equals(Path.GetFullPath(stillConnectedRoot), StringComparison.OrdinalIgnoreCase),
                directoryExists: _ => false);
            var soleTarget = Assert.Single(shutdownTargets);
            Assert.Equal("interrupted-v6", soleTarget.VaultId);
            Assert.Equal(Path.GetFullPath(interruptedRoot), soleTarget.FormerRoot);

            // 9. EndSession pre-teardown PendingFormerRoot registration:
            //    An unlocked auto-unlock vault transitioning from Explorer -> Virtual USB is pre-registered before
            //    StopBridgesAsync awaits teardown and kept in _pendingFormerRootCleanups even if teardown fails once.
            //    While the retained Explorer bridge remains unsettled, both TryCleanUpFormerSyncRootCoreAsync (returns false)
            //    and CollectShutdownHideTargets (excludes unsettledExplorerBridges, P-04) skip it safely without dropping
            //    the pending entry. Once a subsequent retry (e.g. EndSession) settles the bridge, the preserved
            //    PendingFormerRoot is included in CollectShutdownHideTargets (even for an unlocked auto-unlock vault),
            //    and if the user reverts UsbDriveMount = false, TryCleanUpFormerSyncRootCoreAsync returns true to drop it.
            var preRegRoot = Path.Combine(_root, "former-pre-registered");
            var preRegVaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "former-pre-reg-vault"), "pw-pr").Folder;
            var preRegVault = new VaultProfile
            {
                Id = "pre-reg-auto-" + Guid.NewGuid().ToString("N")[..8], Name = "AutoUnlockTransition",
                EncryptedFolder = preRegVaultDir, ExplorerSync = true, SyncFolder = preRegRoot, UsbDriveMount = false
            };
            var prevLicensed = StoreLicense.LicensedForTesting.Value;
            StoreLicense.LicensedForTesting.Value = true;
            try
            {
                NativeUnlock.UnlockWithPassword(preRegVault, "pw-pr", remember: true);
                Assert.True(NativeUnlock.IsUnlocked(preRegVault));
                Assert.True(NativeUnlock.IsAutoUnlockEnabled(preRegVault));
                Assert.False(NativeUnlock.IsLockedThisSession(preRegVault));

                using var preRegStop = new CancellationTokenSource();
                var preRegBridge = new TrayApplication.Bridge(preRegVault, virtualUsb: false, preRegStop, new TaskCompletionSource().Task);
                var preRegUsbVault = preRegVault with { UsbDriveMount = true };
                var preRegWanted = new Dictionary<string, VaultProfile>
                {
                    [preRegVault.Id] = preRegUsbVault
                };

                // Baseline without pre-registration: LockedAtNextStart does NOT include an unlocked auto-unlock vault.
                var withoutPreReg = TrayApplication.CollectShutdownHideTargets(
                    [preRegBridge],
                    [preRegBridge],
                    [],
                    providersGate,
                    providers,
                    isRegistered: p => p.Equals(Path.GetFullPath(preRegRoot), StringComparison.OrdinalIgnoreCase),
                    directoryExists: _ => false);
                Assert.Empty(withoutPreReg);

                var pendingMap = new Dictionary<(string VaultId, string FormerRootUpper), TrayApplication.PendingFormerRoot>();
                TrayApplication.PreRegisterFormerRoots([preRegBridge], preRegWanted, pendingMap);
                var preRegPending = Assert.Single(pendingMap).Value;

                // While the retained bridge remains unsettled after a teardown failure (still in _bridges, not in stopped),
                // TryCleanUpFormerSyncRootCoreAsync returns false (preserving PendingFormerRoot) and CollectShutdownHideTargets
                // excludes the root (P-04).
                new AppSettings { Vaults = [vaultGone, vaultBusy, vaultEdited, preRegUsbVault] }.Save();
                var retainedBridges = new Dictionary<string, TrayApplication.Bridge> { [preRegVault.Id] = preRegBridge };
                var whileRetainedUnsettled = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                    preRegPending, () => false, CancellationToken.None, retainedBridges, providersGate, providers,
                    isRegistered: p => p.Equals(Path.GetFullPath(preRegRoot), StringComparison.OrdinalIgnoreCase));
                Assert.False(whileRetainedUnsettled);
                Assert.Single(pendingMap);

                var whileUnsettled = TrayApplication.CollectShutdownHideTargets(
                    [preRegBridge],
                    [],
                    pendingMap.Values.ToArray(),
                    providersGate,
                    providers,
                    isRegistered: p => p.Equals(Path.GetFullPath(preRegRoot), StringComparison.OrdinalIgnoreCase),
                    directoryExists: _ => false);
                Assert.Empty(whileUnsettled);

                // Once a subsequent retry (e.g. EndSession) settles the retained bridge (in stopped / no longer unsettled),
                // the preserved PendingFormerRoot IS included in CollectShutdownHideTargets.
                var onceStopped = TrayApplication.CollectShutdownHideTargets(
                    [preRegBridge],
                    [preRegBridge],
                    pendingMap.Values.ToArray(),
                    providersGate,
                    providers,
                    isRegistered: p => p.Equals(Path.GetFullPath(preRegRoot), StringComparison.OrdinalIgnoreCase),
                    directoryExists: _ => false);
                var preRegTarget = Assert.Single(onceStopped);
                Assert.Equal(preRegVault.Id, preRegTarget.VaultId);
                Assert.Equal(Path.GetFullPath(preRegRoot), preRegTarget.FormerRoot);

                // If the user reverts UsbDriveMount = false so the vault stays Explorer Sync, TryCleanUpFormerSyncRootCoreAsync
                // sees UsesExplorerSync and returns true so ApplyVaultsCoreAsync drops the pending entry automatically.
                new AppSettings { Vaults = [vaultGone, vaultBusy, vaultEdited, preRegVault] }.Save();
                var revertedCleanup = await TrayApplication.TryCleanUpFormerSyncRootCoreAsync(
                    preRegPending, () => false, CancellationToken.None, retainedBridges, providersGate, providers,
                    isRegistered: p => p.Equals(Path.GetFullPath(preRegRoot), StringComparison.OrdinalIgnoreCase));
                Assert.True(revertedCleanup);
            }
            finally
            {
                NativeUnlock.Forget(preRegVault);
                StoreLicense.LicensedForTesting.Value = prevLicensed;
            }
        }
        finally
        {
            VaultFilesInUse.TransientRetryDelayMs = prevRetryDelay;
            SyncState.Folder = prevSyncStateFolder;
            LockedExplorerFolder.MarkFolderForTesting = prevMarkFolder;
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    // ---------------------------------------------------------------- Live Computer Use & --dev-relaunch regression tests

    [Fact]
    public void ToggleSwitch_UIA_TogglePattern_syncs_UsbDriveMountToggle_and_keeps_deferred_switches_reverted()
    {
        var vaultDir = Path.Combine(_root, "uia-toggle-vault");
        CryptomatorVaultCreator.Create(vaultDir, "password");
        var vault = new VaultProfile
        {
            Id = "uia-toggle-1",
            Name = "UiaToggleVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "uia-toggle-" + Guid.NewGuid().ToString("N"),
            DrivePath = "/My Drive/CryptDrive/UiaToggleVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "UiaToggleVault"),
            UsbDriveMount = false,
            UsbDriveLetter = "",
            UsbAllowOtherSessions = false
        };
        VaultStorage.Register(new WindowPagesTests.DriveFolder(vault.EncryptedFolder, vaultDir));

        var prevSettings = AppSettings.PathForTesting.Value;
        var prevAccount = GoogleAccount.SignedInForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "uia-toggle-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;

        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                try
                {
                    var settingsWin = window.BuildVaultSettingsWindow(vault.Id);
                    Assert.NotNull(settingsWin);
                    try
                    {
                        var usbToggle = FindByAutomationId<ToggleButton>(settingsWin!, "UsbDriveMountToggle");
                        var letterCombo = FindByAutomationId<ComboBox>(settingsWin!, "UsbDriveLetterCombo");
                        var sharedToggle = FindByAutomationId<ToggleButton>(settingsWin!, "UsbAllowOtherSessionsToggle");
                        Assert.NotNull(usbToggle);
                        Assert.NotNull(letterCombo);
                        Assert.NotNull(sharedToggle);
                        Assert.False(usbToggle!.IsChecked);
                        Assert.False(letterCombo!.IsEnabled);
                        Assert.False(sharedToggle!.IsEnabled);

                        // Invoking UIA TogglePattern.Toggle() (which calls OnToggle without Click) must sync state and dependent controls.
                        var peer = new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(usbToggle);
                        var provider = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IToggleProvider>(peer);
                        provider.Toggle();
                        Assert.True(usbToggle.IsChecked);
                        Assert.True(letterCombo.IsEnabled);
                        Assert.True(sharedToggle.IsEnabled);

                        provider.Toggle();
                        Assert.False(usbToggle.IsChecked);
                        Assert.False(letterCombo.IsEnabled);
                        Assert.False(sharedToggle.IsEnabled);
                    }
                    finally { window.CloseVaultSettingsForTesting(); }

                    // Deferred switches (like AutoUnlock waiting for password confirmation) must stay reverted until rebuilt.
                    var asked = new List<bool>();
                    var deferred = CryptDriveWindow.ToggleSwitch(false, asked.Add);
                    var deferredProvider = Assert.IsAssignableFrom<System.Windows.Automation.Provider.IToggleProvider>(
                        new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(deferred));
                    deferredProvider.Toggle();
                    deferredProvider.Toggle();
                    Assert.Equal([true, true], asked);
                    Assert.False(deferred.IsChecked);
                }
                finally
                {
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
            GoogleAccount.SignedInForTesting.Value = prevAccount;
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    [Fact]
    public async Task VaultSettingsSheet_worst_case_non_first_usb_mounted_vault_fits_4K_300pct_without_scrollbar_and_logs_fallback_letter()
    {
        var firstDir = Path.Combine(_root, "fit-first");
        var secondDir = Path.Combine(_root, "fit-second");
        CryptomatorVaultCreator.Create(firstDir, "password");
        CryptomatorVaultCreator.Create(secondDir, "password");

        var first = new VaultProfile
        {
            Id = "fit-1",
            Name = "FirstVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "fit-1-" + Guid.NewGuid().ToString("N"),
            DrivePath = "/My Drive/CryptDrive/FirstVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "FirstVault")
        };
        var second = new VaultProfile
        {
            Id = "fit-2-" + Guid.NewGuid().ToString("N")[..8],
            Name = "SecondWorstCaseVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "fit-2-" + Guid.NewGuid().ToString("N"),
            // Top-level My Drive path triggers "「CryptDrive」フォルダーへ移す" alongside "いちばん上に移す".
            DrivePath = "/My Drive/SecondWorstCaseVault",
            ExplorerSync = true,
            SyncFolder = Path.Combine(_root, "explorer", "SecondWorstCaseVault"),
            UsbDriveMount = true,
            UsbDriveLetter = "Z",
            UsbAllowOtherSessions = false
        };
        VaultStorage.Register(new WindowPagesTests.DriveFolder(first.EncryptedFolder, firstDir));
        VaultStorage.Register(new WindowPagesTests.DriveFolder(second.EncryptedFolder, secondDir));

        var prevSettings = AppSettings.PathForTesting.Value;
        var prevAccount = GoogleAccount.SignedInForTesting.Value;
        var prevLicensed = StoreLicense.LicensedForTesting.Value;
        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMount = DokanUsbDriveProvider.MountDriveForTesting.Value;
        var prevSkipIcons = DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value;
        var prevOut = Console.Out;

        AppSettings.PathForTesting.Value = Path.Combine(_root, "fit-settings.json");
        new AppSettings { Vaults = [first, second] }.Save();
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        StoreLicense.LicensedForTesting.Value = true;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = letter => letter == 'X' ? DokanStatus.Success : DokanStatus.DriveLetterError;

        var logWriter = new StringWriter();
        Console.SetOut(logWriter);
        var (backend, _) = CreateTestBackend();
        try
        {
            await using (backend)
            {
                using var provider = new DokanUsbDriveProvider(backend, second.Id, second.Name, preferredDriveLetter: "Z");
                provider.Start();
                Assert.Equal('X', provider.MountedLetter);
                Assert.Contains("preferred virtual USB drive letter Z: is occupied; mounted on X: instead.", logWriter.ToString());

                try
                {
                    OnSta(() =>
                    {
                        Loc.SetForTesting(Loc.Source);
                        var window = new CryptDriveWindow(_ => null, () => []) { ThemeMode = ThemeMode.Light };
                        try
                        {
                            var dialog = window.BuildVaultSettingsWindow(second.Id);
                            Assert.NotNull(dialog);
                            try
                            {
                                var openUsb = FindByAutomationId<Button>(dialog!, "OpenUsbDriveButton");
                                var scroll = FindByAutomationId<ScrollViewer>(dialog!, "VaultSettingsScroll");
                                Assert.NotNull(openUsb);
                                Assert.NotNull(scroll);
                                Assert.Equal("X: を開く", openUsb!.Content as string);

                                var root = (FrameworkElement)dialog!.Content;
                                root.Measure(new Size(dialog.Width, double.PositiveInfinity));
                                var desiredHeight = root.DesiredSize.Height;
                                output.WriteLine($"Worst-case VaultSettingsSheet height (non-first + MoveIntoDriveCloudFolder + OpenUsbDriveButton + DangerTransferNote): {desiredHeight:0.0} DIP");
                                Assert.True(desiredHeight <= 635, $"Worst-case VaultSettingsSheet height {desiredHeight:0.0} > 635 DIP");

                                // Both 4K @ 300% (work area 672 DIP -> MaxHeight 656/640 DIP) and 1080p @ 150% show zero scrollbar.
                                const double budgetDip = 640;
                                root.Measure(new Size(dialog.Width, budgetDip));
                                root.Arrange(new Rect(0, 0, dialog.Width, root.DesiredSize.Height));
                                root.UpdateLayout();
                                Assert.Equal(Visibility.Collapsed, scroll!.ComputedVerticalScrollBarVisibility);
                            }
                            finally { window.CloseVaultSettingsForTesting(); }
                        }
                        finally
                        {
                            window.AllowClose = true;
                            window.Close();
                        }
                    });
                }
                finally
                {
                    await provider.StopAsync();
                }
            }
        }
        finally
        {
            Console.SetOut(prevOut);
            DokanUsbDriveProvider.MountDriveForTesting.Value = prevMount;
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = prevSkipIcons;
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
            StoreLicense.LicensedForTesting.Value = prevLicensed;
            GoogleAccount.SignedInForTesting.Value = prevAccount;
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    [Fact]
    public async Task LocalOfflineFolderForRemoval_DeleteVaultExplanation_and_RemoveSummary_respect_virtual_usb_and_deferred_fallback()
    {
        var missingSyncFolder = Path.Combine(_root, "never-created-sync-folder");
        var vault = new VaultProfile
        {
            Id = "usb-removal-" + Guid.NewGuid().ToString("N")[..8],
            Name = "UsbRemovalVault",
            EncryptedFolder = VaultStorage.GoogleDrivePrefix + "usb-rem-" + Guid.NewGuid().ToString("N"),
            DrivePath = "/My Drive/CryptDrive/UsbRemovalVault",
            ExplorerSync = true,
            SyncFolder = missingSyncFolder,
            UsbDriveMount = true,
            UsbDriveLetter = "W"
        };

        var prevDriver = DokanUsbDriveProvider.DriverInstalledForTesting.Value;
        var prevMount = DokanUsbDriveProvider.MountDriveForTesting.Value;
        var prevSkipIcons = DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value;
        DokanUsbDriveProvider.DriverInstalledForTesting.Value = true;
        DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
        DokanUsbDriveProvider.MountDriveForTesting.Value = letter => letter == 'W' ? DokanStatus.Success : DokanStatus.DriveLetterError;

        static string InlineText(TextBlock block) =>
            string.Concat(block.Inlines.Select(inline => inline is System.Windows.Documents.Run run ? run.Text : "\n"));

        var (backend, _) = CreateTestBackend();
        try
        {
            await using (backend)
            {
                using var provider = new DokanUsbDriveProvider(backend, vault.Id, vault.Name, preferredDriveLetter: "W");
                provider.Start();
                Assert.Equal('W', provider.MountedLetter);
                try
                {
                    OnSta(() =>
                    {
                        Loc.SetForTesting(Loc.Source);
                        // Pure Virtual USB vault with no local SyncFolder on disk: no local offline folder is claimed.
                        Assert.Null(CryptDriveWindow.LocalOfflineFolderForRemoval(vault));

                        var explanation = CryptDriveWindow.DeleteVaultExplanation(vault);
                        Assert.Contains("W:\\", explanation);
                        Assert.Contains("・このPC上：一覧と自動解錠キーを削除します。", explanation);
                        Assert.DoesNotContain("オフラインデータを含む", explanation);
                        Assert.DoesNotContain(missingSyncFolder, explanation);

                        var removeSummary = CryptDriveWindow.RemoveSummary(vault);
                        var pcText = InlineText(FindByAutomationId<TextBlock>(removeSummary, "RemoveSummaryPc")!);
                        Assert.Contains(Loc.T("CryptDrive の一覧と自動解錠キーを削除します。"), pcText);
                        Assert.DoesNotContain("W:\\", pcText);
                        Assert.DoesNotContain("オフラインデータ", pcText);
                        Assert.DoesNotContain(missingSyncFolder, pcText);

                        var accountSummary = CryptDriveWindow.AccountRemoveSummary([vault]);
                        var accountPcText = InlineText(FindByAutomationId<TextBlock>(accountSummary, "RemoveSummaryPc")!);
                        Assert.Contains(Loc.T("このPCのログイン情報、登録中の保管庫一覧、および自動解錠キーをすべて削除します。"), accountPcText);
                        Assert.DoesNotContain("W:\\", accountPcText);
                        Assert.DoesNotContain("オフラインデータ", accountPcText);
                        Assert.DoesNotContain(missingSyncFolder, accountPcText);

                        // If an existing local SyncFolder still exists on disk, DeleteVaultExplanation names both W:\ and SyncFolder,
                        // while RemoveSummary lists only the real local offline SyncFolder (not W:\).
                        Directory.CreateDirectory(missingSyncFolder);
                        Assert.Equal(missingSyncFolder, CryptDriveWindow.LocalOfflineFolderForRemoval(vault));
                        var bothExplanation = CryptDriveWindow.DeleteVaultExplanation(vault);
                        Assert.Contains($"W:\\ / {missingSyncFolder}", bothExplanation);
                        Assert.Contains("オフラインデータを含む", bothExplanation);

                        var existingRemoveText = InlineText(FindByAutomationId<TextBlock>(CryptDriveWindow.RemoveSummary(vault), "RemoveSummaryPc")!);
                        Assert.Contains(missingSyncFolder, existingRemoveText);
                        Assert.DoesNotContain("W:\\", existingRemoveText);
                    });
                }
                finally
                {
                    await provider.StopAsync();
                }

                // When unmounted and SyncFolder is absent:
                // 1) Pure Virtual USB vault shows pending Virtual USB label in DeleteVaultExplanation without offline-folder claim;
                // 2) Deferred Explorer fallback (hasActiveExplorerProvider: true, mountedLetter: null) shows SyncFolder.
                Directory.Delete(missingSyncFolder, recursive: true);
                OnSta(() =>
                {
                    Loc.SetForTesting(Loc.Source);
                    Assert.Null(CryptDriveWindow.LocalOfflineFolderForRemoval(vault));
                    var unmountedExplanation = CryptDriveWindow.DeleteVaultExplanation(vault);
                    Assert.Contains("仮想 USB ドライブ（解錠時にマウント）", unmountedExplanation);
                    Assert.Contains("・このPC上：一覧と自動解錠キーを削除します。", unmountedExplanation);
                    Assert.DoesNotContain(missingSyncFolder, unmountedExplanation);

                    Assert.Equal(missingSyncFolder, CryptDriveWindow.LocalOfflineFolderForRemoval(vault, hasActiveExplorerProvider: true));
                    var deferredExplanation = CryptDriveWindow.DeleteVaultExplanation(vault, hasActiveExplorerProvider: true);
                    Assert.Contains(missingSyncFolder, deferredExplanation);
                    Assert.Contains("オフラインデータを含む", deferredExplanation);
                    Assert.DoesNotContain("仮想 USB ドライブ（解錠時にマウント）", deferredExplanation);

                    var deferredRemoveText = InlineText(FindByAutomationId<TextBlock>(CryptDriveWindow.RemoveSummary(vault, hasActiveExplorerProvider: true), "RemoveSummaryPc")!);
                    Assert.Contains(missingSyncFolder, deferredRemoveText);

                    var deferredAccountText = InlineText(FindByAutomationId<TextBlock>(CryptDriveWindow.AccountRemoveSummary([vault], id => id == vault.Id), "RemoveSummaryPc")!);
                    Assert.Contains(missingSyncFolder, deferredAccountText);
                });
            }
        }
        finally
        {
            DokanUsbDriveProvider.MountDriveForTesting.Value = prevMount;
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = prevSkipIcons;
            DokanUsbDriveProvider.DriverInstalledForTesting.Value = prevDriver;
        }
    }

    [Fact]
    public void VaultExplorer_UIA_SelectionItemPattern_navigates_refresh_and_collapse_stay_and_deleted_folder_shows_not_found()
    {
        var vaultDir = Path.Combine(_root, "uia-tree-vault");
        CryptomatorVaultCreator.Create(vaultDir, "password");
        var key = VaultKeys.UnlockWithPassword(vaultDir, "password");
        using (var open = new NativeVault(vaultDir, key))
        {
            open.CreateDirectory("Alpha");
            open.CreateDirectory("Alpha/Sub");
            open.CreateDirectory("Beta");
        }
        var vault = new VaultProfile
        {
            Id = "uia-tree-" + Guid.NewGuid().ToString("N")[..8],
            Name = "UiaTreeVault",
            EncryptedFolder = vaultDir,
            DrivePath = "/My Drive/CryptDrive/UiaTreeVault",
            ExplorerSync = false
        };

        var prevSettings = AppSettings.PathForTesting.Value;
        AppSettings.PathForTesting.Value = Path.Combine(_root, "uia-tree-settings.json");
        new AppSettings { Vaults = [vault] }.Save();

        try
        {
            OnSta(() =>
            {
                Loc.SetForTesting(Loc.Source);
                NativeUnlock.Unlock(vault, key, remember: false);
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => { },
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id)
                {
                    ThemeMode = ThemeMode.Light,
                    ShowActivated = false,
                    AnimateTabsForTesting = false
                };
                try
                {
                    static void PumpUntil(Func<bool> done, string what)
                    {
                        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
                        while (!done() && DateTime.UtcNow < deadline)
                        {
                            var frame = new DispatcherFrame();
                            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
                            Dispatcher.PushFrame(frame);
                            Thread.Sleep(5);
                        }
                        Assert.True(done(), what);
                    }
                    static void WaitTask(Task task, string what)
                    {
                        PumpUntil(() => task.IsCompleted, what);
                        task.GetAwaiter().GetResult();
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
                        Dispatcher.PushFrame(frame);
                    }
                    static IEnumerable<TreeViewItem> AllTreeItems(ItemsControl parent)
                    {
                        foreach (var item in parent.Items.OfType<TreeViewItem>())
                        {
                            yield return item;
                            foreach (var child in AllTreeItems(item)) yield return child;
                        }
                    }

                    var top = new ExplorerLocation(vault.Id, "");
                    var alpha = new ExplorerLocation(vault.Id, "Alpha");
                    var sub = new ExplorerLocation(vault.Id, "Alpha/Sub");
                    var beta = new ExplorerLocation(vault.Id, "Beta");

                    WaitTask(window.LoadForTesting(), "initial load");

                    var rootContent = (FrameworkElement)window.Content;
                    rootContent.Measure(new Size(VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
                    rootContent.Arrange(new Rect(0, 0, VaultExplorerWindow.DefaultWidth, VaultExplorerWindow.DefaultHeight));
                    rootContent.UpdateLayout();
                    var layoutFrame = new DispatcherFrame();
                    Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => layoutFrame.Continue = false);
                    Dispatcher.PushFrame(layoutFrame);

                    WaitTask(window.ExpandInTreeForTesting(top), "expand vault root");

                    TreeViewItem Node(ExplorerLocation loc) =>
                        AllTreeItems(window.TreeForTesting).Single(item =>
                            item.Tag is not null
                            && item.Tag.GetType().GetProperty("Location")!.GetValue(item.Tag) is ExplorerLocation at
                            && at == loc);

                    // 1. UIA ISelectionItemProvider.Select() via CreatePeerForElement navigates the pane to Alpha, Beta, and Alpha/Sub.
                    var alphaNode = Node(alpha);
                    var alphaSelect = Assert.IsAssignableFrom<System.Windows.Automation.Provider.ISelectionItemProvider>(
                        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(alphaNode));
                    alphaSelect.Select();
                    PumpUntil(() => window.LocationForTesting == alpha, "UIA Select() navigates to Alpha");

                    var betaNode = Node(beta);
                    var betaSelect = Assert.IsAssignableFrom<System.Windows.Automation.Provider.ISelectionItemProvider>(
                        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(betaNode));
                    betaSelect.Select();
                    PumpUntil(() => window.LocationForTesting == beta, "UIA Select() navigates to Beta");

                    WaitTask(window.ExpandInTreeForTesting(alpha), "expand Alpha");
                    var subNode = Node(sub);
                    var subSelect = Assert.IsAssignableFrom<System.Windows.Automation.Provider.ISelectionItemProvider>(
                        System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(subNode));
                    subSelect.Select();
                    PumpUntil(() => window.LocationForTesting == sub, "UIA Select() navigates to Alpha/Sub");
                    PumpUntil(() => window.TreeSelectedForTesting == sub, "Sub selected in tree");

                    // 2. Refreshing the parent tree folder (Items.Clear() + repopulate) while viewing Alpha/Sub must NOT navigate away.
                    WaitTask(window.RefreshTreeFolderForTesting(alpha), "refresh parent tree folder Alpha");
                    Assert.Equal(sub, window.LocationForTesting);
                    PumpUntil(() => window.TreeSelectedForTesting == sub, "Sub remains selected after parent refresh");

                    // 3. Collapsing an expanded ancestor node while viewing a child folder must NOT navigate away.
                    alphaNode = Node(alpha);
                    alphaNode.IsExpanded = false;
                    PumpUntil(() => window.TreeSelectedForTesting == alpha, "collapse moves tree mark to Alpha");
                    Assert.Equal(sub, window.LocationForTesting);

                    // 4. When the open folder is deleted (not replaced), refreshing moves to parent with the localized "not found" message (no hardcoded brackets).
                    using (var open = new NativeVault(vaultDir, key))
                        open.Delete("Alpha/Sub");
                    WaitTask(window.RefreshForTesting(), "refresh after delete");
                    PumpUntil(() => window.LocationForTesting == alpha, "moves up to parent Alpha after delete");
                    Assert.Contains(Loc.T("このフォルダーが見つかりません。移動または削除された可能性があります。"), window.NoticeForTesting.Status);
                    Assert.DoesNotContain("「Sub」", window.NoticeForTesting.Status);
                    Assert.DoesNotContain("別のフォルダーに置き換わったため", window.NoticeForTesting.Status);
                }
                finally
                {
                    window.Close();
                    NativeUnlock.Lock(vault);
                }
            });
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [Fact]
    public void PruneStaleCleanTestFolders_respects_active_sandbox_long_paths_and_never_traverses_reparse_points()
    {
        var tempRoot = Path.Combine(_root, "clean-prune-temp");
        var staleDir = Path.Combine(tempRoot, "cryptdrive-clean-test-20261201-000000-000");
        var unmarkedStaleDir = Path.Combine(tempRoot, "cryptdrive-clean-test-20261201-000000-002");
        var freshDir = Path.Combine(tempRoot, "cryptdrive-clean-test-20261217-235959-999");
        var unrelatedDir = Path.Combine(tempRoot, "unrelated-folder");
        var externalTarget = Path.Combine(_root, "external-junction-target");
        Directory.CreateDirectory(staleDir);
        Directory.CreateDirectory(unmarkedStaleDir);
        Directory.CreateDirectory(freshDir);
        Directory.CreateDirectory(unrelatedDir);
        Directory.CreateDirectory(externalTarget);
        File.WriteAllText(Path.Combine(staleDir, Program.CleanTestOwnershipMarkerFile), "CryptDrive --dev-clean sandbox");
        File.WriteAllText(Path.Combine(freshDir, Program.CleanTestOwnershipMarkerFile), "CryptDrive --dev-clean sandbox");
        var sentinelFile = Path.Combine(externalTarget, "do-not-delete.txt");
        File.WriteAllText(sentinelFile, "keep-me");

        // Create a deep > 260-char read-only file inside staleDir to verify \\?\ long-path attribute clear & delete.
        var deep = FileHandles.LongPath(Path.Combine(staleDir, new string('a', 90), new string('b', 90), new string('c', 90)));
        Directory.CreateDirectory(deep);
        var deepFile = Path.Combine(deep, "long-name.c9r");
        File.WriteAllText(deepFile, "stale");
        File.SetAttributes(deepFile, FileAttributes.ReadOnly);

        // Create a directory junction inside a second stale folder pointing to externalTarget and lock the junction stub
        // so deleting the reparse stub itself fails; PruneStaleCleanTestFolders must NEVER traverse into externalTarget.
        var junctionStaleDir = Path.Combine(tempRoot, "cryptdrive-clean-test-20261201-000000-001");
        Directory.CreateDirectory(junctionStaleDir);
        File.WriteAllText(Path.Combine(junctionStaleDir, Program.CleanTestOwnershipMarkerFile), "CryptDrive --dev-clean sandbox");
        var junctionPath = Path.Combine(junctionStaleDir, "link-to-outside");
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{junctionPath}\" \"{externalTarget}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        })!)
        {
            mklink.WaitForExit(5000);
            Assert.Equal(0, mklink.ExitCode);
        }
        Assert.True((File.GetAttributes(junctionPath) & FileAttributes.ReparsePoint) != 0);

        Directory.SetLastWriteTimeUtc(staleDir, DateTime.UtcNow.AddHours(-3));
        Directory.SetLastWriteTimeUtc(unmarkedStaleDir, DateTime.UtcNow.AddHours(-3));
        Directory.SetLastWriteTimeUtc(junctionStaleDir, DateTime.UtcNow.AddHours(-3));
        Directory.SetLastWriteTimeUtc(unrelatedDir, DateTime.UtcNow.AddHours(-5));
        Directory.SetLastWriteTimeUtc(freshDir, DateTime.UtcNow.AddMinutes(-10));

        // 1. When any sandbox is active, pruning skips everything.
        Program.PruneStaleCleanTestFolders(tempRoot, TimeSpan.FromHours(2), hasActiveSandbox: () => true);
        Assert.True(Directory.Exists(staleDir));
        Assert.True(Directory.Exists(unmarkedStaleDir));
        Assert.True(Directory.Exists(junctionStaleDir));

        // 2. When no sandbox is active, staleDir (including deep > 260-char read-only file) is deleted, while an unmarked
        //    directory is never touched and a locked junction stub NEVER causes traversal into externalTarget.
        const uint FILE_READ_ATTRIBUTES = 0x80;
        const uint FILE_SHARE_READ_WRITE = 0x1 | 0x2; // omit FILE_SHARE_DELETE so Directory.Delete on the stub fails
        const uint OPEN_EXISTING = 3;
        const uint FILE_FLAG_BACKUP_SEMANTICS_AND_REPARSE = 0x02000000 | 0x00200000;
        using (var lockedStub = CreateFileW(
            junctionPath,
            FILE_READ_ATTRIBUTES,
            FILE_SHARE_READ_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            FILE_FLAG_BACKUP_SEMANTICS_AND_REPARSE,
            IntPtr.Zero))
        {
            Assert.False(lockedStub.IsInvalid);
            Program.PruneStaleCleanTestFolders(tempRoot, TimeSpan.FromHours(2), hasActiveSandbox: () => false);
        }

        Assert.False(Directory.Exists(staleDir));
        Assert.True(Directory.Exists(unmarkedStaleDir));
        Assert.True(Directory.Exists(freshDir));
        Assert.True(Directory.Exists(unrelatedDir));
        Assert.True(File.Exists(sentinelFile), "PruneStaleCleanTestFolders must never traverse into a reparse point even when deleting the reparse stub fails.");
        Assert.Equal("keep-me", File.ReadAllText(sentinelFile));

        // Clean up the unlocked junction stub safely (non-recursive).
        if (Directory.Exists(junctionPath))
            Directory.Delete(junctionPath, recursive: false);
    }

    [Fact]
    public async Task Dokan_drive_round_trip_counts_for_create_rename_and_copyfileex()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("dokan-rt-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "rt-page-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        var fullFolderLists = 0;
        drive.Before = request =>
        {
            var uri = request.RequestUri!;
            if (request.Method == HttpMethod.Get && uri.AbsolutePath.EndsWith("/files", StringComparison.Ordinal))
            {
                var q = System.Web.HttpUtility.ParseQueryString(uri.Query)["q"] ?? "";
                if (!q.Contains(" and name = ", StringComparison.Ordinal))
                    Interlocked.Increment(ref fullFolderLists);
            }
            return Task.CompletedTask;
        };

        using var vault = new NativeVault(storage, rawKey);
        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "Drive RT Vault", cts.Token);

        // 0. Warm root directory once.
        var rootInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out _, rootInfo));
        ops.Cleanup("\\", rootInfo);
        ops.CloseFile("\\", rootInfo);

        // 1. 0-byte CreateNew + Cleanup: at most 2 Drive HTTP requests (Asked.NowAsync name query + POST upload) and 0 full-folder files.list.
        var reqBeforeCreate = Volatile.Read(ref drive.Requests);
        var fullListsBeforeCreate = Volatile.Read(ref fullFolderLists);
        var createInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\new.txt", DokanFileAccess.GenericWrite, FileShare.None, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, createInfo));
        ops.Cleanup("\\new.txt", createInfo);
        ops.CloseFile("\\new.txt", createInfo);

        var createRequests = Volatile.Read(ref drive.Requests) - reqBeforeCreate;
        var createFullLists = Volatile.Read(ref fullFolderLists) - fullListsBeforeCreate;
        Assert.True(createRequests <= 2, $"Expected <= 2 Drive requests for 0-byte CreateNew+Cleanup, got {createRequests}.");
        Assert.Equal(0, createFullLists);

        // 2. Immediate MoveFile rename (\new.txt -> \renamed.txt) + follow-up FindFiles("\\"):
        //    at most 2 Drive HTTP requests (Asked.NowAsync target check + PATCH rename), 0 full-folder files.list,
        //    and ops.DirectoryListCalls does not increment on the follow-up FindFiles.
        var reqBeforeRename = Volatile.Read(ref drive.Requests);
        var fullListsBeforeRename = Volatile.Read(ref fullFolderLists);
        var dirListsBeforeRename = ops.DirectoryListCalls;
        var renameInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\new.txt", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, renameInfo));
        Assert.Equal(DokanResult.Success, ops.MoveFile("\\new.txt", "\\renamed.txt", replace: false, renameInfo));
        ops.Cleanup("\\renamed.txt", renameInfo);
        ops.CloseFile("\\renamed.txt", renameInfo);

        var findInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, findInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var afterRenameEntries, findInfo));
        ops.Cleanup("\\", findInfo);
        ops.CloseFile("\\", findInfo);

        var renameRequests = Volatile.Read(ref drive.Requests) - reqBeforeRename;
        var renameFullLists = Volatile.Read(ref fullFolderLists) - fullListsBeforeRename;
        Assert.InRange(renameRequests, 1, 2);
        Assert.Equal(0, renameFullLists);
        Assert.Equal(dirListsBeforeRename, ops.DirectoryListCalls);
        Assert.Contains(afterRenameEntries, e => e.FileName == "renamed.txt");
        Assert.DoesNotContain(afterRenameEntries, e => e.FileName == "new.txt");
        Assert.NotNull(await backend.CurrentFileAsync("renamed.txt"));
        Assert.Null(await backend.CurrentFileAsync("new.txt"));

        // 3. CopyFileEx sequence: CreateFile(Create) -> SetEndOfFile(64 KiB) -> WriteFile(64 KiB) eager commit
        //    -> SetFileTime(customUtc) -> Cleanup: at most 3 Drive HTTP requests total and preserves customUtc.
        var payload = RandomNumberGenerator.GetBytes(64 * 1024);
        var customUtc = new DateTime(2024, 7, 19, 8, 9, 10, DateTimeKind.Utc);
        var reqBeforeCopy = Volatile.Read(ref drive.Requests);
        var fullListsBeforeCopy = Volatile.Read(ref fullFolderLists);

        var copyInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\copied.bin", DokanFileAccess.GenericWrite, FileShare.None, FileMode.Create, FileOptions.None, FileAttributes.Normal, copyInfo));
        Assert.Equal(DokanResult.Success, ops.SetEndOfFile("\\copied.bin", payload.Length, copyInfo));
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\copied.bin", payload, out var written, 0, copyInfo));
        Assert.Equal(payload.Length, written);
        Assert.Equal(DokanResult.Success, ops.SetFileTime("\\copied.bin", null, null, customUtc, copyInfo));
        ops.Cleanup("\\copied.bin", copyInfo);
        ops.CloseFile("\\copied.bin", copyInfo);

        var copyRequests = Volatile.Read(ref drive.Requests) - reqBeforeCopy;
        var copyFullLists = Volatile.Read(ref fullFolderLists) - fullListsBeforeCopy;
        Assert.True(copyRequests <= 3, $"Expected <= 3 Drive requests for CopyFileEx sequence, got {copyRequests}.");
        Assert.Equal(0, copyFullLists);

        var statInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\copied.bin", DokanFileAccess.ReadAttributes, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, statInfo));
        Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\copied.bin", out var fileInfo, statInfo));
        ops.Cleanup("\\copied.bin", statInfo);
        ops.CloseFile("\\copied.bin", statInfo);
        Assert.Equal(payload.Length, fileInfo.Length);
        Assert.NotNull(fileInfo.LastWriteTime);
        Assert.Equal(customUtc, fileInfo.LastWriteTime!.Value.ToUniversalTime());

        var current = await backend.CurrentFileAsync("copied.bin");
        Assert.NotNull(current);
        Assert.Equal(customUtc, current!.ModifiedUtc.UtcDateTime);
    }

    [Fact]
    public async Task DriveApi_pins_UploadBase_to_HTTP11_while_keeping_Base_on_HTTP20()
    {
        using var drive = new MemoryDrive();
        var seen = new List<(string Url, HttpMethod Method, Version Version, HttpVersionPolicy Policy)>();
        drive.Before = request =>
        {
            lock (seen)
                seen.Add((request.RequestUri!.AbsoluteUri, request.Method, request.Version, request.VersionPolicy));
            return Task.CompletedTask;
        };

        var api = new DriveApi(_ => Task.FromResult("token"), drive)
        {
            RetryDelay = TimeSpan.FromMilliseconds(1),
            ChunkSize = 2 * 1024 * 1024
        };

        // Small multipart upload (<= SmallUpload) on UploadBase -> HTTP/1.1.
        var smallBytes = RandomNumberGenerator.GetBytes(4096);
        var smallItem = await api.UploadAsync(MemoryDrive.RootId, "small.c9r", smallBytes.Length, null,
            stream => stream.WriteAsync(smallBytes).AsTask(), CancellationToken.None);

        // Large resumable upload (> SmallUpload: POST session + multiple PUT chunks) on UploadBase -> HTTP/1.1.
        var largeBytes = RandomNumberGenerator.GetBytes(DriveApi.SmallUpload + 64 * 1024);
        var largeItem = await api.UploadAsync(MemoryDrive.RootId, "large.c9r", largeBytes.Length, null,
            stream => stream.WriteAsync(largeBytes).AsTask(), CancellationToken.None);

        // Base API calls (GetAsync, ListAsync, SetModifiedTimeAsync) -> HTTP/2.0.
        Assert.NotNull(await api.GetAsync(smallItem.Id, CancellationToken.None));
        Assert.NotEmpty(await api.ListAsync(MemoryDrive.RootId, CancellationToken.None));
        var targetUtc = new DateTime(2025, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        var touched = await api.SetModifiedTimeAsync(largeItem.Id, targetUtc, CancellationToken.None);
        Assert.Equal(targetUtc, touched.ModifiedUtc);

        var uploadRequests = seen.Where(r => r.Url.StartsWith("https://www.googleapis.com/upload/drive/v3", StringComparison.Ordinal)).ToList();
        var baseRequests = seen.Where(r => r.Url.StartsWith("https://www.googleapis.com/drive/v3", StringComparison.Ordinal)).ToList();

        // Expect: 1 multipart POST + 1 resumable POST + >= 3 resumable PUT chunks (5 MiB + 64 KiB at 2 MiB chunk size).
        Assert.True(uploadRequests.Count >= 5, $"Expected >= 5 upload requests, got {uploadRequests.Count}.");
        Assert.Contains(uploadRequests, r => r.Method == HttpMethod.Post && r.Url.Contains("uploadType=multipart", StringComparison.Ordinal));
        Assert.Contains(uploadRequests, r => r.Method == HttpMethod.Post && r.Url.Contains("uploadType=resumable", StringComparison.Ordinal));
        Assert.Contains(uploadRequests, r => r.Method == HttpMethod.Put && r.Url.Contains("upload_id=", StringComparison.Ordinal));
        Assert.All(uploadRequests, r =>
        {
            Assert.Equal(HttpVersion.Version11, r.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, r.Policy);
        });

        // Expect: GetAsync + ListAsync + SetModifiedTimeAsync all on Base with HTTP/2.0.
        Assert.Equal(3, baseRequests.Count);
        Assert.All(baseRequests, r =>
        {
            Assert.Equal(HttpVersion.Version20, r.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, r.Policy);
        });
    }

    [Fact]
    public async Task DriveVaultStorage_SetModifiedTime_returns_Conflict_when_item_deleted_or_trashed_within_2s()
    {
        using var drive = new MemoryDrive();
        var methods = new List<HttpMethod>();
        var recording = false;
        drive.Before = request =>
        {
            if (Volatile.Read(ref recording))
            {
                lock (methods) methods.Add(request.Method);
            }
            return Task.CompletedTask;
        };

        var location = VaultStorage.GoogleDriveLocation("mtime-conflict-" + Guid.NewGuid().ToString("N"));
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "mtime-conflict-token.txt")
        };

        // Case A: Permanently removed (404 on PATCH) while _checkedAt is < 2s fresh (0 GET + 1 PATCH).
        var deletedBytes = Encoding.UTF8.GetBytes("will-be-deleted");
        var entryA = await storage.WriteConfirmedAsync("deleted.c9r", deletedBytes.Length, DateTime.UtcNow,
            stream => stream.WriteAsync(deletedBytes).AsTask(), CancellationToken.None);
        Assert.NotNull(entryA);
        lock (drive.Items)
            Assert.True(drive.Items.Remove(entryA!.ObjectId!));

        var targetA = new StorageTarget("deleted.c9r", entryA!.ObjectId, entryA.ParentId, "deleted.c9r", entryA.Version);
        lock (methods) methods.Clear();
        Volatile.Write(ref recording, true);
        var resultA = await storage.MutateAsync(targetA, new StorageMutation.SetModifiedTime(new DateTime(2024, 1, 2, 3, 4, 5, DateTimeKind.Utc)), CancellationToken.None);
        Volatile.Write(ref recording, false);
        Assert.Equal(MutationOutcome.Conflict, resultA.Outcome);
        Assert.Equal("gone", resultA.Detail);
        lock (methods)
        {
            Assert.DoesNotContain(HttpMethod.Get, methods);
            Assert.Single(methods, m => m == HttpMethod.Patch);
        }
        Assert.Null(await storage.FindAsync("deleted.c9r", CancellationToken.None));

        // Case B: Trashed remotely (PATCH returns trashed=true -> Landed throws StorageItemGoneException) while _checkedAt is < 2s fresh (0 GET + 1 PATCH).
        var trashedBytes = Encoding.UTF8.GetBytes("will-be-trashed");
        var entryB = await storage.WriteConfirmedAsync("trashed.c9r", trashedBytes.Length, DateTime.UtcNow,
            stream => stream.WriteAsync(trashedBytes).AsTask(), CancellationToken.None);
        Assert.NotNull(entryB);
        lock (drive.Items)
            drive.Items[entryB!.ObjectId!].Trashed = true;

        var targetB = new StorageTarget("trashed.c9r", entryB!.ObjectId, entryB.ParentId, "trashed.c9r", entryB.Version);
        lock (methods) methods.Clear();
        Volatile.Write(ref recording, true);
        var resultB = await storage.MutateAsync(targetB, new StorageMutation.SetModifiedTime(new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc)), CancellationToken.None);
        Volatile.Write(ref recording, false);
        Assert.Equal(MutationOutcome.Conflict, resultB.Outcome);
        Assert.Equal("gone", resultB.Detail);
        lock (methods)
        {
            Assert.DoesNotContain(HttpMethod.Get, methods);
            Assert.Single(methods, m => m == HttpMethod.Patch);
        }
        Assert.Null(await storage.FindAsync("trashed.c9r", CancellationToken.None));

        // Case C (B-1 / R2-C2): Overwritten remotely with same length (17B) within < 2s -> 0 GET + 1 PATCH, post-PATCH IsTarget detects pure MD5 mismatch and returns Conflict("changed").
        var originalBytes = Encoding.UTF8.GetBytes("original-bytes-v1");
        var entryC = await storage.WriteConfirmedAsync("overwritten.c9r", originalBytes.Length, DateTime.UtcNow,
            stream => stream.WriteAsync(originalBytes).AsTask(), CancellationToken.None);
        Assert.NotNull(entryC);
        var remoteBytes = Encoding.UTF8.GetBytes("replaced-bytes-v2");
        Assert.Equal(originalBytes.Length, remoteBytes.Length);
        drive.Overwrite(entryC!.ObjectId!, remoteBytes);

        var targetC = new StorageTarget("overwritten.c9r", entryC.ObjectId, entryC.ParentId, "overwritten.c9r", entryC.Version);
        lock (methods) methods.Clear();
        Volatile.Write(ref recording, true);
        var resultC = await storage.MutateAsync(targetC, new StorageMutation.SetModifiedTime(new DateTime(2024, 3, 4, 5, 6, 7, DateTimeKind.Utc)), CancellationToken.None);
        Volatile.Write(ref recording, false);
        Assert.Equal(MutationOutcome.Conflict, resultC.Outcome);
        Assert.Equal("changed", resultC.Detail);
        lock (methods)
        {
            Assert.DoesNotContain(HttpMethod.Get, methods);
            Assert.Single(methods, m => m == HttpMethod.Patch);
        }
        var liveC = await storage.FindAsync("overwritten.c9r", CancellationToken.None);
        Assert.NotNull(liveC);
        Assert.NotEqual(entryC.Version, liveC!.Version);
    }

    [Fact]
    public async Task MoveFile_in_case_colliding_folder_preserves_exact_size_and_keeps_sibling_visible()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("case-collision-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "case-collision-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        using (var upper = new MemoryStream(new byte[] { 0x41 }))
            await vault.WriteAsync("Foo", upper);
        using (var lower = new MemoryStream(new byte[] { 0x61, 0x62, 0x63 }))
            await vault.WriteAsync("foo", lower);

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "CaseCollisionVault", cts.Token);

        // Warm root cache with both "Foo" (1B) and "foo" (3B).
        var rootInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out _, rootInfo));
        ops.Cleanup("\\", rootInfo);
        ops.CloseFile("\\", rootInfo);

        // Rename "foo" (3B) -> "bar" via Dokan MoveFile.
        var moveInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\foo", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, moveInfo));
        Assert.Equal(DokanResult.Success, ops.MoveFile("\\foo", "\\bar", replace: false, moveInfo));
        ops.Cleanup("\\bar", moveInfo);
        ops.CloseFile("\\bar", moveInfo);

        // Verify FindFiles sees both "bar" (3 bytes) and surviving sibling "Foo" (1 byte).
        var afterInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, afterInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var entries, afterInfo));
        ops.Cleanup("\\", afterInfo);
        ops.CloseFile("\\", afterInfo);

        var bar = Assert.Single(entries, e => e.FileName == "bar");
        Assert.Equal(3, bar.Length);
        var survivingFoo = Assert.Single(entries, e => e.FileName == "Foo");
        Assert.Equal(1, survivingFoo.Length);
    }

    [Fact]
    public async Task NativeVault_EnsureDirectoryAsync_throws_without_writing_dir_marker_when_symlink_node_exists()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("symlink-guard-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "symlink-guard-token.txt")
        };
        string nodePath;
        using (var format = new CryptomatorFormat(rawKey))
        {
            var rootCipherDir = format.DirectoryPath("");
            await storage.CreateDirectoryAsync(rootCipherDir);
            var encName = format.EncryptName("link", "");
            nodePath = $"{rootCipherDir}/{encName}.c9r";
            await storage.CreateDirectoryAsync(nodePath);
            var targetBytes = Encoding.UTF8.GetBytes("target-symlink-payload");
            await storage.WriteAsync($"{nodePath}/symlink.c9r", targetBytes.Length, DateTime.UtcNow,
                stream => stream.WriteAsync(targetBytes).AsTask(), CancellationToken.None);
        }

        using var vault = new NativeVault(storage, rawKey);
        await Assert.ThrowsAsync<IOException>(() => vault.EnsureDirectoryAsync("link"));
        Assert.Null(await storage.FindAsync($"{nodePath}/dir.c9r", CancellationToken.None));
    }

    [Fact]
    public async Task NativeVaultBackend_MoveAsync_handles_remote_case_rename_and_remote_delete_or_trash_within_2s()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("move-edge-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "move-edge-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "move-edge-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);

        // 1. A06: Case-only MoveAsync("Foo.txt", "foo.txt") resolves live and returns true when another client already renamed it.
        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("case-only-body")))
            await backendA.PutFileAsync("Foo.txt", ms);
        await backendA.ListChildrenAsync("");

        await vaultB.MoveAsync("Foo.txt", "foo.txt");
        Assert.True(await backendA.MoveAsync("Foo.txt", "foo.txt"));
        Assert.NotNull(await backendA.CurrentFileAsync("foo.txt"));

        // 2. C-3: MoveAsync returns false (not 404 or StorageItemGoneException) when source is deleted or trashed within < 2s of listing.
        using (var msDel = new MemoryStream(Encoding.UTF8.GetBytes("will-vanish-404")))
            await backendA.PutFileAsync("vanish-404.txt", msDel);
        await backendA.ListChildrenAsync("");
        var delEntry = backendA.Index.Entries["vanish-404.txt"];
        Assert.NotNull(delEntry.ObjectId);
        lock (drive.Items)
            Assert.True(drive.Items.Remove(delEntry.ObjectId!));

        Assert.False(await backendA.MoveAsync("vanish-404.txt", "moved-404.txt"));
        Assert.False(backendA.Index.Entries.ContainsKey("vanish-404.txt"));

        using (var msTrash = new MemoryStream(Encoding.UTF8.GetBytes("will-vanish-trash")))
            await backendA.PutFileAsync("vanish-trash.txt", msTrash);
        await backendA.ListChildrenAsync("");
        var trashEntry = backendA.Index.Entries["vanish-trash.txt"];
        Assert.NotNull(trashEntry.ObjectId);
        lock (drive.Items)
            drive.Items[trashEntry.ObjectId!].Trashed = true;

        Assert.False(await backendA.MoveAsync("vanish-trash.txt", "moved-trash.txt"));
        Assert.False(backendA.Index.Entries.ContainsKey("vanish-trash.txt"));
    }

    [Fact]
    public async Task Round3_A01R2_PutFileAsync_after_remote_case_rename_overwrites_canonical_file()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a01-r2-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a01-r2-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a01-r2-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);

        using (var v1 = new MemoryStream(Encoding.UTF8.GetBytes("version-1")))
            await backendA.PutFileAsync("Foo.txt", v1);
        Assert.Null(await vaultA.ChangedDirectoriesAsync()); // initialize change feed token
        await backendA.ListChildrenAsync(""); // warms Index.Entries["Foo.txt"] and _listedAt[""]

        // Remote client renames "Foo.txt" -> "foo.txt"; feed invalidates _listedAt[""] via OnRemoteDirectoryChanged("").
        await vaultB.MoveAsync("Foo.txt", "foo.txt");
        var changed = await vaultA.ChangedDirectoriesAsync();
        Assert.NotNull(changed);
        Assert.Contains("", changed!);

        // Writing "Foo.txt" must NOT take a stale exact-index shortcut; it must overwrite "foo.txt" with zero duplicates.
        using (var v2 = new MemoryStream(Encoding.UTF8.GetBytes("version-2-updated")))
            await backendA.PutFileAsync("Foo.txt", v2);

        var liveEntries = await vaultB.ListAsync("");
        var single = Assert.Single(liveEntries);
        Assert.Equal("foo.txt", single.Name);
        using var readBack = new MemoryStream();
        await vaultB.ReadAsync("foo.txt", readBack);
        Assert.Equal("version-2-updated", Encoding.UTF8.GetString(readBack.ToArray()));
    }

    [Fact]
    public async Task Round3_A02R2_and_A02R3_case_colliding_dirs_and_peer_handles_stay_isolated()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a02-r2-r3-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a02-r2-r3-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("Foo");
        await vault.EnsureDirectoryAsync("foo");
        using (var sA = new MemoryStream(Encoding.UTF8.GetBytes("inside-upper-dir")))
            await vault.WriteAsync("Foo/a.txt", sA);
        using (var sB = new MemoryStream(Encoding.UTF8.GetBytes("inside-lower-dir")))
            await vault.WriteAsync("foo/b.txt", sB);
        using (var sUpper = new MemoryStream(Encoding.UTF8.GetBytes("UPPER-FILE-DATA")))
            await vault.WriteAsync("Foo.txt", sUpper);
        using (var sLower = new MemoryStream(Encoding.UTF8.GetBytes("lower-file-data")))
            await vault.WriteAsync("foo.txt", sLower);

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "CaseIsolationVault", cts.Token);

        // A02-R2: Ordinal _dirCache resolves both \Foo\a.txt and \foo\b.txt without colliding.
        var infoA = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Foo\\a.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, infoA));
        var bufA = new byte[64];
        Assert.Equal(DokanResult.Success, ops.ReadFile("\\Foo\\a.txt", bufA, out var readA, 0, infoA));
        Assert.Equal("inside-upper-dir", Encoding.UTF8.GetString(bufA, 0, readA));
        ops.Cleanup("\\Foo\\a.txt", infoA);
        ops.CloseFile("\\Foo\\a.txt", infoA);

        var infoB = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\foo\\b.txt", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, infoB));
        var bufB = new byte[64];
        Assert.Equal(DokanResult.Success, ops.ReadFile("\\foo\\b.txt", bufB, out var readB, 0, infoB));
        Assert.Equal("inside-lower-dir", Encoding.UTF8.GetString(bufB, 0, readB));
        ops.Cleanup("\\foo\\b.txt", infoB);
        ops.CloseFile("\\foo\\b.txt", infoB);

        // A02-R3: Two open read handles on \Foo.txt and \foo.txt; moving \Foo.txt -> \bar.txt must NOT redirect \foo.txt's handle.
        var openUpper = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Foo.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, openUpper));
        var openLower = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\foo.txt", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, openLower));

        var moveInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Foo.txt", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, moveInfo));
        Assert.Equal(DokanResult.Success, ops.MoveFile("\\Foo.txt", "\\bar.txt", replace: false, moveInfo));
        ops.Cleanup("\\bar.txt", moveInfo);
        ops.CloseFile("\\bar.txt", moveInfo);

        var lowerBuf = new byte[64];
        Assert.Equal(DokanResult.Success, ops.ReadFile("\\foo.txt", lowerBuf, out var lowerRead, 0, openLower));
        Assert.Equal("lower-file-data", Encoding.UTF8.GetString(lowerBuf, 0, lowerRead));

        var upperBuf = new byte[64];
        Assert.Equal(DokanResult.Success, ops.ReadFile("\\bar.txt", upperBuf, out var upperRead, 0, openUpper));
        Assert.Equal("UPPER-FILE-DATA", Encoding.UTF8.GetString(upperBuf, 0, upperRead));

        ops.Cleanup("\\foo.txt", openLower);
        ops.CloseFile("\\foo.txt", openLower);
        ops.Cleanup("\\bar.txt", openUpper);
        ops.CloseFile("\\bar.txt", openUpper);
    }

    [Fact]
    public async Task Round3_R2C1_and_A06R2_MoveAsync_does_not_rename_case_sibling_when_source_deleted_within_2s()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r2-c1-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r2-c1-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        using (var sUpper = new MemoryStream(Encoding.UTF8.GetBytes("keep-upper-sibling")))
            await vault.WriteAsync("Foo.txt", sUpper);
        using (var sLower = new MemoryStream(Encoding.UTF8.GetBytes("delete-lower-source")))
            await vault.WriteAsync("foo.txt", sLower);

        await using var backend = new NativeVaultBackend(vault);
        var listed = await backend.ListChildrenAsync("");
        var lowerEntry = Assert.Single(listed, e => e.Path == "foo.txt");
        Assert.NotNull(lowerEntry.ObjectId);

        // Delete "foo.txt" remotely within < 2s while sibling "Foo.txt" remains alive.
        lock (drive.Items)
            Assert.True(drive.Items.Remove(lowerEntry.ObjectId!));

        // R2-C1: MoveAsync("foo.txt", "bar.txt") must return false and must NOT rename "Foo.txt" to "bar.txt".
        Assert.False(await backend.MoveAsync("foo.txt", "bar.txt"));
        var afterMove = await vault.ListAsync("");
        var surviving = Assert.Single(afterMove);
        Assert.Equal("Foo.txt", surviving.Name);

        // A06-R2: Deleting "Foo.txt" remotely and moving via case-different "FOO.TXT" cleans stale index and returns false.
        var upperEntry = Assert.Single(listed, e => e.Path == "Foo.txt");
        lock (drive.Items)
            Assert.True(drive.Items.Remove(upperEntry.ObjectId!));
        Assert.False(await backend.MoveAsync("FOO.TXT", "baz.txt"));
        Assert.False(backend.Index.Entries.ContainsKey("Foo.txt"));
    }

    [Fact]
    public async Task Round4_A02R3a_R3C3_ancestor_case_collision_directory_move_does_not_redirect_sibling_dir_handle()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a02-r3a-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a02-r3a-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("D/Sub");
        await vault.EnsureDirectoryAsync("d/Sub");

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "AncestorCollisionVault", cts.Token);

        var lowerSubHandle = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\d\\Sub", DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, lowerSubHandle));

        var upperMoveHandle = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\D\\Sub", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, upperMoveHandle));
        Assert.Equal(DokanResult.Success, ops.MoveFile("\\D\\Sub", "\\D\\Moved", replace: false, upperMoveHandle));

        Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\d\\Sub", out var lowerInfo, lowerSubHandle));
        Assert.Equal("Sub", lowerInfo.FileName);
        Assert.Equal(DokanResult.Success, ops.GetFileInformation("\\D\\Moved", out var movedInfo, upperMoveHandle));
        Assert.Equal("Moved", movedInfo.FileName);

        ops.Cleanup("\\D\\Moved", upperMoveHandle);
        ops.CloseFile("\\D\\Moved", upperMoveHandle);
        ops.Cleanup("\\d\\Sub", lowerSubHandle);
        ops.CloseFile("\\d\\Sub", lowerSubHandle);
    }

    [Fact]
    public async Task Round4_R3C1_R3C2_ordinal_listedAt_prevents_duplicate_under_coexisting_case_sibling_dir()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r3-c2-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r3-c2-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("Foo");
        await vault.EnsureDirectoryAsync("foo");
        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("initial-v1")))
            await vault.WriteAsync("foo/Bar.txt", seed);

        await using var backend = new NativeVaultBackend(vault);
        await backend.ListChildrenAsync("Foo");

        using (var update = new MemoryStream(Encoding.UTF8.GetBytes("updated-v2")))
            await backend.PutFileAsync("foo/bar.txt", update);

        var children = await vault.ListAsync("foo");
        var single = Assert.Single(children);
        Assert.Equal("Bar.txt", single.Name);
        using var verify = new MemoryStream();
        await vault.ReadAsync("foo/Bar.txt", verify);
        Assert.Equal("updated-v2", Encoding.UTF8.GetString(verify.ToArray()));
    }

    [Fact]
    public async Task Round4_A06R2a_MoveAsync_retry_after_remote_case_rename_removes_stale_initial_index_entry()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a06-r2a-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a06-r2a-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a06-r2a-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);

        using (var ms = new MemoryStream(Encoding.UTF8.GetBytes("remote-rename-payload")))
            await backendA.PutFileAsync("Foo.txt", ms);
        await backendA.ListChildrenAsync("");
        Assert.True(backendA.Index.Entries.TryGetValue("Foo.txt", out var initial) && initial.Path == "Foo.txt");

        await vaultB.MoveAsync("Foo.txt", "foo.txt");

        Assert.True(await backendA.MoveAsync("Foo.txt", "Bar.txt"));
        Assert.False(backendA.Index.Entries.ContainsKey("Foo.txt"));
        Assert.True(backendA.Index.Entries.TryGetValue("Bar.txt", out var moved) && moved.Path == "Bar.txt");
    }

    [Fact]
    public async Task Round5_A06R4a_ListChildrenAsync_invalidates_case_sibling_listedAt_so_PutFileAsync_overwrites_canonical_child()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a06-r4a-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a06-r4a-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("Foo");
        await vault.EnsureDirectoryAsync("foo");
        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("report-v1")))
            await vault.WriteAsync("Foo/Report.txt", seed);

        await using var backend = new NativeVaultBackend(vault);
        await backend.ListChildrenAsync("Foo");
        await backend.ListChildrenAsync("foo");

        using (var update = new MemoryStream(Encoding.UTF8.GetBytes("report-v2-updated")))
            await backend.PutFileAsync("Foo/report.txt", update);

        var children = await vault.ListAsync("Foo");
        var single = Assert.Single(children);
        Assert.Equal("Report.txt", single.Name);
        using var verify = new MemoryStream();
        await vault.ReadAsync("Foo/Report.txt", verify);
        Assert.Equal("report-v2-updated", Encoding.UTF8.GetString(verify.ToArray()));
    }

    [Fact]
    public async Task Round5_A02R4b_MoveFile_across_case_sibling_folders_enforces_AlreadyExists_and_replace_without_SharingViolation()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a02-r4b-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a02-r4b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("Foo");
        await vault.EnsureDirectoryAsync("foo");
        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("existing-lower-x")))
            await vault.WriteAsync("foo/x.txt", seed);

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "CaseSiblingMoveVault", cts.Token);

        var draft = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\Foo\x.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, draft));
        var newPayload = Encoding.UTF8.GetBytes("replacement-from-upper-Foo");
        Assert.Equal(DokanResult.Success, ops.WriteFile(@"\Foo\x.txt", newPayload, out var written, 0, draft));
        Assert.Equal(newPayload.Length, written);

        Assert.Equal(DokanResult.AlreadyExists, ops.MoveFile(@"\Foo\x.txt", @"\foo\x.txt", replace: false, draft));
        using (var untouched = new MemoryStream())
        {
            await vault.ReadAsync("foo/x.txt", untouched);
            Assert.Equal("existing-lower-x", Encoding.UTF8.GetString(untouched.ToArray()));
        }

        Assert.Equal(DokanResult.Success, ops.MoveFile(@"\Foo\x.txt", @"\foo\x.txt", replace: true, draft));

        ops.Cleanup(@"\foo\x.txt", draft);
        ops.CloseFile(@"\foo\x.txt", draft);
        Assert.False(ops.HasActiveWrites);

        Assert.Empty(await vault.ListAsync("Foo"));
        var lowerChild = Assert.Single(await vault.ListAsync("foo"));
        Assert.Equal("x.txt", lowerChild.Name);
        using var verify = new MemoryStream();
        await vault.ReadAsync("foo/x.txt", verify);
        Assert.Equal(newPayload, verify.ToArray());
    }

    [Fact]
    public async Task Round6_A02R5b_activeWrites_ordinal_parent_overlay_and_empty_sibling_dir_delete_before_Cleanup()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("a02-r5b-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "a02-r5b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storage.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vault = new NativeVault(storage, rawKey);
        await vault.EnsureDirectoryAsync("Foo");
        await vault.EnsureDirectoryAsync("foo");
        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("existing-lower-x")))
            await vault.WriteAsync("foo/x.txt", seed);

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "CaseSiblingActiveOverlayVault", cts.Token);

        var draft = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\Foo\x.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, draft));
        var newPayload = Encoding.UTF8.GetBytes("replacement-from-upper-Foo");
        Assert.Equal(DokanResult.Success, ops.WriteFile(@"\Foo\x.txt", newPayload, out var written, 0, draft));
        Assert.Equal(newPayload.Length, written);

        Assert.Equal(DokanResult.Success, ops.MoveFile(@"\Foo\x.txt", @"\foo\x.txt", replace: true, draft));

        // BEFORE Cleanup/CloseFile on draft: \Foo must NOT show phantom "x.txt", while \foo DOES list "x.txt".
        var upperDirInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\Foo", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, upperDirInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles(@"\Foo", out var upperEntries, upperDirInfo));
        Assert.Empty(upperEntries);
        ops.Cleanup(@"\Foo", upperDirInfo);
        ops.CloseFile(@"\Foo", upperDirInfo);

        var lowerDirInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\foo", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, lowerDirInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles(@"\foo", out var lowerEntries, lowerDirInfo));
        var overlaid = Assert.Single(lowerEntries, e => e.FileName == "x.txt");
        Assert.Equal(newPayload.Length, overlaid.Length);
        ops.Cleanup(@"\foo", lowerDirInfo);
        ops.CloseFile(@"\foo", lowerDirInfo);

        // Empty \Foo must be deletable (DeleteDirectory + Cleanup DeletePending) while active handle on \foo\x.txt is still open.
        var delFoo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\Foo", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, delFoo));
        Assert.Equal(DokanResult.Success, ops.DeleteDirectory(@"\Foo", delFoo));
        delFoo.DeletePending = true;
        ops.Cleanup(@"\Foo", delFoo);
        ops.CloseFile(@"\Foo", delFoo);

        var remainingRoot = await vault.ListAsync("");
        var survivingDir = Assert.Single(remainingRoot);
        Assert.Equal("foo", survivingDir.Name);

        ops.Cleanup(@"\foo\x.txt", draft);
        ops.CloseFile(@"\foo\x.txt", draft);
        Assert.False(ops.HasActiveWrites);

        var lowerChild = Assert.Single(await vault.ListAsync("foo"));
        Assert.Equal("x.txt", lowerChild.Name);
        using var verify = new MemoryStream();
        await vault.ReadAsync("foo/x.txt", verify);
        Assert.Equal(newPayload, verify.ToArray());
    }

    [Fact]
    public async Task Round6_CR501_MoveAsync_noop_early_return_syncs_index_and_prevents_duplicate_PutFileAsync()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("c-r5-01-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "c-r5-01-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "c-r5-01-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);

        using (var v1 = new MemoryStream(Encoding.UTF8.GetBytes("initial-v1")))
            await backendA.PutFileAsync("Foo.txt", v1);
        await backendA.ListChildrenAsync("");
        Assert.True(backendA.Index.Entries.TryGetValue("Foo.txt", out var before) && before.Path == "Foo.txt");

        // Remote client renames "Foo.txt" -> "foo.txt" while backendA still has fresh root _listedAt (< 15s).
        await vaultB.MoveAsync("Foo.txt", "foo.txt");

        Assert.True(await backendA.MoveAsync("Foo.txt", "foo.txt"));
        Assert.True(backendA.Index.Entries.TryGetValue("foo.txt", out var afterMove) && afterMove.Path == "foo.txt");
        Assert.Contains("foo.txt", backendA.Index.Entries.Keys, StringComparer.Ordinal);

        // Subsequent PutFileAsync("Foo.txt") within 15s must overwrite "foo.txt" instead of creating a duplicate.
        using (var v2 = new MemoryStream(Encoding.UTF8.GetBytes("overwritten-v2")))
            await backendA.PutFileAsync("Foo.txt", v2);

        var liveRoot = await vaultB.ListAsync("");
        var single = Assert.Single(liveRoot);
        Assert.Equal("foo.txt", single.Name);
        using var verify = new MemoryStream();
        await vaultB.ReadAsync("foo.txt", verify);
        Assert.Equal("overwritten-v2", Encoding.UTF8.GetString(verify.ToArray()));
    }

    [Fact]
    public async Task Round7_AR601_CARBON01_Remote_directory_case_rename_evicts_stale_descendants_and_SetModifiedTimeAsync_recovers_live()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r7-ar601-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r7-ar601-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r7-ar601-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);

        using (var sx = new MemoryStream(Encoding.UTF8.GetBytes("child-x")))
            await backendA.PutFileAsync("Foo/x.txt", sx);
        using (var sy = new MemoryStream(Encoding.UTF8.GetBytes("child-y")))
            await backendA.PutFileAsync("Foo/y.txt", sy);

        Assert.Null(await backendA.ChangedDirectoriesAsync()); // initialize change feed token
        await backendA.ListChildrenAsync("");
        await backendA.ListChildrenAsync("Foo");

        Assert.True(backendA.Index.Entries.TryGetValue("Foo/x.txt", out var xBefore) && xBefore.Path == "Foo/x.txt");
        Assert.True(backendA.Index.Entries.TryGetValue("Foo/y.txt", out var yBefore) && yBefore.Path == "Foo/y.txt");
        Assert.True(backendA.Index.Entries.TryGetValue("Foo", out var dirBefore) && dirBefore.Path == "Foo");

        // Remote client renames directory "Foo" -> "foo", then backendA polls change feed (invalidating storage cache while stale Index.Entries remain).
        await vaultB.MoveAsync("Foo", "foo");
        var changed = await backendA.ChangedDirectoriesAsync();
        Assert.NotNull(changed);
        Assert.True(backendA.Index.Entries.TryGetValue("Foo/x.txt", out var xStale) && xStale.Path == "Foo/x.txt");
        Assert.True(backendA.Index.Entries.TryGetValue("Foo/y.txt", out var yStale) && yStale.Path == "Foo/y.txt");

        // (a) CARBON-01: SetModifiedTimeAsync("Foo/x.txt", ...) must recover live on "foo/x.txt" instead of failing with FileNotFoundException.
        var targetUtc = new DateTime(2026, 6, 15, 12, 34, 56, DateTimeKind.Utc);
        var touched = await backendA.SetModifiedTimeAsync("Foo/x.txt", targetUtc, expectedVersion: xBefore.Revision);
        Assert.NotNull(touched);
        Assert.Equal("foo/x.txt", touched!.Path);
        Assert.Equal(targetUtc, touched.ModifiedUtc.UtcDateTime);
        Assert.True(backendA.Index.Entries.TryGetValue("foo/x.txt", out var xAfter) && xAfter.Path == "foo/x.txt");
        Assert.Contains("foo/x.txt", backendA.Index.Entries.Keys, StringComparer.Ordinal);

        // (b) A-R6-01: MoveAsync("Foo", "foo") hits the no-op early return and sweeps stale ordinal descendant "Foo/y.txt"
        //     from Index.Entries while preserving canonical "foo/x.txt" and refreshing the directory key to "foo".
        Assert.True(backendA.Index.Entries.TryGetValue("Foo/y.txt", out var yStillStale) && yStillStale.Path == "Foo/y.txt");
        Assert.True(await backendA.MoveAsync("Foo", "foo"));
        Assert.False(backendA.Index.Entries.ContainsKey("Foo/y.txt"));
        Assert.True(backendA.Index.Entries.TryGetValue("foo/x.txt", out var xPreserved) && xPreserved.Path == "foo/x.txt");
        Assert.True(backendA.Index.Entries.TryGetValue("foo", out var dirAfter) && dirAfter.Path == "foo");
        Assert.Contains("foo", backendA.Index.Entries.Keys, StringComparer.Ordinal);
    }

    [Fact]
    public async Task Round7_CARBON02_UpsertCachedEntry_refreshes_FindFiles_display_casing_without_prior_remove()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r7-carbon02-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r7-carbon02-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r7-carbon02-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backendA, "CaseCasingVault", cts.Token);

        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("report-content")))
            await backendA.PutFileAsync("Report.txt", seed);
        Assert.Null(await backendA.ChangedDirectoriesAsync()); // initialize change feed token

        // Warm _dirCache[""] with "Report.txt" via FindFiles.
        var rootInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\", DokanFileAccess.ReadData, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var beforeEntries, rootInfo));
        Assert.Equal("Report.txt", Assert.Single(beforeEntries).FileName);

        // Open handle to \Report.txt while _dirCache[""] still holds "Report.txt".
        var fileInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Report.txt", DokanFileAccess.ReadAttributes | DokanFileAccess.WriteAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, fileInfo));

        // Remote client renames "Report.txt" -> "report.txt" and backendA sees the feed invalidation (while ops._dirCache[""] remains warm).
        await vaultB.MoveAsync("Report.txt", "report.txt");
        var changed = await backendA.ChangedDirectoriesAsync();
        Assert.NotNull(changed);

        // SetFileTime recovers live on "report.txt" and calls UpsertCachedEntry without a prior RemoveCachedEntry.
        var targetUtc = new DateTime(2026, 7, 20, 8, 15, 30, DateTimeKind.Utc);
        Assert.Equal(DokanResult.Success, ops.SetFileTime("\\Report.txt", null, null, targetUtc, fileInfo));

        // Cached FindFiles must immediately report exact lowercase "report.txt".
        Assert.Equal(DokanResult.Success, ops.FindFiles("\\", out var afterEntries, rootInfo));
        var updatedEntry = Assert.Single(afterEntries);
        Assert.Equal("report.txt", updatedEntry.FileName);
        Assert.Equal(targetUtc, updatedEntry.LastWriteTime);

        ops.Cleanup("\\Report.txt", fileInfo);
        ops.CloseFile("\\Report.txt", fileInfo);
        ops.Cleanup("\\", rootInfo);
        ops.CloseFile("\\", rootInfo);
    }

    [Fact]
    public async Task Round8_AR701_SetFileTime_twice_after_remote_copy_to_case_sibling_and_original_delete_fails_both_times_without_touching_sibling()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r8-ar701-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r8-ar701-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r8-ar701-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backendA, "CaseSiblingTimestampVault", cts.Token);

        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("identical-ciphertext-payload")))
            await backendA.PutFileAsync("Report.txt", seed);
        Assert.Null(await backendA.ChangedDirectoriesAsync()); // initialize change feed token

        var originalBefore = await vaultB.FindNowAsync("Report.txt");
        Assert.NotNull(originalBefore);

        // Open handle to \Report.txt bound to original ObjectId + Revision.
        var fileInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Report.txt", DokanFileAccess.ReadAttributes | DokanFileAccess.WriteAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, fileInfo));

        // Remote client server-copies ciphertext "Report.txt" -> "report.txt" (distinct ObjectId, identical MD5+size Revision),
        // then deletes the original "Report.txt".
        await vaultB.CopyAsync("Report.txt", "report.txt");
        var siblingBefore = await vaultB.FindNowAsync("report.txt");
        Assert.NotNull(siblingBefore);
        Assert.NotEqual(originalBefore!.ObjectId, siblingBefore!.ObjectId);
        Assert.Equal(originalBefore.Version, siblingBefore.Version);

        await vaultB.DeleteAsync("Report.txt");

        // Poll changes on backendA (invalidates storage cache + _listedAt while Index.Entries still has "Report.txt").
        var changed = await backendA.ChangedDirectoriesAsync();
        Assert.NotNull(changed);

        // 1st SetFileTime: evicts "Report.txt" from Index.Entries and rejects "report.txt" as FileNotFound.
        var targetUtc1 = new DateTime(2026, 8, 10, 9, 30, 0, DateTimeKind.Utc);
        Assert.Equal(DokanResult.FileNotFound, ops.SetFileTime("\\Report.txt", null, null, targetUtc1, fileInfo));

        // 2nd SetFileTime on the same open handle (uncached fallback): must STILL fail with FileNotFound and NOT touch "report.txt".
        var targetUtc2 = new DateTime(2026, 9, 11, 10, 45, 0, DateTimeKind.Utc);
        Assert.Equal(DokanResult.FileNotFound, ops.SetFileTime("\\Report.txt", null, null, targetUtc2, fileInfo));

        // Verify "report.txt" timestamp in the vault is completely unchanged.
        var siblingAfter = await vaultB.FindNowAsync("report.txt");
        Assert.NotNull(siblingAfter);
        Assert.Equal(siblingBefore.ObjectId, siblingAfter!.ObjectId);
        Assert.Equal(siblingBefore.ModifiedUtc, siblingAfter.ModifiedUtc);
        Assert.NotEqual(targetUtc1, siblingAfter.ModifiedUtc);
        Assert.NotEqual(targetUtc2, siblingAfter.ModifiedUtc);

        ops.Cleanup("\\Report.txt", fileInfo);
        ops.CloseFile("\\Report.txt", fileInfo);
    }

    [Fact]
    public async Task Round9_AR801_AR802_Stale_attribute_handle_neither_forwards_SetFileTime_to_dirty_case_sibling_writer_nor_adopts_sibling_commit_identity()
    {
        using var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("r9-ar801-ar802-" + Guid.NewGuid().ToString("N"));
        var rawKey = RandomNumberGenerator.GetBytes(64);
        using var storageA = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r9-ar801-a-token.txt")
        };
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "r9-ar801-b-token.txt")
        };
        using (var format = new CryptomatorFormat(rawKey))
            await storageA.CreateDirectoryAsync(format.DirectoryPath(""));

        using var vaultA = new NativeVault(storageA, rawKey);
        using var vaultB = new NativeVault(storageB, rawKey);
        await using var backendA = new NativeVaultBackend(vaultA);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backendA, "PeerIdentityGuardVault", cts.Token);

        using (var seed = new MemoryStream(Encoding.UTF8.GetBytes("identical-ciphertext-payload")))
            await backendA.PutFileAsync("Report.txt", seed);
        Assert.Null(await backendA.ChangedDirectoriesAsync()); // initialize change feed token

        var originalBefore = await vaultB.FindNowAsync("Report.txt");
        Assert.NotNull(originalBefore);

        // Open attribute-only handle on "Report.txt" bound to id1.
        var staleAttrInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\Report.txt", DokanFileAccess.ReadAttributes | DokanFileAccess.WriteAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, staleAttrInfo));

        // Remote client server-copies ciphertext "Report.txt" (id1) -> "report.txt" (id2), then deletes "Report.txt".
        await vaultB.CopyAsync("Report.txt", "report.txt");
        var siblingBefore = await vaultB.FindNowAsync("report.txt");
        Assert.NotNull(siblingBefore);
        Assert.NotEqual(originalBefore!.ObjectId, siblingBefore!.ObjectId);
        Assert.Equal(originalBefore.Version, siblingBefore.Version);
        await vaultB.DeleteAsync("Report.txt");

        // Poll changes and invalidate ops directory cache so "report.txt" (id2) is visible for write open.
        var changed = await backendA.ChangedDirectoriesAsync();
        Assert.NotNull(changed);
        ops.InvalidateDirectory("");

        // Open "report.txt" (id2) for write and write dirty bytes (acquiring _activeWrites["report.txt"]).
        var siblingWriterInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile("\\report.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, siblingWriterInfo));
        var updatedPayload = Encoding.UTF8.GetBytes("updated-sibling-bytes-v2");
        Assert.Equal(DokanResult.Success, ops.WriteFile("\\report.txt", updatedPayload, out var written, 0, siblingWriterInfo));
        Assert.Equal(updatedPayload.Length, written);
        Assert.True(ops.HasActiveWrites);

        // 1) A-R8-01: SetFileTime(tStale1) on the stale "Report.txt" (id1) attribute handle while "report.txt" (id2) writer is dirty
        //    must NOT gate/forward to "report.txt"'s writer and must fail with FileNotFound.
        var tStale1 = new DateTime(2026, 8, 12, 11, 22, 33, DateTimeKind.Utc);
        Assert.Equal(DokanResult.FileNotFound, ops.SetFileTime("\\Report.txt", null, null, tStale1, staleAttrInfo));

        // 2) Commit/close "report.txt" writer -> committed timestamp in the vault must NOT be tStale1.
        ops.Cleanup("\\report.txt", siblingWriterInfo);
        ops.CloseFile("\\report.txt", siblingWriterInfo);
        Assert.False(ops.HasActiveWrites);

        var siblingAfterCommit = await vaultB.FindNowAsync("report.txt");
        Assert.NotNull(siblingAfterCommit);
        Assert.Equal(siblingBefore.ObjectId, siblingAfterCommit!.ObjectId);
        Assert.NotEqual(tStale1, siblingAfterCommit.ModifiedUtc);

        // 3) A-R8-02: CommitSessionAsync must NOT have overwritten staleAttrInfo's ExpectedEntry with id2;
        //    calling SetFileTime(tStale2) on the still-open "Report.txt" handle must STILL fail with FileNotFound
        //    and leave "report.txt"'s timestamp completely unchanged.
        var tStale2 = new DateTime(2026, 9, 14, 13, 44, 55, DateTimeKind.Utc);
        Assert.Equal(DokanResult.FileNotFound, ops.SetFileTime("\\Report.txt", null, null, tStale2, staleAttrInfo));

        var siblingFinal = await vaultB.FindNowAsync("report.txt");
        Assert.NotNull(siblingFinal);
        Assert.Equal(siblingAfterCommit.ObjectId, siblingFinal!.ObjectId);
        Assert.Equal(siblingAfterCommit.ModifiedUtc, siblingFinal.ModifiedUtc);
        Assert.NotEqual(tStale1, siblingFinal.ModifiedUtc);
        Assert.NotEqual(tStale2, siblingFinal.ModifiedUtc);

        ops.Cleanup("\\Report.txt", staleAttrInfo);
        ops.CloseFile("\\Report.txt", staleAttrInfo);
    }

    [Fact]
    [MeaningfulVerification(VerificationTier.DomainRegression, zone: "Z2_VfsAndCrashStorage")]
    public async Task DeepAudit_dirty_WriteSession_notifies_on_drain_and_NeedsReauth_retains_USB_while_dirty()
    {
        var (backend, _) = CreateTestBackend();
        var vaultId = "dirty-drain-" + Guid.NewGuid().ToString("N")[..8];
        var vault = new VaultProfile
        {
            Id = vaultId,
            Name = "DirtyDrainVault",
            EncryptedFolder = "googledrive:folder-dirty-drain",
            AccountEmail = "dirty@example.com",
            AccountSub = "sub-dirty-1",
            UsbDriveMount = true
        };
        var authDir = Path.Combine(_root, "dirty-auth");
        Directory.CreateDirectory(authDir);
        var clientFile = Path.Combine(authDir, "google-client.json");
        var prevClient = GoogleAuth.ClientFileForTesting.Value;
        var prevToken = GoogleAuth.TokenFileForTesting.Value;
        var prevAccounts = GoogleAccounts.ForTesting.Value;
        var prevOps = DokanUsbDriveProvider.OperationsForTesting.Value;
        var prevNotify = DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value;
        var prevSettings = AppSettings.PathForTesting.Value;
        try
        {
            GoogleAuth.ClientFileForTesting.Value = clientFile;
            GoogleAuth.TokenFileForTesting.Value = Path.Combine(authDir, "google-token.bin");
            AppSettings.PathForTesting.Value = Path.Combine(_root, "dirty-settings.json");
            var registry = new GoogleAccountRegistry(Path.Combine(authDir, "accounts"), null)
            {
                DriveCheckForTesting = (_, _) => Task.CompletedTask
            };
            GoogleAccounts.ForTesting.Value = registry;
            GoogleAuth.RegisterClient("client-dirty-1", "secret-1", "proj-1");
            var session = (await registry.CommitSignInAsync(new GoogleSignInRequest(),
                new GoogleSignInCandidate("dirty@example.com", "sub-dirty-1", "client-dirty-1", "access-1", "refresh-1", 3600), CancellationToken.None)).Session;
            // Register a different client so the real production path transitions the session to NeedsReauth.
            GoogleAuth.RegisterClient("client-dirty-2", "secret-2", "proj-2");
            Assert.Equal(GoogleAccountState.NeedsReauth, session.State);

            new AppSettings { Vaults = [vault] }.Save();

            var notifications = new List<(string Title, string Message)>();
            DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = (t, m) => notifications.Add((t, m));

            using var cts = new CancellationTokenSource();
            await using (backend)
            {
                using var ops = new VaultDokanOperations(backend, "DirtyDrainVault", cts.Token, vaultId);
                DokanUsbDriveProvider.OperationsForTesting.Value = new Dictionary<string, VaultDokanOperations> { [vaultId] = ops };

                // CreateFile -> WriteFile (uncommitted dirty RAM session, never closed via Cleanup)
                var info = new FakeFileInfo();
                Assert.Equal(DokanResult.Success, ops.CreateFile("\\draft.txt", DokanFileAccess.GenericWrite, FileShare.ReadWrite, FileMode.CreateNew, FileOptions.None, FileAttributes.Normal, info));
                var bytes = Encoding.UTF8.GetBytes("unsaved-in-ram");
                Assert.Equal(DokanResult.Success, ops.WriteFile("\\draft.txt", bytes, out var written, 0, info));
                Assert.Equal(bytes.Length, written);
                Assert.True(DokanUsbDriveProvider.IsVaultTransferring(vaultId));
                Assert.Equal(0, DokanUsbDriveProvider.PendingSaveCountFor(vaultId));

                // NeedsReauth must retain the Virtual USB mount while an uncommitted dirty WriteSession exists!
                Assert.True(TrayApplication.ShouldRetainUsbOnNeedsReauth(vault, session, registry.Sessions));
                Assert.True(Program.ShouldKeepBridgeMounted(vault, session, admitted: false, hasUsbProvider: true, registry.Sessions));

                // Forced drain/unmount must notify via SaveFailedNotification instead of silently discarding dirty RAM edits!
                await ops.DrainAndDisposeAsync();
                Assert.NotEmpty(notifications);
            }
        }
        finally
        {
            GoogleAuth.ClientFileForTesting.Value = prevClient;
            GoogleAuth.TokenFileForTesting.Value = prevToken;
            GoogleAccounts.ForTesting.Value = prevAccounts;
            DokanUsbDriveProvider.OperationsForTesting.Value = prevOps;
            DokanUsbDriveProvider.SaveFailedNotificationForTesting.Value = prevNotify;
            AppSettings.PathForTesting.Value = prevSettings;
        }
    }

    [Fact]
    [MeaningfulVerification(VerificationTier.DomainRegression, zone: "Z2_VfsAndCrashStorage")]
    public async Task DeepAudit_DokanStatus_StartError_retries_next_letter_and_transient_probe_error_keeps_drive_writable()
    {
        var (inner, _) = CreateTestBackend();
        await using var backend = new ThrowingCanWriteBackend(inner, () => new TaskCanceledException("Transient 5s timeout during mount"));

        var prevMount = DokanUsbDriveProvider.MountDriveForTesting.Value;
        var prevSkip = DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value;
        var prevDos = DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value;
        try
        {
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = true;
            DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value = _ => false;

            var attempted = new List<char>();
            DokanUsbDriveProvider.MountDriveForTesting.Value = letter =>
            {
                attempted.Add(letter);
                return attempted.Count == 1 ? DokanStatus.StartError : DokanStatus.Success;
            };

            using var provider = new DokanUsbDriveProvider(backend, "v-start-err-" + Guid.NewGuid().ToString("N")[..8], "StartErrVault", preferredDriveLetter: "Z");
            provider.Start();
            try
            {
                // Transient network timeout during mount probe MUST NOT freeze the virtual USB drive Read-Only!
                Assert.Equal((DokanOptions)0, provider.EffectiveMountOptions & DokanOptions.WriteProtection);
                // First letter hit DokanStatus.StartError (simultaneous sister-app Z: collision) and retried next free letter cleanly.
                Assert.Equal(2, attempted.Count);
                Assert.NotEqual(attempted[0], attempted[1]);
                Assert.Equal(attempted[1], provider.MountedLetter);
            }
            finally
            {
                await provider.StopAsync();
            }
        }
        finally
        {
            DokanUsbDriveProvider.MountDriveForTesting.Value = prevMount;
            DokanUsbDriveProvider.SkipDriveIconRegistryForTesting.Value = prevSkip;
            DokanUsbDriveProvider.IsDosDeviceOccupiedForTesting.Value = prevDos;
        }
    }

    private sealed class ThrowingCanWriteBackend(IVaultBackend inner, Func<Exception> throwOnProbe) : IVaultBackend
    {
        public VaultIndex Index => inner.Index;
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenAsync(directory, cancellationToken);
        public Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken cancellationToken = default) => inner.ListChildrenNowAsync(directory, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, cancellationToken);
        public Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken cancellationToken = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, cancellationToken);
        public Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => inner.ReadFileAsync(vaultPath, destination, cancellationToken);
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default) => inner.ReadRangeAsync(vaultPath, offset, destination, cancellationToken);
        public Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default) => inner.PutFileAsync(vaultPath, plaintext, cancellationToken);
        public Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken cancellationToken = default) => inner.ReplaceAsync(source, target, expectedVersion, cancellationToken);
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.AddDirectoryAsync(vaultPath, cancellationToken);
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.DeleteAsync(vaultPath, cancellationToken);
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) => inner.CurrentFileAsync(vaultPath, cancellationToken);
        public Task<bool> CanWriteAsync(CancellationToken cancellationToken = default) => Task.FromException<bool>(throwOnProbe());
        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    [Fact]
    [MeaningfulVerification(VerificationTier.DomainRegression, zone: "Z3_AuthNetworkAndTransfer")]
    public async Task DeepAudit_TransferQueue_deleteSources_preserves_locally_modified_source_file_during_upload()
    {
        var (backend, vaultDir) = CreateTestBackend();
        await using (backend)
        {
            var srcDir = Directory.CreateDirectory(Path.Combine(_root, "cut-mod-src")).FullName;
            var srcFile = Path.Combine(srcDir, "notes.txt");
            await File.WriteAllTextAsync(srcFile, "initial-v1");

            var key = VaultKeys.UnlockWithPassword(vaultDir, "test-pass");
            using var vault = new NativeVault(vaultDir, key);
            CryptographicOperations.ZeroMemory(key);
            await using var fs = new NativeVaultFileSystem("cut-mod-" + Guid.NewGuid().ToString("N")[..8], "CutMod", vault);

            TransferJob? completed = null;
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var mutatedDuringUpload = false;
                var job = queue.Upload(
                    fs,
                    [new MutatingLocalSource(srcFile, () =>
                    {
                        if (mutatedDuringUpload) return;
                        mutatedDuringUpload = true;
                        File.WriteAllText(srcFile, "modified-concurrently-during-upload-v2");
                    })],
                    "",
                    ExistingFilePolicy.Overwrite,
                    conflictingNames: null,
                    deleteSources: true);
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (job.IsActive && DateTime.UtcNow < deadline)
                {
                    Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.Background);
                    Thread.Sleep(20);
                }
                completed = job;
            });

            Assert.NotNull(completed);
            Assert.Equal(TransferState.Completed, completed!.State);
            Assert.True(completed.KeptSources >= 1, "Locally modified source file must be counted as kept and NOT recycled.");
            Assert.True(File.Exists(srcFile), "Source file modified concurrently during upload must NOT be deleted.");
            Assert.Equal("modified-concurrently-during-upload-v2", await File.ReadAllTextAsync(srcFile));
        }
    }

    [Fact]
    public async Task AuditRemediation_High3_Med1_OpenHandle_SourceFileAndDirectory_IdentityBinding()
    {
        var (backend, _) = CreateTestBackend();
        await using var ownedBackend = backend;
        await using (var draftStream = new MemoryStream("draft-A"u8.ToArray()))
            await backend.PutFileAsync("draft.tmp", draftStream);
        await using (var reportStream = new MemoryStream("report-orig"u8.ToArray()))
            await backend.PutFileAsync("report.txt", reportStream);
        await backend.AddDirectoryAsync("F1");

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "HandleIdentity", cts.Token);

        // (a) Stale open file handle MoveFile(replace: true):
        //     Open handle on draft.tmp (A), remotely replace draft.tmp with unrelated file B,
        //     then MoveFile through A's handle MUST NOT replace report.txt with B!
        var fileHandleA = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\draft.tmp", DokanFileAccess.GenericRead | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, fileHandleA));

        await backend.DeleteAsync("draft.tmp");
        await using (var otherStream = new MemoryStream("unrelated-B"u8.ToArray()))
            await backend.PutFileAsync("draft.tmp", otherStream);

        var staleReplaceStatus = ops.MoveFile(@"\draft.tmp", @"\report.txt", replace: true, fileHandleA);
        Assert.NotEqual(DokanResult.Success, staleReplaceStatus);
        ops.Cleanup(@"\draft.tmp", fileHandleA);
        ops.CloseFile(@"\draft.tmp", fileHandleA);

        using (var reportRead = new MemoryStream())
        {
            await backend.ReadFileAsync("report.txt", reportRead);
            Assert.Equal("report-orig", Encoding.UTF8.GetString(reportRead.ToArray()));
        }
        using (var draftRead = new MemoryStream())
        {
            await backend.ReadFileAsync("draft.tmp", draftRead);
            Assert.Equal("unrelated-B", Encoding.UTF8.GetString(draftRead.ToArray()));
        }

        // (b) Stale open directory handle MoveFile & delete-on-close (Cleanup):
        //     Open directory handle on F1 (dirId D1), remotely replace F1 with new empty folder F2 (dirId D2),
        //     then MoveFile, DeleteDirectory, and Cleanup(DeletePending=true) through F1's handle MUST NOT mutate or delete F2!
        var dirHandle1 = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\F1", DokanFileAccess.GenericRead | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Directory, dirHandle1));
        var dirId1 = await backend.DirectoryObjectIdAsync("F1");
        Assert.False(string.IsNullOrEmpty(dirId1));

        await backend.DeleteEmptyDirectoryAsync("F1");
        await backend.AddDirectoryAsync("F1");
        var dirId2 = await backend.DirectoryObjectIdAsync("F1");
        Assert.False(string.IsNullOrEmpty(dirId2));
        Assert.NotEqual(dirId1, dirId2);

        Assert.NotEqual(DokanResult.Success, ops.MoveFile(@"\F1", @"\F1-moved", replace: false, dirHandle1));
        Assert.NotEqual(DokanResult.Success, ops.DeleteDirectory(@"\F1", dirHandle1));

        dirHandle1.DeletePending = true;
        ops.Cleanup(@"\F1", dirHandle1);
        ops.CloseFile(@"\F1", dirHandle1);

        Assert.Equal(dirId2, await backend.DirectoryObjectIdAsync("F1"));
        Assert.Null(await backend.DirectoryObjectIdAsync("F1-moved"));
    }

    [Fact]
    public async Task Round2_OrdinaryFileRename_EnforcesSourceObjectId_AndAllowsWriteThenRename()
    {
        var (backend, _) = CreateTestBackend();
        await using var ownedBackend = backend;
        await using (var fileA = new MemoryStream("file-A"u8.ToArray()))
            await backend.PutFileAsync("source.txt", fileA);
        await using (var editSeed = new MemoryStream("edit-v1"u8.ToArray()))
            await backend.PutFileAsync("edit.txt", editSeed);

        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "OrdinaryRenameId", cts.Token);

        // (a) Open file A, swap remote path to unrelated file B, then rename through A's handle to unused moved.txt:
        //     MUST reject with FileNotFound and leave B untouched at source.txt.
        var handleA = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\source.txt", DokanFileAccess.GenericRead | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, handleA));

        await backend.DeleteAsync("source.txt");
        await using (var fileB = new MemoryStream("unrelated-B"u8.ToArray()))
            await backend.PutFileAsync("source.txt", fileB);

        Assert.Equal(DokanResult.FileNotFound, ops.MoveFile(@"\source.txt", @"\moved.txt", replace: false, handleA));
        ops.Cleanup(@"\source.txt", handleA);
        ops.CloseFile(@"\source.txt", handleA);

        Assert.Null(await backend.CurrentFileAsync("moved.txt"));
        using (var sourceRead = new MemoryStream())
        {
            await backend.ReadFileAsync("source.txt", sourceRead);
            Assert.Equal("unrelated-B", Encoding.UTF8.GetString(sourceRead.ToArray()));
        }

        // (b) Legitimate write + flush + rename on the same open handle MUST still succeed.
        var editHandle = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\edit.txt", DokanFileAccess.GenericRead | DokanFileAccess.GenericWrite | DokanFileAccess.Delete, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, editHandle));
        var updatedBytes = "edit-v2-updated"u8.ToArray();
        Assert.Equal(DokanResult.Success, ops.WriteFile(@"\edit.txt", updatedBytes, out var written, 0, editHandle));
        Assert.Equal(updatedBytes.Length, written);
        Assert.Equal(DokanResult.Success, ops.FlushFileBuffers(@"\edit.txt", editHandle));
        Assert.Equal(DokanResult.Success, ops.MoveFile(@"\edit.txt", @"\edit-renamed.txt", replace: false, editHandle));
        ops.Cleanup(@"\edit-renamed.txt", editHandle);
        ops.CloseFile(@"\edit-renamed.txt", editHandle);

        Assert.Null(await backend.CurrentFileAsync("edit.txt"));
        using (var renamedRead = new MemoryStream())
        {
            await backend.ReadFileAsync("edit-renamed.txt", renamedRead);
            Assert.Equal("edit-v2-updated", Encoding.UTF8.GetString(renamedRead.ToArray()));
        }
    }

    [Fact]
    public async Task V1112_Dokan_FindFilesWithPattern_PathNotFound_CaseCollision_And_UnversionedDeleteSafety()
    {
        var dir = Path.Combine(_root, "v1112-dokan");
        Directory.CreateDirectory(dir);
        var rawKey = RandomNumberGenerator.GetBytes(64);
        var storage = new LocalVaultStorage(dir);
        using (var format = new CryptomatorFormat(rawKey.ToArray()))
            storage.CreateDirectory(format.DirectoryPath(""));
        using var vault = new NativeVault(storage, rawKey);
        await vault.WriteAsync("Foo", new MemoryStream("A"u8.ToArray()));
        await vault.WriteAsync("foo", new MemoryStream("bbb"u8.ToArray()));
        await vault.WriteAsync("keep.txt", new MemoryStream("keep"u8.ToArray()));

        await using var backend = new NativeVaultBackend(vault);
        using var cts = new CancellationTokenSource();
        using var ops = new VaultDokanOperations(backend, "V1112Dokan", cts.Token);

        // 1. FindFilesWithPattern on non-existent directory returns PathNotFound (never Success with empty list).
        var missingInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.PathNotFound, ops.FindFilesWithPattern(@"\no-such-dir", "*", out var missingEntries, missingInfo));
        Assert.Empty(missingEntries);

        // 2. Case-colliding directory lists both Foo and foo via ByExactName parity, and rejects unmatched third casing "FOO".
        var rootInfo = new FakeFileInfo { IsDirectory = true };
        Assert.Equal(DokanResult.Success, ops.CreateFile(@"\", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Directory, rootInfo));
        Assert.Equal(DokanResult.Success, ops.FindFilesWithPattern(@"\", "*", out var entries, rootInfo));
        ops.Cleanup(@"\", rootInfo);
        ops.CloseFile(@"\", rootInfo);
        Assert.Contains(entries, e => e.FileName == "Foo" && e.Length == 1);
        Assert.Contains(entries, e => e.FileName == "foo" && e.Length == 3);
        var thirdCaseInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.FileNotFound, ops.CreateFile(@"\FOO", DokanFileAccess.ReadData, FileShare.ReadWrite, FileMode.Open, FileOptions.None, FileAttributes.Normal, thirdCaseInfo));

        // 3. Cleanup with DeletePending when Revision is null never invokes unversioned DeleteAsync.
        var unversionedDeleteCalls = 0;
        var nullRevBackend = new UnversionedDeleteGuardBackend(backend, () => Interlocked.Increment(ref unversionedDeleteCalls));
        using var ops2 = new VaultDokanOperations(nullRevBackend, "V1112NullRev", cts.Token);
        var delInfo = new FakeFileInfo();
        Assert.Equal(DokanResult.Success, ops2.CreateFile(@"\keep.txt", DokanFileAccess.Delete | DokanFileAccess.ReadAttributes, FileShare.ReadWrite | FileShare.Delete, FileMode.Open, FileOptions.None, FileAttributes.Normal, delInfo));
        delInfo.DeletePending = true;
        ops2.Cleanup(@"\keep.txt", delInfo);
        ops2.CloseFile(@"\keep.txt", delInfo);
        Assert.Equal(0, unversionedDeleteCalls);
        Assert.NotNull(await backend.CurrentFileAsync("keep.txt"));
    }

    private sealed class UnversionedDeleteGuardBackend(IVaultBackend inner, Action onUnversionedDelete) : ForwardingVaultBackend(inner)
    {
        public override async Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) =>
            (await base.ListChildrenAsync(directory, ct)).Select(e => e.IsDirectory ? e : e with { Revision = null }).ToList();

        public override Task DeleteAsync(string vaultPath, CancellationToken ct = default)
        {
            onUnversionedDelete();
            return base.DeleteAsync(vaultPath, ct);
        }
    }

    private sealed class MutatingLocalSource(string path, Action onReadComplete) : ITransferSource
    {
        private readonly FileInfo _info = new(path);
        public string Name => _info.Name;
        public bool IsDirectory => false;
        public long Length => _info.Length;
        public DateTime? ModifiedUtc => _info.LastWriteTimeUtc;
        public string? LocalPath => path;
        public OpenedSource? Opened { get; private set; }

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
        {
            var stream = new FileStream(path, FileMode.Open, System.IO.FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var fileId = FileHandles.TryIdentity(stream.SafeFileHandle);
            var folderId = FileHandles.IdentityOf(Path.GetDirectoryName(path)!, directory: true);
            if (fileId is { } fId && folderId is { } dId)
                Opened = new OpenedSource(path, fId, dId);
            return Task.FromResult<Stream>(new CallbackOnDisposeStream(stream, onReadComplete));
        }

        public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<ITransferSource>>([]);

        private sealed class CallbackOnDisposeStream(Stream inner, Action onDispose) : Stream
        {
            public override bool CanRead => inner.CanRead;
            public override bool CanSeek => inner.CanSeek;
            public override bool CanWrite => false;
            public override long Length => inner.Length;
            public override long Position { get => inner.Position; set => inner.Position = value; }
            public override void Flush() => inner.Flush();
            public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
            public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
            public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    inner.Dispose();
                    onDispose();
                }
                base.Dispose(disposing);
            }
            public override async ValueTask DisposeAsync()
            {
                await inner.DisposeAsync();
                onDispose();
                await base.DisposeAsync();
            }
        }
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (Exception) { }
    }
}
