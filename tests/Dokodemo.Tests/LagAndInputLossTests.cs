using Dokodemo;

namespace Dokodemo.Tests;

/// <summary>通話中などに重くなる件 (マウスの動きをまとめる) の確認。</summary>
public class MoveCoalescerTests
{
    [Fact]
    public void 動き始めは待たずにすぐ送る()
    {
        var c = new MoveCoalescer();
        Assert.True(c.Add(3, -2, 1000, out int x, out int y));
        Assert.Equal((3, -2), (x, y));
        Assert.False(c.HasPending);
    }

    [Fact]
    public void 間隔内の細かい動きは足し合わせて送る()
    {
        var c = new MoveCoalescer();
        Assert.True(c.Add(1, 0, 1000, out _, out _));
        // 1000Hz のマウス: 1ms ごとに届く
        for (int t = 1; t < MoveCoalescer.FastIntervalMs; t++)
            Assert.False(c.Add(2, 1, 1000 + t, out _, out _));
        Assert.True(c.HasPending);
        Assert.True(c.Add(2, 1, 1000 + MoveCoalescer.FastIntervalMs, out int x, out int y));
        Assert.Equal((2 * MoveCoalescer.FastIntervalMs, MoveCoalescer.FastIntervalMs), (x, y));
    }

    [Fact]
    public void 千Hzのマウスでも送る回数は1秒に約170回まで()
    {
        var c = new MoveCoalescer();
        int sent = 0, sumX = 0;
        for (int t = 0; t < 1000; t++)
        {
            if (c.Add(1, 0, t, out int x, out _))
            {
                sent++;
                sumX += x;
            }
        }
        if (c.TakeAll(out int rest, out _))
            sumX += rest;
        Assert.InRange(sent, 150, 170);
        Assert.Equal(1000, sumX); // 動きは欠けない
    }

    [Fact]
    public void 百二十五Hzのマウスは1回ずつそのまま送る()
    {
        var c = new MoveCoalescer();
        for (int t = 0; t < 1000; t += 8)
            Assert.True(c.Add(1, 1, t, out _, out _));
    }

    [Fact]
    public void 止まったあとの残りは間隔が空いてから送る()
    {
        var c = new MoveCoalescer();
        c.Add(1, 0, 0, out _, out _);
        Assert.False(c.Add(5, 5, 2, out _, out _));
        Assert.False(c.Flush(MoveCoalescer.FastIntervalMs - 1, out _, out _));
        Assert.True(c.Flush(MoveCoalescer.FastIntervalMs, out int x, out int y));
        Assert.Equal((5, 5), (x, y));
        Assert.False(c.Flush(1000, out _, out _)); // もう残っていない
    }

    [Fact]
    public void クリックの前には間隔に関係なく残りを取り出せる()
    {
        var c = new MoveCoalescer();
        c.Add(1, 0, 0, out _, out _);
        c.Add(4, -4, 1, out _, out _);
        Assert.True(c.TakeAll(out int x, out int y));
        Assert.Equal((4, -4), (x, y));
        Assert.False(c.TakeAll(out _, out _));
    }

    [Fact]
    public void 行って戻って差し引きゼロなら送らない()
    {
        var c = new MoveCoalescer();
        c.Add(1, 0, 0, out _, out _);
        c.Add(3, 0, 1, out _, out _);
        c.Add(-3, 0, 2, out _, out _);
        Assert.False(c.Flush(100, out _, out _));
    }

    [Fact]
    public void 回線が混むほど間隔を広げる()
    {
        Assert.Equal(MoveCoalescer.FastIntervalMs, MoveCoalescer.IntervalFor(5));
        Assert.Equal(MoveCoalescer.FastIntervalMs, MoveCoalescer.IntervalFor(49));
        Assert.Equal(MoveCoalescer.BusyIntervalMs, MoveCoalescer.IntervalFor(50));
        Assert.Equal(MoveCoalescer.BusyIntervalMs, MoveCoalescer.IntervalFor(149));
        Assert.Equal(MoveCoalescer.CongestedIntervalMs, MoveCoalescer.IntervalFor(150));
        Assert.Equal(MoveCoalescer.CongestedIntervalMs, MoveCoalescer.IntervalFor(2000));
    }

    [Fact]
    public void 間隔を広げると送る回数が減る()
    {
        var c = new MoveCoalescer { IntervalMs = MoveCoalescer.CongestedIntervalMs };
        int sent = 0;
        for (int t = 0; t < 1000; t++)
            if (c.Add(1, 0, t, out _, out _))
                sent++;
        Assert.InRange(sent, 28, 32);
    }

    [Fact]
    public void 問い合わせの往復時間を測れる()
    {
        var p = new ProbeTracker();
        p.BeginSession();
        var seq = p.Next(1000)!.Value;
        Assert.True(p.Ack(seq, 1080, out long rtt));
        Assert.Equal(80, rtt);
    }
}

