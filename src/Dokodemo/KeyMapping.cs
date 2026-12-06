namespace Dokodemo;

/// <summary>相手PCへ送るキー。Numpad ならテンキーの数字で、相手側で NumLock をオンにしてから再現する。</summary>
public readonly record struct RemoteKey(ushort Vk, ushort Scan, bool Extended, bool Numpad);

/// <summary>
/// 操作側のキー入力を、相手PCで同じ意味になるように直す。
/// 相手はテンキーも NumLock キーもないノートPCのことがあるので、テンキーは常に数字として送る。
/// </summary>
public static class KeyMapping
{
    const int VK_LSHIFT = 0xA0;
    const int VK_RSHIFT = 0xA1;
    const int VK_NUMLOCK = 0x90;
    const ushort ScanLShift = 0x2A;
    const ushort ScanRShift = 0x36;

    /// <summary>テンキーの数字・小数点キーのスキャンコード (拡張なし) と、NumLock オン時の仮想キー。</summary>
    static readonly Dictionary<int, ushort> NumpadDigits = new()
    {
        [0x47] = 0x67, // 7 (Home)
        [0x48] = 0x68, // 8 (↑)
        [0x49] = 0x69, // 9 (PgUp)
        [0x4B] = 0x64, // 4 (←)
        [0x4C] = 0x65, // 5 (Clear)
        [0x4D] = 0x66, // 6 (→)
        [0x4F] = 0x61, // 1 (End)
        [0x50] = 0x62, // 2 (↓)
        [0x51] = 0x63, // 3 (PgDn)
        [0x52] = 0x60, // 0 (Ins)
        [0x53] = 0x6E, // . (Del)
    };

    /// <summary>送らないキーなら null。</summary>
    public static RemoteKey? ForRemote(int vk, int scan, bool extended)
    {
        // NumLock は送らない。テンキーは常に数字として送るので不要で、
        // テンキーのないノートPCで NumLock が入ると文字キーの一部が数字に変わることがある
        if (vk == VK_NUMLOCK)
            return null;

        // Shift は、フックが拡張キーの印を付けて報告することがあり (右 Shift など)、
        // そのまま送ると相手側で存在しないキーとして無視される。印を外して送る
        if (vk == VK_LSHIFT)
            return new RemoteKey(VK_LSHIFT, ScanLShift, false, false);
        if (vk == VK_RSHIFT)
            return new RemoteKey(VK_RSHIFT, ScanRShift, false, false);

        // テンキーの数字は、操作側・相手側の NumLock 状態に関係なく数字キーとして送る。
        // 矢印キーなど専用キーは拡張キーなのでここには当たらない
        if (!extended && NumpadDigits.TryGetValue(scan, out var digit))
            return new RemoteKey(digit, (ushort)scan, false, true);

        return new RemoteKey((ushort)vk, (ushort)scan, extended, false);
    }
}
