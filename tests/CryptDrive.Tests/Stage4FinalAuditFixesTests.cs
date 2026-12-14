#pragma warning disable WPF0001
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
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

namespace CryptDrive.Tests;

/// <summary>
/// Regression tests for the Stage 4 Wave 2 final-audit fixes:
/// CB-02/FIX-11 (NativeVaultBackend.ListChildrenNowAsync absent-cache bypass &amp; remote deletion),
/// CB-05 &amp; CB-08 (NativeVault vault.cryptomator transient IOException propagation &amp; symlink.c9r preservation),
/// CB-06, CB-07 &amp; CB-10(1) (DriveApi Shared Drive changes, DriveVaultStorage DeleteEmptyDirectoryAsync binding &amp; Forget root listing invalidation),
/// CB-01 &amp; NN-03 (CopyVaultToDrive conflict rejection / same-vault resume / upload order &amp; dotfile auto-rename),
/// CB-13(1) &amp; FIX-25 (NativeUnlock.ImportAndUnlock epoch fence &amp; VaultKeys.RefreshCachedSoon deleted-cache guard),
/// CB-15, CB-16, CB-22, CB-24(1), FB-02 &amp; CB-28 (CFAPI status constant, ExplorerPane.Rebase filter clear, SecretBox re-mask caret, AltGr shortcut guard, GlideScroll termination &amp; General page subtitle).
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Stage4FinalAuditFixesTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "stage4-" + Guid.NewGuid().ToString("N")[..8]);

    public Stage4FinalAuditFixesTests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        NativeUnlock.BeforeUnlockCommitForTesting = null;
        VaultKeys.RememberedFolderForTesting.Value = null;
        AppSettings.PathForTesting.Value = null;
        GoogleAccount.SignedInForTesting.Value = null;
        GoogleAccounts.ForTesting.Value = null;
        GoogleAuth.ClientFileForTesting.Value = null;
        DriveSpace.SetForTesting(null);
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private (string Folder, byte[] Key) MakeLocalVault(string name, string password = "pw")
    {
        var dir = Path.Combine(_root, name);
        CryptomatorVaultCreator.Create(dir, password);
        return (dir, VaultKeys.UnlockWithPassword(dir, password));
    }

    private (MemoryDrive Drive, DriveVaultStorage Storage, byte[] Key) MakeDriveVault(string password = "pw")
    {
        var (local, key) = MakeLocalVault("seed-" + Guid.NewGuid().ToString("N")[..6], password);
        var drive = new MemoryDrive();
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-" + Guid.NewGuid().ToString("N")[..6] + ".txt")
        };
        var (files, emptyFolders) = TransferQueue.VaultFilesOf(local);
        foreach (var empty in emptyFolders)
            storage.CreateDirectory(Path.GetRelativePath(local, empty).Replace('\\', '/'));
        foreach (var file in files)
            storage.WriteAllBytes(Path.GetRelativePath(local, file).Replace('\\', '/'), File.ReadAllBytes(file));
        return (drive, storage, key);
    }

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        var ready = new ManualResetEventSlim();
        Dispatcher? dispatcher = null;
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        })
        { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait(TimeSpan.FromSeconds(10));
        return (dispatcher!, () =>
        {
            dispatcher!.InvokeShutdown();
            thread.Join(TimeSpan.FromSeconds(10));
        });
    }

    private static async Task<TransferJob> WaitFinishedAsync(TransferJob job)
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (job.IsActive && DateTime.UtcNow < deadline) await Task.Delay(20);
        Assert.False(job.IsActive, $"Transfer job did not finish: {job.State} ({job.Detail})");
        return job;
    }

    // ---------------------------------------------------------------- 1. CB-02 / FIX-11

    [Fact]
    public async Task CB02_FIX11_ListChildrenNow_bypasses_absent_cache_and_handles_remote_deletion_cleanly()
    {
        var (drive, storageA, key) = MakeDriveVault();
        using var storageB = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-b-" + Guid.NewGuid().ToString("N")[..6] + ".txt")
        };
        using var vaultA = new NativeVault(storageA, key.ToArray());
        using var vaultB = new NativeVault(storageB, key.ToArray());
        await using var backendA = new NativeVaultBackend(vaultA);

        // Prime PC-A's caches while "docs" and "docs/sub" do not exist yet.
        Assert.Empty(await backendA.ListChildrenAsync(""));
        Assert.Empty(await backendA.ListChildrenAsync("docs"));
        Assert.Empty(await backendA.ListChildrenAsync("docs/sub"));

        // PC-B creates case-mismatched "Docs/sub/hello.txt" remotely.
        await vaultB.CreateDirectoryAsync("Docs");
        await vaultB.CreateDirectoryAsync("Docs/sub");
        await vaultB.WriteAsync("Docs/sub/hello.txt", new MemoryStream(Encoding.UTF8.GetBytes("hi")));

        // ListChildrenNowAsync ("now: true") must bypass the negative cache for both nested and case-mismatched paths.
        var subChildren = await backendA.ListChildrenNowAsync("docs/sub");
        Assert.Equal(["Docs/sub/hello.txt"], subChildren.Select(e => e.Path).ToArray());

        var docsChildren = await backendA.ListChildrenNowAsync("docs");
        Assert.Equal(["Docs/sub"], docsChildren.Select(e => e.Path).ToArray());

        // PC-B deletes "Docs" remotely; PC-A must return [] (never DirectoryNotFoundException) and clear stale index entries.
        await vaultB.DeleteAsync("Docs");
        Assert.Empty(await backendA.ListChildrenNowAsync("docs"));
        Assert.Empty(await backendA.ListChildrenNowAsync("docs/sub"));
        Assert.DoesNotContain(backendA.Index.Entries.Keys, path => path.StartsWith("Docs", StringComparison.OrdinalIgnoreCase));
    }

    // ---------------------------------------------------------------- 2. CB-05 & CB-08

    private sealed class FaultingConfigStorage(string location, LocalVaultStorage inner, Func<Exception>? onConfigRead) : IVaultStorage
    {
        public string Location => location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path)
        {
            if (string.Equals(path, VaultKeys.VaultConfigFile, StringComparison.Ordinal) && onConfigRead is not null)
                throw onConfigRead();
            return inner.ReadAllBytes(path);
        }
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            inner.OpenReadSessionAsync(path, expectedRevision, cancellationToken);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) =>
            inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Dispose() => inner.Dispose();
    }

    [Fact]
    public void CB05_NativeVault_propagates_transient_IOException_when_reading_vault_config()
    {
        var (dir, key) = MakeLocalVault("cb05");
        var uniqueLocation = "test-cb05://" + Guid.NewGuid().ToString("N");
        using var failing = new FaultingConfigStorage(uniqueLocation, new LocalVaultStorage(dir), () => new IOException("transient read error"));

        var error = Assert.Throws<IOException>(() => new NativeVault(failing, key.ToArray()));
        Assert.Contains("transient read error", error.Message);

        // FileNotFoundException still falls back cleanly to the default threshold.
        using var missing = new FaultingConfigStorage(uniqueLocation + "-missing", new LocalVaultStorage(dir), () => new FileNotFoundException("missing"));
        using var opened = new NativeVault(missing, key.ToArray());
        Assert.NotNull(opened);
    }

    private sealed class FailingReadStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => 64;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new IOException("aborted write");
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => throw new IOException("aborted write");
        public override long Seek(long offset, SeekOrigin origin) => 0;
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CB08_RemoveUnfinishedAsync_preserves_c9s_directory_containing_symlink_c9r()
    {
        var (dir, key) = MakeLocalVault("cb08");
        using var format = new CryptomatorFormat(key.ToArray());
        var longName = new string('s', 190) + ".txt";
        var encrypted = format.EncryptName(longName, "") + ".c9r";
        Assert.True(encrypted.Length > CryptomatorFormat.ShorteningThreshold);
        var shortenedNode = format.DirectoryPath("") + "/" + CryptomatorFormat.ShortenedName(encrypted);

        using var localStorage = new LocalVaultStorage(dir);
        localStorage.CreateDirectory(shortenedNode);
        localStorage.WriteAllBytes(shortenedNode + "/name.c9s", Encoding.UTF8.GetBytes(encrypted));
        localStorage.WriteAllBytes(shortenedNode + "/symlink.c9r", Encoding.UTF8.GetBytes("target"));

        using var vault = new NativeVault(dir, key.ToArray());
        // Trigger WriteAsync failure on the same shortened node so its catch block runs RemoveUnfinishedAsync(node).
        await Assert.ThrowsAsync<IOException>(() => vault.WriteAsync(longName, new FailingReadStream()));

        Assert.True(localStorage.DirectoryExists(shortenedNode));
        Assert.True(localStorage.FileExists(shortenedNode + "/symlink.c9r"));

        // Control: a genuinely unfinished .c9s folder holding only name.c9s is still removed on write failure.
        var emptyLongName = new string('e', 190) + ".txt";
        var emptyEncrypted = format.EncryptName(emptyLongName, "") + ".c9r";
        var emptyNode = format.DirectoryPath("") + "/" + CryptomatorFormat.ShortenedName(emptyEncrypted);
        await Assert.ThrowsAsync<IOException>(() => vault.WriteAsync(emptyLongName, new FailingReadStream()));
        Assert.False(localStorage.DirectoryExists(emptyNode));
    }

    // ---------------------------------------------------------------- 3. CB-06, CB-07, CB-10(1)

    private sealed class StaticJsonHandler(string json) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            });
    }

    [Fact]
    public async Task CB06_ChangesCoreAsync_skips_shared_drive_entries_without_fileId()
    {
        const string payload = """
            {
              "newStartPageToken": "tok-2",
              "changes": [
                { "changeType": "drive", "driveId": "0ADrive123", "removed": false },
                { "changeType": "file", "fileId": "", "removed": false },
                { "changeType": "file", "fileId": "file-1", "removed": false, "file": { "id": "file-1", "name": "a.c9r", "mimeType": "application/octet-stream", "size": "12", "modifiedTime": "2026-11-01T00:00:00.000Z", "parents": ["p1"] } }
              ]
            }
            """;
        var api = new DriveApi(_ => Task.FromResult("token"), new StaticJsonHandler(payload)) { RetryDelay = TimeSpan.FromMilliseconds(1) };

        var (changes, next) = await api.ChangesAsync("tok-1", CancellationToken.None);

        Assert.Equal("tok-2", next);
        var single = Assert.Single(changes);
        Assert.Equal("file-1", single.FileId);
        Assert.Equal("a.c9r", single.Item?.Name);
    }

    [Fact]
    public async Task CB07_DeleteEmptyDirectoryAsync_binds_to_expected_item_id_and_returns_false_when_missing_or_replaced()
    {
        var drive = new MemoryDrive();
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-cb07.txt")
        };

        // Missing folder returns false cleanly.
        Assert.False(await storage.DeleteEmptyDirectoryAsync("nonexistent"));

        // Replaced folder after emptiness check must not trash the replacement folder.
        var original = drive.Add(MemoryDrive.RootId, "target", folder: true);
        MemoryDrive.Item? replacement = null;
        var originalGets = 0;
        drive.Intercept = (request, id, _) =>
        {
            if (request.Method == HttpMethod.Get && id == original.Id && ++originalGets == 2 && replacement is null)
            {
                // On DeleteCoreAsync's strongly-consistent files.get(original.Id), simulate concurrent trash + replacement.
                lock (drive.Items)
                {
                    if (drive.Items[original.Id] is { Trashed: false } cur)
                    {
                        cur.Trashed = true;
                        replacement = drive.Add(MemoryDrive.RootId, "target", folder: true);
                    }
                }
            }
            return null;
        };

        var deleted = await storage.DeleteEmptyDirectoryAsync("target");

        Assert.False(deleted);
        Assert.NotNull(replacement);
        Assert.False(replacement!.Trashed);
        Assert.DoesNotContain(replacement.Id, drive.Destructive);
    }

    [Fact]
    public async Task CB10_Forget_top_level_file_invalidates_root_directory_listing_cache()
    {
        var drive = new MemoryDrive();
        drive.Add(MemoryDrive.RootId, "masterkey.cryptomator", folder: false, content: "mk"u8.ToArray());
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId)
        {
            PageTokenFile = Path.Combine(_root, "cursor-cb10.txt")
        };

        // Populate _listed[""] via root listing.
        var initial = await storage.ListAsync("");
        Assert.Single(initial);

        // Another client adds a new root-level file.
        drive.Add(MemoryDrive.RootId, "vault.cryptomator", folder: false, content: "vc"u8.ToArray());
        Assert.Null(await storage.FindAsync("vault.cryptomator"));

        // Forgetting a root-level file ("masterkey.cryptomator") must also invalidate _listed[""].
        storage.Forget("masterkey.cryptomator");
        var found = await storage.FindAsync("vault.cryptomator");
        Assert.NotNull(found);
        Assert.Equal("vault.cryptomator", found!.Name);
    }

    // ---------------------------------------------------------------- 4. CB-01 & NN-03

    [Fact]
    public async Task CB01_CopyVaultToDrive_orders_files_rejects_collisions_and_resumes_matching_vault()
    {
        var (vaultA, _) = MakeLocalVault("vault-a", "pw-a");
        var (vaultB, _) = MakeLocalVault("vault-b", "pw-b");

        // Verify VaultFilesOf places masterkey.cryptomator first and vault.cryptomator last.
        var (orderedFiles, _) = TransferQueue.VaultFilesOf(vaultA);
        Assert.True(orderedFiles.Count >= 2);
        Assert.Equal("masterkey.cryptomator", Path.GetFileName(orderedFiles[0]));
        Assert.Equal("vault.cryptomator", Path.GetFileName(orderedFiles[^1]));

        var drive = new MemoryDrive();
        drive.Items["root"] = new MemoryDrive.Item { Id = "root", Name = "My Drive", IsFolder = true };
        var cloudFolder = drive.Add("root", VaultCatalog.CloudFolderName, folder: true);

        // Collision 1: remote folder holds a different vault's masterkey.cryptomator.
        var collidingVault = drive.Add(cloudFolder.Id, "OtherVault", folder: true);
        drive.Add(collidingVault.Id, "masterkey.cryptomator", folder: false, content: File.ReadAllBytes(Path.Combine(vaultB, "masterkey.cryptomator")));

        // Collision 2: remote folder holds arbitrary non-vault files.
        var collidingPlain = drive.Add(cloudFolder.Id, "PlainFolder", folder: true);
        drive.Add(collidingPlain.Id, "notes.txt", folder: false, content: "unrelated"u8.ToArray());

        // Resume: remote folder holds vaultA's own masterkey.cryptomator (interrupted before vault.cryptomator).
        var resumeFolder = drive.Add(cloudFolder.Id, "ResumeVault", folder: true);
        drive.Add(resumeFolder.Id, "masterkey.cryptomator", folder: false, content: File.ReadAllBytes(Path.Combine(vaultA, "masterkey.cryptomator")));

        var registry = new GoogleAccountRegistry(null, null, drive);
        var account = registry.AddForTesting("owner@example.com");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var arrived = false;

            var job1 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "OtherVault", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job1.State);
            Assert.Equal(0, drive.ContentBytesSent);
            Assert.False(arrived);

            var job2 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "PlainFolder", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job2.State);
            Assert.Equal(0, drive.ContentBytesSent);
            Assert.False(arrived);

            var arrivedDone = new TaskCompletionSource<DriveVault>(TaskCreationOptions.RunContinuationsAsynchronously);
            var job3 = await WaitFinishedAsync(queue.CopyVaultToDrive(vaultA, "ResumeVault", account, v => arrivedDone.TrySetResult(v)));
            Assert.Equal(TransferState.Completed, job3.State);
            var landed = await arrivedDone.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(resumeFolder.Id, landed.FolderId);
            Assert.Contains(drive.Children(resumeFolder.Id), item => item.Name == "vault.cryptomator");
        }
        finally { stop(); }
    }

    [Fact]
    public void NN03_Dotfile_auto_rename_keeps_leading_dot_before_counter()
    {
        Assert.Equal(".gitignore (2)", TransferQueue.UniqueName(".gitignore", isDirectory: false, name => name == ".gitignore"));

        var folder = Directory.CreateDirectory(Path.Combine(_root, "dotfiles")).FullName;
        File.WriteAllText(Path.Combine(folder, ".gitignore"), "bin/\n");
        var nextLocal = TransferQueue.FreeLocalName(folder, ".gitignore");
        Assert.Equal(".gitignore (2)", Path.GetFileName(nextLocal));

        Assert.Equal(".gitignore - コピー", VaultExplorerWindow.CopyName([".gitignore"], ".gitignore", isDirectory: false));
    }

    // ---------------------------------------------------------------- 5. CB-13(1) & FIX-25

    [Fact]
    public void CB13_ImportAndUnlock_epoch_fence_prevents_key_resurrection_on_concurrent_LockAll()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cb13-settings.json");
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "cb13-keys");
        new AppSettings().Save();

        var (localVault, _) = MakeLocalVault("cb13-vault", "secret-pw");
        var drive = new MemoryDrive();
        var registry = new GoogleAccountRegistry(null, null, drive);
        var session = registry.AddForTesting("owner@example.com");

        var provisional = new VaultProfile
        {
            Id = "vlt-cb13-" + Guid.NewGuid().ToString("N")[..6],
            Name = "ImportVault",
            EncryptedFolder = localVault
        };

        try
        {
            // Simulate concurrent LockAll firing after key verification and right before ImportAndUnlock commits.
            NativeUnlock.BeforeUnlockCommitForTesting = () => NativeUnlock.LockAll([provisional], forgetRemembered: true);
            var imported = NativeUnlock.ImportAndUnlock(
                provisional,
                session,
                "secret-pw",
                isRecoveryKey: false,
                remember: true,
                (settings, profile) => settings with { Vaults = [.. settings.Vaults, profile] });

            Assert.False(imported.Unlocked);
            Assert.False(NativeUnlock.HasKeyInMemory(imported.Profile));
            Assert.False(VaultKeys.IsRemembered(imported.Profile.Id));
        }
        finally
        {
            NativeUnlock.BeforeUnlockCommitForTesting = null;
            NativeUnlock.LockAll([provisional], forgetRemembered: true);
        }
    }

    private sealed class GatedRemoteMasterkeyStorage(string location, byte[] latestBytes, ManualResetEventSlim enteredRead, ManualResetEventSlim releaseRead, ManualResetEventSlim readReturned) : IVaultStorage
    {
        public string Location => location;
        public bool IsRemote => true;
        public StorageEntry? Find(string path) => null;
        public IReadOnlyList<StorageEntry> List(string directory) => [];
        public byte[] ReadAllBytes(string path)
        {
            enteredRead.Set();
            releaseRead.Wait(TimeSpan.FromSeconds(5));
            try { return latestBytes; }
            finally { readReturned.Set(); }
        }
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void WriteAllBytes(string path, byte[] content) => throw new NotSupportedException();
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken) => throw new NotSupportedException();
        public void CreateDirectory(string path) => throw new NotSupportedException();
        public void Delete(string path) => throw new NotSupportedException();
        public void Move(string oldPath, string newPath) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public void FIX25_RefreshCachedSoon_does_not_recreate_deleted_cache_file()
    {
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "fix25-keys");
        var (vault1, _) = MakeLocalVault("fix25-v1", "pw");
        var (vault2, _) = MakeLocalVault("fix25-v2", "pw");
        var oldMasterkey = File.ReadAllBytes(Path.Combine(vault1, VaultKeys.MasterkeyFile));
        var newMasterkey = File.ReadAllBytes(Path.Combine(vault2, VaultKeys.MasterkeyFile));
        Assert.False(oldMasterkey.AsSpan().SequenceEqual(newMasterkey));

        var location = VaultStorage.GoogleDrivePrefix + "fix25-" + Guid.NewGuid().ToString("N");
        VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);
        var cachePath = VaultKeys.MetaPath(location, VaultKeys.MasterkeyFile);
        Assert.True(File.Exists(cachePath));

        using var enteredRead = new ManualResetEventSlim(false);
        using var releaseRead = new ManualResetEventSlim(false);
        using var readReturned = new ManualResetEventSlim(false);
        VaultStorage.Register(new GatedRemoteMasterkeyStorage(location, newMasterkey, enteredRead, releaseRead, readReturned));

        // UnlockWithPassword uses the cached copy and starts RefreshCachedSoon in the background.
        var key = VaultKeys.UnlockWithPassword(location, "pw");
        CryptographicOperations.ZeroMemory(key);

        Assert.True(enteredRead.Wait(TimeSpan.FromSeconds(5)), "RefreshCachedSoon did not start reading masterkey");
        // Vault is removed / forgotten while RefreshCachedSoon is in flight.
        VaultKeys.ForgetCachedFiles(location);
        Assert.False(File.Exists(cachePath));

        releaseRead.Set();
        Assert.True(readReturned.Wait(TimeSpan.FromSeconds(5)));
        Thread.Sleep(150);

        Assert.False(File.Exists(cachePath));
        Assert.Null(VaultKeys.CachedFile(location, VaultKeys.MasterkeyFile));
    }

    // ---------------------------------------------------------------- 6. CB-15, CB-16, CB-22, CB-24(1), FB-02, CB-28

    [Fact]
    public void CB15_and_CB16_CfapiStatus_constant_and_ExplorerPane_Rebase_clears_filter()
    {
        Assert.Equal(0xC000CF1Bu, CloudFilesProvider.StatusCloudFileRequestCanceled);

        var pane = new ExplorerPane(new ExplorerLocation("v1", "docs/sub"))
        {
            Filter = "report"
        };
        Assert.True(pane.ShowsSearch);

        Assert.True(pane.Rebase("v1", "docs", "archive"));
        Assert.Equal("archive/sub", pane.Path);
        Assert.Equal("", pane.Filter);
        Assert.False(pane.ShowsSearch);
    }

    [Fact]
    public void CB22_SecretBox_eye_toggle_remask_keeps_caret_at_end()
    {
        WindowPagesTests.OnSta(() =>
        {
            var box = new SecretBox();
            var host = new Window
            {
                Content = box,
                Width = 300,
                Height = 100,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                host.Show();
                box.Password = "secret";
                box.Reveal(true);
                Assert.True(box.IsRevealed);
                box.Reveal(false);
                Assert.False(box.IsRevealed);

                // Typing a character into the re-masked PasswordBox must append at Password.Length, not prepend at index 0.
                var hidden = box.Children.OfType<PasswordBox>().Single();
                var composition = new TextComposition(InputManager.Current, hidden, "!");
                var args = new TextCompositionEventArgs(InputManager.Current.PrimaryKeyboardDevice, composition)
                {
                    RoutedEvent = TextCompositionManager.TextInputEvent
                };
                hidden.RaiseEvent(args);

                Assert.Equal("secret!", box.Password);
            }
            finally { host.Close(); }
        });
    }

    [Fact]
    public void CB24_VaultExplorerWindow_AltGr_does_not_trigger_Ctrl_only_shortcuts()
    {
        var (vaultDir, key) = MakeLocalVault("cb24");
        var vault = new VaultProfile { Id = "vlt-cb24-" + Guid.NewGuid().ToString("N")[..6], Name = "AltGrTest", EncryptedFolder = vaultDir };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "cb24-settings.json");
        new AppSettings { Vaults = [vault] }.Save();

        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                ShowTransfer = (_, _) => { },
                ProviderFor = _ => null,
                OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id) { ShowActivated = false };
            try
            {
                static bool Press(VaultExplorerWindow w, Key k, ModifierKeys mods)
                {
                    w.ModifiersForTesting = () => mods;
                    using var source = new HwndSource(new HwndSourceParameters("keys"));
                    var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, k) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                    w.RaiseEvent(args);
                    return args.Handled;
                }

                // AltGr (Ctrl+Alt) must not fire Ctrl-only or Alt-only shortcuts.
                foreach (var k in new[] { Key.T, Key.W, Key.L, Key.F, Key.E, Key.N, Key.C, Key.V, Key.A, Key.D })
                    Assert.False(Press(window, k, ModifierKeys.Control | ModifierKeys.Alt), $"AltGr+{k} should not be handled");

                // Control check: pure Ctrl+T still works.
                Assert.True(Press(window, Key.T, ModifierKeys.Control));
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    [Fact]
    public void FB02_and_CB28_GlideScroll_terminates_on_shrink_or_hide_and_General_subtitle_excludes_license()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "fb02-settings.json");
        new AppSettings().Save();

        WindowPagesTests.OnSta(() =>
        {
            var window = new CryptDriveWindow(_ => null, () => [])
            {
                ThemeMode = ThemeMode.Light,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -20000,
                Top = -20000,
                ShowInTaskbar = false,
                ShowActivated = false
            };
            try
            {
                // CB-28: General page has heading only (no subtitle, no "ライセンス、" reference).
                var general = window.BuildPageForTesting(CryptDriveWindow.Page.General, CryptDriveWindow.DefaultWidth);
                var texts = AllVisuals<TextBlock>(general).Select(t => t.Text).ToList();
                Assert.Contains("全般", texts);
                Assert.DoesNotContain("表示と言語、自動開始、通知領域アイコン、自動解錠の鍵を設定します。", texts);
                Assert.DoesNotContain(texts, t => t.Contains("ライセンス、", StringComparison.Ordinal));

                // FB-02: GlideScroll terminates both when !IsVisible and when ScrollableHeight shrinks below target.
                var scrollTargetField = typeof(CryptDriveWindow).GetField("_scrollTarget", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var scrollField = typeof(CryptDriveWindow).GetField("_scroll", BindingFlags.Instance | BindingFlags.NonPublic)!;
                var glideMethod = typeof(CryptDriveWindow).GetMethod("GlideScroll", BindingFlags.Instance | BindingFlags.NonPublic)!;

                // 1) When window is not visible, GlideScroll immediately clears _scrollTarget and stops.
                scrollTargetField.SetValue(window, 250.0);
                glideMethod.Invoke(window, [null, EventArgs.Empty]);
                Assert.Null(scrollTargetField.GetValue(window));

                // 2) When window is visible and ScrollableHeight shrinks to 0 (below target), GlideScroll clamps and terminates.
                window.Show();
                var scroll = (ScrollViewer)scrollField.GetValue(window)!;
                scroll.Content = new Border { Height = 20 }; // ScrollableHeight == 0
                scroll.UpdateLayout();
                Assert.Equal(0.0, scroll.ScrollableHeight);

                scrollTargetField.SetValue(window, 500.0);
                glideMethod.Invoke(window, [null, EventArgs.Empty]);
                Assert.Null(scrollTargetField.GetValue(window));
            }
            finally { window.Close(); }
        });
    }

    private static IEnumerable<T> AllVisuals<T>(DependencyObject root) where T : DependencyObject
    {
        if (root is T match) yield return match;
        if (root is Visual or System.Windows.Media.Media3D.Visual3D)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var i = 0; i < count; i++)
                foreach (var child in AllVisuals<T>(VisualTreeHelper.GetChild(root, i)))
                    yield return child;
        }
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            foreach (var nested in AllVisuals<T>(child))
                yield return nested;
    }
}
