using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The security audit's hardening before v1.0: decrypted names held to Windows' own rules, long-name (.c9s) entries
/// checked against their hash, the masterkey's wrapped keys checked for their length, the recovery key kept out of
/// clipboard history, vault names that always make one folder, and the typed-words guard before deleting a vault.
/// </summary>
public sealed class ReleaseHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "CryptDriveReleaseHardeningTests", Guid.NewGuid().ToString("N"));

    private static void OnSta(Action test)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { test(); }
            catch (Exception error) { failure = ExceptionDispatchInfo.Capture(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.IsBackground = true;
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "the STA test did not finish");
        failure?.Throw();
    }

    [Theory]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("...")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("Com1")]
    [InlineData("LPT9.log")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("photo‮gpj.exe")]
    [InlineData("a‪b")]
    [InlineData("a⁦b")]
    [InlineData("a⁩b")]
    [InlineData("a‎b")]
    [InlineData("a‏b")]
    [InlineData("a؜b")]
    public void UnsafeDecryptedNamesAreLeftOut(string name) => Assert.False(NativeVault.IsSafeName(name));

    [Theory]
    [InlineData("写真 (1).jpg")]
    [InlineData("..hidden")]
    [InlineData("CONSOLE.txt")]
    [InlineData("COM10")]
    [InlineData("com0")]
    [InlineData("a.b.c")]
    [InlineData("مرحبا.txt")]
    public void OrdinaryNamesStay(string name) => Assert.True(NativeVault.IsSafeName(name));

    [Fact]
    public async Task ALongNameEntryWhoseHashDoesNotMatchOrIsDamagedIsLeftOutAlone()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        using var vault = new NativeVault(created.Folder, key);
        var first = new string('長', 120) + ".txt";
        var second = new string('短', 120) + ".txt";
        await vault.WriteAsync(first, new MemoryStream([1]));
        await vault.WriteAsync(second, new MemoryStream([2]));
        await vault.WriteAsync("ok.txt", new MemoryStream([3]));
        var nodes = Directory.EnumerateDirectories(created.Folder, "*.c9s", SearchOption.AllDirectories).ToList();
        Assert.Equal(2, nodes.Count);
        var root = Path.GetDirectoryName(nodes[0])!;

        // Swapped: a node holding the full name of the other one (its folder name is not that name's hash).
        var swapped = Path.Combine(root, "AAAAAAAAAAAAAAAAAAAAAAAAAAA=.c9s");
        Directory.CreateDirectory(swapped);
        File.Copy(Path.Combine(nodes[0], "name.c9s"), Path.Combine(swapped, "name.c9s"));
        File.Copy(Path.Combine(nodes[0], "contents.c9r"), Path.Combine(swapped, "contents.c9r"));
        // Damaged: a name.c9s too short to hold any name.
        var damaged = Path.Combine(root, "BBBBBBBBBBBBBBBBBBBBBBBBBBB=.c9s");
        Directory.CreateDirectory(damaged);
        File.WriteAllText(Path.Combine(damaged, "name.c9s"), "x");
        File.Copy(Path.Combine(nodes[0], "contents.c9r"), Path.Combine(damaged, "contents.c9r"));
        var empty = Path.Combine(root, "CCCCCCCCCCCCCCCCCCCCCCCCCCC=.c9s");
        Directory.CreateDirectory(empty);
        File.WriteAllText(Path.Combine(empty, "name.c9s"), "");

        using var again = new NativeVault(created.Folder, key);
        Assert.Equal(new[] { first, second, "ok.txt" }.Order(StringComparer.Ordinal), (await again.ListAsync("")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AWrappedKeyOfAnyOtherLengthThanFortyBytesIsRefused()
    {
        var kek = RandomNumberGenerator.GetBytes(32);
        var wrapped = CryptomatorVaultCreator.AesKeyWrap(kek, RandomNumberGenerator.GetBytes(32));
        Assert.Equal(40, wrapped.Length);
        Assert.Equal(32, CryptomatorVaultCreator.AesKeyUnwrap(kek, wrapped).Length);
        foreach (var length in new[] { 0, 8, 16, 24, 32, 48, 72 })
            Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.AesKeyUnwrap(kek, new byte[length]));
    }

    /// <summary>What is uploaded or renamed obeys the same rules as the listing (run-2's improvement 3): never hidden after it.</summary>
    [Theory]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("LPT1")]
    [InlineData("trailing.")]
    [InlineData("trailing ")]
    [InlineData("photo‮gpj.exe")]
    [InlineData("a⁦b")]
    [InlineData("a	b")]
    public void UploadedAndRenamedNamesFollowTheListingsRules(string name)
    {
        Assert.False(NativeVault.IsSafeName(name));
        Assert.Throws<ArgumentException>(() => VaultFileNames.Validate(name));
    }

    [Theory]
    [InlineData("report.txt")]
    [InlineData("写真 2026")]
    [InlineData(".gitignore")]
    [InlineData("console.log")]
    public void OrdinaryNamesStillPass(string name)
    {
        Assert.True(NativeVault.IsSafeName(name));
        VaultFileNames.Validate(name);
    }

    /// <summary>A suffixed credential name that is taken too is never reused (run-2's improvement 5): another entry is never overwritten.</summary>
    [Fact]
    public void ACredentialNameIsNeverOneAlreadyTaken()
    {
        const string id = "a1b2c3d4e5";
        Assert.Equal("CryptDrive: 仕事", VaultKeys.CredentialTarget(id, "仕事", []));
        Assert.Equal("CryptDrive: 仕事 (a1b2c3)", VaultKeys.CredentialTarget(id, "仕事", ["CryptDrive: 仕事"]));
        Assert.Equal("CryptDrive: 仕事 (a1b2c3) 2", VaultKeys.CredentialTarget(id, "仕事", ["CryptDrive: 仕事", "cryptdrive: 仕事 (A1B2C3)"]));
        var taken = new List<string> { "CryptDrive: 仕事", "CryptDrive: 仕事 (a1b2c3)", "CryptDrive: 仕事 (a1b2c3) 2", "CryptDrive: 仕事 (a1b2c3) 3" };
        var target = VaultKeys.CredentialTarget(id, "仕事", taken);
        Assert.DoesNotContain(target, taken, StringComparer.OrdinalIgnoreCase);
        Assert.Equal("CryptDrive: 仕事 (a1b2c3) 4", target);
    }

    [Fact]
    public void TheRecoveryKeyIsCopiedOutOfClipboardHistoryAndTheCloudClipboard() => OnSta(() =>
    {
        var data = Dialogs.SecretDataObject("ABCD-EFGH");
        Assert.Equal("ABCD-EFGH", data.GetData(DataFormats.UnicodeText));
        Assert.True(data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"));
        foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
        {
            var value = Assert.IsType<MemoryStream>(data.GetData(format));
            Assert.Equal(0, BitConverter.ToInt32(value.ToArray()));
        }
    });

    /// <summary>
    /// Ctrl+C, Ctrl+Insert and the context menu's Copy in the recovery key's box (all ApplicationCommands.Copy) carry the
    /// same marks as the "コピー" button, not just the plain text WPF puts on the clipboard by itself.
    /// </summary>
    [Fact]
    public void TheRecoveryKeyBoxCopiesOutOfClipboardHistoryToo() => OnSta(() =>
    {
        var box = Dialogs.RecoveryKeyBox("TEST-ONLY-RECOVERY-KEY");
        // What WPF is about to put on the clipboard, after the box's own handler; the copy is then called off, so the
        // test never touches the user's clipboard.
        IDataObject? copied = null;
        DataObject.AddCopyingHandler(box, (_, e) => { copied = e.DataObject; e.CancelCommand(); });
        var window = new Window { Content = box, Width = 300, Height = 100, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000 };
        window.Show();
        try
        {
            Assert.True(box.IsReadOnly);
            box.Focus();
            box.SelectAll();
            Assert.True(ApplicationCommands.Copy.CanExecute(null, box));
            ApplicationCommands.Copy.Execute(null, box);
            Assert.NotNull(copied);
            Assert.Equal("TEST-ONLY-RECOVERY-KEY", copied!.GetData(DataFormats.UnicodeText));
            Assert.True(copied.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing"));
            foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                var value = Assert.IsType<MemoryStream>(copied.GetData(format));
                Assert.Equal(0, BitConverter.ToInt32(value.ToArray()));
            }
        }
        finally { window.Close(); }
    });

    [Theory]
    [InlineData(". .", "Vault")]
    [InlineData(" .. ", "Vault")]
    [InlineData("..写真..", "写真")]
    [InlineData("CON", "_CON")]
    [InlineData("a:b", "a_b")]
    public void AVaultsExplorerFolderIsAlwaysOneFolderInsideItsParent(string name, string folder)
    {
        var parent = Path.Combine(_root, "CryptDrive");
        var existing = new[] { new VaultProfile { SyncFolder = Path.Combine(parent, "Other") } };
        Assert.Equal(Path.Combine(parent, folder), VaultCatalog.DefaultSyncFolder(name, existing));
    }

    [Fact]
    public void ARenamedVaultGetsAnExplorerFolderOfItsNewNameBesideTheOldOne()
    {
        var parent = Path.Combine(_root, "CryptDrive");
        var old = Path.Combine(parent, "古い名前");
        var others = new[] { new VaultProfile { SyncFolder = Path.Combine(parent, "取られた") } };
        Assert.Equal(Path.Combine(parent, "新しい名前"), VaultCatalog.RenamedSyncFolder(old, "新しい名前", others));
        Assert.Equal(Path.Combine(parent, "取られた (2)"), VaultCatalog.RenamedSyncFolder(old, "取られた", others));
        Assert.Equal(old, VaultCatalog.RenamedSyncFolder(old, "古い名前", others));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a:b")]
    [InlineData("a*b")]
    [InlineData("a?b")]
    [InlineData("a\"b")]
    [InlineData("a<b")]
    [InlineData("a>b")]
    [InlineData("a|b")]
    [InlineData("name.")]
    [InlineData("NUL")]
    [InlineData("..")]
    public void AVaultNameThatCannotBeAFolderIsRefused(string name) => Assert.NotNull(VaultCatalog.NameProblem(name));

    [Theory]
    [InlineData("仕事")]
    [InlineData("My Vault (2)")]
    [InlineData("家族の写真 2026")]
    public void AnOrdinaryVaultNameIsTaken(string name) => Assert.Null(VaultCatalog.NameProblem(name));

    [Fact]
    public void TheDriveVaultPathFollowsTheNewName()
    {
        Assert.Equal("/My Drive/CryptDrive/新しい", Google.GoogleDriveVaults.RenamedPath("/My Drive/CryptDrive/古い", "新しい"));
        Assert.Equal("新しい", Google.GoogleDriveVaults.RenamedPath("古い", "新しい"));
    }

    [Fact]
    public void AnOldExplorerFolderGoesOnlyWhenNothingInItIsKeptOnThisPc()
    {
        var empty = Directory.CreateDirectory(Path.Combine(_root, "old-empty", "a", "b")).Parent!.Parent!.FullName;
        Assert.True(VaultCatalog.RemoveCloudOnlyLeftover(empty));
        Assert.False(Directory.Exists(empty));

        var kept = Directory.CreateDirectory(Path.Combine(_root, "old-kept", "a")).Parent!.FullName;
        File.WriteAllText(Path.Combine(kept, "a", "local.txt"), "data on this PC");
        Assert.False(VaultCatalog.RemoveCloudOnlyLeftover(kept));
        Assert.True(File.Exists(Path.Combine(kept, "a", "local.txt")));
        Assert.False(VaultCatalog.RemoveCloudOnlyLeftover(Path.Combine(_root, "missing")));
    }

    [Fact]
    public void TheDeletionWordsAreTypedNeverPasted() => OnSta(() =>
    {
        var box = Dialogs.TypedOnlyBox();
        var window = new Window { Content = box, Width = 300, Height = 100, ShowInTaskbar = false, WindowStyle = WindowStyle.None, Left = -10000, Top = -10000 };
        window.Show();
        try
        {
            // The Paste command (Ctrl+V, Shift+Insert, the menu's "Paste") cannot run in it, it has no menu, takes no drop.
            Assert.False(ApplicationCommands.Paste.CanExecute(null, box));
            Assert.Null(box.ContextMenu);
            Assert.False(box.AllowDrop);
            // What is typed is taken as it is.
            box.Text = CryptDriveWindow.DeletePhrase;
            Assert.Equal("delete my data", box.Text);
        }
        finally { window.Close(); }
    });

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
