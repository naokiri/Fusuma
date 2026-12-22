using System.IO;

namespace Fusuma.Tests;

/// <summary>一覧に表示する場所ごとの違い（中身・並べ方・開き方・説明の文）</summary>
public sealed class BrowserLocationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests-" + Guid.NewGuid().ToString("N"));
    private readonly AppSettings _settings;
    private readonly ReadingHistory _history = ReadingHistory.InMemory();
    private readonly BrowserLocations _locations;

    public BrowserLocationTests()
    {
        Directory.CreateDirectory(_dir);
        _settings = AppSettings.Load(Path.Combine(_dir, "settings.json"));
        _settings.Favorites.Clear();
        _settings.QuickAccess.Clear();
        _locations = new BrowserLocations(_settings, _history);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string MakeFile(string name, int size = 3)
    {
        string path = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    private string MakeFolder(string name) => Directory.CreateDirectory(Path.Combine(_dir, name)).FullName;

    private static List<BrowserItem> List(BrowserLocation location) => location.PrepareList()();

    private void Open(string path, HistoryKind kind, int page = 0, int count = 10) =>
        _history.RecordOpen(path, kind, page, null, count, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));

    // --- 名前 ---

    [Theory]
    // 設定ファイルに残っている名前なので、変えてはいけない
    [InlineData("::pc", "PC")]
    [InlineData("::quickaccess", "クイックアクセス")]
    [InlineData("::favorites", "お気に入り")]
    [InlineData("::history", "履歴")]
    public void 特別な場所の名前(string id, string title)
    {
        var location = _locations.Find(id);
        Assert.Equal((id, title, true, id), (location.Id, location.Title, location.IsSpecial, location.SortKey));
        Assert.Same(location, _locations.Find(id));
        Assert.Same(location, _locations.Start(id));
    }

    [Theory]
    [InlineData(@"C:\books\abc", "abc", @"C:\books\abc")]
    [InlineData(@"C:\books\abc\", "abc", @"C:\books\abc")]
    [InlineData(@"C:\", @"C:\", @"C:\")]
    public void フォルダの名前(string path, string title, string sortKey)
    {
        var location = _locations.Find(path);
        Assert.Equal((path, title, false, sortKey), (location.Id, location.Title, location.IsSpecial, location.SortKey));
    }

    [Fact]
    public void 起動したときの場所()
    {
        Assert.Equal(_dir, _locations.Start(_dir).Id);
        string pictures = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
        Assert.Equal(pictures, _locations.Start(Path.Combine(_dir, "なくなった")).Id);
        Assert.Equal(pictures, _locations.Start(null).Id);
    }

    // --- 場所ごとの違い ---

    [Theory]
    //                         並べ替え 初期値                  そのラベル              フォルダを開く 起点にする
    [InlineData("::pc", false, FolderSortKey.Registered, "登録順", false, false)]
    [InlineData("::quickaccess", true, FolderSortKey.Registered, "登録順", false, true)]
    [InlineData("::favorites", true, FolderSortKey.Name, "名前（昇順）", false, false)]
    [InlineData("::history", true, FolderSortKey.Registered, "開いた順", true, false)]
    [InlineData(@"C:\books", true, FolderSortKey.Name, "名前（昇順）", false, false)]
    public void 並べ方と開き方(string id, bool canSort, FolderSortKey key, string label, bool opensFolders, bool anchors)
    {
        var l = _locations.Find(id);
        Assert.Equal((canSort, key, false, label, opensFolders, anchors),
            (l.CanSort, l.DefaultSort.Key, l.DefaultSort.Descending, l.SortLabel(l.DefaultSort), l.OpensFolders, l.AnchorsTree));
        Assert.Equal("更新日時（降順）", l.SortLabel(new FolderSortSetting(FolderSortKey.Modified, true)));
    }

    [Theory]
    [InlineData("::pc", "a が見つかりません。")]
    [InlineData("::quickaccess", "a が見つかりません。")]
    [InlineData("::favorites", "a が見つかりません。右クリックでお気に入りから外せます。")]
    [InlineData("::history", "a が見つかりません。右クリックで履歴から外せます。")]
    [InlineData(@"C:\books", "a が見つかりません。")]
    public void 見つからないときのお知らせ(string id, string expected)
    {
        Assert.Equal(expected, _locations.Find(id).MissingNotice("a"));
        Assert.Equal(id == "::history"
            ? "見つかりません（移動または削除された可能性があります）"
            : "ファイルが見つかりません（移動または削除された可能性があります）", _locations.Find(id).MissingError);
    }

    [Theory]
    [InlineData("::pc", "フォルダ・圧縮ファイル・画像がありません")]
    [InlineData("::quickaccess", "クイックアクセスにフォルダがありません")]
    [InlineData("::favorites", "お気に入りがありません")]
    [InlineData("::history", "履歴がありません")]
    [InlineData(@"C:\books", "フォルダ・圧縮ファイル・画像がありません")]
    public void 空のときの説明(string id, string firstLine) =>
        Assert.Equal(firstLine, _locations.Find(id).EmptyMessage.Split('\n')[0]);

    // --- 中身 ---

    [Fact]
    public void フォルダはフォルダと圧縮ファイルと画像だけを出す()
    {
        MakeFile(@"f\a.zip", 5);
        MakeFile(@"f\b.jpg");
        MakeFile(@"f\c.txt");
        File.SetAttributes(MakeFile(@"f\hidden.jpg"), FileAttributes.Hidden);
        MakeFolder(@"f\sub");

        var items = List(_locations.Find(Path.Combine(_dir, "f"))).OrderBy(i => i.Name).ToList();
        Assert.Equal(new[] { ("a.zip", BrowserItemKind.Archive), ("b.jpg", BrowserItemKind.Image), ("sub", BrowserItemKind.Folder) },
            items.Select(i => (i.Name, i.Kind)));
        Assert.Equal((5L, null), (items[0].Size, items[0].Detail));
        Assert.NotEqual(default, items[0].LastWrite);
        Assert.NotEqual(default, items[0].Created);
    }

    [Fact]
    public void なくなったフォルダを読むと例外になる() =>
        Assert.ThrowsAny<IOException>(() => List(_locations.Find(Path.Combine(_dir, "ない"))));

    [Fact]
    public void ドライブの一覧() =>
        Assert.All(List(_locations.Drives), d => Assert.Equal(BrowserItemKind.Drive, d.Kind));

    [Fact]
    public void クイックアクセスは登録した順に並べ_ないものには警告を付ける()
    {
        string b = MakeFolder("b"), a = MakeFolder("a"), gone = Path.Combine(_dir, "gone");
        _settings.QuickAccess.AddRange(new[] { b, gone, a });

        var items = List(_locations.QuickAccess);
        Assert.Equal(new[] { b, gone, a }, items.Select(i => i.Path));
        Assert.Equal(new[] { $"b\n{b}", $"gone\n{gone}\nフォルダが見つかりません", $"a\n{a}" }, items.Select(i => i.ToolTip));
        Assert.All(items, i => Assert.Equal(BrowserItemKind.Folder, i.Kind));
    }

    [Fact]
    public void お気に入りは置いてあるフォルダを添え_ないものには警告を付ける()
    {
        string a = MakeFile(@"x\a.zip", 7), gone = Path.Combine(_dir, "gone.zip");
        _settings.Favorites.AddRange(new[] { a, gone });

        var items = List(_locations.Favorites);
        Assert.Equal(new[]
        {
            $"a.zip\n{Path.Combine(_dir, "x")}",
            $"gone.zip\n{_dir}\nファイルが見つかりません（移動または削除された可能性があります）",
        }, items.Select(i => i.ToolTip));
        Assert.Equal(new[] { 7L, 0L }, items.Select(i => i.Size));
        // 「前 / 次の圧縮ファイル」では、見つからないものを飛ばす
        Assert.Equal(new[] { a }, _locations.Favorites.SiblingsIn(items));
        Assert.Null(_locations.Find(_dir).SiblingsIn(items));
        Assert.Null(_locations.History.SiblingsIn(items));
    }

    [Fact]
    public void 履歴は開いた順に並べ_読んでいた位置を添える()
    {
        string folder = MakeFolder("book"), gone = Path.Combine(_dir, "gone.zip");
        Open(folder, HistoryKind.Folder, page: 11, count: 180);
        Open(gone, HistoryKind.Archive, count: 0);
        var opened = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc).ToLocalTime();

        var items = List(_locations.History);
        Assert.Equal(new[] { (gone, BrowserItemKind.Archive), (folder, BrowserItemKind.Folder) }, items.Select(i => (i.Path, i.Kind)));
        Assert.Equal(new[] { $"{opened:M/d HH:mm}", $"12 / 180・{opened:M/d HH:mm}" }, items.Select(i => i.Caption));
        Assert.Equal($"gone.zip\n{_dir}\n読んでいた位置: 不明\n最後に開いた日時: {opened:yyyy/MM/dd HH:mm}\n"
            + "ファイルが見つかりません（移動または削除された可能性があります）", items[0].ToolTip);
        Assert.Equal($"book\n{_dir}\n読んでいた位置: 12 / 180\n最後に開いた日時: {opened:yyyy/MM/dd HH:mm}", items[1].ToolTip);
    }

    [Fact]
    public void 履歴を残さない設定なら空にして_そう説明する()
    {
        Open(MakeFolder("book"), HistoryKind.Folder);
        _settings.KeepHistory = false;
        Assert.Empty(List(_locations.History));
        Assert.StartsWith("履歴を残さない設定", _locations.History.EmptyMessage);
    }

    [Fact]
    public void 履歴は一覧を作った後に変わったら作り直しが要る()
    {
        Assert.True(_locations.History.IsStale);
        var read = _locations.History.PrepareList();
        Open(MakeFolder("book"), HistoryKind.Folder); // 読んでいるあいだに変わった
        Assert.Empty(read());
        Assert.True(_locations.History.IsStale);

        Assert.Single(List(_locations.History));
        Assert.False(_locations.History.IsStale);
        Assert.False(_locations.Favorites.IsStale);
    }

    // --- 今表示しているもの ---

    [Fact]
    public void 開いたときにこの場所のままにするか()
    {
        _settings.Favorites.Add(@"C:\books\a.zip");
        _settings.QuickAccess.Add(@"C:\books");
        Assert.True(_locations.Favorites.StaysFor(@"c:\books\A.zip"));
        Assert.False(_locations.Favorites.StaysFor(@"C:\books\b.zip"));
        Assert.True(_locations.History.StaysFor(@"C:\books\b.zip"));
        Assert.False(_locations.QuickAccess.StaysFor(@"C:\books"));
        Assert.False(_locations.Drives.StaysFor(@"C:\"));
        Assert.False(_locations.Find(@"C:\books").StaysFor(@"C:\books\a.zip"));
    }

    [Fact]
    public void 履歴のフォルダは中の画像を見ているあいだ表示中とする()
    {
        var folder = new BrowserItem(BrowserItemKind.Folder, @"C:\books\x", "x", default);
        var archive = new BrowserItem(BrowserItemKind.Archive, @"C:\books\a.zip", "a.zip", default);
        Assert.True(_locations.History.IsCurrent(folder, @"C:\books\x\1.jpg"));
        Assert.False(_locations.History.IsCurrent(folder, @"C:\books\y\1.jpg"));
        Assert.False(_locations.Find(@"C:\books").IsCurrent(folder, @"C:\books\x\1.jpg"));
        Assert.True(_locations.History.IsCurrent(archive, @"c:\books\A.ZIP"));
        Assert.True(_locations.Find(@"C:\books").IsCurrent(archive, @"c:\books\A.ZIP"));
    }

    // --- パスの比べ方 ---

    [Theory]
    [InlineData(@"C:\a", @"c:\A\", true)]
    [InlineData(@"C:\", "C:", true)]
    [InlineData(@"C:\a", @"C:\ab", false)]
    [InlineData(@"\\server\share\", @"\\SERVER\share", true)]
    [InlineData("::pc", "::pc", true)]
    [InlineData("", @"C:\a", false)]
    public void 同じパスか(string a, string b, bool expected) => Assert.Equal(expected, PathRules.Same(a, b));
}
