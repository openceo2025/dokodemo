namespace Dokodemo;

/// <summary>
/// 強制復帰キーの検出。このPCの物理キーボードの状態をモードに関係なく常に追いかける。
/// 覚えていなくても戻れるように、次のどれでも成立する。
///   ・Esc を 1.5 秒以内に 3 回押す
///   ・Ctrl+Alt+F12 または Shift+Alt+F12
/// </summary>
internal sealed class ReclaimHotkey
{
    public const string Text = "Esc を素早く3回 (または Ctrl+Alt+F12)";

    const int VK_SHIFT = 0x10;
    const int VK_CONTROL = 0x11;
    const int VK_MENU = 0x12;
    const int VK_ESCAPE = 0x1B;
    const int VK_LSHIFT = 0xA0;
    const int VK_RSHIFT = 0xA1;
    const int EscWindowMs = 1500;

    bool _ctrl, _rctrl, _shift, _rshift, _alt, _ralt;
    bool _escHeld;
    readonly long[] _escTimes = [long.MinValue, long.MinValue, long.MinValue];
    int _escIndex;

    public bool Process(int vk, bool up) => Process(vk, up, Environment.TickCount64);

    /// <summary>キーの押下・解放を渡す。強制復帰が成立したら true。</summary>
    public bool Process(int vk, bool up, long now)
    {
        switch (vk)
        {
            case Native.VK_LCONTROL or VK_CONTROL: _ctrl = !up; return false;
            case Native.VK_RCONTROL: _rctrl = !up; return false;
            case VK_LSHIFT or VK_SHIFT: _shift = !up; return false;
            case VK_RSHIFT: _rshift = !up; return false;
            case Native.VK_LMENU or VK_MENU: _alt = !up; return false;
            case Native.VK_RMENU: _ralt = !up; return false;
            case VK_ESCAPE:
                return OnEscape(up, now);
        }
        return !up && vk == Native.VK_F12 && (_alt || _ralt) && (_ctrl || _rctrl || _shift || _rshift);
    }

    bool OnEscape(bool up, long now)
    {
        if (up)
        {
            _escHeld = false;
            return false;
        }
        // 押しっぱなしによるキーリピートは数えない
        if (_escHeld)
            return false;
        _escHeld = true;
        _escTimes[_escIndex] = now;
        _escIndex = (_escIndex + 1) % _escTimes.Length;
        long oldest = _escTimes[_escIndex];
        if (oldest != long.MinValue && now - oldest <= EscWindowMs)
        {
            Array.Fill(_escTimes, long.MinValue);
            return true;
        }
        return false;
    }
}
