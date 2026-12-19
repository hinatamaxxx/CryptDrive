using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Permanent regression suite for the 7 empirically triggered v1.1.3 chaos fault-injection fixes:
/// HIGH-C3 / MEDIUM-C11 (<see cref="OpenedFiles.ExtractAsync"/>), MEDIUM-C1 (cyclic/broken <c>dir.c9r</c> delete &amp; SaveToPc),
/// MEDIUM-C2 (macOS/iOS NFD filename &amp; folder interop), MEDIUM-C6 (truncated DPAPI <see cref="SyncState"/>),
/// LOW-C3b (<see cref="LocalVaultStorage"/> pre-1601 timestamps), and LOW-C10 (64-bit saturating size arithmetic).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class ChaosResilienceTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "chaos-resilience-" + Guid.NewGuid().ToString("N")[..8]);

    public ChaosResilienceTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        FreeSpaceChecks.LocalFreeBytesForTesting = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        Dialogs.ShowForTesting = null;
        SyncState.ReadDiskForTesting.Value = null;
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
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

    // ---------------------------------------------------------------- HIGH-C3 + MEDIUM-C11: OpenedFiles.ExtractAsync

    [Fact]
    public async Task HighC3_OpenedFiles_ExtractAsync_handles_pre1601_timestamps_and_leaks_zero_temp_files_on_failure()
    {
        var owner = "chaos-c3-" + Guid.NewGuid().ToString("N")[..8];
        var ownerDir = Path.Combine(OpenedFiles.Folder, owner);
        var payload = "SECRET-PLAINTEXT-C3"u8.ToArray();
        try
        {
            var fs = new StubVaultFs("vault-c3", payload);
            foreach (var ancient in new[]
            {
                DateTime.MinValue,
                new DateTime(1599, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                new DateTime(1600, 12, 31, 23, 59, 59, DateTimeKind.Utc)
            })
            {
                var item = new VaultFsItem("note.txt", "note.txt", false, payload.Length, ancient, Version: "v1");
                var extracted = await OpenedFiles.ExtractAsync(fs, item, owner);
                Assert.True(File.Exists(extracted));
                Assert.Equal(payload, await File.ReadAllBytesAsync(extracted));
                Assert.True((File.GetAttributes(extracted) & FileAttributes.ReadOnly) != 0);
            }
            OpenedFiles.CleanUp(owner);
            Assert.False(Directory.Exists(ownerDir));

            // Mid-read truncation failure must delete the sandbox directory and leak zero plaintext files.
            var failingFs = new StubVaultFs("vault-c3-fail", payload, reportTruncatedLength: true);
            var failItem = new VaultFsItem("secret.txt", "secret.txt", false, payload.Length, new DateTime(1599, 1, 1, 0, 0, 0, DateTimeKind.Utc));
            await Assert.ThrowsAsync<StorageFileChangedException>(() => OpenedFiles.ExtractAsync(failingFs, failItem, owner));
            var leaked = Directory.Exists(ownerDir) ? Directory.GetFiles(ownerDir, "*", SearchOption.AllDirectories) : [];
            Assert.Empty(leaked);
        }
        finally
        {
            OpenedFiles.CleanUp(owner);
        }
    }

    [Theory]
    [InlineData("../../escaped.txt")]
    [InlineData(@"..\escaped.txt")]
    [InlineData("CON")]
    [InlineData("report:ads.txt")]
    [InlineData("evil\u202etxt.exe")]
    [InlineData("")]
    public async Task MediumC11_OpenedFiles_ExtractAsync_rejects_traversal_and_unsafe_names_before_creating_files(string hostileName)
    {
        var owner = "chaos-c11-" + Guid.NewGuid().ToString("N")[..8];
        var ownerDir = Path.Combine(OpenedFiles.Folder, owner);
        var fs = new StubVaultFs("vault-c11", "SECRET"u8.ToArray());
        try
        {
            var item = new VaultFsItem(hostileName, hostileName, false, 6, DateTime.UtcNow);
            await Assert.ThrowsAsync<InvalidDataException>(() => OpenedFiles.ExtractAsync(fs, item, owner));
            Assert.Equal(0, fs.OpenReadCalls);
            Assert.False(Directory.Exists(ownerDir));
        }
        finally
        {
            OpenedFiles.CleanUp(owner);
        }
    }

    // ---------------------------------------------------------------- MEDIUM-C1: Cyclic / Corrupt dir.c9r UI Delete & SaveToPc

    [Fact]
    public async Task MediumC1_Cyclic_and_empty_dir_c9r_folders_succeed_in_SaveToPc_and_Explorer_UI_deletion()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "cyclic-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var setupVault = new NativeVault(vaultDir, key))
        {
            await setupVault.CreateDirectoryAsync("loopA");
            await setupVault.CreateDirectoryAsync("loopA/loopB");
            await setupVault.WriteAsync("loopA/loopB/keep.txt", new MemoryStream("KEEP-DATA"u8.ToArray()));
            await setupVault.WriteAsync("outside.txt", new MemoryStream("OUTSIDE-INTACT"u8.ToArray()));

            var loopAId = await setupVault.DirectoryIdAsync("loopA");
            var loopBId = await setupVault.DirectoryIdAsync("loopA/loopB");
            Assert.NotNull(loopAId);
            Assert.NotNull(loopBId);

            // Inject a cyclic dir.c9r pointing back to loopA and an empty dir.c9r pointing to root.
            using var format = new CryptomatorFormat(key);
            var loopBDir = Path.Combine(vaultDir, format.DirectoryPath(loopBId!).Replace('/', Path.DirectorySeparatorChar));
            var backToANode = Path.Combine(loopBDir, format.EncryptName("backToA", loopBId!) + ".c9r");
            Directory.CreateDirectory(backToANode);
            await File.WriteAllTextAsync(Path.Combine(backToANode, "dir.c9r"), loopAId!);

            var backToRootNode = Path.Combine(loopBDir, format.EncryptName("backToRoot", loopBId!) + ".c9r");
            Directory.CreateDirectory(backToRootNode);
            await File.WriteAllTextAsync(Path.Combine(backToRootNode, "dir.c9r"), "");
        }

        // 1) SaveToPc must skip broken cyclic edges cleanly and still export keep.txt intact.
        var exportDir = Path.Combine(_root, "export");
        Directory.CreateDirectory(exportDir);
        using (var saveVault = new NativeVault(vaultDir, key))
        {
            await using var saveFs = new NativeVaultFileSystem("vlt-c1-save", "C1Save", saveVault);
            var rootItem = await saveFs.FindAsync("loopA");
            Assert.NotNull(rootItem);
            WindowPagesTests.OnSta(() =>
            {
                var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
                var job = queue.SaveToPc(saveFs, [rootItem!], exportDir);
                PumpUntil(() => job.Finished.IsCompleted, TimeSpan.FromSeconds(5));
                Assert.Equal(TransferState.Completed, job.State);
            });
            Assert.Equal("KEEP-DATA", await File.ReadAllTextAsync(Path.Combine(exportDir, "loopA", "loopB", "keep.txt")));
            Assert.False(Directory.Exists(Path.Combine(exportDir, "loopA", "loopB", "backToA")));
            Assert.False(Directory.Exists(Path.Combine(exportDir, "loopA", "loopB", "backToRoot")));
        }

        // 2) VaultExplorerWindow folder deletion plan + DeleteEmptyDirectoryAsync must delete loopA completely
        //    while preserving outside.txt.
        var vault = new VaultProfile { Id = "vlt-c1-ui", Name = "C1Ui", EncryptedFolder = vaultDir };
        var settingsPath = Path.Combine(_root, "settings-c1.json");
        AppSettings.PathForTesting.Value = settingsPath;
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [vault], ConfirmExplorerDelete = false }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(vault, key, remember: false);
            var failures = new List<string>();
            Dialogs.ShowForTesting = dialog => failures.Add(dialog.Title);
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
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var loopARow = explorer.RowsForTesting.Single(r => r.Name == "loopA");
                explorer.SelectForTesting([loopARow]);

                var del = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                del.GetAwaiter().GetResult();

                Assert.Empty(failures);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                NativeUnlock.Lock(vault);
            }
        });

        using var verifyVault = new NativeVault(vaultDir, key);
        Assert.Null(await verifyVault.FindAsync("loopA"));
        Assert.NotNull(await verifyVault.FindAsync("outside.txt"));
        using var verifyMs = new MemoryStream();
        await verifyVault.ReadAsync("outside.txt", verifyMs);
        Assert.Equal("OUTSIDE-INTACT", Encoding.UTF8.GetString(verifyMs.ToArray()));
    }

    // ---------------------------------------------------------------- MEDIUM-C2: macOS / iOS NFD Interop & Zero Extra Calls on NFC

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MediumC2_NativeVault_supports_macOS_NFD_files_and_folders_without_twins_or_duplicate_keys(bool useDrive)
    {
        const string nfdFile = "は\u3099な.png";
        const string nfcFile = "ばな.png";
        const string nfdFolder = "か\u3099そ\u3099う";
        const string nfcFolder = "がぞう";
        const string nfdChild = "き\u3099ん.txt";
        const string nfcChild = "ぎん.txt";
        const string nfdTwin = "た\u3099こ.txt";
        const string nfcTwin = "だこ.txt";

        var (vault, storage, key) = CreateVault(useDrive, "nfd-interop-" + (useDrive ? "drive" : "local"));
        using (vault)
        {
            // Seed macOS/iOS NFD-encrypted file and NFD-encrypted folder + child directly into storage.
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: nfdFile, content: "NFD-V1"u8.ToArray());
            var nfdDirId = await SeedRawEncryptedDirectoryAsync(storage, key, parentId: "", rawName: nfdFolder);
            await SeedRawEncryptedFileAsync(storage, key, parentId: nfdDirId, rawName: nfdChild, content: "NESTED-NFD"u8.ToArray());

            // 1) ListAsync, FindAsync, FindNowAsync, ReadAsync, OpenFileAsync, CiphertextFile, SearchAsync
            var rootListed = await vault.ListAsync("");
            Assert.Contains(rootListed, e => e.Name == nfcFile && !e.IsDirectory);
            Assert.Contains(rootListed, e => e.Name == nfcFolder && e.IsDirectory);

            var foundByNfd = await vault.FindAsync(nfdFile);
            var foundByNfc = await vault.FindNowAsync(nfcFile);
            Assert.NotNull(foundByNfd);
            Assert.NotNull(foundByNfc);
            Assert.Equal(nfcFile, foundByNfc!.Name);
            Assert.NotNull(vault.CiphertextFile(nfcFile));

            Assert.Equal("NFD-V1", await ReadTextAsync(vault, nfdFile));
            Assert.Equal("NESTED-NFD", await ReadTextAsync(vault, $"{nfdFolder}/{nfdChild}"));
            Assert.Equal("NESTED-NFD", await ReadTextAsync(vault, $"{nfcFolder}/{nfcChild}"));

            var searchNfc = await vault.SearchAsync("", "ばな");
            var searchNfd = await vault.SearchAsync("", "は\u3099な");
            var searchNested = await vault.SearchAsync(nfdFolder, "ぎん");
            Assert.Contains(searchNfc, e => e.Path == nfcFile);
            Assert.Contains(searchNfd, e => e.Path == nfcFile);
            Assert.Contains(searchNested, e => e.Path == $"{nfcFolder}/{nfcChild}");

            // 2) WriteAsync overwrite updates existing NFD file in-place (zero NFC+NFD twins).
            await vault.WriteAsync(nfcFile, new MemoryStream("NFD-V2"u8.ToArray()));
            Assert.Equal("NFD-V2", await ReadTextAsync(vault, nfcFile));
            Assert.Single(await vault.ListAsync(""), e => e.Name == nfcFile);

            // 3) ReplaceAsync overwrites existing NFD file cleanly without leaving NFC+NFD twin.
            await vault.WriteAsync("replacement.png", new MemoryStream("NFD-V3"u8.ToArray()));
            var currentEntry = await vault.FindNowAsync(nfcFile);
            await vault.ReplaceAsync("replacement.png", nfcFile, move: true, expectedVersion: currentEntry!.Version, existingPath: nfcFile);
            Assert.Equal("NFD-V3", await ReadTextAsync(vault, nfcFile));
            Assert.Null(await vault.FindNowAsync("replacement.png"));
            Assert.Single(await vault.ListAsync(""), e => e.Name == nfcFile);

            // 4) CopyAsync & MoveAsync on NFD folder and nested NFD file.
            await vault.CopyAsync($"{nfcFolder}/{nfcChild}", "copied.txt");
            Assert.Equal("NESTED-NFD", await ReadTextAsync(vault, "copied.txt"));
            await vault.MoveAsync($"{nfcFolder}/{nfcChild}", $"{nfcFolder}/moved.txt");
            Assert.Null(await vault.FindNowAsync($"{nfcFolder}/{nfcChild}"));
            Assert.Equal("NESTED-NFD", await ReadTextAsync(vault, $"{nfcFolder}/moved.txt"));
            await vault.MoveAsync(nfdFolder, "renamed-folder");
            Assert.Null(await vault.FindNowAsync(nfcFolder));
            Assert.Equal("NESTED-NFD", await ReadTextAsync(vault, "renamed-folder/moved.txt"));

            // 5) DeleteAsync on NFD file & folder.
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: "ふ\u3099た.txt", content: "DEL-ME"u8.ToArray());
            await vault.DeleteAsync("ぶた.txt");
            Assert.Null(await vault.FindNowAsync("ぶた.txt"));

            // 6) Coexisting NFC + NFD twin in one folder: zero duplicate-key crash; NFC preferred; deleting NFC reveals NFD.
            await vault.WriteAsync(nfcTwin, new MemoryStream("NFC-TWIN"u8.ToArray()));
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: nfdTwin, content: "NFD-TWIN"u8.ToArray());
            var twinListing = await vault.ListAsync("");
            Assert.Single(twinListing, e => e.Name == nfcTwin);
            Assert.Equal("NFC-TWIN", await ReadTextAsync(vault, nfcTwin));
            var twinSearch = await vault.SearchAsync("", "だこ");
            Assert.Single(twinSearch, e => e.Name == nfcTwin);

            await vault.DeleteAsync(nfcTwin);
            Assert.Equal("NFD-TWIN", await ReadTextAsync(vault, nfcTwin));
            await vault.DeleteAsync(nfcTwin);
            Assert.Null(await vault.FindNowAsync(nfcTwin));
        }
    }

    [Fact]
    public async Task MediumC2_Normal_NFC_hits_and_ASCII_misses_make_zero_extra_storage_calls()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "nfc-zero-overhead"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using var inner = new LocalVaultStorage(vaultDir);
        using var counting = new CountingStorage(inner);
        using var vault = new NativeVault(counting, key);

        await vault.WriteAsync("ばな.png", new MemoryStream("NFC"u8.ToArray()));
        await vault.WriteAsync("plain.txt", new MemoryStream("ASCII"u8.ToArray()));

        counting.FindCalls = 0;
        Assert.NotNull(await vault.FindAsync("ばな.png"));
        Assert.Equal(1, counting.FindCalls);

        counting.FindCalls = 0;
        Assert.NotNull(await vault.FindAsync("plain.txt"));
        Assert.Equal(1, counting.FindCalls);

        counting.FindCalls = 0;
        Assert.Null(await vault.FindAsync("missing-ascii.txt"));
        Assert.Equal(1, counting.FindCalls);
    }

    // ---------------------------------------------------------------- MEDIUM-C6: SyncState Truncated DPAPI 0x00000057

    [Theory]
    [InlineData("null")]
    [InlineData("{\"Version\":1,\"Baselines\":{\"a.txt\"")]
    [InlineData("short")]
    public void MediumC6_SyncState_treats_short_truncated_DPAPI_files_as_permanently_corrupt(string rawPayload)
    {
        var syncFile = Path.Combine(_root, "truncated-" + Guid.NewGuid().ToString("N")[..6] + ".sync");
        var bytes = Encoding.UTF8.GetBytes(rawPayload);
        File.WriteAllBytes(syncFile, bytes);

        using var state = new SyncState(syncFile, "vault-c6", TimeSpan.FromMilliseconds(50));
        Assert.Equal(RecordRead.Unread, state.State);
        for (var i = 0; i < 50; i++)
            state.SetBaseline($"item-{i}.txt", new SyncBaseline("vault-c6", $"o-{i}", $"r-{i}", "AA", i, null));

        Assert.Equal(0, state.PendingCount);
        Assert.Equal(bytes, File.ReadAllBytes(syncFile));
    }

    // ---------------------------------------------------------------- LOW-C3b: LocalVaultStorage Pre-1601 Guard

    [Fact]
    public async Task LowC3b_LocalVaultStorage_guards_pre1601_timestamps_on_write_and_SetModifiedTime()
    {
        var dir = Path.Combine(_root, "local-pre1601");
        Directory.CreateDirectory(dir);
        using IVaultStorage storage = new LocalVaultStorage(dir);
        var ancient = new DateTime(1599, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var payload = "LOCAL-PRE1601-BYTES"u8.ToArray();

        await storage.WriteAsync("d/00/test.c9r", payload.Length, ancient, s => s.WriteAsync(payload).AsTask(), CancellationToken.None);
        var entry = await storage.FindAsync("d/00/test.c9r");
        Assert.NotNull(entry);
        Assert.Equal(payload, await storage.ReadSmallAsync("d/00/test.c9r"));

        var target = new StorageTarget("d/00/test.c9r", entry!.ObjectId, entry.ParentId, "test.c9r", entry.Version);
        var mutated = await storage.MutateAsync(target, new StorageMutation.SetModifiedTime(ancient), CancellationToken.None);
        Assert.Equal(MutationOutcome.Applied, mutated.Outcome);
    }

    // ---------------------------------------------------------------- LOW-C10: 64-Bit Saturating Size Arithmetic

    [Fact]
    public void LowC10_CiphertextSize_and_SaveToPc_saturate_64bit_sizes_without_overflow()
    {
        // Exact small values stay unchanged.
        Assert.Equal(68L, CryptomatorFormat.CiphertextSize(0));
        Assert.Equal(97L, CryptomatorFormat.CiphertextSize(1));
        Assert.Equal(32_864L, CryptomatorFormat.CiphertextSize(32_768));

        // Huge inputs saturate to long.MaxValue instead of wrapping negative.
        Assert.Equal(long.MaxValue, CryptomatorFormat.CiphertextSize(long.MaxValue));
        Assert.Equal(long.MaxValue, FreeSpaceChecks.CiphertextSize(long.MaxValue));

        // SaveToPc summing two huge sizes must saturate and report insufficient space instead of OverflowException.
        FreeSpaceChecks.LocalFreeBytesForTesting = _ => 1024L * 1024 * 1024;
        var dest = Path.Combine(_root, "save-overflow");
        Directory.CreateDirectory(dest);

        WindowPagesTests.OnSta(() =>
        {
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var huge = (long.MaxValue / 2) + 1000;
            var fs = new StubVaultFs("vault-c10", []);
            var items = new List<VaultFsItem>
            {
                new("a.bin", "a.bin", false, huge, DateTime.UtcNow),
                new("b.bin", "b.bin", false, huge, DateTime.UtcNow)
            };
            var job = queue.SaveToPc(fs, items, dest);
            PumpUntil(() => job.Finished.IsCompleted, TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Failed, job.State);
            Assert.Contains("保存先のドライブの空き容量が不足しています", job.Detail);
        });
    }

    // ---------------------------------------------------------------- Round-1 & Round-2 Convergence Regression Tests

    [Fact]
    public async Task Round2_Cycle_safety_and_zero_sibling_IO_on_empty_folder_delete()
    {
        // (a) Cyclic dir.c9r pointing to root ("") or ancestor loopA unlinks ONLY the cyclic pointer,
        //     leaving root and loopA siblings 100% intact (both NativeVault.DeleteAsync and Explorer UI).
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "cycle-and-io"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        string siblingDirCipher;
        string siblingFileCipher;
        using (var setup = new NativeVault(vaultDir, key))
        {
            await setup.CreateDirectoryAsync("loopA");
            await setup.WriteAsync("loopA/keepA.txt", new MemoryStream("LOOP-A-SAFE"u8.ToArray()));
            await setup.WriteAsync("rootKeep.txt", new MemoryStream("ROOT-SAFE"u8.ToArray()));
            await setup.CreateDirectoryAsync("siblingFolder");
            await setup.WriteAsync("siblingFolder/big.bin", new MemoryStream(new byte[4096]));
            await setup.CreateDirectoryAsync("emptyTarget");

            var loopAId = await setup.DirectoryIdAsync("loopA");
            Assert.NotNull(loopAId);
            siblingDirCipher = setup.CiphertextDirectory("siblingFolder")!;
            siblingFileCipher = setup.CiphertextFile("siblingFolder/big.bin")!;

            using var format = new CryptomatorFormat(key);
            var loopACipherDir = Path.Combine(vaultDir, format.DirectoryPath(loopAId!).Replace('/', Path.DirectorySeparatorChar));
            var cycleToA = Path.Combine(loopACipherDir, format.EncryptName("cycleToA", loopAId!) + ".c9r");
            Directory.CreateDirectory(cycleToA);
            await File.WriteAllTextAsync(Path.Combine(cycleToA, "dir.c9r"), loopAId!);

            var cycleToRoot = Path.Combine(loopACipherDir, format.EncryptName("cycleToRoot", loopAId!) + ".c9r");
            Directory.CreateDirectory(cycleToRoot);
            await File.WriteAllTextAsync(Path.Combine(cycleToRoot, "dir.c9r"), "");
        }

        // Direct DeleteAsync on cyclic pointers must unlink ONLY the pointer nodes.
        using (var vault = new NativeVault(vaultDir, key))
        {
            await vault.DeleteAsync("loopA/cycleToA");
            await vault.DeleteAsync("loopA/cycleToRoot");
            Assert.Null(await vault.FindNowAsync("loopA/cycleToA"));
            Assert.Null(await vault.FindNowAsync("loopA/cycleToRoot"));
            Assert.Equal("LOOP-A-SAFE", await ReadTextAsync(vault, "loopA/keepA.txt"));
            Assert.Equal("ROOT-SAFE", await ReadTextAsync(vault, "rootKeep.txt"));
        }

        // (b) Deleting an empty folder in a vault with sibling folders/files must perform 0 reads/lists
        //     of unrelated sibling directories or files (no O(vault) scan regression).
        using (var inner = new LocalVaultStorage(vaultDir))
        using (var counting = new CountingStorage(inner))
        using (var vault = new NativeVault(counting, key))
        {
            counting.Reset();
            Assert.True(await vault.DeleteEmptyDirectoryAsync("emptyTarget"));
            Assert.DoesNotContain(counting.ListedPaths, p => p.StartsWith(siblingDirCipher, StringComparison.Ordinal));
            Assert.DoesNotContain(counting.ReadPaths, p => p.StartsWith(siblingDirCipher, StringComparison.Ordinal) || p == siblingFileCipher);
            Assert.DoesNotContain(counting.FoundPaths, p => p.StartsWith(siblingDirCipher, StringComparison.Ordinal) || p == siblingFileCipher);
        }

        using (var verify = new NativeVault(vaultDir, key))
        {
            Assert.Null(await verify.FindNowAsync("emptyTarget"));
            Assert.Equal("ROOT-SAFE", await ReadTextAsync(verify, "rootKeep.txt"));
            Assert.NotNull(await verify.FindNowAsync("siblingFolder/big.bin"));
        }
    }

    [Fact]
    public async Task Round2_SolP102_Explorer_folder_delete_preserves_recreated_and_modified_files_after_planning()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "sol-p102-explorer"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using (var setup = new NativeVault(vaultDir, key))
        {
            await setup.CreateDirectoryAsync("D");
            await setup.WriteAsync("D/x.txt", new MemoryStream("ORIGINAL-X"u8.ToArray()));
            await setup.CreateDirectoryAsync("M");
            await setup.WriteAsync("M/y.txt", new MemoryStream("ORIGINAL-Y"u8.ToArray()));
        }

        var profile = new VaultProfile { Id = "vlt-p102-ui", Name = "P102Ui", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-p102.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [profile], ConfirmExplorerDelete = false }.Save();

        // 1) Recreating D/x.txt right after its planned delete completes must be preserved by DeleteFolderPlanAsync.
        var recreated = false;
        using var inner1 = new LocalVaultStorage(vaultDir);
        using var hook1 = new CountingStorage(inner1)
        {
            AfterMutateDelete = async () =>
            {
                if (recreated) return;
                recreated = true;
                using var writer = new NativeVault(vaultDir, key);
                await writer.WriteAsync("D/x.txt", new MemoryStream("NEW-LATE-X"u8.ToArray()));
            }
        };
        using var vault1 = new NativeVault(hook1, key);
        await using var fs1 = new NativeVaultFileSystem(profile.Id, profile.Name, vault1);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(profile, key, remember: false);
            var failures = new List<string>();
            Dialogs.ShowForTesting = dialog => failures.Add(dialog.Title);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, profile.Id) { ShowActivated = false };
            try
            {
                explorer.SetFileSystemForTesting(profile.Id, fs1);
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var dRow = explorer.RowsForTesting.Single(r => r.Name == "D");
                explorer.SelectForTesting([dRow]);

                var del = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                del.GetAwaiter().GetResult();

                Assert.NotEmpty(failures);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                NativeUnlock.Lock(profile);
            }
        });

        Assert.True(recreated);
        using (var check1 = new NativeVault(vaultDir, key))
        {
            Assert.NotNull(await check1.FindNowAsync("D"));
            Assert.Equal("NEW-LATE-X", await ReadTextAsync(check1, "D/x.txt"));
        }

        // 2) Modifying M/y.txt after planning (before its planned versioned delete executes) must also preserve M/y.txt.
        var modified = false;
        using var inner2 = new LocalVaultStorage(vaultDir);
        using var hook2 = new CountingStorage(inner2)
        {
            BeforeMutateDelete = async () =>
            {
                if (modified) return;
                modified = true;
                using var writer = new NativeVault(vaultDir, key);
                await writer.WriteAsync("M/y.txt", new MemoryStream("MODIFIED-AFTER-PLAN-LONGER"u8.ToArray()));
            }
        };
        using var vault2 = new NativeVault(hook2, key);
        await using var fs2 = new NativeVaultFileSystem(profile.Id, profile.Name, vault2);

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(profile, key, remember: false);
            var failures = new List<string>();
            Dialogs.ShowForTesting = dialog => failures.Add(dialog.Title);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, profile.Id) { ShowActivated = false };
            try
            {
                explorer.SetFileSystemForTesting(profile.Id, fs2);
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var mRow = explorer.RowsForTesting.Single(r => r.Name == "M");
                explorer.SelectForTesting([mRow]);

                var del = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                del.GetAwaiter().GetResult();

                Assert.NotEmpty(failures);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                NativeUnlock.Lock(profile);
            }
        });

        Assert.True(modified);
        using (var check2 = new NativeVault(vaultDir, key))
        {
            Assert.NotNull(await check2.FindNowAsync("M"));
            Assert.Equal("MODIFIED-AFTER-PLAN-LONGER", await ReadTextAsync(check2, "M/y.txt"));
        }
    }

    [Fact]
    public async Task Round2_Nested_NFC_file_and_shadowed_NFD_directory_twins_delete_completely_in_one_operation()
    {
        const string nfcName = "がぞう";
        const string nfdDirName = "か\u3099そ\u3099う";
        const string nfcInner = "だこ.txt";
        const string nfdInner = "た\u3099こ.txt";

        async Task<(string VaultDir, byte[] Key)> SeedPackAsync(string label)
        {
            var dir = CryptomatorVaultCreator.Create(Path.Combine(_root, label), "pw").Folder;
            var k = VaultKeys.UnlockWithPassword(dir, "pw");
            using var storage = new LocalVaultStorage(dir);
            using var v = new NativeVault(storage, k);
            await v.CreateDirectoryAsync("pack");
            var packId = await v.DirectoryIdAsync("pack");
            Assert.NotNull(packId);
            await v.WriteAsync($"pack/{nfcName}", new MemoryStream("NFC-FILE"u8.ToArray()));
            var shadowedDirId = await SeedRawEncryptedDirectoryAsync(storage, k, parentId: packId!, rawName: nfdDirName);
            await SeedRawEncryptedFileAsync(storage, k, parentId: shadowedDirId, rawName: nfcInner, content: "INNER-NFC"u8.ToArray(), requireDiffFromNfc: false);
            await SeedRawEncryptedFileAsync(storage, k, parentId: shadowedDirId, rawName: nfdInner, content: "INNER-NFD"u8.ToArray());
            await v.WriteAsync("keep.txt", new MemoryStream("SURVIVOR"u8.ToArray()));
            return (dir, k);
        }

        // 1) NativeVault.DeleteAsync("pack") removes everything in 1 call.
        var (dir1, key1) = await SeedPackAsync("pack-native");
        using (var vault1 = new NativeVault(dir1, key1))
        {
            await vault1.DeleteAsync("pack");
            Assert.Null(await vault1.FindNowAsync("pack"));
            Assert.Equal("SURVIVOR", await ReadTextAsync(vault1, "keep.txt"));
        }

        // 2) VaultExplorerWindow UI deletion removes everything in 1 operation.
        var (dir2, key2) = await SeedPackAsync("pack-ui");
        var profile = new VaultProfile { Id = "vlt-pack-ui", Name = "PackUi", EncryptedFolder = dir2 };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-pack.json");
        GoogleAccount.SignedInForTesting.Value = "user@example.com";
        new AppSettings { Vaults = [profile], ConfirmExplorerDelete = false }.Save();

        WindowPagesTests.OnSta(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
            NativeUnlock.Unlock(profile, key2, remember: false);
            var failures = new List<string>();
            Dialogs.ShowForTesting = dialog => failures.Add(dialog.Title);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var explorer = new VaultExplorerWindow(host, profile.Id) { ShowActivated = false };
            try
            {
                var load = explorer.LoadForTesting();
                PumpUntil(() => load.IsCompleted, TimeSpan.FromSeconds(5));
                var packRow = explorer.RowsForTesting.Single(r => r.Name == "pack");
                explorer.SelectForTesting([packRow]);

                var del = explorer.DeleteSelectionForTestingAsync();
                PumpUntil(() => del.IsCompleted, TimeSpan.FromSeconds(5));
                del.GetAwaiter().GetResult();

                Assert.Empty(failures);
            }
            finally
            {
                Dialogs.ShowForTesting = null;
                explorer.Close();
                NativeUnlock.Lock(profile);
            }
        });

        using (var verify2 = new NativeVault(dir2, key2))
        {
            Assert.Null(await verify2.FindNowAsync("pack"));
            Assert.Equal("SURVIVOR", await ReadTextAsync(verify2, "keep.txt"));
        }
    }

    [Fact]
    public async Task Round2_CreateDirectoryAsync_and_EnsureDirectoryInAsync_preserve_existing_symlink_c9r()
    {
        var (vault, storage, key) = CreateVault(useDrive: false, "symlink-protect");
        using (vault)
        {
            using var format = new CryptomatorFormat(key);
            var linkNode = format.DirectoryPath("") + "/" + format.EncryptName("link", "") + ".c9r";
            await storage.CreateDirectoryAsync(linkNode);
            var symlinkPayload = "TARGET-LINK-PAYLOAD"u8.ToArray();
            await storage.WriteAllBytesAsync(linkNode + "/symlink.c9r", symlinkPayload);

            await Assert.ThrowsAsync<IOException>(() => vault.CreateDirectoryAsync("link"));
            await Assert.ThrowsAsync<IOException>(() => vault.EnsureDirectoryInAsync("link", ChangeBinding.None));

            Assert.False(await storage.FileExistsAsync(linkNode + "/dir.c9r"));
            Assert.Equal(symlinkPayload, await storage.ReadSmallAsync(linkNode + "/symlink.c9r"));
        }
    }

    [Fact]
    public async Task Round2_Deterministic_priority_between_pure_NFD_and_mixed_NFC_NFD_matches_across_List_Search_Find_and_Read()
    {
        const string nfcTarget = "がが.txt";
        const string pureNfd = "か\u3099か\u3099.txt";
        const string mixedA = "がか\u3099.txt";
        const string mixedB = "か\u3099が.txt";

        // 1) Pure NFD + mixed NFC/NFD (no NFC): pure NFD must win consistently in ListAsync, SearchAsync, FindAsync, and ReadAsync.
        var (vault1, storage1, key1) = CreateVault(useDrive: false, "rank-nfd-vs-mixed");
        using (vault1)
        {
            var nfdContent = "PURE-NFD-WINNER-PAYLOAD"u8.ToArray();
            var mixedContent = "MIXED-LOSER"u8.ToArray();
            await SeedRawEncryptedFileAsync(storage1, key1, parentId: "", rawName: mixedA, content: mixedContent);
            await SeedRawEncryptedFileAsync(storage1, key1, parentId: "", rawName: pureNfd, content: nfdContent);

            var listed = Assert.Single(await vault1.ListAsync(""), e => e.Name == nfcTarget);
            var found = await vault1.FindAsync(nfcTarget);
            var searched = Assert.Single(await vault1.SearchAsync("", "がが"));

            Assert.NotNull(found);
            Assert.Equal(nfdContent.Length, listed.Size);
            Assert.Equal(nfdContent.Length, found!.Size);
            Assert.Equal(nfdContent.Length, searched.Size);
            Assert.Equal("PURE-NFD-WINNER-PAYLOAD", await ReadTextAsync(vault1, nfcTarget));
        }

        // 2) Two mixed NFC/NFD twins (no NFC, no pure NFD): Ordinal-smaller rawName wins consistently across List/Search/Find/Read.
        var (vault2, storage2, key2) = CreateVault(useDrive: false, "rank-mixed-tiebreak");
        using (vault2)
        {
            var expectedWinner = StringComparer.Ordinal.Compare(mixedA, mixedB) < 0 ? mixedA : mixedB;
            var expectedLoser = expectedWinner == mixedA ? mixedB : mixedA;
            var winnerBytes = "ORDINAL-MIXED-WINNER-DATA"u8.ToArray();
            var loserBytes = "ORDINAL-LOSER"u8.ToArray();

            await SeedRawEncryptedFileAsync(storage2, key2, parentId: "", rawName: expectedLoser, content: loserBytes);
            await SeedRawEncryptedFileAsync(storage2, key2, parentId: "", rawName: expectedWinner, content: winnerBytes);

            var listed = Assert.Single(await vault2.ListAsync(""), e => e.Name == nfcTarget);
            var found = await vault2.FindAsync(nfcTarget);
            var searched = Assert.Single(await vault2.SearchAsync("", "がが"));

            Assert.NotNull(found);
            Assert.Equal(winnerBytes.Length, listed.Size);
            Assert.Equal(winnerBytes.Length, found!.Size);
            Assert.Equal(winnerBytes.Length, searched.Size);
            Assert.Equal("ORDINAL-MIXED-WINNER-DATA", await ReadTextAsync(vault2, nfcTarget));
        }
    }

    [Fact]
    public async Task CriticalA2_Coexisting_NFC_file_and_NFD_directory_deletes_only_NFC_file_and_preserves_NFD_directory()
    {
        const string nfcName = "がぞう";
        const string nfdDirName = "か\u3099そ\u3099う";
        var (vault, storage, key) = CreateVault(useDrive: false, "nfc-file-nfd-dir");
        using (vault)
        {
            await vault.WriteAsync(nfcName, new MemoryStream("NFC-FILE"u8.ToArray()));
            var nfdDirId = await SeedRawEncryptedDirectoryAsync(storage, key, parentId: "", rawName: nfdDirName);
            await SeedRawEncryptedFileAsync(storage, key, parentId: nfdDirId, rawName: "keep.txt", content: "NFD-DIR-SAFE"u8.ToArray(), requireDiffFromNfc: false);

            // Winning live entry is the NFC file; WalkAsync must NOT fall through it to the NFD directory twin.
            var found = await vault.FindNowAsync(nfcName);
            Assert.NotNull(found);
            Assert.False(found!.IsDirectory);
            Assert.Null(await vault.DirectoryIdAsync(nfcName));

            // Deleting the NFC file must remove ONLY the NFC file and leave the NFD directory + keep.txt intact.
            await vault.DeleteAsync(nfcName);

            var revealed = await vault.FindNowAsync(nfcName);
            Assert.NotNull(revealed);
            Assert.True(revealed!.IsDirectory);
            Assert.Equal("NFD-DIR-SAFE", await ReadTextAsync(vault, $"{nfcName}/keep.txt"));
        }
    }

    [Fact]
    public async Task HighB2_MediumB3_ReplaceAsync_and_single_pass_DeleteAsync_handle_coexisting_NFC_NFD_twins()
    {
        const string nfcTwin = "だこ.txt";
        const string nfdTwin = "た\u3099こ.txt";
        var (vault, storage, key) = CreateVault(useDrive: false, "twins-replace-delete");
        using (vault)
        {
            // 1) Coexisting NFC + NFD twins: ReplaceAsync("new.txt", "だこ.txt") succeeds cleanly.
            await vault.WriteAsync(nfcTwin, new MemoryStream("OLD-NFC"u8.ToArray()));
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: nfdTwin, content: "OLD-NFD"u8.ToArray());
            await vault.WriteAsync("new.txt", new MemoryStream("NEW-NFC"u8.ToArray()));

            await vault.ReplaceAsync("new.txt", nfcTwin, move: true);
            Assert.Equal("NEW-NFC", await ReadTextAsync(vault, nfcTwin));
            Assert.Null(await vault.FindNowAsync("new.txt"));

            // 2) Simulated Step-2 failure (missing source) during ReplaceAsync with coexisting NFD twin rolls back cleanly.
            await Assert.ThrowsAsync<FileNotFoundException>(() =>
                vault.ReplaceAsync("does-not-exist.txt", nfcTwin, move: true));
            Assert.Equal("NEW-NFC", await ReadTextAsync(vault, nfcTwin));

            // 3) Single-pass DeleteAsync("dir") containing coexisting NFC + NFD twins succeeds on the first call.
            await vault.CreateDirectoryAsync("dir");
            var dirId = await vault.DirectoryIdAsync("dir");
            Assert.NotNull(dirId);
            await vault.WriteAsync($"dir/{nfcTwin}", new MemoryStream("DIR-NFC"u8.ToArray()));
            await SeedRawEncryptedFileAsync(storage, key, parentId: dirId!, rawName: nfdTwin, content: "DIR-NFD"u8.ToArray());

            await vault.DeleteAsync("dir");
            Assert.Null(await vault.FindNowAsync("dir"));
        }
    }

    [Fact]
    public async Task MediumB4_Mixed_NFC_NFD_and_CJK_compatibility_names_list_read_and_delete_cleanly()
    {
        const string mixedRaw = "がか\u3099.txt";
        const string mixedNfc = "がが.txt";
        const string cjkCompatRaw = "\uFA19社.jpg";
        const string cjkCompatNfc = "\u795E社.jpg";
        var (vault, storage, key) = CreateVault(useDrive: false, "mixed-cjk-names");
        using (vault)
        {
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: mixedRaw, content: "MIXED-CONTENT"u8.ToArray());
            await SeedRawEncryptedFileAsync(storage, key, parentId: "", rawName: cjkCompatRaw, content: "CJK-COMPAT"u8.ToArray());

            var listed = await vault.ListAsync("");
            Assert.Contains(listed, e => e.Name == mixedNfc && !e.IsDirectory);
            Assert.Contains(listed, e => e.Name == cjkCompatNfc && !e.IsDirectory);

            Assert.Equal("MIXED-CONTENT", await ReadTextAsync(vault, mixedNfc));
            Assert.Equal("CJK-COMPAT", await ReadTextAsync(vault, cjkCompatNfc));

            await vault.DeleteAsync(mixedNfc);
            await vault.DeleteAsync(cjkCompatNfc);
            Assert.Null(await vault.FindNowAsync(mixedNfc));
            Assert.Null(await vault.FindNowAsync(cjkCompatNfc));
        }
    }

    [Fact]
    public void MediumA4_TransferQueue_Upload_saturates_huge_two_file_totals_without_OverflowException()
    {
        var huge = (long.MaxValue / 2) + 1000;
        var fs = new StubVaultFs("vault-a4", [], existingNames: ["a.bin", "b.bin"]);
        var sources = new ITransferSource[]
        {
            new HugeTransferSource("a.bin", huge),
            new HugeTransferSource("b.bin", huge),
            new HugeTransferSource("c.bin", 1)
        };

        WindowPagesTests.OnSta(() =>
        {
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var job = queue.Upload(fs, sources, destination: "", ExistingFilePolicy.Skip, conflictingNames: null, deleteSources: false);
            PumpUntil(() => job.Finished.IsCompleted, TimeSpan.FromSeconds(5));

            Assert.Equal(TransferState.Completed, job.State);
            Assert.NotNull(job.Progress);
            Assert.Equal(long.MaxValue, job.Progress!.BytesTotal);
            Assert.Equal(long.MaxValue, job.Progress!.BytesDone);
        });
    }

    // ---------------------------------------------------------------- Helpers

    private (NativeVault Vault, IVaultStorage Storage, byte[] Key) CreateVault(bool useDrive, string name)
    {
        var localSeed = CryptomatorVaultCreator.Create(Path.Combine(_root, name), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(localSeed, "pw");
        if (!useDrive)
        {
            var localStorage = new LocalVaultStorage(localSeed);
            return (new NativeVault(localStorage, key), localStorage, key);
        }
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation(name + "-" + Guid.NewGuid().ToString("N")[..8]);
        var driveStorage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, name + ".token")
        };
        CopyTreeToStorage(localSeed, "", driveStorage);
        return (new NativeVault(driveStorage, key), driveStorage, key);
    }

    private static void CopyTreeToStorage(string localRoot, string relative, IVaultStorage target)
    {
        var current = relative.Length == 0 ? localRoot : Path.Combine(localRoot, relative.Replace('/', Path.DirectorySeparatorChar));
        foreach (var dir in Directory.EnumerateDirectories(current))
        {
            var childRel = VaultStorage.Combine(relative, Path.GetFileName(dir));
            target.CreateDirectory(childRel);
            CopyTreeToStorage(localRoot, childRel, target);
        }
        foreach (var file in Directory.EnumerateFiles(current))
        {
            var childRel = VaultStorage.Combine(relative, Path.GetFileName(file));
            var data = File.ReadAllBytes(file);
            target.WriteAllBytesAsync(childRel, data).GetAwaiter().GetResult();
        }
    }

    private static async Task SeedRawEncryptedFileAsync(IVaultStorage storage, byte[] key, string parentId, string rawName, byte[] content, bool requireDiffFromNfc = true)
    {
        using var format = new CryptomatorFormat(key);
        var encryptedName = format.EncryptNameRaw(rawName, parentId) + ".c9r";
        if (requireDiffFromNfc) Assert.NotEqual(format.EncryptName(rawName, parentId) + ".c9r", encryptedName);
        var cipherPath = format.DirectoryPath(parentId) + "/" + encryptedName;
        using var cipher = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(content), cipher);
        await storage.WriteAllBytesAsync(cipherPath, cipher.ToArray());
    }

    private static async Task<string> SeedRawEncryptedDirectoryAsync(IVaultStorage storage, byte[] key, string parentId, string rawName)
    {
        using var format = new CryptomatorFormat(key);
        var id = Guid.NewGuid().ToString();
        var dirFolder = format.DirectoryPath(id);
        await storage.CreateDirectoryAsync(dirFolder);
        using var sealedId = new MemoryStream();
        await format.EncryptAsync(new MemoryStream(Encoding.UTF8.GetBytes(id)), sealedId);
        await storage.WriteAllBytesAsync(dirFolder + "/dirid.c9r", sealedId.ToArray());

        var encryptedName = format.EncryptNameRaw(rawName, parentId) + ".c9r";
        Assert.NotEqual(format.EncryptName(rawName, parentId) + ".c9r", encryptedName);
        var nodePath = format.DirectoryPath(parentId) + "/" + encryptedName;
        await storage.CreateDirectoryAsync(nodePath);
        await storage.WriteAllBytesAsync(nodePath + "/dir.c9r", Encoding.UTF8.GetBytes(id));
        return id;
    }

    private static async Task<string> ReadTextAsync(NativeVault vault, string path)
    {
        using var ms = new MemoryStream();
        await vault.ReadAsync(path, ms);
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    // ---------------------------------------------------------------- Round-3 Final Polish: Drive rivals, ObjectId, Marker unlink, .c9s search index

    private (DriveVaultStorage Storage, byte[] Key) CreateMemoryDriveVault(MemoryDrive drive)
    {
        var key = Convert.FromHexString(new string('5', 128));
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt")
        };
        storage.WriteAllBytes("vault.cryptomator", "x"u8.ToArray());
        storage.CreateDirectory("d/" + CryptomatorVaultCreator.RootDirectory(key[..32], key[32..]).Insert(2, "/"));
        return (storage, key);
    }

    private static string EnsureDrivePath(MemoryDrive drive, string path)
    {
        var parentId = MemoryDrive.RootId;
        foreach (var part in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            var existing = drive.Children(parentId).FirstOrDefault(i => i.IsFolder && i.Name == part);
            parentId = existing?.Id ?? drive.Add(parentId, part, true).Id;
        }
        return parentId;
    }

    private static byte[] EncryptFileBytes(CryptomatorFormat format, byte[] plaintext)
    {
        using var src = new MemoryStream(plaintext);
        using var dst = new MemoryStream();
        format.EncryptAsync(src, dst, CancellationToken.None).GetAwaiter().GetResult();
        return dst.ToArray();
    }

    [Fact]
    public async Task Round3_MemoryDrive_RivalDirectories_and_ConflictOfFiles_PreservedAndDeletedCleanly()
    {
        // (a) Concurrent rival directory C at root: DeleteAsync("C") splits out C (2)/theirs.txt unharmed.
        {
            var drive = new MemoryDrive();
            var (setupStorage, key) = CreateMemoryDriveVault(drive);
            using var format = new CryptomatorFormat(key);
            using (var setup = new NativeVault(setupStorage, key))
            {
                await setup.CreateDirectoryAsync("C");
                await setup.WriteAsync("C/mine.txt", new MemoryStream("MINE"u8.ToArray()));
            }
            // Inject a second PC's concurrent folder C with its own dir.c9r -> id2 containing theirs.txt.
            var rootCipherFolder = EnsureDrivePath(drive, format.DirectoryPath(""));
            var encC = format.EncryptName("C", "") + ".c9r";
            var rivalDirId = Guid.NewGuid().ToString("D");
            var rivalNode = drive.Add(rootCipherFolder, encC, true, modified: DateTime.UtcNow.AddMinutes(-5));
            drive.Add(rivalNode.Id, "dir.c9r", false, Encoding.UTF8.GetBytes(rivalDirId), DateTime.UtcNow.AddMinutes(-5));
            var rivalCipherFolder = EnsureDrivePath(drive, format.DirectoryPath(rivalDirId));
            drive.Add(rivalCipherFolder, format.EncryptName("theirs.txt", rivalDirId) + ".c9r", false,
                EncryptFileBytes(format, "THEIRS"u8.ToArray()));

            using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
            {
                PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt")
            };
            using var vault = new NativeVault(storage, key);
            await vault.DeleteAsync("C");

            Assert.Null(await vault.FindAsync("C"));
            Assert.Equal("THEIRS", await ReadTextAsync(vault, "C (2)/theirs.txt"));
        }

        // (b) Rival directory P/C inside parent P: Explorer CollectFolderDeletePlanAsync("P") sees P/C (2)
        //     and DeleteAsync("P") removes P cleanly in 1 pass.
        foreach (var useExplorerPlan in new[] { true, false })
        {
            var drive = new MemoryDrive();
            var (setupStorage, key) = CreateMemoryDriveVault(drive);
            using var format = new CryptomatorFormat(key);
            string pId;
            using (var setup = new NativeVault(setupStorage, key))
            {
                await setup.CreateDirectoryAsync("P");
                await setup.CreateDirectoryAsync("P/C");
                await setup.WriteAsync("P/C/mine.txt", new MemoryStream("MINE"u8.ToArray()));
                pId = (await setup.DirectoryIdAsync("P"))!;
            }
            var pCipherFolder = EnsureDrivePath(drive, format.DirectoryPath(pId));
            var encC = format.EncryptName("C", pId) + ".c9r";
            var rivalDirId = Guid.NewGuid().ToString("D");
            var rivalNode = drive.Add(pCipherFolder, encC, true, modified: DateTime.UtcNow.AddMinutes(-5));
            drive.Add(rivalNode.Id, "dir.c9r", false, Encoding.UTF8.GetBytes(rivalDirId), DateTime.UtcNow.AddMinutes(-5));
            var rivalCipherFolder = EnsureDrivePath(drive, format.DirectoryPath(rivalDirId));
            drive.Add(rivalCipherFolder, format.EncryptName("theirs.txt", rivalDirId) + ".c9r", false,
                EncryptFileBytes(format, "THEIRS"u8.ToArray()));

            using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
            {
                PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt")
            };
            using var vault = new NativeVault(storage, key);
            if (useExplorerPlan)
            {
                var plan = await vault.CollectFolderDeletePlanAsync("P");
                Assert.Contains(plan.SubfoldersPostOrder, d => d.Path == "P/C");
                Assert.Contains(plan.SubfoldersPostOrder, d => d.Path == "P/C (2)");
                Assert.Contains(plan.Files, f => f.Path == "P/C/mine.txt");
                Assert.Contains(plan.Files, f => f.Path == "P/C (2)/theirs.txt");
                foreach (var file in plan.Files) await vault.DeletePhysicalFileAsync(file);
                foreach (var dir in plan.SubfoldersPostOrder) Assert.True(await vault.DeletePhysicalEmptyDirectoryAsync(dir));
                Assert.True(await vault.DeletePhysicalEmptyDirectoryAsync(plan.Root!));
            }
            else
            {
                await vault.DeleteAsync("P");
            }
            Assert.Empty(await vault.ListAsync(""));
        }

        // (c) Folder D holding two ConflictOf rival a.txt files with different contents:
        //     both DeleteAsync("D") and Explorer CollectFolderDeletePlanAsync("D") + delete remove all files & D in 1 pass.
        foreach (var useExplorerPlan in new[] { false, true })
        {
            var drive = new MemoryDrive();
            var (setupStorage, key) = CreateMemoryDriveVault(drive);
            using var format = new CryptomatorFormat(key);
            string dId;
            using (var setup = new NativeVault(setupStorage, key))
            {
                await setup.CreateDirectoryAsync("D");
                await setup.WriteAsync("D/a.txt", new MemoryStream("FIRST-CONTENT"u8.ToArray()));
                dId = (await setup.DirectoryIdAsync("D"))!;
            }
            var dCipherFolder = EnsureDrivePath(drive, format.DirectoryPath(dId));
            var encA = format.EncryptName("a.txt", dId) + ".c9r";
            drive.Add(dCipherFolder, encA, false, EncryptFileBytes(format, "SECOND-RIVAL-CONTENT"u8.ToArray()),
                DateTime.UtcNow.AddMinutes(-5));

            using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
            {
                PageTokenFile = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".txt")
            };
            using var vault = new NativeVault(storage, key);
            if (useExplorerPlan)
            {
                var plan = await vault.CollectFolderDeletePlanAsync("D");
                Assert.Equal(2, plan.Files.Count);
                Assert.Contains(plan.Files, f => f.Path == "D/a.txt");
                Assert.Contains(plan.Files, f => f.Path == "D/a (2).txt");
                foreach (var file in plan.Files) await vault.DeletePhysicalFileAsync(file);
                Assert.True(await vault.DeletePhysicalEmptyDirectoryAsync(plan.Root!));
            }
            else
            {
                await vault.DeleteAsync("D");
            }
            Assert.Empty(await vault.ListAsync(""));
        }
    }

    [Fact]
    public async Task Round3_MemoryDrive_PhysicalDeleteFile_RejectsDifferentObjectIdWithIdenticalCiphertext()
    {
        var drive = new MemoryDrive();
        var (storage, key) = CreateMemoryDriveVault(drive);
        using var vault = new NativeVault(storage, key);
        await vault.CreateDirectoryAsync("D");
        await vault.WriteAsync("D/x.txt", new MemoryStream("IDENTICAL-BYTES"u8.ToArray()));

        var plan = await vault.CollectFolderDeletePlanAsync("D");
        var planned = Assert.Single(plan.Files);
        Assert.NotNull(planned.ObjectId);
        Assert.NotNull(planned.Version);

        // Replace D/x.txt on Drive with a new ObjectId carrying byte-identical ciphertext (identical Version/MD5).
        var original = drive.Items[planned.ObjectId!];
        var ciphertextCopy = original.Content.ToArray();
        original.Trashed = true;
        var recreated = drive.Add(original.Parent!, original.Name, false, ciphertextCopy, DateTime.UtcNow.AddSeconds(5));
        Assert.NotEqual(original.Id, recreated.Id);

        // Refresh storage cache so FindAsync sees the new ObjectId with the same content-based Version.
        storage.Forget(planned.NodePath!);

        await Assert.ThrowsAsync<StorageConflictException>(() => vault.DeletePhysicalFileAsync(planned));
        Assert.False(recreated.Trashed);
        Assert.Equal("IDENTICAL-BYTES", await ReadTextAsync(vault, "D/x.txt"));
    }

    [Fact]
    public async Task Round3_DirectoryMarkerUnlink_NeverDeletesRegularFileSwappedAtNodePath()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "marker-swap-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        using var format = new CryptomatorFormat(key);
        string nodeRelPath;
        using (var setup = new NativeVault(vaultDir, key))
        {
            await setup.CreateDirectoryAsync("swap");
            nodeRelPath = format.DirectoryPath("") + "/" + format.EncryptName("swap", "") + ".c9r";
        }

        // Swap the directory node on disk for a regular encrypted file right as the cipher folder is removed,
        // before DeleteDirectoryMarkerNodeAsync runs.
        var swapped = false;
        var local = new LocalVaultStorage(vaultDir);
        var racing = new SwapBeforeMarkerDeleteStorage(local, onAfterFolderEmptyDelete: () =>
        {
            if (swapped) return;
            swapped = true;
            var fullNode = Path.Combine(vaultDir, nodeRelPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.Delete(fullNode, recursive: true);
            File.WriteAllBytes(fullNode, EncryptFileBytes(format, "SWAPPED-REGULAR-FILE"u8.ToArray()));
        });

        using (var vault = new NativeVault(racing, key))
        {
            Assert.False(await vault.DeleteEmptyDirectoryAsync("swap"));
            Assert.True(swapped);
        }

        using (var verify = new NativeVault(vaultDir, key))
        {
            var entry = await verify.FindAsync("swap");
            Assert.NotNull(entry);
            Assert.False(entry!.IsDirectory);
            Assert.Equal("SWAPPED-REGULAR-FILE", await ReadTextAsync(verify, "swap"));
        }

        // Case 2 (Round-4/5): swap the empty directory marker for another populated directory's dir.c9r ID right AFTER
        // DeleteDirectoryMarkerNodeAsync has already validated ReadSmallAsync(marker), right before MutateAsync deletes dir.c9r!
        var vaultDir2 = CryptomatorVaultCreator.Create(Path.Combine(_root, "marker-swap-dirid-vault"), "pw").Folder;
        var key2 = VaultKeys.UnlockWithPassword(vaultDir2, "pw");
        using var format2 = new CryptomatorFormat(key2);
        string swapNodeRel, replacementNodeRel;
        using (var setup2 = new NativeVault(vaultDir2, key2))
        {
            await setup2.CreateDirectoryAsync("swapDir");
            await setup2.CreateDirectoryAsync("otherPopulated");
            await setup2.WriteAsync("otherPopulated/keep.txt", new MemoryStream("KEEP-POPULATED"u8.ToArray()));
            swapNodeRel = format2.DirectoryPath("") + "/" + format2.EncryptName("swapDir", "") + ".c9r";
            replacementNodeRel = format2.DirectoryPath("") + "/" + format2.EncryptName("otherPopulated", "") + ".c9r";
        }

        var cipherFolderRemoved = false;
        var swappedAfterReadSmall = false;
        var racing2 = new SwapBeforeMarkerDeleteStorage(
            new LocalVaultStorage(vaultDir2),
            onAfterFolderEmptyDelete: () => cipherFolderRemoved = true,
            onAfterMarkerReadSmall: () =>
            {
                if (!cipherFolderRemoved || swappedAfterReadSmall) return;
                swappedAfterReadSmall = true;
                var fullSwap = Path.Combine(vaultDir2, swapNodeRel.Replace('/', Path.DirectorySeparatorChar));
                var fullReplacement = Path.Combine(vaultDir2, replacementNodeRel.Replace('/', Path.DirectorySeparatorChar));
                Directory.Delete(fullSwap, recursive: true);
                Directory.Move(fullReplacement, fullSwap);
            });

        using (var vault2 = new NativeVault(racing2, key2))
        {
            Assert.False(await vault2.DeleteEmptyDirectoryAsync("swapDir"));
            Assert.True(swappedAfterReadSmall);
        }

        using (var verify2 = new NativeVault(vaultDir2, key2))
        {
            Assert.Equal("KEEP-POPULATED", await ReadTextAsync(verify2, "swapDir/keep.txt"));
        }
    }

    [Fact]
    public async Task Round3_SearchIndex_PersistsRawName_ForShortenedC9sMixedUnicodeFile()
    {
        var vaultDir = CryptomatorVaultCreator.Create(Path.Combine(_root, "c9s-index-vault"), "pw").Folder;
        var key = VaultKeys.UnlockWithPassword(vaultDir, "pw");
        var rawMixed = "が" + "か\u3099" + new string('x', 170) + ".txt";

        using (var format = new CryptomatorFormat(key))
        {
            var enc = format.EncryptNameRaw(rawMixed, "") + ".c9r";
            Assert.True(enc.Length > CryptomatorFormat.ShorteningThreshold);
            var c9s = CryptomatorFormat.ShortenedName(enc);
            var nodeDir = Path.Combine(vaultDir, format.DirectoryPath("").Replace('/', Path.DirectorySeparatorChar), c9s);
            Directory.CreateDirectory(nodeDir);
            await File.WriteAllBytesAsync(Path.Combine(nodeDir, "name.c9s"), Encoding.UTF8.GetBytes(enc));
            await File.WriteAllBytesAsync(Path.Combine(nodeDir, "contents.c9r"), EncryptFileBytes(format, "SHORTENED-MIXED-UNICODE"u8.ToArray()));
        }

        string indexPath;
        using (var vault1 = new NativeVault(vaultDir, key))
        {
            var hits = await vault1.SearchAsync("", "xxxx");
            Assert.Single(hits);
            indexPath = vault1.SearchIndexFile!;
            Assert.NotNull(indexPath);
            Assert.True(File.Exists(indexPath));
        }

        // Fresh NativeVault reopen: call SearchAsync BEFORE any ListAsync, then immediately ReadAsync the hit.
        using (var vault2 = new NativeVault(vaultDir, key))
        {
            var hits = await vault2.SearchAsync("", "xxxx");
            var hit = Assert.Single(hits);
            Assert.Equal("SHORTENED-MIXED-UNICODE", await ReadTextAsync(vault2, hit.Path));
        }
    }

    private sealed class SwapBeforeMarkerDeleteStorage(IVaultStorage inner, Action onAfterFolderEmptyDelete, Action? onAfterMarkerReadSmall = null) : IVaultStorage
    {
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken cancellationToken = default) => inner.FindAsync(path, cancellationToken);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken cancellationToken = default) => inner.ListAsync(directory, cancellationToken);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken = default) => inner.ReadAllBytesAsync(path, cancellationToken);
        public async Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellationToken = default)
        {
            var bytes = await inner.ReadSmallAsync(path, cancellationToken).ConfigureAwait(false);
            if (path.EndsWith("/dir.c9r", StringComparison.Ordinal)) onAfterMarkerReadSmall?.Invoke();
            return bytes;
        }
        public Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken = default) =>
            inner.MutateAsync(expected, change, cancellationToken);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion = null, CancellationToken cancellationToken = default) =>
            inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
        public void WriteAllBytes(string path, byte[] bytes) => inner.WriteAllBytes(path, bytes);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public async Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default)
        {
            var removed = await inner.DeleteEmptyDirectoryAsync(path, allowedFile, cancellationToken).ConfigureAwait(false);
            if (removed && string.Equals(allowedFile, "dirid.c9r", StringComparison.Ordinal))
                onAfterFolderEmptyDelete();
            return removed;
        }
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Forget(string path) => inner.Forget(path);
        public void Dispose() => inner.Dispose();
    }

    private sealed class HugeTransferSource(string name, long length) : ITransferSource
    {
        public string Name => name;
        public bool IsDirectory => false;
        public long Length => length;
        public DateTime? ModifiedUtc => DateTime.UtcNow;
        public string? LocalPath => null;
        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream());
        public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ITransferSource>>([]);
    }

    private sealed class StubVaultFs(string fsId, byte[] content, bool reportTruncatedLength = false, string[]? existingNames = null) : IVaultFileSystem
    {
        public int OpenReadCalls { get; private set; }
        public string FsId => fsId;
        public string DisplayName => "Stub";
        public event Action<string>? Changed { add { } remove { } }

        public Task<IReadOnlyList<VaultFsItem>> ListAsync(string folder, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultFsItem>>(folder.Length == 0 && existingNames is not null
                ? existingNames.Select(n => new VaultFsItem(n, n, false, 0, DateTime.UtcNow)).ToList()
                : []);
        public Task<VaultFsItem?> FindAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<VaultFsItem?>(null);
        public Task CreateFolderAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task MoveAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CopyAsync(string from, string to, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<Stream> OpenReadAsync(string path, CancellationToken cancellationToken = default) =>
            OpenReadAsync(path, null, cancellationToken);

        public Task<Stream> OpenReadAsync(string path, string? expectedVersion, CancellationToken cancellationToken = default)
        {
            OpenReadCalls++;
            if (reportTruncatedLength) return Task.FromResult<Stream>(new TruncatedLengthStream(content));
            return Task.FromResult<Stream>(new MemoryStream(content, writable: false));
        }

        public Task WriteAsync(string path, ITransferSource source, CancellationToken cancellationToken = default, Action<long>? progress = null) => Task.CompletedTask;
        public Task<VaultFsItem?> WriteConfirmedCreateOnlyAsync(string path, ITransferSource source, DirectoryKey? into, CancellationToken cancellationToken = default, Action<long>? progress = null)
        {
            progress?.Invoke(source.Length);
            return Task.FromResult<VaultFsItem?>(new VaultFsItem(path, VaultStorage.Name(path), false, source.Length, DateTime.UtcNow, Version: "v1", ObjectId: "obj-1"));
        }
        public Task<IReadOnlyList<VaultFsItem>> SearchAsync(string rootFolder, string query, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<VaultFsItem>>([]);
        public void InvalidateSearch(string folder) { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class TruncatedLengthStream(byte[] bytes) : Stream
    {
        private int _pos;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => bytes.Length + 64;
        public override long Position { get => _pos; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(count, bytes.Length - _pos);
            if (n <= 0) return 0;
            Array.Copy(bytes, _pos, buffer, offset, n);
            _pos += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class CountingStorage(IVaultStorage inner) : IVaultStorage
    {
        private readonly object _gate = new();
        public int FindCalls { get; set; }
        public List<string> FoundPaths { get; } = [];
        public List<string> ListedPaths { get; } = [];
        public List<string> ReadPaths { get; } = [];
        public Func<Task>? BeforeMutateDelete { get; set; }
        public Func<Task>? AfterMutateDelete { get; set; }
        public void Reset()
        {
            lock (_gate)
            {
                FindCalls = 0;
                FoundPaths.Clear();
                ListedPaths.Clear();
                ReadPaths.Clear();
            }
        }
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public bool FileExists(string path) => inner.FileExists(path);
        public bool DirectoryExists(string path) => inner.DirectoryExists(path);
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion = null, CancellationToken cancellationToken = default) =>
            inner.OpenReadSessionAsync(path, expectedVersion, cancellationToken);
        public void WriteAllBytes(string path, byte[] bytes) => inner.WriteAllBytes(path, bytes);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken = default) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default) =>
            inner.CopyFileAsync(sourcePath, destinationPath, cancellationToken);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken cancellationToken = default)
        {
            lock (_gate) { FindCalls++; FoundPaths.Add(path); }
            return inner.FindAsync(path, cancellationToken);
        }
        public Task<bool> FileExistsAsync(string path, CancellationToken cancellationToken = default) => inner.FileExistsAsync(path, cancellationToken);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken cancellationToken = default) => inner.DirectoryExistsAsync(path, cancellationToken);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken cancellationToken = default)
        {
            lock (_gate) ListedPaths.Add(directory);
            return inner.ListAsync(directory, cancellationToken);
        }
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken cancellationToken = default)
        {
            lock (_gate) ReadPaths.Add(path);
            return inner.ReadSmallAsync(path, cancellationToken);
        }
        public Task WriteAllBytesAsync(string path, byte[] bytes, CancellationToken cancellationToken = default) => inner.WriteAllBytesAsync(path, bytes, cancellationToken);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken = default) =>
            inner.WriteConfirmedAsync(path, length, modifiedUtc, write, cancellationToken);
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken cancellationToken = default)
        {
            if (change is StorageMutation.Delete && BeforeMutateDelete is { } before)
                await before().ConfigureAwait(false);
            var result = await inner.MutateAsync(expected, change, cancellationToken).ConfigureAwait(false);
            if (change is StorageMutation.Delete && result.Applied && AfterMutateDelete is { } after)
                await after().ConfigureAwait(false);
            return result;
        }
        public Task CreateDirectoryAsync(string path, CancellationToken cancellationToken = default) => inner.CreateDirectoryAsync(path, cancellationToken);
        public Task DeleteAsync(string path, CancellationToken cancellationToken = default) => inner.DeleteAsync(path, cancellationToken);
        public Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken cancellationToken = default) =>
            inner.DeleteEmptyDirectoryAsync(path, allowedFile, cancellationToken);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => inner.MoveAsync(oldPath, newPath, cancellationToken);
        public void Forget(string path) => inner.Forget(path);
        public void ForgetCorrupt(string path) => inner.ForgetCorrupt(path);
        public void Dispose() => inner.Dispose();
    }
}
