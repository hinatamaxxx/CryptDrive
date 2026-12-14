using System.Windows;
using CryptDrive.Crypto;

namespace CryptDrive.Upload;

/// <summary>
/// Unlocking a vault from a window, as Cryptomator does: with the key remembered on this PC when there is one (nothing
/// is asked), otherwise with the vault's own password, or, for a forgotten password, with its recovery key (and then, as
/// Cryptomator's "Recover Password", a new password can be set). The password is checked, and the vault unlocked, while
/// the dialog is still open (it shows a turning ring): a wrong one is said in the dialog, and the window behind shows
/// the vault unlocked the moment the dialog closes. Keeping the key on this PC (automatic unlocking) is on by default
/// (the user can uncheck it). Used by CryptDrive's window, the settings and the notification area's panel alike.
/// </summary>
public static class VaultUnlocking
{
    /// <summary>The check box under the password: keeping the key on this PC so the vault unlocks by itself next time.</summary>
    public static string AutoUnlockOption => Loc.T("次回からこのPCで自動的に解錠する");

    /// <summary>The line under <see cref="AutoUnlockOption"/>: what is kept, and how.</summary>
    public static string AutoUnlockCaption => Loc.T("パスワードそのものは保存せず、解錠用の鍵を暗号化して Windows の資格情報マネージャーに保管します。");

    /// <summary>The vaults being unlocked now (a second click, here or in the notification area, does not ask twice).</summary>
    private static readonly HashSet<string> Unlocking = new(StringComparer.Ordinal);

    /// <summary>
    /// Unlocks the vault, asking in <paramref name="owner"/>'s front; true when it is unlocked afterwards. While the same
    /// vault is being unlocked already (its password asked), it is not asked a second time: false.
    /// </summary>
    /// <param name="allowRecoveryKey">Whether the dialog offers the recovery key for a forgotten password (its link at the
    /// bottom left): from the settings window, where the vault's password and recovery key are looked after. From
    /// CryptDrive's explorer and the notification area the dialog asks for the password only, and stays simple.</param>
    public static async Task<bool> UnlockAsync(VaultProfile vault, Window? owner, bool allowRecoveryKey = false)
    {
        if (!Windows.StoreLicense.IsLicensed) return false;
        if (!Unlocking.Add(vault.Id)) return false;
        try { return await UnlockOnceAsync(vault, owner, allowRecoveryKey); }
        finally { Unlocking.Remove(vault.Id); }
    }

    /// <summary>
    /// The work behind a dialog's button, run while the dialog waits: null when it worked, otherwise what to say in red
    /// (<paramref name="wrong"/> for a wrong password or recovery key).
    /// </summary>
    internal static async Task<string?> Attempt(Action work, string wrong)
    {
        try
        {
            await Task.Run(work);
            return null;
        }
        catch (Exception error) when (error is System.Security.Cryptography.CryptographicException or FormatException) { return wrong; }
        // (nobody calls this work off: a cancellation is a request that got no answer in time)
        catch (OperationCanceledException error) when (Cancellation.IsTimeout(error, CancellationToken.None)) { return Loc.T("Google ドライブに接続できませんでした。もう一度お試しください。"); }
        catch (Exception error) when (error is IOException or HttpRequestException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return error.Message;
        }
    }

    /// <summary>The link under the password: for a forgotten password, the recovery key instead.</summary>
    public static string ForgotPassword => Loc.T("回復キーを使う");

    /// <summary>The label of the recovery key's input ("XXXX-XXXX-…").</summary>
    public static string RecoveryKeyLabel => Loc.T("CryptDrive の回復キー");

    /// <summary>What the recovery key's input says to type.</summary>
    public static string RecoveryKeyHelp => Loc.T("控えておいた CryptDrive の回復キー（XXXX-XXXX-…）を入力してください。ハイフン・スペース・大文字小文字は区別しません。解錠後に新しいパスワードを設定できます（Cryptomator の 44 個の英単語の回復キーはここでは使えず、Cryptomator 側でそのまま使えます）。");

