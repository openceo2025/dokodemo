using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Dokodemo;

/// <summary>制御用接続で流れるメッセージ。フレームは [種別 1byte][長さ int32][本体]。</summary>
public enum MsgType : byte
{
    Ping = 1,
    /// <summary>カーソルが相手へ入る (辺上の位置 t、操作側の辺と通過範囲)。</summary>
    Enter = 10,
    /// <summary>カーソルが相手から戻ってくる (辺上の位置 t: double)。</summary>
    Leave = 11,
    /// <summary>操作をやめ、操作側のPCにカーソルを戻す ([理由][相手の状態])。強制復帰キーや、相手が画面オフ・ロックになったときなど。</summary>
    Reclaim = 12,
    /// <summary>自分の状態 (PcState) を知らせる。変わったときと、1 秒ごと。</summary>
    Status = 13,
    /// <summary>画面がオフの相手に、画面を点けるよう頼む。</summary>
    Wake = 14,
    /// <summary>操作中の生存確認 (番号 uint)。相手は操作されている状態で処理したら同じ番号を ProbeAck で返す。</summary>
    Probe = 15,
    /// <summary>Probe への返事 ([番号 uint][操作されているか])。</summary>
    ProbeAck = 16,
    MouseMove = 20,
    MouseButton = 21,
    MouseWheel = 22,
    Key = 23,
}

public enum MouseButton : byte
{
    Left,
    Right,
    Middle,
    X1,
    X2,
}

/// <summary>接続の用途。初めの握手で接続側が宣言する。</summary>
public enum ConnRole : byte
{
    Control = 1,
    Data = 2,
}

public static class Protocol
{
    public const int HeaderSize = 5;
    public const int MaxPayload = 64 * 1024;

    public static byte[] Frame(MsgType type, ReadOnlySpan<byte> payload)
    {
        var buf = new byte[HeaderSize + payload.Length];
        buf[0] = (byte)type;
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(1), payload.Length);
        payload.CopyTo(buf.AsSpan(HeaderSize));
        return buf;
    }

    public static async Task<(MsgType type, byte[] payload)> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        await s.ReadExactlyAsync(header, ct);
        int len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(1));
        if (len is < 0 or > MaxPayload)
            throw new InvalidDataException($"不正なフレーム長: {len}");
        var payload = new byte[len];
        if (len > 0)
            await s.ReadExactlyAsync(payload, ct);
        return ((MsgType)header[0], payload);
    }

    public static byte[] MouseMove(int dx, int dy)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteInt32LittleEndian(b, dx);
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), dy);
        return Frame(MsgType.MouseMove, b);
    }

    public static (int dx, int dy) ReadMouseMove(byte[] p) =>
        (BinaryPrimitives.ReadInt32LittleEndian(p), BinaryPrimitives.ReadInt32LittleEndian(p.AsSpan(4)));

    public static byte[] MouseButtonMsg(MouseButton button, bool down) =>
        Frame(MsgType.MouseButton, [(byte)button, down ? (byte)1 : (byte)0]);

    public static (MouseButton button, bool down) ReadMouseButton(byte[] p) => ((MouseButton)p[0], p[1] != 0);

    public static byte[] MouseWheel(int delta, bool horizontal)
    {
        var b = new byte[5];
        BinaryPrimitives.WriteInt32LittleEndian(b, delta);
        b[4] = horizontal ? (byte)1 : (byte)0;
        return Frame(MsgType.MouseWheel, b);
    }

    public static (int delta, bool horizontal) ReadMouseWheel(byte[] p) =>
        (BinaryPrimitives.ReadInt32LittleEndian(p), p[4] != 0);

    public static byte[] Key(RemoteKey key, bool up)
    {
        var b = new byte[5];
        BinaryPrimitives.WriteUInt16LittleEndian(b, key.Vk);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(2), key.Scan);
        b[4] = (byte)((up ? 1 : 0) | (key.Extended ? 2 : 0) | (key.Numpad ? 4 : 0));
        return Frame(MsgType.Key, b);
    }

    public static (RemoteKey key, bool up) ReadKey(byte[] p) =>
        (new RemoteKey(BinaryPrimitives.ReadUInt16LittleEndian(p), BinaryPrimitives.ReadUInt16LittleEndian(p.AsSpan(2)),
                       (p[4] & 2) != 0, (p[4] & 4) != 0),
         (p[4] & 1) != 0);

    public static byte[] Position(MsgType type, double u)
    {
        var b = new byte[8];
        BinaryPrimitives.WriteDoubleLittleEndian(b, u);
        return Frame(type, b);
    }

    public static double ReadPosition(byte[] p) => BinaryPrimitives.ReadDoubleLittleEndian(p);

    public static byte[] Enter(double t, EdgeSide side, double start, double end)
    {
        var b = new byte[25];
        BinaryPrimitives.WriteDoubleLittleEndian(b, t);
        b[8] = (byte)side;
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(9), start);
        BinaryPrimitives.WriteDoubleLittleEndian(b.AsSpan(17), end);
        return Frame(MsgType.Enter, b);
    }

    public static (double t, EdgeSide side, double start, double end) ReadEnter(byte[] p) =>
        (BinaryPrimitives.ReadDoubleLittleEndian(p), (EdgeSide)p[8],
         BinaryPrimitives.ReadDoubleLittleEndian(p.AsSpan(9)), BinaryPrimitives.ReadDoubleLittleEndian(p.AsSpan(17)));

    public static byte[] Reclaim(byte reason, PcState state = PcState.Ready) => Frame(MsgType.Reclaim, [reason, (byte)state]);

    public static (byte reason, PcState state) ReadReclaim(byte[] p) =>
        (p.Length > 0 ? p[0] : (byte)0, p.Length > 1 ? (PcState)p[1] : PcState.Ready);

    public static byte[] Status(PcState state) => Frame(MsgType.Status, [(byte)state]);

    public static PcState ReadStatus(byte[] p) => p.Length > 0 ? (PcState)p[0] : PcState.Unknown;

    public static byte[] Probe(uint seq)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, seq);
        return Frame(MsgType.Probe, b);
    }

    public static uint ReadProbe(byte[] p) => BinaryPrimitives.ReadUInt32LittleEndian(p);

    public static byte[] ProbeAck(uint seq, bool controlled)
    {
        var b = new byte[5];
        BinaryPrimitives.WriteUInt32LittleEndian(b, seq);
        b[4] = controlled ? (byte)1 : (byte)0;
        return Frame(MsgType.ProbeAck, b);
    }

    public static (uint seq, bool controlled) ReadProbeAck(byte[] p) =>
        (BinaryPrimitives.ReadUInt32LittleEndian(p), p[4] != 0);

    public static byte[] Empty(MsgType type) => Frame(type, ReadOnlySpan<byte>.Empty);
}

