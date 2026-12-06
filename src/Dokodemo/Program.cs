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

        // 省電力の速度制限を受けると入力フックの応答が遅れ、Windows にフックを外されることがある
        Native.OptOutOfPowerThrottling();
        ApplicationConfiguration.Initialize();
        try
        {
            Application.Run(new TrayApp());
        }
        catch (Exception ex)
        {
            MessageBox.Show($"起動できませんでした。\n\n{ex.Message}", "Dokodemo", MessageBoxButtons.OK, MessageBoxIcon.Error);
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
