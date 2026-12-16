using System.Diagnostics;

namespace Dokodemo;

public enum Mode
{
    /// <summary>このPCは自分の入力で動いている。</summary>
    Idle,
    /// <summary>このPCのマウス・キーボードで相手PCを操作している。</summary>
    Controlling,
    /// <summary>相手PCから操作されている。</summary>
    Controlled,
}

/// <summary>
/// カーソルがどちらのPCにあるかを管理し、入力の横取り・転送・再現を行う。
///
/// 操作側 (Controlling) ではカーソルを画面中央に固定して見えなくし、
/// フックで得た移動量をそのまま相手に送る。
/// 操作される側は、操作側の設定した辺の反対側から同じ通過範囲で出てきて、
/// その範囲から外へ押し出されたら Leave を返して操作を戻す。
///
/// 操作する側が戻れなくならないための仕組み:
///   ・両方のPCが自分の状態 (画面オフ・ロック・スリープなど) を知らせ合い、
///     相手が操作を受け付けられないときはカーソルを渡さない。操作中にそうなったらすぐ手元に戻す
///   ・画面がオフなだけなら、端に当てたときに相手の画面を点けに行く
///   ・操作中は相手が入力を処理しているかを問い合わせ続け、返事がなければ手元に戻す
///   ・見張りは UI とは別の専用スレッドで動かす (TrayApp)。UI が固まっても戻れる
/// </summary>
internal sealed class Switcher
{
    /// <summary>カーソルが着いた直後にすぐ戻ってしまわないための猶予。</summary>
    const int ArrivalGuardMs = 300;
    /// <summary>相手から何も届かない時間がこれを超えたら、通信が途切れたとみなす。</summary>
    const int SilenceLimitMs = 3000;
    /// <summary>自分の状態は変わったときにすぐ、変わらなくてもこの間隔で相手に知らせる。</summary>
    const int StatusIntervalMs = 1000;
    /// <summary>端に当て続けているとき、相手の画面を点けに行く・通知を出す間隔。</summary>
    const int BlockedIntervalMs = 2000;
    /// <summary>操作を始めてこの時間内に戻されたら「入れなかった」として知らせる。</summary>
    const int EnteringMs = 1500;
    /// <summary>手元の入力が続いている間、この間隔で画面オフまでの時間を先送りする。</summary>
    const int KeepAwakeIntervalMs = 10_000;

    /// <summary>Reclaim の理由: 利用者の操作 (強制復帰キーなど)。</summary>
    const byte ReasonUser = 0;
    /// <summary>Reclaim の理由: 操作される側が操作を受け付けられない状態になった (状態を添える)。</summary>
    const byte ReasonNotReady = 1;

    readonly PeerLink _link;
    readonly ClipboardSync _clip;
    readonly Control _ui;
    readonly CursorHider _hider;
    readonly InputInjector _injector = new();
    readonly ReclaimHotkey _hotkey = new();
    readonly ProbeTracker _probes = new();
    readonly object _gate = new();

    // 操作中に相手へ送るマウスの動きをまとめる。送る順番が入れ替わらないよう、
    // 操作中の入力 (動き・ボタン・ホイール・キー) は _sendGate の中で積む
    readonly object _sendGate = new();
    readonly MoveCoalescer _moves = new();
    double _rttAvg = -1;

    // 入力フックを使わずに強制復帰キーを見つける (見張りの速いスレッドだけで触る)
    readonly HotkeyPoller _poller = new();
    bool _pollerActive;
    readonly object _statusGate = new();

    // フックのスレッドとネットワークのスレッドの両方から触るのでロックする
    readonly object _keysGate = new();
    readonly HashSet<int> _localKeys = new();  // 横取りを始める前からこのPCで押されていたキー

    volatile EdgeGeometry _geometry;
    volatile EdgeGeometry? _session;  // 操作されている間だけ使う、相手の設定から作った形
    volatile Mode _mode = Mode.Idle;
    volatile bool _canControl;
    Point _park;
    long _guardUntil;
    long _controlStart;
    int _localButtons;

    // このPC自身の状態 (電源・ロックの通知で更新)
    volatile bool _displayOff, _locked, _suspending;
    PcState _sentState = PcState.Unknown;
    long _statusSentAt;

