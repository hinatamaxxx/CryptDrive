using System.Text;
using System.Windows;
using System.Windows.Controls;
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
/// The v1.0 owner's improvements: copying inside a vault on the cloud's side (nothing decrypted, downloaded or
/// uploaded), the Drive API's files.copy, the names of copies, opening a vault's folder under its own navigation-pane
/// entry, the default name of a new vault, the recovery key of an unlocked vault, and the new pages.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class VaultImprovementsTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "improvements", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        Loc.SetForTesting(Loc.Source);
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A local storage that counts the bytes read and written through it, and the copies it made itself.</summary>
    private sealed class CountingStorage(IVaultStorage inner) : IVaultStorage
    {
        public long BytesRead, BytesWritten;
        public int Copies;
        public string Location => inner.Location;
        public bool IsRemote => false;
        public StorageEntry? Find(string path) => inner.Find(path);
        public IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
        public byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
        public async Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedRevision, CancellationToken cancellationToken) =>
            TestReadSessions.Counted(await inner.OpenReadSessionAsync(path, expectedRevision, cancellationToken), read => Interlocked.Add(ref BytesRead, read));
        public void WriteAllBytes(string path, byte[] content) { BytesWritten += content.Length; inner.WriteAllBytes(path, content); }
        public Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken cancellationToken)
        {
            BytesWritten += length;
            return inner.WriteAsync(path, length, modifiedUtc, write, cancellationToken);
        }
        public void CreateDirectory(string path) => inner.CreateDirectory(path);
        public void Delete(string path) => inner.Delete(path);
        public void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
        public Task CopyFileAsync(string sourcePath, string destinationPath, CancellationToken cancellationToken = default)
        {
            Copies++;
            return inner.CopyFileAsync(sourcePath, destinationPath, cancellationToken);
        }
        public void Dispose() => inner.Dispose();
    }

    private (NativeVault Vault, CountingStorage Storage) NewVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..6]), "password");
        var storage = new CountingStorage(new LocalVaultStorage(created.Folder));
        return (new NativeVault(storage, VaultKeys.UnlockWithPassword(created.Folder, "password")), storage);
    }

    private static async Task<string> Text(NativeVault vault, string path)
    {
        using var output = new MemoryStream();
        await vault.ReadAsync(path, output);
        return Encoding.UTF8.GetString(output.ToArray());
    }

    // ---------------------------------------------------------------- copying inside a vault

    [Fact]
    public async Task AFileIsCopiedByItsEncryptedContentsAloneWithANameForItsNewFolder()
    {
        var (vault, storage) = NewVault();
        using (vault)
        {
            await vault.WriteAsync("a.txt", new MemoryStream("hello vault"u8.ToArray()));
            await vault.CreateDirectoryAsync("docs");
            var (read, written) = (storage.BytesRead, storage.BytesWritten);
            await vault.CopyAsync("a.txt", "docs/b.txt");
            // Not a byte of the contents was read or written: the storage copied the encrypted file itself.
            Assert.Equal(read, storage.BytesRead);
            Assert.Equal(written, storage.BytesWritten);
            Assert.Equal(1, storage.Copies);
            Assert.Equal("hello vault", await Text(vault, "docs/b.txt"));
            Assert.Equal("hello vault", await Text(vault, "a.txt"));
            Assert.Equal(["b.txt"], (await vault.ListAsync("docs")).Select(entry => entry.Name));
            // The destination must not exist; a copy into the same folder under another name works too.
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("a.txt", "docs/b.txt"));
            await vault.CopyAsync("a.txt", "a - コピー.txt");
            Assert.Equal("hello vault", await Text(vault, "a - コピー.txt"));
        }
    }

    [Fact]
    public async Task LongNamesAreCopiedIntoAndOutOfTheirShortenedFolders()
    {
        var (vault, _) = NewVault();
        using (vault)
        {
            var longName = new string('長', 150) + ".txt";
            await vault.WriteAsync("short.txt", new MemoryStream("short"u8.ToArray()));
            // short (.c9r) → long (.c9s with name.c9s and contents.c9r)
            await vault.CopyAsync("short.txt", longName);
            Assert.Equal("short", await Text(vault, longName));
            // long (.c9s) → short (.c9r)
            await vault.CopyAsync(longName, "back.txt");
            Assert.Equal("short", await Text(vault, "back.txt"));
            Assert.Contains(longName, (await vault.ListAsync("")).Select(entry => entry.Name));
        }
    }

    [Fact]
    public async Task AFolderIsCopiedWithEverythingInItButNeverIntoItself()
    {
        var (vault, storage) = NewVault();
        using (vault)
        {
            await vault.CreateDirectoryAsync("photos");
            await vault.CreateDirectoryAsync("photos/2026");
            await vault.WriteAsync("photos/a.jpg", new MemoryStream([1, 2, 3]));
            await vault.WriteAsync("photos/2026/b.jpg", new MemoryStream([4, 5]));
            var read = storage.BytesRead;
            await vault.CopyAsync("photos", "archive/photos copy".Split('/')[1]);
            Assert.Equal(read, storage.BytesRead);
            Assert.Equal(2, storage.Copies);
            Assert.Equal(["2026", "a.jpg"], (await vault.ListAsync("photos copy")).Select(entry => entry.Name).Order(StringComparer.Ordinal));
            Assert.Equal(["b.jpg"], (await vault.ListAsync("photos copy/2026")).Select(entry => entry.Name));
            // A new directory id: changing the copy leaves the original as it was.
            await vault.DeleteAsync("photos copy/a.jpg");
            Assert.Contains("a.jpg", (await vault.ListAsync("photos")).Select(entry => entry.Name));
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("photos", "photos/2026/inside"));
            await Assert.ThrowsAsync<IOException>(() => vault.CopyAsync("photos", "photos"));
        }
    }

    [Fact]
    public async Task TheExplorersFileSystemCopiesAndSaysWhichFolderChanged()
    {
        var (vault, _) = NewVault();
        var fileSystem = new NativeVaultFileSystem("fs", "test", vault);
        await using (fileSystem)
        {
            await vault.WriteAsync("a.txt", new MemoryStream("x"u8.ToArray()));
            var changed = new List<string>();
            fileSystem.Changed += changed.Add;
            await fileSystem.CopyAsync("a.txt", "new/a.txt");
            Assert.Contains("new", changed);
            Assert.NotNull(await fileSystem.FindAsync("new/a.txt"));
            await Assert.ThrowsAsync<FileNotFoundException>(() => fileSystem.CopyAsync("missing.txt", "b.txt"));
        }
    }

    [Fact]
    public async Task GoogleDriveCopiesTheFileOnItsSideWithNoByteSentOrRead()
    {
        var drive = new MemoryDrive();
        drive.Add(MemoryDrive.RootId, "a.c9r", false, "encrypted"u8.ToArray(), new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
        using var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "token.txt") };
        await storage.CopyFileAsync("a.c9r", "d/XY/b.c9r");
        Assert.Equal(1, drive.Copies);
        Assert.Equal(0, drive.ContentBytesSent);
        Assert.Equal(0, drive.ContentBytesRead);
        var copy = drive.Items.Values.Single(item => item.Name == "b.c9r");
        Assert.Equal("encrypted", Encoding.UTF8.GetString(copy.Content));
        Assert.Equal(new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), copy.Modified);
        Assert.Equal("XY", drive.Items[copy.Parent!].Name);
        await Assert.ThrowsAsync<IOException>(() => storage.CopyFileAsync("a.c9r", "d/XY/b.c9r"));
    }

    [Fact]
    public void ACopyInTheSameFolderIsNamedAsWindowsExplorerNamesIt()
    {
        Loc.SetForTesting(Loc.Source);
        Assert.Equal("report - コピー.pdf", VaultExplorerWindow.CopyName(["report.pdf"], "report.pdf", isDirectory: false));
        Assert.Equal("report - コピー (2).pdf", VaultExplorerWindow.CopyName(["report.pdf", "report - コピー.pdf"], "report.pdf", isDirectory: false));
        Assert.Equal("写真 - コピー", VaultExplorerWindow.CopyName(["写真"], "写真", isDirectory: true));
        Assert.Equal(".env - コピー", VaultExplorerWindow.CopyName([".env"], ".env", isDirectory: false));
        Loc.SetForTesting("en");
        Assert.Equal("report - Copy.pdf", VaultExplorerWindow.CopyName(["report.pdf"], "report.pdf", isDirectory: false));
    }

    // ---------------------------------------------------------------- Windows Explorer under the vault's own entry

    [Fact]
    public void AFolderIsOpenedUnderTheSyncRootItIsIn()
    {
        var root = Path.Combine(_root, "CryptDrive", "保管庫");
        string? Clsid(string folder) => string.Equals(folder, root, StringComparison.OrdinalIgnoreCase) ? "{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}" : null;
        Assert.Equal(("{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}", ""), AppIcon.ShellLocation(root, Clsid));
        Assert.Equal(("{E02B2AFB-81B9-464D-A8CF-58E5AB7B2466}", @"写真\2026"), AppIcon.ShellLocation(Path.Combine(root, "写真", "2026"), Clsid));
        Assert.Null(AppIcon.ShellLocation(Path.Combine(_root, "elsewhere"), Clsid));
        Assert.Equal("", AppIcon.RelativeInside(root, root + "\\"));
        Assert.Equal(@"a\b", AppIcon.RelativeInside(root, Path.Combine(root, "a", "b")));
    }

    // ---------------------------------------------------------------- a new vault's name, the recovery key

    [Fact]
    public void ANewVaultIsCalledVaultInEachLanguageNumberedWhenTaken()
    {
        Loc.SetForTesting(Loc.Source);
        Assert.Equal("保管庫", CryptDriveWindow.DefaultVaultName([]));
        Assert.Equal("保管庫 2", CryptDriveWindow.DefaultVaultName(["保管庫"]));
        Assert.Equal("保管庫 3", CryptDriveWindow.DefaultVaultName(["保管庫", "保管庫 2", "CryptDrive"]));
        foreach (var (language, name) in new[] { ("en", "Vault"), ("de", "Tresor"), ("ko", "보관함"), ("zh-Hans", "保险库"), ("zh-Hant", "保管庫") })
        {
            Loc.SetForTesting(language);
            Assert.Equal(name, CryptDriveWindow.DefaultVaultName([]));
            Assert.Equal($"{name} 2", CryptDriveWindow.DefaultVaultName([name]));
        }
        // The new vault's default place in Google Drive stays "/My Drive/CryptDrive".
        Assert.Equal("/My Drive/CryptDrive", GoogleDriveVaults.DefaultParentPath);
        Assert.Equal("/My Drive/CryptDrive/保管庫", new DriveFolder("x", GoogleDriveVaults.DefaultParentPath).PathOf("保管庫"));
        Assert.Equal("/My Drive/保管庫", new DriveFolder("root", "/My Drive").PathOf("保管庫"));
    }

    /// <summary>
    /// The default name left as it is follows another language chosen while "新しい保管庫を作成" is open (it stayed
    /// "保管庫" on the German page: found on screen, live E2E); a name typed stays as typed.
    /// </summary>
    [Fact]
    public void AnUntouchedDefaultNameFollowsTheLanguage()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings().Save();
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                var window = new CryptDriveWindow(_ => null, () => []);
                try
                {
                    TextBox Name(StackPanel page) => All<TextBox>(page).Single(box => System.Windows.Automation.AutomationProperties.GetAutomationId(box) == "VaultName");
                    Loc.SetForTesting(Loc.Source);
                    var page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("保管庫", Name(page).Text);
                    // (a step on and back, as the steps keep what is typed)
                    Name(page).Text = "保管庫";
                    Loc.SetForTesting("de");
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("Tresor", Name(page).Text);
                    Name(page).Text = "Familienfotos";
                    Loc.SetForTesting("en");
                    page = window.BuildPageForTesting(CryptDriveWindow.Page.CreateVault, CryptDriveWindow.DefaultWidth);
                    Assert.Equal("Familienfotos", Name(page).Text);
                }
                finally
                {
                    Loc.SetForTesting(Loc.Source);
                    window.AllowClose = true;
                    window.Close();
                }
            });
        }
        finally
        {
            AppSettings.PathForTesting.Value = null;
            GoogleAccount.SignedInForTesting.Value = null;
        }
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T found) yield return found;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    [Fact]
    public void TheRecoveryKeyIsShownOnlyAfterThePasswordEvenWhileTheVaultIsUnlocked()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "rk"), "password");
        var profile = new VaultProfile { Id = "test-" + Guid.NewGuid().ToString("N")[..8], EncryptedFolder = created.Folder };
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        var expected = VaultKeys.RecoveryKey(key);
        WindowPagesTests.OnSta(() =>
        {
            var window = new CryptDriveWindow(_ => null, () => []);
            try
            {
                // Unlocked (its key in memory, as with automatic unlocking): the password is still asked first.
                NativeUnlock.UnlockWithPassword(profile, "password", remember: false);
                Assert.True(NativeUnlock.HasKeyInMemory(profile));
                var asked = 0;
                string? shown = null;
                // Canceled: nothing is shown.
                Assert.False(window.ShowRecoveryKey(profile, () => { asked++; return null; }, key => shown = key));
                Assert.Equal(1, asked);
                Assert.Null(shown);
                // A wrong password shows nothing either.
                Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => window.ShowRecoveryKey(profile, () => { asked++; return "wrong"; }, key => shown = key));
                Assert.Equal(2, asked);
                Assert.Null(shown);
                // The right one shows it.
                Assert.True(window.ShowRecoveryKey(profile, () => { asked++; return "password"; }, key => shown = key));
                Assert.Equal(3, asked);
                Assert.Equal(expected, shown);
                // Locked: the same.
                NativeUnlock.Lock(profile);
                shown = null;
                Assert.True(window.ShowRecoveryKey(profile, () => { asked++; return "password"; }, key => shown = key));
                Assert.Equal(4, asked);
                Assert.Equal(expected, shown);
            }
            finally
            {
                NativeUnlock.Forget(profile);
                window.AllowClose = true;
                window.Close();
            }
        });
        Loc.SetForTesting(Loc.Source);
        var points = Dialogs.RecoveryKeyPoints.Split('\n');
        Assert.Equal(3, points.Length);
        Assert.All(points, point => Assert.StartsWith("・", point));
        Assert.Equal("・パスワードを変更しても回復キーは変わりません。あとから「設定」でパスワードを入力すればいつでも確認できます。", points[1]);
        Assert.DoesNotContain(points, point => point.Contains("解錠していれば"));
    }
}
