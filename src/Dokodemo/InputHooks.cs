using System.Runtime.InteropServices;

namespace Dokodemo;

/// <summary>
/// 低レベルのマウス・キーボードフック。専用スレッドでメッセージループを回し、
/// UI が忙しくてもフックの応答が遅れない (遅れると Windows にフックを外される) ようにする。
/// コールバックが true を返すとその入力はこのPCに届かない。
/// 自分で SendInput した入力 (目印付き) はコールバックに渡さない。
///
/// Windows 7 以降は、フックの応答が一度でも時間切れになると、通知なしにフックが外される。
/// 外れたままだと操作中に強制復帰キーも効かなくなるため、
/// 「フックを通らずに入力が届いた」ことを見つけたら付け直す (Refresh)。
/// </summary>
internal sealed class InputHooks : IDisposable
{
    public delegate bool MouseHandler(int message, Point pt, uint mouseData);
    public delegate bool KeyHandler(int vk, int scan, bool up, bool extended);

    const uint WM_APP_REHOOK = 0x8000 + 1;
    /// <summary>フックが最後に呼ばれてからこれ以上あとに入力があったら、フックを通らなかったとみなす。</summary>
    const int MissThresholdMs = 500;

    readonly MouseHandler _onMouse;
    readonly KeyHandler _onKey;
    readonly Native.HookProc _mouseProc;
    readonly Native.HookProc _keyProc;
    Thread? _thread;
    uint _threadId;
    nint _mouseHook, _keyHook;
    int _lastEventTick = Environment.TickCount;
    int _lastMissed;

    public InputHooks(MouseHandler onMouse, KeyHandler onKey)
    {
        _onMouse = onMouse;
        _onKey = onKey;
        _mouseProc = MouseProc;
        _keyProc = KeyProc;
    }

    public void Start()
    {
        using var ready = new ManualResetEventSlim();
        Exception? error = null;
        _thread = new Thread(() =>
        {
            _threadId = Native.GetCurrentThreadId();
            Native.MakeCurrentThreadTimeCritical();
            Install();
            if (_mouseHook == 0 || _keyHook == 0)
                error = new InvalidOperationException($"入力フックを設定できません (エラー {Marshal.GetLastWin32Error()})");
            ready.Set();
            if (error != null)
                return;
            while (Native.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                if (msg.hwnd == 0 && msg.message == WM_APP_REHOOK)
                {
                    Install();
                    continue;
                }
                Native.TranslateMessage(ref msg);
                Native.DispatchMessage(ref msg);
            }
            Native.UnhookWindowsHookEx(_mouseHook);
            Native.UnhookWindowsHookEx(_keyHook);
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Highest,
            Name = "InputHooks",
        };
        _thread.Start();
        ready.Wait();
        if (error != null)
            throw error;
    }

    /// <summary>
    /// フックを付け直す (フックのスレッドで行う)。新しいフックを付けてから古いものを外すので、
    /// その間に入力が素通りすることはない。同じスレッドで続けて行うため、1 つの入力が二重に届くこともない。
    /// </summary>
    void Install()
    {
        var module = Native.GetModuleHandle(null);
        var mouse = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseProc, module, 0);
        var key = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyProc, module, 0);
        if (mouse != 0)
        {
            if (_mouseHook != 0)
                Native.UnhookWindowsHookEx(_mouseHook); // Windows に外されていた場合は失敗するが問題ない
            _mouseHook = mouse;
        }
        if (key != 0)
        {
            if (_keyHook != 0)
                Native.UnhookWindowsHookEx(_keyHook);
            _keyHook = key;
        }
    }

    /// <summary>フックを付け直すよう頼む (どのスレッドからでも即座に戻る)。</summary>
    public void Refresh()
    {
        if (_thread != null)
            Native.PostThreadMessage(_threadId, WM_APP_REHOOK, 0, 0);
    }

    /// <summary>
    /// フックを通らずに届いた入力があったか。Windows にフックを外された、または
    /// このPCがロック画面などの保護された画面にいる (そこでの入力はフックに来ない) ときに true になる。
    /// 同じ入力について true を返すのは一度だけ。
    /// </summary>
    public bool MissedInput()
    {
        if (Native.LastInputTick() is not int last)
            return false;
        if (last == _lastMissed || !IsMissed(last, Volatile.Read(ref _lastEventTick)))
            return false;
        _lastMissed = last;
        return true;
    }

    /// <summary>最後の入力の時刻が、フックが最後に呼ばれた時刻より明らかに後か (TickCount の一周も考える)。</summary>
    public static bool IsMissed(int lastInputTick, int lastHookTick) => unchecked(lastInputTick - lastHookTick) > MissThresholdMs;

    nint MouseProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            Volatile.Write(ref _lastEventTick, Environment.TickCount);
            var info = Marshal.PtrToStructure<Native.MSLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != InputInjector.Signature)
            {
                try
                {
                    if (_onMouse((int)wParam, new Point(info.pt.X, info.pt.Y), info.mouseData))
                        return 1;
                }
                catch
                {
                    // フック内の例外で入力を止めない
                }
            }
        }
        return Native.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    nint KeyProc(int nCode, nint wParam, nint lParam)
    {
        if (nCode >= 0)
        {
            Volatile.Write(ref _lastEventTick, Environment.TickCount);
            var info = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (info.dwExtraInfo != InputInjector.Signature)
            {
                try
                {
                    bool up = (info.flags & Native.LLKHF_UP) != 0;
                    bool extended = (info.flags & Native.LLKHF_EXTENDED) != 0;
                    if (_onKey((int)info.vkCode, (int)info.scanCode, up, extended))
                        return 1;
                }
                catch
                {
                }
            }
        }
        return Native.CallNextHookEx(_keyHook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_thread == null)
            return;
        Native.PostThreadMessage(_threadId, Native.WM_QUIT, 0, 0);
        _thread.Join(1000);
        _thread = null;
    }
}
