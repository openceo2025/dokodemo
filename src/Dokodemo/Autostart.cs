using Microsoft.Win32;

namespace Dokodemo;

/// <summary>
/// 「Windows の起動時に自動で起動する」。HKCU の Run キーに exe の場所を書く。
/// Windows がサインイン時に起動するのは、次の両方がそろったときだけ:
/// Run の値が今ある exe を指していること、タスク マネージャーや設定アプリの「スタートアップ」で
/// 無効にされていないこと (StartupApproved\Run の値)。
/// </summary>
internal static class Autostart
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
    const string ValueName = "Dokodemo";

    /// <summary>StartupApproved で「有効」を表す値 (タスク マネージャーで有効にしたときと同じもの)。</summary>
    static readonly byte[] ApprovedEnabled = [2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>サインイン時に起動される状態か (設定画面のチェックの初期値)。</summary>
    public static bool IsEnabled()
    {
        using var run = Registry.CurrentUser.OpenSubKey(RunKey);
        if (run?.GetValue(ValueName) is not string)
            return false;
        using var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey);
        return IsApproved(approved?.GetValue(ValueName) as byte[]);
    }

    /// <summary>
    /// オンにするときは、値があっても毎回書き直す (exe の場所が変わっていたり、
    /// タスク マネージャーで無効にされていたりすると、値があるだけでは起動しないため)。
    /// </summary>
    public static void Set(bool enabled)
    {
        string? exe = Environment.ProcessPath;
        if (enabled && exe != null)
        {
            using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
                run.SetValue(ValueName, Command(exe));
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
            {
                if (approved != null && !IsApproved(approved.GetValue(ValueName) as byte[]))
                    approved.SetValue(ValueName, ApprovedEnabled, RegistryValueKind.Binary);
            }
            Unblock(exe);
        }
        else if (!enabled)
        {
            using (var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true))
                run?.DeleteValue(ValueName, throwOnMissingValue: false);
            using (var approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, writable: true))
                approved?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
    }

    /// <summary>
    /// 起動したときに呼ぶ。自動起動がオンで、登録された場所が今動いている exe と違えば (exe を移した・
    /// 新しい版を別の名前で保存したなど)、今の exe に合わせる。古い場所のままだと次のサインインで起動しないため。
    /// タスク マネージャーで無効にされている場合は、利用者が選んだことなのでそのままにする。
    /// </summary>
    public static void Repair()
    {
        string? exe = Environment.ProcessPath;
        if (exe == null || IsTemporary(exe, Path.GetTempPath()))
            return; // ZIP の中から直接開いたときなど。消える場所を登録しない
        using var run = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (run?.GetValue(ValueName) is not string registered || PointsTo(registered, exe))
            return;
        run.SetValue(ValueName, Command(exe));
    }

    /// <summary>Run に書く値。空白を含む場所でも動くよう引用符で囲む。</summary>
    public static string Command(string exePath) => $"\"{exePath}\"";

    /// <summary>Run の値が、この exe を指しているか。大文字小文字と引用符の有無は区別しない。</summary>
    public static bool PointsTo(string registered, string exePath)
    {
        string path = registered.Trim();
        if (path.StartsWith('"'))
        {
            int end = path.IndexOf('"', 1);
            path = end > 0 ? path[1..end] : path[1..];
        }
        return SamePath(path, exePath);
    }

    /// <summary>
    /// StartupApproved\Run の値が「有効」か。値がなければ有効。先頭のバイトが奇数 (03 など) なら
    /// 無効 (タスク マネージャーで無効にしたときは 03 と無効にした日時が入る)。
    /// </summary>
    public static bool IsApproved(byte[]? data) => data is not { Length: > 0 } || (data[0] & 1) == 0;

    /// <summary>一時フォルダーの中の exe か (ZIP を展開せずに開いたときはここから動く)。</summary>
    public static bool IsTemporary(string exePath, string tempDir)
    {
        try
        {
            string dir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(tempDir)) + Path.DirectorySeparatorChar;
            return Path.GetFullPath(exePath).StartsWith(dir, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }

    static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// インターネットから入手した印 (Zone.Identifier) を外す。プロパティの「許可する」と同じ。
    /// 印が付いたままだと、サインイン時の起動で確認の画面が出て止まることがある。
    /// 利用者が自分で起動して自動起動をオンにした exe だけに行う。
    /// </summary>
    static void Unblock(string exePath)
    {
        try
        {
            File.Delete(exePath + ":Zone.Identifier");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // 外せなくても自動起動の登録はできている
        }
    }
}
