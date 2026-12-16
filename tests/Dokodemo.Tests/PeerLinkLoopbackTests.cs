using System.Net;
using System.Net.Sockets;
using Dokodemo;

namespace Dokodemo.Tests;

/// <summary>実際のソケットで 2 つの PeerLink をつなぎ、送受信の専用スレッドとまとめ方を確かめる。</summary>
public class PeerLinkLoopbackTests
{
    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    [Fact]
    public void 大量のマウス移動を送っても動きは欠けず_順番も入れ替わらない()
    {
        int port = FreePort();
        using var receiver = new PeerLink(new AppSettings { Port = port, Password = "test" });
        // 送る側も同じポートで待ち受けようとして失敗するが、接続しに行くことはできる
        using var sender = new PeerLink(new AppSettings { Port = port, Password = "test", PeerAddress = "127.0.0.1" });

        using var connected = new ManualResetEventSlim();
        using var done = new ManualResetEventSlim();
        long sumX = 0, sumY = 0;
        int moveFrames = 0;
        var order = new List<MsgType>();
        receiver.MessageReceived += (type, payload) =>
        {
            lock (order)
            {
                if (type == MsgType.MouseMove)
                {
                    var (dx, dy) = Protocol.ReadMouseMove(payload);
                    sumX += dx;
                    sumY += dy;
                    moveFrames++;
                    if (order.Count == 0 || order[^1] != MsgType.MouseMove)
                        order.Add(type);
                }
                else if (type != MsgType.Status)
                {
                    order.Add(type);
                }
                if (type == MsgType.Probe)
                    done.Set();
            }
        };
        sender.Connected += connected.Set;
        receiver.Start();
        sender.Start();
        Assert.True(connected.Wait(10_000), "つながらない");

        for (int i = 0; i < 5000; i++)
            sender.Send(Protocol.MouseMove(1, -1));
        sender.Send(Protocol.MouseButtonMsg(MouseButton.Left, true));
        for (int i = 0; i < 100; i++)
            sender.Send(Protocol.MouseMove(2, 0));
        sender.Send(Protocol.Probe(1));

        Assert.True(done.Wait(10_000), "届かない");
        lock (order)
        {
            Assert.Equal(5000 + 200, sumX);
            Assert.Equal(-5000, sumY);
            Assert.Equal(new[] { MsgType.MouseMove, MsgType.MouseButton, MsgType.MouseMove, MsgType.Probe }, order.ToArray());
            Assert.True(moveFrames < 5100, $"移動が 1 つもまとまっていない ({moveFrames})");
        }
    }
}
