namespace Fusuma.Tests;

public class FolderListCacheTests
{
    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    private static BrowserItem Item(string name, int day = 0, long size = 100, BrowserItemKind kind = BrowserItemKind.Archive) =>
        new(kind, $@"E:\books\manga\{name}", name, T0.AddDays(day)) { Size = size, Created = T0 };

    [Fact]
    public void 覚えた一覧を取り出せる_パスの大文字小文字や末尾の区切りは問わない()
    {
        var cache = new FolderListCache();
        cache.Put(@"E:\books\manga", new[] { Item("a.zip"), Item("b.zip") });
        Assert.True(cache.TryGet(@"e:\BOOKS\MANGA\", out var items));
        Assert.Equal(new[] { "a.zip", "b.zip" }, items.Select(i => i.Name));
        Assert.False(cache.TryGet(@"E:\books\other", out _));
    }

    [Fact]
    public void 取り出すたびに新しい項目を作る_表示中の状態を持ち込まない()
    {
        var cache = new FolderListCache();
        var original = Item("a.zip");
        original.IsFavorite = true;
        original.SetError("見つかりません");
        cache.Put(@"E:\books\manga", new[] { original });

        cache.TryGet(@"E:\books\manga", out var first);
        cache.TryGet(@"E:\books\manga", out var second);
        Assert.NotSame(original, first[0]);
        Assert.NotSame(first[0], second[0]);
        Assert.False(first[0].IsFavorite);
        Assert.True(first[0].HasThumbnailSource); // エラーも持ち込まない
        Assert.Equal((original.Path, original.LastWrite, original.Size, original.Created),
            (first[0].Path, first[0].LastWrite, first[0].Size, first[0].Created));
    }

    [Fact]
    public void 覚えた後に元の一覧を変えても影響しない()
    {
        var cache = new FolderListCache();
        var list = new List<BrowserItem> { Item("a.zip") };
        cache.Put(@"E:\books\manga", list);
        list.Add(Item("b.zip"));
        cache.TryGet(@"E:\books\manga", out var items);
        Assert.Single(items);
    }

    [Fact]
    public void 上限を超えたら長く使っていないものから忘れる()
    {
        var cache = new FolderListCache(capacity: 2);
        cache.Put(@"C:\a", new[] { Item("1.zip") });
        cache.Put(@"C:\b", new[] { Item("2.zip") });
        cache.TryGet(@"C:\a", out _); // a を使ったので b が一番古い
        cache.Put(@"C:\c", new[] { Item("3.zip") });

        Assert.Equal(2, cache.Count);
        Assert.True(cache.TryGet(@"C:\a", out _));
        Assert.False(cache.TryGet(@"C:\b", out _));
        Assert.True(cache.TryGet(@"C:\c", out _));
    }

    [Fact]
    public void 忘れさせる()
    {
        var cache = new FolderListCache();
        cache.Put(@"C:\a", new[] { Item("1.zip") });
        cache.Remove(@"c:\A\");
        Assert.False(cache.TryGet(@"C:\a", out _));
    }

    [Fact]
    public void 並び順が違うだけなら同じ中身()
    {
        Assert.True(FolderListCache.SameContents(
            new[] { Item("a.zip"), Item("b.zip"), Item("sub", kind: BrowserItemKind.Folder) },
            new[] { Item("sub", kind: BrowserItemKind.Folder), Item("b.zip"), Item("a.zip") }));
    }

    [Fact]
    public void 増えた_減った_入れ替わった_更新された_大きさが変わったなら違う中身()
    {
        var baseList = new[] { Item("a.zip"), Item("b.zip") };
        Assert.False(FolderListCache.SameContents(baseList, new[] { Item("a.zip"), Item("b.zip"), Item("c.zip") }));
        Assert.False(FolderListCache.SameContents(baseList, new[] { Item("a.zip") }));
        Assert.False(FolderListCache.SameContents(baseList, new[] { Item("a.zip"), Item("c.zip") }));
        Assert.False(FolderListCache.SameContents(baseList, new[] { Item("a.zip"), Item("b.zip", day: 1) }));
        Assert.False(FolderListCache.SameContents(baseList, new[] { Item("a.zip"), Item("b.zip", size: 999) }));
        Assert.True(FolderListCache.SameContents(Array.Empty<BrowserItem>(), Array.Empty<BrowserItem>()));
    }
}
