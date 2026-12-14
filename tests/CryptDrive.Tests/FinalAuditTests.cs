using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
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
/// The fixes of the final release audit before v1.0 (the private audit report final-master-audit-fable52.md,
/// Tier 0, Tier 1 and appendix B), each tried where it is made: the public sync and the release workflow, the license
/// and the prices shown, drives without file ids, a rename's in-sync mark, the Store's license at start, EFS left alone,
/// "両方残す" looked at again, the copies of a locked vault, the account of an earlier version's vault, a shared vault's
/// revisions, the user's special folders, a listing's reads at once, a migration whose vault is gone, settings of a later
/// version, a sign-in made by a command, and the key file's damaged forms. (The Explorer window's and the provider's
/// round trips are in <see cref="ContractVerificationTests"/>.) In the language collection: these tests release held keys
/// and build windows, never beside another test that does.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class FinalAuditTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "final-audit", Guid.NewGuid().ToString("N"));

    public FinalAuditTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static DirectoryInfo Repository()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "CryptDrive.slnx"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return folder!;
    }

    private static string RepositoryText(params string[] parts) => File.ReadAllText(Path.Combine([Repository().FullName, .. parts]));

    /// <summary>
    /// A file of the development repository only (the public sync leaves specs/, .github/ and the agent guide's source
    /// out, or puts the guide elsewhere): null when it is not there, so the public repository's own tests pass without it.
    /// </summary>
    private static string? PrivateRepositoryText(params string[] parts) =>
        File.Exists(Path.Combine([Repository().FullName, .. parts])) ? RepositoryText(parts) : null;

    private (string Folder, byte[] Key) LocalVault()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password");
        return (created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password"));
    }

    private static (Dispatcher Dispatcher, Action Stop) DispatcherThread()
    {
        Dispatcher? dispatcher = null;
        var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            dispatcher = Dispatcher.CurrentDispatcher;
            ready.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
        return (dispatcher!, () => dispatcher!.InvokeShutdown());
    }

    private static async Task<TransferJob> Finished(TransferJob job)
    {
        for (var wait = 0; job.IsActive && wait < 600; wait++) await Task.Delay(50);
        Assert.False(job.IsActive, "the transfer did not end");
        return job;
    }

    private static IEnumerable<T> All<T>(DependencyObject root) where T : DependencyObject
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            if (child is T match) yield return match;
            foreach (var inner in All<T>(child)) yield return inner;
        }
    }

    /// <summary>A vault behind a provider: what it is asked, answered from what the test says, and the files sent to it.</summary>
    private sealed class RecordingVault : IVaultBackend
    {
        public VaultIndex Index { get; } = new();
        public readonly List<string> Sent = [];
        public VaultEntry? Current;
        public byte[] CurrentContent = [];
        public Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<VaultEntry>>(Current is { } entry ? [entry] : []);
        public async Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken cancellationToken = default) => await destination.WriteAsync(CurrentContent, cancellationToken);
        // (Wave 3: the vault's version is compared by range reads of the one version opened, GPT W-05)
        public Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken cancellationToken = default)
        {
            var count = (int)Math.Max(0, Math.Min(destination.Length, CurrentContent.Length - offset));
            CurrentContent.AsMemory((int)Math.Min(offset, CurrentContent.Length), count).CopyTo(destination);
            return Task.FromResult(count);
        }
        public async Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken cancellationToken = default)
        {
            await plaintext.CopyToAsync(Stream.Null, cancellationToken);
            lock (Sent) Sent.Add(vaultPath);
        }
        public Task AddDirectoryAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string vaultPath, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken cancellationToken = default) =>
            Task.FromResult(Current is { } entry && entry.Path == vaultPath ? entry : null);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    // ================================================================= T0-1: the public repository and the license

    /// <summary>
    /// T0-1: the public sync never publishes .github (a workflow there could release the non-Store build, the full product
    /// for free): its excluded folders take .github and the release workflow, a second check stops before pushing if a
    /// workflow is in the tree, and the development repository must be clean. The release workflow runs only by hand,
    /// only in the development repository.
    /// </summary>
    [Fact]
    public void T0_1_the_public_sync_never_publishes_a_workflow_and_the_release_runs_only_by_hand()
    {
        // (the public repository has neither the sync script nor the workflow: nothing to check there)
        if (PrivateRepositoryText("specs", "tools", "Sync-PublicRepository.ps1") is not { } script) return;
        var excluded = Regex.Match(script, @"\$excludedDirs\s*=\s*'(?<pattern>[^']+)'").Groups["pattern"].Value;
        Assert.NotEmpty(excluded);
        // (PowerShell's -match: .NET's regular expressions, case aside)
        var folders = new Regex(excluded, RegexOptions.IgnoreCase);
        Assert.Matches(folders, ".github/workflows/release.yml");
        Assert.Matches(folders, ".github/dependabot.yml");
        Assert.Matches(folders, ".git/config");
        Assert.Matches(folders, "tools/Build-DemoVault.ps1");
        Assert.DoesNotMatch(folders, "src/CryptDrive/Program.cs");
        Assert.DoesNotMatch(folders, "docs/privacy.html");
        Assert.DoesNotMatch(folders, ".gitattributes");
        // The second guard, after the tree is written: no workflow, whatever the pattern says.
        Assert.Contains(@"Join-Path $work '.github\workflows'", script);
        Assert.Contains("throw '公開するツリーに .github/workflows のファイルがあります。", script);
        // Nothing uncommitted or untracked is published.
        Assert.Contains("git -C $SourceRepo -c core.longpaths=true status --porcelain", script);
        Assert.DoesNotContain("release.yml) が動き", script);
        // The exported tree itself builds and passes every test before anything is committed or pushed (Tier 0-1).
        var gate = script.IndexOf("dotnet test (Join-Path $testTree 'CryptDrive.slnx') -c Release --nologo", StringComparison.Ordinal);
        Assert.True(gate > 0);
        Assert.Contains("throw \"公開するツリーで dotnet test が失敗しました", script);
        Assert.True(gate < script.IndexOf("git -C $work -c core.longpaths=true add -A", StringComparison.Ordinal));
        Assert.True(gate < script.IndexOf("git -C $work push origin main", StringComparison.Ordinal));

        if (PrivateRepositoryText(".github", "workflows", "release.yml") is not { } workflow) return;
        Assert.Contains("workflow_dispatch:", workflow);
        Assert.DoesNotMatch(new Regex(@"^\s*push\s*:", RegexOptions.Multiline), workflow);
        Assert.DoesNotMatch(new Regex(@"^\s*tags\s*:", RegexOptions.Multiline), workflow);
        Assert.Contains("if: github.repository == 'hinatamaxxx/CryptDrive-dev'", workflow);
    }

    /// <summary>
    /// T0-1 (B-1, B-6) with the owner's self-build rule: the license covers the upfront paid official distribution (no
    /// trial or free edition); anyone may read and audit the public source and build it to use it themselves (personal or
    /// business use alike), while the executables, installers, packages and modified versions built are never handed to a
    /// third party; it keeps what the Consumer Contract Act does not let go (intent or gross negligence) and names Japanese
    /// law; the app's terms page still reads it clause by clause. The guard of T0-1 stays as it is: no built package is
    /// published (the public sync leaves `.github` out and the release workflow runs only by hand). The public setup guide
    /// keeps the Microsoft Store as the way in, names no fixed price and no installer of its own.
    /// </summary>
    [Fact]
    public void T0_1_the_license_grants_official_distribution_and_a_build_for_one_s_own_use_only()
    {
        var raw = RepositoryText("LICENSE.txt");
        var flat = Regex.Replace(raw.Replace("\r\n", "\n"), @"\s*\n\s*", "");
        var english = Regex.Replace(raw.Replace("\r\n", "\n"), @"\s*\n\s*", " ");
        // Official upfront paid purchase (no trial or free edition).
        Assert.DoesNotContain("体験版", flat);
        Assert.DoesNotContain("trial and free versions", english);
        Assert.Contains("著作権者が公式の販売窓口（Microsoft Store 等）で提供する製品版を購入した利用者", flat);
        // A build for one's own use: free, personal or business use alike.
        Assert.Contains("公開リポジトリのソースコードは、誰でも閲覧・監査できます。", flat);
        Assert.Contains("利用者自身が使用する PC の上で、ソースコードから自らビルドして使用することを許諾します（個人用途・業務用途を問いません）。", flat);
        Assert.Contains("build the Software from the source code yourself and use it on the PCs you use, for personal or business purposes alike", english);
        // What is built is never handed on.
        Assert.Contains("ビルドした実行ファイル・インストーラー・パッケージまたは改変版を、第三者へ配布・公開・共有・販売することは禁止します（第2条）。", flat);
        Assert.Contains("you may not distribute, publish, share, or sell the executables, installers, packages, or modified versions you build to any third party", english);
        // (the earlier rule, review and verification only, is gone)
        Assert.DoesNotContain("日常の利用", flat);
        Assert.DoesNotContain("セキュリティの確認・監査と動作の検証の目的に限り", flat);
        Assert.DoesNotContain("everyday use", english);
        Assert.Contains("著作権者の故意または重大な過失による損害", flat);
        Assert.Contains("本ライセンスは日本法に準拠し", flat);
        Assert.Contains("the laws of Japan", raw);

        var (_, languages) = CryptDriveWindow.ParseLicense(raw);
        var japanese = languages["日本語"];
        Assert.Equal(7, japanese.Clauses.Count);
        Assert.Equal(["公式配布版の利用（個人・法人・業務利用可）", "ソースコードの閲覧・監査と自分用のビルド"],
            japanese.Clauses[0].Items.Select(item => item.Title));
        Assert.Equal("7. 準拠法", japanese.Clauses[6].Title);
        Assert.Equal(7, languages["English"].Clauses.Count);
        Assert.Equal("Source Code Review and Building It for Your Own Use", languages["English"].Clauses[0].Items[1].Title);

        // T0-1's guard is not loosened by the self-build rule: no built package is published by the official repositories.
        // (files of the development repository only: checked where they are, never failing the public repository's tests)
        if (PrivateRepositoryText("specs", "tools", "Sync-PublicRepository.ps1") is { } script)
        {
            var excluded = Regex.Match(script, @"\$excludedDirs\s*=\s*'(?<pattern>[^']+)'").Groups["pattern"].Value;
            Assert.Matches(new Regex(excluded, RegexOptions.IgnoreCase), ".github/workflows/release.yml");
            Assert.Contains("throw '公開するツリーに .github/workflows のファイルがあります。", script);
        }
        if (PrivateRepositoryText(".github", "workflows", "release.yml") is { } workflow)
        {
            Assert.Contains("workflow_dispatch:", workflow);
            Assert.Contains("if: github.repository == 'hinatamaxxx/CryptDrive-dev'", workflow);
        }

        // The public setup guide: the Microsoft Store is the way in; a build is the user's own, never handed on; no fixed
        // price, no installer or build command of its own. (In the public repository it is AGENTS.md at the top.)
        if (PrivateRepositoryText("docs", "agent-setup-guide.md") is { } guide)
        {
            Assert.Contains("公式配布は **Microsoft Store** です。", guide);
            Assert.Contains("自分で使うためのビルドは、個人・業務を問わず自由です。", guide);
            Assert.Contains("ほかの人へ配る・共有する・販売することはできません", guide);
            Assert.DoesNotContain("手順は案内しません", guide);
            Assert.DoesNotContain("Pack-CryptDrive.ps1", guide);
            Assert.DoesNotContain("CryptDriveApp-win-Setup.exe", guide);
            Assert.DoesNotContain("dotnet build", guide);
            Assert.DoesNotMatch(new Regex(@"[¥$＄]\s?\d|\d[\d,]*\s?円"), guide);
        }
        // README and llms.txt say the same rule.
        var readme = RepositoryText("README.md");
        Assert.Contains("自分で使うためにソースコードからビルドすることは、個人・業務を問わず自由です", readme);
        Assert.DoesNotContain("日常の利用に使うこと", readme);
        Assert.Contains("build it themselves for their own use (personal or business)", RepositoryText("docs", "llms.txt"));
    }

    // ================================================================= T0-7: no fixed price

    /// <summary>
    /// T0-7 (B-5): no fixed price anywhere the app or its public pages show one (the Store shows the buyer's own, sales and
    /// other markets included). The landing page (docs/index.html) is the one exception: it may name the Japanese Store's
    /// standard reference price ("3,980"), but only together with the note that the Microsoft Store's purchase screen shows
    /// the current price (including any active limited-time launch sale).
    /// </summary>
    [Fact]
    public void T0_7_no_fixed_price_is_left_in_the_app_its_translations_or_its_public_pages()
    {
        var repository = Repository().FullName;
        var source = Path.Combine(repository, "src", "CryptDrive");
        var guidesDir = Path.Combine(repository, "docs", "guides");
        var guideFiles = Directory.Exists(guidesDir)
            ? Directory.EnumerateFiles(guidesDir, "*.html", SearchOption.TopDirectoryOnly)
            : [];
        var files = Directory.EnumerateFiles(source, "*.*", SearchOption.AllDirectories)
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) || file.EndsWith(".json", StringComparison.Ordinal))
            .Where(file => !Path.GetRelativePath(source, file).StartsWith("bin", StringComparison.Ordinal) && !Path.GetRelativePath(source, file).StartsWith("obj", StringComparison.Ordinal))
            // (docs/agent-setup-guide.md is the development repository's: the public one has it as AGENTS.md)
            .Concat(new[] { "README.md", "docs/agent-setup-guide.md", "docs/privacy.html", "docs/support.html", "docs/google-api-setup-guide.html", "docs/llms.txt" }.Select(file => Path.Combine(repository, file)).Where(File.Exists))
            .Concat(guideFiles)
            .ToList();
        Assert.True(files.Count > 50);
        foreach (var file in files)
        {
            var text = File.ReadAllText(file);
            Assert.False(
                text.Contains("3,980", StringComparison.Ordinal)
                || text.Contains("2,980", StringComparison.Ordinal)
                || text.Contains("1,980", StringComparison.Ordinal)
                || text.Contains("29.99", StringComparison.Ordinal)
                || text.Contains("22.49", StringComparison.Ordinal)
                || text.Contains("19.99", StringComparison.Ordinal),
                $"a fixed price is left in {Path.GetRelativePath(repository, file)}");
        }
        // (llms.txt compares other apps' prices: CryptDrive's own is no longer among them)
        var llms = File.ReadAllText(Path.Combine(repository, "docs", "llms.txt"));
        Assert.DoesNotContain("3,980", llms);
        Assert.DoesNotContain("2,980", llms);
        Assert.DoesNotContain("1,980", llms);
        Assert.DoesNotContain("one-time ¥", llms);

        // The landing page: forbid sale/legacy/USD prices everywhere; allow standard Japan reference "3,980" only with the Store price disclaimer.
        var landing = File.ReadAllText(Path.Combine(repository, "docs", "index.html"));
        Assert.DoesNotContain("1,980", landing);
        Assert.DoesNotContain("2,980", landing);
        Assert.DoesNotContain("29.99", landing);
        Assert.DoesNotContain("22.49", landing);
        Assert.DoesNotContain("19.99", landing);
        if (landing.Contains("3,980", StringComparison.Ordinal))
            Assert.Contains("最新の販売価格は Microsoft Store 購入画面に表示されます", landing);
    }

    // ================================================================= T0-2: drives without file ids

    /// <summary>
    /// T0-2: a file on a volume that gives no 128-bit file ids (exFAT and FAT32 USB sticks, SD cards, Samba shares: Windows
    /// refuses FileIdInfo there) is read and sent all the same, with no receipt: a cut of it is a copy. Nothing else stands
    /// in for the id. A file of NTFS still gets its receipt.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task T0_2_a_file_on_a_volume_without_file_ids_is_read_and_gets_no_receipt(bool denied)
    {
        var file = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "usb")).FullName, "photo.jpg");
        File.WriteAllText(file, "the picture's bytes");
        LocalTransferSource.IdentityForTesting.Value = _ => denied ? throw new UnauthorizedAccessException("refused (test)") : throw new IOException("FileIdInfo is not supported on this volume (test)");
        try
        {
            var source = new LocalTransferSource(file);
            await using (var stream = await source.OpenReadAsync(CancellationToken.None))
            using (var reader = new StreamReader(stream))
                Assert.Equal("the picture's bytes", await reader.ReadToEndAsync());
            Assert.Null(source.Opened);
        }
        finally { LocalTransferSource.IdentityForTesting.Value = null; }
        var ntfs = new LocalTransferSource(file);
        await using (await ntfs.OpenReadAsync(CancellationToken.None)) { }
        Assert.NotNull(ntfs.Opened);
    }

    [Theory]
    [InlineData(false, ExistingFilePolicy.Skip)]
    [InlineData(true, ExistingFilePolicy.Skip)]
    [InlineData(false, ExistingFilePolicy.Overwrite)]
    public async Task Unconfirmed_upload_never_reports_success_or_removes_the_source(bool cut, ExistingFilePolicy policy)
    {
        using var drive = new MemoryDrive { OmitChecksums = true };
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "page") };
        await using var fs = new NativeVaultFileSystem("unconfirmed", "Vault", new NativeVault(storage, RandomNumberGenerator.GetBytes(64)));
        var file = Path.Combine(_root, "original.txt");
        File.WriteAllText(file, "original");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var job = await Finished(new TransferQueue(dispatcher).Upload(fs, [new LocalTransferSource(file)], "",
                policy, conflictingNames: null, deleteSources: cut));
            Assert.Equal(TransferState.Failed, job.State);
            Assert.Equal(Loc.T("アップロード結果を確認できませんでした。元のファイルを削除せず、保存先を確認してください。"), job.Detail);
            Assert.Equal("original", File.ReadAllText(file));
        }
        finally { stop(); }
    }

    /// <summary>T0-2: a cut from such a drive leaves the file where it was, and the job says how many it kept (never silent); a cut on NTFS goes as before.</summary>
    [Fact]
    public async Task T0_2_a_cut_from_a_drive_without_file_ids_keeps_the_file_and_says_so()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-cut"), "password");
        await using var fileSystem = new NativeVaultFileSystem("vault-cut", "Vault", new NativeVault(created.Folder, VaultKeys.UnlockWithPassword(created.Folder, "password")));
        var usb = Directory.CreateDirectory(Path.Combine(_root, "usb-cut")).FullName;
        var kept = Path.Combine(usb, "from-usb.txt");
        File.WriteAllText(kept, "from a USB stick");
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            LocalTransferSource.IdentityForTesting.Value = _ => throw new IOException("no file ids (test)");
            TransferJob job;
            try { job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(kept)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true)); }
            finally { LocalTransferSource.IdentityForTesting.Value = null; }
            Assert.Equal(TransferState.Completed, job.State);
            Assert.True(File.Exists(kept), "a file whose sending could not be bound to it was taken away");
            Assert.Equal(1, job.KeptSources);
            Assert.Equal(Loc.F("暗号化してクラウドへアップロードしました。{0} 件は元の場所に残しました（送ったファイルと同じものか確かめられなかったため）。", 1), job.Detail);
            Assert.Contains(await fileSystem.ListAsync(""), item => item.Name == "from-usb.txt");

            // NTFS: the very file sent goes, and nothing is said to be kept.
            var moved = Path.Combine(usb, "from-ntfs.txt");
            File.WriteAllText(moved, "from NTFS");
            job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(moved)], "", ExistingFilePolicy.Skip, new HashSet<string>(), deleteSources: true));
            Assert.Equal(TransferState.Completed, job.State);
            Assert.False(File.Exists(moved));
            Assert.Equal(0, job.KeptSources);
        }
        finally { stop(); }
    }

    // ================================================================= T0-3: a rename's in-sync mark

    /// <summary>
    /// T0-3 (interference 1, Option B): while Windows asks for a rename, the program renaming holds the file with DELETE
    /// access. CaptureRenameTicket reads only an O(1) stamp (0 bytes hashed inside the 60s callback), sharing deleting,
    /// while Contract E receipts keep sharing reading alone and are still refused. TryMarkRenamedInSync succeeds under
    /// the new name while bytes match and rejects any edit made after the rename.
    /// </summary>
    [Fact]
    public void T0_3_the_rename_s_read_is_made_while_the_renamer_holds_the_file_and_contract_e_s_reads_are_not()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_root, "rename")).FullName;
        var path = Path.Combine(folder, "report.txt");
        File.WriteAllText(path, "the content in sync");
        var sha = Convert.ToHexString(SHA256.HashData("the content in sync"u8));
        var fileId = FileHandles.IdentityOf(path, directory: false)!.Value.ToString();
        var baseline = new SyncBaseline("v1", "o1", "r1", sha, 19, fileId);
        CloudFilesProvider.RenameTicket? ticket;
        using (var renamer = FileHandles.Open(path, FileHandles.Delete, FileShare.ReadWrite | FileShare.Delete))
        {
            ticket = CloudFilesProvider.CaptureRenameTicket(path, requireInSync: false, baseline);
            Assert.NotNull(ticket);
            Assert.Equal(sha, ticket!.KnownSha256);
            // Contract E still shares reading alone and is refused while DELETE is held.
            Assert.Null(LocalCleanup.Verified.InSync(path));
        }
        var renamed = Path.Combine(folder, "renamed.txt");
        File.Move(path, renamed);
        Assert.True(CloudFilesProvider.TryMarkRenamedInSync(renamed, ticket!, applyCfApi: false));
        // Written to after the rename: rejected.
        File.WriteAllText(renamed, "edited after the rename");
        Assert.False(CloudFilesProvider.TryMarkRenamedInSync(renamed, ticket!, applyCfApi: false));
    }

    /// <summary>
    /// T0-3: a file of Explorer's folder whose data is not on this PC (cloud only) is never sent, whatever way it reached
    /// the upload (a watcher event, a rename whose mark was not put back): no PutFileAsync, no failure to try every minute.
    /// A file with its data is sent as before.
    /// </summary>
    [Fact]
    public async Task T0_3_a_placeholder_without_data_here_is_never_sent()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-nodata")).FullName;
        var vault = new RecordingVault();
        using var provider = new CloudFilesProvider(root, vault) { VaultId = "vault-nodata", BaselineFile = Path.Combine(_root, "nodata.baseline") };
        var cloudOnly = Path.Combine(root, "cloud-only.bin");
        File.WriteAllBytes(cloudOnly, new byte[16]);
        File.SetAttributes(cloudOnly, FileAttributes.Offline);
        Assert.True(CloudFilesProvider.HoldsNoDataHere(cloudOnly));
        await provider.UploadWhenReadyAsync(cloudOnly);
        Assert.Empty(vault.Sent);
        // (nothing left to try again every minute, nothing keeping the vault "busy")
        for (var wait = 0; provider.IsTransferring && wait < 40; wait++) await Task.Delay(25);
        Assert.False(provider.IsTransferring);

        var here = Path.Combine(root, "made-here.txt");
        File.WriteAllText(here, "made on this PC");
        await provider.UploadWhenReadyAsync(here);
        Assert.Equal(["made-here.txt"], vault.Sent);
        File.SetAttributes(cloudOnly, FileAttributes.Normal);
    }

    // ================================================================= T0-6: EFS left alone

    // ================================================================= T1-2: names taken meanwhile

    /// <summary>
    /// T1-2: "両方残す" for a name that was free when the user was asked, taken by another PC before the file was written:
    /// looked at again right before writing, the file gets a name of its own, and the other PC's file stays as it was.
    /// </summary>
    [Fact]
    public async Task T1_2_keep_both_looks_again_right_before_writing()
    {
        var created = CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-keep-both"), "password");
        var key = VaultKeys.UnlockWithPassword(created.Folder, "password");
        await using var fileSystem = new NativeVaultFileSystem("vault-keep", "Vault", new NativeVault(created.Folder, key.ToArray()));
        var local = Path.Combine(Directory.CreateDirectory(Path.Combine(_root, "keep-both")).FullName, "report.txt");
        File.WriteAllText(local, "this PC's report");
        // (asked when nothing had the name: no conflict then; another PC puts its own report there before the write)
        using (var other = new NativeVault(created.Folder, key.ToArray())) await other.WriteAsync("report.txt", new MemoryStream("the other PC's report"u8.ToArray()));
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var job = await Finished(queue.Upload(fileSystem, [new LocalTransferSource(local)], "", ExistingFilePolicy.KeepBoth, new HashSet<string>(), deleteSources: false));
            Assert.Equal(TransferState.Completed, job.State);
            var names = (await fileSystem.ListAsync("")).Select(item => item.Name).Order().ToList();
            Assert.Equal(["report (2).txt", "report.txt"], names);
            Assert.Equal("the other PC's report", await Text(fileSystem, "report.txt"));
            Assert.Equal("this PC's report", await Text(fileSystem, "report (2).txt"));
            // (the history names the file under the name it got)
            Assert.Equal(new[] { ("report (2).txt", false) }, job.MadeItems.ToArray());
        }
        finally { stop(); }
    }

    private static async Task<string> Text(IVaultFileSystem fileSystem, string path)
    {
        await using var stream = await fileSystem.OpenReadAsync(path);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync();
    }

    /// <summary>
    /// T1-2: a new file in Explorer's folder whose name the vault has by now (another PC put it there, not yet listed
    /// here) is never sent over it: the vault is asked, the contents differ, and this PC's file goes under a name of its
    /// own. Before, a name this PC did not know was sent without asking, and replaced the other PC's file.
    /// </summary>
    [Fact]
    public async Task T1_2_a_new_file_in_explorer_s_folder_never_replaces_the_vault_s_file_of_its_name()
    {
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-new")).FullName;
        var vault = new RecordingVault
        {
            Current = new VaultEntry("plan.txt", false, 22, DateTimeOffset.UtcNow, "r1", "o1"),
            CurrentContent = "the other PC's plan.txt"u8.ToArray()
        };
        using var provider = new CloudFilesProvider(root, vault) { VaultId = "vault-new", BaselineFile = Path.Combine(_root, "new.baseline") };
        var path = Path.Combine(root, "plan.txt");
        File.WriteAllText(path, "this PC's plan");
        await provider.UploadWhenReadyAsync(path);
        Assert.DoesNotContain("plan.txt", vault.Sent);
        var copy = Assert.Single(vault.Sent);
        Assert.StartsWith("plan (", copy, StringComparison.Ordinal);
        Assert.EndsWith(").txt", copy, StringComparison.Ordinal);
        Assert.Equal("this PC's plan", File.ReadAllText(path));
    }

    // ================================================================= T1-5: one vault's copies

    /// <summary>T1-5: locking one vault deletes the read-only copies opened from that vault only; another vault's, still open in a program perhaps, stay.</summary>
    [Fact]
    public void T1_5_locking_one_vault_keeps_the_copies_opened_from_another()
    {
        var (folderA, keyA) = LocalVault();
        var (folderB, keyB) = LocalVault();
        var a = new VaultProfile { Name = "A", EncryptedFolder = folderA };
        var b = new VaultProfile { Name = "B", EncryptedFolder = folderB };
        var window = "test-window-" + Guid.NewGuid().ToString("N");
        var copyA = Path.Combine(Directory.CreateDirectory(Path.Combine(OpenedFiles.Folder, window, a.Id)).FullName, "a.txt");
        var copyB = Path.Combine(Directory.CreateDirectory(Path.Combine(OpenedFiles.Folder, window, b.Id)).FullName, "b.txt");
        File.WriteAllText(copyA, "opened from A");
        File.WriteAllText(copyB, "opened from B");
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-copies.json");
                new AppSettings { Vaults = [a, b] }.Save();
                GoogleAccount.SignedInForTesting.Value = "someone@example.com";
                var shown = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
                try
                {
                    NativeUnlock.Unlock(a, keyA, remember: false);
                    NativeUnlock.Unlock(b, keyB, remember: false);
                    NativeUnlock.Lock(a);
                    for (var wait = 0; File.Exists(copyA) && wait < 100; wait++) Thread.Sleep(50);
                    Assert.False(File.Exists(copyA));
                    Assert.True(File.Exists(copyB), "locking A deleted what was opened from B");
                }
                finally
                {
                    shown.Close();
                    NativeUnlock.Lock(b);
                }
            });
        }
        finally { OpenedFiles.CleanUp(window); }
    }

    // ================================================================= T1-8: the account of an earlier version's vault

    /// <summary>
    /// T1-8 (interference 11): a vault of an earlier version (no account recorded), opened here only by the key this PC
    /// remembers, was not reached with the account signed in now (nothing was asked of Google): it is not recorded as
    /// that account's. Once its Explorer folder is connected (vault.cryptomator read with this sign-in), it is.
    /// </summary>
    [Fact]
    public void T1_8_only_a_vault_reached_with_the_account_signed_in_gets_its_address()
    {
        var (folder, key) = LocalVault();
        var location = VaultStorage.GoogleDrivePrefix + "final-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = "Earlier", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/Earlier", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Earlier") };
        VaultKeys.Remember(vault.Id, key);
        var root = Directory.CreateDirectory(Path.Combine(_root, "provider-account")).FullName;
        using var provider = new CloudFilesProvider(root, new RecordingVault());
        try
        {
            WindowPagesTests.OnSta(() =>
            {
                AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-account.json");
                new AppSettings { Vaults = [vault] }.Save();
                GoogleAccount.SignedInForTesting.Value = "second@example.com";
                // (what the old rule took for "opened with this account": the remembered key alone)
                Assert.True(NativeUnlock.IsUnlocked(vault));
                var window = new CryptDriveWindow(id => id == vault.Id ? provider : null, () => [provider]) { AllowClose = true };
                try
                {
                    window.BackfillAccountEmails();
                    Assert.Equal("", AppSettings.Load().Vaults.Single().AccountEmail);
                    provider.Connected = true;
                    window.BackfillAccountEmails();
                    Assert.Equal("second@example.com", AppSettings.Load().Vaults.Single().AccountEmail);
                }
                finally
                {
                    provider.Connected = false;
                    window.Close();
                }
            });
        }
        finally
        {
            NativeUnlock.Lock(vault, forgetRemembered: true);
            NativeUnlock.ForgetSessionForTesting(vault);
        }
    }

    // ================================================================= T1-9: a shared vault's revisions

    /// <summary>
    /// T1-9: Drive refuses a viewer reading a file's revision (403, no limit): the opening reads the file without it, in
    /// one answer checked against its checksum (contract C still holds), and never takes the refusal for a change of the
    /// file (read again and refused again).
    /// </summary>
    [Fact]
    public async Task T1_9_a_file_whose_revision_drive_refuses_is_read_without_it()
    {
        var drive = new MemoryDrive();
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("shared with a viewer. ", 200)));
        drive.Add(MemoryDrive.RootId, "a.c9r", false, content);
        var refused = 0;
        drive.Intercept = (request, _, _) =>
        {
            if (request.RequestUri?.AbsolutePath.Contains("/revisions/", StringComparison.Ordinal) != true) return null;
            Interlocked.Increment(ref refused);
            return new HttpResponseMessage(HttpStatusCode.Forbidden)
            {
                Content = new StringContent("""{"error":{"code":403,"message":"The user does not have sufficient permissions for this file.","errors":[{"reason":"insufficientFilePermissions"}]}}""", Encoding.UTF8, "application/json")
            };
        };
        var storage = new DriveVaultStorage(drive.Api(), MemoryDrive.RootId) { PageTokenFile = Path.Combine(_root, "page-token.txt") };
        var session = await storage.OpenReadSessionAsync("a.c9r", null, CancellationToken.None);
        try
        {
            var read = new byte[content.Length];
            var first = await session.ReadAtAsync(0, read.AsMemory(0, 100), CancellationToken.None);
            var rest = await session.ReadAtAsync(100, read.AsMemory(100), CancellationToken.None);
            Assert.Equal(content.Length, first + rest);
            Assert.Equal(content, read);
            Assert.Equal(1, refused);
        }
        finally { await session.DisposeAsync(); }
        Assert.True(DriveVaultStorage.RefusesRevision(new DriveApiException("forbidden", HttpStatusCode.Forbidden, "insufficientFilePermissions")));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveApiException("limit", HttpStatusCode.Forbidden, "rateLimitExceeded")));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveLimitException("limit", TimeSpan.FromSeconds(1))));
        Assert.False(DriveVaultStorage.RefusesRevision(new DriveApiException("gone", HttpStatusCode.NotFound, "notFound")));
    }

    // ================================================================= T1-10: the user's special folders

    /// <summary>T1-10: a cut of a folder Windows keeps for the user (or of one that holds such a folder) is refused; a copy of it, and a cut of what is inside it, are not.</summary>
    [Fact]
    public void T1_10_moving_a_special_folder_is_refused_and_copying_it_is_not()
    {
        var profile = Directory.CreateDirectory(Path.Combine(_root, "Users", "someone")).FullName;
        var desktop = Directory.CreateDirectory(Path.Combine(profile, "Desktop")).FullName;
        var inside = Directory.CreateDirectory(Path.Combine(desktop, "project")).FullName;
        var file = Path.Combine(desktop, "note.txt");
        File.WriteAllText(file, "a note");
        UploadChecks.SpecialFoldersForTesting.Value = [desktop, Path.Combine(profile, "Documents")];
        try
        {
            Assert.NotNull(UploadChecks.MoveProblem([desktop]));
            Assert.NotNull(UploadChecks.MoveProblem([desktop + "\\"]));
            Assert.NotNull(UploadChecks.MoveProblem([profile]));
            Assert.NotNull(UploadChecks.MoveProblem([Path.Combine(_root, "Users")]));
            Assert.Equal(Loc.T("Windows の特別なフォルダーは移動できません"), UploadChecks.MoveProblem([file, desktop])!.Value.Title);
            Assert.Null(UploadChecks.MoveProblem([inside]));
            Assert.Null(UploadChecks.MoveProblem([file]));
            // A copy of it is sent as before.
            Assert.Null(UploadChecks.SourceProblem([desktop], []));
        }
        finally { UploadChecks.SpecialFoldersForTesting.Value = null; }
        // This PC's own: its desktop and its user folder are among them.
        var special = UploadChecks.SpecialFolders();
        Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Desktop, Environment.SpecialFolderOption.DoNotVerify), special);
        Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile, Environment.SpecialFolderOption.DoNotVerify), special);
        Assert.True(special.Count >= 6, $"{special.Count} special folders");
    }

    // ================================================================= T1-11: a listing's reads at once

    /// <summary>T1-11: a listing reads its entries side by side, never more than 16 at once (long names each need small reads of their own).</summary>
    [Fact]
    public async Task T1_11_a_listing_reads_at_most_16_entries_at_once()
    {
        var (folder, key) = LocalVault();
        using var vault = new NativeVault(folder, key);
        for (var index = 0; index < 48; index++) await vault.WriteAsync($"file-{index:00}.txt", new MemoryStream([(byte)index]));
        using var fresh = new NativeVault(folder, VaultKeys.UnlockWithPassword(folder, "password"));
        var (now, most) = (0, 0);
        fresh.DuringEntryReadForTesting = async () =>
        {
            var running = Interlocked.Increment(ref now);
            for (var seen = Volatile.Read(ref most); running > seen && Interlocked.CompareExchange(ref most, running, seen) != seen; seen = Volatile.Read(ref most)) { }
            await Task.Delay(20);
            Interlocked.Decrement(ref now);
        };
        Assert.Equal(48, (await fresh.ListAsync("")).Count);
        Assert.InRange(most, 2, NativeVault.MaxEntryReads);
    }

    // ================================================================= T1-12: a migration whose vault is gone

    /// <summary>T1-12: moving a vault of this PC to Google Drive fails when the vault is not there when it runs (an external drive taken out): nothing is made in Drive, and nothing is added.</summary>
    [Fact]
    public async Task T1_12_a_migration_whose_vault_is_gone_fails_and_adds_nothing()
    {
        var (folder, _) = LocalVault();
        Assert.True(TransferQueue.IsVaultFolder(folder));
        var missing = Path.Combine(_root, "unplugged", "Vault");
        Assert.False(TransferQueue.IsVaultFolder(missing));
        var partial = Directory.CreateDirectory(Path.Combine(_root, "partial")).FullName;
        File.Copy(Path.Combine(folder, "vault.cryptomator"), Path.Combine(partial, "vault.cryptomator"));
        Assert.False(TransferQueue.IsVaultFolder(partial));
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var queue = new TransferQueue(dispatcher);
            var arrived = false;
            // (案A: the account the move goes to is given when it is asked for; nothing reaches it here)
            var account = new GoogleAccountRegistry(null, null).AddForTesting("someone@example.com");
            var job = await Finished(queue.CopyVaultToDrive(missing, "Unplugged", account, _ => arrived = true));
            Assert.Equal(TransferState.Failed, job.State);
            Assert.Contains(missing, job.Detail);
            Assert.False(arrived);
        }
        finally { stop(); }
    }

    // ================================================================= T1-13: a later version's settings

    /// <summary>
    /// T1-13 (interference 4): a location in a cloud a later version added is kept whole ("webdav:https://h:8443/v" is never
    /// split at its ':' nor taken for a folder here), never opened, unlocked or bridged (a key remembered for it is not
    /// even read), and its row says a newer CryptDrive is needed; the locations of this version read as before.
    /// </summary>
    [Fact]
    public void T1_13_a_later_version_s_cloud_is_kept_as_it_is_and_never_opened()
    {
        GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        foreach (var location in new[] { "onedrive:abc", "webdav:https://h:8443/v", "dropbox:id:xxxx", "s3:bucket/vault" })
        {
            var parsed = VaultLocation.Parse(location);
            Assert.True(parsed.IsUnsupported, location);
            Assert.False(parsed.IsLocal);
            Assert.Null(parsed.Account);
            Assert.Equal(location, parsed.ToString());
            Assert.True(VaultStorage.IsUnsupportedCloud(location));
            Assert.False(VaultStorage.IsGoogleDrive(location));
            Assert.Throws<NotSupportedException>(() => VaultStorage.Open(location));
            var vault = new VaultProfile { Name = "Later", EncryptedFolder = location, ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Later") };
            VaultKeys.Remember(vault.Id, RandomNumberGenerator.GetBytes(64));
            try
            {
                Assert.Null(NativeUnlock.Key(vault));
                Assert.False(NativeUnlock.IsUnlocked(vault));
                Assert.False(NativeUnlock.IsNative(vault));
                Assert.False(TrayApplication.WantsBridge(vault));
            }
            finally { VaultKeys.Forget(vault.Id); }
        }
        foreach (var location in new[] { @"C:\vault", "C:", @"\\server\share\v", @"\\?\C:\x", "Webdav:x", "my vault:x", "local" })
        {
            var parsed = VaultLocation.Parse(location);
            Assert.True(parsed.IsLocal, location);
            Assert.False(parsed.IsUnsupported);
            Assert.Equal(location, parsed.ToString());
        }
        Assert.Equal(new VaultLocation("googledrive", null, "1AbC_x-9"), VaultLocation.Parse("googledrive:1AbC_x-9"));
        Assert.Equal(new VaultLocation("googledrive", "work@example.com", "1AbC"), VaultLocation.Parse("googledrive:work@example.com:1AbC"));
        // The vaults' page is drawn with it (no exception), and says what it needs.
        WindowPagesTests.OnSta(() =>
        {
            AppSettings.PathForTesting.Value = Path.Combine(_root, "settings-later-page.json");
            GoogleAccount.SignedInForTesting.Value = "someone@example.com";
            new AppSettings { Vaults = [new VaultProfile { Name = "Later", EncryptedFolder = "webdav:https://h:8443/v", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "Later") }] }.Save();
            var window = new CryptDriveWindow(_ => null, () => []) { AllowClose = true };
            try
            {
                var texts = All<TextBlock>(window.BuildPageForTesting(CryptDriveWindow.Page.Vaults, CryptDriveWindow.DefaultWidth)).Select(block => block.Text).ToList();
                Assert.Contains(CryptDriveWindow.NewerVersionNeeded, texts);
            }
            finally { window.Close(); }
        });
    }

    /// <summary>
    /// T1-13 (interference 9): what a later version wrote in settings.json that this one does not know is kept and written
    /// back with a change made here (at the top and in a vault), its location too; reading the file again gives equal
    /// vaults (the bridges are not started again). A later version's file is not tidied up and written back on its own.
    /// </summary>
    [Fact]
    public void T1_13_settings_keep_what_a_later_version_wrote()
    {
        var path = Path.Combine(_root, "settings-later.json");
        AppSettings.PathForTesting.Value = path;
        try
        {
            File.WriteAllText(path, """
                {
                  "SchemaVersion": 1,
                  "Language": "",
                  "FutureThing": { "kept": [1, 2, 3] },
                  "Vaults": [
                    { "Id": "abc123def456", "Name": "Later", "EncryptedFolder": "webdav:https://h:8443/v", "ExplorerSync": true, "SyncFolder": "C:\\Users\\someone\\CryptDrive\\Later", "Cloud2": { "region": "eu" } }
                  ]
                }
                """);
            Assert.Equal(AppSettings.Load().Vaults.Single(), AppSettings.Load().Vaults.Single());
            AppSettings.Update(settings => settings with { Language = "en" });
            var written = JsonNode.Parse(File.ReadAllText(path))!;
            Assert.Equal("en", (string?)written["Language"]);
            Assert.Equal("[1,2,3]", written["FutureThing"]!["kept"]!.ToJsonString());
            Assert.Equal("eu", (string?)written["Vaults"]![0]!["Cloud2"]!["region"]);
            Assert.Equal("webdav:https://h:8443/v", (string?)written["Vaults"]![0]!["EncryptedFolder"]);
            Assert.Equal(1, (int?)written["SchemaVersion"]);

            // A file of a later version, which this version would tidy up (a vault of Google Drive not shown in Explorer):
            // read as far as it is understood, never written back on its own. This version's file is, as before.
            const string Later = """{ "SchemaVersion": 2, "Vaults": [ { "Id": "fed321cba654", "Name": "Drive", "EncryptedFolder": "googledrive:abc", "ExplorerSync": false } ] }""";
            File.WriteAllText(path, Later);
            Assert.True(AppSettings.Load().Vaults.Single().ExplorerSync);
            Assert.Equal(Later, File.ReadAllText(path));
            File.WriteAllText(path, Later.Replace("\"SchemaVersion\": 2", "\"SchemaVersion\": 1", StringComparison.Ordinal));
            AppSettings.Load();
            Assert.True((bool?)JsonNode.Parse(File.ReadAllText(path))!["Vaults"]![0]!["ExplorerSync"]);
        }
        finally { AppSettings.PathForTesting.Value = null; }
    }

    // ================================================================= T1-14: a sign-in made by a command

    /// <summary>
    /// T1-14 (案A): "sign-in" run by an AI agent's setup writes an account's record and asks the running CryptDrive to
    /// "reload": read again, the account is taken (signed in, its address), a change is raised; read again unchanged,
    /// nothing happens; signed in again (another token), the same account goes on; its record gone (signed out
    /// elsewhere), that account goes too, and only it.
    /// </summary>
    [Fact]
    public async Task T1_14_a_sign_in_made_by_another_process_is_taken_on_reload()
    {
        var folder = Path.Combine(_root, "google-accounts");
        var client = Path.Combine(_root, "google-client.json");
        GoogleAuth.ClientFileForTesting.Value = client;
        File.WriteAllText(client, """{"installed":{"client_id":"client-1","client_secret":"s","project_id":"p"}}""");
        var running = new GoogleAccountRegistry(folder, null);
        var command = new GoogleAccountRegistry(folder, null) { DriveCheckForTesting = (_, _) => Task.CompletedTask };
        var raised = 0;
        Action<GoogleAccountChange> changed = _ => Interlocked.Increment(ref raised);
        GoogleAccounts.Changed += changed;
        try
        {
            Assert.Empty(running.Sessions);
            var signedIn = await command.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("agent@example.com", "sub-agent", "client-1", "access", "refresh-token-1", 3600), CancellationToken.None);
            Assert.Equal(GoogleSignInOutcome.Added, signedIn.Outcome);
            Assert.True(running.Reload());
            Assert.Equal("agent@example.com", Assert.Single(running.ActiveSessions).Email);
            Assert.True(raised >= 1);
            Assert.False(running.Reload());
            // Signed in again with the same account (another token): taken, the account is the same.
            var again = await command.CommitSignInAsync(new GoogleSignInRequest(), new GoogleSignInCandidate("agent@example.com", "sub-agent", "client-1", "access-2", "refresh-token-2", 3600), CancellationToken.None);
            Assert.Equal(GoogleSignInOutcome.AlreadySignedIn, again.Outcome);
            Assert.True(running.Reload());
            Assert.Equal(signedIn.Session.Key, Assert.Single(running.ActiveSessions).Key);
            // Signed out elsewhere: the account goes.
            command.BeginSignOut(again.Session);
            command.CompleteSignOut(again.Session);
            Assert.True(running.Reload());
            Assert.Empty(running.Sessions);
        }
        finally
        {
            GoogleAccounts.Changed -= changed;
            GoogleAuth.ClientFileForTesting.Value = null;
        }
    }

    // ================================================================= appendix B: Crypto

    /// <summary>
    /// Appendix B #1: a key file that is not one (a part missing, a part of another kind, not JSON, not Base64, scrypt's N
    /// not a power of two) is a CryptographicException, which every caller tells apart (the vault's own file is read again);
    /// a wrong password is still one, and the right one still opens it.
    /// </summary>
    [Fact]
    public void AppendixB_a_damaged_key_file_is_a_cryptographic_error()
    {
        var (enc, mac) = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        var good = CryptomatorVaultCreator.MasterkeyFile("password", enc, mac, RandomNumberGenerator.GetBytes(8), cost: 1024);
        var (openedEnc, openedMac) = CryptomatorVaultCreator.Unlock(good, "password");
        Assert.Equal(enc, openedEnc);
        Assert.Equal(mac, openedMac);
        var wrong = Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.Unlock(good, "not the password"));
        Assert.Equal(Loc.T("パスワードが違います。"), wrong.Message);

        string Changed(Action<JsonObject> change)
        {
            var json = JsonNode.Parse(good)!.AsObject();
            change(json);
            return json.ToJsonString();
        }
        foreach (var damaged in new[]
        {
            Changed(json => json.Remove("scryptSalt")),
            Changed(json => json.Remove("primaryMasterKey")),
            Changed(json => json["scryptCostParam"] = "many"),
            Changed(json => json["hmacMasterKey"] = 5),
            Changed(json => json["primaryMasterKey"] = "not base64 !"),
            Changed(json => json["scryptCostParam"] = 3000),
            "[1, 2, 3]",
            "not json at all"
        })
            Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.Unlock(damaged, "password"));
    }

    /// <summary>
    /// Appendix B #2–7: the key's wrapping and unwrapping (RFC 3394's own test vector), the format made of the two halves
    /// and of the whole, and vault.cryptomator's signature are as they were, with their working copies wiped.
    /// </summary>
    [Fact]
    public void AppendixB_keys_wrap_unwrap_and_sign_as_before()
    {
        var kek = Convert.FromHexString("000102030405060708090A0B0C0D0E0F101112131415161718191A1B1C1D1E1F");
        var key = Convert.FromHexString("00112233445566778899AABBCCDDEEFF000102030405060708090A0B0C0D0E0F");
        var wrapped = CryptomatorVaultCreator.AesKeyWrap(kek, key);
        Assert.Equal("28C9F404C4B810F4CBCCB35CFB87F8263F5786E2D80ED326CBC7F0E71A99F43BFB988B9B7A02DD21", Convert.ToHexString(wrapped));
        Assert.Equal(key, CryptomatorVaultCreator.AesKeyUnwrap(kek, wrapped));
        var otherKek = kek.ToArray();
        otherKek[0] ^= 1;
        Assert.Throws<CryptographicException>(() => CryptomatorVaultCreator.AesKeyUnwrap(otherKek, wrapped));

        var (enc, mac) = (RandomNumberGenerator.GetBytes(32), RandomNumberGenerator.GetBytes(32));
        using (var halves = new CryptomatorFormat(enc, mac))
        using (var whole = new CryptomatorFormat([.. enc, .. mac]))
            Assert.Equal(whole.DirectoryPath("some-id"), halves.DirectoryPath("some-id"));
        Assert.Throws<ArgumentException>(() => new CryptomatorFormat(enc, mac[..16]));
        var config = CryptomatorVaultCreator.VaultConfig(enc, mac, "vault-id");
        Assert.True(CryptomatorVaultCreator.VerifyVaultConfig(config, [.. enc, .. mac]));
        // (the caller's keys are not wiped by signing with them)
        Assert.Contains(enc, value => value != 0);
    }
}
