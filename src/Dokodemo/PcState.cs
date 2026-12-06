namespace Dokodemo;

/// <summary>
/// PCが操作を受け付けられない理由。Ready (0) なら操作できる。
/// 両方のPCが自分の状態を相手に知らせ合い、操作する側は相手が Ready のときだけカーソルを渡す。
/// </summary>
[Flags]
public enum PcState : byte
{
    Ready = 0,
    /// <summary>画面スリープでディスプレイがオフ。</summary>
    DisplayOff = 1,
    ScreenSaver = 2,
    /// <summary>ロックされている (Win+L、時間経過でのロックなど)。</summary>
    Locked = 4,
    /// <summary>Ctrl+Alt+Del、UAC、パスワード入力などの保護された画面。ほかのPCからは操作できない。</summary>
    SecureScreen = 8,
    /// <summary>スリープに入るところ。</summary>
    Suspending = 16,
    /// <summary>相手からまだ状態が届いていない。</summary>
    Unknown = 128,
}

public static class PcStates
{
    const PcState Dark = PcState.DisplayOff | PcState.ScreenSaver;
    const PcState Unusable = PcState.Locked | PcState.SecureScreen | PcState.Suspending | PcState.Unknown;

    /// <summary>画面を点ければ操作できるようになる状態か (ロックやスリープではなく、画面が消えているだけ)。</summary>
    public static bool CanWake(PcState s) => (s & Dark) != 0 && (s & Unusable) == 0;

    static bool IsLocked(PcState s) => (s & (PcState.Locked | PcState.SecureScreen)) != 0;

    /// <summary>トレイに出す短い説明。Ready と Unknown は null。</summary>
    public static string? Describe(PcState s)
    {
        if (s == PcState.Ready || (s & PcState.Unknown) != 0)
            return null;
        if ((s & PcState.Suspending) != 0)
            return "スリープ中";
        if (IsLocked(s))
            return "ロック中";
        return "画面オフ";
    }

    /// <summary>相手PCへ移ろうとしたが、相手が操作を受け付けられなかったときの通知。</summary>
    public static string BlockedNotice(PcState s)
    {
        if ((s & PcState.Suspending) != 0)
            return "相手PCがスリープに入るところのため、移動できません。";
        if (IsLocked(s))
            return "相手PCがロック中 (またはパスワード入力などの画面) のため、移動できません。"
                + "この画面は Windows の仕組み上ほかのPCから操作できないので、相手PC本体でサインインしてください。";
        return "相手PCの画面がオフになっているため、画面を点けています。点いたらそのまま移動できます。";
    }

    /// <summary>相手PCを操作している途中で、相手が操作を受け付けられなくなったときの通知。</summary>
    public static string ReturnedNotice(PcState s)
    {
        if ((s & PcState.Suspending) != 0)
            return "相手PCがスリープに入るため、カーソルをこのPCに戻しました。";
        if (IsLocked(s))
            return "相手PCがロック画面やパスワード入力などの保護された画面になったため、カーソルを戻しました。"
                + "この画面は Windows の仕組み上、ほかのPCからは操作できません。相手PC本体のキーボードとマウスで操作してください。";
        return "相手PCの画面がオフになったため、カーソルをこのPCに戻しました。";
    }
}
