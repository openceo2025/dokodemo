namespace Dokodemo;

internal static class Program
{
    /// <summary>管理者として起動し直したときに付ける引数。前のプロセスが終わるのを待ってから起動する。</summary>
    public const string RestartedArg = "--restarted";

    [STAThread]
    static void Main(string[] args)
    {
        using var mutex = new Mutex(true, @"Local\Dokodemo.SingleInstance", out bool created);
        if (!created && args.Contains(RestartedArg))
            created = WaitFor(mutex);
        if (!created)
        {
            MessageBox.Show("Dokodemo はすでに起動しています。タスクトレイのアイコンから操作してください。", "Dokodemo",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        DiagLog.Start();
        DiagLog.Write($"起動 v{typeof(Program).Assembly.GetName().Version} (管理者: {(IsElevated ? "はい" : "いいえ")}, {Environment.OSVersion})");

        // 省電力の速度制限を受けると入力フックの応答が遅れ、Windows にフックを外されることがある
        Native.OptOutOfPowerThrottling();
        // ガベージコレクションで全体が止まる時間を短くする (止まっている間に入力フックの応答が遅れると、Windows に外される)
        System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new TrayApp());
        }
        catch (Exception ex)
        {
            DiagLog.Write($"起動できなかった: {ex}");
            DiagLog.Flush();
            MessageBox.Show($"起動できませんでした。\n\n{ex.Message}", "Dokodemo", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    static bool IsElevated
    {
        get
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(identity).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    static bool WaitFor(Mutex mutex)
    {
        try
        {
            return mutex.WaitOne(TimeSpan.FromSeconds(10));
        }
        catch (AbandonedMutexException)
        {
            return true; // 前のプロセスが解放せずに終わった。持ち主はこちらになっている
        }
    }
}
