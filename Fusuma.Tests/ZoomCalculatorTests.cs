using System.Windows;

namespace Fusuma.Tests;

public class ZoomCalculatorTests
{
    // 表示領域 1000×800 に対する、横長（2000×1000）・縦長（500×2000）・小さい（100×50）画像
    [Theory]
    [InlineData(ZoomMode.FitWindow, 2000, 1000, 0.5)]   // 横が先に当たる
    [InlineData(ZoomMode.FitWindow, 500, 2000, 0.4)]    // 縦が先に当たる
    [InlineData(ZoomMode.FitWindow, 100, 50, 10)]       // 小さい画像も収まる最大まで拡大する
    [InlineData(ZoomMode.FitWidth, 500, 2000, 2)]       // 縦ははみ出す
    [InlineData(ZoomMode.FitWidth, 2000, 1000, 0.5)]
    [InlineData(ZoomMode.FitHeight, 2000, 1000, 0.8)]   // 横ははみ出す
    [InlineData(ZoomMode.FitHeight, 500, 2000, 0.4)]
    [InlineData(ZoomMode.Original, 2000, 1000, 1)]
    [InlineData(ZoomMode.Custom, 2000, 1000, 1.5625)]
    public void 決め方ごとの倍率(ZoomMode mode, double width, double height, double expected)
    {
        Assert.Equal(expected, ZoomCalculator.ZoomFor(mode, width, height, 1000, 800, customZoom: 1.5625), 6);
    }

    [Fact]
    public void 倍率は範囲に収める()
    {
        // 1 ピクセルの画像を大画面に合わせても 64 倍まで、巨大な画像でも 0.01 倍まで
        Assert.Equal(ZoomCalculator.MaxZoom, ZoomCalculator.ZoomFor(ZoomMode.FitWindow, 1, 1, 4000, 3000, 1));
        Assert.Equal(ZoomCalculator.MinZoom, ZoomCalculator.ZoomFor(ZoomMode.FitWidth, 1_000_000, 10, 1000, 800, 1));
        Assert.Equal(ZoomCalculator.MaxZoom, ZoomCalculator.ZoomFor(ZoomMode.Custom, 100, 100, 1000, 800, 1000));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void 壊れた指定の倍率は原寸(double custom)
    {
        Assert.Equal(1.0, ZoomCalculator.Clamp(custom));
        Assert.Equal(1.0, ZoomCalculator.ZoomFor(ZoomMode.Custom, 100, 100, 1000, 800, custom));
    }

    [Fact]
    public void 表示領域や画像の大きさがないときは原寸()
    {
        // 最小化中は表示領域が 0
        Assert.Equal(1.0, ZoomCalculator.ZoomFor(ZoomMode.FitWindow, 2000, 1000, 0, 0, 3));
        Assert.Equal(1.0, ZoomCalculator.ZoomFor(ZoomMode.FitWidth, 0, 0, 1000, 800, 3));
        // 原寸・指定の倍率は表示領域がなくても変わらない
        Assert.Equal(3.0, ZoomCalculator.ZoomFor(ZoomMode.Custom, 2000, 1000, 0, 0, 3));
    }

    [Fact]
    public void 収まる向きは真ん中に置く()
    {
        Assert.Equal(new Point(250, 100), ZoomCalculator.Place(500, 600, 1000, 800, rightToLeft: true));
    }

    [Fact]
    public void はみ出す向きは読み始める側の端を見せる()
    {
        // 縦にはみ出したら上端
        Assert.Equal(new Point(250, 0), ZoomCalculator.Place(500, 2000, 1000, 800, rightToLeft: false));
        // 横にはみ出したら、右綴じは右端・左綴じは左端
        Assert.Equal(new Point(-600, 0), ZoomCalculator.Place(1600, 800, 1000, 800, rightToLeft: true));
        Assert.Equal(new Point(0, 0), ZoomCalculator.Place(1600, 800, 1000, 800, rightToLeft: false));
    }

    [Fact]
    public void 倍率を変えても真ん中に見えている所は動かない()
    {
        var center = new Point(500, 400);
        var pan = new Point(-120, 30);
        double oldZoom = 0.8, newZoom = 1.25;

        // 真ん中に見えている画像上の点（画像の左上からの距離、倍率 1 の単位）
        var before = new Point((center.X - pan.X) / oldZoom, (center.Y - pan.Y) / oldZoom);
        var newPan = ZoomCalculator.ZoomAround(pan, oldZoom, newZoom, center);
        var after = new Point((center.X - newPan.X) / newZoom, (center.Y - newPan.Y) / newZoom);

        Assert.Equal(before.X, after.X, 6);
        Assert.Equal(before.Y, after.Y, 6);
    }

    [Fact]
    public void 倍率が同じなら動かない()
    {
        var pan = new Point(-120, 30);
        Assert.Equal(pan, ZoomCalculator.ZoomAround(pan, 2, 2, new Point(500, 400)));
    }

    [Theory]
    [InlineData(ZoomMode.FitWindow, "ウィンドウに合わせる")]
    [InlineData(ZoomMode.FitWidth, "横幅に合わせる")]
    [InlineData(ZoomMode.FitHeight, "縦幅に合わせる")]
    [InlineData(ZoomMode.Original, "原寸")]
    [InlineData(ZoomMode.Custom, "指定の倍率")]
    public void 決め方の名前(ZoomMode mode, string expected)
    {
        Assert.Equal(expected, ZoomCalculator.Describe(mode));
    }
}
