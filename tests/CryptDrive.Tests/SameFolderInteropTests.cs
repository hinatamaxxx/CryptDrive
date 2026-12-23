using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Vault;
using CryptDrive.Windows;
using Xunit;
using ComDataObject = System.Runtime.InteropServices.ComTypes.IDataObject;

namespace CryptDrive.Tests;

/// <summary>
/// CryptDrive's explorer and Windows' File Explorer open on the same vault folder (the owner's question, 2026-12-05):
/// an item dragged, copied or cut in one and dropped or pasted in the other, into the very folder it is in or another
/// folder of the vault, ends exactly as it ends between two File Explorer windows. Windows' own outcomes were measured on
/// Windows 11 in File Explorer's own folder view (DefView, hosted through IExplorerBrowser as explorer.exe hosts it):
/// <list type="bullet">
/// <item>copy + paste into the same folder: "名前 - コピー.txt", then "名前 - コピー (2).txt" (a folder: "名前 - コピー");</item>
/// <item>cut + paste, or a plain (or Shift) drag, onto the same folder: Windows' copy engine stops with "送り側と受け側の
/// ファイル名が同じです" (スキップ / キャンセル): nothing changes;</item>
/// <item>Ctrl + drag onto the same folder: "名前 - コピー.txt";</item>
/// <item>into another folder: a drag or cut moves, Ctrl or copy copies.</item>
/// </list>
/// Part A checks the decisions and the data handed to Windows; part B the explorer window (a vault whose Windows Explorer
/// folder is a plain folder here); part C (with <c>CRYPTDRIVE_CLOUD_FILES_TESTS=1</c>, as the other tests of Windows' own
/// machinery) Windows itself: File Explorer's view in a second process on a desktop of its own (nothing reaches the
/// screen; a dialog of Windows' copy engine is read there and the process ended, as if "キャンセル" was pressed), first on
/// plain folders against File Explorer's own data, then on a real Cloud Files sync root served by the provider.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class SameFolderInteropTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "interop-" + Guid.NewGuid().ToString("N"));

    private static bool WithCloudFiles =>
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17763)
        && File.Exists(Path.Combine(Environment.SystemDirectory, "cldapi.dll"))
        && !string.Equals(Environment.GetEnvironmentVariable("CRYPTDRIVE_CLOUD_FILES_TESTS"), "0", StringComparison.Ordinal);

    private static void RequireCloudFiles() =>
        Assert.True(WithCloudFiles, "Windows Cloud Files API (cldapi.dll) is required to run real CFAPI interop tests.");

    private readonly Xunit.Abstractions.ITestOutputHelper _output;

    public SameFolderInteropTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _output = output;
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        // (what these tests put on the PC's clipboard does not stay there: the explorer's format, or places of the test's
        // folders, which are deleted next, T-7; on an STA thread, as the clipboard wants)
        var root = _root;
        var clearer = new Thread(() =>
        {
            try
            {
                if (Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting)
                    || Clipboard.ContainsFileDropList() && Clipboard.GetFileDropList().Cast<string>().Any(path => IsTestPlace(path, root)))
                    Clipboard.Clear();
            }
            catch (Exception error) when (error is ExternalException or InvalidOperationException) { }
        });
        clearer.SetApartmentState(ApartmentState.STA);
        clearer.IsBackground = true;
        clearer.Start();
        clearer.Join(TimeSpan.FromSeconds(10));
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A place of these tests' own folders (the test's root, or a Cloud Files sync root made for them).</summary>
    private static bool IsTestPlace(string path, string root) =>
        path.StartsWith(root, StringComparison.OrdinalIgnoreCase) || path.Contains("\\" + InteropSyncRootPrefix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The name the Cloud Files test's sync roots start with, in this user's temporary folder.</summary>
    private const string InteropSyncRootPrefix = "CryptDriveInteropTest-";

    // ================================================================= A: the decisions and the data handed to Windows

    private static VaultProfile Profile(string id, string syncFolder, bool explorerSync = true) =>
        new() { Id = id, Name = id, EncryptedFolder = Path.Combine(Path.GetTempPath(), id), ExplorerSync = explorerSync, SyncFolder = syncFolder };

    /// <summary>
    /// Items of the vault's own Windows Explorer folder dropped on its folder in the explorer are the vault's own items
    /// (one "drive"): moved by default, copied with Ctrl. Onto the folder they are in, without Ctrl, nothing happens
    /// (Windows changes nothing either; before, a plain drag made "名前 - コピー.txt" here).
    /// </summary>
    [Fact]
    public void A_the_vaults_own_items_dropped_move_by_default_and_onto_their_own_folder_do_nothing()
    {
        var sync = Path.Combine(_root, "Sync", "V");
        var vaults = new[] { Profile("v", sync) };
        var docs = new ExplorerLocation("v", "Docs");
        var b = new ExplorerLocation("v", "B");
        string[] sample = [Path.Combine(sync, "Docs", "sample.txt")];
        const DragDropKeyStates none = DragDropKeyStates.None;
        // The same folder: a plain or Shift drag changes nothing; Ctrl copies ("名前 - コピー.txt", on the cloud's side).
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect(sample, docs, vaults, none));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect(sample, docs, vaults, DragDropKeyStates.ShiftKey));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect(sample, docs, vaults, DragDropKeyStates.ControlKey));
        // (names as Windows compares them: the place's case is not the vault's)
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([Path.Combine(sync.ToUpperInvariant(), "DOCS", "sample.txt")], docs, vaults, none));
        // Another folder of the vault: moved (a rename on the cloud's side), Ctrl copied, Shift moved.
        Assert.Equal(DragDropEffects.Move, VaultExplorerWindow.FileDropEffect(sample, b, vaults, none));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect(sample, b, vaults, DragDropKeyStates.ControlKey));
        Assert.Equal(DragDropEffects.Move, VaultExplorerWindow.FileDropEffect(sample, b, vaults, DragDropKeyStates.ShiftKey));
        // A folder onto itself or into a folder inside it, and the vault's folder itself: nowhere to go.
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([Path.Combine(sync, "Docs")], docs, vaults, none));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([Path.Combine(sync, "Docs")], new ExplorerLocation("v", "Docs/Inner"), vaults, DragDropKeyStates.ControlKey));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([sync], docs, vaults, none));
        // Several items of one folder dropped where they are: nothing; one of them from elsewhere in the vault: moved.
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([.. sample, Path.Combine(sync, "Docs", "Sub")], docs, vaults, none));
        Assert.Equal(DragDropEffects.Move, VaultExplorerWindow.FileDropEffect([.. sample, Path.Combine(sync, "B", "b.txt")], docs, vaults, none));
    }

    /// <summary>Files of anywhere else (the desktop, another vault, a vault not shown in Windows Explorer) are copied (uploaded), Shift moved, as before.</summary>
    [Fact]
    public void A_files_of_anywhere_else_are_copied_unless_shift_as_before()
    {
        var sync = Path.Combine(_root, "Sync", "V");
        var other = Path.Combine(_root, "Sync", "W");
        var vaults = new[] { Profile("v", sync), Profile("w", other), Profile("off", Path.Combine(_root, "Sync", "Off"), explorerSync: false) };
        var docs = new ExplorerLocation("v", "Docs");
        string[] desktop = [Path.Combine(_root, "Desktop", "sample.txt")];
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect(desktop, docs, vaults, DragDropKeyStates.None));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect(desktop, docs, vaults, DragDropKeyStates.ControlKey));
        Assert.Equal(DragDropEffects.Move, VaultExplorerWindow.FileDropEffect(desktop, docs, vaults, DragDropKeyStates.ShiftKey));
        // (another vault's folder: offered as files are, refused when dropped: "別の保管庫へは移動できません")
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect([Path.Combine(other, "Docs", "sample.txt")], docs, vaults, DragDropKeyStates.None));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect([Path.Combine(_root, "Sync", "Off", "Docs", "sample.txt")], new ExplorerLocation("off", "Docs"), vaults, DragDropKeyStates.None));
        // Some of the vault's own and some of elsewhere: as files of elsewhere (copied).
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.FileDropEffect([Path.Combine(sync, "B", "b.txt"), .. desktop], docs, vaults, DragDropKeyStates.None));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.FileDropEffect([], docs, vaults, DragDropKeyStates.None));
    }

    /// <summary>The explorer's own items dragged inside it: as before (onto their folder nothing, Ctrl copies, elsewhere moved).</summary>
    [Fact]
    public void A_the_explorers_own_drag_inside_it_is_as_before()
    {
        var items = "v\nDocs/sample.txt";
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.ItemsDropEffect(items, new ExplorerLocation("v", "Docs"), DragDropKeyStates.None));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.ItemsDropEffect(items, new ExplorerLocation("v", "Docs"), DragDropKeyStates.ControlKey));
        Assert.Equal(DragDropEffects.Move, VaultExplorerWindow.ItemsDropEffect(items, new ExplorerLocation("v", "B"), DragDropKeyStates.None));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.ItemsDropEffect("v\nDocs", new ExplorerLocation("v", "Docs/Inner"), DragDropKeyStates.None));
    }

    /// <summary>
    /// What the explorer hands Windows for items of a vault shown in Windows Explorer: its own format, CF_HDROP of their
    /// places, and the shell's "Shell IDList Array" whose lists are those very places (as File Explorer gives them),
    /// with "Preferred DropEffect" copy or move. Items of several folders (search results): the desktop and whole lists.
    /// (The product hands Windows the places for Ctrl+C and a drag only; its Ctrl+X carries the vault's own format alone,
    /// B1. The cut form is kept here as the format File Explorer itself gives.)
    /// </summary>
    [Fact]
    public void A_the_data_handed_to_windows_carries_the_places_as_file_explorer_gives_them() => WindowPagesTests.OnSta(() =>
    {
        var folder = Path.Combine(_root, "Places", "Docs");
        Directory.CreateDirectory(Path.Combine(folder, "Sub"));
        var file = Path.Combine(folder, "sample.txt");
        File.WriteAllText(file, "original bytes");
        var sub = Path.Combine(folder, "Sub");
        var data = VaultExplorerWindow.ItemsData("v", ["Docs/sample.txt", "Docs/Sub"], VaultExplorerWindow.MoveEffect);
        VaultExplorerWindow.AddExplorerPlaces(data, [file, sub], VaultExplorerWindow.MoveEffect);
        Assert.Equal("v\nDocs/sample.txt\nDocs/Sub", data.GetData(VaultExplorerWindow.ItemsFormatForTesting));
        Assert.Equal([file, sub], data.GetFileDropList().Cast<string>());
        Assert.Equal(VaultExplorerWindow.MoveEffect, EffectOf(data));
        var (parent, places) = ReadIdList(((MemoryStream)data.GetData(VaultExplorerWindow.ShellIdListFormat)!).ToArray());
        Assert.Equal(folder, parent, ignoreCase: true);
        Assert.Equal([file, sub], places, StringComparer.OrdinalIgnoreCase);

        // Copied: "Preferred DropEffect" copy; the items' own format alone without places (a vault not shown in Windows Explorer).
        var copied = VaultExplorerWindow.ItemsData("v", ["Docs/sample.txt"], VaultExplorerWindow.CopyEffect);
        Assert.Equal(VaultExplorerWindow.CopyEffect, EffectOf(copied));
        Assert.False(copied.GetDataPresent(DataFormats.FileDrop));
        Assert.False(copied.GetDataPresent(VaultExplorerWindow.ShellIdListFormat));
        // A drag says neither: File Explorer decides by the keys and the drives, as for its own drags.
        Assert.False(VaultExplorerWindow.ItemsData("v", ["Docs/sample.txt"], null).GetDataPresent(VaultExplorerWindow.PreferredDropEffectFormat));

        // Items of two folders: the desktop, and each item's whole list.
        var elsewhere = Path.Combine(_root, "Places", "Other", "b.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
        File.WriteAllText(elsewhere, "b");
        var (desktop, both) = ReadIdList(VaultExplorerWindow.ShellIdList([file, elsewhere])!);
        Assert.Equal("", desktop);
        Assert.Equal([file, elsewhere], both, StringComparer.OrdinalIgnoreCase);
        // A place that is not there: no list (Windows gives none).
        Assert.Null(VaultExplorerWindow.ShellIdList([Path.Combine(folder, "missing.txt")]));
    });

    /// <summary>
    /// A drop of files reports a copy to its source where the source allows one, else nothing: never a move, whatever the
    /// explorer does (told MOVE, a source deletes its originals: File Explorer the placeholders of the vault's items
    /// before they are moved, or the desktop's files before they are uploaded, F-1).
    /// </summary>
    [Fact]
    public void A_a_drop_of_files_never_reports_a_move_to_its_source()
    {
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.ReportedFileDropEffect(DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.ReportedFileDropEffect(DragDropEffects.Move));
        Assert.Equal(DragDropEffects.Copy, VaultExplorerWindow.ReportedFileDropEffect(DragDropEffects.Copy));
        Assert.Equal(DragDropEffects.None, VaultExplorerWindow.ReportedFileDropEffect(DragDropEffects.None));
    }

    /// <summary>
    /// The explorer's own drag (B5): over an explorer window anything goes (the vault's own format is read there); outside
    /// them, only a drop Windows makes a copy of: no move in the target's answer, and no Shift without Ctrl.
    /// </summary>
    [Fact]
    public void A_the_explorers_drag_gives_windows_a_copy_never_a_move()
    {
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: true, DragDropEffects.Move, DragDropKeyStates.None));
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: true, DragDropEffects.Move, DragDropKeyStates.ShiftKey));
        Assert.False(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Move, DragDropKeyStates.None));
        Assert.False(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Move | DragDropEffects.Copy, DragDropKeyStates.ControlKey));
        Assert.False(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Copy, DragDropKeyStates.ShiftKey));
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Link, DragDropKeyStates.ShiftKey | DragDropKeyStates.ControlKey));
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Copy, DragDropKeyStates.None));
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.Copy, DragDropKeyStates.ControlKey));
        Assert.True(VaultExplorerWindow.ShellDropAllowed(overExplorer: false, DragDropEffects.None, DragDropKeyStates.None));
    }

    /// <summary>The explorer's own format naming no item, or an empty path (the vault's root), is no item to move or copy (F-9).</summary>
    [Fact]
    public void A_the_explorers_format_with_an_empty_path_is_refused()
    {
        Assert.Null(VaultExplorerWindow.ItemsOf("v"));
        Assert.Null(VaultExplorerWindow.ItemsOf("v\n"));
        Assert.Null(VaultExplorerWindow.ItemsOf("v\nDocs/a.txt\n"));
        Assert.Null(VaultExplorerWindow.ItemsOf("\nDocs/a.txt"));
        var (fsId, paths) = VaultExplorerWindow.ItemsOf("v\nDocs/a.txt\nB")!.Value;
        Assert.Equal("v", fsId);
        Assert.Equal(["Docs/a.txt", "B"], paths);
    }

    /// <summary>
    /// The effect on <paramref name="data"/> (the clipboard's, read as the explorer reads it: the clipboard is the whole PC's,
    /// and a read at the instant another program reads it gives nothing or 0, which no copy or cut says: asked again).
    /// </summary>
    private static int EffectOf(System.Windows.IDataObject data)
    {
        for (var attempt = 0; ; attempt++)
        {
            if (data.GetData(VaultExplorerWindow.PreferredDropEffectFormat) is MemoryStream { Length: >= 4 } stream)
            {
                stream.Position = 0;
                var bytes = new byte[4];
                stream.ReadExactly(bytes);
                var effect = BitConverter.ToInt32(bytes);
                if (effect != 0 || attempt >= 20) return effect;
            }
            else if (attempt >= 20) return -1;
            Thread.Sleep(25);
        }
    }

    /// <summary>Reads a "Shell IDList Array" back to paths, through Windows itself (ILCombine, SHGetPathFromIDList).</summary>
    private static (string Parent, List<string> Places) ReadIdList(byte[] cida)
    {
        var count = BitConverter.ToInt32(cida, 0);
        var offsets = Enumerable.Range(0, count + 1).Select(index => BitConverter.ToInt32(cida, 4 + 4 * index)).ToArray();
        var memory = Marshal.AllocHGlobal(cida.Length);
        try
        {
            Marshal.Copy(cida, 0, memory, cida.Length);
            var parent = memory + offsets[0];
            var places = new List<string>();
            foreach (var offset in offsets.Skip(1))
            {
                var combined = InteropShell.ILCombine(parent, memory + offset);
                try { places.Add(InteropShell.PathOf(combined)); }
                finally { InteropShell.ILFree(combined); }
            }
            return (Marshal.ReadInt16(parent) == 0 ? "" : InteropShell.PathOf(parent), places);
        }
        finally { Marshal.FreeHGlobal(memory); }
    }

    // ================================================================= B: the explorer window

    /// <summary>A vault as the window sees one in Google Drive, shown in Windows Explorer at a folder of the test (a plain folder here).</summary>
    private (VaultProfile Vault, byte[] Key, string Folder) MakeVault(string syncFolder)
    {
        var folder = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "interop-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = "Interop", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/Interop", ExplorerSync = true, SyncFolder = syncFolder };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        return (vault, VaultKeys.UnlockWithPassword(folder, "password"), folder);
    }

    private static readonly byte[] SampleBytes = Encoding.UTF8.GetBytes("original bytes of sample.txt");

    /// <summary>The vault: Docs/sample.txt and the folder B; its Windows Explorer folder (plain) with Docs\sample.txt standing for its placeholder.</summary>
    private (VaultProfile Vault, byte[] Key, string Folder, string Place) SampleVault()
    {
        var sync = Path.Combine(_root, "explorer", "Interop");
        var (vault, key, folder) = MakeVault(sync);
        using (var open = new NativeVault(folder, key))
        {
            open.CreateDirectory("Docs");
            open.CreateDirectory("B");
            open.WriteAsync("Docs/sample.txt", new MemoryStream(SampleBytes)).GetAwaiter().GetResult();
        }
        Directory.CreateDirectory(Path.Combine(sync, "Docs"));
        Directory.CreateDirectory(Path.Combine(sync, "B"));
        var place = Path.Combine(sync, "Docs", "sample.txt");
        File.WriteAllBytes(place, SampleBytes);
        return (vault, key, folder, place);
    }

    private static VaultExplorerWindow NewWindow(string vaultId, Func<string, CloudFilesProvider?>? providerFor = null)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher), ShowTransfer = (_, _) => { }, ProviderFor = providerFor ?? (_ => null),
            OpenSettings = _ => { }
        };
        return new VaultExplorerWindow(host, vaultId) { ShowActivated = false };
    }

    private static void Pump(Func<bool> done, string what, int seconds = 30)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}" + (_errors is { } err && err.ToString().Length > 0 ? $" | stderr: {err}" : ""));
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static T Wait<T>(Task<T> task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
    }

    private static void Finished(TransferJob job)
    {
        Pump(() => job.Finished.IsCompleted, "the move or copy");
        Assert.Equal(TransferState.Completed, job.State);
    }

    /// <summary>The vault's names in a folder now (read afresh from the encrypted folder).</summary>
    private static List<string> Names(string folder, byte[] key, string path)
    {
        using var open = new NativeVault(folder, key);
        return open.List(path).Select(entry => entry.Name).Order(StringComparer.Ordinal).ToList();
    }

    private static byte[] Bytes(string folder, byte[] key, string path)
    {
        using var open = new NativeVault(folder, key);
        using var output = new MemoryStream();
        open.ReadAsync(path, output).GetAwaiter().GetResult();
        return output.ToArray();
    }

    /// <summary>
    /// What File Explorer puts on the clipboard for Ctrl+C (1) or Ctrl+X (2) of <paramref name="places"/> (CF_HDROP and
    /// "Preferred DropEffect"); the clipboard's sequence once it is there, for the paste to check (T-1).
    /// </summary>
    private static uint ExplorerClipboard(int effect, params string[] places)
    {
        var data = new DataObject();
        var drop = new System.Collections.Specialized.StringCollection();
        drop.AddRange(places);
        data.SetFileDropList(drop);
        data.SetData(VaultExplorerWindow.PreferredDropEffectFormat, new MemoryStream(BitConverter.GetBytes(effect)));
        Clipboard.SetDataObject(data, copy: true);
        return InteropShell.GetClipboardSequenceNumber();
    }

    /// <summary>The clipboard the window wrote by its last Ctrl+X or Ctrl+C, for a paste to check (T-1).</summary>
    private static uint Written(VaultExplorerWindow window) =>
        window.ClipboardForTesting.Cut?.ClipboardSequence ?? window.ClipboardForTesting.Copy?.ClipboardSequence ?? throw new InvalidOperationException("nothing cut or copied");

    /// <summary>A key pressed on the window as Windows delivers it (its PreviewKeyDown, through the window's own handler); whether the window took it.</summary>
    private static bool Press(VaultExplorerWindow window, System.Windows.Input.Key key)
    {
        window.ModifiersForTesting = () => System.Windows.Input.ModifierKeys.None;
        using var source = new HwndSource(new HwndSourceParameters("keys"));
        var press = new System.Windows.Input.KeyEventArgs(System.Windows.Input.Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = System.Windows.Input.Keyboard.PreviewKeyDownEvent };
        window.RaiseEvent(press);
        return press.Handled;
    }

    private static void RunWindow(VaultProfile vault, byte[] key, Action<VaultExplorerWindow> test, Func<string, CloudFilesProvider?>? providerFor = null, int seconds = 60) =>
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id, providerFor);
            try { test(window); }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        }, seconds);

    /// <summary>
    /// File Explorer → this explorer, the same folder (TRAP 1A): a plain or Shift drag of Docs\sample.txt from the vault's
    /// Windows Explorer folder onto "Docs" here changes nothing at all, as in Windows (no "名前 - コピー.txt", no question,
    /// nothing of this PC deleted). With Ctrl, a copy named as Windows names it, on the cloud's side.
    /// </summary>
    [Fact]
    public void B_explorer_to_ours_a_drag_onto_the_same_folder_changes_nothing_and_ctrl_makes_a_numbered_copy()
    {
        var (vault, key, folder, place) = SampleVault();
        RunWindow(vault, key, window =>
        {
            var docs = new ExplorerLocation(vault.Id, "Docs");
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(docs));
            foreach (var keys in new[] { DragDropKeyStates.None, DragDropKeyStates.ShiftKey })
            {
                var (effect, job) = Wait(window.DropFilesForTesting([place], docs, keys));
                Assert.Equal(DragDropEffects.None, effect);
                Assert.Null(job);
            }
            Assert.Equal(["sample.txt"], Names(folder, key, "Docs"));
            var (copyEffect, copy) = Wait(window.DropFilesForTesting([place], docs, DragDropKeyStates.ControlKey));
            Assert.Equal(DragDropEffects.Copy, copyEffect);
            Finished(Assert.IsType<TransferJob>(copy));
            Assert.Equal(["sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));
            Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample - コピー.txt"));
        });
        // Nothing of this PC was touched (the provider makes the place of the copy in Windows Explorer, never CryptDrive's explorer).
        Assert.Equal(SampleBytes, File.ReadAllBytes(place));
        Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample.txt"));
    }

    /// <summary>
    /// File Explorer → this explorer, another folder of the same vault: a plain drag moves (as between two folders of one
    /// drive), on the cloud's side: the vault's file is renamed, never uploaded again, and nothing of this PC is deleted
    /// by CryptDrive's explorer (its place in Windows Explorer follows the vault). Ctrl copies.
    /// </summary>
    [Fact]
    public void B_explorer_to_ours_another_folder_moves_inside_the_vault_and_deletes_nothing_of_this_pc()
    {
        var (vault, key, folder, place) = SampleVault();
        RunWindow(vault, key, window =>
        {
            var b = new ExplorerLocation(vault.Id, "B");
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(b));
            var (copyEffect, copy) = Wait(window.DropFilesForTesting([place], b, DragDropKeyStates.ControlKey));
            Assert.Equal(DragDropEffects.Copy, copyEffect);
            Finished(Assert.IsType<TransferJob>(copy));
            Assert.Equal(["sample.txt"], Names(folder, key, "B"));
            Assert.Equal(["sample.txt"], Names(folder, key, "Docs"));
            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "")));
            var (effect, move) = Wait(window.DropFilesForTesting([place], new ExplorerLocation(vault.Id, ""), DragDropKeyStates.None));
            Assert.Equal(DragDropEffects.Move, effect);
            Finished(Assert.IsType<TransferJob>(move));
            Assert.Equal(TransferKind.Move, move!.Kind);
            Assert.Equal(["B", "Docs", "sample.txt"], Names(folder, key, ""));
            Assert.Empty(Names(folder, key, "Docs"));
            Assert.Equal(SampleBytes, Bytes(folder, key, "sample.txt"));
        });
        Assert.True(File.Exists(place), "CryptDrive's explorer deleted a file of this PC");
    }

    /// <summary>
    /// File Explorer's Ctrl+C / Ctrl+X → Ctrl+V here (TRAP 1B, 1C): a copy pasted into the folder it is in is "名前 -
    /// コピー.txt", then "名前 - コピー (2).txt" (on the cloud's side, as Windows names them); a cut pasted into the folder
    /// it is in changes nothing (no question, no upload, nothing deleted, here or in the vault) and stays on the
    /// clipboard (as Windows' "スキップ" leaves it); pasted into another folder it moves on the cloud's side, the file of
    /// this PC never deleted by CryptDrive, and leaves the clipboard (pasted once).
    /// </summary>
    [Fact]
    public void B_explorer_clipboard_copy_and_cut_pasted_here_into_the_same_folder_as_windows_does()
    {
        var (vault, key, folder, place) = SampleVault();
        RunWindow(vault, key, window =>
        {
            var docs = new ExplorerLocation(vault.Id, "Docs");
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(docs));
            var copied = ExplorerClipboard(VaultExplorerWindow.CopyEffect, place);
            Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(copied))));
            Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(copied))));
            Assert.Equal(["sample - コピー (2).txt", "sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));

            var sequence = ExplorerClipboard(VaultExplorerWindow.MoveEffect, place);
            Assert.Null(Wait(window.PasteForTesting(sequence)));
            Assert.Equal(["sample - コピー (2).txt", "sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));
            Assert.Equal(sequence, InteropShell.GetClipboardSequenceNumber());
            Assert.True(Clipboard.ContainsFileDropList());

            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "B")));
            var moved = Assert.IsType<TransferJob>(Wait(window.PasteForTesting(sequence)));
            Assert.Equal(TransferKind.Move, moved.Kind);
            Finished(moved);
            Assert.Equal(["sample.txt"], Names(folder, key, "B"));
            Assert.Equal(["sample - コピー (2).txt", "sample - コピー.txt"], Names(folder, key, "Docs"));
            Assert.Equal(SampleBytes, Bytes(folder, key, "B/sample.txt"));
            Assert.False(Clipboard.ContainsFileDropList(), "a cut that was pasted stayed on the clipboard");
        });
        Assert.True(File.Exists(place), "CryptDrive's explorer deleted a file of this PC");
    }

    /// <summary>
    /// This explorer alone: Ctrl+X → Ctrl+V into the folder the items are in changes nothing, and they stay cut (pasted
    /// elsewhere next, they move); Ctrl+C → Ctrl+V there makes "名前 - コピー.txt", "名前 - コピー (2).txt".
    /// </summary>
    [Fact]
    public void B_ours_to_ours_a_cut_pasted_where_it_is_stays_cut_and_a_copy_is_numbered()
    {
        var (vault, key, folder, _) = SampleVault();
        RunWindow(vault, key, window =>
        {
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
            window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));
            Wait(window.CopyForTesting());
            var copied = Written(window);
            Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(copied))));
            Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(copied))));
            Assert.Equal(["sample - コピー (2).txt", "sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));

            Pump(() => window.RowsForTesting.Count == 3, "the copies' rows");
            window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));
            Wait(window.CutForTesting());
            var cut = Written(window);
            Assert.Null(Wait(window.PasteForTesting(cut)));
            Assert.NotNull(window.ClipboardForTesting.Cut);
            // (still cut: its row faint again, F-8)
            Assert.True(window.RowsForTesting.Single(row => row.Name == "sample.txt").IsCut);
            Assert.Equal(3, Names(folder, key, "Docs").Count);
            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "B")));
            Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(cut))));
            Assert.Equal(["sample.txt"], Names(folder, key, "B"));
            Assert.Null(window.ClipboardForTesting.Cut);
            Assert.Equal(SampleBytes, Bytes(folder, key, "B/sample.txt"));
        });
    }

    /// <summary>
    /// Ctrl+X in one explorer window, Ctrl+V in another: the cut items move. Before, a cut never reached the clipboard,
    /// and the other window pasted what was on it before (here: a copy made earlier of another file, copied again).
    /// </summary>
    [Fact]
    public async Task B_a_cut_in_one_window_is_moved_by_a_paste_in_another_never_an_older_clipboard()
    {
        var (vault, key, folder, _) = SampleVault();
        using (var open = new NativeVault(folder, key)) await open.WriteAsync("Docs/older.txt", new MemoryStream([1, 2, 3]));
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var first = NewWindow(vault.Id);
            var second = NewWindow(vault.Id);
            try
            {
                Wait(first.LoadForTesting());
                Wait(first.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                first.SelectForTesting(first.RowsForTesting.Where(row => row.Name == "older.txt"));
                Wait(first.CopyForTesting());
                first.SelectForTesting(first.RowsForTesting.Where(row => row.Name == "sample.txt"));
                Wait(first.CutForTesting());
                var cut = Written(first);
                Wait(second.LoadForTesting());
                Wait(second.NavigateForTesting(new ExplorerLocation(vault.Id, "B")));
                var moved = Assert.IsType<TransferJob>(Wait(second.PasteForTesting(cut)));
                Assert.Equal(TransferKind.Move, moved.Kind);
                Finished(moved);
                Assert.Equal(["sample.txt"], Names(folder, key, "B"));
                Assert.Equal(["older.txt"], Names(folder, key, "Docs"));
                // (pasted once: off the clipboard, and the first window's cut is not the clipboard's any more)
                Assert.False(Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting));
                Assert.NotEqual(InteropShell.GetClipboardSequenceNumber(), first.ClipboardForTesting.Cut?.ClipboardSequence);
            }
            finally
            {
                first.Close();
                second.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    /// <summary>
    /// With the vault shown in Windows Explorer (its provider there), Ctrl+C puts the items' places on the clipboard as
    /// File Explorer does (CF_HDROP, the IDList, copy), and a drag carries them once their places were seen on this PC.
    /// Ctrl+X puts the vault's own format alone, marked cut, at once (B1): no CF_HDROP and no IDList, so Windows is never
    /// handed a MOVE of the vault's items.
    /// </summary>
    [Fact]
    public void B_copy_and_drag_hand_windows_the_places_and_a_cut_hands_it_nothing()
    {
        var (vault, key, _, place) = SampleVault();
        using var provider = new CloudFilesProvider(vault.SyncFolder, new Wave3Vault());
        RunWindow(vault, key, window =>
        {
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
            var rows = window.RowsForTesting.Where(row => row.Name == "sample.txt").ToList();
            window.SelectForTesting(rows);
            Wait(window.CopyForTesting());
            AssertClipboard(place, VaultExplorerWindow.CopyEffect);
            Wait(window.CutForTesting());
            var data = Clipboard.GetDataObject()!;
            Assert.Equal($"{vault.Id}\nDocs/sample.txt", data.GetData(VaultExplorerWindow.ItemsFormatForTesting));
            Assert.Equal(VaultExplorerWindow.MoveEffect, EffectOf(data));
            Assert.False(data.GetDataPresent(DataFormats.FileDrop), "a cut handed Windows the places");
            Assert.False(data.GetDataPresent(VaultExplorerWindow.ShellIdListFormat), "a cut handed Windows the IDList");
            Assert.False(Clipboard.ContainsFileDropList());
            Assert.Equal(InteropShell.GetClipboardSequenceNumber(), window.ClipboardForTesting.Cut!.ClipboardSequence);
            Pump(() => window.DragPlacesForTesting(rows) is not null, "the places seen on this PC");
            Assert.Equal([place], window.DragPlacesForTesting(rows)!);
        }, id => id == vault.Id ? provider : null);
    }

    /// <summary>
    /// Esc lets a cut go (F-2): one on the clipboard is taken off; one that never reached it (its publication failed: the
    /// window's own cut, with the sequence of what was there) leaves what is there alone, the developer's text here.
    /// </summary>
    [Fact]
    public void B_esc_after_a_cut_takes_only_that_cut_off_the_clipboard()
    {
        var (vault, key, _, _) = SampleVault();
        RunWindow(vault, key, window =>
        {
            Wait(window.LoadForTesting());
            Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
            try
            {
                Clipboard.SetText("text of another program");
                var text = InteropShell.GetClipboardSequenceNumber();
                window.ClipboardForTesting = (new VaultCut(vault.Id, ["Docs/sample.txt"], text), null);
                Assert.True(Press(window, System.Windows.Input.Key.Escape));
                Assert.Null(window.ClipboardForTesting.Cut);
                Assert.Equal(text, InteropShell.GetClipboardSequenceNumber());
                Assert.True(Clipboard.ContainsText());

                window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));
                Wait(window.CutForTesting());
                Assert.True(Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting));
                Assert.True(window.RowsForTesting.Single(row => row.Name == "sample.txt").IsCut);
                Assert.True(Press(window, System.Windows.Input.Key.Escape));
                Assert.Null(window.ClipboardForTesting.Cut);
                Assert.False(Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting));
            }
            finally
            {
                try { Clipboard.Clear(); }
                catch (ExternalException) { }
            }
        });
    }

    /// <summary>
    /// A second Ctrl+V of a cut while the first is still preparing its move (F-3), here while the first asks about a
    /// same-named item in the destination, in another explorer window: it moves nothing (no second move, no second
    /// question). The first question answered "no" leaves the cut as it was; pasted again, it moves once.
    /// </summary>
    [Fact]
    public async Task B_a_cut_pasted_again_while_its_first_paste_asks_is_moved_once()
    {
        var (vault, key, folder, _) = SampleVault();
        using (var open = new NativeVault(folder, key)) await open.WriteAsync("B/sample.txt", new MemoryStream([7, 7, 7]));
        OnSta(() =>
        {
            Loc.SetForTesting(Loc.Source);
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            var other = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));
                Wait(window.CutForTesting());
                var cut = Written(window);
                Wait(other.LoadForTesting());
                Wait(other.NavigateForTesting(new ExplorerLocation(vault.Id, "B")));
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "B")));
                // While the first paste asks about "sample.txt" in B: Ctrl+V in the other window.
                Task<TransferJob?>? second = null;
                _onDialog = () =>
                {
                    second = other.PasteForTesting(cut);
                    Pump(() => second.IsCompleted, "the second paste");
                };
                Assert.Null(Wait(window.PasteForTesting(cut)));
                Assert.NotNull(second);
                Assert.Null(second!.GetAwaiter().GetResult());
                // (one question: the first paste's; closed unanswered, as "キャンセル")
                Assert.Single(_dialogs!);
                _dialogs!.Clear();
                Assert.Equal(["sample.txt"], Names(folder, key, "Docs"));
                Assert.Equal(new byte[] { 7, 7, 7 }, Bytes(folder, key, "B/sample.txt"));
                Assert.NotNull(window.ClipboardForTesting.Cut);
                Assert.Equal(cut, InteropShell.GetClipboardSequenceNumber());

                // Pasted into another folder: moved, once.
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "")));
                Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(cut))));
                Assert.Equal(["B", "Docs", "sample.txt"], Names(folder, key, ""));
                Assert.Empty(Names(folder, key, "Docs"));
                Assert.Equal(SampleBytes, Bytes(folder, key, "sample.txt"));
                Assert.False(Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting));
            }
            finally
            {
                _onDialog = null;
                window.Close();
                other.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }

    private static void AssertClipboard(string place, int effect)
    {
        var data = Clipboard.GetDataObject()!;
        Assert.True(data.GetDataPresent(VaultExplorerWindow.ItemsFormatForTesting));
        Assert.Equal([place], ((string[])data.GetData(DataFormats.FileDrop)).ToArray());
        Assert.True(data.GetDataPresent(VaultExplorerWindow.ShellIdListFormat));
        Assert.Equal(effect, EffectOf(data));
    }

    // ================================================================= C: Windows itself

    /// <summary>
    /// File Explorer's own view, plain folders: what the explorer hands Windows (Ctrl+C, Ctrl+X, a drag) ends exactly as
    /// the same item of another File Explorer window (Windows' own data), in the folder it is in and in another; and the
    /// data before this fix (CF_HDROP alone) did not ("送り側と受け側のファイル名が同じです" instead of "名前 - コピー.txt").
    /// The cut and drag forms are kept as format parity: the product no longer publishes the cut form (its Ctrl+X carries
    /// the vault's own format alone, B1), and its drag lets only a drop Windows copies through (B5).
    /// </summary>
    [Fact]
    public void C_windows_does_with_the_explorers_items_what_it_does_with_its_own()
    {
        RequireCloudFiles();
        var cases = new (string Name, ShellOrder Order)[]
        {
            ("copy-paste-same-twice", new ShellOrder("paste", "X", ["sample.txt"], Preferred: 1, Twice: true)),
            ("copy-paste-folder-same", new ShellOrder("paste", "X", ["Sub"], Preferred: 1)),
            ("cut-paste-same", new ShellOrder("paste", "X", ["sample.txt"], Preferred: 2)),
            ("cut-paste-other", new ShellOrder("paste", "Y", ["sample.txt"], Preferred: 2)),
            ("copy-paste-other", new ShellOrder("paste", "Y", ["sample.txt"], Preferred: 1)),
            ("drag-same", new ShellOrder("drop", "X", ["sample.txt"], Keys: 0)),
            ("drag-shift-same", new ShellOrder("drop", "X", ["sample.txt"], Keys: InteropShell.MK_SHIFT)),
            ("drag-ctrl-same", new ShellOrder("drop", "X", ["sample.txt"], Keys: InteropShell.MK_CONTROL)),
            ("drag-other", new ShellOrder("drop", "Y", ["sample.txt"], Keys: 0)),
            ("drag-ctrl-other", new ShellOrder("drop", "Y", ["sample.txt"], Keys: InteropShell.MK_CONTROL)),
        };
        var report = new StringBuilder();
        foreach (var (name, order) in cases)
        {
            // (the clipboard is the whole PC's: another program writing it between the put and the paste spoils one
            // attempt, never three in a row; a real difference shows every time)
            string native = "", ours = "";
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                native = RunPlain($"{name}-explorer-{attempt}", order with { Data = "explorer" });
                ours = RunPlain($"{name}-ours-{attempt}", order with { Data = "ours" });
                _output.WriteLine($"{name} (attempt {attempt}): explorer={native} ours={ours}");
                if (native == ours) break;
            }
            report.AppendLine($"{name}: explorer={native} ours={ours}");
            Assert.True(native == ours, $"{name}: Windows did otherwise with the explorer's items ({ours}) than with its own ({native})");
        }
        // The outcomes themselves, as measured (normalized for Windows display locale: " - コピー" on ja-JP, " - Copy" on en-US).
        var text = report.ToString().Replace(" - Copy", " - コピー", StringComparison.Ordinal);
        Assert.Contains("copy-paste-same-twice: explorer=done X=[Sub|sample - コピー (2).txt|sample - コピー.txt|sample.txt] Y=[]", text);
        Assert.Contains("copy-paste-folder-same: explorer=done X=[Sub|Sub - コピー|sample.txt] Y=[]", text);
        Assert.Contains("cut-paste-same: explorer=blocked X=[Sub|sample.txt] Y=[]", text);
        Assert.Contains("cut-paste-other: explorer=done X=[Sub] Y=[sample.txt]", text);
        Assert.Contains("drag-same: explorer=blocked X=[Sub|sample.txt] Y=[]", text);
        Assert.Contains("drag-ctrl-same: explorer=done X=[Sub|sample - コピー.txt|sample.txt] Y=[]", text);
        Assert.Contains("drag-other: explorer=done X=[Sub] Y=[sample.txt]", text);
        // Before this fix: CF_HDROP alone, pasted where it is: Windows refused the copy.
        Assert.Equal("blocked X=[Sub|sample.txt] Y=[]", RunPlain("before-fix", new ShellOrder("paste", "X", ["sample.txt"], Preferred: 1, Data: "hdrop")));
    }

    /// <summary>Runs <paramref name="order"/> on fresh plain folders X (sample.txt, Sub) and Y: the outcome and the files after it.</summary>
    private string RunPlain(string name, ShellOrder order)
    {
        var dir = Path.Combine(_root, "plain", name);
        Directory.CreateDirectory(Path.Combine(dir, "X", "Sub"));
        Directory.CreateDirectory(Path.Combine(dir, "Y"));
        File.WriteAllBytes(Path.Combine(dir, "X", "sample.txt"), SampleBytes);
        var result = ShellChild.Run(order with
        {
            Source = Path.Combine(dir, "X"), Target = Path.Combine(dir, order.Target), Result = Path.Combine(dir, "result.json")
        });
        Assert.True(result.Outcome is "done" or "blocked", $"{name}: {result.Outcome} {result.Detail}");
        if (result.Outcome == "blocked")
            Assert.True(
                result.Detail.Contains("中断", StringComparison.Ordinal)
                || result.Detail.Contains("Interrupted", StringComparison.OrdinalIgnoreCase)
                || result.Detail.Contains("Skip", StringComparison.OrdinalIgnoreCase)
                || result.Detail.Contains("same", StringComparison.OrdinalIgnoreCase),
                $"Unexpected blocked dialog text: {result.Detail}");
        Assert.Equal(SampleBytes, File.Exists(Path.Combine(dir, "X", "sample.txt")) ? File.ReadAllBytes(Path.Combine(dir, "X", "sample.txt")) : File.ReadAllBytes(Path.Combine(dir, "Y", "sample.txt")));
        return $"{result.Outcome} X=[{List(Path.Combine(dir, "X"))}] Y=[{List(Path.Combine(dir, "Y"))}]";
    }

    private static string List(string dir) => string.Join("|", Directory.EnumerateFileSystemEntries(dir).Select(Path.GetFileName).Order(StringComparer.Ordinal));

    /// <summary>
    /// A real Cloud Files sync root served by the provider, the vault open in this explorer as well. This explorer →
    /// File Explorer (TRAP 2A–2C): Ctrl+C pasted into the same folder is "sample - コピー (2).txt" (fetched from the vault
    /// as Windows reads it, then sent back as a new file); Ctrl+X hands Windows nothing to paste (B1); the data of a drag
    /// dropped onto the same folder is refused by Windows and nothing changes in the folder or the vault. File Explorer's
    /// own cut pasted or dragged into another folder renames the vault's file there (the same bytes, never deleted), and
    /// out of the vault sends it to Drive's trash only once it is there. File Explorer → this explorer (TRAP 1A–1C) on that
    /// same root: File Explorer's own copy pasted here is a numbered copy, its cut pasted where it is changes nothing, a
    /// plain drag onto the same folder nothing.
    /// </summary>
    [Fact]
    public async Task C_cloud_files_both_ways_in_the_same_folder_and_another_lose_nothing()
    {
        RequireCloudFiles();
        // (sync roots an earlier run left behind, its test host killed before its clean-up: taken out of Explorer, T-4)
        CleanUpStaleSyncRoots();
        var syncRoot = Path.Combine(Path.GetTempPath(), InteropSyncRootPrefix + Guid.NewGuid().ToString("N")[..8], "Vault");
        // (the vault in a Google Drive held in memory, as a vault of the product is: its files are no files of this PC)
        var (vault, key, folder, drive) = DriveBackedVault(syncRoot);
        using (var open = new NativeVault(folder, key))
        {
            open.CreateDirectory("Docs");
            open.CreateDirectory("B");
            await open.WriteAsync("Docs/sample.txt", new MemoryStream(SampleBytes));
        }
        var outside = Path.Combine(_root, "Desktop");
        Directory.CreateDirectory(outside);
        var docs = Path.Combine(syncRoot, "Docs");
        var b = Path.Combine(syncRoot, "B");
        var place = Path.Combine(docs, "sample.txt");
        var error = Console.Error;
        _errors = new StringWriter();
        Console.SetError(TextWriter.Synchronized(_errors));
        try
        {
            var backend = new NativeVaultBackend(new NativeVault(folder, key));
            using (var provider = new CloudFilesProvider(syncRoot, backend) { DisplayName = "CryptDrive interop test", VaultId = vault.Id, BaselineFile = Path.Combine(_root, "interop.baseline") })
            {
                provider.Start();
                WaitFor(() => Directory.Exists(docs) && Directory.Exists(b), "the vault's folders");
                await provider.RefreshDirectoryAsync("Docs").WaitAsync(TimeSpan.FromSeconds(30));
                WaitFor(() => File.Exists(place), "the placeholder of Docs/sample.txt");
                RunWindow(vault, key, window =>
                {
                    Wait(window.LoadForTesting());
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                    window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));

                    // ---- this explorer's Ctrl+X hands Windows nothing to paste (B1): the vault's own format alone, marked
                    // cut, so File Explorer is never handed a MOVE of the vault's items (no rename or delete of the provider
                    // follows from it). Let go with Esc.
                    Wait(window.CutForTesting());
                    Assert.False(Clipboard.ContainsFileDropList(), "the explorer's cut handed Windows the places");
                    Assert.False(Clipboard.ContainsData(VaultExplorerWindow.ShellIdListFormat), "the explorer's cut handed Windows the IDList");
                    Assert.True(Clipboard.ContainsData(VaultExplorerWindow.ItemsFormatForTesting));
                    Assert.True(Press(window, System.Windows.Input.Key.Escape));
                    // A plain drop onto Docs of the data the explorer's drag carries (the drag itself calls a move off at its
                    // source outside the explorer, B5): refused by Windows ("送り側と受け側のファイル名が同じです"), nothing changes.
                    ShellChildPumped(new ShellOrder("drop", docs, ["sample.txt"], Data: "ours", Source: docs), "blocked");
                    Assert.Equal(["sample.txt"], Names(folder, key, "Docs"));

                    // ---- File Explorer's own cut (Windows' own data, as before CryptDrive's explorer existed) pasted into B:
                    // renamed in the vault by the provider, the same bytes; dragged back onto Docs by File Explorer: renamed back.
                    var cutInB = TheirClipboardAfter(new ShellOrder("explorer-clipboard", docs, ["sample.txt"], Preferred: 2, Source: docs), docs, "sample.txt");
                    ShellChildPumped(new ShellOrder("paste", b, [], Data: "clipboard", Source: docs, ExpectedSequence: cutInB));
                    PumpUntil(() => Names(folder, key, "B").Contains("sample.txt") && !Names(folder, key, "Docs").Contains("sample.txt"), "the move in the vault", 60);
                    Assert.Equal(SampleBytes, Bytes(folder, key, "B/sample.txt"));
                    WaitFor(() => File.Exists(Path.Combine(b, "sample.txt")), "the moved placeholder");
                    ShellChildPumped(new ShellOrder("drop", docs, ["sample.txt"], Data: "explorer", Source: b));
                    PumpUntil(() => Names(folder, key, "Docs").Contains("sample.txt") && !Names(folder, key, "B").Contains("sample.txt"), "the move back in the vault", 60);
                    Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample.txt"));

                    // ---- File Explorer → this explorer, the same folder (File Explorer's own data on the clipboard): its copy
                    // pasted here is "sample - コピー.txt" (on the cloud's side); its cut pasted here, and a plain drag onto
                    // Docs, change nothing.
                    WaitFor(() => File.Exists(place), "the placeholder back in Docs");
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "")));
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                    var theirCopy = TheirClipboardAfter(new ShellOrder("explorer-clipboard", docs, ["sample.txt"], Preferred: 1, Source: docs), docs, "sample.txt");
                    Finished(Assert.IsType<TransferJob>(Wait(window.PasteForTesting(theirCopy))));
                    Assert.Equal(["sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));
                    Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample - コピー.txt"));
                    var theirCut = TheirClipboardAfter(new ShellOrder("explorer-clipboard", docs, ["sample.txt"], Preferred: 2, Source: docs), docs, "sample.txt");
                    Assert.Null(Wait(window.PasteForTesting(theirCut)));
                    var (effect, job) = Wait(window.DropFilesForTesting([place], new ExplorerLocation(vault.Id, "Docs"), DragDropKeyStates.None));
                    Assert.Equal(DragDropEffects.None, effect);
                    Assert.Null(job);
                    Assert.Equal(["sample - コピー.txt", "sample.txt"], Names(folder, key, "Docs"));
                    Assert.True(File.Exists(place));

                    // ---- this explorer → File Explorer, the same folder: Ctrl+C → Ctrl+V into Docs creates Windows'
                    // localized copy ("sample - コピー (2).txt" on ja-JP, "sample - Copy.txt" on en-US), fetched from
                    // the vault as Windows reads it, then sent back as a new file.
                    Wait(provider.RefreshDirectoryAsync("Docs"));
                    WaitFor(() => File.Exists(Path.Combine(docs, "sample - コピー.txt")), "the placeholder of the copy made here");
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "")));
                    Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Docs")));
                    window.SelectForTesting(window.RowsForTesting.Where(row => row.Name == "sample.txt"));
                    Wait(window.CopyForTesting());
                    ShellChildPumped(new ShellOrder("paste", docs, [], Data: "clipboard", Source: docs, ExpectedSequence: Written(window)));
                    var explorerCopyName = Assert.Single(
                        Directory.EnumerateFiles(docs).Select(Path.GetFileName).OfType<string>(),
                        n => n is not ("sample.txt" or "sample - コピー.txt"));
                    Assert.StartsWith("sample - ", explorerCopyName, StringComparison.Ordinal);
                    Assert.EndsWith(".txt", explorerCopyName, StringComparison.Ordinal);
                    var copy = Path.Combine(docs, explorerCopyName);
                    Assert.Equal(SampleBytes, File.ReadAllBytes(copy));
                    PumpUntil(() => Names(folder, key, "Docs").Contains(explorerCopyName), "the copy sent to the vault", 90);
                    Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/" + explorerCopyName));
                    Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample.txt"));

                    // ---- this explorer → a folder of this PC outside the vault (as the desktop): as the same item dragged from
                    // the vault's folder in another File Explorer window (Windows' own data), with Ctrl and without. (The data
                    // dropped as it is: the explorer's drag itself lets only a drop Windows copies through, B5.)
                    var ours = Path.Combine(outside, "ours");
                    var theirs = Path.Combine(outside, "explorer");
                    Directory.CreateDirectory(ours);
                    Directory.CreateDirectory(theirs);
                    ShellChildPumped(new ShellOrder("drop", ours, ["sample.txt"], Keys: InteropShell.MK_CONTROL, Data: "ours", Source: docs));
                    Assert.Equal(SampleBytes, File.ReadAllBytes(Path.Combine(ours, "sample.txt")));
                    Assert.Contains("sample.txt", Names(folder, key, "Docs"));
                    ShellChildPumped(new ShellOrder("drop", ours, ["sample - コピー.txt"], Data: "ours", Source: docs));
                    ShellChildPumped(new ShellOrder("drop", theirs, [explorerCopyName], Data: "explorer", Source: docs));
                    Assert.Equal(SampleBytes, File.ReadAllBytes(Path.Combine(ours, "sample - コピー.txt")));
                    Assert.Equal(SampleBytes, File.ReadAllBytes(Path.Combine(theirs, explorerCopyName)));
                    // (what Windows did with the explorer's item is what it did with its own: the same item left, or kept)
                    var oursLeft = !File.Exists(Path.Combine(docs, "sample - コピー.txt"));
                    var theirsLeft = !File.Exists(Path.Combine(docs, explorerCopyName));
                    Assert.True(oursLeft == theirsLeft, $"Windows moved ours: {oursLeft}, its own: {theirsLeft}");
                    if (oursLeft)
                        PumpUntil(() => !Names(folder, key, "Docs").Contains("sample - コピー.txt") && !Names(folder, key, "Docs").Contains(explorerCopyName), "the files moved out leaving the vault", 60);
                    else
                    {
                        Assert.Contains("sample - コピー.txt", Names(folder, key, "Docs"));
                        Assert.Contains(explorerCopyName, Names(folder, key, "Docs"));
                    }
                    _dragOutMoved = oursLeft;
                    Assert.Empty(drive.PermanentDeletes);

                    // ---- File Explorer's own Ctrl+X of an item of the vault's folder → Ctrl+V outside the vault (this
                    // explorer's Ctrl+X no longer hands Windows a cut, B1; the provider's way out is still File Explorer's):
                    // the whole file is there first, and the vault's file goes to Drive's trash only then (never deleted for
                    // good, the encrypted file kept there).
                    var cutOut = Path.Combine(outside, "cut");
                    Directory.CreateDirectory(cutOut);
                    Assert.True(File.Exists(Path.Combine(docs, explorerCopyName)));
                    var trashedBefore = drive.Items.Values.Count(item => item.Trashed);
                    var theirCutOut = TheirClipboardAfter(new ShellOrder("explorer-clipboard", docs, [explorerCopyName], Preferred: 2, Source: docs), docs, explorerCopyName);
                    ShellChildPumped(new ShellOrder("paste", cutOut, [], Data: "clipboard", Source: docs, ExpectedSequence: theirCutOut));
                    Assert.Equal(SampleBytes, File.ReadAllBytes(Path.Combine(cutOut, explorerCopyName)));
                    Assert.False(File.Exists(Path.Combine(docs, explorerCopyName)));
                    PumpUntil(() => !Names(folder, key, "Docs").Contains(explorerCopyName), "the cut file leaving the vault", 60);
                    Assert.True(drive.Items.Values.Count(item => item.Trashed) > trashedBefore, "the vault's file was not kept in Drive's trash");
                    Assert.Empty(drive.PermanentDeletes);
                    Assert.Equal(SampleBytes, Bytes(folder, key, "Docs/sample.txt"));
                }, id => id == vault.Id ? provider : null, seconds: 600);
            }
            _output.WriteLine($"A plain drag out of the vault's folder onto a folder of the same drive: Windows {(_dragOutMoved == true ? "moved" : "copied")} it, the explorer's item as its own.");
            await backend.DisposeAsync();
        }
        finally
        {
            Console.SetError(error);
            _errors = null;
            CleanUp(syncRoot);
        }
    }

    /// <summary>
    /// A vault in a Google Drive held in memory (<see cref="MemoryDrive"/> through the product's <see cref="DriveVaultStorage"/>),
    /// shown in Windows Explorer at <paramref name="syncFolder"/>: what the explorer and the provider read and write goes
    /// through the storage a vault of the product has (no file of this PC is held open by a read of the vault).
    /// </summary>
    private (VaultProfile Vault, byte[] Key, string Location, MemoryDrive Drive) DriveBackedVault(string syncFolder)
    {
        var made = CryptomatorVaultCreator.Create(Path.Combine(_root, "made-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var drive = new MemoryDrive();
        var location = VaultStorage.GoogleDrivePrefix + "interop-" + Guid.NewGuid().ToString("N");
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId, location)
        {
            PageTokenFile = Path.Combine(_root, "page-token-" + Guid.NewGuid().ToString("N"))
        };
        foreach (var directory in LocalCleanup.FoldersOf(made).Where(path => !string.Equals(path, Path.GetFullPath(made), StringComparison.OrdinalIgnoreCase)).OrderBy(path => path.Length))
            storage.CreateDirectory(Path.GetRelativePath(made, directory).Replace(Path.DirectorySeparatorChar, '/'));
        foreach (var file in LocalCleanup.FoldersOf(made).SelectMany(Directory.EnumerateFiles))
            storage.WriteAllBytes(Path.GetRelativePath(made, file).Replace(Path.DirectorySeparatorChar, '/'), File.ReadAllBytes(file));
        VaultStorage.Register(storage);
        var vault = new VaultProfile { Name = "Interop", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/Interop", ExplorerSync = true, SyncFolder = syncFolder };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        return (vault, VaultKeys.UnlockWithPassword(made, "password"), location, drive);
    }

    /// <summary>The child run while this thread's dispatcher keeps working (the window and the clipboard are this thread's).</summary>
    private static ShellResult ShellChildPumped(ShellOrder order, string expected = "done")
    {
        // (beside the vault's folder, never in it: a file there would be sent to the vault)
        var file = Path.Combine(Path.GetDirectoryName(order.Target)!, "..", "result-" + Guid.NewGuid().ToString("N")[..8] + ".json");
        var run = Task.Run(() => ShellChild.Run(order with { Result = Path.GetFullPath(file) }));
        Pump(() => run.IsCompleted, "File Explorer's view in its process", 120);
        var result = run.GetAwaiter().GetResult();
        Assert.True(result.Outcome == expected, $"{order.Op} into {Path.GetFileName(order.Target)}: {result.Outcome} (wanted {expected}): {result.Detail}"
            + (_errors is { } errors ? " / CryptDrive said: " + errors : ""));
        return result;
    }

    /// <summary>
    /// The clipboard File Explorer's own Ctrl+C / Ctrl+X in the second process left, for the paste after it to check (T-1):
    /// its sequence, read here once that process has ended (its end changes the sequence: OLE's clipboard window goes),
    /// and only while what is on it is exactly <paramref name="items"/> of <paramref name="folder"/> (never another
    /// program's cut taken for the test's).
    /// </summary>
    private static uint TheirClipboardAfter(ShellOrder put, string folder, params string[] items)
    {
        ShellChildPumped(put);
        var sequence = InteropShell.GetClipboardSequenceNumber();
        Assert.Equal(items.Select(item => Path.Combine(folder, item)), Clipboard.GetFileDropList().Cast<string>(), StringComparer.OrdinalIgnoreCase);
        Assert.Equal(sequence, InteropShell.GetClipboardSequenceNumber());
        return sequence;
    }

    /// <summary>
    /// The Cloud Files test's sync roots left in this user's temporary folder by a run whose test host was killed (older
    /// than ten minutes: never one a run going on now uses): unregistered and deleted.
    /// </summary>
    private static void CleanUpStaleSyncRoots()
    {
        IEnumerable<string> stale;
        try
        {
            stale = Directory.EnumerateDirectories(Path.GetTempPath(), InteropSyncRootPrefix + "*")
                .Where(folder => DateTime.UtcNow - Directory.GetCreationTimeUtc(folder) > TimeSpan.FromMinutes(10)).ToList();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        foreach (var folder in stale) CleanUp(Path.Combine(folder, "Vault"));
    }

    /// <summary>Whether Windows moved (true) or copied (false) a plain drag out of the vault's folder, as measured by the Cloud Files test (for its output).</summary>
    private static bool? _dragOutMoved;

    /// <summary>What CryptDrive wrote to its error output during the Cloud Files test (said with a failure).</summary>
    private static StringWriter? _errors;

    private static void PumpUntil(Func<bool> done, string what, int seconds)
    {
        var next = DateTime.MinValue;
        Pump(() =>
        {
            // (the vault read afresh four times a second at most)
            if (DateTime.UtcNow < next) return false;
            next = DateTime.UtcNow.AddMilliseconds(250);
            try { return done(); }
            catch (Exception error) when (error is IOException or InvalidOperationException or StorageItemGoneException) { return false; }
        }, what, seconds);
    }

    private static void WaitFor(Func<bool> done, string what, int seconds = 60)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(seconds);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            Thread.Sleep(50);
        }
    }

    /// <summary>Takes the test's sync root out of Explorer and deletes it (its provider is disconnected by then).</summary>
    private static void CleanUp(string syncRoot)
    {
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) LockedExplorerFolder.HideWhileLocked(syncRoot, "test"); }
        catch (COMException) { }
        try { if (ShellSyncRootRegistration.IsRegistered(syncRoot)) ShellSyncRootRegistration.Unregister(syncRoot); }
        catch (COMException) { }
        try { LockedExplorerFolder.TakeHiddenMark(syncRoot); }
        catch (IOException) { }
        try { Directory.Delete(Path.GetDirectoryName(syncRoot)!, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>The titles of the dialogs the explorer opened on this test thread (null: not a thread of these tests).</summary>
    [ThreadStatic] private static List<string>? _dialogs;

    /// <summary>
    /// Any dialog the explorer opens on a thread of these tests (a message, a question) is closed as it is loaded and
    /// named in the test's failure: none of these steps asks or tells the user anything, and none ever waits on the
    /// user's screen for a click that does not come.
    /// </summary>
    static SameFolderInteropTests() => EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler((sender, _) =>
    {
        if (_dialogs is not { } shown || sender is not Window window || window is VaultExplorerWindow) return;
        shown.Add(window.Title);
        // (a test's step taken while the dialog is open, before it is closed)
        var whileOpen = _onDialog;
        _onDialog = null;
        window.Dispatcher.BeginInvoke(() =>
        {
            whileOpen?.Invoke();
            window.Close();
        });
    }));

    /// <summary>What a test does while the next dialog the explorer opens on its thread is open (then the dialog is closed).</summary>
    [ThreadStatic] private static Action? _onDialog;

    /// <summary>An STA thread with its dispatcher for the window (as <see cref="WindowPagesTests.OnSta"/>, with a time of its own).</summary>
    private static void OnSta(Action test, int seconds = 60)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            _dialogs = [];
            try
            {
                test();
                Assert.True(_dialogs.Count == 0, "the explorer opened a dialog: " + string.Join(" / ", _dialogs));
            }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(seconds)), "the STA test did not finish");
        failure?.Throw();
    }
}

