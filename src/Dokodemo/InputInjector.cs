using System.Runtime.InteropServices;

namespace Dokodemo;

/// <summary>
/// 相手から届いた入力をこのPCで再現する。押しっぱなしのキーやボタンを覚えておき、
/// 操作が戻るときや切断時にまとめて離す (押しっぱなしで残らないように)。
/// </summary>
internal sealed class InputInjector
{
    /// <summary>自分が送った入力の目印。フック側でこれを見て無視する。</summary>
    public const nint Signature = 0x444B444D;

    static readonly int InputSize = Marshal.SizeOf<Native.INPUT>();

    readonly object _gate = new();
    readonly HashSet<RemoteKey> _keysDown = new();
    readonly HashSet<MouseButton> _buttonsDown = new();

    public bool AnyButtonDown
    {
        get
        {
            lock (_gate)
                return _buttonsDown.Count > 0;
        }
    }

    public void MoveTo(Point p)
    {
        var vs = Native.VirtualScreen();
        SendMouse(Normalize(p.X - vs.Left, vs.Width), Normalize(p.Y - vs.Top, vs.Height), 0,
            Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK);
    }

    /// <summary>
    /// ピクセル位置を 0〜65535 の絶対座標にする。Windows は pixel = abs * size / 65536 (切り捨て) で
    /// 戻すので、切り上げておくとちょうど同じピクセルに着く。
    /// </summary>
    public static int Normalize(int offset, int size) =>
        Math.Clamp((int)Math.Ceiling(offset * 65536.0 / Math.Max(1, size)), 0, 65535);

    /// <summary>
    /// 画面を点けるため、マウスを 1 ピクセル動かして戻す (人がマウスに触れたのと同じ扱いになる)。
    /// 合わせて画面オフまでの時間も先送りする。
    /// </summary>
    public void WakeDisplay()
    {
        Native.SetThreadExecutionState(Native.ES_DISPLAY_REQUIRED | Native.ES_SYSTEM_REQUIRED);
        SendMouse(1, 0, 0, Native.MOUSEEVENTF_MOVE);
        SendMouse(-1, 0, 0, Native.MOUSEEVENTF_MOVE);
    }

    public void Button(MouseButton button, bool down)
    {
        lock (_gate)
        {
            if (down)
                _buttonsDown.Add(button);
            else
                _buttonsDown.Remove(button);
        }
        SendButton(button, down);
    }

    public void Wheel(int delta, bool horizontal) =>
        SendMouse(0, 0, unchecked((uint)delta), horizontal ? Native.MOUSEEVENTF_HWHEEL : Native.MOUSEEVENTF_WHEEL);

    public void Key(RemoteKey key, bool up)
    {
        if (!up)
        {
            // テンキーの数字は、このPCの NumLock をオンにしてから送る。
            // Citrix などキーの位置 (スキャンコード) で読むアプリでも数字になる。
            // ほかのキーを押すときは元に戻す (NumLock で文字キーが数字に変わるノートPCがあるため)
            if (key.Numpad)
                ForceNumLockOn();
            else if (!IsModifier(key.Vk))
                RestoreNumLock();
        }
        lock (_gate)
        {
            if (up)
                _keysDown.Remove(key);
            else
                _keysDown.Add(key);
        }
        SendKey(key.Vk, key.Scan, up, key.Extended, byScan: key.Scan != 0);
    }

    public void ReleaseAll()
    {
        RemoteKey[] keys;
        MouseButton[] buttons;
        lock (_gate)
        {
            keys = _keysDown.ToArray();
            buttons = _buttonsDown.ToArray();
            _keysDown.Clear();
            _buttonsDown.Clear();
        }
        foreach (var key in keys)
            SendKey(key.Vk, key.Scan, true, key.Extended, byScan: key.Scan != 0);
        foreach (var b in buttons)
            SendButton(b, false);
        RestoreNumLock();
    }

    const ushort VK_NUMLOCK = 0x90;
    bool _numLockForced;

    public static bool NumLockOn => (Native.GetKeyState(VK_NUMLOCK) & 1) != 0;

    void ForceNumLockOn()
    {
        if (NumLockOn)
            return;
        TapNumLock();
        _numLockForced = true;
    }

    void RestoreNumLock()
    {
        if (!_numLockForced)
            return;
        _numLockForced = false;
        if (NumLockOn)
            TapNumLock();
    }

    static void TapNumLock()
    {
        SendKey(VK_NUMLOCK, 0x45, false, true, byScan: false);
        SendKey(VK_NUMLOCK, 0x45, true, true, byScan: false);
    }

    static bool IsModifier(ushort vk) => vk is 0x10 or 0x11 or 0x12 or (>= 0xA0 and <= 0xA5) or 0x5B or 0x5C;

    static void SendButton(MouseButton button, bool down)
    {
        var (flags, data) = button switch
        {
            MouseButton.Left => (down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP, 0u),
            MouseButton.Right => (down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP, 0u),
            MouseButton.Middle => (down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP, 0u),
            MouseButton.X1 => (down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP, 1u),
            _ => (down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP, 2u),
        };
        SendMouse(0, 0, data, flags);
    }

    static void SendMouse(int dx, int dy, uint data, uint flags)
    {
        var input = new Native.INPUT
        {
            type = Native.INPUT_MOUSE,
            U = new Native.InputUnion
            {
                mi = new Native.MOUSEINPUT { dx = dx, dy = dy, mouseData = data, dwFlags = flags, dwExtraInfo = Signature },
            },
        };
        Native.SendInput(1, [input], InputSize);
    }

    static void SendKey(ushort vk, ushort scan, bool up, bool extended, bool byScan)
    {
        uint flags = (up ? Native.KEYEVENTF_KEYUP : 0) | (extended ? Native.KEYEVENTF_EXTENDEDKEY : 0);
        // 通常はスキャンコードで送る (キーボード配列の違いに左右されにくく、Citrix などにも届く)
        if (byScan)
            flags |= Native.KEYEVENTF_SCANCODE;
        var input = new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            U = new Native.InputUnion
            {
                ki = new Native.KEYBDINPUT { wVk = vk, wScan = scan, dwFlags = flags, dwExtraInfo = Signature },
            },
        };
        Native.SendInput(1, [input], InputSize);
    }
}
