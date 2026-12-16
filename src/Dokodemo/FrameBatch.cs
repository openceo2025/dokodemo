using System.Buffers.Binary;

namespace Dokodemo;

/// <summary>
/// 送る前のフレームを 1 回の書き込みにまとめる。メッセージの形式は変えない。
///   ・続けて並んだマウスの移動は、移動量を足して 1 つにする (送るのが遅れてたまったときに、古い動きを順に再生しない)
///   ・ほかのものを送るなら、生存確認 (Ping) は省く (何か届けば相手は生きていると分かる)
/// </summary>
public sealed class OutgoingBatch
{
    readonly MemoryStream _buf = new();
    int _lastMoveAt = -1;

    public int Frames { get; private set; }
    public int MergedMoves { get; private set; }
    public int Length => (int)_buf.Length;
    public ReadOnlySpan<byte> Data => _buf.GetBuffer().AsSpan(0, (int)_buf.Length);

    public void Clear()
    {
        _buf.SetLength(0);
        _lastMoveAt = -1;
        Frames = 0;
        MergedMoves = 0;
    }

    public void Add(byte[] frame)
    {
        var type = (MsgType)frame[0];
        if (type == MsgType.Ping && _buf.Length > 0)
            return;
        if (type == MsgType.MouseMove && _lastMoveAt >= 0 && frame.Length == Protocol.HeaderSize + 8)
        {
            var span = _buf.GetBuffer().AsSpan(_lastMoveAt + Protocol.HeaderSize, 8);
            var add = frame.AsSpan(Protocol.HeaderSize, 8);
            BinaryPrimitives.WriteInt32LittleEndian(span, BinaryPrimitives.ReadInt32LittleEndian(span) + BinaryPrimitives.ReadInt32LittleEndian(add));
            BinaryPrimitives.WriteInt32LittleEndian(span[4..], BinaryPrimitives.ReadInt32LittleEndian(span[4..]) + BinaryPrimitives.ReadInt32LittleEndian(add[4..]));
            MergedMoves++;
            return;
        }
        _lastMoveAt = type == MsgType.MouseMove && frame.Length == Protocol.HeaderSize + 8 ? (int)_buf.Length : -1;
        _buf.Write(frame);
        Frames++;
    }
}

/// <summary>
/// 受け取ったバイト列からフレームを取り出す。メッセージの形式は変えない。
/// 届いた時点ですでに続けて並んでいるマウスの移動は、移動量を足して 1 つにする。
/// 回線が詰まって後からまとめて届いたときに、古い動きを 1 つずつ再現して遅れを引きずらないため。
/// 相手が古い版でも、同じように働く。
/// </summary>
public sealed class FrameReader
{
    const int Capacity = 2 * (Protocol.HeaderSize + Protocol.MaxPayload);
    readonly byte[] _buf = new byte[Capacity];
    int _start, _end;

    /// <summary>次に読み込む場所。</summary>
    public ArraySegment<byte> FreeSpace()
    {
        // 後ろの空きが 1 フレーム分より少なければ、残りを先頭へ寄せる
        if (Capacity - _end < Protocol.HeaderSize + Protocol.MaxPayload)
        {
            Buffer.BlockCopy(_buf, _start, _buf, 0, _end - _start);
            _end -= _start;
            _start = 0;
        }
        return new ArraySegment<byte>(_buf, _end, Capacity - _end);
    }

    public void Advance(int count) => _end += count;

    /// <summary>そろっているフレームを 1 つ取り出す。不正なフレーム長なら InvalidDataException。</summary>
    public bool TryRead(out MsgType type, out byte[] payload)
    {
        if (!Peek(_start, out type, out int len))
        {
            payload = [];
            return false;
        }
        payload = _buf.AsSpan(_start + Protocol.HeaderSize, len).ToArray();
        _start += Protocol.HeaderSize + len;

        if (type == MsgType.MouseMove && len == 8)
        {
            var (dx, dy) = Protocol.ReadMouseMove(payload);
            bool merged = false;
            while (Peek(_start, out var next, out int nextLen) && next == MsgType.MouseMove && nextLen == 8)
            {
                dx += BinaryPrimitives.ReadInt32LittleEndian(_buf.AsSpan(_start + Protocol.HeaderSize));
                dy += BinaryPrimitives.ReadInt32LittleEndian(_buf.AsSpan(_start + Protocol.HeaderSize + 4));
                _start += Protocol.HeaderSize + 8;
                merged = true;
            }
            if (merged)
            {
                BinaryPrimitives.WriteInt32LittleEndian(payload, dx);
                BinaryPrimitives.WriteInt32LittleEndian(payload.AsSpan(4), dy);
            }
        }
        if (_start == _end)
            _start = _end = 0;
        return true;
    }

    bool Peek(int at, out MsgType type, out int len)
    {
        type = 0;
        len = 0;
        if (_end - at < Protocol.HeaderSize)
            return false;
        len = BinaryPrimitives.ReadInt32LittleEndian(_buf.AsSpan(at + 1));
        if (len is < 0 or > Protocol.MaxPayload)
            throw new InvalidDataException($"不正なフレーム長: {len}");
        if (_end - at - Protocol.HeaderSize < len)
            return false;
        type = (MsgType)_buf[at];
        return true;
    }
}
