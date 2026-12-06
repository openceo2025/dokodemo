namespace Dokodemo;

/// <summary>
/// 画面の外周のうち「相手PCへ抜けられる部分」の判定。
/// 辺上の位置はモニター全体を囲む矩形に対する割合 t (0〜1、左端/上端が0) で表し、
/// 相手とのやり取りにもこの t をそのまま使う。
///
/// 通過範囲と辺は操作する側の設定だけで決まる。操作される側は、受け取った設定の
/// 反対側の辺・同じ範囲で「その回だけの」形を作り、そこから出入りする。
/// </summary>
public sealed class EdgeGeometry
{
    public IReadOnlyList<Rectangle> Monitors { get; }
    public Rectangle Bounds { get; }
    public EdgeSide Side { get; }
    public double Start { get; }
    public double End { get; }

    public EdgeGeometry(IEnumerable<Rectangle> monitors, EdgeSide side, double start, double end)
    {
        Monitors = monitors.Where(m => m.Width > 0 && m.Height > 0).ToArray();
        if (Monitors.Count == 0)
            throw new ArgumentException("モニターがありません", nameof(monitors));
        Bounds = Monitors.Aggregate(Rectangle.Union);
        Side = side;
        Start = Math.Clamp(Math.Min(start, end), 0, 1);
        End = Math.Clamp(Math.Max(start, end), 0, 1);
    }

    public static EdgeGeometry FromScreens(AppSettings s) =>
        new(Screen.AllScreens.Select(sc => sc.Bounds), s.Side, s.RangeStart, s.RangeEnd);

    public static EdgeSide Opposite(EdgeSide side) => side switch
    {
        EdgeSide.Left => EdgeSide.Right,
        EdgeSide.Right => EdgeSide.Left,
        EdgeSide.Top => EdgeSide.Bottom,
        _ => EdgeSide.Top,
    };

    /// <summary>同じモニター構成で、辺と範囲だけを差し替えた形を作る。</summary>
    public EdgeGeometry WithEdge(EdgeSide side, double start, double end) => new(Monitors, side, start, end);

    public bool IsOnScreen(Point p) => Monitors.Any(m => m.Contains(p));

    public Point ClampToScreen(Point p)
    {
        if (IsOnScreen(p))
            return p;
        var best = p;
        long bestDist = long.MaxValue;
        foreach (var m in Monitors)
        {
            var c = Clamp(m, p);
            long dx = c.X - p.X, dy = c.Y - p.Y;
            long d = dx * dx + dy * dy;
            if (d < bestDist)
            {
                bestDist = d;
                best = c;
            }
        }
        return best;
    }

    /// <summary>
    /// このPCで実際にマウスを動かしているときの判定 (フックで得た座標)。
    /// 通過範囲内の外周に触れた、または外側へはみ出したら辺上の位置 t を返す。
    /// </summary>
    public double? TryExit(Point raw)
    {
        var p = ClampToScreen(raw);
        if (p != raw && !IsBeyond(raw, p))
            return null;
        return PassageAt(p);
    }

    /// <summary>
    /// 相手から操作されているときの判定。移動先が画面外へ押し出されたときだけ t を返す
    /// (外周に触れただけでは戻らず、もうひと押しで戻る)。
    /// </summary>
    public double? TryExitMove(Point target)
    {
        if (IsOnScreen(target))
            return null;
        var p = ClampToScreen(target);
        if (!IsBeyond(target, p))
            return null;
        return PassageAt(p);
    }

    /// <summary>辺上の位置 t に対応する出現位置 (外周から inset ピクセル内側)。t は通過範囲内に収める。</summary>
    public Point EntryPoint(double t, int inset = 2)
    {
        t = Math.Clamp(t, Start, End);
        bool vertical = Side is EdgeSide.Left or EdgeSide.Right;
        int along = vertical
            ? Bounds.Top + (int)Math.Round(t * (Bounds.Height - 1))
            : Bounds.Left + (int)Math.Round(t * (Bounds.Width - 1));

        // その位置を横切るモニターのうち、いちばん外側にあるものを選ぶ
        var crossing = Monitors.Where(m => vertical ? m.Top <= along && along < m.Bottom : m.Left <= along && along < m.Right).ToList();
        if (crossing.Count == 0)
        {
            var nearest = Monitors.MinBy(m => vertical ? Distance(along, m.Top, m.Bottom) : Distance(along, m.Left, m.Right))!;
            crossing.Add(nearest);
            along = vertical ? Math.Clamp(along, nearest.Top, nearest.Bottom - 1) : Math.Clamp(along, nearest.Left, nearest.Right - 1);
        }

        Rectangle mon;
        Point p;
        switch (Side)
        {
            case EdgeSide.Left:
                mon = crossing.MinBy(m => m.Left);
                p = new Point(mon.Left + inset, along);
                break;
            case EdgeSide.Right:
                mon = crossing.MaxBy(m => m.Right);
                p = new Point(mon.Right - 1 - inset, along);
                break;
            case EdgeSide.Top:
                mon = crossing.MinBy(m => m.Top);
                p = new Point(along, mon.Top + inset);
                break;
            default:
                mon = crossing.MaxBy(m => m.Bottom);
                p = new Point(along, mon.Bottom - 1 - inset);
                break;
        }
        return Clamp(mon, p);
    }

    /// <summary>外周 (隣にモニターがない辺) にあり、かつ通過範囲内なら辺上の位置 t を返す。</summary>
    double? PassageAt(Point p)
    {
        var (ox, oy) = Outward;
        if (!IsOnScreen(p) || IsOnScreen(new Point(p.X + ox, p.Y + oy)))
            return null;
        double t = Side is EdgeSide.Left or EdgeSide.Right
            ? Fraction(p.Y, Bounds.Top, Bounds.Height)
            : Fraction(p.X, Bounds.Left, Bounds.Width);
        return t < Start || t > End ? null : t;
    }

    (int, int) Outward => Side switch
    {
        EdgeSide.Left => (-1, 0),
        EdgeSide.Right => (1, 0),
        EdgeSide.Top => (0, -1),
        _ => (0, 1),
    };

    bool IsBeyond(Point raw, Point clamped) => Side switch
    {
        EdgeSide.Left => raw.X < clamped.X,
        EdgeSide.Right => raw.X > clamped.X,
        EdgeSide.Top => raw.Y < clamped.Y,
        _ => raw.Y > clamped.Y,
    };

    static double Fraction(int v, int start, int length) =>
        length <= 1 ? 0.5 : Math.Clamp((v - start) / (double)(length - 1), 0, 1);

    static int Distance(int v, int lo, int hiExclusive) =>
        v < lo ? lo - v : v >= hiExclusive ? v - hiExclusive + 1 : 0;

    static Point Clamp(Rectangle r, Point p) =>
        new(Math.Clamp(p.X, r.Left, r.Right - 1), Math.Clamp(p.Y, r.Top, r.Bottom - 1));
}
