using System.Net;
using System.Net.Sockets;
using System.Threading.Channels;

namespace Dokodemo;

/// <summary>
/// 相手PCとの接続を管理する。制御用の接続を1本常時張り、クリップボードの中身は
/// 送るたびに別の接続 (データ用) を開いて流す。マウスの動きが大きな転送で詰まらないようにするため。
/// 両PCが互いに接続しに行くことがあるので、同時に2本できたら
/// 「接続した側の ID が小さいほう」を残す (両側で同じ結論になる)。
/// </summary>
public sealed class PeerLink : IDisposable
{
    public Guid NodeId { get; } = Guid.NewGuid();

    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<MsgType, byte[]>? MessageReceived;
    public event Action<string>? Log;

    /// <summary>データ用接続を受けたときの処理。戻るまで接続は開いたまま。</summary>
    public Func<Stream, CancellationToken, Task>? DataHandler { get; set; }

    AppSettings _settings;
    CancellationTokenSource? _cts;
    TcpListener? _listener;
    readonly object _gate = new();
    Connection? _current;

    public PeerLink(AppSettings settings) => _settings = settings.Clone();

    public bool IsConnected => _current != null;

    /// <summary>相手から最後に何か届いてからの時間 (ミリ秒)。つながっていなければ 0。</summary>
    public long SilenceMs => _current is { } c ? Environment.TickCount64 - c.LastReceived : 0;
    public IPAddress? PeerAddress => _current?.RemoteAddress;
    public int Port => _settings.Port;

    public void Start()
    {
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;
        try
        {
            _listener = new TcpListener(IPAddress.Any, _settings.Port);
            _listener.Start();
            _ = AcceptLoop(_listener, ct);
        }
        catch (SocketException ex)
        {
            Log?.Invoke($"ポート {_settings.Port} で待ち受けできません: {ex.Message}");
        }
        _ = ConnectLoop(ct);
        _ = KeepAliveLoop(ct);
    }

    public void Restart(AppSettings settings)
    {
        Stop();
        _settings = settings.Clone();
        Start();
    }

    public void Stop()
    {
        _cts?.Cancel();
        _listener?.Stop();
        _listener = null;
        Connection? old;
        lock (_gate)
        {
            old = _current;
            _current = null;
        }
        if (old != null)
        {
            old.Dispose();
            Disconnected?.Invoke();
        }
    }

    public void Dispose() => Stop();

    /// <summary>フレームを送信キューに積む (どのスレッドからでも即座に戻る)。</summary>
    public void Send(byte[] frame) => _current?.Enqueue(frame);

