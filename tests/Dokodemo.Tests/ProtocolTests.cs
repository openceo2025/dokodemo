using System.Net;
using System.Net.Sockets;
using Dokodemo;

namespace Dokodemo.Tests;

public class ProtocolTests
{
    [Fact]
    public async Task フレームを往復できる()
    {
        var ms = new MemoryStream();
        ms.Write(Protocol.MouseMove(-12, 34));
        ms.Write(Protocol.Key(new RemoteKey(0x61, 0x4F, false, true), true));
        ms.Write(Protocol.Position(MsgType.Enter, 0.25));
        ms.Position = 0;

        var (t1, p1) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.MouseMove, t1);
        Assert.Equal((-12, 34), Protocol.ReadMouseMove(p1));

        var (t2, p2) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Key, t2);
        Assert.Equal((new RemoteKey(0x61, 0x4F, false, true), true), Protocol.ReadKey(p2));

        var (t3, p3) = await Protocol.ReadFrameAsync(ms, default);
        Assert.Equal(MsgType.Enter, t3);
        Assert.Equal(0.25, Protocol.ReadPosition(p3));
    }

    static async Task<(Stream a, Stream b, IDisposable cleanup)> SocketPair()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var client = new TcpClient();
        var acceptTask = listener.AcceptTcpClientAsync();
        await client.ConnectAsync(IPAddress.Loopback, ((IPEndPoint)listener.LocalEndpoint).Port);
        var server = await acceptTask;
        listener.Stop();
        return (client.GetStream(), server.GetStream(), new Disposer(client, server));
    }

    sealed class Disposer(params IDisposable[] items) : IDisposable
    {
        public void Dispose()
        {
            foreach (var i in items)
                i.Dispose();
        }
    }

    [Fact]
    public async Task 同じパスワードなら握手が通る()
    {
        var (a, b, cleanup) = await SocketPair();
        using var _ = cleanup;
        Guid idA = Guid.NewGuid(), idB = Guid.NewGuid();
        var ta = Handshake.RunAsync(a, true, ConnRole.Data, idA, "secret", default);
        var tb = Handshake.RunAsync(b, false, ConnRole.Control, idB, "secret", default);
        var (peerOfA, roleA) = await ta;
        var (peerOfB, roleB) = await tb;
        Assert.Equal(idB, peerOfA);
        Assert.Equal(idA, peerOfB);
        Assert.Equal(ConnRole.Data, roleA);
        Assert.Equal(ConnRole.Data, roleB); // 受けた側は接続した側の宣言に従う
    }

    [Fact]
    public async Task パスワードが違えば握手が失敗する()
    {
        var (a, b, cleanup) = await SocketPair();
        using var _ = cleanup;
        var ta = Handshake.RunAsync(a, true, ConnRole.Control, Guid.NewGuid(), "one", default);
        var tb = Handshake.RunAsync(b, false, ConnRole.Control, Guid.NewGuid(), "two", default);
        await Assert.ThrowsAsync<Handshake.Failed>(() => ta);
        await Assert.ThrowsAsync<Handshake.Failed>(() => tb);
    }

    [Fact]
    public async Task 二台のPeerLinkがつながりメッセージを届ける()
    {
        int port = FreePort();
        // 同じPC上で試すので、待ち受けは A だけ。B は A のポートへ接続しに行く (B 自身の待ち受けは失敗するが構わない)
        using var a = new PeerLink(new AppSettings { Port = port, Password = "pw" });
        using var b = new PeerLink(new AppSettings { Port = port, Password = "pw", PeerAddress = "127.0.0.1" });
        a.Start();
        b.Start();

        var received = new TaskCompletionSource<(MsgType, byte[])>();
        a.MessageReceived += (t, p) => received.TrySetResult((t, p));
        var connected = new TaskCompletionSource();
        b.Connected += () => connected.TrySetResult();
        await connected.Task.WaitAsync(TimeSpan.FromSeconds(10));

        b.Send(Protocol.MouseMove(5, -7));
        var (type, payload) = await received.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(MsgType.MouseMove, type);
        Assert.Equal((5, -7), Protocol.ReadMouseMove(payload));
    }

    static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int p = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return p;
    }
}
