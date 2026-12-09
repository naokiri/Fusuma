using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace Fusuma.Tests;

/// <summary>圧縮ファイルを開く処理のテスト。一時フォルダの小さな zip だけを使う。</summary>
public sealed class ArchivePageSourceTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private static readonly LoadLimits Limits = new(256L * 1024 * 1024, 100_000_000);

    public ArchivePageSourceTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string MakeZip(string name, params string[] entries)
    {
        string path = Path.Combine(_dir, name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var entry in entries)
            using (var writer = new StreamWriter(zip.CreateEntry(entry).Open())) writer.Write(entry);
        return path;
    }

    [Fact]
    public void 中の画像を並べて読める()
    {
        string path = MakeZip("book.zip", "10.jpg", "2.jpg", "note.txt", "__MACOSX/._1.jpg", "sub/1.jpg");
        using var source = new ArchivePageSource(path, Limits);
        Assert.Equal(new[] { "2.jpg", "10.jpg", "sub/1.jpg" }, Enumerable.Range(0, source.Count).Select(source.GetName));
        using var first = source.ReadEntry(0, CancellationToken.None);
        Assert.Equal("2.jpg", Encoding.UTF8.GetString(first.ToArray()));
    }

    [Fact]
    public void 中のファイルの情報と中身を出せる()
    {
        string path = MakeZip("book.zip", "sub/1.jpg");
        using var source = new ArchivePageSource(path, Limits);
        var info = source.GetFileInfo(0);
        Assert.Equal("1.jpg", info.Name);
        Assert.Equal("sub/1.jpg", info.Location);
        Assert.Equal(path, info.ArchivePath);
        Assert.Equal("sub/1.jpg".Length, info.Size);
        Assert.NotNull(info.Modified); // zip は更新日時を持つ
        Assert.Equal("sub/1.jpg", Encoding.UTF8.GetString(source.ReadBytes(0, CancellationToken.None)));
    }

    [Fact]
    public void フォルダの画像の情報と中身を出せる()
    {
        string file = Path.Combine(_dir, "a.jpg");
        File.WriteAllText(file, "abc");
        var source = new FolderPageSource(_dir, Limits);
        var info = source.GetFileInfo(0);
        Assert.Equal(("a.jpg", file, (string?)null, (long?)3), (info.Name, info.Location, info.ArchivePath, info.Size));
        Assert.NotNull(info.Created);
        Assert.NotNull(info.Modified);
        Assert.Equal("abc", Encoding.UTF8.GetString(source.ReadBytes(0, CancellationToken.None)));
        // 読む上限を超えるものは読まない
        var tiny = new FolderPageSource(_dir, new LoadLimits(2, 100));
        Assert.Throws<PageLoadException>(() => tiny.ReadBytes(0, CancellationToken.None));
    }

    [Fact]
    public void 閉じたらファイルを離す()
    {
        string path = MakeZip("book.zip", "1.jpg");
        new ArchivePageSource(path, Limits).Dispose();
        File.Delete(path); // 開きっぱなしなら消せない
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void 開いている間も移動できる()
    {
        string path = MakeZip("book.zip", "1.jpg");
        using var source = new ArchivePageSource(path, Limits);
        File.Move(path, Path.Combine(_dir, "moved.zip"));
        // 開いたものからは、そのまま読める
        using var entry = source.ReadEntry(0, CancellationToken.None);
        Assert.Equal("1.jpg", Encoding.UTF8.GetString(entry.ToArray()));
    }

    [Fact]
    public void 圧縮ファイルでないものは開けず_ファイルも離す()
    {
        string path = Path.Combine(_dir, "broken.zip");
        File.WriteAllText(path, "これは圧縮ファイルではない");
        Assert.ThrowsAny<Exception>(() => new ArchivePageSource(path, Limits));
        File.Delete(path);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void 同じフォルダのファイルが多くても開くのに時間がかからない()
    {
        // 以前はパスから開いていたため、ライブラリが同じフォルダの中身を調べ、ファイル数に比例して遅くなった
        // （ネットワーク上の 2 万件のフォルダで 1 回約 17 秒）。フォルダを 1 回読むより十分速く開けることを確かめる
        string path = MakeZip("book.zip", "1.jpg");
        for (int i = 0; i < 20000; i++)
            File.WriteAllBytes(Path.Combine(_dir, $"f{i:D5}.zip"), Array.Empty<byte>());

        new ArchivePageSource(path, Limits).Dispose(); // 初回の準備（JIT など）を除く
        long start = Stopwatch.GetTimestamp();
        for (int k = 0; k < 5; k++) new ArchivePageSource(path, Limits).Dispose();
        var open = Stopwatch.GetElapsedTime(start) / 5;

        start = Stopwatch.GetTimestamp();
        for (int k = 0; k < 5; k++) _ = Directory.GetFiles(_dir).Length;
        var scan = Stopwatch.GetElapsedTime(start) / 5;

        Assert.True(open < scan / 2, $"開く={open.TotalMilliseconds:0.0}ms フォルダを読む={scan.TotalMilliseconds:0.0}ms");
    }
}
