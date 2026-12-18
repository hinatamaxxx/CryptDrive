#pragma warning disable WPF0001 // (WPF's Windows 11 theme, as the app uses it, is marked experimental)
using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Text;
using System.Windows.Threading;
using CryptDrive.Crypto;
using CryptDrive.Explorer;
using CryptDrive.Google;
using CryptDrive.Upload;
using CryptDrive.Vault;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// Fable 5.2 の協調監査（2026-12-03）で書いた再現テストとステートフル検証。各テストは「あるべき挙動」を表明する。
/// <c>Trait("Fable52", "Repro")</c> のものは監査時点のコミット a5736cd で失敗し（＝不具合の証明）、修正後に合格する。
/// <c>Trait("Fable52", "Guard")</c> のものは現行でも合格する回帰ガード（モデルベース検証・障害注入に耐える経路）。
/// 本文の番号（F52-xx）は collab-audit-fable52.md の項目番号。
/// </summary>
public sealed class Fable52SimTests
{
    private static byte[] Bytes(int seed, int size)
    {
        var bytes = new byte[size];
        new Random(seed).NextBytes(bytes);
        return bytes;
    }

    private static Task Put(IVaultFileSystem fs, string path, byte[] bytes, int minute = 1) =>
        fs.WriteAsync(path, new BytesSource(VaultStorage.Name(path), bytes, SimWorld.Epoch.AddMinutes(minute)));

    private static async Task<byte[]> ReadAll(IVaultFileSystem fs, string path)
    {
        await using var stream = await fs.OpenReadAsync(path);
        var all = new MemoryStream();
        await stream.CopyToAsync(all);
        return all.ToArray();
    }

    /// <summary>A search as the explorer's, asked again once the vault was looked at behind the first answer.</summary>
    private static async Task<List<string>> Search(SimWorld.Actor actor, string query)
    {
        await actor.Fs.SearchAsync("", query);
        await actor.Vault.SearchIndexIdleForTesting();
        return (await actor.Fs.SearchAsync("", query)).Select(item => item.Path).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>From the first request of <paramref name="kind"/> on, Google does what is asked once more, but its answer is lost and the connection stays away.</summary>
    private static void LoseAnswerThenStayAway(SimDrive drive, string kind)
    {
        var away = false;
        drive.Fault = request =>
        {
            if (away) return SimFault.DropBefore;
            if (request.Kind != kind) return SimFault.None;
            away = true;
            return SimFault.DropAfter;
        };
    }

    private static bool IsFailure(Exception? error) => error is IOException or HttpRequestException or TaskCanceledException;

    // ================================================================= F52-01: the search index after a folder was renamed

    /// <summary>
    /// F52-01a。検索を一度使った後、フォルダーの中身を変えてからそのフォルダーを改名し、改名後のフォルダーに新しい
    /// サブフォルダーを作ってもう一度検索すると、その中身が「旧名のパス」と「新名のパス」の両方で出る（幽霊の重複）。
    /// 窓 1 枚・端末 1 台、通信障害なしで起きる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01a_A_search_after_a_folder_was_renamed_finds_each_file_once_where_it_is_now()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "Projects/readme.txt", Bytes(1, 100));
        Assert.Equal(["Projects/readme.txt"], await Search(window, "readme"));
        await Put(window.Fs, "Projects/notes.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("Projects", "Archive");
        await Put(window.Fs, "Archive/2026/plan.txt", Bytes(3, 10));
        Assert.Equal(["Archive/2026/plan.txt"], await Search(window, "plan"));
    }

    /// <summary>
    /// F52-01b。上の検索は幽霊パスを保管庫のディレクトリ ID 表にも書き戻す。その後、旧名で新しいフォルダーを作って
    /// 同じサブフォルダー名へ保存すると、ファイルは改名後の（別の）フォルダーへ入り、指定した場所には無い。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01b_After_a_rename_and_a_search_a_new_folder_of_the_old_name_gets_its_own_files()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "2026/invoices/january.pdf", Bytes(1, 100));
        await Search(window, "january");
        await Put(window.Fs, "2026/readme.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("2026", "2026-archive");
        await Search(window, "january");

        // The new year's folder, made with the old name, and a file saved into its "invoices".
        await window.Fs.CreateFolderAsync("2026");
        var february = Bytes(3, 200);
        await Put(window.Fs, "2026/invoices/february.pdf", february);

        var (dirs, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.DoesNotContain("2026-archive/invoices/february.pdf", files.Keys);
        Assert.True(files.TryGetValue("2026/invoices/february.pdf", out var saved), "the file is not in the folder it was saved into");
        Assert.Equal(february, saved);
        Assert.Contains("2026/invoices", dirs);
    }

    /// <summary>F52-01c。幽霊の検索結果（旧名のパス）を「重複」と見て削除すると、唯一の実体が消える。</summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01c_Deleting_a_path_that_no_longer_exists_never_deletes_the_file_under_its_new_name()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(1, 100);
        await Put(window.Fs, "Projects/sub/f.txt", content);
        await Search(window, "f.txt");
        await Put(window.Fs, "Projects/new.txt", Bytes(2, 10));
        await window.Fs.MoveAsync("Projects", "Archive");
        await Search(window, "f.txt");

        // "Projects/sub/f.txt" is no path of the vault any more: deleting it must be refused, and must delete nothing.
        var error = await Record.ExceptionAsync(() => window.Fs.DeleteAsync("Projects/sub/f.txt"));
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.ContainsKey("Archive/sub/f.txt"), "deleting the stale path deleted the file under its new name");
        Assert.IsAssignableFrom<IOException>(error);
    }

