using Dokodemo;

namespace Dokodemo.Tests;

/// <summary>Windows の API を実際に呼んで、宣言や受け取り方が合っているかを確かめる。</summary>
public class NativeSmokeTests
{
    [Fact]
    public void 状態の取得が使える()
    {
        Native.OptOutOfPowerThrottling();
        Assert.NotNull(Native.LastInputTick());
        Assert.True(Native.InputDesktopAccessible());
        Assert.False(Native.ScreenSaverRunning());
    }

    [Fact]
    public void 画面の点灯状態の通知を受け取れる()
    {
        bool? displayOn = null;
        var thread = new Thread(() =>
        {
            using var host = new TrayApp.HostWindow();
            host.DisplayStateChanged += on => displayOn = on;
            // 登録直後に今の状態が届く
            var until = Environment.TickCount64 + 3000;
            while (displayOn == null && Environment.TickCount64 < until)
            {
                Application.DoEvents();
                Thread.Sleep(10);
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        Assert.True(displayOn); // テストを動かしている今は画面が点いている
    }

    [Fact]
    public void フックを付け直しても入力は一度だけ届く()
    {
        // 実際の操作と混ざらないよう、ふだん押されない F24 キーだけを数える
        const int VK_F24 = 0x87;
        int hits = 0;
        var hooks = new InputHooks((_, _, _) => false, (vk, _, _, _) =>
        {
            if (vk == VK_F24)
                Interlocked.Increment(ref hits);
            return false;
        });
        hooks.Start();
        try
        {
            hooks.Refresh();
            hooks.Refresh();
            Thread.Sleep(200);
            Key(VK_F24, up: false); // 目印なしで送る (目印付きはコールバックに来ない)
            Key(VK_F24, up: true);
            Thread.Sleep(300);
            Assert.Equal(2, hits);
        }
        finally
        {
            hooks.Dispose();
        }
    }

    static void Key(int vk, bool up)
    {
        var input = new Native.INPUT
        {
            type = Native.INPUT_KEYBOARD,
            U = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = (ushort)vk, dwFlags = up ? Native.KEYEVENTF_KEYUP : 0 } },
        };
        Native.SendInput(1, [input], System.Runtime.InteropServices.Marshal.SizeOf<Native.INPUT>());
    }
}
