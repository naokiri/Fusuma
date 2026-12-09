namespace Fusuma.Tests;

public class FolderSorterTests
{
    private static readonly DateTime T0 = new(2024, 1, 1);

    private static BrowserItem Folder(string name, int modDay = 0, int createDay = 0) =>
        new(BrowserItemKind.Folder, $@"C:\x\{name}", name, T0.AddDays(modDay)) { Created = T0.AddDays(createDay) };

    private static BrowserItem File(string name, int modDay = 0, int createDay = 0, long size = 0, string dir = @"C:\x") =>
        new(BrowserItemKind.Archive, $@"{dir}\{name}", name, T0.AddDays(modDay)) { Created = T0.AddDays(createDay), Size = size };

    private static string[] Names(IEnumerable<BrowserItem> items) => items.Select(i => i.Name).ToArray();

    private static List<BrowserItem> Sample() => new()
    {
        File("b.zip", modDay: 1, createDay: 3, size: 300),
        Folder("zeta", modDay: 5, createDay: 1),
        File("a10.zip", modDay: 3, createDay: 1, size: 100),
        Folder("alpha", modDay: 2, createDay: 4),
        File("a2.zip", modDay: 2, createDay: 2, size: 200),
    };

    [Fact]
    public void 名前の昇順は自然順で_フォルダが先()
    {
        var sorted = FolderSorter.Sort(Sample(), new(FolderSortKey.Name, false));
        Assert.Equal(new[] { "alpha", "zeta", "a2.zip", "a10.zip", "b.zip" }, Names(sorted));
    }

    [Fact]
    public void 名前の降順でもフォルダが先()
    {
        var sorted = FolderSorter.Sort(Sample(), new(FolderSortKey.Name, true));
        Assert.Equal(new[] { "zeta", "alpha", "b.zip", "a10.zip", "a2.zip" }, Names(sorted));
    }

    [Theory]
    [InlineData(false, new[] { "alpha", "zeta", "b.zip", "a2.zip", "a10.zip" })]
    [InlineData(true, new[] { "zeta", "alpha", "a10.zip", "a2.zip", "b.zip" })]
    public void 更新日時(bool descending, string[] expected)
    {
        var sorted = FolderSorter.Sort(Sample(), new(FolderSortKey.Modified, descending));
        Assert.Equal(expected, Names(sorted));
    }

    [Theory]
    [InlineData(false, new[] { "zeta", "alpha", "a10.zip", "a2.zip", "b.zip" })]
    [InlineData(true, new[] { "alpha", "zeta", "b.zip", "a2.zip", "a10.zip" })]
    public void 作成日時(bool descending, string[] expected)
    {
        var sorted = FolderSorter.Sort(Sample(), new(FolderSortKey.Created, descending));
        Assert.Equal(expected, Names(sorted));
    }

    [Theory]
    // フォルダにはサイズがないので名前順（降順では名前も逆）
    [InlineData(false, new[] { "alpha", "zeta", "a10.zip", "a2.zip", "b.zip" })]
    [InlineData(true, new[] { "zeta", "alpha", "b.zip", "a2.zip", "a10.zip" })]
    public void サイズ(bool descending, string[] expected)
    {
        var sorted = FolderSorter.Sort(Sample(), new(FolderSortKey.Size, descending));
        Assert.Equal(expected, Names(sorted));
    }

    [Fact]
    public void 同じ値どうしは名前順()
    {
        var items = new List<BrowserItem> { File("c.zip", size: 5), File("a.zip", size: 5), File("b.zip", size: 1) };
        var sorted = FolderSorter.Sort(items, new(FolderSortKey.Size, false));
        Assert.Equal(new[] { "b.zip", "a.zip", "c.zip" }, Names(sorted));
    }

    [Fact]
    public void 名前も同じならパスで決まる_お気に入りで別フォルダの同名ファイル()
    {
        var items = new List<BrowserItem> { File("same.zip", dir: @"D:\b"), File("same.zip", dir: @"D:\a") };
        var sorted = FolderSorter.Sort(items, new(FolderSortKey.Name, false));
        Assert.Equal(new[] { @"D:\a\same.zip", @"D:\b\same.zip" }, sorted.Select(i => i.Path).ToArray());
    }

    [Fact]
    public void 登録順はフォルダを先にするだけで順番を変えない()
    {
        var items = new List<BrowserItem> { Folder("z"), Folder("a"), Folder("m") };
        var sorted = FolderSorter.Sort(items, new(FolderSortKey.Registered, false));
        Assert.Equal(new[] { "z", "a", "m" }, Names(sorted));
    }

    [Fact]
    public void ランダムは並べ替えただけで_フォルダが先()
    {
        var items = Enumerable.Range(0, 20).Select(i => Folder($"f{i}"))
            .Concat(Enumerable.Range(0, 20).Select(i => File($"z{i}.zip")))
            .ToList();
        var sorted = FolderSorter.Sort(items, new(FolderSortKey.Random, false));

        Assert.Equal(items.Select(i => i.Path).OrderBy(p => p), sorted.Select(i => i.Path).OrderBy(p => p));
        Assert.All(sorted.Take(20), i => Assert.Equal(BrowserItemKind.Folder, i.Kind));
        Assert.All(sorted.Skip(20), i => Assert.Equal(BrowserItemKind.Archive, i.Kind));
    }

    [Fact]
    public void ランダムは呼ぶたびに並びが変わる()
    {
        var items = Enumerable.Range(0, 30).Select(i => File($"z{i}.zip")).ToList();
        var orders = Enumerable.Range(0, 5)
            .Select(_ => string.Join(",", Names(FolderSorter.Sort(items, new(FolderSortKey.Random, false)))))
            .ToHashSet();
        // 30 個を 5 回並べて全部同じになる確率は事実上 0
        Assert.True(orders.Count > 1);
    }

    [Fact]
    public void 元のリストは変えない()
    {
        var items = Sample();
        var before = Names(items);
        FolderSorter.Sort(items, new(FolderSortKey.Random, false));
        FolderSorter.Sort(items, new(FolderSortKey.Size, true));
        Assert.Equal(before, Names(items));
    }
}

public class FolderSortSettingTests
{
    [Fact]
    public void ランダムと登録順は向きを区別しない()
    {
        Assert.True(new FolderSortSetting(FolderSortKey.Random, false).SameAs(new(FolderSortKey.Random, true)));
        Assert.True(new FolderSortSetting(FolderSortKey.Registered, true).SameAs(new(FolderSortKey.Registered, false)));
    }

    [Fact]
    public void ほかの並べ方は向きも比べる()
    {
        Assert.False(new FolderSortSetting(FolderSortKey.Name, false).SameAs(new(FolderSortKey.Name, true)));
        Assert.True(new FolderSortSetting(FolderSortKey.Size, true).SameAs(new(FolderSortKey.Size, true)));
        Assert.False(new FolderSortSetting(FolderSortKey.Size, true).SameAs(new(FolderSortKey.Modified, true)));
    }

    [Theory]
    [InlineData(FolderSortKey.Name, false, "名前（昇順）")]
    [InlineData(FolderSortKey.Modified, true, "更新日時（降順）")]
    [InlineData(FolderSortKey.Created, false, "作成日時（昇順）")]
    [InlineData(FolderSortKey.Size, true, "サイズ（降順）")]
    [InlineData(FolderSortKey.Random, true, "ランダム")]
    [InlineData(FolderSortKey.Registered, false, "登録順")]
    public void 表示名(FolderSortKey key, bool descending, string expected)
    {
        Assert.Equal(expected, new FolderSortSetting(key, descending).Label);
    }
}
