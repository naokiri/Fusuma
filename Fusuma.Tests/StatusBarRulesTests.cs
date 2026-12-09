namespace Fusuma.Tests;

public class StatusBarRulesTests
{
    [Fact]
    public void 初期値は通常の画面で表示_全画面で非表示()
    {
        var s = new AppSettings();
        Assert.True(StatusBarRules.IsPinned(s, fullScreen: false));
        Assert.False(StatusBarRules.IsPinned(s, fullScreen: true));
    }

    [Fact]
    public void 切り替えは今の画面の設定だけを変える()
    {
        var s = new AppSettings();
        Assert.False(StatusBarRules.Toggle(s, fullScreen: false));
        Assert.False(s.ShowStatusBar);
        Assert.False(s.ShowStatusBarInFullScreen);

        Assert.True(StatusBarRules.Toggle(s, fullScreen: true));
        Assert.True(s.ShowStatusBarInFullScreen);
        Assert.False(s.ShowStatusBar);
    }

    [Theory]
    [InlineData(true, false, true)]   // 常に表示
    [InlineData(false, true, true)]   // 非表示でも下端に近ければ出す
    [InlineData(false, false, false)]
    public void 表示するか(bool pinned, bool nearBottom, bool expected)
    {
        var s = new AppSettings { ShowStatusBar = pinned };
        Assert.Equal(expected, StatusBarRules.IsVisible(s, fullScreen: false, nearBottom));
    }

    [Fact]
    public void 全画面でも下端に近ければ出す()
    {
        var s = new AppSettings();
        Assert.False(StatusBarRules.IsVisible(s, fullScreen: true, mouseNearBottom: false));
        Assert.True(StatusBarRules.IsVisible(s, fullScreen: true, mouseNearBottom: true));
    }

    [Theory]
    [InlineData(500, 590, true)]   // 下端のすぐ上
    [InlineData(500, 600, true)]   // 下端ちょうど
    [InlineData(0, 590, true)]     // 左の角（左右の端も含む）
    [InlineData(800, 590, true)]   // 右の角
    [InlineData(500, 560, false)]  // 下端から離れている
    [InlineData(500, 601, false)]  // ウィンドウの外（下）
    [InlineData(-1, 590, false)]   // ウィンドウの外（左）
    [InlineData(801, 590, false)]  // ウィンドウの外（右）
    public void 下端に近いか_高さが小さいときは最低限の高さで測る(double x, double y, bool expected)
    {
        Assert.Equal(expected, StatusBarRules.IsNearBottom(x, y, 800, 600, barHeight: 20));
    }

    [Fact]
    public void ステータスバーが高ければその高さで測る()
    {
        Assert.True(StatusBarRules.IsNearBottom(500, 545, 800, 600, barHeight: 60));
        Assert.False(StatusBarRules.IsNearBottom(500, 535, 800, 600, barHeight: 60));
    }

    [Fact]
    public void 隠したステータスバーの高さが0でも最低限の高さで測る()
    {
        Assert.True(StatusBarRules.IsNearBottom(500, 580, 800, 600, barHeight: 0));
    }
}
