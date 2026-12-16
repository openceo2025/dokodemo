namespace Dokodemo;

/// <summary>
/// 強制復帰キー (Esc 3 回・Ctrl+Alt+F12 など) を、入力フックを使わずに見つける。
/// キーボードの状態を短い間隔で読み、押した・離したの変化を ReclaimHotkey に渡す。
///
/// 入力フックは、Windows に外されたときや、このPCで管理者として動いている画面が前面にあるときに
/// キーボードの入力を受け取れない。そのときでも戻れるようにするための、もう 1 つの経路。
/// </summary>
internal sealed class HotkeyPoller
{
    // 修飾キーを先に見る (同じ間に Ctrl+Alt+F12 がまとめて押されても成立するように)
    static readonly int[] Keys =
    [
        Native.VK_LCONTROL, Native.VK_RCONTROL, 0xA0 /* 左 Shift */, 0xA1 /* 右 Shift */,
        Native.VK_LMENU, Native.VK_RMENU, 0x1B /* Esc */, Native.VK_F12,
    ];

    readonly bool[] _down = new bool[Keys.Length];
    ReclaimHotkey _hotkey = new();
    bool _primed;

    /// <summary>
    /// 状態を読む。強制復帰が成立したら true。
    /// 初めの 1 回 (と Reset の直後) は今の状態を覚えるだけで、押しっぱなしのキーを押したとは数えない。
    /// </summary>
    public bool Poll(Func<int, bool> isDown, long now)
    {
        bool hit = false;
        for (int i = 0; i < Keys.Length; i++)
        {
            bool d = isDown(Keys[i]);
            if (_primed && d != _down[i])
                hit |= _hotkey.Process(Keys[i], up: !d, now);
            _down[i] = d;
        }
        _primed = true;
        return hit;
    }

    public void Reset()
    {
        _primed = false;
        _hotkey = new ReclaimHotkey();
    }
}