    /// <summary>相手にデータ用の接続を開く。</summary>
    public async Task<TcpClient> OpenDataAsync(CancellationToken ct)
    {
        var addr = PeerAddress ?? throw new InvalidOperationException("相手PCに接続していません");
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await client.ConnectAsync(addr, _settings.Port, timeout.Token);
            await Handshake.RunAsync(client.GetStream(), true, ConnRole.Data, NodeId, _settings.Password, ct);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    async Task AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
            }
            catch (Exception) when (ct.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException)
            {
                continue;
            }
            _ = HandleIncoming(client, ct);
        }
    }

    async Task HandleIncoming(TcpClient client, CancellationToken ct)
    {
        client.NoDelay = true;
        try
        {
            var (peerId, role) = await Handshake.RunAsync(client.GetStream(), false, ConnRole.Control, NodeId, _settings.Password, ct);
            if (role == ConnRole.Data)
            {
                // 送り手が途中で止まっても受け取り側が待ち続けないように
                client.ReceiveTimeout = 15_000;
                client.SendTimeout = 15_000;
                using (client)
                {
                    if (DataHandler != null)
                        await DataHandler(client.GetStream(), ct);
                }
                return;
            }
            Adopt(new Connection(client, peerId, initiatedByMe: false), ct);
        }
        catch (Exception ex)
        {
            client.Dispose();
            if (ex is Handshake.Failed)
                Log?.Invoke($"接続を拒否しました: {ex.Message}");
        }
    }

    async Task ConnectLoop(CancellationToken ct)
    {
        string lastError = "";
        while (!ct.IsCancellationRequested)
        {
            if (_current == null && _settings.PeerAddress.Length > 0)
            {
                var client = new TcpClient { NoDelay = true };
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    timeout.CancelAfter(TimeSpan.FromSeconds(3));
                    await client.ConnectAsync(_settings.PeerAddress, _settings.Port, timeout.Token);
                    var (peerId, _) = await Handshake.RunAsync(client.GetStream(), true, ConnRole.Control, NodeId, _settings.Password, ct);
                    Adopt(new Connection(client, peerId, initiatedByMe: true), ct);
                    lastError = "";
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    client.Dispose();
                    // 同じ失敗を何度も通知しない
                    if (ex is Handshake.Failed && ex.Message != lastError)
                    {
                        lastError = ex.Message;
                        Log?.Invoke($"接続できません: {ex.Message}");
                    }
                }
                catch
                {
                    client.Dispose();
                    return;
                }
            }
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    async Task KeepAliveLoop(CancellationToken ct)
    {
        var ping = Protocol.Empty(MsgType.Ping);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                // 通信の途切れを素早く見つけられるよう、こまめに送る
                await Task.Delay(TimeSpan.FromMilliseconds(500), ct);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            var c = _current;
            if (c == null)
                continue;
            if (Environment.TickCount64 - c.LastReceived > 7000)
                Drop(c);
            else
                c.Enqueue(ping);
        }
    }

    void Adopt(Connection conn, CancellationToken ct)
    {
        bool keep;
        Connection? replaced = null;
        lock (_gate)
        {
            if (ct.IsCancellationRequested)
                keep = false;
            else if (_current == null)
                keep = true;
            else if (conn.IsCanonical(NodeId) && !_current.IsCanonical(NodeId))
            {
                keep = true;
                replaced = _current;
            }
            else
                keep = false;
            if (keep)
                _current = conn;
        }
        if (!keep)
        {
            conn.Dispose();
            return;
        }
        replaced?.Dispose();
        conn.Received += (type, payload) =>
        {
            if (type != MsgType.Ping)
                MessageReceived?.Invoke(type, payload);
        };
        conn.Closed += () => Drop(conn);
        conn.Start();
        if (replaced == null)
            Connected?.Invoke();
    }

    void Drop(Connection conn)
    {
        bool wasCurrent;
        lock (_gate)
        {
            wasCurrent = _current == conn;
            if (wasCurrent)
                _current = null;
        }
        conn.Dispose();
        if (wasCurrent)
            Disconnected?.Invoke();
    }

    sealed class Connection : IDisposable
    {
        readonly TcpClient _client;
        readonly NetworkStream _stream;
        readonly Guid _peerId;
        readonly bool _initiatedByMe;
        readonly Channel<byte[]> _outbox = Channel.CreateUnbounded<byte[]>(new() { SingleReader = true });
        readonly CancellationTokenSource _cts = new();
        int _closed;

        public event Action<MsgType, byte[]>? Received;
        public event Action? Closed;
        public long LastReceived { get; private set; } = Environment.TickCount64;
        public IPAddress RemoteAddress { get; }

        public Connection(TcpClient client, Guid peerId, bool initiatedByMe)
        {
            _client = client;
            _stream = client.GetStream();
            _peerId = peerId;
            _initiatedByMe = initiatedByMe;
            var ip = ((IPEndPoint)client.Client.RemoteEndPoint!).Address;
            RemoteAddress = ip.IsIPv4MappedToIPv6 ? ip.MapToIPv4() : ip;
        }

        /// <summary>接続した側の ID が受けた側の ID より小さければ「正」とする。</summary>
        public bool IsCanonical(Guid myId)
        {
            var (initiator, acceptor) = _initiatedByMe ? (myId, _peerId) : (_peerId, myId);
            return initiator.CompareTo(acceptor) < 0;
        }

        public void Start()
        {
            _ = ReadLoop();
            _ = WriteLoop();
        }

        public void Enqueue(byte[] frame) => _outbox.Writer.TryWrite(frame);

        async Task ReadLoop()
        {
            try
            {
                while (true)
                {
                    var (type, payload) = await Protocol.ReadFrameAsync(_stream, _cts.Token);
                    LastReceived = Environment.TickCount64;
                    Received?.Invoke(type, payload);
                }
            }
            catch
            {
                Close();
            }
        }

        async Task WriteLoop()
        {
            try
            {
                // たまっているフレームはまとめて1回で書き出す (マウスの細かい動きでパケットを乱発しない)
                var reader = _outbox.Reader;
                var batch = new MemoryStream();
                while (await reader.WaitToReadAsync(_cts.Token))
                {
                    batch.SetLength(0);
                    while (batch.Length < 64 * 1024 && reader.TryRead(out var frame))
                        batch.Write(frame);
                    await _stream.WriteAsync(batch.GetBuffer().AsMemory(0, (int)batch.Length), _cts.Token);
                }
            }
            catch
            {
                Close();
            }
        }

        void Close()
        {
            if (Interlocked.Exchange(ref _closed, 1) == 0)
                Closed?.Invoke();
        }

        public void Dispose()
        {
            Interlocked.Exchange(ref _closed, 1);
            _cts.Cancel();
            _outbox.Writer.TryComplete();
            _client.Dispose();
        }
    }
}