/// <summary>
/// What File Explorer's view in the second process does: "paste" (its own 貼り付け, with the clipboard as it is when
/// <see cref="Data"/> is "clipboard", else with the data put there first), "drop" (a drag over its background, the keys
/// <see cref="Keys"/>, dropped), or "explorer-clipboard" (File Explorer's own Ctrl+C / Ctrl+X of the items: Windows' own
/// data object put on the clipboard). <see cref="Data"/>: "explorer" (Windows' own data object of the items, as another
/// File Explorer window gives them), "ours" (what CryptDrive's explorer hands Windows), "hdrop" (the explorer's data
/// before this fix: CF_HDROP alone). <see cref="ExpectedSequence"/>: for "clipboard", the clipboard the test put there
/// (another one there, a real cut of the developer's files, is never pasted into the test's folders, T-1).
/// <see cref="ParentPid"/>: the test host, whose end ends the second process (T-4).
/// </summary>
internal sealed record ShellOrder(string Op, string Target, string[] Items, int Preferred = 0, int Keys = 0, bool Twice = false,
    string Data = "ours", string Source = "", string Result = "", uint ExpectedSequence = 0, int ParentPid = 0);

internal sealed record ShellResult(string Outcome, string Detail);

/// <summary>
/// File Explorer's own folder view (DefView, hosted through IExplorerBrowser as explorer.exe hosts it) in a second
/// process of the tests (this assembly started again), on a desktop of its own: nothing it shows reaches the user's
/// screen. A dialog of Windows' copy engine (its interruption: "送り側と受け側のファイル名が同じです") is read there
/// (its text, by UI Automation) and the process ended, which Windows takes as "キャンセル".
/// </summary>
internal static class ShellChild
{
    private const string Variable = "CRYPTDRIVE_TESTS_SHELL_CHILD";

