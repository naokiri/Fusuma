namespace Fusuma.Tests;

public class TitleBarRulesTests
{
    [Fact]
    public void 初期値は表示して場所を取る()
    {
        var s = new AppSettings();
        Assert.True(s.ShowTitleBar);
        Assert.False(TitleBarRules.IsOverlay(s));
        Assert.True(TitleBarRules.IsVisible(s, fullScreen: false, mouseNearTop: false));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public void 非表示の設定では上端に近いときだけ重ねて出す(bool nearTop, bool expected)
    {
        var s = new AppSettings { ShowTitleBar = false };
        Assert.True(TitleBarRules.IsOverlay(s));
        Assert.Equal(expected, TitleBarRules.IsVisible(s, fullScreen: false, nearTop));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public void 全画面では出さない(bool show, bool nearTop)
    {
        var s = new AppSettings { ShowTitleBar = show };
        Assert.False(TitleBarRules.IsVisible(s, fullScreen: true, nearTop));
    }

    [Theory]
    [InlineData(500, 0, true)]     // 上端ちょうど
    [InlineData(500, 32, true)]    // タイトルバーの高さまで
    [InlineData(0, 10, true)]      // 左の角
    [InlineData(800, 10, true)]    // 右の角
    [InlineData(500, 33, false)]   // タイトルバーより下
    [InlineData(500, -1, false)]   // ウィンドウの外（上）
    [InlineData(-1, 10, false)]    // ウィンドウの外（左）
    [InlineData(801, 10, false)]   // ウィンドウの外（右）
    public void 上端に近いか(double x, double y, bool expected)
    {
        Assert.Equal(expected, TitleBarRules.IsNearTop(x, y, 800, 600));
    }

    // 幅 800 のウィンドウで、左のパネルが 300、右のパネルが 100 の幅
    [Theory]
    [InlineData(299, 10, false, false)]  // 左のパネルの上：出さない。出ていても隠す
    [InlineData(300, 10, true, true)]    // 画像の上
    [InlineData(700, 10, true, true)]
    [InlineData(701, 10, false, true)]   // 右のパネルの上：出さないが、出ていれば残す（閉じるボタンまでたどれるように）
    [InlineData(500, 33, false, false)]  // 上端から離れている
    [InlineData(801, 10, false, false)]  // ウィンドウの外
    public void 左右のパネルの上では出さない(double x, double y, bool show, bool keep)
    {
        Assert.Equal(show, TitleBarRules.ShouldShow(x, y, 800, 600, leftPanel: 300, rightPanel: 100));
        Assert.Equal(keep, TitleBarRules.ShouldKeep(x, y, 800, 600, leftPanel: 300));
    }

    [Fact]
    public void 最大化ではみ出した幅()
    {
        // 作業領域 (0,0)-(1920,1040) に対して、枠の太さ 8px だけ外へはみ出している
        var overhang = TitleBarRules.Overhang((-8, -8, 1928, 1048), (0, 0, 1920, 1040));
        Assert.Equal((8, 8, 8, 8), overhang);
    }

    [Fact]
    public void はみ出していなければ余白なし_内側の分は数えない()
    {
        Assert.Equal((0, 0, 0, 0), TitleBarRules.Overhang((0, 0, 1920, 1040), (0, 0, 1920, 1040)));
        Assert.Equal((0, 0, 0, 0), TitleBarRules.Overhang((100, 100, 900, 700), (0, 0, 1920, 1040)));
    }

    [Fact]
    public void 二台目のディスプレイでもはみ出した幅を測る()
    {
        var overhang = TitleBarRules.Overhang((1912, -8, 3848, 1088), (1920, 0, 3840, 1080));
        Assert.Equal((8, 8, 8, 8), overhang);
    }
}
