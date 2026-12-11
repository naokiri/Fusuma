namespace Fusuma.Tests;

public class PageBarRulesTests
{
    [Theory]
    [InlineData(180, true, false, true)]   // 下端に近い
    [InlineData(180, false, true, true)]   // つまみを動かしている間は、下端から離れても出したまま
    [InlineData(180, false, false, false)]
    [InlineData(1, true, false, false)]    // 1 枚だけなら出さない
    [InlineData(0, true, true, false)]     // 何も開いていない
    public void 出すかどうか(int count, bool near, bool dragging, bool expected)
    {
        Assert.Equal(expected, PageBarRules.IsVisible(count, near, dragging));
    }

    [Theory]
    [InlineData(true, true, false, true)]    // スライダーの上
    [InlineData(true, false, true, true)]    // つまみを動かしている（スライダーの外へはみ出しても）
    [InlineData(true, false, false, false)]  // スライダーは出ているが、その上ではない
    [InlineData(false, true, false, false)]  // 隠れているスライダーの場所
    public void スライダーの操作中は左右のパネルを出さない(bool visible, bool over, bool dragging, bool expected)
    {
        Assert.Equal(expected, PageBarRules.HoldsEdgePanels(visible, over, dragging));
    }

    [Theory]
    [InlineData(11.4, 180, 11)]
    [InlineData(11.6, 180, 12)]
    [InlineData(-3, 180, 0)]
    [InlineData(500, 180, 179)]
    [InlineData(5, 0, 0)]
    public void 値をページの番号にする(double value, int count, int expected)
    {
        Assert.Equal(expected, PageBarRules.ToIndex(value, count));
    }

    [Theory]
    [InlineData(11, 1, 180, "12 / 180")]
    [InlineData(11, 2, 180, "12-13 / 180")]
    [InlineData(179, 2, 180, "180 / 180")]  // 最後のページは 1 枚
    public void ページ番号の表示(int first, int shown, int count, string expected)
    {
        Assert.Equal(expected, PageBarRules.Label(first, shown, count));
    }
}