    [ModuleInitializer]
    internal static void RunIfChild()
    {
        if (Environment.GetEnvironmentVariable(Variable) is not { Length: > 0 } json) return;
        var order = JsonSerializer.Deserialize<ShellOrder>(json)!;
        Watchdog(order);
        // (on a thread of its own, once this initializer has returned: see Wave3Child)
        var thread = new Thread(() =>
        {
            try
            {
                InteropShell.OleInitialize(IntPtr.Zero);
                Watch(order);
                Write(order, "done", Perform(order));
            }
            catch (Exception error) { Write(order, "failed", error.ToString()); }
            Environment.Exit(0);
        }) { IsBackground = false };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    /// <summary>
    /// Ends this second process when the test host that started it has ended, or after 120 seconds whatever it waits on
    /// (a box of Windows' own on its desktop): an orphan never keeps the test assemblies locked (T-4).
    /// </summary>
    private static void Watchdog(ShellOrder order)
    {
        var thread = new Thread(() =>
        {
            var end = DateTime.UtcNow + TimeSpan.FromSeconds(120);
            System.Diagnostics.Process? parent = null;
            try { if (order.ParentPid > 0) parent = System.Diagnostics.Process.GetProcessById(order.ParentPid); }
            catch (Exception error) when (error is ArgumentException or InvalidOperationException) { end = DateTime.UtcNow; }
            while (DateTime.UtcNow < end)
            {
                if (parent is null) Thread.Sleep(500);
                else if (parent.WaitForExit(500)) break;
            }
            Write(order, "failed", parent is { HasExited: true } ? "the test host ended" : "the second process ran for 120 seconds");
            System.Diagnostics.Process.GetCurrentProcess().Kill();
        }) { IsBackground = true };
        thread.Start();
    }

    private static void Write(ShellOrder order, string outcome, string detail)
    {
        lock (Variable)
        {
            if (File.Exists(order.Result)) return;
            File.WriteAllText(order.Result, JsonSerializer.Serialize(new ShellResult(outcome, detail)));
        }
    }

    /// <summary>Watches for the copy engine's window: one shown for long (an interruption waiting for the user) ends the process.</summary>
    private static void Watch(ShellOrder order)
    {
        var thread = new Thread(() =>
        {
            var seen = DateTime.MaxValue;
            while (true)
            {
                Thread.Sleep(250);
                var status = InteropShell.WindowsOfThisProcess().FirstOrDefault(hwnd => InteropShell.ClassOf(hwnd) == "OperationStatusWindow");
                if (status == IntPtr.Zero) { seen = DateTime.MaxValue; continue; }
                if (seen == DateTime.MaxValue) seen = DateTime.UtcNow;
                if (DateTime.UtcNow - seen < TimeSpan.FromSeconds(2)) continue;
                string text;
                try
                {
                    text = string.Join(" | ", AutomationElement.FromHandle(status).FindAll(TreeScope.Subtree, System.Windows.Automation.Condition.TrueCondition).Cast<AutomationElement>()
                        .Select(element => { try { return element.Current.Name; } catch (ElementNotAvailableException) { return ""; } })
                        .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().Take(12));
                }
                catch (Exception error) when (error is ElementNotAvailableException or COMException or InvalidOperationException) { text = "(unreadable)"; }
                Write(order, "blocked", text);
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    /// <summary>
    /// Does what <paramref name="order"/> says; "explorer-clipboard" answers the clipboard's sequence it left (for the log
    /// only: the sequence changes again as this process ends, so the test reads its own afterwards, <c>TheirClipboardAfter</c>).
    /// </summary>
    private static string Perform(ShellOrder order)
    {
        var places = order.Items.Select(item => Path.Combine(order.Source, item)).ToArray();
        if (order.Op == "explorer-clipboard")
        {
            var own = InteropShell.ItemsDataObject(order.Source, order.Items);
            InteropShell.SetPreferredEffect(own, order.Preferred);
            Marshal.ThrowExceptionForHR(InteropShell.OleSetClipboard(own));
            Marshal.ThrowExceptionForHR(InteropShell.OleFlushClipboard());
            return InteropShell.GetClipboardSequenceNumber().ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        object? data = order.Data switch
        {
            "clipboard" => null,
            "explorer" => InteropShell.ItemsDataObject(order.Source, order.Items),
            "hdrop" => Before(places, order.Preferred),
            _ => Ours(places, order.Preferred),
        };
        if (order.Data == "explorer" && order.Preferred != 0) InteropShell.SetPreferredEffect((ComDataObject)data!, order.Preferred);
        using var view = new InteropExplorerView(order.Target);
        if (order.Op == "paste")
        {
            // (put there again right before each paste when another program wrote the clipboard meanwhile)
            var sequence = 0u;
            void Put()
            {
                if (data is null || (sequence != 0 && InteropShell.GetClipboardSequenceNumber() == sequence)) return;
                if (data is DataObject wpf) Clipboard.SetDataObject(wpf, copy: true);
                else if (data is ComDataObject com)
                {
                    Marshal.ThrowExceptionForHR(InteropShell.OleSetClipboard(com));
                    Marshal.ThrowExceptionForHR(InteropShell.OleFlushClipboard());
                }
                sequence = InteropShell.GetClipboardSequenceNumber();
            }
            // Pasted only while the clipboard is the test's: the one the parent put there ("clipboard"), or the one put
            // here. Another program's (a real cut of the developer's files: Windows would move them into the test's
            // folders, deleted after it) fails the step instead (T-1).
            void Paste()
            {
                Put();
                var wanted = data is null ? order.ExpectedSequence : sequence;
                if (wanted == 0 || InteropShell.GetClipboardSequenceNumber() != wanted)
                    throw new InvalidOperationException("the clipboard changed before the paste: not the test's any more");
                view.Paste();
            }
            Paste();
            InteropExplorerView.Pump(2500);
            if (order.Twice)
            {
                Paste();
                InteropExplorerView.Pump(2500);
            }
        }
        else
        {
            view.Drop((ComDataObject)data!, order.Keys);
            InteropExplorerView.Pump(2500);
        }
        return "";
    }

    /// <summary>What CryptDrive's explorer hands Windows (its own format, the places as File Explorer gives them).</summary>
    private static DataObject Ours(string[] places, int preferred)
    {
        var data = VaultExplorerWindow.ItemsData("vault", places.Select(Path.GetFileName).OfType<string>().ToList(), preferred == 0 ? null : preferred);
        VaultExplorerWindow.AddExplorerPlaces(data, places, preferred == 0 ? null : preferred);
        return data;
    }

    /// <summary>The explorer's data before this fix: its format, CF_HDROP and "Preferred DropEffect" only.</summary>
    private static DataObject Before(string[] places, int preferred)
    {
        var data = VaultExplorerWindow.ItemsData("vault", places.Select(Path.GetFileName).OfType<string>().ToList(), preferred == 0 ? null : preferred);
        var drop = new System.Collections.Specialized.StringCollection();
        drop.AddRange(places);
        data.SetFileDropList(drop);
        return data;
    }

    /// <summary>Runs <paramref name="order"/> in the second process, on a desktop of its own, and waits for its outcome.</summary>
    internal static ShellResult Run(ShellOrder order)
    {
        order = order with { ParentPid = Environment.ProcessId };
        if (File.Exists(order.Result)) File.Delete(order.Result);
        var desktopName = "CryptDriveTests-" + Environment.ProcessId;
        var desktop = InteropShell.CreateDesktop(desktopName, IntPtr.Zero, IntPtr.Zero, 0, 0x10000000 /* GENERIC_ALL */, IntPtr.Zero);
        if (desktop == IntPtr.Zero) throw new System.ComponentModel.Win32Exception();
        try
        {
            var environment = new StringBuilder();
            foreach (var pair in Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().OrderBy(pair => (string)pair.Key, StringComparer.OrdinalIgnoreCase))
                if (!string.Equals((string)pair.Key, Variable, StringComparison.OrdinalIgnoreCase)) environment.Append(pair.Key).Append('=').Append(pair.Value).Append('\0');
            environment.Append(Variable).Append('=').Append(JsonSerializer.Serialize(order)).Append('\0').Append('\0');
            var command = $"\"{DotnetHost()}\" \"{typeof(ShellChild).Assembly.Location}\"";
            var startup = new InteropShell.STARTUPINFO { cb = Marshal.SizeOf<InteropShell.STARTUPINFO>(), lpDesktop = desktopName };
            if (!InteropShell.CreateProcess(null, command, IntPtr.Zero, IntPtr.Zero, false, 0x08000000 | 0x00000400 /* CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT */,
                    environment.ToString(), AppContext.BaseDirectory, ref startup, out var process))
                throw new System.ComponentModel.Win32Exception();
            try
            {
                if (InteropShell.WaitForSingleObject(process.hProcess, 90_000) != 0)
                {
                    InteropShell.TerminateProcess(process.hProcess, 1);
                    InteropShell.WaitForSingleObject(process.hProcess, 10_000);
                    return File.Exists(order.Result) ? JsonSerializer.Deserialize<ShellResult>(File.ReadAllText(order.Result))! : new ShellResult("timeout", "");
                }
            }
            finally
            {
                InteropShell.CloseHandle(process.hProcess);
                InteropShell.CloseHandle(process.hThread);
            }
            return File.Exists(order.Result) ? JsonSerializer.Deserialize<ShellResult>(File.ReadAllText(order.Result))! : new ShellResult("no-result", "");
        }
        finally { InteropShell.CloseDesktop(desktop); }
    }

    private static string DotnetHost()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)) return host;
        var runtime = Path.GetDirectoryName(typeof(object).Assembly.Location)!;
        var dotnet = Path.GetFullPath(Path.Combine(runtime, "..", "..", "..", "dotnet.exe"));
        return File.Exists(dotnet) ? dotnet : "dotnet";
    }
}

/// <summary>File Explorer's own folder view of one folder, on a window of this (second) process.</summary>
internal sealed class InteropExplorerView : IDisposable
{
    private readonly Window _window;
    private readonly InteropShell.IExplorerBrowser _browser;
    private readonly IntPtr _view;
    private readonly InteropShell.IOleDropTarget _drop;

    public InteropExplorerView(string folder)
    {
        _window = new Window { Width = 900, Height = 700, Left = 0, Top = 0, ShowActivated = false, ShowInTaskbar = false, WindowStartupLocation = WindowStartupLocation.Manual };
        _window.Show();
        var parent = new WindowInteropHelper(_window).Handle;
        _browser = (InteropShell.IExplorerBrowser)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("71F96385-DDD6-48D3-A0C1-AE06E8B055FB"))!)!;
        var rect = new InteropShell.RECT { right = 880, bottom = 660 };
        var settings = new InteropShell.FOLDERSETTINGS { ViewMode = 4 };
        _browser.Initialize(parent, ref rect, ref settings);
        Marshal.ThrowExceptionForHR(InteropShell.SHParseDisplayName(folder, IntPtr.Zero, out var pidl, 0, out _));
        try { _browser.BrowseToIDList(pidl, 0); }
        finally { Marshal.FreeCoTaskMem(pidl); }
        Pump(1500);
        var iid = typeof(InteropShell.IShellView).GUID;
        _browser.GetCurrentView(ref iid, out var viewPointer);
        var view = (InteropShell.IShellView)Marshal.GetObjectForIUnknown(viewPointer);
        view.GetWindow(out _view);
        _drop = (InteropShell.IOleDropTarget)view;
    }

    /// <summary>A drag over the view's empty background with the keys given (and the left button), dropped there.</summary>
    public void Drop(ComDataObject data, int keys)
    {
        InteropShell.GetWindowRect(_view, out var bounds);
        var point = new InteropShell.POINTL { x = bounds.right - 40, y = bounds.bottom - 40 };
        const int allowed = 1 | 2 | 4;
        var effect = allowed;
        Marshal.ThrowExceptionForHR(_drop.DragEnter(data, keys | InteropShell.MK_LBUTTON, point, ref effect));
        Pump(200);
        effect = allowed;
        Marshal.ThrowExceptionForHR(_drop.DragOver(keys | InteropShell.MK_LBUTTON, point, ref effect));
        if ((effect & allowed) == 0) { _drop.DragLeave(); return; }
        effect = allowed;
        Marshal.ThrowExceptionForHR(_drop.Drop(data, keys, point, ref effect));
    }

    /// <summary>The view's own "貼り付け" (Ctrl+V in it).</summary>
    public void Paste() => InteropShell.SendMessage(_view, 0x0111 /* WM_COMMAND */, 0x701A, IntPtr.Zero);

    public static void Pump(int milliseconds)
    {
        var end = Environment.TickCount64 + milliseconds;
        while (Environment.TickCount64 < end)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(20);
        }
    }