    // 相手PCの状態 (相手から届いたもの)
    volatile PcState _peerState = PcState.Unknown;
    long _blockedAt;
    long _wokeAt;

    // 手元の入力を相手へ送った (操作側)、または相手からの入力を再現した (操作される側) 時刻
    long _lastActivity;
    long _keptAwakeAt;

    // 操作される側で、自分が動かしたカーソル位置を覚えておく (ネットワークのスレッドだけで触る)。
    // SendInput 直後の GetCursorPos はまだ古い位置を返すことがあり、それを基準にすると動きが欠けて引っかかる
    Point _virtualPos;
    readonly Point[] _recentInjected = new Point[16];
    int _recentIndex;

    public event Action? ModeChanged;
    /// <summary>相手PCの状態 (画面オフ・ロックなど) が変わった。</summary>
    public event Action? PeerStateChanged;
    /// <summary>通信が途切れて自動で戻ったときなど、利用者に知らせたいこと。</summary>
    public event Action<string>? Notice;

    public Switcher(PeerLink link, ClipboardSync clip, Control ui, CursorHider hider, EdgeGeometry geometry)
    {
        _link = link;
        _clip = clip;
        _ui = ui;
        _hider = hider;
        _geometry = geometry;
    }

    public Mode Mode => _mode;

    public PcState PeerState => _peerState;

    /// <summary>
    /// このPCが操作する側になれるか。相手PCのIPを設定したPCだけが操作する側になる。
    /// IP を入れていない (操作される側専用の) PCで、自分のマウスが画面の端に触れても相手を操作し始めないようにする。
    /// </summary>
    public bool CanControl
    {
        get => _canControl;
        set => _canControl = value;
    }

    public EdgeGeometry Geometry
    {
        get => _geometry;
        set => _geometry = value;
    }

    // ───────── フックからの呼び出し (フック専用スレッド) ─────────

    public bool OnMouse(int message, Point pt, uint mouseData)
    {
        if (_mode == Mode.Controlling)
            return ForwardMouse(message, pt, mouseData);

        switch (message)
        {
            case Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN:
                _localButtons++;
                break;
            case Native.WM_LBUTTONUP or Native.WM_RBUTTONUP or Native.WM_MBUTTONUP or Native.WM_XBUTTONUP:
                _localButtons = Math.Max(0, _localButtons - 1);
                break;
            case Native.WM_MOUSEMOVE:
                // ボタンを押したまま (ドラッグ中) は越えない
                if (_localButtons != 0 || !_link.IsConnected || Environment.TickCount64 < Interlocked.Read(ref _guardUntil))
                    break;
                if (_mode == Mode.Idle && _canControl && _geometry.TryExit(pt) is double t)
                {
                    if (_peerState == PcState.Ready)
                    {
                        BeginControlling(t);
                        return true;
                    }
                    // 相手が画面オフ・ロック中などで操作を受け付けられないときは渡さない (角と同じく端で止まる)
                    OnBlockedAtEdge();
                    break;
                }
                // 操作されている最中に、このPC自身のマウスで通過範囲から出た → 相手へ返す
                if (_mode == Mode.Controlled && _session?.TryExit(pt) is double back)
                    ReturnToPeer(back);
                break;
        }
        return false;
    }

    public bool OnKey(int vk, int scan, bool up, bool extended)
    {
        if (_hotkey.Process(vk, up))
        {
            switch (_mode)
            {
                case Mode.Controlling:
                    _ = Task.Run(() => Reclaim(null, "強制復帰キー"));
                    return true;
                case Mode.Controlled:
                    _ = Task.Run(() =>
                    {
                        DiagLog.Write("強制復帰キーで、操作されている状態をやめた");
                        ReleaseFromControlled();
                    });
                    return true;
            }
        }

        if (_mode != Mode.Controlling)
        {
            lock (_keysGate)
            {
                if (up)
                    _localKeys.Remove(vk);
                else
                    _localKeys.Add(vk);
            }
            return false;
        }

        lock (_keysGate)
        {
            // 横取り前から押されていたキーを離したときは、このPCに離させる
            if (up && _localKeys.Remove(vk))
                return false;
        }
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
        if (KeyMapping.ForRemote(vk, scan, extended) is RemoteKey key)
            SendInOrder(Protocol.Key(key, up));
        return true;
    }

