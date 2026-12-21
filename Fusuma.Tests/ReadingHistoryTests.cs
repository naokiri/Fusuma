using System.IO;

namespace Fusuma.Tests;

public class ReadingHistoryTests : IDisposable
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "FusumaHistoryTests", Guid.NewGuid().ToString("N"));
    private string FilePath => Path.Combine(_folder, "history.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void 開いた順に新しいものが先頭()
    {
        var h = ReadingHistory.InMemory();
        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 0, "1.jpg", 10, T0);
        h.RecordOpen(@"E:\b.zip", HistoryKind.Archive, 0, "1.jpg", 10, T0.AddMinutes(1));
        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 3, "4.jpg", 10, T0.AddMinutes(2)); // 開き直すと先頭へ
        Assert.Equal(new[] { @"E:\a.zip", @"E:\b.zip" }, h.Entries.Select(e => e.Path));
        Assert.Equal(T0.AddMinutes(2), h.Entries[0].LastOpenedUtc);
    }

    [Fact]
    public void 大文字小文字と末尾の区切りは同じものとして扱う()
    {
        var h = ReadingHistory.InMemory();
        h.RecordOpen(@"E:\Books\Vol1", HistoryKind.Folder, 0, null, 5, T0);
        h.RecordOpen(@"e:\books\vol1\", HistoryKind.Folder, 2, null, 5, T0);
        Assert.Single(h.Entries);
        Assert.Equal(2, h.Find(@"E:\BOOKS\VOL1")!.PageIndex);
    }

    [Fact]
    public void 件数を超えたら古いものから消す()
    {
        var h = ReadingHistory.InMemory();
        for (int i = 0; i < ReadingHistory.MaxEntries + 5; i++)
            h.RecordOpen($@"E:\{i}.zip", HistoryKind.Archive, 0, null, 1, T0.AddMinutes(i));
        Assert.Equal(ReadingHistory.MaxEntries, h.Entries.Count);
        Assert.Equal($@"E:\{ReadingHistory.MaxEntries + 4}.zip", h.Entries[0].Path);
        Assert.Null(h.Find(@"E:\0.zip"));
        Assert.NotNull(h.Find(@"E:\5.zip"));
    }

    [Fact]
    public void ページの記録は並び順を変えない_履歴にないものは無視()
    {
        var h = ReadingHistory.InMemory();
        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 0, "1.jpg", 10, T0);
        h.RecordOpen(@"E:\b.zip", HistoryKind.Archive, 0, "1.jpg", 10, T0);
        h.RecordPosition(@"E:\a.zip", 7, "8.jpg", 10);
        h.RecordPosition(@"E:\c.zip", 1, "2.jpg", 10);
        Assert.Equal(new[] { @"E:\b.zip", @"E:\a.zip" }, h.Entries.Select(e => e.Path));
        Assert.Equal((7, "8.jpg"), (h.Find(@"E:\a.zip")!.PageIndex, h.Find(@"E:\a.zip")!.PageName));
        Assert.Null(h.Find(@"E:\c.zip"));
    }

    [Fact]
    public void 外す_すべて消す()
    {
        var h = ReadingHistory.InMemory();
        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 0, null, 1, T0);
        h.RecordOpen(@"E:\b.zip", HistoryKind.Archive, 0, null, 1, T0);
        Assert.True(h.Remove(@"E:\A.ZIP"));
        Assert.False(h.Remove(@"E:\a.zip"));
        Assert.Single(h.Entries);
        h.Clear();
        Assert.Empty(h.Entries);
    }

    [Fact]
    public void 保存して読み直せる_変更がなければ書かない()
    {
        var h = ReadingHistory.Load(FilePath);
        h.Save();
        Assert.False(File.Exists(FilePath)); // 何も変えていない

        h.RecordOpen(@"E:\本\第1巻.zip", HistoryKind.Archive, 11, "012.jpg", 180, T0);
        h.RecordOpen(@"E:\写真", HistoryKind.Folder, 0, "a.png", 3, T0.AddHours(1));
        h.Save();
        Assert.False(h.IsDirty);

        var again = ReadingHistory.Load(FilePath);
        Assert.Equal(h.Entries, again.Entries);
        Assert.Contains("第1巻", File.ReadAllText(FilePath)); // 日本語をそのまま書く
    }

    [Fact]
    public void 起動したときに開くもの_閉じてから終了したら開かない()
    {
        var h = ReadingHistory.Load(FilePath);
        Assert.Null(h.EntryToReopen(openLast: true)); // 履歴がない

        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 3, "4.jpg", 10, T0);
        Assert.Equal(@"E:\a.zip", h.EntryToReopen(openLast: true)!.Path);
        Assert.Null(h.EntryToReopen(openLast: false)); // 開かない設定

        h.RecordNothingOpen();
        h.Save();
        var again = ReadingHistory.Load(FilePath);
        Assert.Null(again.EntryToReopen(openLast: true));
        Assert.Equal(3, again.Find(@"E:\a.zip")!.PageIndex); // 読んでいたページは残る

        again.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 3, "4.jpg", 10, T0); // また開いたら元に戻る
        again.Save();
        Assert.NotNull(ReadingHistory.Load(FilePath).EntryToReopen(openLast: true));
    }

    [Fact]
    public void 閉じた記録がない前の版のファイルは_開いたまま終了したとみなす()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, """{ "Entries": [ { "Path": "E:\\a.zip", "Kind": "Archive" } ] }""");
        Assert.NotNull(ReadingHistory.Load(FilePath).EntryToReopen(openLast: true));
    }

    [Fact]
    public void 壊れたファイルは名前を変えて残し空から始める()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, "{ \"Entries\": [ {");
        var h = ReadingHistory.Load(FilePath);
        Assert.Empty(h.Entries);
        Assert.True(File.Exists(FilePath + ".broken"));

        h.RecordOpen(@"E:\a.zip", HistoryKind.Archive, 0, null, 1, T0);
        h.Save();
        Assert.Single(ReadingHistory.Load(FilePath).Entries);
    }

    [Fact]
    public void おかしな値は読み飛ばす()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(FilePath, """
            { "Entries": [
                { "Path": "E:\\a.zip", "Kind": "Archive", "PageIndex": -5, "PageCount": 3, "LastOpenedUtc": "2026-12-01T00:00:00Z" },
                { "Path": "", "Kind": "Archive" },
                null,
                { "Path": "E:\\A.zip", "Kind": "Archive", "PageIndex": 2 }
            ] }
            """);
        var h = ReadingHistory.Load(FilePath);
        var entry = Assert.Single(h.Entries);
        Assert.Equal(0, entry.PageIndex);
    }

    private static readonly string[] Pages = { "001.jpg", "002.jpg", "003.jpg", "004.jpg", "005.jpg" };

    [Theory]
    [InlineData(2, "003.jpg", 2)]   // そのまま
    [InlineData(2, "005.jpg", 4)]   // ページが減って番号がずれても、名前で同じページ
    [InlineData(4, "001.JPG", 0)]   // 大文字小文字は問わない
    [InlineData(3, "なくなった.jpg", 3)] // 名前が見つからなければ番号
    [InlineData(99, "なくなった.jpg", 4)] // 番号は範囲に収める
    [InlineData(1, null, 1)]
    public void 再開するページ(int index, string? name, int expected)
    {
        var entry = new HistoryEntry(@"E:\a.zip", HistoryKind.Archive, index, name, 10, T0);
        Assert.Equal(expected, ReadingHistory.ResumeIndex(entry, Pages.Length, i => Pages[i]));
    }

    [Fact]
    public void 読んでいた位置の表示()
    {
        Assert.Equal("12 / 180", ReadingHistory.DescribePosition(new(@"E:\a.zip", HistoryKind.Archive, 11, null, 180, T0)));
        Assert.Equal("", ReadingHistory.DescribePosition(new(@"E:\a.zip", HistoryKind.Archive, 0, null, 0, T0)));
    }
}