    /// <summary>F52-01 の機械的な発見元：モデルベース検証がこれらのシードで食い違う（縮小後 6～8 手）。</summary>
    [Theory, Trait("Fable52", "Repro")]
    [InlineData(36)]
    [InlineData(67)]
    [InlineData(94)]
    public Task F52_01_Model_runs_that_found_the_ghost_paths(int seed) => RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 70), seed);

    // ================================================================= F52-02: an answer lost on the way back

    /// <summary>
    /// F52-02a。削除（ごみ箱へ移動）の要求は Google に届いたが応答が失われ、再試行も尽きて「削除できませんでした」になる。
    /// 記憶上はそのファイルがまだ在ることになっているので、同じ名前で次に保存した内容は、ごみ箱の中のファイルへ書き込まれる
    /// （成功と表示され、保管庫のどこにも現れない）。保存するのは Windows エクスプローラー連携・ミラー・転送のいずれか
    /// （同じ記憶を共有する別の NativeVault）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02a_A_file_saved_after_a_delete_whose_answer_was_lost_is_in_the_vault_not_in_the_trash()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        await Put(window.Fs, "report.txt", Bytes(1, 1000));

        LoseAnswerThenStayAway(world.Drive!, "patch");
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.DeleteAsync("report.txt"))));
        world.Drive!.Fault = null;

        var bridge = world.AddActor("bridge", pc);
        var saved = Bytes(2, 500);
        await Put(bridge.Fs, "report.txt", saved, minute: 5);

        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("report.txt", out var found), "the save was reported as done, but the file is nowhere in the vault (it was written into a file in Drive's trash)");
        Assert.Equal(saved, found);
    }

    /// <summary>
    /// F52-02b。改名の応答が失われた後、旧名へ保存すると、改名後の（別名になった）ファイルの中身が置き換わり、
    /// 旧名のファイルはできない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02b_A_file_saved_under_the_old_name_after_a_rename_whose_answer_was_lost_does_not_replace_the_renamed_file()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        var original = Bytes(1, 1000);
        await Put(window.Fs, "report.txt", original);

        LoseAnswerThenStayAway(world.Drive!, "patch");
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.MoveAsync("report.txt", "report-2025.txt"))));
        world.Drive!.Fault = null;

        var bridge = world.AddActor("bridge", pc);
        var next = Bytes(2, 500);
        await Put(bridge.Fs, "report.txt", next, minute: 5);

        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.ContainsKey("report-2025.txt"), "Google renamed the file (only its answer was lost)");
        Assert.Equal(original, files["report-2025.txt"]);
        Assert.True(files.TryGetValue("report.txt", out var found), "the file saved under the old name is not there");
        Assert.Equal(next, found);
    }

    /// <summary>
    /// F52-02c。上書きアップロードの応答が失われると、Drive 上は新しい内容なのに、この PC は古い版の鍵と大きさで読み、
    /// 正常なファイルを「破損」（認証エラー）として扱う。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_02c_A_file_whose_upload_answer_was_lost_is_read_as_it_is_in_the_drive()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        await Put(window.Fs, "data.bin", Bytes(1, 100_000));
        Assert.Equal(100_000, (await ReadAll(window.Fs, "data.bin")).Length);

        LoseAnswerThenStayAway(world.Drive!, "uploadSmall");
        var replaced = Bytes(2, 70_000);
        Assert.True(IsFailure(await Record.ExceptionAsync(() => Put(window.Fs, "data.bin", replaced, minute: 5))));
        world.Drive!.Fault = null;

        var (_, files, _) = await world.FreshViewAsync();
        Assert.Equal(replaced, files["data.bin"]);
        // What this PC reads is what the vault holds (never "damaged").
        Assert.Equal(replaced, await ReadAll(window.Fs, "data.bin"));
    }

    // ================================================================= F52-03: a look that failed

    /// <summary>
    /// F52-03。フォルダーの移動・削除などの直前確認（今の状態を名前で問い直す）が通信断で失敗すると、そのフォルダーは
    /// 「無い」と記憶されたままになる。その後の保存（転送ジョブなど別の NativeVault）は同名の空フォルダーを新しく作り、
    /// 元のフォルダーとその中身は、新しい方の陰に隠れてどの端末からも見えなくなる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_03_A_look_at_a_folder_that_failed_does_not_hide_the_folder_behind_a_new_empty_one()
    {
        using var world = new SimWorld(onDrive: true);
        var pc = world.NewStorage("pc");
        var window = world.AddActor("window", pc);
        var kept = Bytes(1, 300);
        await Put(window.Fs, "Photos/2025.jpg", kept);
        await window.Fs.ListAsync("");

        // No connection while the folder is renamed: "名前を変更できませんでした".
        world.Drive!.Fault = _ => SimFault.DropBefore;
        Assert.True(IsFailure(await Record.ExceptionAsync(() => window.Fs.MoveAsync("Photos", "Pictures"))));
        world.Drive.Fault = null;

        // The connection is back; an upload into the folder (a transfer has a vault of its own on the same storage).
        var transfer = world.AddActor("transfer", pc);
        var added = Bytes(2, 200);
        await Put(transfer.Fs, "Photos/2026.jpg", added, minute: 5);

        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.True(files.ContainsKey("Photos/2025.jpg"), "the folder's file from before is gone from every PC's view (hidden behind a second folder of the same name)");
        Assert.Equal(kept, files["Photos/2025.jpg"]);
        Assert.Equal(added, files["Photos/2026.jpg"]);
    }

    // ================================================================= F52-04..07: two devices

    /// <summary>
    /// F52-04。端末 B が端末 A の削除を知らないまま同じファイルへ上書き保存すると、ごみ箱の中のファイルが更新され、
    /// 「アップロードしました」になるが保管庫には現れない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04a_A_file_saved_over_one_another_device_deleted_is_in_the_vault_or_refused()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "notes.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync(""));
        await a.Fs.DeleteAsync("notes.txt");

        var saved = Bytes(2, 500);
        var error = await Record.ExceptionAsync(() => Put(b.Fs, "notes.txt", saved, minute: 5));
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("notes.txt", out var found), "the save was reported as done, but the file is in Drive's trash");
        Assert.Equal(saved, found);
    }

    /// <summary>F52-04b。同じく、別端末が削除したフォルダーの中へ保存すると、成功表示のままごみ箱の中に作られる。</summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04b_A_file_saved_into_a_folder_another_device_deleted_is_in_the_vault_or_refused()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "docs/a.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync("docs"));
        await a.Fs.DeleteAsync("docs");

        var saved = Bytes(2, 500);
        var error = await Record.ExceptionAsync(() => Put(b.Fs, "docs/b.txt", saved, minute: 5));
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("docs/b.txt", out var found), "the save was reported as done, but the file is inside a trashed folder");
        Assert.Equal(saved, found);
    }

    /// <summary>
    /// F52-04c。別端末が削除したフォルダーは、こちらでは「空のフォルダー」として開ける（「見つかりません」にならない）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_04c_A_folder_another_device_deleted_is_not_shown_as_an_empty_folder()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "docs/a.txt", Bytes(1, 1000));
        Assert.Single(await b.Fs.ListAsync("docs"));
        await a.Fs.DeleteAsync("docs");
        await Assert.ThrowsAnyAsync<IOException>(() => b.Fs.ListAsync("docs"));
    }

    /// <summary>
    /// F52-05。二台がそれぞれ別のファイルを同じ名前へ改名すると、両方とも成功し、Drive には同名の 2 件ができる。
    /// 片方は「古い複製」として隠れ、その名前への次の保存で、誰も削除していないのにごみ箱へ送られる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_05_Two_devices_renaming_different_files_to_one_name_lose_neither()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        var (draft, final) = (Bytes(1, 1000), Bytes(2, 2000));
        await Put(a.Fs, "draft.txt", draft, minute: 1);
        await Put(a.Fs, "final.txt", final, minute: 2);
        Assert.Equal(2, (await b.Fs.ListAsync("")).Count);

        await a.Fs.MoveAsync("draft.txt", "report.txt");
        // (device B has not looked again; it may be refused, or keep both: never hide one of them)
        await Record.ExceptionAsync(() => b.Fs.MoveAsync("final.txt", "report.txt"));

        var (_, files, _) = await world.FreshViewAsync();
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(draft));
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(final));

        // A third PC saves "report.txt" again: standard PATCH overwrites without polluting Drive's trash;
        // prior content is preserved in Drive Revisions and the rival file stays untouched.
        var c = world.AddActor("deviceC");
        await c.Fs.ListAsync("");
        await Put(c.Fs, "report.txt", Bytes(3, 300), minute: 9);
        var all = world.Drive!.AllFiles();
        Assert.DoesNotContain(all, file => world.Drive.IsTrashed(file));
        Assert.Contains(all, file => !world.Drive.IsTrashed(file) && file.Revisions.Count >= 2);
        (_, files, _) = await world.FreshViewAsync();
        Assert.Contains(files.Values, bytes => bytes.AsSpan().SequenceEqual(final) || bytes.AsSpan().SequenceEqual(draft));
    }

    /// <summary>
    /// F52-06。同時でなくても起きる同名フォルダーの二重作成：A が作ったフォルダーの中に B がサブフォルダーとファイルを
    /// 作った後、A（自分が作った時点の「空」を覚えたまま）が同じサブフォルダーへ保存すると、同名フォルダーが 2 つでき、
    /// B のファイルはどの端末からも見えなくなる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_06_A_folder_another_device_made_meanwhile_is_not_shadowed_by_a_second_one()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await a.Fs.CreateFolderAsync("Shared");
        var fromB = Bytes(1, 1000);
        await Put(b.Fs, "Shared/2026/b.txt", fromB, minute: 1);
        var fromA = Bytes(2, 500);
        await Put(a.Fs, "Shared/2026/a.txt", fromA, minute: 2);

        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.True(files.ContainsKey("Shared/2026/b.txt"), "device B's file is hidden behind device A's second folder of the same name");
        Assert.True(files.ContainsKey("Shared/2026/a.txt"));
    }

    /// <summary>
    /// F52-07。別端末が上書きして大きくなったファイルを、古い大きさを覚えたままの端末で読む（PCへ保存・開く）と、
    /// 古い大きさが 32 KiB の倍数のとき、新しい内容の先頭だけが「正常終了」で返る（切り詰められたファイルが保存される）。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_07_A_file_another_device_replaced_is_read_whole_or_not_at_all()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "ledger.db", Bytes(1, 32768), minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));
        var grown = Bytes(2, 65536);
        await Put(a.Fs, "ledger.db", grown, minute: 2);

        byte[] read;
        try { read = await ReadAll(b.Fs, "ledger.db"); }
        catch (Exception error) when (IsFailure(error) || error is System.Security.Cryptography.CryptographicException) { return; }
        Assert.True(read.AsSpan().SequenceEqual(grown), $"device B read {read.Length} of the file's {grown.Length} bytes and took that for the whole file");
    }

    /// <summary>
    /// F52-08。大きなファイルの上書きアップロード（再開可能アップロード）の途中で別端末がそのファイルを削除すると、
    /// アップロードは「完了」するが、内容はごみ箱の中のファイルに入る。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_08_An_upload_over_a_file_another_device_deletes_meanwhile_is_in_the_vault_or_fails()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await Put(a.Fs, "movie.bin", Bytes(1, 6 * 1024 * 1024), minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));

        var deleted = false;
        world.Drive!.Before = async request =>
        {
            // (while device A's upload session is open and its bytes are on their way)
            if (request.Kind != "uploadChunk" || deleted) return;
            deleted = true;
            world.Drive.Before = null;
            await b.Fs.DeleteAsync("movie.bin");
        };
        var next = Bytes(2, 6 * 1024 * 1024);
        var error = await Record.ExceptionAsync(() => Put(a.Fs, "movie.bin", next, minute: 5));
        Assert.True(deleted);
        if (error is not null) { Assert.True(IsFailure(error)); return; }
        var (_, files, _) = await world.FreshViewAsync();
        Assert.True(files.TryGetValue("movie.bin", out var found), "the upload was reported as done, but its file is in Drive's trash");
        Assert.Equal(next, found);
    }

    // ================================================================= F52-09: saving search results to this PC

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

    /// <summary>
    /// F52-09。検索結果には別フォルダーの同名ファイルが並ぶ。それらをまとめて「PCへ保存」すると、保存先の名前を
    /// 保存前にまとめて決めるため 2 件目が 1 件目と同じパスになり、ジョブが失敗する（2 件目以降は保存されない）。
    /// フォルダー同士が同名なら、黙って 1 つのフォルダーへ混ざる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_09_Search_results_of_one_name_from_different_folders_are_all_saved_to_this_pc()
    {
        using var world = new SimWorld(onDrive: false);
        var window = world.AddActor("window");
        var (first, second) = (Bytes(1, 100), Bytes(2, 200));
        await Put(window.Fs, "2025/report.txt", first);
        await Put(window.Fs, "2026/report.txt", second);
        var found = (await window.Fs.SearchAsync("", "report")).OrderBy(item => item.Path, StringComparer.Ordinal).ToList();
        Assert.Equal(2, found.Count);

        var target = Directory.CreateDirectory(Path.Combine(TestIsolation.Root, "fable52-save-" + Guid.NewGuid().ToString("N"))).FullName;
        var (dispatcher, stop) = DispatcherThread();
        try
        {
            var job = await Finished(new TransferQueue(dispatcher) { Activities = new ActivityLog() }.SaveToPc(window.Fs, found, target));
            Assert.Equal(TransferState.Completed, job.State);
            var saved = Directory.GetFiles(target).Select(File.ReadAllBytes).ToList();
            Assert.Equal(2, saved.Count);
            Assert.Contains(saved, bytes => bytes.AsSpan().SequenceEqual(first));
            Assert.Contains(saved, bytes => bytes.AsSpan().SequenceEqual(second));
        }
        finally { stop(); }
    }

    // ================================================================= known (astra 01 / neon C-01 / fable 5), with what is new about it

    /// <summary>
    /// 既知の「古いディレクトリ ID」（bug-audit-astra.md 01、bug-audit-neon.md C-01、bug-audit-fable.md 5）の実行可能な確認。
    /// 新しく確かめた点：端末が Drive の変更フィードを読み終えた後でも直らない（DriveVaultStorage の記憶は更新されるが、
    /// NativeVault の ID 表は更新されない）。別端末が改名したフォルダーの旧名へ保存すると、改名後のフォルダーへ入る。
    /// </summary>
    [Fact, Trait("Fable52", "KnownRepro")]
    public async Task Known_C01_A_folder_another_device_renamed_is_not_alive_under_its_old_name_once_the_change_feed_was_read()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        await b.Drive!.ChangedFoldersAsync(CancellationToken.None);
        await Put(a.Fs, "Work/doc.txt", Bytes(1, 100));
        await b.Drive.ChangedFoldersAsync(CancellationToken.None);
        Assert.Single(await b.Fs.ListAsync("Work"));
        await a.Fs.MoveAsync("Work", "Done");
        await b.Drive.ChangedFoldersAsync(CancellationToken.None);

        var saved = Bytes(2, 50);
        await Put(b.Fs, "Work/new.txt", saved, minute: 5);
        var (_, files, _) = await world.FreshViewAsync();
        Assert.DoesNotContain("Done/new.txt", files.Keys);
        Assert.Equal(saved, files.GetValueOrDefault("Work/new.txt"));
    }

    /// <summary>
    /// 追加の探索（既定では何もしない）。環境変数 F52_EXPLORE に「構成:最初のシード:個数」を入れて実行すると、その範囲の
    /// シードを走らせ、食い違ったものを縮小して報告する。構成は local / drive / windows / faults / outages / devices。
    /// 例: <c>$env:F52_EXPLORE = "drive:1:300"; dotnet test --filter Explore_more_seeds</c>
    /// </summary>
    [Fact, Trait("Fable52", "Explore")]
    public async Task Explore_more_seeds()
    {
        if (Environment.GetEnvironmentVariable("F52_EXPLORE") is not { Length: > 0 } spec) return;
        var parts = spec.Split(':');
        var (world, actors, options) = parts[0] switch
        {
            "local" => (Local(1), 1, new SimRunner.Options(Steps: 50)),
            "windows" => (DriveWindows(2), 2, new SimRunner.Options(Steps: 60)),
            "faults" => (DriveWindows(1), 1, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, FaultRate: 0.08)),
            "outages" => (DriveWindows(1), 1, new SimRunner.Options(Steps: 40, Search: false, ActorViews: false, Outages: true)),
            "devices" => (DriveDevices(2), 2, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, Poll: true, Devices: true)),
            _ => (DriveWindows(1), 1, new SimRunner.Options(Steps: 70))
        };
        var found = new List<string>();
        for (var seed = int.Parse(parts[1]); seed < int.Parse(parts[1]) + int.Parse(parts[2]); seed++)
        {
            var ops = SimRunner.Generate(seed, actors, options);
            try { await SimRunner.RunAsync(world, ops, options); }
            catch (SimDivergence divergence)
            {
                var (small, problem) = await SimRunner.ShrinkAsync(world, ops, options, divergence.Message);
                var at = int.Parse(problem.Split(':')[0]["step ".Length..]);
                found.Add($"seed {seed}:" + Environment.NewLine + "  " + string.Join(Environment.NewLine + "  ", small.Take(at + 1)) + Environment.NewLine + problem);
            }
        }
        Assert.True(found.Count == 0, $"{found.Count} seeds ended apart:" + Environment.NewLine + string.Join(Environment.NewLine + Environment.NewLine, found));
    }

    /// <summary>Devices: each has its own storage (its own memory of the drive).</summary>
    private static Func<SimWorld> DriveDevices(int actors) => () =>
    {
        var world = new SimWorld(onDrive: true);
        for (var index = 0; index < actors; index++) world.AddActor("device" + index);
        return world;
    };

    // ================================================================= guards: what holds today and must keep holding

    private static Func<SimWorld> Local(int actors) => () =>
    {
        var world = new SimWorld(onDrive: false);
        for (var index = 0; index < actors; index++) world.AddActor("window" + index);
        return world;
    };

    /// <summary>Windows of one process: their vaults share the one storage of the location.</summary>
    private static Func<SimWorld> DriveWindows(int actors) => () =>
    {
        var world = new SimWorld(onDrive: true);
        var shared = world.NewStorage("pc");
        for (var index = 0; index < actors; index++) world.AddActor("window" + index, shared);
        return world;
    };

    private static async Task RunModel(Func<SimWorld> world, int actors, SimRunner.Options options, int seed)
    {
        var ops = SimRunner.Generate(seed, actors, options);
        try { await SimRunner.RunAsync(world, ops, options); }
        catch (SimDivergence divergence)
        {
            var (small, problem) = await SimRunner.ShrinkAsync(world, ops, options, divergence.Message);
            var at = int.Parse(problem.Split(':')[0]["step ".Length..]);
            Assert.Fail($"seed {seed}: the vault and the model are apart after these steps:\n  " + string.Join("\n  ", small.Take(at + 1)) + "\n" + problem);
        }
    }

    /// <summary>
    /// モデルベース検証（1 ウィンドウ、この PC 上の保管庫）：作成・上書き・改名（大文字小文字のみを含む）・移動・コピー・
    /// 削除・全体読み・範囲読み・一覧・検索の乱数列を実行し、毎手、起動し直した PC から見た全フォルダー・全バイトを
    /// 単純なモデルと照合する。0・1・32767・32768・32769・65536 バイトと 230 文字超の名前（.c9s）を含む。
    /// </summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_one_window_on_this_pc(int seed) => RunModel(Local(1), 1, new SimRunner.Options(Steps: 50), seed);

    /// <summary>同じ検証を、シミュレートした Google ドライブ上の保管庫で（DriveVaultStorage の記憶を通る）。</summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)] [InlineData(7)] [InlineData(8)]
    public Task Model_one_window_in_google_drive(int seed) => RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 70), seed);

    /// <summary>二つのウィンドウ（同じ PC、記憶は共有）がファイルを扱う限り、どちらから見ても同じ（フォルダーの改名を除く：既知の古い ID の問題）。</summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_two_windows_moving_files_only(int seed) => RunModel(DriveWindows(2), 2, new SimRunner.Options(Steps: 60, DirMoves: false, ActorViews: false), seed);

    /// <summary>
    /// 再試行で吸収できる一時障害（要求の 8% を、届く前の切断・応答の喪失・503・429・タイムアウトにする）の下でも、
    /// 成功と報告された操作はすべて残り、失敗した操作は「前」か「後」のどちらかになる。
    /// </summary>
    [Theory, Trait("Fable52", "Guard")]
    [InlineData(1)] [InlineData(2)] [InlineData(3)] [InlineData(4)] [InlineData(5)] [InlineData(6)]
    public Task Model_one_window_with_requests_failing_now_and_then(int seed) =>
        RunModel(DriveWindows(1), 1, new SimRunner.Options(Steps: 50, Search: false, ActorViews: false, FaultRate: 0.08), seed);

    /// <summary>
    /// 再開可能アップロード（5 MiB 超）：チャンクの応答喪失・途中までの受信（308 と短い Range）・503・429・
    /// タイムアウト・開始要求の切断が重なっても、保管庫の内容は 1 バイトも違わず、同名のファイルは 1 件だけ。
    /// </summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_resumable_upload_survives_lost_answers_partial_chunks_busy_answers_and_timeouts()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(7, 19 * 1024 * 1024 + 12345);
        var chunk = 0;
        var started = false;
        world.Drive!.Fault = request =>
        {
            if (request.Kind == "uploadStart" && !started) { started = true; return SimFault.DropBefore; }
            if (request.Kind != "uploadChunk") return SimFault.None;
            return Interlocked.Increment(ref chunk) switch
            {
                1 => SimFault.DropAfter,
                3 => SimFault.PartialChunk,
                5 => SimFault.Busy503,
                6 => SimFault.Timeout,
                8 => SimFault.TooMany429,
                _ => SimFault.None
            };
        };
        await Put(window.Fs, "big/video.bin", content);
        world.Drive.Fault = null;
        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.Equal(content, files["big/video.bin"]);
        Assert.Single(world.Drive.AllFiles(), file => file.Content.Length > 10 * 1024 * 1024);
    }

    /// <summary>最後のチャンクの応答だけが失われても（Google 側では完了）、同じファイルが二重にできない。</summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_resumable_upload_whose_last_answer_is_lost_makes_one_file()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var content = Bytes(8, 9 * 1024 * 1024);
        var chunks = 0;
        world.Drive!.Fault = request => request.Kind == "uploadChunk" && Interlocked.Increment(ref chunks) == 2 ? SimFault.DropAfter : SimFault.None;
        await Put(window.Fs, "video.bin", content);
        world.Drive.Fault = null;
        var (_, files, _) = await world.FreshViewAsync();
        Assert.Equal(content, files["video.bin"]);
        Assert.Single(world.Drive.AllFiles(), file => file.Content.Length > 5 * 1024 * 1024);
    }

    /// <summary>上書きアップロードを途中で中止しても、前の内容がそのまま残り、Google 側の未完了セッションは閉じられる。</summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task An_upload_called_off_half_way_leaves_the_old_file_and_no_half_file()
    {
        using var world = new SimWorld(onDrive: true);
        var window = world.AddActor("window");
        var old = Bytes(1, 6 * 1024 * 1024);
        await Put(window.Fs, "video.bin", old);
        using var cancel = new CancellationTokenSource();
        world.Drive!.Before = request =>
        {
            if (request.Kind == "uploadChunk") cancel.Cancel();
            return Task.CompletedTask;
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            window.Fs.WriteAsync("video.bin", new BytesSource("video.bin", Bytes(2, 17 * 1024 * 1024), SimWorld.Epoch.AddMinutes(9)), cancel.Token));
        world.Drive.Before = null;
        var (_, files, problems) = await world.FreshViewAsync();
        Assert.Empty(problems);
        Assert.Equal(old, files["video.bin"]);
        Assert.Equal(old, await ReadAll(window.Fs, "video.bin"));
        lock (world.Drive.Log) Assert.Contains(world.Drive.Log, request => request.Kind == "uploadCancel");
    }

    /// <summary>
    /// 「PCへ保存」の途中で別端末が同じファイルを別の内容（同じ大きさ）に上書きしても、保存結果は旧版か新版の
    /// どちらか丸ごと、または失敗であり、両者が混ざったファイルにはならない（端末をまたぐ場合。同一プロセス内の
    /// 上書きで混ざる件は bug-audit-astra.md の 05）。
    /// </summary>
    [Fact, Trait("Fable52", "Guard")]
    public async Task A_file_replaced_by_another_device_while_it_is_read_is_never_a_mix_of_both()
    {
        using var world = new SimWorld(onDrive: true);
        var (a, b) = (world.AddActor("deviceA"), world.AddActor("deviceB"));
        var (old, next) = (Bytes(1, 3 * 1024 * 1024), Bytes(2, 3 * 1024 * 1024));
        await Put(a.Fs, "movie.bin", old, minute: 1);
        Assert.Single(await b.Fs.ListAsync(""));
        var media = 0;
        world.Drive!.Before = async request =>
        {
            if (request.Kind != "media" || Interlocked.Increment(ref media) != 2) return;
            await Put(a.Fs, "movie.bin", next, minute: 2);
        };
        byte[] read;
        try { read = await ReadAll(b.Fs, "movie.bin"); }
        catch (Exception error) when (IsFailure(error) || error is System.Security.Cryptography.CryptographicException) { return; }
        finally { world.Drive.Before = null; }
        Assert.True(read.AsSpan().SequenceEqual(old) || read.AsSpan().SequenceEqual(next), "the file read is neither the old nor the new one");
    }
}