    public void Dispose()
    {
        try { _browser.Destroy(); }
        catch (COMException) { }
        _window.Close();
    }
}

/// <summary>The few Windows calls of these tests (the shell, OLE, windows and desktops).</summary>
internal static class InteropShell
{
    public const int MK_LBUTTON = 1, MK_SHIFT = 4, MK_CONTROL = 8;

    [DllImport("user32.dll")] public static extern uint GetClipboardSequenceNumber();
    [DllImport("ole32.dll")] public static extern int OleInitialize(IntPtr reserved);
    [DllImport("ole32.dll")] public static extern int OleSetClipboard(ComDataObject data);
    [DllImport("ole32.dll")] public static extern int OleFlushClipboard();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] public static extern int SHParseDisplayName(string name, IntPtr bindingContext, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll")] private static extern int SHBindToObject(IntPtr folder, IntPtr pidl, IntPtr bindingContext, ref Guid riid, [MarshalAs(UnmanagedType.Interface)] out object ppv);
    [DllImport("shell32.dll")] public static extern IntPtr ILCombine(IntPtr first, IntPtr second);
    [DllImport("shell32.dll")] public static extern void ILFree(IntPtr pidl);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool SHGetPathFromIDListW(IntPtr pidl, StringBuilder path);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr hwnd, uint message, nint wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] public static extern IntPtr CreateDesktop(string name, IntPtr device, IntPtr mode, uint flags, uint access, IntPtr attributes);
    [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr desktop);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    public static extern bool CreateProcess(string? application, string command, IntPtr processAttributes, IntPtr threadAttributes, bool inherit, uint flags,
        string environment, string directory, ref STARTUPINFO startup, out PROCESS_INFORMATION information);
    [DllImport("kernel32.dll")] public static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
    [DllImport("kernel32.dll")] public static extern bool TerminateProcess(IntPtr handle, uint code);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr handle);

    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    public static string PathOf(IntPtr pidl)
    {
        var path = new StringBuilder(1024);
        return SHGetPathFromIDListW(pidl, path) ? path.ToString() : "";
    }

    public static List<IntPtr> WindowsOfThisProcess()
    {
        var found = new List<IntPtr>();
        var pid = (uint)Environment.ProcessId;
        EnumWindows((hwnd, _) =>
        {
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner == pid && IsWindowVisible(hwnd)) found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public static string ClassOf(IntPtr hwnd)
    {
        var name = new StringBuilder(256);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    /// <summary>Windows' own data object of items of a folder: what another File Explorer window drags or copies.</summary>
    public static ComDataObject ItemsDataObject(string folder, string[] names)
    {
        Marshal.ThrowExceptionForHR(SHParseDisplayName(folder, IntPtr.Zero, out var folderPidl, 0, out _));
        IShellFolder shellFolder;
        try
        {
            var iid = typeof(IShellFolder).GUID;
            Marshal.ThrowExceptionForHR(SHBindToObject(IntPtr.Zero, folderPidl, IntPtr.Zero, ref iid, out var bound));
            shellFolder = (IShellFolder)bound;
        }
        finally { Marshal.FreeCoTaskMem(folderPidl); }
        var children = names.Select(name =>
        {
            uint attributes = 0;
            shellFolder.ParseDisplayName(IntPtr.Zero, IntPtr.Zero, name, out _, out var child, ref attributes);
            return child;
        }).ToArray();
        try
        {
            var iid = new Guid("0000010e-0000-0000-C000-000000000046");
            shellFolder.GetUIObjectOf(IntPtr.Zero, (uint)children.Length, children, ref iid, IntPtr.Zero, out var data);
            return (ComDataObject)Marshal.GetObjectForIUnknown(data);
        }
        finally { foreach (var child in children) Marshal.FreeCoTaskMem(child); }
    }

    /// <summary>"Preferred DropEffect" on Windows' own data object (as File Explorer's Ctrl+C or Ctrl+X sets it).</summary>
    public static void SetPreferredEffect(ComDataObject data, int effect)
    {
        var format = new System.Runtime.InteropServices.ComTypes.FORMATETC
        {
            cfFormat = (short)RegisterClipboardFormat("Preferred DropEffect"), dwAspect = System.Runtime.InteropServices.ComTypes.DVASPECT.DVASPECT_CONTENT,
            lindex = -1, tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL
        };
        var memory = Marshal.AllocHGlobal(4);
        Marshal.WriteInt32(memory, effect);
        var medium = new System.Runtime.InteropServices.ComTypes.STGMEDIUM { tymed = System.Runtime.InteropServices.ComTypes.TYMED.TYMED_HGLOBAL, unionmember = memory };
        data.SetData(ref format, ref medium, true);
    }

    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int left, top, right, bottom; }
    [StructLayout(LayoutKind.Sequential)] public struct FOLDERSETTINGS { public uint ViewMode, fFlags; }
    [StructLayout(LayoutKind.Sequential)] public struct POINTL { public int x, y; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct STARTUPINFO
    {
        public int cb;
        public string? lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)] public struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public uint dwProcessId, dwThreadId; }

    [ComImport, Guid("000214E6-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellFolder
    {
        void ParseDisplayName(IntPtr hwnd, IntPtr bindingContext, [MarshalAs(UnmanagedType.LPWStr)] string name, out uint eaten, out IntPtr pidl, ref uint attributes);
        void EnumObjects(IntPtr hwnd, int flags, out IntPtr enumerator);
        void BindToObject(IntPtr pidl, IntPtr bindingContext, ref Guid riid, out IntPtr ppv);
        void BindToStorage(IntPtr pidl, IntPtr bindingContext, ref Guid riid, out IntPtr ppv);
        [PreserveSig] int CompareIDs(IntPtr lParam, IntPtr first, IntPtr second);
        void CreateViewObject(IntPtr owner, ref Guid riid, out IntPtr ppv);
        void GetAttributesOf(uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref uint attributes);
        void GetUIObjectOf(IntPtr owner, uint count, [MarshalAs(UnmanagedType.LPArray)] IntPtr[] pidls, ref Guid riid, IntPtr reserved, out IntPtr ppv);
    }

    [ComImport, Guid("DFD3B6B5-C10C-4BE9-85F6-A66969F402F6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IExplorerBrowser
    {
        void Initialize(IntPtr parent, ref RECT rect, ref FOLDERSETTINGS settings);
        void Destroy();
        void SetRect(IntPtr deferWindowPosition, RECT rect);
        void SetPropertyBag([MarshalAs(UnmanagedType.LPWStr)] string bag);
        void SetEmptyText([MarshalAs(UnmanagedType.LPWStr)] string text);
        void SetFolderSettings(ref FOLDERSETTINGS settings);
        void Advise(IntPtr events, out uint cookie);
        void Unadvise(uint cookie);
        void SetOptions(uint options);
        void GetOptions(out uint options);
        void BrowseToIDList(IntPtr pidl, uint flags);
        void BrowseToObject([MarshalAs(UnmanagedType.IUnknown)] object item, uint flags);
        void FillFromObject([MarshalAs(UnmanagedType.IUnknown)] object item, uint flags);
        void RemoveAll();
        void GetCurrentView(ref Guid riid, out IntPtr view);
    }

    [ComImport, Guid("000214E3-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IShellView
    {
        void GetWindow(out IntPtr hwnd);
    }

    [ComImport, Guid("00000122-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IOleDropTarget
    {
        [PreserveSig] int DragEnter([In, MarshalAs(UnmanagedType.Interface)] ComDataObject data, int keys, POINTL point, ref int effect);
        [PreserveSig] int DragOver(int keys, POINTL point, ref int effect);
        [PreserveSig] int DragLeave();
        [PreserveSig] int Drop([In, MarshalAs(UnmanagedType.Interface)] ComDataObject data, int keys, POINTL point, ref int effect);
    }
}
