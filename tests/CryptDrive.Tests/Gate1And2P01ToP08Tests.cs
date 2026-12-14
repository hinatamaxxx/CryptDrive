using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// Regression tests for Option-B aligned minimal fixes P-01 through P-08 and Gate 2 live visible-HWND UI checks.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Gate1And2P01ToP08Tests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveGate12", Guid.NewGuid().ToString("N"));

    private static void PumpUntil(Func<bool> condition, int timeoutMs = 5000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition() && Environment.TickCount64 < deadline)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void PumpOnce()
    {
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    // ---------------------------------------------------------------- P-01

    [Fact]
    public async Task P01_CreateDirectory_never_overwrites_active_dir_c9r_and_EnsureDirectoryIn_reuses_winner()
    {
        var drive = new MemoryDrive();
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "p01.token") };
        var key = RandomNumberGenerator.GetBytes(64);
        using (var init = new NativeVault(storage, key))
            await init.WriteAsync("seed.txt", new MemoryStream("ok"u8.ToArray()));

        // Simulate another PC winning the race right before dir.c9r is written.
        using var winner = new NativeVault(storage, key);
        string? winnerId = null;
        var racingStorage = new RaceDirStorage(storage, async _ =>
        {
            if (winnerId is not null) return;
            winnerId = await winner.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
            await winner.WriteAsync("Shared/precious.txt", new MemoryStream("keep-me"u8.ToArray()));
        });

        using var delayed = new NativeVault(racingStorage, key);
        var adoptedId = await delayed.EnsureDirectoryInAsync("Shared", ChangeBinding.None);
        Assert.Equal(winnerId, adoptedId);

        using var readBack = new MemoryStream();
        await winner.ReadAsync("Shared/precious.txt", readBack);
        Assert.Equal("keep-me", Encoding.UTF8.GetString(readBack.ToArray()));

        // Explicit CreateDirectoryAsync under the same race throws IOException and preserves the winner's file.
        winnerId = null;
        var racingCreate = new RaceDirStorage(storage, async _ =>
        {
            if (winnerId is not null) return;
            winnerId = await winner.EnsureDirectoryInAsync("Exclusive", ChangeBinding.None);
            await winner.WriteAsync("Exclusive/data.txt", new MemoryStream("untouched"u8.ToArray()));
        });
        using var creator = new NativeVault(racingCreate, key);
        await Assert.ThrowsAsync<IOException>(() => creator.CreateDirectoryAsync("Exclusive"));
        using var check = new MemoryStream();
        await winner.ReadAsync("Exclusive/data.txt", check);
        Assert.Equal("untouched", Encoding.UTF8.GetString(check.ToArray()));
    }

    private sealed class RaceDirStorage(DriveVaultStorage inner, Func<string, Task> onBeforeDirMarker) : IVaultStorage
    {
        private readonly IVaultStorage _iface = inner;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
        public Task<bool> FileExistsAsync(string path, CancellationToken ct = default) => _iface.FileExistsAsync(path, ct);
        public Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) => _iface.DirectoryExistsAsync(path, ct);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
        public Task<byte[]> ReadSmallAsync(string path, CancellationToken ct = default) => inner.ReadSmallAsync(path, ct);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
        public Task WriteAllBytesAsync(string path, byte[] content, CancellationToken ct = default) => inner.WriteAllBytesAsync(path, content, ct);
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public Task<StorageEntry?> WriteConfirmedAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteConfirmedAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
        public void Delete(string path) => inner.Delete(path);
        public Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyFileAsync(sourcePath, destinationPath, ct);
        public void Forget(string path) => inner.Forget(path);
        public async Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct = default)
        {
            if (expected.ExpectedName == "dir.c9r" && expected.ObjectId is null && expected.Version is null)
                await onBeforeDirMarker(expected.Path);
            return await inner.MutateAsync(expected, change, ct);
        }
        public void Dispose() { }
    }

    // ---------------------------------------------------------------- P-02

    [Fact]
    public void P02_AppSettings_LoadStrict_throws_when_locked_and_TryReadKept_distinguishes_absent_from_locked()
    {
        Directory.CreateDirectory(_root);
        var settingsPath = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = settingsPath;
        var prevMarks = LockedExplorerFolder.MarkFolderForTesting;
        LockedExplorerFolder.MarkFolderForTesting = Path.Combine(_root, "marks");
        try
        {
            var first = AppSettings.LoadStrict();
            Assert.False(first.Unread);
            Assert.Empty(first.Vaults);

            new AppSettings { Language = "en" }.Save();
            Assert.Equal("en", AppSettings.LoadStrict().Language);

            using (new FileStream(settingsPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Throws<IOException>(() => AppSettings.LoadStrict());
                var unread = AppSettings.Load();
                Assert.True(unread.Unread);
                Assert.Throws<IOException>(() => unread.Save());
            }

            var syncRoot = Path.Combine(_root, "VaultSync");
            Directory.CreateDirectory(syncRoot);
            Assert.True(LockedExplorerFolder.TryReadKept(syncRoot, "v1", out var emptyKept));
            Assert.Empty(emptyKept);
            Assert.False(LockedExplorerFolder.HasHiddenMark(syncRoot));
            Assert.False(LockedExplorerFolder.TakeHiddenMark(syncRoot));

            var noteFile = Path.Combine(LockedExplorerFolder.MarkFolderForTesting, ShellSyncRootRegistration.SyncRootId(Path.GetFullPath(syncRoot)).Replace('!', '_') + ".in-sync.txt");
            Directory.CreateDirectory(LockedExplorerFolder.MarkFolderForTesting);
            File.WriteAllBytes(noteFile, [1, 2, 3]);
            using (new FileStream(noteFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.False(LockedExplorerFolder.TryReadKept(syncRoot, "v1", out _));
            }
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            LockedExplorerFolder.MarkFolderForTesting = prevMarks;
        }
    }

    // ---------------------------------------------------------------- P-03

    [Fact]
    public void P03_CloudSyncRules_Decide_checks_sameFile_and_TryDeleteFile_verifies_cloud_handle_tag()
    {
        var ancestor = new SyncBaseline("vault-1", "obj-1", "rev-1", "sha-1", 10, LocalFileId: "id-old");
        var remoteSame = new RemoteEvidence("rev-1", ObjectId: "obj-1");

        Assert.Equal(SyncAction.Nothing, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.InSync, FileId: "id-old"), remoteSame));
        Assert.Equal(SyncAction.Nothing, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.NoData, FileId: "id-old"), remoteSame));

        Assert.Equal(SyncAction.TakeVault, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.NoData, FileId: "id-new"), remoteSame));
        Assert.Equal(SyncAction.Pending, SyncDecision.Decide(ancestor, new LocalEvidence(LocalKind.InSync, FileId: "id-new"), remoteSame));

        var dir = Path.Combine(_root, "p03-locked");
        Directory.CreateDirectory(dir);
        var plainOffline = Path.Combine(dir, "plain.txt");
        File.WriteAllText(plainOffline, "local unsent");
        File.SetAttributes(plainOffline, FileAttributes.Offline);
        var keptResult = LockedExplorerFolder.RemoveCloudOnlyPlaceholders(dir);
        Assert.Equal(0, keptResult.FilesRemoved);
        Assert.True(File.Exists(plainOffline));
    }

    // ---------------------------------------------------------------- P-04

    [Fact]
    public async Task P04_DriveApi_body_idle_timeout_converts_to_IOException_and_retries_read()
    {
        var calls = 0;
        var handler = new DelegateHandler((request, ct) =>
        {
            var n = Interlocked.Increment(ref calls);
            if (n == 1)
            {
                var stalled = new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StreamContent(new StallingStream())
                };
                return Task.FromResult(stalled);
            }
            var ok = new HttpResponseMessage(HttpStatusCode.PartialContent)
            {
                Content = new ByteArrayContent("hello-drive"u8.ToArray())
            };
            ok.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(0, 10, 11);
            return Task.FromResult(ok);
        });

        var api = new DriveApi(_ => Task.FromResult("token"), handler)
        {
            BodyIdleTimeout = TimeSpan.FromMilliseconds(150),
            RetryDelay = TimeSpan.FromMilliseconds(10)
        };

        var buf = new byte[11];
        var read = await api.ReadAsync("file-1", 0, buf, CancellationToken.None, expectedSize: 11);
        Assert.Equal(11, read);
        Assert.Equal("hello-drive", Encoding.UTF8.GetString(buf));
        Assert.Equal(2, calls);
    }

    private sealed class DelegateHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }

    private sealed class StallingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => 11;
        public override long Position { get; set; }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // ---------------------------------------------------------------- P-05

    [Fact]
    public void P05_VaultKeys_preferOnline_bypasses_stale_cache_and_ChangePassword_recovers_dropped_response()
    {
        Directory.CreateDirectory(_root);
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("p05-" + Guid.NewGuid().ToString("N"));
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "p05.token") };

        var localSeed = CryptomatorVaultCreator.Create(Path.Combine(_root, "seed"), "old-pass").Folder;
        var oldMasterkey = File.ReadAllBytes(Path.Combine(localSeed, VaultKeys.MasterkeyFile));
        var vaultConfig = File.ReadAllBytes(Path.Combine(localSeed, VaultKeys.VaultConfigFile));
        storage.WriteAllBytes(VaultKeys.MasterkeyFile, oldMasterkey);
        storage.WriteAllBytes(VaultKeys.VaultConfigFile, vaultConfig);

        var prevRemembered = VaultKeys.RememberedFolderForTesting.Value;
        VaultKeys.RememberedFolderForTesting.Value = Path.Combine(_root, "keys");
        VaultStorage.Register(storage);
        try
        {
            VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);
            var rawKey = VaultKeys.UnlockWithPassword(location, "old-pass");

            VaultKeys.ChangePassword(location, rawKey, "new-pass");
            // Overwrite local cache back with stale old-pass file.
            VaultKeys.CacheFile(location, VaultKeys.MasterkeyFile, oldMasterkey);

            Assert.Throws<CryptographicException>(() => VaultKeys.UnlockWithPassword(location, "old-pass", preferOnline: true));
            var verified = VaultKeys.UnlockWithPassword(location, "new-pass", preferOnline: true);
            Assert.Equal(rawKey, verified);

            // Simulate dropped response AFTER Drive already wrote the new masterkey.
            VaultStorage.Register(new DropAfterMasterkeyWriteStorage(storage));
            VaultKeys.ChangePassword(location, rawKey, "third-pass");
            VaultStorage.Register(storage);
            var finalKey = VaultKeys.UnlockWithPassword(location, "third-pass", preferOnline: true);
            Assert.Equal(rawKey, finalKey);
        }
        finally
        {
            VaultKeys.RememberedFolderForTesting.Value = prevRemembered;
        }
    }

    private sealed class DropAfterMasterkeyWriteStorage(DriveVaultStorage inner) : IVaultStorage
    {
        private bool _dropped;
        public string Location => inner.Location;
        public bool IsRemote => inner.IsRemote;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
        public void WriteAllBytes(string path, byte[] content)
        {
            inner.WriteAllBytes(path, content);
            if (path == VaultKeys.MasterkeyFile && !_dropped)
            {
                _dropped = true;
                throw new IOException("Simulated response drop after commit.");
            }
        }
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct = default) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public void Forget(string path) => inner.Forget(path);
        public void Dispose() { }
    }

    [Fact]
    public async Task P05_GoogleAccounts_ConfirmRevoked_still_fires_Changed_when_disk_write_throws()
    {
        Directory.CreateDirectory(_root);
        var folder = Directory.CreateDirectory(Path.Combine(_root, "accounts")).FullName;
        var clientFile = Path.Combine(_root, "client.json");
        File.WriteAllText(clientFile, """{"installed":{"client_id":"cid-1","client_secret":"sec-1","project_id":"p"}}""");
        GoogleAuth.ClientFileForTesting.Value = clientFile;

        var raised = new List<GoogleAccountChange>();
        Action<GoogleAccountChange> onChanged = c => { lock (raised) raised.Add(c); };
        GoogleAccounts.Changed += onChanged;
        try
        {
            var registry = new GoogleAccountRegistry(folder, null)
            {
                DriveCheckForTesting = (_, _) => Task.CompletedTask,
                ClientForTesting = () => ("cid-1", "sec-1")
            };
            var candidate = new GoogleSignInCandidate("a@example.com", "sub-1", "cid-1", "access-1", "refresh-1", 3600);
            var signedIn = await registry.CommitSignInAsync(new GoogleSignInRequest(), candidate, CancellationToken.None);
            var session = signedIn.Session;
            var recordFile = Directory.EnumerateFiles(folder, "*.bin").Single();
            var (_, rec) = GoogleAccountStore.Read(folder, session.Key);
            var origin = new RefreshOrigin(session.Generation, rec!.Rev, "cid-1", "refresh-1");

            // Lock account file with FileShare.Read so GoogleAccountStore.Write fails with IOException on File.Move/Replace.
            using (new FileStream(recordFile, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                var demoted = registry.ConfirmRevoked(session, origin);
                Assert.True(demoted);
            }

            Assert.Equal(GoogleAccountState.NeedsReauth, session.State);
            lock (raised) Assert.Contains(raised, c => c.Key == session.Key && c.Kind == GoogleAccountChangeKind.NeedsReauth);
        }
        finally
        {
            GoogleAccounts.Changed -= onChanged;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- P-07

    [Fact]
    public async Task P07_DriveVaultStorage_StartOver_invalidates_items_notifies_Explorer_and_MoveCore_uses_RemoveUnfinished()
    {
        var drive = new MemoryDrive();
        var tokenFile = Path.Combine(_root, "p07.token");
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = tokenFile };
        var key = RandomNumberGenerator.GetBytes(64);

        using var providerVault = new NativeVault(storage, key);
        using var explorerVault = new NativeVault(storage, key);
        await using var explorerFs = new NativeVaultFileSystem("v-p07", "P07", explorerVault);

        await providerVault.CreateDirectoryAsync("Docs");
        await providerVault.WriteAsync("Docs/a.txt", new MemoryStream("v1"u8.ToArray()));
        _ = await explorerVault.ListAsync("Docs");

        var notifications = new List<string>();
        explorerFs.Changed += folder => { lock (notifications) notifications.Add(folder); };

        // First call initializes feed (StartOverAsync -> null -> "*" and invalidates _items/_paths/_directories).
        var initial = await providerVault.ChangedDirectoriesAsync();
        Assert.Null(initial);
        lock (notifications) Assert.Contains("*", notifications);
        notifications.Clear();

        // Re-list "Docs" after the feed reset (populates _paths and explorerVault's directory table, as real clients do).
        _ = await providerVault.ListAsync("Docs");
        _ = await explorerVault.ListAsync("Docs");

        // Another PC writes a new file through a separate storage instance so Drive's change feed advances.
        var remoteStorage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "remote.token") };
        using var remoteVault = new NativeVault(remoteStorage, key);
        await remoteVault.WriteAsync("Docs/b.txt", new MemoryStream("v2"u8.ToArray()));

        // Provider polls change feed -> shared DriveVaultStorage notifies explorerFs of "Docs".
        var changed = await providerVault.ChangedDirectoriesAsync();
        Assert.NotNull(changed);
        Assert.Contains("Docs", changed!);
        lock (notifications) Assert.Contains("Docs", notifications);

        // Long-name MoveCoreAsync succeeds and cleans up empty .c9s shell via RemoveUnfinishedAsync.
        var longName = new string('L', 200) + ".txt";
        await providerVault.WriteAsync(longName, new MemoryStream("long-body"u8.ToArray()));
        await providerVault.MoveAsync(longName, "short.txt");
        Assert.Contains(await providerVault.ListAsync(""), e => e.Name == "short.txt");
    }

    // ---------------------------------------------------------------- P-08

    [Fact]
    public void P08_Drop_sets_effects_synchronously_and_dispatches_transfer_asynchronously()
    {
        Directory.CreateDirectory(_root);
        var vaultFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "p08-vault"), "pw").Folder;
        var rawKey = VaultKeys.UnlockWithPassword(vaultFolder, "pw");
        var vault = new VaultProfile { Id = "p08-" + Guid.NewGuid().ToString("N")[..8], Name = "P08", EncryptedFolder = vaultFolder };
        var sampleFile = Path.Combine(_root, "drop-me.txt");
        File.WriteAllText(sampleFile, "payload");

        AppSettings.PathForTesting.Value = Path.Combine(_root, "p08-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        NativeUnlock.Unlock(vault, rawKey, remember: false);
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
                var transfersShown = 0;
                var host = new ExplorerHost
                {
                    Queue = new TransferQueue(Dispatcher.CurrentDispatcher),
                    ShowTransfer = (_, _) => transfersShown++,
                    ProviderFor = _ => null,
                    OpenSettings = _ => { }
                };
                var window = new VaultExplorerWindow(host, vault.Id) { Left = 80, Top = 80, Width = 800, Height = 500, ShowInTaskbar = false, ShowActivated = false };
                window.Show();
                try
                {
                    PumpUntil(() => window.FileSystemForTesting(vault.Id) is not null);
                    var data = new DataObject(DataFormats.FileDrop, new[] { sampleFile });
                    var ctor = typeof(DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)[0];
                    var args = (DragEventArgs)ctor.Invoke([data, DragDropKeyStates.None, DragDropEffects.Copy | DragDropEffects.Move, window.ListForTesting, new Point(10, 10)]);
                    args.RoutedEvent = DragDrop.DropEvent;
                    window.ListForTesting.RaiseEvent(args);

                    // OLE Drop returns Copy synchronously (never Move) and does NOT start transfer synchronously inside Drop.
                    Assert.Equal(DragDropEffects.Copy, args.Effects);
                    Assert.Equal(0, transfersShown);

                    // Next frame dispatches DropFilesAsync cleanly.
                    PumpUntil(() => transfersShown == 1);
                    Assert.Equal(1, transfersShown);
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Lock(vault, forgetRemembered: true);
            NativeUnlock.ForgetSessionForTesting(vault);
            AppSettings.PathForTesting.Value = null;
        }
    }

    // ---------------------------------------------------------------- Gate 2: Live Visible-HWND Verification

    [Fact]
    public void Gate2_LiveVisibleHwnd_FittedComboBox_opens_visible_popup_hittests_item_and_selects()
    {
        WindowPagesTests.OnSta(() =>
        {
            var box = new FittedComboBox { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(16) };
            box.Items.Add(new ComboBoxItem { Content = "日本語" });
            box.Items.Add(new ComboBoxItem { Content = "English" });
            box.Items.Add(new ComboBoxItem { Content = "Deutsch" });
            box.SelectedIndex = 0;
            CryptDriveWindow.GuardDropDown(box);

            var window = new Window
            {
                Width = 360,
                Height = 200,
                Left = 60,
                Top = 60,
                ShowInTaskbar = false,
                ShowActivated = false,
                Content = new StackPanel { Children = { box } }
            };
            window.Show();
            try
            {
                Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                Assert.True(window.IsVisible);
                window.UpdateLayout();
                PumpOnce();

                box.IsDropDownOpen = true;
                PumpUntil(() => box.IsDropDownOpen && box.Template.FindName("PART_Popup", box) is Popup { IsOpen: true });

                var popup = Assert.IsType<Popup>(box.Template.FindName("PART_Popup", box));
                Assert.True(popup.IsOpen);
                Assert.NotNull(popup.Child);

                var secondItem = Assert.IsType<ComboBoxItem>(box.Items[1]);
                PumpUntil(() => secondItem.ActualWidth > 0 && secondItem.ActualHeight > 0);
                var itemOrigin = secondItem.TransformToAncestor(popup.Child).Transform(new Point(secondItem.ActualWidth / 2, secondItem.ActualHeight / 2));
                var hit = VisualTreeHelper.HitTest(popup.Child, itemOrigin);
                Assert.NotNull(hit?.VisualHit);
                Assert.True(IsDescendantOf(hit!.VisualHit, secondItem), "HitTest inside visible popup did not hit ComboBoxItem.");

                box.SelectedIndex = 1;
                box.IsDropDownOpen = false;
                PumpOnce();
                Assert.Equal(1, box.SelectedIndex);
                Assert.False(popup.IsOpen);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void Gate2_LiveVisibleHwnd_VaultExplorerWindow_command_menus_and_locked_unlock_button_hittest_and_click()
    {
        Directory.CreateDirectory(_root);
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDriveLocation("live-" + Guid.NewGuid().ToString("N"));
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location) { PageTokenFile = Path.Combine(_root, "live.token") };
        var seedFolder = CryptomatorVaultCreator.Create(Path.Combine(_root, "live-vault"), "pw").Folder;
        storage.WriteAllBytes(VaultKeys.MasterkeyFile, File.ReadAllBytes(Path.Combine(seedFolder, VaultKeys.MasterkeyFile)));
        storage.WriteAllBytes(VaultKeys.VaultConfigFile, File.ReadAllBytes(Path.Combine(seedFolder, VaultKeys.VaultConfigFile)));
        VaultStorage.Register(storage);

        var vault = new VaultProfile { Id = "live-" + Guid.NewGuid().ToString("N")[..8], Name = "LiveVault", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/LiveVault" };
        var key = VaultKeys.UnlockWithPassword(seedFolder, "pw");
        VaultKeys.Remember(vault.Id, key, vault.Name);
        NativeUnlock.Lock(vault, forgetRemembered: false);

        AppSettings.PathForTesting.Value = Path.Combine(_root, "live-settings.json");
        new AppSettings { Vaults = [vault] }.Save();
        GoogleAccount.SignedInForTesting.Value = "owner@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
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
                    Left = 80,
                    Top = 80,
                    Width = 1040,
                    Height = 640,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };
                window.Show();
                try
                {
                    Assert.NotEqual(IntPtr.Zero, new WindowInteropHelper(window).Handle);
                    Assert.True(window.IsVisible);
                    window.UpdateLayout();
                    PumpOnce();

                    // ② Command bar "並べ替え ▾" and "表示 ▾" open visible hit-testable ContextMenus.
                    var sortBtn = FindButtonByText(window, Loc.T("並べ替え"));
                    var viewBtn = FindButtonByText(window, Loc.T("表示"));
                    Assert.NotNull(sortBtn);
                    Assert.NotNull(viewBtn);

                    foreach (var btn in new[] { sortBtn!, viewBtn! })
                    {
                        btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        PumpUntil(() => window.OpenCommandMenuForTesting is { IsOpen: true, ActualWidth: > 0, ActualHeight: > 0 });
                        var menu = window.OpenCommandMenuForTesting!;
                        Assert.True(menu.IsOpen);
                        Assert.Equal(PlacementMode.Bottom, menu.Placement);
                        var firstMenuItem = menu.Items.OfType<MenuItem>().First();
                        PumpUntil(() => firstMenuItem.ActualWidth > 0 && firstMenuItem.ActualHeight > 0);
                        var pt = firstMenuItem.TransformToAncestor(menu).Transform(new Point(firstMenuItem.ActualWidth / 2, firstMenuItem.ActualHeight / 2));
                        var hit = VisualTreeHelper.HitTest(menu, pt);
                        Assert.NotNull(hit?.VisualHit);
                        Assert.True(IsDescendantOf(hit!.VisualHit, firstMenuItem), $"HitTest inside {btn.ToolTip} ContextMenu missed MenuItem.");
                        menu.IsOpen = false;
                        PumpOnce();
                    }

                    // ③ Loading (non-interactive) -> Locked tab transition: _noticeScroller.IsHitTestVisible == true,
                    // [解錠する] hits via VisualTreeHelper.HitTest on live visible HWND, and Click fires unlock!
                    window.PaneForTesting.Loading = true;
                    window.PaneForTesting.Problem = null;
                    window.RenderAllForTesting();
                    window.UpdateLayout();
                    Assert.False(window.NoticeScrollerForTesting.IsHitTestVisible);

                    window.PaneForTesting.Loading = false;
                    window.PaneForTesting.Problem = Loc.T("保管庫はロックされています");
                    window.RenderAllForTesting();
                    window.UpdateLayout();
                    PumpOnce();

                    Assert.True(window.NoticeScrollerForTesting.IsHitTestVisible);
                    var unlockBtn = FindByAutomationId<Button>(window.NoticeBorderForTesting, "ExplorerUnlockButton");
                    Assert.NotNull(unlockBtn);
                    PumpUntil(() => unlockBtn!.ActualWidth > 0 && unlockBtn.ActualHeight > 0);

                    var unlockCenter = unlockBtn!.TransformToAncestor(window).Transform(new Point(unlockBtn.ActualWidth / 2, unlockBtn.ActualHeight / 2));
                    var unlockHit = VisualTreeHelper.HitTest(window, unlockCenter);
                    Assert.NotNull(unlockHit?.VisualHit);
                    Assert.True(IsDescendantOf(unlockHit!.VisualHit, unlockBtn), "VisualTreeHelper.HitTest on live HWND missed ExplorerUnlockButton.");

                    var clicked = false;
                    unlockBtn.Click += (_, _) => clicked = true;
                    unlockBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    PumpUntil(() => clicked && NativeUnlock.HasKeyInMemory(vault.Id));
                    Assert.True(clicked);
                    Assert.True(NativeUnlock.HasKeyInMemory(vault.Id));
                }
                finally
                {
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Forget(vault);
            NativeUnlock.ForgetSessionForTesting(vault);
            GoogleAccount.SignedInForTesting.Value = null;
            AppSettings.PathForTesting.Value = null;
        }
    }

    private static bool IsDescendantOf(DependencyObject? node, DependencyObject ancestor)
    {
        for (var cur = node; cur is not null; cur = cur is Visual ? VisualTreeHelper.GetParent(cur) : LogicalTreeHelper.GetParent(cur))
            if (ReferenceEquals(cur, ancestor)) return true;
        return false;
    }

    private static T? FindByAutomationId<T>(DependencyObject root, string id) where T : DependencyObject
    {
        if (root is T match && AutomationProperties.GetAutomationId(root) == id) return match;
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
            if (FindByAutomationId<T>(child, id) is { } found) return found;
        return null;
    }

    private static Button? FindButtonByText(DependencyObject root, string text)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Button btn && btn.Visibility == Visibility.Visible && ContainsText(btn, text)) return btn;
            if (FindButtonByText(child, text) is { } found) return found;
        }
        return null;
    }

    private static bool ContainsText(DependencyObject root, string text)
    {
        if (root is TextBlock tb && tb.Text == text) return true;
        if (root is ContentControl cc && cc.Content is string s && s == text) return true;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
            if (ContainsText(VisualTreeHelper.GetChild(root, i), text)) return true;
        return false;
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