/// <summary>
/// CryptDrive のエクスプローラー ウィンドウそのもの（WPF、表示はしない）を動かす再現テスト：検索結果の画面での
/// ドラッグ・貼り付け、改名済みフォルダーの旧パスの表示。
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class Fable52ExplorerWindowTests : IDisposable
{
    private readonly string _root = Path.Combine(TestIsolation.Root, "fable52-window-" + Guid.NewGuid().ToString("N"));

    public Fable52ExplorerWindowTests()
    {
        Directory.CreateDirectory(_root);
        CryptDrive.Localization.Loc.SetForTesting(CryptDrive.Localization.Loc.Source);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>A vault made in a folder of the test, as the explorer sees one in Google Drive (no Windows Explorer folder connected).</summary>
    private (VaultProfile Vault, byte[] Key) DriveVault()
    {
        var folder = CryptDrive.Crypto.CryptomatorVaultCreator.Create(Path.Combine(_root, "vault-" + Guid.NewGuid().ToString("N")[..8]), "password").Folder;
        var location = VaultStorage.GoogleDrivePrefix + "fable52-" + Guid.NewGuid().ToString("N");
        VaultStorage.Register(new WindowPagesTests.DriveFolder(location, folder));
        var vault = new VaultProfile { Name = "CryptDrive", EncryptedFolder = location, DrivePath = "/My Drive/CryptDrive/CryptDrive", ExplorerSync = true, SyncFolder = Path.Combine(_root, "explorer", "CryptDrive") };
        AppSettings.PathForTesting.Value = Path.Combine(_root, "settings.json");
        CryptDrive.Google.GoogleAccount.SignedInForTesting.Value = "someone@example.com";
        new AppSettings { Vaults = [vault] }.Save();
        return (vault, CryptDrive.Crypto.VaultKeys.UnlockWithPassword(folder, "password"));
    }

    private static VaultExplorerWindow NewWindow(string vaultId)
    {
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
        var host = new ExplorerHost
        {
            Queue = new TransferQueue(Dispatcher.CurrentDispatcher) { Activities = new ActivityLog() },
            ShowTransfer = (_, _) => { }, ProviderFor = _ => null, OpenSettings = _ => { }
        };
        return new VaultExplorerWindow(host, vaultId) { ThemeMode = System.Windows.ThemeMode.Light, ShowActivated = false };
    }

    private static void Pump(Func<bool> done, string what)
    {
        var end = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (!done())
        {
            Assert.True(DateTime.UtcNow < end, $"timed out waiting: {what}");
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, () => frame.Continue = false);
            Dispatcher.PushFrame(frame);
            Thread.Sleep(5);
        }
    }

    private static void Wait(Task task)
    {
        Pump(() => task.IsCompleted, "a task of the window");
        task.GetAwaiter().GetResult();
        var frame = new DispatcherFrame();
        Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ContextIdle, () => frame.Continue = false);
        Dispatcher.PushFrame(frame);
    }

    /// <summary>A drop on <paramref name="target"/> of items dragged out of an explorer's list (its "CryptDrive.VaultItems" data), as WPF raises it.</summary>
    private static void Drop(System.Windows.UIElement target, string fsId, params string[] paths)
    {
        var data = new System.Windows.DataObject("CryptDrive.VaultItems", string.Join('\n', new[] { fsId }.Concat(paths)));
        var constructor = typeof(System.Windows.DragEventArgs).GetConstructors(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)[0];
        var args = (System.Windows.DragEventArgs)constructor.Invoke([data, System.Windows.DragDropKeyStates.None, System.Windows.DragDropEffects.Move | System.Windows.DragDropEffects.Copy, target, new System.Windows.Point(4, 4)]);
        args.RoutedEvent = System.Windows.DragDrop.DropEvent;
        target.RaiseEvent(args);
    }

    /// <summary>
    /// F52-10a。検索結果の画面では、行をほんの少しドラッグして同じ一覧の上（空白や別のファイルの行）で離すだけで、
    /// そのファイルがサブフォルダーから「検索したフォルダー」の直下へ移動する（確認なし）。通常のフォルダー表示では
    /// 同じ操作は何も起こさない。Windows のエクスプローラーの検索結果では何も起きない。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_10a_A_search_result_dropped_on_the_results_stays_in_its_folder()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            open.CreateDirectory("2025");
            open.CreateDirectory("2025/invoices");
            await open.WriteAsync("2025/invoices/january.pdf", new MemoryStream(new byte[10]));
        }
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("january"));
                Assert.Equal(["2025/invoices/january.pdf"], window.RowsForTesting.Select(row => row.Path));
                Drop(window.ListForTesting, vault.Id, "2025/invoices/january.pdf");
                // (what the drop started, if anything, is over)
                var until = DateTime.UtcNow + TimeSpan.FromSeconds(2);
                Pump(() => DateTime.UtcNow > until, "the drop");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
        using var check = new NativeVault(vault.EncryptedFolder, key);
        Assert.Equal(["january.pdf"], check.List("2025/invoices").Select(entry => entry.Name));
        Assert.DoesNotContain(check.List(""), entry => entry.Name == "january.pdf");
    }

    /// <summary>
    /// F52-10b。検索結果の画面で切り取り→貼り付けをすると、検索したフォルダーの直下へ移動する。別フォルダーの同名
    /// ファイルを複数選んでいた場合、2 件目以降は黙ってスキップされ、ジョブは「完了」になる。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_10b_Search_results_of_one_name_cut_and_pasted_are_all_moved_or_the_user_is_told()
    {
        var (vault, key) = DriveVault();
        using (var open = new NativeVault(vault.EncryptedFolder, key))
        {
            foreach (var year in new[] { "2025", "2026" })
            {
                open.CreateDirectory(year);
                await open.WriteAsync(year + "/report.txt", new MemoryStream(new byte[year == "2025" ? 5 : 9]));
            }
            open.CreateDirectory("inbox");
        }
        TransferJob? job = null;
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("report"));
                Assert.Equal(2, window.RowsForTesting.Count);
                window.SelectForTesting(window.RowsForTesting);
                window.CutForTesting();
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "inbox")));
                var paste = window.PasteForTesting();
                Pump(() => paste.IsCompleted, "the paste");
                job = paste.Result;
                if (job is not null) Pump(() => job.Finished.IsCompleted, "the move");
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
        using var check = new NativeVault(vault.EncryptedFolder, key);
        var moved = check.List("inbox").Count;
        var left = check.List("2025").Count + check.List("2026").Count;
        Assert.Equal(2, moved + left);
        // Both were asked to move: both are in "inbox" (one under another name), or the job does not say "完了" for two items.
        Assert.True(moved == 2 || job is null || job.State != TransferState.Completed || job.MadeItems.Count == 2 && left == 0,
            $"{moved} of 2 items moved, {left} stayed where it was, and the transfer says {job?.State} without a word about it");
    }

    /// <summary>
    /// F52-01d（ウィンドウで見た F52-01）。検索を使った後に別の経路（転送ジョブや Windows エクスプローラー連携と同じく、
    /// 同じ保管庫の別の NativeVault）でフォルダーが改名されると、検索結果に旧名のパスが出て、旧名のパスを開くと
    /// 「見つかりません」ではなく改名後のフォルダーの中身が表示される。
    /// </summary>
    [Fact, Trait("Fable52", "Repro")]
    public async Task F52_01d_The_window_never_shows_a_renamed_folders_items_under_its_old_path()
    {
        var (vault, key) = DriveVault();
        using var other = new NativeVault(vault.EncryptedFolder, key);
        other.CreateDirectory("Projects");
        await other.WriteAsync("Projects/readme.txt", new MemoryStream(new byte[3]));
        WindowPagesTests.OnSta(() =>
        {
            NativeUnlock.Unlock(vault, key, remember: false);
            var window = NewWindow(vault.Id);
            try
            {
                Wait(window.LoadForTesting());
                Wait(window.SearchForTesting("readme"));
                Assert.Equal(["Projects/readme.txt"], window.RowsForTesting.Select(row => row.Path));

                // (off the window's thread, as a transfer or the Windows Explorer folder's bridge works)
                Wait(Task.Run(async () =>
                {
                    await other.WriteAsync("Projects/notes.txt", new MemoryStream(new byte[3]));
                    await other.MoveAsync("Projects", "Archive");
                    await other.CreateDirectoryAsync("Archive/2026");
                    await other.WriteAsync("Archive/2026/plan.txt", new MemoryStream(new byte[3]));
                }));

                Wait(window.SearchForTesting("plan"));
                Pump(() => window.RowsForTesting.Count > 0, "the results");
                var found = window.RowsForTesting.Select(row => row.Path).Order(StringComparer.Ordinal).ToList();
                Wait(window.SearchForTesting(""));
                Wait(window.NavigateForTesting(new ExplorerLocation(vault.Id, "Projects/2026")));
                var shownUnderTheOldPath = window.RowsForTesting.Select(row => row.Path).ToList();
                Assert.Equal(["Archive/2026/plan.txt"], found);
                Assert.Empty(shownUnderTheOldPath);
            }
            finally
            {
                window.Close();
                NativeUnlock.Lock(vault);
            }
        });
    }
}

