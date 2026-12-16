namespace Dokodemo;

/// <summary>
/// 操作する側で、マウスの細かい動きをまとめて送る。
/// 高速なマウス (1 秒に 1000 回報告するものなど) の動きを 1 回ずつ送ると、
/// 小さなパケットが大量に流れ、通話など同じ回線を使うほかの通信と取り合いになる。
/// また相手PCでも、動き 1 回ごとに入力の再現と、ほかのアプリの入力フックの呼び出しが起きる。
/// そこで、前回送ってから IntervalMs 経つまでは移動量を足し合わせておき、まとめて送る。
/// 動き始めは待たずにすぐ送るので、反応は遅れない。
/// 回線が混んでいる (問い合わせの往復が遅い) ときは、間隔を広げてさらに減らす。
///
/// スレッドに安全ではない。呼ぶ側でロックする。
/// </summary>
internal sealed class MoveCoalescer
{
    /// <summary>回線が空いているときの送る間隔。125Hz のマウス (8ms ごと) は 1 回ずつそのまま送れる。</summary>
    public const int FastIntervalMs = 6;
    /// <summary>回線がやや混んでいるとき (およそ 60 回/秒)。</summary>
    public const int BusyIntervalMs = 16;
    /// <summary>回線がとても混んでいるとき (およそ 30 回/秒)。</summary>
    public const int CongestedIntervalMs = 33;

    int _dx, _dy;
    long _lastSent = long.MinValue / 2;

    public int IntervalMs { get; set; } = FastIntervalMs;

    public bool HasPending => _dx != 0 || _dy != 0;

    /// <summary>移動量を足す。送るときなら true と、送る移動量を返す。</summary>
    public bool Add(int dx, int dy, long nowMs, out int sendX, out int sendY)
    {
        _dx += dx;
        _dy += dy;
        return Flush(nowMs, out sendX, out sendY);
    }

    /// <summary>たまっている移動量があり、前回から間隔が空いていれば取り出す (止まったあとの残りを送るため、定期的に呼ぶ)。</summary>
    public bool Flush(long nowMs, out int sendX, out int sendY)
    {
        if (!HasPending || nowMs - _lastSent < IntervalMs)
        {
            sendX = sendY = 0;
            return false;
        }
        _lastSent = nowMs;
        return TakeAll(out sendX, out sendY);
    }

    /// <summary>間隔に関係なく、たまっている移動量をすべて取り出す (クリックやキーの前に、位置を先に合わせるため)。</summary>
    public bool TakeAll(out int sendX, out int sendY)
    {
        sendX = _dx;
        sendY = _dy;
        _dx = _dy = 0;
        return sendX != 0 || sendY != 0;
    }

    public void Reset()
    {
        _dx = _dy = 0;
        _lastSent = long.MinValue / 2;
    }

    /// <summary>問い合わせの往復時間 (平均) から、送る間隔を決める。</summary>
    public static int IntervalFor(double rttMs) => rttMs switch
    {
        < 50 => FastIntervalMs,
        < 150 => BusyIntervalMs,
        _ => CongestedIntervalMs,
    };
}
