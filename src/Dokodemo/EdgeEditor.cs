using System.Drawing.Drawing2D;

namespace Dokodemo;

/// <summary>
/// 設定画面でモニターの配置を描き、相手PC側の辺のうち通り抜けられる範囲を
/// 両端の丸をドラッグして決めるコントロール。
/// </summary>
internal sealed class EdgeEditor : Control
{
    const double MinSpan = 0.05;

    Rectangle[] _monitors = Array.Empty<Rectangle>();
    int _primaryIndex = -1;
    EdgeSide _side = EdgeSide.Right;
    double _start = 0.2, _end = 0.8;
    int _dragging; // 0: なし, 1: 開始側, 2: 終了側, 3: 範囲ごと
    double _dragOffset;

    public event EventHandler? RangeChanged;

    public EdgeEditor()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
        BackColor = Color.FromArgb(246, 247, 249);
        LoadScreens();
    }

    public double RangeStart => _start;
    public double RangeEnd => _end;

    public EdgeSide Side
    {
        get => _side;
        set
        {
            _side = value;
            Invalidate();
        }
    }

    public void SetRange(double start, double end)
    {
        _start = Math.Clamp(Math.Min(start, end), 0, 1);
        _end = Math.Clamp(Math.Max(start, end), 0, 1);
        Invalidate();
    }

    public void LoadScreens()
    {
        var screens = Screen.AllScreens;
        _monitors = screens.Select(s => s.Bounds).ToArray();
        _primaryIndex = Array.FindIndex(screens, s => s.Primary);
        Invalidate();
    }

    float Px(float logical) => logical * DeviceDpi / 96f;

    (float scale, PointF origin, Rectangle bounds) LayoutInfo()
    {
        var bounds = _monitors.Length > 0 ? _monitors.Aggregate(Rectangle.Union) : new Rectangle(0, 0, 1920, 1080);
        float margin = Px(56);
        float scale = Math.Min((Width - 2 * margin) / bounds.Width, (Height - 2 * margin) / bounds.Height);
        scale = Math.Max(scale, 0.0001f);
        var origin = new PointF(
            (Width - bounds.Width * scale) / 2 - bounds.Left * scale,
            (Height - bounds.Height * scale) / 2 - bounds.Top * scale);
        return (scale, origin, bounds);
    }

    RectangleF Map(Rectangle r)
    {
        var (scale, o, _) = LayoutInfo();
        return new RectangleF(o.X + r.Left * scale, o.Y + r.Top * scale, r.Width * scale, r.Height * scale);
    }

    (PointF a, PointF b) SideLine()
    {
        var (_, _, bounds) = LayoutInfo();
        var r = Map(bounds);
        float gap = Px(10);
        return _side switch
        {
            EdgeSide.Left => (new PointF(r.Left - gap, r.Top), new PointF(r.Left - gap, r.Bottom)),
            EdgeSide.Right => (new PointF(r.Right + gap, r.Top), new PointF(r.Right + gap, r.Bottom)),
            EdgeSide.Top => (new PointF(r.Left, r.Top - gap), new PointF(r.Right, r.Top - gap)),
            _ => (new PointF(r.Left, r.Bottom + gap), new PointF(r.Right, r.Bottom + gap)),
        };
    }

    static PointF Lerp(PointF a, PointF b, double t) =>
        new((float)(a.X + (b.X - a.X) * t), (float)(a.Y + (b.Y - a.Y) * t));

    double Project(Point p)
    {
        var (a, b) = SideLine();
        float dx = b.X - a.X, dy = b.Y - a.Y;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1)
            return 0;
        return Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
    }

    static float Distance(PointF a, Point b) => MathF.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    float DistanceToLine(Point p)
    {
        var (a, b) = SideLine();
        return Distance(Lerp(a, b, Project(p)), p);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

        using var monitorFill = new SolidBrush(Color.FromArgb(222, 228, 236));
        using var monitorBorder = new Pen(Color.FromArgb(120, 130, 145), Px(1.5f));
        using var labelBrush = new SolidBrush(Color.FromArgb(70, 80, 95));
        using var labelFont = new Font(Font.FontFamily, 10f);
        for (int i = 0; i < _monitors.Length; i++)
        {
            var r = Map(_monitors[i]);
            r.Inflate(-Px(1.5f), -Px(1.5f));
            g.FillRectangle(monitorFill, r);
            g.DrawRectangle(monitorBorder, r.X, r.Y, r.Width, r.Height);
            var text = i == _primaryIndex ? $"{i + 1} (メイン)" : $"{i + 1}";
            var size = g.MeasureString(text, labelFont);
            g.DrawString(text, labelFont, labelBrush, r.X + (r.Width - size.Width) / 2, r.Y + (r.Height - size.Height) / 2);
        }

        var (a, b) = SideLine();
        var accent = Color.FromArgb(37, 99, 235);
        using (var blocked = new Pen(Color.FromArgb(200, 205, 212), Px(6)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(blocked, a, b);
        var ps = Lerp(a, b, _start);
        var pe = Lerp(a, b, _end);
        using (var open = new Pen(accent, Px(6)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawLine(open, ps, pe);

        float hr = Px(8);
        using var handleFill = new SolidBrush(Color.White);
        using var handlePen = new Pen(accent, Px(2.5f));
        foreach (var p in new[] { ps, pe })
        {
            g.FillEllipse(handleFill, p.X - hr, p.Y - hr, hr * 2, hr * 2);
            g.DrawEllipse(handlePen, p.X - hr, p.Y - hr, hr * 2, hr * 2);
        }

        // 外側に「相手PC」の札と割合を描く
        using var smallFont = new Font(Font.FontFamily, 9f);
        using var accentBrush = new SolidBrush(accent);
        var mid = Lerp(ps, pe, 0.5);
        var label = $"相手PCへ  {_start * 100:0}%〜{_end * 100:0}%";
        var ls = g.MeasureString(label, smallFont);
        float off = Px(14);
        PointF pos = _side switch
        {
            EdgeSide.Left => new PointF(mid.X - off - ls.Height, mid.Y),
            EdgeSide.Right => new PointF(mid.X + off, mid.Y),
            EdgeSide.Top => new PointF(mid.X - ls.Width / 2, mid.Y - off - ls.Height),
            _ => new PointF(mid.X - ls.Width / 2, mid.Y + off),
        };
        if (_side is EdgeSide.Left or EdgeSide.Right)
        {
            // 縦の辺では文字を縦向きにする
            var state = g.Save();
            g.TranslateTransform(pos.X + ls.Height / 2, pos.Y);
            g.RotateTransform(_side == EdgeSide.Right ? 90 : -90);
            g.DrawString(label, smallFont, accentBrush, -ls.Width / 2, -ls.Height / 2);
            g.Restore(state);
        }
        else
        {
            g.DrawString(label, smallFont, accentBrush, pos);
        }
    }

    int HitHandle(Point p)
    {
        var (a, b) = SideLine();
        float tol = Px(12);
        float ds = Distance(Lerp(a, b, _start), p), de = Distance(Lerp(a, b, _end), p);
        if (Math.Min(ds, de) > tol)
            return 0;
        return ds <= de ? 1 : 2;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left)
            return;
        _dragging = HitHandle(e.Location);
        if (_dragging == 0 && DistanceToLine(e.Location) <= Px(12))
        {
            double t = Project(e.Location);
            if (t > _start && t < _end)
            {
                _dragging = 3; // 範囲の中をつかんだら範囲ごと動かす
                _dragOffset = t - _start;
            }
            else
            {
                _dragging = t <= _start ? 1 : 2;
                Drag(t);
            }
        }
        if (_dragging != 0)
            Capture = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (_dragging != 0)
        {
            Drag(Project(e.Location));
            return;
        }
        Cursor = HitHandle(e.Location) != 0 ? Cursors.Hand
            : DistanceToLine(e.Location) <= Px(12) ? (_side is EdgeSide.Left or EdgeSide.Right ? Cursors.SizeNS : Cursors.SizeWE)
            : Cursors.Default;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        _dragging = 0;
        Capture = false;
    }

    void Drag(double t)
    {
        switch (_dragging)
        {
            case 1:
                _start = Math.Min(t, _end - MinSpan);
                _start = Math.Max(0, _start);
                break;
            case 2:
                _end = Math.Max(t, _start + MinSpan);
                _end = Math.Min(1, _end);
                break;
            case 3:
                double span = _end - _start;
                _start = Math.Clamp(t - _dragOffset, 0, 1 - span);
                _end = _start + span;
                break;
        }
        // 1% 単位にそろえる
        _start = Math.Round(_start, 2);
        _end = Math.Round(_end, 2);
        Invalidate();
        RangeChanged?.Invoke(this, EventArgs.Empty);
    }
}
