namespace Fusuma.Tests;

public class BrowserFilterTests
{
    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static BrowserItem Item(string name, BrowserItemKind kind = BrowserItemKind.Archive) =>
        new(kind, $@"C:\x\{name}", name, T0);

    private static readonly List<BrowserItem> Items = new()
    {
        Item("Vol", BrowserItemKind.Folder),
        Item("Sample Vol.01.zip"),
        Item("sample vol.02.cbz"),
        Item("写真集_SAMPLE.7z"),
        Item("other.jpg", BrowserItemKind.Image),
    };

    [Fact]
    public void 大文字小文字を区別しないときは名前の一部に含むもの()
    {
        var result = BrowserFilter.Apply(Items, "sample", caseSensitive: false);
        Assert.Equal(new[] { "Sample Vol.01.zip", "sample vol.02.cbz", "写真集_SAMPLE.7z" }, result.Select(i => i.Name));
    }

    [Fact]
    public void 大文字小文字を区別するときは完全に同じ並びだけ()
    {
        var result = BrowserFilter.Apply(Items, "Vol", caseSensitive: true);
        Assert.Equal(new[] { "Vol", "Sample Vol.01.zip" }, result.Select(i => i.Name));
    }

    [Fact]
    public void フォルダも絞り込みの対象で_元の並び順のまま()
    {
        var result = BrowserFilter.Apply(Items, "vol", caseSensitive: false);
        Assert.Equal(new[] { "Vol", "Sample Vol.01.zip", "sample vol.02.cbz" }, result.Select(i => i.Name));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void 空なら絞り込まない(string? text)
    {
        Assert.False(BrowserFilter.IsActive(text));
        Assert.Same(Items, BrowserFilter.Apply(Items, text, caseSensitive: true));
    }

    [Fact]
    public void 前後の空白は無視し_間の空白は文字として扱う()
    {
        Assert.True(BrowserFilter.Matches("Sample Vol.01.zip", "  e V ", caseSensitive: true));
        Assert.False(BrowserFilter.Matches("SampleVol.01.zip", "e V", caseSensitive: true));
    }

    [Fact]
    public void 括弧の中を出てきた順に取り出す()
    {
        Assert.Equal(new[] { "C99", "サークル名", "作者名", "完結" },
            BrowserFilter.BracketedParts("(C99) [サークル名 (作者名)] タイトル 第1巻 [完結].zip"));
    }

    [Fact]
    public void 外側は内側の括弧を除いた残り_その次に内側()
    {
        Assert.Equal(new[] { "foo", "bar" }, BrowserFilter.BracketedParts("[foo (bar)] baz"));
        // 何重でも、同じ種類の括弧でも
        Assert.Equal(new[] { "a", "b", "c" }, BrowserFilter.BracketedParts("[a [b (c)]] d.zip"));
        Assert.Equal(new[] { "x", "y" }, BrowserFilter.BracketedParts("(x (y)).zip"));
        // 内側が途中にあっても、残りの前後をつなぐ
        Assert.Equal(new[] { "前 後", "中" }, BrowserFilter.BracketedParts("[前 (中) 後].zip"));
        // 内側を除くと何も残らなければ、外側は出さない。後でまた出てきても一度だけ
        Assert.Equal(new[] { "z" }, BrowserFilter.BracketedParts("[(z)] [z].zip"));
    }

    [Theory]
    [InlineData("a (b) c [d]", "a c")]
    [InlineData("(b)", "")]
    [InlineData("a (未完", "a (未完")]   // 閉じていない括弧は残す
    [InlineData("a（全角）b", "a b")]
    public void 括弧の部分を除く(string text, string expected)
    {
        Assert.Equal(expected, BrowserFilter.RemoveBracketed(text));
    }

    [Fact]
    public void 全角の括弧も取り出す()
    {
        Assert.Equal(new[] { "作者", "サークル", "特典" },
            BrowserFilter.BracketedParts("（作者）［サークル］タイトル【特典】.cbz"));
    }

    [Theory]
    [InlineData("タイトル.zip")]          // 括弧なし
    [InlineData("タイトル (未完.zip")]    // 閉じていない
    [InlineData("タイトル ( ) [].zip")]   // 中が空
    public void 括弧がない_閉じていない_空なら取り出さない(string name)
    {
        Assert.Empty(BrowserFilter.BracketedParts(name));
    }

    [Fact]
    public void 種類の違う括弧が交差したら_先に開いた組だけを取り出す()
    {
        // ( は ) で閉じる。その後ろの "c]" は開いていないので無視
        Assert.Equal(new[] { "a [b" }, BrowserFilter.BracketedParts("(a [b) c].zip"));
    }

    [Fact]
    public void 同じ文字列は一度だけ_大文字小文字は問わない()
    {
        Assert.Equal(new[] { "Author" }, BrowserFilter.BracketedParts("[Author] 1 (author).zip"));
    }

    [Fact]
    public void 拡張子は見ない_拡張子の手前の括弧は見る()
    {
        Assert.Equal(new[] { "x" }, BrowserFilter.BracketedParts("[x] title.(zip)"));
        Assert.Equal(new[] { "版" }, BrowserFilter.BracketedParts("title.(版).zip"));
    }

    [Fact]
    public void 日本語も部分文字列で探せる()
    {
        Assert.Single(BrowserFilter.Apply(Items, "写真", caseSensitive: true));
        Assert.Empty(BrowserFilter.Apply(Items, "存在しない", caseSensitive: false));
    }
}
