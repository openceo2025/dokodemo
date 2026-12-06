namespace Dokodemo;

/// <summary>
/// 相手PCを操作している間、画面中央に固定したカーソルを見えなくするための小さな透明ウィンドウ。
/// カーソルの真下に置き、透明なカーソルを設定する。フォーカスは奪わない。
/// </summary>
internal sealed class CursorHider : Form
{
    const int WS_EX_TOPMOST = 0x00000008;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_NOACTIVATE = 0x08000000;
    const int SizePx = 64;

    readonly Cursor _blank;

    public CursorHider()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        TopMost = true;
        BackColor = Color.Black;
        Opacity = 0.01;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(SizePx, SizePx);
        _blank = CreateBlankCursor();
        Cursor = _blank;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE;
            return cp;
        }
    }

    public void ShowAt(Point center)
    {
        Bounds = new Rectangle(center.X - SizePx / 2, center.Y - SizePx / 2, SizePx, SizePx);
        if (!Visible)
            Show();
        Cursor.Current = _blank;
    }

    public void HideCursorCover()
    {
        if (Visible)
            Hide();
    }

    static Cursor CreateBlankCursor()
    {
        // AND マスクがすべて 1、XOR マスクがすべて 0 → 完全に透明なカーソル
        var and = Enumerable.Repeat((byte)0xFF, 32 * 32 / 8).ToArray();
        var xor = new byte[32 * 32 / 8];
        var handle = Native.CreateCursor(Native.GetModuleHandle(null), 0, 0, 32, 32, and, xor);
        return handle != 0 ? new Cursor(handle) : Cursors.Default;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _blank.Dispose();
        base.Dispose(disposing);
    }
}