    private static async Task<bool> UnlockOnceAsync(VaultProfile vault, Window? owner, bool allowRecoveryKey, CancellationToken cancellationToken = default)
    {
        if (await Task.Run(() => NativeUnlock.UnlockRemembered(vault), cancellationToken)) return true;
        // (the window's own title names the vault: password managers find its entry by it)
        var windowTitle = $"CryptDrive - {vault.Name}";
        // The password, and keeping the key on this PC when the box is checked (on by default). A forgotten password
        // (from the settings window): the link under it asks for the recovery key instead.
        var withRecovery = false;
        if (Dialogs.AskSecretWithOption(owner, Loc.F("「{0}」を解錠", vault.Name), Loc.T("この保管庫のパスワードを入力してください。"),
                Loc.T("パスワード"), Loc.T("解錠する"), AutoUnlockOption, optionDefault: true, optionCaption: AutoUnlockCaption,
                verify: (typed, remember) => Attempt(() => NativeUnlock.UnlockWithPassword(vault, typed, remember: remember), Loc.T("パスワードが違います。")),
                verifying: Loc.T("解錠中…"), windowTitle: windowTitle,
                alternative: allowRecoveryKey ? (ForgotPassword, () => withRecovery = true) : null) is not null)
            return NativeUnlock.IsUnlocked(vault);
        if (!withRecovery) return false;
        if (Dialogs.AskSecretWithOption(owner, Loc.T("回復キーで解錠"),
                RecoveryKeyHelp,
                RecoveryKeyLabel, Loc.T("解錠する"), AutoUnlockOption, optionDefault: true, hidden: false, optionCaption: AutoUnlockCaption,
                verify: (typed, remember) =>
                {
                    byte[]? decoded = null;
                    try { decoded = RecoveryKey.Decode(typed); }
                    catch (System.Security.Cryptography.CryptographicException error) { return Task.FromResult<string?>(error.Message); }
                    catch (Exception error) when (error is FormatException or ArgumentException) { return Task.FromResult<string?>(Loc.T("この保管庫の回復キーではありません。")); }
                    finally { if (decoded is not null) System.Security.Cryptography.CryptographicOperations.ZeroMemory(decoded); }
                    return Attempt(() => NativeUnlock.UnlockWithRecoveryKey(vault, typed, remember: remember), Loc.T("この保管庫の回復キーではありません。"));
                },
                verifying: Loc.T("解錠中…"), windowTitle: windowTitle) is null) return false;
        // Opened with the recovery key: the password was forgotten, most likely, so a new one is offered.
        OfferNewPassword(vault, owner);
        return NativeUnlock.IsUnlocked(vault);
    }

    /// <summary>
    /// After unlocking with the recovery key: setting a new password (as Cryptomator's "Recover Password"), so the vault
    /// opens with it here and in Cryptomator; or leaving the password as it is this time.
    /// </summary>
    internal static void OfferNewPassword(VaultProfile vault, Window? owner)
    {
        if (Dialogs.Choose(owner, Loc.F("「{0}」を解錠しました", vault.Name),
                Loc.T("パスワードを忘れた場合は、ここで新しいパスワードを設定できます。新しいパスワードは保管庫の鍵ファイルに書き込まれるため、Cryptomator でもそのまま開けます（回復キーも変わらず使えます）。"),
                [Loc.T("新しいパスワードを設定する…")]) != 0) return;
        if (Dialogs.AskSecret(owner, Loc.T("新しいパスワード"), Loc.T("新しいパスワードを2回入力してください。以前のパスワードでは開けなくなります。"),
                Loc.T("新しいパスワード"), Loc.T("設定する"), confirm: true, advice: CryptDriveWindow.PasswordAdvice,
                verify: chosen => Attempt(() => NativeUnlock.SetNewPassword(vault, chosen), Loc.T("パスワードを設定できませんでした。")),
                verifying: Loc.T("設定中…"), windowTitle: $"CryptDrive - {vault.Name}", automationId: "VaultNewPassword") is null) return;
        Dialogs.Message(owner, Loc.T("新しいパスワードを設定しました"), NewPasswordDone(vault));
    }

    /// <summary>What is said once a new password is set (changed, or set with the recovery key).</summary>
    public static string NewPasswordDone(VaultProfile vault) =>
        Loc.F("次回から「{0}」は新しいパスワードで解錠します。Cryptomator でも新しいパスワードで開けます。", vault.Name);
}
