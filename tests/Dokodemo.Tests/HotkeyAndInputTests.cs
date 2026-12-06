using System.Drawing;
using System.Drawing.Imaging;
using Dokodemo;

namespace Dokodemo.Tests;

public class HotkeyAndInputTests
{
    const int LCtrl = 0xA2, RCtrl = 0xA3, LAlt = 0xA4, RAlt = 0xA5, F12 = 0x7B;

    [Fact]
    public void CtrlとAltを押しながらF12で成立する()
    {
        var h = new ReclaimHotkey();
        Assert.False(h.Process(LCtrl, false));
        Assert.False(h.Process(LAlt, false));
        Assert.True(h.Process(F12, false));
    }

    [Fact]
    public void 右側のCtrlやAltでも成立する()
    {
        var h = new ReclaimHotkey();
        h.Process(RCtrl, false);
        h.Process(RAlt, false);
        Assert.True(h.Process(F12, false));
    }

    [Fact]
    public void 片方だけやF12の解放では成立しない()
    {
        var h = new ReclaimHotkey();
        h.Process(LCtrl, false);
        Assert.False(h.Process(F12, false));
        h.Process(LAlt, false);
        Assert.False(h.Process(F12, true));
        h.Process(LCtrl, true);
        Assert.False(h.Process(F12, false));
    }

    [Fact]
    public void ShiftとAltを押しながらF12でも成立する()
    {
        var h = new ReclaimHotkey();
        h.Process(0xA1, false); // 右 Shift
        h.Process(LAlt, false);
        Assert.True(h.Process(F12, false));
    }

    [Fact]
    public void Escを素早く3回で成立する()
    {
        var h = new ReclaimHotkey();
        Assert.False(Tap(h, 1000));
        Assert.False(Tap(h, 1300));
        Assert.True(Tap(h, 1600));
        // 成立したら数え直す
        Assert.False(Tap(h, 1700));
    }

    [Fact]
    public void Escがゆっくりだと成立しない()
    {
        var h = new ReclaimHotkey();
        Assert.False(Tap(h, 0));
        Assert.False(Tap(h, 1000));
        Assert.False(Tap(h, 2000)); // 1回目から 1.5 秒を超えた
        Assert.True(Tap(h, 2400));  // 2〜4回目は 1.5 秒以内
    }

    [Fact]
    public void Escの押しっぱなしは数えない()
    {
        var h = new ReclaimHotkey();
        Assert.False(h.Process(0x1B, false, 0));
        Assert.False(h.Process(0x1B, false, 30));  // キーリピート
        Assert.False(h.Process(0x1B, false, 60));
        Assert.False(h.Process(0x1B, true, 90));
    }

    static bool Tap(ReclaimHotkey h, long at)
    {
        bool hit = h.Process(0x1B, false, at);
        h.Process(0x1B, true, at + 50);
        return hit;
    }

    [Theory]
    [InlineData(0, 1920)]
    [InlineData(1, 1920)]
    [InlineData(959, 1920)]
    [InlineData(1919, 1920)]
    [InlineData(2559, 2560)]
    [InlineData(4999, 5120)]
    public void 絶対座標はWindowsが戻したとき同じピクセルになる(int x, int width)
    {
        int abs = InputInjector.Normalize(x, width);
        Assert.InRange(abs, 0, 65535);
        Assert.Equal(x, (int)((long)abs * width / 65536));
    }

    [Fact]
    public void PNGからDIBを作れる()
    {
        using var bmp = new Bitmap(3, 2, PixelFormat.Format32bppArgb);
        bmp.SetPixel(0, 0, Color.FromArgb(255, 10, 20, 30));   // 左上
        bmp.SetPixel(2, 1, Color.FromArgb(255, 200, 100, 50)); // 右下
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);

        var dib = RawClipboard.PngToDib(ms.ToArray());
        Assert.Equal(40 + 3 * 2 * 4, dib.Length);
        Assert.Equal(3, BitConverter.ToInt32(dib, 4));
        Assert.Equal(2, BitConverter.ToInt32(dib, 8));
        // ボトムアップなので、左上の画素は2行目 (最後の行) の先頭にある。並びは BGRA
        int topLeft = 40 + 1 * 12;
        Assert.Equal(new byte[] { 30, 20, 10, 255 }, dib[topLeft..(topLeft + 4)]);
        int bottomRight = 40 + 0 * 12 + 2 * 4;
        Assert.Equal(new byte[] { 50, 100, 200, 255 }, dib[bottomRight..(bottomRight + 4)]);
    }
}

public class NoticeThrottleTests
{
    [Fact]
    public void 同じ通知は繰り返し出さない()
    {
        var t = new NoticeThrottle();
        Assert.True(t.ShouldShow("版が違います", 0));
        for (long now = 2000; now < NoticeThrottle.SameMessageMs; now += 2000)
            Assert.False(t.ShouldShow("版が違います", now));
        Assert.True(t.ShouldShow("版が違います", NoticeThrottle.SameMessageMs));
    }

    [Fact]
    public void 違う通知も立て続けには出さない()
    {
        var t = new NoticeThrottle();
        Assert.True(t.ShouldShow("A", 0));
        Assert.False(t.ShouldShow("B", 3000));
        Assert.True(t.ShouldShow("B", NoticeThrottle.AnyMessageMs));
    }
}
