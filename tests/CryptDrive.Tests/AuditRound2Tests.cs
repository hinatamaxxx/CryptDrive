using System.Diagnostics;
using CryptDrive.Crypto;
using CryptDrive.Localization;
using CryptDrive.Upload;
using CryptDrive.Windows;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// The fixes of the release audit's second round that a test of its own can hold (specs/CRYPTDRIVE-BACKEND-SPEC.md
/// chapter 15, UI spec chapter 19): settings never written over from a stand-in, the drive's root never sent, names
/// Explorer would load as resources refused, the note of the files kept in sync never in plain text, a vault moved to
/// Google Drive without what its links lead to, notifications that name no file, Windows' programs by their full path.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class AuditRound2Tests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "audit-round2", Guid.NewGuid().ToString("N"));

    public AuditRound2Tests()
    {
        Directory.CreateDirectory(_root);
        Loc.SetForTesting(Loc.Source);
    }

    public void Dispose()
    {
        AppSettings.PathForTesting.Value = null;
        LockedExplorerFolder.MarkFolderForTesting = null;
        MsixPackage.KindForTesting.Value = null;
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A junction (no privilege needed), made without a window; false when it could not be made.</summary>
    private static bool Junction(string link, string target)
    {
        using var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true
        })!;
        mklink.WaitForExit(10_000);
        return Directory.Exists(link);
    }

    // ---------------------------------------------------------------- settings.json (neon C-06, astra 19, opus L-12)

    [Fact]
    public void A_settings_file_held_by_another_process_is_never_written_over()
    {
        var path = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = path;
        var vault = new VaultProfile { Name = "仕事", EncryptedFolder = "local:x" };
        new AppSettings { Vaults = [vault] }.Save();
        Assert.Single(AppSettings.Load().Vaults);

        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Shown: the last settings read, marked as not the file's.
            var shown = AppSettings.Load();
            Assert.True(shown.Unread);
            Assert.Single(shown.Vaults);
            // Never written: neither the stand-in changed nor a change made from it.
            Assert.Throws<IOException>(() => (shown with { Theme = "Dark" }).Save());
            Assert.ThrowsAny<IOException>(() => AppSettings.Update(settings => settings with { Theme = "Dark" }));
        }
        var after = AppSettings.Load();
        Assert.False(after.Unread);
        Assert.Equal("仕事", Assert.Single(after.Vaults).Name);
        Assert.Equal("", after.Theme);
    }

    [Fact]
    public void A_settings_file_with_a_list_that_is_null_is_read_and_kept_aside()
    {
        var path = Path.Combine(_root, "settings.json");
        AppSettings.PathForTesting.Value = path;
        File.WriteAllText(path, """{"Vaults":null,"CollapsedAccounts":[null,"gdrive"],"Language":null}""");

        var read = AppSettings.Load();

        Assert.Empty(read.Vaults);
        Assert.Equal(["gdrive"], read.CollapsedAccounts);
        Assert.Equal("", read.Language);
        Assert.NotEmpty(Directory.GetFiles(_root, "settings.broken-*.json"));
    }

    [Fact]
    public void Changes_made_at_the_same_moment_are_all_kept_and_no_temporary_file_stays()
    {
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        new AppSettings().Save();
        var path = AppSettings.PathForTesting.Value;
        Parallel.For(0, 12, index =>
        {
            AppSettings.PathForTesting.Value = path;
            AppSettings.Update(settings => settings with { Vaults = [.. settings.Vaults, new VaultProfile { Name = $"v{index}", EncryptedFolder = $"local:{index}" }] });
        });
        Assert.Equal(12, AppSettings.Load().Vaults.Count);
        Assert.Empty(Directory.GetFiles(_root, "settings.*.tmp"));
    }

    // ---------------------------------------------------------------- what is sent, and what a vault may be called

    [Theory]
    [InlineData("C:\\")]
    [InlineData("C:")]
    [InlineData("c:/")]
    public void A_whole_drive_is_never_sent(string drive)
    {
        Assert.True(UploadChecks.IsDriveRoot(drive));
        Assert.Equal(Loc.T("ドライブ全体は送れません"), UploadChecks.SourceProblem([drive], [])?.Title);
    }

    [Fact]
    public void A_folder_is_not_a_drive() => Assert.False(UploadChecks.IsDriveRoot(_root));

    [Theory]
    [InlineData("@shell32.dll,-8964")]
    [InlineData(" @resource")]
    [InlineData("ms-resource:AppName")]
    [InlineData("MS-RESOURCE:x")]
    public void A_name_explorer_would_load_as_a_resource_is_refused(string name) => Assert.NotNull(VaultCatalog.NameProblem(name));

    [Theory]
    [InlineData("仕事 @ home")]
    [InlineData("resource")]
    public void A_name_with_those_words_inside_is_taken(string name) => Assert.Null(VaultCatalog.NameProblem(name));

    // ---------------------------------------------------------------- the note of the files kept in sync (run-5-neon §7.1)

    [Fact]
    public void The_note_of_the_files_kept_in_sync_is_never_on_disk_in_plain_text()
    {
        var marks = Path.Combine(_root, "marks");
        LockedExplorerFolder.MarkFolderForTesting = marks;
        var vault = Path.Combine(_root, "vault");
        Directory.CreateDirectory(Path.Combine(vault, "機密"));
        File.WriteAllText(Path.Combine(vault, "機密", "給与明細-2026.pdf"), "kept on this PC");
        LockedExplorerFolder.RecordKeptInSync(vault, "test", isInSync: _ => true,
            attributesOf: info => info is DirectoryInfo ? info.Attributes : info.Attributes | FileAttributes.ReparsePoint, vaultId: "vault-a");

        var note = Assert.Single(Directory.GetFiles(marks, "*.in-sync.txt"));
        var bytes = File.ReadAllBytes(note);
        Assert.DoesNotContain("給与明細", System.Text.Encoding.UTF8.GetString(bytes));
        Assert.Contains("機密/給与明細-2026.pdf", LockedExplorerFolder.KeptInSync(vault, "vault-a").Keys);
        // Read for another vault (or none), it says nothing: more files count as not sent, none as sent.
        Assert.Empty(LockedExplorerFolder.KeptInSync(vault, "vault-b"));
        Assert.Empty(LockedExplorerFolder.KeptInSync(vault));
    }

    [Fact]
    public void An_unprotected_plain_text_note_is_refused_and_never_trusted()
    {
        var marks = Path.Combine(_root, "marks");
        LockedExplorerFolder.MarkFolderForTesting = marks;
        var vault = Path.Combine(_root, "vault");
        Directory.CreateDirectory(vault);
        var file = new FileInfo(Path.Combine(vault, "video.mkv"));
        File.WriteAllText(file.FullName, "video");
        file.Refresh();
        LockedExplorerFolder.RecordKeptInSync(vault, "test", isInSync: _ => true,
            attributesOf: info => info is DirectoryInfo ? info.Attributes : info.Attributes | FileAttributes.ReparsePoint, vaultId: "vault-a");
        var note = Assert.Single(Directory.GetFiles(marks, "*.in-sync.txt"));
        // Overwriting the DPAPI note with plain text is rejected fail-closed (no legacy plaintext downgrade).
        File.WriteAllText(note, $"{file.Length}\t{file.LastWriteTimeUtc.Ticks}\tvideo.mkv\n");

        Assert.False(LockedExplorerFolder.TryReadKept(vault, "vault-a", out var kept));
        Assert.Empty(kept);
        Assert.False(LockedExplorerFolder.WasKeptInSync(LockedExplorerFolder.KeptInSync(vault, "vault-a"), vault, file));
    }

    // ---------------------------------------------------------------- a vault moved to Google Drive (run-5-opus 4.2, neon M-11)

    [Fact]
    public void A_vault_moved_to_google_drive_is_its_format_8_files_and_folders_only_never_what_a_link_leads_to()
    {
        var vault = Path.Combine(_root, "LocalVault");
        Directory.CreateDirectory(Path.Combine(vault, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567", "name.c9r"));
        Directory.CreateDirectory(Path.Combine(vault, "d", "EF", "EMPTYEMPTYEMPTYEMPTYEMPTYEMPTY"));
        foreach (var name in new[] { "vault.cryptomator", "masterkey.cryptomator", "masterkey.cryptomator.ABCDEF01.bkup", "notes.txt" })
            File.WriteAllText(Path.Combine(vault, name), name);
        File.WriteAllText(Path.Combine(vault, "d", "AB", "CDEFGHIJKLMNOPQRSTUVWXYZ234567", "name.c9r", "dir.c9r"), "id");
        var outside = Path.Combine(_root, "Outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "家計簿.xlsx"), "not encrypted, not the vault's");
        var linked = Junction(Path.Combine(vault, "d", "ZZ"), outside);

        var (files, empty) = TransferQueue.VaultFilesOf(vault);

        var relative = files.Select(file => Path.GetRelativePath(vault, file).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["d/AB/CDEFGHIJKLMNOPQRSTUVWXYZ234567/name.c9r/dir.c9r", "masterkey.cryptomator", "masterkey.cryptomator.ABCDEF01.bkup", "vault.cryptomator"], relative);
        Assert.Contains(empty, folder => Path.GetRelativePath(vault, folder).Replace('\\', '/') == "d/EF/EMPTYEMPTYEMPTYEMPTYEMPTYEMPTY");
        Assert.DoesNotContain(files.Concat(empty), path => path.Contains("Outside") || path.Contains("家計簿") || Path.GetFileName(path) == "ZZ");
        Assert.True(linked, "the junction of the test could not be made");
    }

    // ---------------------------------------------------------------- notifications and Windows' programs

    [Fact]
    public async Task A_notification_names_no_file()
    {
        System.Windows.Threading.Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() => { dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher; ready.Set(); System.Windows.Threading.Dispatcher.Run(); }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        try
        {
            var queue = new TransferQueue(dispatcher!);
            var job = dispatcher!.Invoke(() => queue.VaultItems(TransferKind.Move, "vault", "to", [new VaultItemStep("退職届_下書き.docx", _ => Task.CompletedTask)], _ => { }));
            // (the job's own title names it, in the transfer window; what a notification says does not: sec-opus N4)
            Assert.Contains("退職届", job.Title);
            Assert.DoesNotContain("退職届", job.NotifiedTitle);
            Assert.Equal(Loc.F("{0} を移動", Loc.T("1 個の項目")), job.NotifiedTitle);
            await job.Finished.WaitAsync(TimeSpan.FromSeconds(10));
        }
        finally { dispatcher!.InvokeShutdown(); }
    }

    [Fact]
    public void Windows_programs_are_started_by_their_full_path_with_each_argument_apart()
    {
        var explorer = SystemPrograms.Explorer("/select,", @"C:\Users\me\a b, c.txt");
        Assert.True(Path.IsPathFullyQualified(explorer.FileName));
        Assert.Equal(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), explorer.FileName, ignoreCase: true);
        Assert.False(explorer.UseShellExecute);
        Assert.Equal(["/select,", @"C:\Users\me\a b, c.txt"], explorer.ArgumentList);
        Assert.Equal("", explorer.Arguments);
        var control = SystemPrograms.ControlPanel(WindowsCredentials.WindowsCredentialsPage.Split(' '));
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "control.exe"), control.FileName, ignoreCase: true);
        Assert.Equal(["/name", "Microsoft.CredentialManager", "/page", "?SelectedVault=CredmanVault"], control.ArgumentList);
    }
}
