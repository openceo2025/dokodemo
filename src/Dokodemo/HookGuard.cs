namespace Dokodemo;

public enum HookAction
{
    None,
    /// <summary>入力フックを付け直す。</summary>
    Refresh,
    /// <summary>付け直しても入力がフックを通らない。操作をやめてカーソルを手元に戻す。</summary>
    Reclaim,
}

/// <summary>
/// 入力フックの見張りの判断 (見張りのスレッドから 200ms ごとに呼ぶ)。
///
/// 入力がフックを通らずに届いた (missed) ときは、Windows にフックを外されたとみなして付け直す。
/// 相手を操作している間は、キーボードのフックだけ外れても気づけるよう定期的にも付け直す。
///
/// 付け直したあとも入力がフックを通らないときは、付け直しでは直らない原因
/// (このPCで管理者として動いている画面が前面にあり、キーボードの入力を受け取れない、など) がある。
/// そのまま相手を操作し続けると、キーボードが相手に届かず、強制復帰キーも効かないので、手元に戻す。
/// </summary>
public sealed class HookGuard
{
    public const int PeriodicMs = 3000;
    /// <summary>入力の取りこぼしで付け直すときの、前回の付け直しからの最短間隔。</summary>
    public const int MinGapMs = 1000;
    /// <summary>付け直しが効くまでの猶予。これより後にまた取りこぼしたら、付け直しでは直らないとみなす。</summary>
    public const int SettleMs = 300;
    /// <summary>この時間内に取りこぼしが 2 回あれば手元に戻す。</summary>
    public const int RepeatWindowMs = 10_000;

    long _lastRefresh = long.MinValue / 2;
    long? _firstMissed;

    public HookAction Next(long now, bool missed, bool controlling)
    {
        if (!controlling)
            _firstMissed = null;
        if (missed)
        {
            if (controlling)
            {
                if (_firstMissed is long first && now - first <= RepeatWindowMs && now - _lastRefresh >= SettleMs)
                {
                    _firstMissed = null;
                    return HookAction.Reclaim;
                }
                if (_firstMissed is not long f || now - f > RepeatWindowMs)
                    _firstMissed = now;
            }
            if (now - _lastRefresh >= MinGapMs)
            {
                _lastRefresh = now;
                return HookAction.Refresh;
            }
            return HookAction.None;
        }
        if (controlling && now - _lastRefresh >= PeriodicMs)
        {
            _lastRefresh = now;
            return HookAction.Refresh;
        }
        return HookAction.None;
    }
}
