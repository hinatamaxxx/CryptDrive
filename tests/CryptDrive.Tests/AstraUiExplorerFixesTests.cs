using System.Windows.Controls;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

[Collection(LanguageCollection.Name)]
public sealed class AstraUiExplorerFixesTests
{
    private static void Wait(Task task)
    {
        var frame = new DispatcherFrame();
        var wait = task.WaitAsync(TimeSpan.FromSeconds(15));
        wait.GetAwaiter().OnCompleted(() => frame.Continue = false);
        Dispatcher.PushFrame(frame);
        wait.GetAwaiter().GetResult();
    }

    [Fact]
    public void AnimatedTitleUsesByteWeightsUnlessAnySizeIsUnknown() => WindowPagesTests.OnSta(() =>
    {
        var window = new TransferStatusWindow();
        try
        {
            TransferSection Section(long bytes)
            {
                var job = new TransferJob("test", "", (_, _) => Task.CompletedTask)
                {
                    Progress = new TransferProgress(null, 0, bytes, 0, null, 0, 1)
                };
                return new TransferSection(window, job, new TransferPlaces("a", "b"));
            }
            var small = Section(100);
            small.MarkCompleted();
            Assert.Equal(0.1, TransferStatusWindow.AnimatedProgress([small, Section(900)]), 6);
            Assert.Equal(0.5, TransferStatusWindow.AnimatedProgress([small, Section(0)]), 6);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void SwitchingTabsCancelsPendingAddressLookup() => WindowPagesTests.OnSta(() =>
    {
        var root = Directory.CreateTempSubdirectory();
        var vault = new VaultProfile { Name = "Demo", EncryptedFolder = Path.Combine(root.FullName, "vault") };
        AppSettings.PathForTesting.Value = Path.Combine(root.FullName, "settings.json");
        try
        {
            CryptomatorVaultCreator.Create(vault.EncryptedFolder, "pw");
            new AppSettings { Vaults = [vault] }.Save();
            NativeUnlock.Unlock(vault, VaultKeys.UnlockWithPassword(vault.EncryptedFolder, "pw"), remember: false);
            var host = new ExplorerHost
            {
                Queue = new TransferQueue(Dispatcher.CurrentDispatcher), ShowTransfer = (_, _) => { },
                ProviderFor = _ => null, OpenSettings = _ => { }
            };
            var window = new VaultExplorerWindow(host, vault.Id);
            try
            {
                window.SetFileSystemForTesting(vault.Id, new ExplorerParityAndUxTests.TreeFakeFileSystem(vault.Id, vault.Name, []));
                Wait(window.LoadForTesting());
                var pending = new TaskCompletionSource();
                CancellationToken lookup = default;
                window.AddressLookupForTesting = token => { lookup = token; return pending.Task; };
                var first = window.GoToTypedForTesting(@"Demo\A");
                window.OpenLocation(vault.Id, "B");
                pending.SetResult();
                Wait(first);
                Assert.True(lookup.IsCancellationRequested);
                Assert.Equal(new ExplorerLocation(vault.Id, "B"), window.LocationForTesting);
            }
            finally { window.Close(); }
        }
        finally
        {
            NativeUnlock.Lock(vault);
            AppSettings.PathForTesting.Value = null;
            root.Delete(true);
        }
    });

    [Fact]
    public void UploadRejectsFolderBeyondDestinationDepthBeforeMovingAnySource() => WindowPagesTests.OnSta(() =>
    {
        var source = Directory.CreateTempSubdirectory();
        try
        {
            var fs = new ExplorerParityAndUxTests.TreeFakeFileSystem("v", "Vault", []);
            var destination = string.Join("/", Enumerable.Repeat("a", NativeVault.MaxDepth));
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var job = queue.Upload(fs, [new LocalTransferSource(source.FullName)], destination,
                ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true);
            Wait(job.Finished);
            Assert.Equal(TransferState.Failed, job.State);
            Assert.True(Directory.Exists(source.FullName));
        }
        finally { source.Delete(true); }
    });

    [Fact]
    public void SyncRootsStaySiblingsAndDoNotEncloseAnExistingRoot()
    {
        var parent = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var a = new VaultProfile { SyncFolder = Path.Combine(parent, "A") + Path.DirectorySeparatorChar };
        Assert.Equal(Path.Combine(parent, "B"), VaultCatalog.DefaultSyncFolder("B", [a]));
        var child = new VaultProfile { SyncFolder = Path.Combine(parent, "B", "C") };
        Assert.Equal(Path.Combine(parent, "B (2)"), VaultCatalog.DefaultSyncFolder("B", [a, child]));
        Assert.Equal(Path.Combine(parent, "D"), VaultCatalog.DefaultSyncFolder("D", [child, child with { SyncFolder = Path.Combine(parent, "B") }]));
    }

    [Fact]
    public void FolderPickerRestoresNestedSelectionById() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var work = new DriveFolder("work", root.PathOf("Work"));
        var project = new DriveFolder("project", work.PathOf("Project"));
        var calls = new List<string>();
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (parent, _) =>
        {
            calls.Add(parent.Id);
            return Task.FromResult<IReadOnlyList<DriveFolder>>(parent == root ? [work] : [project, project with { Id = "duplicate" }]);
        }, (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(project.Path, source, 280, currentId: project.Id);
        view.LoadAsync().GetAwaiter().GetResult();
        Assert.Equal(project, view.SelectedFolder());
        Assert.Equal(["root", "work"], calls);
    });

    [Fact]
    public void FolderPickerRestoresProjectUnderSecondSameNamedParent() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var first = new DriveFolder("work-1", root.PathOf("Work"));
        var second = first with { Id = "work-2" };
        var project = new DriveFolder("proj-2", second.PathOf("Project"));
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (parent, _) =>
            Task.FromResult<IReadOnlyList<DriveFolder>>(parent == root ? [first, second] :
                parent == first ? [project with { Id = "proj-1" }] : [project]),
            (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(project.Path, source, 280, currentId: project.Id);
        view.LoadAsync().GetAwaiter().GetResult();
        Assert.Equal(project, view.SelectedFolder());
        var top = Assert.IsType<TreeViewItem>(view.Tree.Items[0]);
        Assert.False(Assert.IsType<TreeViewItem>(top.Items[0]).IsExpanded);
        Assert.True(Assert.IsType<TreeViewItem>(top.Items[1]).IsExpanded);
    });

    [Fact]
    public void RootExpansionRetriesFailedListing() => WindowPagesTests.OnSta(() =>
    {
        var root = new DriveFolder("root", "/My Drive");
        var child = new DriveFolder("child", root.PathOf("Work"));
        var calls = 0;
        var source = new Dialogs.DriveFolderSource(_ => Task.FromResult(root), (_, _) =>
            ++calls == 1 ? throw new IOException() : Task.FromResult<IReadOnlyList<DriveFolder>>([child]),
            (_, _, _) => throw new NotSupportedException());
        var view = Dialogs.BuildDriveFolderPickerContent(root.Path, source, 280);
        view.LoadAsync().GetAwaiter().GetResult();
        var top = Assert.IsType<TreeViewItem>(view.Tree.Items[0]);
        top.IsExpanded = true;
        Assert.Equal(2, calls);
        Assert.Equal(child, Assert.IsType<TreeViewItem>(top.Items[0]).Tag);
    });

    [Fact]
    public void UploadOverwritesOnlyConfirmedRelativePaths() => WindowPagesTests.OnSta(() =>
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var folder = CryptomatorVaultCreator.Create(Path.Combine(root.FullName, "vault"), "pw").Folder;
            using var vault = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "pw"));
            var fs = new NativeVaultFileSystem("v", "Vault", vault);
            vault.CreateDirectory("dest");
            vault.CreateDirectory("dest/Work");
            var work = root.CreateSubdirectory("Work");
            foreach (var name in new[] { "A.txt", "B.txt" })
            {
                vault.WriteAsync("dest/Work/" + name, new MemoryStream("old"u8.ToArray())).GetAwaiter().GetResult();
                File.WriteAllText(Path.Combine(work.FullName, name), "new");
            }
            var queue = new TransferQueue(Dispatcher.CurrentDispatcher);
            var job = queue.Upload(fs, [new LocalTransferSource(work.FullName)], "dest", ExistingFilePolicy.Overwrite,
                new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Work/A.txt" }, deleteSources: false);
            Wait(job.Finished);
            Assert.Equal(TransferState.Completed, job.State);
            foreach (var name in new[] { "A.txt", "B.txt" })
            {
                using var data = new MemoryStream();
                vault.ReadAsync("dest/Work/" + name, data).GetAwaiter().GetResult();
                Assert.Equal(name == "A.txt" ? "new" : "old", System.Text.Encoding.UTF8.GetString(data.ToArray()));
            }
        }
        finally { root.Delete(true); }
    });
}