/// <summary>
/// 接続直後の握手。お互いに ID と乱数を送り、合言葉から作った HMAC で相手を確かめる。
/// 通信内容の暗号化はしない (LAN 内専用)。
/// </summary>
public static class Handshake
{
    const uint Magic = 0x4D444B44; // "DKDM"
    const byte Version = 5;
    const int HelloSize = 4 + 1 + 1 + 16 + 16;

    public sealed class Failed(string message) : Exception(message);

    public static async Task<(Guid peerId, ConnRole role)> RunAsync(
        Stream s, bool initiator, ConnRole role, Guid myId, string password, CancellationToken ct)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var token = timeout.Token;

        var myNonce = RandomNumberGenerator.GetBytes(16);
        var hello = new byte[HelloSize];
        BinaryPrimitives.WriteUInt32LittleEndian(hello, Magic);
        hello[4] = Version;
        hello[5] = initiator ? (byte)role : (byte)0;
        myId.TryWriteBytes(hello.AsSpan(6, 16));
        myNonce.CopyTo(hello, 22);
        await s.WriteAsync(hello, token);

        var peerHello = new byte[HelloSize];
        await s.ReadExactlyAsync(peerHello, token);
        if (BinaryPrimitives.ReadUInt32LittleEndian(peerHello) != Magic)
            throw new Failed("Dokodemo 以外からの接続です");
        if (peerHello[4] != Version)
            throw new Failed($"相手PCの Dokodemo の版が違います (相手 v{peerHello[4]}、このPC v{Version})。両方のPCを同じ版にしてください");
        var peerId = new Guid(peerHello.AsSpan(6, 16));
        if (peerId == myId)
            throw new Failed("自分自身に接続しています");
        var peerNonce = peerHello.AsSpan(22, 16).ToArray();
        var actualRole = initiator ? role : (ConnRole)peerHello[5];
        if (!Enum.IsDefined(actualRole))
            throw new Failed("不明な接続種別です");

        var key = SHA256.HashData(Encoding.UTF8.GetBytes(password));
        await s.WriteAsync(Proof(key, peerNonce, myNonce, myId), token);
        var peerProof = new byte[32];
        await s.ReadExactlyAsync(peerProof, token);
        if (!CryptographicOperations.FixedTimeEquals(peerProof, Proof(key, myNonce, peerNonce, peerId)))
            throw new Failed("パスワードが一致しません");

        return (peerId, actualRole);
    }

    static byte[] Proof(byte[] key, byte[] challenge, byte[] ownNonce, Guid ownId)
    {
        var data = new byte[16 + 16 + 16];
        challenge.CopyTo(data, 0);
        ownNonce.CopyTo(data, 16);
        ownId.TryWriteBytes(data.AsSpan(32));
        return HMACSHA256.HashData(key, data);
    }
}
