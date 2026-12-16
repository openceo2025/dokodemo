namespace Dokodemo;

/// <summary>
/// 操作している間、相手PCが本当に入力を受け取って処理しているかを確かめる。
/// 操作する側は一定間隔で番号付きの問い合わせ (Probe) を送り、相手は「操作されている状態で」
/// それを処理したときだけ同じ番号を返す。返事が一定時間来なければ、相手が固まっている・
/// 操作されていない (状態が食い違った) とみなしてカーソルを手元に戻す。
/// 通信路の生存確認 (Ping) と違い、相手の入力処理まで届いているかを見る。
/// </summary>
internal sealed class ProbeTracker
{
    public const int IntervalMs = 500;
    public const int LimitMs = 3000;
    const int Slots = 64;

    readonly object _gate = new();
    readonly long[] _sentAt = new long[Slots];
    uint _seq, _acked, _sessionFirst = 1;
    long _lastSent;
    bool _sentInSession;

    /// <summary>新しく操作を始めた。前の操作中に送った問い合わせへの返事は数えない。</summary>
    public void BeginSession()
    {
        lock (_gate)
        {
            _sessionFirst = _seq + 1;
            _acked = _seq;
            _sentInSession = false;
        }
    }

    /// <summary>送るべきときは次の番号を返す (送った時刻として記録する)。</summary>
    public uint? Next(long now)
    {
        lock (_gate)
        {
            if (_sentInSession && now - _lastSent < IntervalMs)
                return null;
            // 返事が来ないまま溜まりすぎたら送らない (どのみち LimitMs で戻る)
            if (_seq - _acked >= Slots - 4)
                return null;
            _seq++;
            _sentAt[_seq % Slots] = now;
            _lastSent = now;
            _sentInSession = true;
            return _seq;
        }
    }

    /// <summary>返事を受け取った。今の操作中に送ったものなら true。</summary>
    public bool Ack(uint seq) => Ack(seq, 0, out _);

    /// <summary>返事を受け取った。今の操作中に送ったものなら true と、往復にかかった時間を返す。</summary>
    public bool Ack(uint seq, long now, out long rttMs)
    {
        lock (_gate)
        {
            rttMs = 0;
            if (seq < _sessionFirst || seq > _seq)
                return false;
            // 溜まりすぎて上書きされた記録は使わない
            if (_seq - seq < Slots)
                rttMs = Math.Max(0, now - _sentAt[seq % Slots]);
            if (seq > _acked)
                _acked = seq;
            return true;
        }
    }

    /// <summary>まだ返事のない問い合わせのうち、最も古いものが LimitMs を超えているか。</summary>
    public bool Overdue(long now)
    {
        lock (_gate)
        {
            if (_acked >= _seq)
                return false;
            return now - _sentAt[(_acked + 1) % Slots] > LimitMs;
        }
    }
}