// ============================================================================================ the simulated Google Drive

/// <summary>What the simulated Google Drive does with one request (fault injection).</summary>
internal enum SimFault
{
    None,
    /// <summary>The connection drops before Google sees the request (nothing changes there).</summary>
    DropBefore,
    /// <summary>Google does what was asked, but the answer never arrives (the client cannot tell it from <see cref="DropBefore"/>).</summary>
    DropAfter,
    Busy503,
    TooMany429,
    RateLimit403,
    /// <summary>No answer in time: what HttpClient's own timeout throws (a TaskCanceledException whose token is not the caller's).</summary>
    Timeout,
    /// <summary>A chunk of a resumable upload of which Google keeps only the first half (308 with a shorter Range).</summary>
    PartialChunk
}

/// <summary>One request as the simulated Drive saw it.</summary>
internal sealed record SimRequest(int Number, string Kind, HttpMethod Method, string? TargetId);

/// <summary>
/// A Google Drive (API v3) in memory for stateful simulation: what <see cref="MemoryDrive"/> does, plus what the real
/// Drive does and matters for races between devices: an item inside a trashed folder counts as trashed (files.list with
/// "trashed = false" leaves it out), a trashed file can still be renamed, moved and given new content, a file can be made
/// inside a trashed folder, resumable uploads (308 / Range / DELETE), and faults injected per request (a dropped
/// connection before or after Google acted, 429 / 503 / 403 rateLimitExceeded, HttpClient's timeout, a chunk kept only
/// in part). Every device of a test has its own <see cref="DriveApi"/> and <see cref="DriveVaultStorage"/> over the one
/// drive, as PCs have.
/// </summary>
internal sealed partial class SimDrive : HttpMessageHandler
{
    public sealed class Node
    {
        public required string Id;
        public required string Name;
        public required bool IsFolder;
        public string? Parent;
        public byte[] Content = [];
        public DateTime Modified;
        public bool Trashed;
        /// <summary>Drive's version: up by one with every change of the item.</summary>
        public long Version = 1;
        /// <summary>Drive's revision history for a binary file (headRevisionId → bytes).</summary>
        public readonly Dictionary<string, byte[]> Revisions = new(StringComparer.Ordinal);
        public string? Head;
    }