public class FrameBatchTests
{
    static (MsgType type, byte[] payload)[] ReadAll(byte[] bytes)
    {
        var reader = new FrameReader();
        var space = reader.FreeSpace();
        bytes.CopyTo(space.Array!, space.Offset);
        reader.Advance(bytes.Length);
        var list = new List<(MsgType, byte[])>();
        while (reader.TryRead(out var t, out var p))
            list.Add((t, p));
        return list.ToArray();
    }

    [Fact]
    public void 送るときに続いたマウスの移動は1つにまとめる()
    {
        var b = new OutgoingBatch();
        b.Add(Protocol.MouseMove(1, 2));
        b.Add(Protocol.MouseMove(3, 4));
        b.Add(Protocol.MouseMove(-1, 0));
        var frames = ReadAll(b.Data.ToArray());
        Assert.Single(frames);
        Assert.Equal((3, 6), Protocol.ReadMouseMove(frames[0].payload));
        Assert.Equal(2, b.MergedMoves);
    }

    [Fact]
    public void クリックやキーをはさんだ移動はまとめない_順番も変えない()
    {
        var b = new OutgoingBatch();
        b.Add(Protocol.MouseMove(1, 0));
        b.Add(Protocol.MouseButtonMsg(MouseButton.Left, true));
        b.Add(Protocol.MouseMove(2, 0));
        b.Add(Protocol.MouseMove(3, 0));
        b.Add(Protocol.Key(new RemoteKey(0x41, 0x1E, false, false), false));
        b.Add(Protocol.MouseMove(4, 0));
        var frames = ReadAll(b.Data.ToArray());
        Assert.Equal(
            new[] { MsgType.MouseMove, MsgType.MouseButton, MsgType.MouseMove, MsgType.Key, MsgType.MouseMove },
            frames.Select(f => f.type).ToArray());
        Assert.Equal((5, 0), Protocol.ReadMouseMove(frames[2].payload));
        Assert.Equal((4, 0), Protocol.ReadMouseMove(frames[4].payload));
    }

    [Fact]
    public void ほかに送るものがあればPingは省く()
    {
        var b = new OutgoingBatch();
        b.Add(Protocol.Status(PcState.Ready));
        b.Add(Protocol.Empty(MsgType.Ping));
        Assert.Equal(1, b.Frames);

        b.Clear();
        b.Add(Protocol.Empty(MsgType.Ping));
        Assert.Equal(1, b.Frames); // Ping だけなら送る
    }

    [Fact]
    public void 受け取ったときに続いて届いている移動は1つにまとめる()
    {
        var ms = new MemoryStream();
        ms.Write(Protocol.MouseMove(1, 1));
        ms.Write(Protocol.MouseMove(2, 2));
        ms.Write(Protocol.MouseButtonMsg(MouseButton.Right, true));
        ms.Write(Protocol.MouseMove(5, 0));
        ms.Write(Protocol.MouseMove(0, 5));
        var frames = ReadAll(ms.ToArray());
        Assert.Equal(new[] { MsgType.MouseMove, MsgType.MouseButton, MsgType.MouseMove }, frames.Select(f => f.type).ToArray());
        Assert.Equal((3, 3), Protocol.ReadMouseMove(frames[0].payload));
        Assert.Equal((MouseButton.Right, true), Protocol.ReadMouseButton(frames[1].payload));
        Assert.Equal((5, 5), Protocol.ReadMouseMove(frames[2].payload));
    }

    [Fact]
    public void 途中で切れて届いたフレームも続きが来てから取り出す()
    {
        var all = new MemoryStream();
        all.Write(Protocol.Key(new RemoteKey(0x41, 0x1E, false, false), true));
        all.Write(Protocol.Probe(77));
        var bytes = all.ToArray();
        var reader = new FrameReader();
        var got = new List<MsgType>();
        // 1 バイトずつ届いても正しく取り出せる
        foreach (var b in bytes)
        {
            var space = reader.FreeSpace();
            space.Array![space.Offset] = b;
            reader.Advance(1);
            while (reader.TryRead(out var t, out var p))
            {
                got.Add(t);
                if (t == MsgType.Probe)
                    Assert.Equal(77u, Protocol.ReadProbe(p));
            }
        }
        Assert.Equal(new[] { MsgType.Key, MsgType.Probe }, got.ToArray());
    }

    [Fact]
    public void 大きなフレームが続いても読み続けられる()
    {
        var reader = new FrameReader();
        var big = Protocol.Frame(MsgType.Status, new byte[Protocol.MaxPayload]);
        for (int round = 0; round < 5; round++)
        {
            int written = 0;
            while (written < big.Length)
            {
                var space = reader.FreeSpace();
                int n = Math.Min(space.Count, Math.Min(big.Length - written, 10_000));
                Array.Copy(big, written, space.Array!, space.Offset, n);
                reader.Advance(n);
                written += n;
            }
            Assert.True(reader.TryRead(out var t, out var p));
            Assert.Equal(MsgType.Status, t);
            Assert.Equal(Protocol.MaxPayload, p.Length);
            Assert.False(reader.TryRead(out _, out _));
        }
    }

    [Fact]
    public void 不正なフレーム長は例外()
    {
        var bad = new byte[] { 20, 0xFF, 0xFF, 0xFF, 0x7F };
        Assert.Throws<InvalidDataException>(() => ReadAll(bad));
    }
}

