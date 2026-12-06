using Dokodemo;

namespace Dokodemo.Tests;

/// <summary>操作する側が戻れなくならないための仕組み (相手の状態・生存確認・フックの見張り)。</summary>
public class RecoveryTests
{
    [Fact]
    public async Task 状態と生存確認のメッセージを往復できる()
    {
        var ms = new MemoryStream();
        ms.Write(Protocol.Status(PcState.DisplayOff | PcState.Locked));
        ms.Write(Protocol.Probe(123456));
        ms.Write(Protocol.ProbeAck(123456, true));
        ms.Write(Protocol.Reclaim(1, PcState.ScreenSaver));
        ms.Write(Protocol.Empty(MsgType.Wake));
        ms.Position = 0;

        var (t1, p1) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Status, t1);
        Assert.Equal(PcState.DisplayOff | PcState.Locked, Protocol.ReadStatus(p1));

        var (t2, p2) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Probe, t2);
        Assert.Equal(123456u, Protocol.ReadProbe(p2));

        var (t3, p3) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.ProbeAck, t3);
        Assert.Equal((123456u, true), Protocol.ReadProbeAck(p3));

        var (t4, p4) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Reclaim, t4);
        Assert.Equal(((byte)1, PcState.ScreenSaver), Protocol.ReadReclaim(p4));

        var (t5, _) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Wake, t5);
    }

    [Fact]
    public void 理由のない戻す指示も読める()
    {
        Assert.Equal(((byte)0, PcState.Ready), Protocol.ReadReclaim([]));
        Assert.Equal(PcState.Unknown, Protocol.ReadStatus([]));
    }

    [Fact]
    public void 画面が消えているだけなら点けに行く()
    {
        Assert.True(PcStates.CanWake(PcState.DisplayOff));
        Assert.True(PcStates.CanWake(PcState.ScreenSaver));
        Assert.True(PcStates.CanWake(PcState.DisplayOff | PcState.ScreenSaver));
        // ロックやスリープは画面を点けても操作できない
        Assert.False(PcStates.CanWake(PcState.DisplayOff | PcState.Locked));
        Assert.False(PcStates.CanWake(PcState.DisplayOff | PcState.SecureScreen));
        Assert.False(PcStates.CanWake(PcState.DisplayOff | PcState.Suspending));
        Assert.False(PcStates.CanWake(PcState.Locked));
        Assert.False(PcStates.CanWake(PcState.Ready));
        Assert.False(PcStates.CanWake(PcState.Unknown));
    }

    [Fact]
    public void 状態の説明()
    {
        Assert.Null(PcStates.Describe(PcState.Ready));
        Assert.Null(PcStates.Describe(PcState.Unknown));
        Assert.Equal("画面オフ", PcStates.Describe(PcState.DisplayOff));
        Assert.Equal("ロック中", PcStates.Describe(PcState.DisplayOff | PcState.Locked));
        Assert.Equal("ロック中", PcStates.Describe(PcState.SecureScreen));
        Assert.Equal("スリープ中", PcStates.Describe(PcState.Suspending | PcState.Locked));
        Assert.Contains("サインイン", PcStates.BlockedNotice(PcState.Locked));
        Assert.Contains("点けて", PcStates.BlockedNotice(PcState.DisplayOff));
        Assert.Contains("戻しました", PcStates.ReturnedNotice(PcState.DisplayOff));
        Assert.Contains("本体", PcStates.ReturnedNotice(PcState.SecureScreen));
    }

    [Fact]
    public void 生存確認は一定間隔で送る()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        Assert.Equal(1u, p.Next(1000));
        Assert.Null(p.Next(1000 + ProbeTracker.IntervalMs - 1));
        Assert.Equal(2u, p.Next(1000 + ProbeTracker.IntervalMs));
    }

    [Fact]
    public void 返事が来ていれば戻さない()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        long t = 0;
        for (int i = 0; i < 20; i++, t += ProbeTracker.IntervalMs)
        {
            var seq = p.Next(t)!.Value;
            Assert.True(p.Ack(seq));
            Assert.False(p.Overdue(t + 100));
        }
    }

    [Fact]
    public void 返事が途絶えたら戻す()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        Assert.True(p.Ack(p.Next(0)!.Value));
        p.Next(500); // これ以降返事が来ない
        p.Next(1000);
        Assert.False(p.Overdue(500 + ProbeTracker.LimitMs));
        Assert.True(p.Overdue(500 + ProbeTracker.LimitMs + 1));
    }

    [Fact]
    public void 遅れて届いた返事でも最新までまとめて済む()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        p.Next(0);
        p.Next(500);
        var last = p.Next(1000)!.Value;
        Assert.True(p.Ack(last)); // 順番に処理されるので、最後の返事が来れば前のものも届いている
        Assert.False(p.Overdue(10_000));
    }

    [Fact]
    public void 前の操作中に送った問い合わせは数えない()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        var old = p.Next(0)!.Value; // 返事が来ないまま操作が終わった
        p.BeginSession();
        Assert.False(p.Overdue(100_000)); // 新しい操作では、まだ何も送っていない
        Assert.False(p.Ack(old));
        var seq = p.Next(100_000)!.Value;
        Assert.True(seq > old);
        Assert.True(p.Ack(seq));
    }

    [Fact]
    public void 返事が来なくても送りすぎない()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        int sent = 0;
        for (long t = 0; t < 1_000_000; t += ProbeTracker.IntervalMs)
            if (p.Next(t) != null)
                sent++;
        Assert.InRange(sent, 1, 64);
        Assert.True(p.Overdue(1_000_000));
    }

    [Fact]
    public void フックを通らない入力を見つける()
    {
        Assert.False(InputHooks.IsMissed(1000, 1000));
        Assert.False(InputHooks.IsMissed(1000, 1200)); // フックのほうが後 (通常)
        Assert.False(InputHooks.IsMissed(1400, 1000)); // わずかな差は数えない
        Assert.True(InputHooks.IsMissed(5000, 1000));
        // TickCount が一周しても判定できる
        Assert.True(InputHooks.IsMissed(int.MinValue + 2000, int.MaxValue - 2000));
        Assert.False(InputHooks.IsMissed(int.MaxValue - 2000, int.MinValue + 2000));
    }
}