    private sealed class Session
    {
        public string? ExistingId, Parent, Name;
        public DateTime? Modified;
        public long Total;
        public readonly MemoryStream Received = new();
        public Node? Done;
        public bool Cancelled;
    }

    public const string RootId = "sim-root";
    public readonly Dictionary<string, Node> Items = new(StringComparer.Ordinal);
    public readonly List<string> Changes = [];
    public readonly List<SimRequest> Log = [];
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private int _nextId, _nextSession, _requests, _revision;
    private DateTime _clock = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>How far Drive's clock goes on with each change (modifiedTime has milliseconds).</summary>
    public TimeSpan ClockStep = TimeSpan.FromSeconds(1);

    /// <summary>Decides what happens to a request (none: it is answered).</summary>
    public Func<SimRequest, SimFault>? Fault;

    /// <summary>Awaited before a request is looked at (outside the drive's lock): another device acts in between.</summary>
    public Func<SimRequest, Task>? Before;

    public int Requests => Volatile.Read(ref _requests);

    public SimDrive() => Items[RootId] = new Node { Id = RootId, Name = "vault", IsFolder = true, Parent = "my-drive", Modified = _clock };

    public DriveApi Api() => new(_ => Task.FromResult("token"), this) { RetryDelay = TimeSpan.FromMilliseconds(1), ChunkSize = 8 * 1024 * 1024 };

    private DateTime Tick() => _clock += ClockStep;

    private void NewRevision(Node item)
    {
        var rev = "r" + (++_revision);
        item.Revisions[rev] = item.Content.ToArray();
        item.Head = rev;
    }

    /// <summary>Trashed itself, or inside a trashed folder (as Drive's "trashed" says for both).</summary>
    public bool IsTrashed(Node node)
    {
        for (var current = node; current is not null; current = current.Parent is { } parent && Items.TryGetValue(parent, out var up) ? up : null)
            if (current.Trashed) return true;
        return false;
    }

    /// <summary>The items in a folder that a fresh listing shows.</summary>
    public IEnumerable<Node> Children(string parent) { lock (Items) return Items.Values.Where(item => item.Parent == parent && !IsTrashed(item)).ToList(); }

    /// <summary>Every file (not folder) Drive holds, trashed or not: nothing is ever destroyed here, only trashed.</summary>
    public IReadOnlyList<Node> AllFiles() { lock (Items) return Items.Values.Where(item => !item.IsFolder).ToList(); }

    private Node Add(string parent, string name, bool folder, byte[]? content = null, DateTime? modified = null)
    {
        var now = Tick();
        var item = new Node { Id = "s" + (++_nextId).ToString("D6"), Name = name, IsFolder = folder, Parent = parent, Content = content ?? [], Modified = modified ?? now };
        if (!folder) NewRevision(item);
        Items[item.Id] = item;
        Changes.Add(item.Id);
        return item;
    }