/// <summary>キーボードだけ届かない・Esc 3 回が効かない件の確認。</summary>
public class InputLossTests
{
    [Fact]
    public void 操作中は定期的に付け直す()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.Refresh, g.Next(10_000, missed: false, controlling: true));
        Assert.Equal(HookAction.None, g.Next(10_000 + HookGuard.PeriodicMs - 1, false, true));
        Assert.Equal(HookAction.Refresh, g.Next(10_000 + HookGuard.PeriodicMs, false, true));
    }

    [Fact]
    public void 操作中でなければ定期的には付け直さない()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.None, g.Next(10_000, false, false));
        Assert.Equal(HookAction.None, g.Next(100_000, false, false));
    }

    [Fact]
    public void 取りこぼしたら付け直す()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.Refresh, g.Next(10_000, missed: true, controlling: false));
    }

    [Fact]
    public void 操作中に付け直しても取りこぼしが続いたら手元に戻す()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.Refresh, g.Next(10_000, missed: true, controlling: true));
        Assert.Equal(HookAction.None, g.Next(10_200, false, true));
        // 付け直してから猶予が過ぎても、まだ入力がフックを通らない
        Assert.Equal(HookAction.Reclaim, g.Next(10_000 + HookGuard.SettleMs + 100, missed: true, controlling: true));
    }

    [Fact]
    public void 付け直した直後の取りこぼしでは戻さない()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.Refresh, g.Next(10_000, true, true));
        // 付け直しがまだ効いていないかもしれない間の取りこぼし
        Assert.NotEqual(HookAction.Reclaim, g.Next(10_000 + HookGuard.SettleMs - 1, true, true));
    }

    [Fact]
    public void 付け直しで直ったら_ずっと後の取りこぼしでは戻さない()
    {
        var g = new HookGuard();
        Assert.Equal(HookAction.Refresh, g.Next(10_000, true, true));
        long later = 10_000 + HookGuard.RepeatWindowMs + 1;
        Assert.Equal(HookAction.Refresh, g.Next(later, true, true));
        Assert.Equal(HookAction.Reclaim, g.Next(later + 1000, true, true));
    }

    [Fact]
    public void 操作中でなければ取りこぼしが続いても戻さない()
    {
        var g = new HookGuard();
        for (long t = 10_000; t < 30_000; t += 500)
            Assert.NotEqual(HookAction.Reclaim, g.Next(t, true, false));
    }

    sealed class FakeKeys
    {
        public readonly HashSet<int> Down = new();
        public bool IsDown(int vk) => Down.Contains(vk);
    }

    const int Esc = 0x1B, LCtrl = 0xA2, LAlt = 0xA4, F12 = 0x7B;

    [Fact]
    public void フックを使わずにEscを3回押したのを見つける()
    {
        var keys = new FakeKeys();
        var p = new HotkeyPoller();
        long t = 0;
        Assert.False(p.Poll(keys.IsDown, t));
        bool hit = false;
        for (int i = 0; i < 3; i++)
        {
            keys.Down.Add(Esc);
            hit |= p.Poll(keys.IsDown, t += 16);
            hit |= p.Poll(keys.IsDown, t += 16);
            keys.Down.Remove(Esc);
            hit |= p.Poll(keys.IsDown, t += 16);
            hit |= p.Poll(keys.IsDown, t += 100);
        }
        Assert.True(hit);
    }

    [Fact]
    public void 見張りを始めたときに押していたキーは数えない()
    {
        var keys = new FakeKeys();
        keys.Down.Add(Esc);
        var p = new HotkeyPoller();
        long t = 0;
        Assert.False(p.Poll(keys.IsDown, t)); // 押しっぱなしの Esc を覚えるだけ
        keys.Down.Remove(Esc);
        Assert.False(p.Poll(keys.IsDown, t += 16));
        // ここから 2 回だけでは成立しない
        for (int i = 0; i < 2; i++)
        {
            keys.Down.Add(Esc);
            Assert.False(p.Poll(keys.IsDown, t += 16));
            keys.Down.Remove(Esc);
            Assert.False(p.Poll(keys.IsDown, t += 16));
        }
    }

    [Fact]
    public void CtrlとAltとF12を同時に押しても見つける()
    {
        var keys = new FakeKeys();
        var p = new HotkeyPoller();
        p.Poll(keys.IsDown, 0);
        keys.Down.UnionWith([LCtrl, LAlt, F12]);
        Assert.True(p.Poll(keys.IsDown, 16));
    }

    [Fact]
    public void Escをゆっくり押しても成立しない()
    {
        var keys = new FakeKeys();
        var p = new HotkeyPoller();
        long t = 0;
        p.Poll(keys.IsDown, t);
        for (int i = 0; i < 3; i++)
        {
            keys.Down.Add(Esc);
            Assert.False(p.Poll(keys.IsDown, t += 16));
            keys.Down.Remove(Esc);
            Assert.False(p.Poll(keys.IsDown, t += 1000));
        }
    }
}