    bool ForwardMouse(int message, Point pt, uint mouseData)
    {
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
        switch (message)
        {
            case Native.WM_MOUSEMOVE:
                int dx = pt.X - _park.X, dy = pt.Y - _park.Y;
                if (dx != 0 || dy != 0)
                {
                    // 細かい動きはまとめて送る (MoveCoalescer)。動き始めはすぐ送る
                    lock (_sendGate)
                    {
                        if (_moves.Add(dx, dy, NowMs, out int sx, out int sy))
                            _link.Send(Protocol.MouseMove(sx, sy));
                    }
                }
                break;
            case Native.WM_LBUTTONDOWN: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Left, true)); break;
            case Native.WM_LBUTTONUP: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Left, false)); break;
            case Native.WM_RBUTTONDOWN: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Right, true)); break;
            case Native.WM_RBUTTONUP: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Right, false)); break;
            case Native.WM_MBUTTONDOWN: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Middle, true)); break;
            case Native.WM_MBUTTONUP: SendInOrder(Protocol.MouseButtonMsg(MouseButton.Middle, false)); break;
            case Native.WM_XBUTTONDOWN or Native.WM_XBUTTONUP:
                var x = (mouseData >> 16) == 1 ? MouseButton.X1 : MouseButton.X2;
                SendInOrder(Protocol.MouseButtonMsg(x, message == Native.WM_XBUTTONDOWN));
                break;
            case Native.WM_MOUSEWHEEL or Native.WM_MOUSEHWHEEL:
                SendInOrder(Protocol.MouseWheel((short)(mouseData >> 16), message == Native.WM_MOUSEHWHEEL));
                break;
        }
        return true;
    }

    /// <summary>まだ送っていないマウスの動きを先に送ってから送る (クリックが動く前の位置で起きないように)。</summary>
    void SendInOrder(byte[] frame)
    {
        lock (_sendGate)
        {
            if (_moves.TakeAll(out int sx, out int sy))
                _link.Send(Protocol.MouseMove(sx, sy));
            _link.Send(frame);
        }
    }

    /// <summary>細かい間隔を測れる時計 (ミリ秒)。Environment.TickCount64 は 15ms 刻みのことがあり、まとめる間隔には粗い。</summary>
    static long NowMs => Stopwatch.GetTimestamp() / (Stopwatch.Frequency / 1000);

    /// <summary>
    /// 見張りの速いスレッドから短い間隔で呼ばれる。操作中だけ働く。
    /// ・まとめて送るために残っているマウスの動きを送る (止まったあとの最後の動き)
    /// ・入力フックを使わずに強制復帰キーを見つける (フックにキーボードの入力が届かなくなっても戻れるように)
    /// </summary>
    public void Pump()
    {
        if (_mode != Mode.Controlling)
        {
            _pollerActive = false;
            return;
        }
        lock (_sendGate)
        {
            if (_moves.Flush(NowMs, out int sx, out int sy))
                _link.Send(Protocol.MouseMove(sx, sy));
        }
        if (!_pollerActive)
        {
            _poller.Reset();
            _pollerActive = true;
        }
        if (_poller.Poll(Native.IsKeyDown, Environment.TickCount64))
            Reclaim(null, "強制復帰キー (キーの状態の見張りで検出)");
    }

    /// <summary>
    /// 付け直しても入力が入力フックを通らない (見張りが判断)。キーボードが相手に届かず、
    /// 強制復帰キーも効かなくなっているおそれがあるので、操作をやめて手元に戻す。
    /// </summary>
    public void ReclaimInputLost()
    {
        if (_mode != Mode.Controlling)
            return;
        var fg = Native.ForegroundDescription();
        bool elevated = fg.Contains("管理者: はい") || fg.Contains("管理者: おそらくはい");
        var notice = "キーボードの入力を相手PCへ送れなくなったため、カーソルをこのPCに戻しました。";
        if (elevated)
            notice += "このPCで管理者として動いている画面が前面にあると送れません。Dokodemo を「管理者として実行し直す」と送れるようになります。";
        Reclaim(notice, "入力がフックを通らない (付け直しても直らない)。" + fg);
    }

    /// <summary>相手が操作を受け付けられないのに端へ当てた。画面オフなら点けに行き、理由を知らせる。</summary>
    void OnBlockedAtEdge()
    {
        var peer = _peerState;
        if ((peer & PcState.Unknown) != 0)
            return; // つながった直後で、まだ状態が届いていない
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _blockedAt) < BlockedIntervalMs)
            return;
        Interlocked.Exchange(ref _blockedAt, now);
        if (PcStates.CanWake(peer))
            _link.Send(Protocol.Empty(MsgType.Wake));
        Notice?.Invoke(PcStates.BlockedNotice(peer));
    }

    void BeginControlling(double t)
    {
        lock (_gate)
        {
            if (_mode != Mode.Idle)
                return;
            _mode = Mode.Controlling;
        }
        Interlocked.Exchange(ref _controlStart, Environment.TickCount64);
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
        lock (_sendGate)
            _moves.Reset();
        _probes.BeginSession();
        DiagLog.Write("相手PCの操作を始めた");
        var g = _geometry;
        _park = HomePoint(g);
        Native.SetCursorPos(_park.X, _park.Y);
        _link.Send(Protocol.Enter(t, g.Side, g.Start, g.End));
        var park = _park;
        _ui.BeginInvoke(() =>
        {
            if (_mode != Mode.Controlling)
                return;
            _hider.ShowAt(park);
            Native.SetCursorPos(park.X, park.Y);
        });
        _clip.OnCursorLeft();
        ModeChanged?.Invoke();
    }

    /// <summary>このPCの主画面の中央。操作中にカーソルを置いておく場所で、強制的に戻るときもここへ戻す。</summary>
    static Point HomePoint(EdgeGeometry g)
    {
        var primary = Screen.PrimaryScreen?.Bounds ?? g.Monitors[0];
        return new Point(primary.Left + primary.Width / 2, primary.Top + primary.Height / 2);
    }

    /// <summary>操作をやめてこのPCにカーソルを戻す。</summary>
    void EndControllingAt(Point p)
    {
        _ui.BeginInvoke(_hider.HideCursorCover);
        Native.SetCursorPos(p.X, p.Y);
        Interlocked.Exchange(ref _guardUntil, Environment.TickCount64 + ArrivalGuardMs);
        _clip.OnCursorArrived();
        ModeChanged?.Invoke();
    }

    /// <summary>
    /// 操作をやめてカーソルを手元 (画面中央) に戻す。強制復帰キー・通信の途切れ・相手の状態の変化などで呼ばれる。
    /// どのスレッドから呼んでもよく、UI スレッドが固まっていても戻れる (カーソルを隠す窓だけは UI スレッドで消す)。
    /// </summary>
    void Reclaim(string? notice, string why)
    {
        lock (_gate)
        {
            if (_mode != Mode.Controlling)
                return;
            _mode = Mode.Idle;
        }
        DiagLog.Write($"カーソルをこのPCに戻した: {why}");
        _link.Send(Protocol.Reclaim(ReasonUser));
        // 操作中に画面の構成が変わっていても画面内に戻れるよう、戻り先はその時点で計算し直す
        EndControllingAt(HomePoint(_geometry));
        if (notice != null)
            Notice?.Invoke(notice);
    }

    /// <summary>操作される側から操作をやめ、操作側のPCへカーソルを返す。</summary>
    void ReleaseFromControlled(byte reason = ReasonUser, PcState state = PcState.Ready)
    {
        if (!LeaveControlled())
            return;
        _link.Send(Protocol.Reclaim(reason, state));
    }

    bool JustEntered => Environment.TickCount64 - Interlocked.Read(ref _controlStart) < EnteringMs;

    /// <summary>
    /// 見張り。UI とは別の専用スレッドから 200ms ごとに呼ばれる。silenceMs は相手から最後に何か届いてからの時間。
    /// ・自分の状態を相手に知らせる
    /// ・操作中: 通信の途切れ、相手の無応答、このPC自身の画面オフ・ロック・スリープで手元に戻す
    /// ・操作されている側: 通信の途切れ、画面オフ・ロック・保護された画面で操作を返す
    /// </summary>
    public void Tick(long silenceMs)
    {
        long now = Environment.TickCount64;
        var local = LocalState();
        PublishState(local, now, force: false);

        switch (_mode)
        {
            case Mode.Controlling:
                if (silenceMs > SilenceLimitMs)
                    Reclaim("相手PCとの通信が途切れたため、カーソルをこのPCに戻しました。", $"通信が {silenceMs} ms 途切れた");
                else if (_probes.Overdue(now))
                    Reclaim("相手PCが応答しないため、カーソルをこのPCに戻しました。", "相手が問い合わせに応答しない");
                else if (local != PcState.Ready)
                    Reclaim(null, $"このPCの状態: {local}"); // このPC自身が画面オフ・ロック・スリープ (ふたを閉じたなど) → 手元に戻しておく
                else
                {
                    if (_probes.Next(now) is uint seq)
                        _link.Send(Protocol.Probe(seq));
                    KeepParked();
                    KeepAwake(now);
                }
                break;
            case Mode.Controlled:
                if (silenceMs > SilenceLimitMs)
                {
                    DiagLog.Write($"通信が {silenceMs} ms 途切れたため、操作されている状態をやめた");
                    LeaveControlled();
                }
                else if (local != PcState.Ready)
                    ReleaseFromControlled(ReasonNotReady, local);
                else
                    KeepAwake(now);
                break;
        }
    }

    /// <summary>操作中、何かの拍子にカーソルが固定位置からずれていたら戻す (移動量の基準がずれないように)。</summary>
    void KeepParked()
    {
        var p = _park;
        if (Native.CursorPos() != p)
            Native.SetCursorPos(p.X, p.Y);
    }

    /// <summary>
    /// 入力が続いている間は画面オフまでの時間を先送りする。
    /// 操作側では入力を横取りしているため、使っているのに手元の画面が消えて戻されてしまうのを防ぐ。
    /// </summary>
    void KeepAwake(long now)
    {
        if (now - Interlocked.Read(ref _lastActivity) > 2000 || now - _keptAwakeAt < KeepAwakeIntervalMs)
            return;
        _keptAwakeAt = now;
        Native.SetThreadExecutionState(Native.ES_DISPLAY_REQUIRED);
    }

    PcState LocalState()
    {
        var s = PcState.Ready;
        if (_displayOff)
            s |= PcState.DisplayOff;
        if (Native.ScreenSaverRunning())
            s |= PcState.ScreenSaver;
        if (_locked)
            s |= PcState.Locked;
        if (!Native.InputDesktopAccessible())
            s |= PcState.SecureScreen;
        if (_suspending)
            s |= PcState.Suspending;
        return s;
    }

    void PublishState(PcState state, long now, bool force)
    {
        if (!_link.IsConnected)
            return;
        lock (_statusGate)
        {
            if (!force && state == _sentState && now - _statusSentAt < StatusIntervalMs)
                return;
            _sentState = state;
            _statusSentAt = now;
            // ロックの中で積むので、ほかのスレッドが送る状態と順番が入れ替わらない
            _link.Send(Protocol.Status(state));
        }
    }

    // ───────── このPCの電源・ロックの通知 (UI スレッド) ─────────

    public void SetDisplayOn(bool on)
    {
        _displayOff = !on;
        OnLocalStateChanged();
    }

    public void SetLocked(bool locked)
    {
        _locked = locked;
        OnLocalStateChanged();
    }

    public void SetSuspending(bool suspending)
    {
        _suspending = suspending;
        OnLocalStateChanged();
    }

    /// <summary>このPCの画面の構成が変わった。操作中なら、固定位置が画面外になりうるので手元に戻す。</summary>
    public void OnLocalLayoutChanged()
    {
        if (_mode == Mode.Controlling)
            Reclaim(null, "このPCの画面の構成が変わった");
    }

    void OnLocalStateChanged()
    {
        var local = LocalState();
        PublishState(local, Environment.TickCount64, force: true);
        if (local == PcState.Ready)
            return;
        if (_mode == Mode.Controlling)
            Reclaim(null, $"このPCの状態: {local}");
        else if (_mode == Mode.Controlled)
        {
            DiagLog.Write($"このPCの状態 ({local}) のため、操作されている状態をやめた");
            ReleaseFromControlled(ReasonNotReady, local);
        }
    }

    void ReturnToPeer(double t)
    {
        if (!LeaveControlled())
            return;
        _link.Send(Protocol.Position(MsgType.Leave, t));
    }

    bool LeaveControlled()
    {
        lock (_gate)
        {
            if (_mode != Mode.Controlled)
                return false;
            _mode = Mode.Idle;
        }
        _session = null;
        _injector.ReleaseAll();
        _clip.OnCursorLeft();
        ModeChanged?.Invoke();
        return true;
    }

    // ───────── 相手からのメッセージ (ネットワークのスレッド) ─────────

    public void OnConnected() => PublishState(LocalState(), Environment.TickCount64, force: true);

    public void OnMessage(MsgType type, byte[] payload)
    {
        switch (type)
        {
            case MsgType.Enter:
                OnEnter(Protocol.ReadEnter(payload));
                break;
            case MsgType.Leave:
                lock (_gate)
                {
                    if (_mode != Mode.Controlling)
                        return;
                    _mode = Mode.Idle;
                }
                DiagLog.Write("相手PCからカーソルが戻ってきた");
                EndControllingAt(_geometry.EntryPoint(Protocol.ReadPosition(payload)));
                break;
            case MsgType.Reclaim:
                OnReclaim(Protocol.ReadReclaim(payload));
                break;
            case MsgType.Status:
                OnPeerState(Protocol.ReadStatus(payload));
                break;
            case MsgType.Wake:
                WakeDisplay();
                break;
            case MsgType.Probe:
                // 操作されている状態で処理できたことを返す。入力と同じ順で処理されるので、
                // 返事が来れば、それまでに送った入力もこのPCまで届いて処理されている
                _link.Send(Protocol.ProbeAck(Protocol.ReadProbe(payload), _mode == Mode.Controlled));
                break;
            case MsgType.ProbeAck:
                var (seq, controlled) = Protocol.ReadProbeAck(payload);
                // 相手が「操作されていない」と答えたものは返事として数えない (食い違ったままなら時間切れで戻る)
                if (controlled && _probes.Ack(seq, Environment.TickCount64, out long rtt))
                    OnProbeRoundTrip(rtt);
                break;
            case MsgType.MouseMove when _mode == Mode.Controlled:
                Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
                OnRemoteMove(Protocol.ReadMouseMove(payload));
                break;
            case MsgType.MouseButton when _mode == Mode.Controlled:
                Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
                var (button, down) = Protocol.ReadMouseButton(payload);
                _injector.Button(button, down);
                break;
            case MsgType.MouseWheel when _mode == Mode.Controlled:
                Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
                var (delta, horizontal) = Protocol.ReadMouseWheel(payload);
                _injector.Wheel(delta, horizontal);
                break;
            case MsgType.Key when _mode == Mode.Controlled:
                Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
                var (key, up) = Protocol.ReadKey(payload);
                _injector.Key(key, up);
                break;
        }
    }

    /// <summary>問い合わせの往復時間から回線の混み具合を見て、マウスの動きをまとめる間隔を変える。</summary>
    void OnProbeRoundTrip(long rttMs)
    {
        _rttAvg = _rttAvg < 0 ? rttMs : _rttAvg * 0.7 + rttMs * 0.3;
        int interval = MoveCoalescer.IntervalFor(_rttAvg);
        lock (_sendGate)
        {
            if (interval == _moves.IntervalMs)
                return;
            _moves.IntervalMs = interval;
        }
        DiagLog.Write($"相手との往復 平均 {_rttAvg:F0} ms → マウスの動きを {interval} ms ごとにまとめて送る");
    }

    void OnReclaim((byte reason, PcState state) r)
    {
        DiagLog.Write($"相手PCから操作をやめる知らせ (理由 {r.reason}, 相手の状態 {r.state})");
        if (_mode != Mode.Controlling)
        {
            LeaveControlled();
            return;
        }
        bool entering = JustEntered;
        lock (_gate)
        {
            if (_mode != Mode.Controlling)
                return;
            _mode = Mode.Idle;
        }
        EndControllingAt(HomePoint(_geometry));
        if (r.reason == ReasonNotReady && r.state != PcState.Ready)
        {
            SetPeerState(r.state);
            Notice?.Invoke(entering ? PcStates.BlockedNotice(r.state) : PcStates.ReturnedNotice(r.state));
        }
    }

    void OnPeerState(PcState state)
    {
        SetPeerState(state);
        // 操作中に相手が画面オフ・ロック・スリープになった → すぐ手元に戻す
        if (state != PcState.Ready && _mode == Mode.Controlling)
            Reclaim(JustEntered ? PcStates.BlockedNotice(state) : PcStates.ReturnedNotice(state), $"相手の状態: {state}");
    }

    void SetPeerState(PcState state)
    {
        var before = _peerState;
        _peerState = state;
        if (before != state)
            PeerStateChanged?.Invoke();
    }

    /// <summary>相手から画面を点けるよう頼まれた (または、画面オフのときにカーソルが入ってこようとした)。</summary>
    void WakeDisplay()
    {
        long now = Environment.TickCount64;
        if (now - Interlocked.Read(ref _wokeAt) < 1000)
            return;
        Interlocked.Exchange(ref _wokeAt, now);
        _injector.WakeDisplay();
    }

    void OnEnter((double t, EdgeSide side, double start, double end) e)
    {
        // 画面オフ・ロック中・保護された画面などでは受け取らずに返す。
        // 受け取ってしまうと、操作する側からは見えない画面の上でカーソルが迷子になる
        var local = LocalState();
        if (local != PcState.Ready)
        {
            PublishState(local, Environment.TickCount64, force: true);
            _link.Send(Protocol.Reclaim(ReasonNotReady, local));
            if (PcStates.CanWake(local))
                WakeDisplay();
            return;
        }

        bool wasControlling;
        lock (_gate)
        {
            // 両方が同時に相手へ入ろうとした場合は、入ってきたほうを優先する
            wasControlling = _mode == Mode.Controlling;
            _mode = Mode.Controlled;
        }
        if (wasControlling)
            _ui.BeginInvoke(_hider.HideCursorCover);

        // 操作側の辺の反対側から、操作側と同じ通過範囲で出入りする
        var session = _geometry.WithEdge(EdgeGeometry.Opposite(e.side), e.start, e.end);
        _session = session;
        DiagLog.Write("相手PCから操作され始めた");
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
        InjectMove(session.EntryPoint(e.t));
        Interlocked.Exchange(ref _guardUntil, Environment.TickCount64 + ArrivalGuardMs);
        _clip.OnCursorArrived();
        ModeChanged?.Invoke();
    }

    void OnRemoteMove((int dx, int dy) d)
    {
        var session = _session;
        if (session == null)
            return;

        // ほかの要因 (このPCのマウスやアプリ) でカーソルが動いていたら、そちらに合わせる
        var actual = Native.CursorPos();
        if (actual != _virtualPos && Array.IndexOf(_recentInjected, actual) < 0)
            _virtualPos = actual;

        var target = new Point(_virtualPos.X + d.dx, _virtualPos.Y + d.dy);
        if (!_injector.AnyButtonDown && Environment.TickCount64 >= Interlocked.Read(ref _guardUntil)
            && session.TryExitMove(target) is double t)
        {
            ReturnToPeer(t);
            return;
        }
        InjectMove(session.ClampToScreen(target));
    }

    void InjectMove(Point p)
    {
        _virtualPos = p;
        _recentInjected[_recentIndex] = p;
        _recentIndex = (_recentIndex + 1) % _recentInjected.Length;
        _injector.MoveTo(p);
    }

    public void OnDisconnected()
    {
        Mode before;
        lock (_gate)
        {
            before = _mode;
            _mode = Mode.Idle;
        }
        _session = null;
        SetPeerState(PcState.Unknown);
        if (before != Mode.Idle)
            DiagLog.Write($"切断により {before} をやめた");
        if (before == Mode.Controlling)
            EndControllingAt(HomePoint(_geometry));
        else if (before == Mode.Controlled)
            _injector.ReleaseAll();
        _clip.OnCursorArrived();
        ModeChanged?.Invoke();
    }
}