    private JsonObject Json(Node item) => new()
    {
        ["id"] = item.Id, ["name"] = item.Name, ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
        ["size"] = item.IsFolder ? null : item.Content.Length.ToString(), ["modifiedTime"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        ["parents"] = item.Parent is null ? null : new JsonArray(item.Parent), ["trashed"] = IsTrashed(item),
        ["version"] = item.Version.ToString(),
        ["md5Checksum"] = item.IsFolder ? null : Convert.ToHexString(System.Security.Cryptography.MD5.HashData(item.Content)).ToLowerInvariant(),
        ["headRevisionId"] = item.IsFolder ? null : item.Head
    };

    private static HttpResponseMessage Answer(JsonNode json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string reason) =>
        Answer(new JsonObject { ["error"] = new JsonObject { ["message"] = reason, ["errors"] = new JsonArray(new JsonObject { ["reason"] = reason }) } }, status);

    [GeneratedRegex("'(?<parent>[^']+)' in parents")]
    private static partial Regex ParentQuery();

    [GeneratedRegex(" and name = '(?<name>(?:[^'\\\\]|\\\\.)*)'")]
    private static partial Regex NameQuery();

    private static (string Kind, string? Target) Classify(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(request.RequestUri.Query);
        var last = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
        if (path.EndsWith("/changes/startPageToken")) return ("startPageToken", null);
        if (path.EndsWith("/changes")) return ("changes", null);
        if (path.StartsWith("/upload/"))
        {
            if (query["upload_id"] is { } session) return (request.Method == HttpMethod.Delete ? "uploadCancel" : "uploadChunk", session);
            var target = path.EndsWith("/files") ? null : last;
            return (query["uploadType"] == "resumable" ? "uploadStart" : "uploadSmall", target);
        }
        if (path.EndsWith("/files") && request.Method == HttpMethod.Get) return ("list", null);
        if (path.EndsWith("/copy") && request.Method == HttpMethod.Post) return ("copy", Uri.UnescapeDataString(path.Split('/')[^2]));
        if (path.EndsWith("/files") && request.Method == HttpMethod.Post) return ("createFolder", null);
        // (a revision of a file's content: its bytes never change, the sim's files are never written in place)
        if (request.Method == HttpMethod.Get && path.Contains("/revisions/", StringComparison.Ordinal)) return ("media", Uri.UnescapeDataString(path.Split('/')[^3]));
        if (request.Method == HttpMethod.Get) return (query["alt"] == "media" ? "media" : "get", last);
        if (request.Method == HttpMethod.Patch) return ("patch", last);
        return ("other", last);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var (kind, target) = Classify(request);
        var sim = new SimRequest(Interlocked.Increment(ref _requests), kind, request.Method, target);
        lock (Log) Log.Add(sim);
        if (Before is { } before) await before(sim);
        cancellationToken.ThrowIfCancellationRequested();
        var fault = Fault?.Invoke(sim) ?? SimFault.None;
        switch (fault)
        {
            case SimFault.DropBefore: throw new HttpRequestException("sim: the connection dropped before the request arrived");
            case SimFault.Timeout: throw new TaskCanceledException("sim: no answer in time", new TimeoutException());
            case SimFault.Busy503: return Error(HttpStatusCode.ServiceUnavailable, "backendError");
            case SimFault.TooMany429: return Error(HttpStatusCode.TooManyRequests, "rateLimitExceeded");
            case SimFault.RateLimit403: return Error(HttpStatusCode.Forbidden, "userRateLimitExceeded");
        }
        var response = await HandleAsync(request, kind, target, fault == SimFault.PartialChunk, cancellationToken);
        if (fault != SimFault.DropAfter) return response;
        response.Dispose();
        throw new HttpRequestException("sim: Google did it, but its answer was lost");
    }

    private static DateTime? ModifiedOf(JsonNode metadata) =>
        (string?)metadata["modifiedTime"] is { } time ? DateTime.Parse(time, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal) : null;

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, string kind, string? target, bool partial, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        switch (kind)
        {
            case "startPageToken":
                lock (Items) return Answer(new JsonObject { ["startPageToken"] = Changes.Count.ToString() });
            case "changes":
                lock (Items)
                {
                    var from = int.Parse(query["pageToken"]!);
                    var changes = new JsonArray(Changes.Skip(from).Select(id => (JsonNode)new JsonObject
                    {
                        ["fileId"] = id, ["removed"] = !Items.ContainsKey(id), ["file"] = Items.TryGetValue(id, out var item) ? Json(item) : null
                    }).ToArray());
                    return Answer(new JsonObject { ["changes"] = changes, ["newStartPageToken"] = Changes.Count.ToString() });
                }
            case "uploadSmall":
            {
                var parts = ((MultipartContent)request.Content!).ToList();
                var metadata = JsonNode.Parse(await parts[0].ReadAsStringAsync(cancellationToken))!;
                var content = await parts[1].ReadAsByteArrayAsync(cancellationToken);
                lock (Items) return Store(target, metadata, content);
            }
            case "uploadStart":
            {
                var metadata = JsonNode.Parse(await request.Content!.ReadAsStringAsync(cancellationToken))!;
                lock (Items)
                {
                    if (request.Method == HttpMethod.Patch && metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                    if (target is not null && !Items.ContainsKey(target)) return Error(HttpStatusCode.NotFound, "notFound");
                    var id = "u" + (++_nextSession);
                    _sessions[id] = new Session
                    {
                        ExistingId = target, Parent = (string?)metadata["parents"]?[0], Name = (string?)metadata["name"], Modified = ModifiedOf(metadata),
                        Total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").First())
                    };
                    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                    response.Headers.Location = new Uri($"https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id={id}");
                    return response;
                }
            }
            case "uploadCancel":
                lock (Items)
                {
                    if (_sessions.TryGetValue(target!, out var cancelled)) cancelled.Cancelled = true;
                    return new HttpResponseMessage((HttpStatusCode)499) { Content = new StringContent("") };
                }
            case "uploadChunk":
            {
                var bytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                var range = request.Content?.Headers.ContentRange;
                lock (Items)
                {
                    if (!_sessions.TryGetValue(target!, out var session) || session.Cancelled) return Error(HttpStatusCode.NotFound, "notFound");
                    if (session.Done is { } done) return Answer(Json(done));
                    if (range?.From is { } from && bytes.Length > 0)
                    {
                        if (from != session.Received.Length) return Error(HttpStatusCode.BadRequest, "badRange");
                        session.Received.Write(bytes, 0, partial ? bytes.Length / 2 : bytes.Length);
                    }
                    if (session.Received.Length < session.Total)
                    {
                        var more = new HttpResponseMessage((HttpStatusCode)308) { Content = new StringContent("") };
                        if (session.Received.Length > 0) more.Headers.TryAddWithoutValidation("Range", $"bytes=0-{session.Received.Length - 1}");
                        return more;
                    }
                    var metadata = new JsonObject();
                    if (session.ExistingId is null)
                    {
                        metadata["name"] = session.Name;
                        if (session.Parent is not null) metadata["parents"] = new JsonArray(session.Parent);
                    }
                    if (session.Modified is { } modified) metadata["modifiedTime"] = modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                    var stored = Store(session.ExistingId, metadata, session.Received.ToArray());
                    if (stored.IsSuccessStatusCode) session.Done = Items.Values.First(item => item.Id == (string)JsonNode.Parse(stored.Content.ReadAsStringAsync(CancellationToken.None).Result)!["id"]!);
                    return stored;
                }
            }
        }
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        lock (Items)
        {
            switch (kind)
            {
                case "list":
                {
                    var q = query["q"]!;
                    var parents = ParentQuery().Matches(q).Select(match => match.Groups["parent"].Value).ToHashSet(StringComparer.Ordinal);
                    var named = NameQuery().Match(q);
                    var name = named.Success ? named.Groups["name"].Value.Replace("\\'", "'").Replace("\\\\", "\\") : null;
                    var all = Items.Values.Where(item => item.Parent is { } parent && parents.Contains(parent) && !IsTrashed(item) && (name is null || item.Name == name))
                        .OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
                    return Answer(new JsonObject { ["files"] = new JsonArray(all.Select(item => (JsonNode)Json(item)).ToArray()) });
                }
                case "copy":
                {
                    if (!Items.TryGetValue(target!, out var source) || source.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
                    var metadata = JsonNode.Parse(body!)!;
                    return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, false, source.Content.ToArray(), ModifiedOf(metadata))));
                }
                case "createFolder":
                {
                    var metadata = JsonNode.Parse(body!)!;
                    return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, true)));
                }
            }
            if (!Items.TryGetValue(target!, out var found)) return Error(HttpStatusCode.NotFound, "notFound");
            switch (kind)
            {
                case "media":
                {
                    var content = found.Content;
                    var path = request.RequestUri!.AbsolutePath;
                    if (path.IndexOf("/revisions/", StringComparison.Ordinal) is var at and > 0)
                    {
                        var rev = Uri.UnescapeDataString(path[(at + "/revisions/".Length)..]);
                        if (!found.Revisions.TryGetValue(rev, out content)) return Error(HttpStatusCode.NotFound, "revisionNotFound");
                    }
                    var range = request.Headers.Range!.Ranges.Single();
                    var from = (int)range.From!.Value;
                    if (from >= content.Length) return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new StringContent("{}") };
                    var to = (int)Math.Min(range.To!.Value, content.Length - 1);
                    var answer = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(content[from..(to + 1)]) };
                    answer.Content.Headers.ContentRange = new System.Net.Http.Headers.ContentRangeHeaderValue(from, to, content.Length);
                    return answer;
                }
                case "get": return Answer(Json(found));
                case "patch":
                {
                    var change = JsonNode.Parse(body!)!;
                    if (change["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                    if (query["addParents"] is { } to)
                    {
                        if (query["removeParents"] != found.Parent) return Error(HttpStatusCode.BadRequest, "badParent");
                        found.Parent = to;
                    }
                    if ((bool?)change["trashed"] == true) found.Trashed = true;
                    if ((bool?)change["trashed"] == false) found.Trashed = false;
                    if ((string?)change["name"] is { } newName) found.Name = newName;
                    Tick();
                    found.Version++;
                    Changes.Add(found.Id);
                    return Answer(Json(found));
                }
            }
        }
        throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
    }

    /// <summary>New content for <paramref name="existingId"/> (PATCH, preserving Trashed &amp; prior Revisions), or a new file (POST).</summary>
    private HttpResponseMessage Store(string? existingId, JsonNode metadata, byte[] content)
    {
        if (existingId is not null)
        {
            if (metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
            if (!Items.TryGetValue(existingId, out var existing) || existing.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
            existing.Content = content;
            existing.Modified = ModifiedOf(metadata) ?? Tick();
            existing.Version++;
            NewRevision(existing);
            Changes.Add(existing.Id);
            return Answer(Json(existing));
        }
        var parent = (string)metadata["parents"]![0]!;
        if (!Items.ContainsKey(parent)) return Error(HttpStatusCode.NotFound, "notFound");
        var added = Add(parent, (string)metadata["name"]!, false, content, ModifiedOf(metadata));
        return Answer(Json(added));
    }
}

// ============================================================================================ the model and its runner

/// <summary>The simple truth a vault is compared with: cleartext paths → bytes, and the folders.</summary>
internal sealed class SimModel
{
    public readonly SortedDictionary<string, byte[]> Files = new(StringComparer.Ordinal);
    public readonly SortedSet<string> Dirs = new(StringComparer.Ordinal);

    public bool IsDir(string path) => path.Length == 0 || Dirs.Contains(path);
    public bool IsFile(string path) => Files.ContainsKey(path);
    public bool Exists(string path) => IsDir(path) || IsFile(path);

    private static IEnumerable<string> Ancestors(string path)
    {
        for (var parent = VaultStorage.Parent(path); parent.Length > 0; parent = VaultStorage.Parent(parent)) yield return parent;
    }

    private bool AncestorIsFile(string path) => Ancestors(path).Any(IsFile);

    private void MakeAncestors(string path) { foreach (var ancestor in Ancestors(path)) Dirs.Add(ancestor); }

    private static bool Under(string path, string folder) => path.StartsWith(folder + "/", StringComparison.Ordinal);

    /// <summary>Each returns null when the operation succeeds (and was applied), else why it must fail (nothing changed).</summary>
    public string? Write(string path, byte[] bytes)
    {
        if (AncestorIsFile(path)) return "a parent is a file";
        if (IsDir(path)) return "a folder of that name";
        MakeAncestors(path);
        Files[path] = bytes;
        return null;
    }

    public string? CreateFolder(string path)
    {
        if (AncestorIsFile(path)) return "a parent is a file";
        if (IsFile(path)) return "a file of that name";
        MakeAncestors(path);
        Dirs.Add(path);
        return null;
    }

    public string? Delete(string path)
    {
        if (path.Length == 0 || !Exists(path)) return "not there";
        Files.Remove(path);
        Dirs.Remove(path);
        foreach (var key in Files.Keys.Where(key => Under(key, path)).ToArray()) Files.Remove(key);
        foreach (var key in Dirs.Where(key => Under(key, path)).ToArray()) Dirs.Remove(key);
        return null;
    }

    public string? Move(string from, string to)
    {
        if (from == to) return null;
        if (from.Length == 0 || !Exists(from)) return "not there";
        if (AncestorIsFile(to)) return "a parent is a file";
        // (the explorer's file system makes the destination's folders before the vault looks at the move itself)
        MakeAncestors(to);
        if (Under(to, from)) return "into itself";
        if (Exists(to)) return "the target exists";
        Relocate(from, to, keep: false);
        return null;
    }

    public string? Copy(string from, string to)
    {
        if (from == to || Under(to, from)) return "into itself";
        if (from.Length == 0 || !Exists(from)) return "not there";
        if (AncestorIsFile(to)) return "a parent is a file";
        MakeAncestors(to);
        if (Exists(to)) return "the target exists";
        Relocate(from, to, keep: true);
        return null;
    }

    private void Relocate(string from, string to, bool keep)
    {
        if (IsFile(from))
        {
            Files[to] = Files[from];
            if (!keep) Files.Remove(from);
            return;
        }
        var files = Files.Where(pair => Under(pair.Key, from)).ToArray();
        var dirs = Dirs.Where(key => Under(key, from)).ToArray();
        if (!keep)
        {
            Dirs.Remove(from);
            foreach (var (key, _) in files) Files.Remove(key);
            foreach (var key in dirs) Dirs.Remove(key);
        }
        Dirs.Add(to);
        foreach (var (key, bytes) in files) Files[to + key[from.Length..]] = bytes;
        foreach (var key in dirs) Dirs.Add(to + key[from.Length..]);
    }

    public IEnumerable<string> ChildNames(string folder) =>
        Files.Keys.Concat(Dirs).Where(key => VaultStorage.Parent(key) == folder).Select(VaultStorage.Name);

    public string Describe() =>
        string.Join("\n", Dirs.Select(dir => $"  [dir ] {SimOp.Short(dir)}").Concat(Files.Select(file => $"  [file] {SimOp.Short(file.Key)} ({file.Value.Length} B, {SimOp.Tag(file.Value)})")));
}

internal enum SimOpKind { Write, CreateFolder, Delete, Move, Copy, Read, ReadRange, List, Search, Poll }

/// <summary>One step of a run, with everything it needs (a run replays the same from its steps alone).</summary>
internal sealed record SimOp(SimOpKind Kind, int Actor, string Path, string To = "", int Size = 0, int Seed = 0, int Minute = 0)
{
    public byte[] Bytes()
    {
        var bytes = new byte[Size];
        new Random(Seed).NextBytes(bytes);
        return bytes;
    }

    public static string Short(string path) => string.Join('/', path.Split('/').Select(part => part.Length > 24 ? part[..10] + "…(" + part.Length + ")" : part));
    public static string Tag(byte[] bytes) => bytes.Length == 0 ? "empty" : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))[..8];

    public override string ToString() => Kind switch
    {
        SimOpKind.Write => $"#{Actor} write {Short(Path)} ({Size} B, seed {Seed}, t+{Minute}m)",
        SimOpKind.Move or SimOpKind.Copy => $"#{Actor} {Kind.ToString().ToLowerInvariant()} {Short(Path)} -> {Short(To)}",
        SimOpKind.Search => $"#{Actor} search \"{Path}\"",
        SimOpKind.Poll => $"#{Actor} reads Drive's change feed",
        _ => $"#{Actor} {Kind.ToString().ToLowerInvariant()} {Short(Path)}"
    };
}

/// <summary>A file's bytes as something to upload (the explorer's uploads read such a source).</summary>
internal sealed class BytesSource(string name, byte[] bytes, DateTime? modifiedUtc) : ITransferSource
{
    public string Name => name;
    public bool IsDirectory => false;
    public long Length => bytes.Length;
    public DateTime? ModifiedUtc => modifiedUtc;
    public string? LocalPath => null;
    public Task<Stream> OpenReadAsync(CancellationToken cancellationToken) => Task.FromResult<Stream>(new MemoryStream(bytes, writable: false));
    public Task<IReadOnlyList<ITransferSource>> ChildrenAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<ITransferSource>>([]);
}

/// <summary>A run found the vault and the model apart.</summary>
internal sealed class SimDivergence(string message) : Exception(message);

/// <summary>
/// A vault somewhere (a folder of this PC, or the simulated Drive) and the "actors" using it: explorer windows of one
/// process (their vaults share one storage, as <see cref="VaultStorage.Open"/> gives them) or devices (each its own
/// storage and so its own memory of the drive). A fresh reader (a new storage, a new vault: a PC that just started)
/// tells what is really there.
/// </summary>
internal sealed class SimWorld : IDisposable
{
    public sealed record Actor(string Name, NativeVault Vault, NativeVaultFileSystem Fs, DriveVaultStorage? Drive);

