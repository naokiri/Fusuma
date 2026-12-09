namespace Fusuma.Tests;

public class BrowserStatusTests
{
    private static readonly ThumbnailActivity Idle = new(0, 0, 0, null);

    [Fact]
    public void フォルダを読んでいる最中はそれを出す()
    {
        var busy = new ThumbnailActivity(3, 2, 5, @"\\nas\books\a.zip");
        Assert.Equal("フォルダを読んでいます… books", BrowserStatus.Describe("books", busy, 0, 0));
    }

    [Fact]
    public void サムネイルを作っているときは名前と残りの数()
    {
        // 作っている 2（うち 1 つは名前を出す）＋ 作る待ち 5 ＋ 探している 3 → ほか 9 件
        var busy = new ThumbnailActivity(3, 2, 5, @"\\nas\books\a.zip");
        Assert.Equal("サムネイルを作っています… a.zip（ほか 9 件）", BrowserStatus.Describe(null, busy, 1, 10));
    }

    [Fact]
    public void 覚えていた一覧を読み直しているときはそれを出す()
    {
        Assert.Equal("フォルダの変更を確かめています… e", BrowserStatus.Describe("e", Idle, 0, 20504, refreshing: true));
    }

    [Fact]
    public void 止めているときはそれを出す()
    {
        // 作っている 1 は中止を待っているもの。待ち 4 と合わせて 5 件
        var paused = new ThumbnailActivity(2, 1, 4, @"C:\x\a.zip", Paused: true);
        Assert.Equal("ファイルを開いているあいだ、サムネイル作りを止めています（5 件待ち）", BrowserStatus.Describe(null, paused, 0, 9));
        // 止めていても、待っているものがなければ普段どおり
        Assert.Equal("ファイル 9", BrowserStatus.Describe(null, new ThumbnailActivity(0, 0, 0, null, Paused: true), 0, 9));
    }

    [Fact]
    public void 一つだけ作っているときは残りの数を出さない()
    {
        var busy = new ThumbnailActivity(0, 1, 0, @"C:\x\b.cbz");
        Assert.Equal("サムネイルを作っています… b.cbz", BrowserStatus.Describe(null, busy, 0, 1));
    }

    [Fact]
    public void 保存したものを探しているだけのとき()
    {
        var busy = new ThumbnailActivity(4, 0, 0, null);
        Assert.Equal("保存したサムネイルを読んでいます…（4 件）", BrowserStatus.Describe(null, busy, 0, 4));
    }

    [Fact]
    public void 絞り込んでいるときは全体の数も出す()
    {
        Assert.Equal("フォルダ 1・ファイル 4（絞り込み中・全 120 件）", BrowserStatus.Describe(null, Idle, 1, 4, filteredFrom: 120));
        Assert.Equal("一致するものはありません（絞り込み中・全 120 件）", BrowserStatus.Describe(null, Idle, 0, 0, filteredFrom: 120));
    }

    [Theory]
    [InlineData(3, 120, "フォルダ 3・ファイル 120")]
    [InlineData(0, 5, "ファイル 5")]
    [InlineData(2, 0, "フォルダ 2")]
    [InlineData(0, 0, "")]
    public void 何もしていなければ一覧の数(int folders, int files, string expected)
    {
        Assert.True(Idle.IsIdle);
        Assert.Equal(expected, BrowserStatus.Describe(null, Idle, folders, files));
    }
}

public class BrowserLayoutTests
{
    [Theory]
    [InlineData(300, 220, 100, 600, 300)]          // 範囲内はそのまま
    [InlineData(50, 220, 100, 600, 100)]           // 最小より狭くしない
    [InlineData(900, 220, 100, 600, 600)]          // 最大より広くしない
    [InlineData(0, 220, 100, 600, 220)]            // 壊れた値は初期値
    [InlineData(-5, 220, 100, 600, 220)]
    [InlineData(double.NaN, 220, 100, 600, 220)]
    [InlineData(double.PositiveInfinity, 220, 100, 600, 220)]
    [InlineData(900, 220, 100, double.NaN, 900)]   // 最大がわからないときは最小だけ守る
    [InlineData(500, 220, 180, 120, 180)]          // ウィンドウが狭すぎて最大が最小を下回るときは最小
    public void 幅を範囲に収める(double value, double fallback, double min, double max, double expected)
    {
        Assert.Equal(expected, BrowserLayout.Clamp(value, fallback, min, max));
    }
}
