using System.Windows;

namespace Fusuma.Tests;

/// <summary>前回のウィンドウの位置を画面に収める計算のテスト（座標は画面のピクセル）</summary>
public class WindowPlacementTests
{
    // 1920×1080 のディスプレイ（下にタスクバー 40）と、その右に 1280×1024 のディスプレイ
    private static readonly Rect Main = new(0, 0, 1920, 1040);
    private static readonly Rect Right = new(1920, 0, 1280, 984);
    private static readonly Rect[] Both = { Main, Right };
    private static readonly Rect[] MainOnly = { Main };

    [Fact]
    public void 画面の中にあればそのまま()
    {
        var w = new Rect(100, 100, 1080, 720);
        Assert.Equal(w, WindowPlacement.Fit(w, MainOnly));
    }

    [Fact]
    public void 二つのディスプレイにまたがっていてもそのまま()
    {
        var w = new Rect(1500, 100, 1080, 720);
        Assert.Equal(w, WindowPlacement.Fit(w, Both));
    }

    [Fact]
    public void 一部がはみ出していてもタイトルバーをつかめればそのまま()
    {
        var w = new Rect(1500, 600, 1080, 720); // 右と下がはみ出している
        Assert.Equal(w, WindowPlacement.Fit(w, MainOnly));
    }

    [Fact]
    public void 外したディスプレイにあったウィンドウは残ったディスプレイへ動かす()
    {
        // 右のディスプレイにあったが、そのディスプレイを外した
        var w = new Rect(2200, 100, 1000, 700);
        var fitted = WindowPlacement.Fit(w, MainOnly);
        Assert.Equal(new Rect(920, 100, 1000, 700), fitted); // 大きさは変えず、右端に寄せる
    }

    [Fact]
    public void 左や上の画面外にあれば画面の端へ()
    {
        var fitted = WindowPlacement.Fit(new Rect(-3000, -2000, 800, 600), MainOnly);
        Assert.Equal(new Rect(0, 0, 800, 600), fitted);
    }

    [Fact]
    public void タイトルバーだけが上に隠れているときも収める()
    {
        // ウィンドウの下の方は見えているが、タイトルバーが画面の上の外にあって動かせない
        var fitted = WindowPlacement.Fit(new Rect(100, -100, 800, 600), MainOnly);
        Assert.Equal(new Rect(100, 0, 800, 600), fitted);
    }

    [Fact]
    public void タイトルバーがほんの少ししか見えていなければ収める()
    {
        // 右端に 50 ピクセルだけ見えている（つかみにくい）
        var fitted = WindowPlacement.Fit(new Rect(1870, 100, 800, 600), MainOnly);
        Assert.Equal(new Rect(1120, 100, 800, 600), fitted);
    }

    [Fact]
    public void ディスプレイより大きければ縮める()
    {
        // 大きなディスプレイで使っていた大きなウィンドウが、小さなディスプレイだけになった
        var fitted = WindowPlacement.Fit(new Rect(2000, 50, 2500, 1400), new[] { Right with { X = 0 } });
        Assert.Equal(new Rect(0, 0, 1280, 984), fitted);
    }

    [Fact]
    public void どのディスプレイとも重ならなければ一番近いディスプレイへ()
    {
        // 右のディスプレイのさらに右（遠く）にある
        var fitted = WindowPlacement.Fit(new Rect(5000, 200, 800, 600), Both);
        Assert.Equal(new Rect(2400, 200, 800, 600), fitted);
    }

    [Fact]
    public void 一番重なっているディスプレイへ収める()
    {
        // タイトルバーは上に隠れていて、体は主に右のディスプレイにある
        var fitted = WindowPlacement.Fit(new Rect(1800, -50, 800, 600), Both);
        Assert.Equal(new Rect(1920, 0, 800, 600), fitted);
    }

    [Fact]
    public void ディスプレイの情報がなければそのまま()
    {
        var w = new Rect(-5000, -5000, 800, 600);
        Assert.Equal(w, WindowPlacement.Fit(w, Array.Empty<Rect>()));
    }

    [Theory]
    [InlineData(10, 20, 800, 600, true)]
    [InlineData(10, 20, 0, 600, false)]
    [InlineData(10, 20, 800, -1, false)]
    [InlineData(double.NaN, 20, 800, 600, false)]
    [InlineData(10, double.PositiveInfinity, 800, 600, false)]
    public void 保存した値が使えるか(double left, double top, double width, double height, bool valid)
    {
        var s = new WindowPlacementSetting { Left = left, Top = top, Width = width, Height = height };
        Assert.Equal(valid, s.IsValid);
    }
}