    private readonly byte[] _key = System.Security.Cryptography.RandomNumberGenerator.GetBytes(64);
    private readonly string _work = Path.Combine(TestIsolation.Root, "fable52-" + Guid.NewGuid().ToString("N"));
    private readonly string? _localFolder;
    private readonly string _run = Guid.NewGuid().ToString("N")[..10];
    private int _fresh;
    public readonly SimDrive? Drive;
    public readonly List<Actor> Actors = [];
    public static readonly DateTime Epoch = new(2026, 6, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <param name="onDrive">The simulated Google Drive, else a folder of this PC.</param>
    public SimWorld(bool onDrive)
    {
        Directory.CreateDirectory(_work);
        if (onDrive) Drive = new SimDrive();
        else _localFolder = Directory.CreateDirectory(Path.Combine(_work, "vault")).FullName;
        using var format = new CryptomatorFormat(_key.ToArray());
        var storage = NewStorage("setup");
        storage.CreateDirectory(format.DirectoryPath(""));
    }

    public IVaultStorage NewStorage(string device) => Drive is null
        ? new LocalVaultStorage(_localFolder!)
        : new DriveVaultStorage(Drive.Api(), SimDrive.RootId, $"googledrive:sim-{_run}-{device}") { PageTokenFile = Path.Combine(_work, $"changes-{device}.txt") };

    /// <summary>An explorer window (or a device) with a vault of its own; <paramref name="shared"/> is the storage of the process it runs in.</summary>
    public Actor AddActor(string name, IVaultStorage? shared = null)
    {
        var storage = shared ?? NewStorage(name);
        var vault = new NativeVault(storage, _key.ToArray());
        var actor = new Actor(name, vault, new NativeVaultFileSystem("sim", name, vault), storage as DriveVaultStorage);
        Actors.Add(actor);
        return actor;
    }

    /// <summary>What a PC that just started finds: every folder and every file's bytes, read through a new storage and vault.</summary>
    public async Task<(SortedSet<string> Dirs, SortedDictionary<string, byte[]> Files, List<string> Problems)> FreshViewAsync()
    {
        var dirs = new SortedSet<string>(StringComparer.Ordinal);
        var files = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        var problems = new List<string>();
        using var vault = new NativeVault(NewStorage("fresh" + Interlocked.Increment(ref _fresh)), _key.ToArray());
        var pending = new Queue<string>([""]);
        while (pending.TryDequeue(out var folder))
        {
            IReadOnlyList<NativeVault.Entry> entries;
            try { entries = await vault.ListAsync(folder); }
            catch (Exception error) { problems.Add($"listing {SimOp.Short(folder)}: {error.GetType().Name}: {error.Message}"); continue; }
            foreach (var group in entries.GroupBy(entry => entry.Path, StringComparer.Ordinal).Where(group => group.Count() > 1))
                problems.Add($"{SimOp.Short(group.Key)} is listed {group.Count()} times");
            foreach (var entry in entries)
            {
                if (entry.IsDirectory) { dirs.Add(entry.Path); pending.Enqueue(entry.Path); continue; }
                try
                {
                    var content = new MemoryStream();
                    await vault.ReadAsync(entry.Path, content);
                    files[entry.Path] = content.ToArray();
                    if (entry.Size != content.Length) problems.Add($"{SimOp.Short(entry.Path)} is listed with {entry.Size} B but holds {content.Length} B");
                }
                catch (Exception error) { problems.Add($"reading {SimOp.Short(entry.Path)}: {error.GetType().Name}: {error.Message}"); }
            }
        }
        return (dirs, files, problems);
    }

    public void Dispose()
    {
        foreach (var actor in Actors) actor.Vault.Dispose();
        try { Directory.Delete(_work, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>
/// Stateful, model-based runs ("Mysteries of Dropbox"): random sequences of what the explorer does (write, replace, make
/// folders, rename also by case alone, move, copy, delete, read whole and in ranges, list, search), each through one of
/// the actors, each compared with <see cref="SimModel"/>: an operation succeeds exactly when the model says it can, and
/// afterwards a PC that just started finds exactly the model's folders, files and bytes.
/// </summary>
internal static class SimRunner
{
    /// <param name="Devices">The actors are devices: what one did is not known to the other at once, so a refusal or a missing file there is no fault; only what a PC that just started finds counts.</param>
    /// <param name="FaultRate">The share of requests to the simulated Drive that fail (dropped before or after Google acted, 503, 429, a timeout).</param>
    /// <param name="Outages">Now and then the connection goes away in the middle of an operation and stays away until it ends.</param>
    public sealed record Options(int Steps = 60, bool Search = true, bool ActorViews = true, bool SameMinute = false, bool Poll = false,
        bool LongNames = true, bool CaseTwins = true, bool Deletes = true, bool DirMoves = true, bool Devices = false, double FaultRate = 0, bool Outages = false,
        bool TolerateCollisions = false, bool PollEachStep = false);

    private static readonly string Long1 = new string('L', 226) + ".txt";
    private static readonly string Long2 = new string('M', 240);

    private static string[] Names(Options options) =>
    [
        "a", "b", "doc.txt", "写真", "x y.bin",
        .. options.CaseTwins ? new[] { "A", "Doc.txt" } : [],
        .. options.LongNames ? new[] { Long1, Long2 } : []
    ];

    private static readonly int[] Sizes = [0, 1, 100, 32767, 32768, 32769, 65536, 70000];
    private static readonly string[] Queries = ["a", "doc", "L", "写", "x y", "DOC"];

    /// <summary>The steps of a run: made from a seed against a model of their own, so that most of them make sense.</summary>
    public static List<SimOp> Generate(int seed, int actors, Options options)
    {
        var random = new Random(seed);
        var model = new SimModel();
        var names = Names(options);
        var ops = new List<SimOp>();
        string Pick(IReadOnlyCollection<string> from) => from.ElementAt(random.Next(from.Count));
        string AnyDir() => random.Next(3) == 0 || model.Dirs.Count == 0 ? "" : Pick(model.Dirs);
        string NewPath()
        {
            var dir = AnyDir();
            if (dir.Count(c => c == '/') >= 2) dir = VaultStorage.Parent(dir);
            var path = VaultStorage.Combine(dir, Pick(names));
            // (sometimes one more folder that is not there yet)
            return random.Next(8) == 0 ? VaultStorage.Combine(path, Pick(names)) : path;
        }
        string Existing(bool files, bool dirs)
        {
            var pool = (files ? model.Files.Keys : Enumerable.Empty<string>()).Concat(dirs ? model.Dirs : []).ToList();
            return pool.Count == 0 || random.Next(12) == 0 ? NewPath() : Pick(pool);
        }
        for (var step = 0; step < options.Steps; step++)
        {
            var actor = random.Next(actors);
            var roll = random.Next(100);
            SimOp op;
            if (options.Poll && roll < 6) op = new SimOp(SimOpKind.Poll, actor, "");
            else if (roll < 32) op = new SimOp(SimOpKind.Write, actor, random.Next(3) == 0 ? Existing(true, false) : NewPath(), Size: Sizes[random.Next(Sizes.Length)], Seed: random.Next(), Minute: options.SameMinute ? 0 : step + 1);
            else if (roll < 40) op = new SimOp(SimOpKind.CreateFolder, actor, NewPath());
            else if (roll < 50 && options.Deletes) op = new SimOp(SimOpKind.Delete, actor, Existing(true, true));
            else if (roll < 68)
            {
                var from = Existing(true, options.DirMoves);
                // A rename where it is (also to the same name in another case), or a move elsewhere.
                var to = random.Next(3) switch
                {
                    0 => VaultStorage.Combine(VaultStorage.Parent(from), Pick(names)),
                    1 => VaultStorage.Combine(AnyDir(), VaultStorage.Name(from)),
                    _ => NewPath()
                };
                op = new SimOp(SimOpKind.Move, actor, from, to);
            }
            else if (roll < 76) op = new SimOp(SimOpKind.Copy, actor, Existing(true, true), NewPath());
            else if (roll < 84) op = new SimOp(SimOpKind.Read, actor, Existing(true, false));
            else if (roll < 89) op = new SimOp(SimOpKind.ReadRange, actor, Existing(true, false), Seed: random.Next());
            else if (roll < 95) op = new SimOp(SimOpKind.List, actor, AnyDir());
            else op = new SimOp(SimOpKind.Search, actor, Pick(Queries));
            ops.Add(op);
            Apply(model, op);
        }
        return ops;
    }

    private static string? Apply(SimModel model, SimOp op) => op.Kind switch
    {
        SimOpKind.Write => model.Write(op.Path, op.Bytes()),
        SimOpKind.CreateFolder => model.CreateFolder(op.Path),
        SimOpKind.Delete => model.Delete(op.Path),
        SimOpKind.Move => model.Move(op.Path, op.To),
        SimOpKind.Copy => model.Copy(op.Path, op.To),
        _ => null
    };

    /// <summary>The errors an operation may fail with (anything else is a crash, not a refusal).</summary>
    private static bool IsRefusal(Exception error) => error is IOException or ArgumentException or UnauthorizedAccessException or HttpRequestException or TaskCanceledException;

    private static readonly SimFault[] Faults = [SimFault.DropBefore, SimFault.DropAfter, SimFault.DropAfter, SimFault.Busy503, SimFault.TooMany429, SimFault.Timeout];

    /// <summary>Runs the steps; throws <see cref="SimDivergence"/> at the first step after which vault and model differ.</summary>
    public static async Task RunAsync(Func<SimWorld> makeWorld, IReadOnlyList<SimOp> ops, Options options, Action<string>? trace = null)
    {
        using var world = makeWorld();
        var model = new SimModel();
        for (var step = 0; step < ops.Count; step++)
        {
            var op = ops[step];
            var actor = world.Actors[op.Actor % world.Actors.Count];
            string? problem = null;
            if (world.Drive is { } drive && (options.FaultRate > 0 || options.Outages))
            {
                var random = new Random(unchecked(op.Seed * 31 + op.Path.Length * 131 + step * 7919));
                var outageAt = options.Outages && random.Next(3) == 0 ? random.Next(1, 14) : int.MaxValue;
                var outageAfter = random.Next(2) == 0;
                var count = 0;
                drive.Fault = _ =>
                {
                    var number = Interlocked.Increment(ref count);
                    if (number == outageAt) return outageAfter ? SimFault.DropAfter : SimFault.DropBefore;
                    if (number > outageAt) return SimFault.DropBefore;
                    lock (random) return random.NextDouble() < options.FaultRate ? Faults[random.Next(Faults.Length)] : SimFault.None;
                };
                if (trace is not null)
                {
                    var decide = drive.Fault;
                    drive.Fault = request =>
                    {
                        var fault = decide(request);
                        trace($"       request {request.Number} {request.Kind} {request.Method} {request.TargetId}{(fault == SimFault.None ? "" : "  !! " + fault)}");
                        return fault;
                    };
                }
            }
            // (a device that reads Drive's change feed before it acts knows what the others did)
            if (options.PollEachStep && actor.Drive is { } own) await own.ChangedFoldersAsync(CancellationToken.None);
            try { (problem, model) = await StepAsync(world, actor, model, op, options); }
            catch (SimDivergence) { throw; }
            catch (Exception error) { problem = $"crashed with {error.GetType().Name}: {error.Message}"; }
            finally { if (world.Drive is { } simulated) simulated.Fault = null; }
            problem ??= await CompareAsync(world, model);
            if (problem is null && options.ActorViews) problem = await ActorViewsAsync(world, model);
            trace?.Invoke($"{step,3}: {op}{(problem is null ? "" : "   <== " + problem)}");
            if (problem is not null) throw new SimDivergence($"step {step}: {op}\n{problem}");
        }
    }

    private static async Task<(string? Problem, SimModel Model)> StepAsync(SimWorld world, SimWorld.Actor actor, SimModel model, SimOp op, Options options)
    {
        var fs = actor.Fs;
        var faulty = options.FaultRate > 0 || options.Outages;
        switch (op.Kind)
        {
            case SimOpKind.Poll:
                try { if (actor.Drive is { } drive) await drive.ChangedFoldersAsync(CancellationToken.None); }
                catch (Exception error) when (faulty && IsRefusal(error)) { }
                return (null, model);
            case SimOpKind.Read:
            case SimOpKind.ReadRange:
            {
                var expected = model.Files.GetValueOrDefault(op.Path);
                byte[] actual;
                try
                {
                    await using var stream = await fs.OpenReadAsync(op.Path);
                    if (op.Kind == SimOpKind.Read)
                    {
                        var all = new MemoryStream();
                        await stream.CopyToAsync(all);
                        actual = all.ToArray();
                    }
                    else
                    {
                        var random = new Random(op.Seed);
                        var offset = stream.Length == 0 ? 0 : random.Next((int)stream.Length);
                        var count = random.Next(1, 40000);
                        stream.Position = offset;
                        var buffer = new byte[count];
                        var total = 0;
                        int read;
                        while (total < count && (read = await stream.ReadAsync(buffer.AsMemory(total))) > 0) total += read;
                        actual = buffer[..total];
                        expected = expected?[Math.Min(offset, expected.Length)..Math.Min(expected.Length, offset + count)];
                    }
                }
                catch (Exception error) when (IsRefusal(error))
                {
                    return (expected is null || options.Devices || faulty ? null : $"{actor.Name} could not read a file that is there: {error.GetType().Name}: {error.Message}", model);
                }
                catch (System.Security.Cryptography.CryptographicException error)
                {
                    return ($"{actor.Name} read a file as damaged ({error.Message}); the model has {(expected is null ? "no such file" : expected.Length + " B")}", model);
                }
                if (expected is null) return (options.Devices ? null : $"{actor.Name} read {actual.Length} B of a file the model does not have", model);
                return (actual.AsSpan().SequenceEqual(expected) ? null : $"{actor.Name} read other bytes ({actual.Length} B, {SimOp.Tag(actual)}) than were written ({expected.Length} B, {SimOp.Tag(expected)})", model);
            }
            case SimOpKind.List:
            {
                if (!options.ActorViews) return (null, model);
                var expected = model.IsDir(op.Path) ? model.ChildNames(op.Path).Order(StringComparer.Ordinal).ToList() : null;
                List<string> actual;
                try { actual = (await fs.ListAsync(op.Path)).Select(item => item.Name).Order(StringComparer.Ordinal).ToList(); }
                catch (Exception error) when (IsRefusal(error)) { return (expected is null || faulty ? null : $"{actor.Name} could not list a folder that is there: {error.Message}", model); }
                if (expected is null) return (actual.Count == 0 ? null : $"{actor.Name} listed {actual.Count} items in a folder the model does not have", model);
                return (actual.SequenceEqual(expected) ? null : $"{actor.Name} lists [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]", model);
            }
            case SimOpKind.Search:
            {
                if (!options.Search) return (null, model);
                var expected = model.Files.Keys.Concat(model.Dirs).Where(path => VaultStorage.Name(path).Contains(op.Path, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).ToList();
                List<string> actual;
                try
                {
                    // (a first search answers from the copy kept on this PC and looks at the vault behind it: asked again once that is over)
                    await fs.SearchAsync("", op.Path);
                    await actor.Vault.SearchIndexIdleForTesting();
                    actual = (await fs.SearchAsync("", op.Path)).Select(item => item.Path).Order(StringComparer.Ordinal).ToList();
                }
                catch (Exception error) when (faulty && IsRefusal(error)) { return (null, model); }
                return (actual.SequenceEqual(expected) ? null
                    : $"{actor.Name}'s search finds [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]", model);
            }
        }
        // A change: it succeeds exactly when the model says it can.
        var after = Clone(model);
        var refusal = Apply(after, op);
        Exception? failure = null;
        try
        {
            switch (op.Kind)
            {
                case SimOpKind.Write: await fs.WriteAsync(op.Path, new BytesSource(VaultStorage.Name(op.Path), op.Bytes(), SimWorld.Epoch.AddMinutes(op.Minute))); break;
                case SimOpKind.CreateFolder: await fs.CreateFolderAsync(op.Path); break;
                case SimOpKind.Delete: await fs.DeleteAsync(op.Path); break;
                case SimOpKind.Move: await fs.MoveAsync(op.Path, op.To); break;
                case SimOpKind.Copy: await fs.CopyAsync(op.Path, op.To); break;
            }
        }
        catch (Exception error) when (IsRefusal(error)) { failure = error; }
        if (failure is null && refusal is not null)
            return (options.TolerateCollisions ? null : $"{actor.Name} was let do what must be refused ({refusal})", options.TolerateCollisions ? await AdoptAsync(world) : after);
        if (failure is not null && refusal is null)
        {
            // A device that does not know yet what another did may refuse; so may anything while the connection fails.
            // Either way the vault must be as before, or as if it had worked: never in between.
            if (!options.Devices && !faulty) return ($"{actor.Name} was refused what must work: {failure.GetType().Name}: {failure.Message}", after);
            if (world.Drive is { } drive) drive.Fault = null;
            if (await CompareAsync(world, model) is null) return (null, model);
            if (await CompareAsync(world, after) is null) return (null, after);
            // (a folder's deletion or copy cut short may leave part of it: said, but the run goes on from what is there)
            if (op.Kind is SimOpKind.Delete) return (null, await AdoptAsync(world));
            return ($"{actor.Name} failed ({failure.GetType().Name}: {failure.Message}) and left the vault neither as before nor as after: {await CompareAsync(world, model)}", model);
        }
        // (the model keeps what the operation did in any case: a refused move has made the destination's folders)
        return (null, after);
    }

    /// <summary>The model becomes what a PC that just started finds (the run goes on from there).</summary>
    private static async Task<SimModel> AdoptAsync(SimWorld world)
    {
        var (dirs, files, _) = await world.FreshViewAsync();
        var adopted = new SimModel();
        foreach (var dir in dirs) adopted.Dirs.Add(dir);
        foreach (var (path, bytes) in files) adopted.Files[path] = bytes;
        return adopted;
    }

    private static SimModel Clone(SimModel model)
    {
        var clone = new SimModel();
        foreach (var (path, bytes) in model.Files) clone.Files[path] = bytes;
        foreach (var dir in model.Dirs) clone.Dirs.Add(dir);
        return clone;
    }

    /// <summary>What a PC that just started finds, against the model.</summary>
    public static async Task<string?> CompareAsync(SimWorld world, SimModel model)
    {
        var (dirs, files, problems) = await world.FreshViewAsync();
        var differences = new List<string>(problems);
        foreach (var dir in model.Dirs.Except(dirs)) differences.Add($"the folder {SimOp.Short(dir)} is gone");
        foreach (var dir in dirs.Except(model.Dirs)) differences.Add($"a folder {SimOp.Short(dir)} that should not be there");
        foreach (var (path, bytes) in model.Files)
        {
            if (!files.TryGetValue(path, out var actual)) { differences.Add($"the file {SimOp.Short(path)} ({bytes.Length} B) is gone"); continue; }
            if (!actual.AsSpan().SequenceEqual(bytes)) differences.Add($"the file {SimOp.Short(path)} holds other bytes ({actual.Length} B, {SimOp.Tag(actual)}) than were written ({bytes.Length} B, {SimOp.Tag(bytes)})");
        }
        foreach (var path in files.Keys.Except(model.Files.Keys)) differences.Add($"a file {SimOp.Short(path)} that should not be there");
        return differences.Count == 0 ? null : "a PC that just started finds: " + string.Join("; ", differences.Take(8));
    }

    /// <summary>Every actor sees every folder as the model has it (its own memory of the vault is not behind).</summary>
    private static async Task<string?> ActorViewsAsync(SimWorld world, SimModel model)
    {
        foreach (var actor in world.Actors)
            foreach (var dir in model.Dirs.Prepend(""))
            {
                var expected = model.ChildNames(dir).Order(StringComparer.Ordinal).ToList();
                List<string> actual;
                try { actual = (await actor.Fs.ListAsync(dir)).Select(item => item.Name).Order(StringComparer.Ordinal).ToList(); }
                catch (Exception error) when (IsRefusal(error)) { return $"{actor.Name} cannot list {SimOp.Short(dir)}: {error.GetType().Name}: {error.Message}"; }
                if (!actual.SequenceEqual(expected))
                    return $"{actor.Name} lists {SimOp.Short(dir)} as [{string.Join(", ", actual.Select(SimOp.Short))}], the model has [{string.Join(", ", expected.Select(SimOp.Short))}]";
            }
        return null;
    }

    /// <summary>The fewest steps that still end apart (steps are taken away while the run still fails).</summary>
    public static async Task<(List<SimOp> Ops, string Problem)> ShrinkAsync(Func<SimWorld> makeWorld, List<SimOp> ops, Options options, string problem)
    {
        var current = ops;
        for (var changed = true; changed;)
        {
            changed = false;
            for (var index = current.Count - 1; index >= 0; index--)
            {
                var candidate = current.Where((_, at) => at != index).ToList();
                try { await RunAsync(makeWorld, candidate, options); }
                catch (SimDivergence divergence)
                {
                    current = candidate;
                    problem = divergence.Message;
                    changed = true;
                }
            }
        }
        return (current, problem);
    }
}
