namespace Fusuma.Tests;

public class TreeAnchorTests
{
    private static readonly string[] QuickAccess = { @"E:\books", @"E:\books\manga", @"D:\" };

    [Theory]
    [InlineData(@"E:\books", @"E:\books")]              // 起点そのもの
    [InlineData(@"E:\books\manga\f", @"E:\books")]          // 深く入っても起点のまま
    [InlineData(@"e:\BOOKS\MANGA\F\", @"E:\books")]         // 大文字小文字・末尾の区切りは問わない
    public void 起点の中を移っているあいだは起点のまま(string location, string expected)
    {
        Assert.Equal(expected, TreeAnchor.Choose(@"E:\books", location, QuickAccess));
    }

    [Theory]
    [InlineData(@"E:\")]       // 上のフォルダへ出た
    [InlineData(@"E:\booksx")]     // 名前が起点で始まるだけの隣のフォルダ
    [InlineData(@"C:\Users")]  // 別の場所
    public void 起点の外へ出たらPCの枝に戻す(string location)
    {
        Assert.Null(TreeAnchor.Choose(@"E:\books", location, QuickAccess));
    }

    [Fact]
    public void 起点がなければPCの枝_クイックアクセスの中でも自分からは起点にしない()
    {
        // PC の枝からたどって入ったフォルダが、たまたまクイックアクセスの中でも PC のまま
        Assert.Null(TreeAnchor.Choose(null, @"E:\books\manga\f", QuickAccess));
    }

    [Fact]
    public void 入れ子の登録では実際に入ったほうを起点にする()
    {
        Assert.Equal(@"E:\books", TreeAnchor.Choose(@"E:\books", @"E:\books\manga\f", QuickAccess));
        Assert.Equal(@"E:\books\manga", TreeAnchor.Choose(@"E:\books\manga", @"E:\books\manga\f", QuickAccess));
        // 内側から入って、外側の登録の範囲まで上がったら、内側の起点からは出たので PC
        Assert.Null(TreeAnchor.Choose(@"E:\books\manga", @"E:\books", QuickAccess));
    }

    [Fact]
    public void 起点をクイックアクセスから外したら忘れる()
    {
        Assert.Null(TreeAnchor.Choose(@"E:\other", @"E:\other\y", QuickAccess));
    }

    [Fact]
    public void 起点は登録した表記で返す()
    {
        Assert.Equal(@"E:\books", TreeAnchor.Choose(@"e:\BOOKS\", @"E:\books\manga", QuickAccess));
    }

    [Fact]
    public void ドライブを登録した起点()
    {
        Assert.Equal(@"D:\", TreeAnchor.Choose(@"D:\", @"D:\a\b", QuickAccess));
        Assert.Equal(new[] { "a", "b" }, TreeAnchor.RelativeParts(@"D:\", @"D:\a\b"));
    }

    [Theory]
    [InlineData(@"E:\books", @"E:\books", new string[0])]
    [InlineData(@"E:\books", @"E:\books\manga\f\", new[] { "manga", "f" })]
    [InlineData(@"E:\books\", @"e:\BOOKS\manga", new[] { "manga" })]
    public void 起点からのフォルダ名の並び(string anchor, string location, string[] expected)
    {
        Assert.Equal(expected, TreeAnchor.RelativeParts(anchor, location));
    }
}
