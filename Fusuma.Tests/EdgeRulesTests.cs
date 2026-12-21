namespace Fusuma.Tests;

/// <summary>端から出るもの同士の組み合わせ。幅 1000 × 高さ 800、左のパネル 384（出す範囲 88）、右のパネル 44（出す範囲 88）、下端のバー 50</summary>
public class EdgeRulesTests
{
    private static EdgeLayout Layout(bool left = false, bool right = false, double rightWidth = 44) =>
        new(1000, 800, left, 384, 88, right, rightWidth, 88, 50);

    private static EdgeDecision Move(double x, double y, EdgeLayout layout, bool titleBarOnHover = true, bool usingSlider = false) =>
        EdgeRules.OnMouseMove(x, y, layout, titleBarOnHover, usingSlider);

    [Theory]
    //          x    y    title  bottom left   right
    [InlineData(500, 400, false, false, false, false)] // 真ん中
    [InlineData(500, 10, true, false, false, false)]   // 上
    [InlineData(500, 790, false, true, false, false)]  // 下
    [InlineData(88, 400, false, false, true, false)]   // 左（範囲ちょうど）
    [InlineData(89, 400, false, false, false, false)]
    [InlineData(912, 400, false, false, false, true)]  // 右（範囲ちょうど）
    [InlineData(911, 400, false, false, false, false)]
    [InlineData(10, 10, false, false, true, false)]    // 左上の角：パネルだけ
    [InlineData(990, 10, false, false, false, true)]   // 右上の角：パネルだけ
    [InlineData(10, 790, false, true, true, false)]    // 左下の角：下端のバーも
    [InlineData(990, 790, false, true, false, true)]   // 右下の角：下端のバーも
    public void 何も出ていないとき(double x, double y, bool title, bool bottom, bool left, bool right)
    {
        Assert.Equal(new EdgeDecision(title, bottom, left, right), Move(x, y, Layout()));
    }

    [Fact]
    public void 出ているパネルの上ではタイトルバーを出さない()
    {
        Assert.False(Move(300, 10, Layout(left: true)).TitleBar);
        Assert.True(Move(300, 10, Layout(left: false)).TitleBar);
        Assert.False(Move(700, 10, Layout(right: true, rightWidth: 404)).TitleBar);
        Assert.True(Move(700, 10, Layout(right: true, rightWidth: 44)).TitleBar); // アイコンの列だけなら、その外では出す
    }

    [Fact]
    public void 出ているパネルはもう一度出さない()
    {
        Assert.False(Move(10, 400, Layout(left: true)).Left);
        Assert.False(Move(990, 400, Layout(right: true)).Right);
    }

    [Fact]
    public void スライダーの操作中は左右のパネルを出さず_下端のバーは出したまま()
    {
        Assert.Equal(new EdgeDecision(false, true, false, false), Move(10, 770, Layout(), usingSlider: true));
        Assert.Equal(new EdgeDecision(false, true, false, false), Move(990, 770, Layout(), usingSlider: true));
        // つまみを持ったまま上へはみ出しても、パネルは出さない
        Assert.Equal(new EdgeDecision(false, false, false, false), Move(10, 400, Layout(), usingSlider: true));
    }

    [Fact]
    public void タイトルバーを常に表示する設定や全画面では_重ねて出さない()
    {
        Assert.False(Move(500, 10, Layout(), titleBarOnHover: false).TitleBar);
    }

    [Theory]
    [InlineData(500, 10, false, true)]
    [InlineData(990, 10, false, true)]   // 右端の閉じるボタンまでたどれる
    [InlineData(300, 10, false, true)]
    [InlineData(300, 10, true, false)]   // 左のパネルが出ていれば、その上では隠す
    [InlineData(500, 40, false, false)]
    public void タイトルバーを出したままにするか(double x, double y, bool leftOpen, bool expected)
    {
        Assert.Equal(expected, EdgeRules.KeepsTitleBar(x, y, Layout(left: leftOpen, right: true)));
    }

    [Theory]
    [InlineData(912, 400, true)]
    [InlineData(1000, 0, true)]
    [InlineData(911, 400, false)]
    [InlineData(1001, 400, false)]  // ウィンドウの外
    [InlineData(990, -1, false)]
    [InlineData(990, 801, false)]
    public void 右端の近くにいるか(double x, double y, bool expected)
    {
        Assert.Equal(expected, EdgeRules.IsNearRight(x, y, Layout(right: true)));
    }
}
