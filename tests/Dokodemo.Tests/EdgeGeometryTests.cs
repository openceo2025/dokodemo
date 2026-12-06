using System.Drawing;
using Dokodemo;

namespace Dokodemo.Tests;

public class EdgeGeometryTests
{
    static readonly Rectangle Single = new(0, 0, 1920, 1080);

    [Fact]
    public void 右辺の中央は通れる()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Right, 0.2, 0.8);
        var t = g.TryExit(new Point(1919, 540));
        Assert.NotNull(t);
        Assert.Equal(0.5, t!.Value, 2);
    }

    [Fact]
    public void 角の近くでは止まる()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Right, 0.2, 0.8);
        Assert.Null(g.TryExit(new Point(1919, 10)));
        Assert.Null(g.TryExit(new Point(1919, 1070)));
    }

    [Fact]
    public void 設定していない辺では止まる()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Right, 0, 1);
        Assert.Null(g.TryExit(new Point(0, 540)));
        Assert.Null(g.TryExit(new Point(960, 0)));
        Assert.Null(g.TryExit(new Point(1000, 540)));
    }

    [Fact]
    public void 画面外へはみ出した座標でも判定できる()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Left, 0.2, 0.8);
        Assert.NotNull(g.TryExit(new Point(-5, 540)));
        Assert.Null(g.TryExit(new Point(-5, 5)));
    }

    [Fact]
    public void 隣にモニターがある境目は外周ではない()
    {
        var left = new Rectangle(0, 0, 1920, 1080);
        var right = new Rectangle(1920, 0, 1920, 1080);
        var g = new EdgeGeometry([left, right], EdgeSide.Right, 0, 1);
        Assert.Null(g.TryExit(new Point(1919, 540)));
        Assert.NotNull(g.TryExit(new Point(3839, 540)));
    }

    [Fact]
    public void 段違いのモニターでは外周にある部分だけ通れる()
    {
        // 右のモニターは下にずれている。右辺のうち上側には右モニターがないので左モニターの右端が外周になる
        var left = new Rectangle(0, 0, 1000, 1000);
        var right = new Rectangle(1000, 500, 1000, 1000);
        var g = new EdgeGeometry([left, right], EdgeSide.Right, 0, 1);
        Assert.NotNull(g.TryExit(new Point(1999, 1200)));
        Assert.NotNull(g.TryExit(new Point(999, 200)));
        Assert.Null(g.TryExit(new Point(999, 700)));
    }

    [Fact]
    public void 操作されている側は押し出したときだけ戻る()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Left, 0.2, 0.8);
        Assert.Null(g.TryExitMove(new Point(0, 540)));      // 端に触れただけ
        Assert.NotNull(g.TryExitMove(new Point(-3, 540)));  // 外へ押し出した
        Assert.Null(g.TryExitMove(new Point(-3, 20)));      // 角の近く
        Assert.Null(g.TryExitMove(new Point(500, -10)));    // 違う辺
    }

    [Fact]
    public void 出現位置は辺上の同じ割合で範囲内に収める()
    {
        var g = new EdgeGeometry([Single], EdgeSide.Left, 0.5, 1.0);
        var p = g.EntryPoint(0.75);
        Assert.Equal(2, p.X);
        Assert.InRange(p.Y, 809, 810);
        Assert.InRange(g.EntryPoint(0.1).Y, 539, 540); // 範囲より手前は範囲の端に寄せる
        Assert.Equal(1079, g.EntryPoint(1.0).Y);
    }

    [Fact]
    public void 出現位置は段違いでも画面内に収まる()
    {
        var left = new Rectangle(0, 0, 1000, 1000);
        var right = new Rectangle(1000, 500, 1000, 1000);
        var g = new EdgeGeometry([left, right], EdgeSide.Right, 0, 1);
        var top = g.EntryPoint(0.0);
        Assert.True(g.IsOnScreen(top));
        Assert.Equal(997, top.X); // 上側は左モニターの右端
        var bottom = g.EntryPoint(1.0);
        Assert.Equal(1997, bottom.X);
    }

    [Fact]
    public void 操作される側は反対の辺から同じ範囲で出入りする()
    {
        // 操作側 A: 右辺の 30%〜70% が通り道
        var a = new EdgeGeometry([Single], EdgeSide.Right, 0.3, 0.7);
        // 操作される側 B: 解像度が違い、自分の設定は上辺 (無関係)
        var bOwn = new EdgeGeometry([new Rectangle(0, 0, 2560, 1440)], EdgeSide.Top, 0, 1);
        var session = bOwn.WithEdge(EdgeGeometry.Opposite(a.Side), a.Start, a.End);
        Assert.Equal(EdgeSide.Left, session.Side);

        var t = a.TryExit(new Point(1919, 540))!.Value;
        var entry = session.EntryPoint(t);
        Assert.Equal(2, entry.X);            // 左辺から出てくる
        Assert.InRange(entry.Y, 719, 720);   // 辺の同じ割合の位置

        // 左辺の範囲内から押し出すと戻る。範囲外 (角のあたり) では戻らない
        var back = session.TryExitMove(new Point(-1, entry.Y))!.Value;
        Assert.Equal(t, back, 2);
        Assert.Null(session.TryExitMove(new Point(-1, 100)));
        Assert.Null(session.TryExitMove(new Point(2565, 720)));  // 右辺からは戻らない

        // A に戻ったときも右辺の同じ割合の位置に出る
        var home = a.EntryPoint(back);
        Assert.Equal(1917, home.X);
        Assert.InRange(home.Y, 539, 540);
    }
}
