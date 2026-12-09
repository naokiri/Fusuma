using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Fusuma.Tests;

/// <summary>
/// サムネイル作りの止める・再開する・同時に作る数のテスト。一時フォルダの小さな画像だけを使う。
/// 出来上がったサムネイルを画面に渡す処理（Dispatcher）は動かさず、様子（Activity）の数だけを確かめる。
/// </summary>
public sealed class ThumbnailLoaderTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private static readonly LoadLimits Limits = new(256L * 1024 * 1024, 100_000_000);

    public ThumbnailLoaderTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private BrowserItem Image(string name)
    {
        string path = Path.Combine(_dir, name);
        var pixels = new byte[64 * 64 * 4];
        var bitmap = BitmapSource.Create(64, 64, 96, 96, PixelFormats.Bgra32, null, pixels, 64 * 4);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using (var stream = File.Create(path)) encoder.Save(stream);
        var info = new FileInfo(path);
        return new BrowserItem(BrowserItemKind.Image, path, name, info.LastWriteTimeUtc) { Size = info.Length };
    }

    private static ThumbnailLoader Loader(int parallel) =>
        new(() => Limits, Dispatcher.CurrentDispatcher, disk: null, maxParallel: parallel);

    // 何もしていない状態になるまで待つ（その間に見た「作っている数」の最大を返す）
    private static int WaitIdle(ThumbnailLoader loader)
    {
        int maxCreating = 0;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            var activity = loader.Activity;
            maxCreating = Math.Max(maxCreating, activity.Creating);
            if (activity.IsIdle) return maxCreating;
            Thread.Sleep(5);
        }
        throw new TimeoutException("サムネイル作りが終わりません");
    }

    [Fact]
    public void 止めているあいだは作らずに待たせ_再開したら作る()
    {
        var loader = Loader(2);
        loader.Pause();
        loader.Request(Image("a.png"), 32);
        loader.Request(Image("b.png"), 32);

        Thread.Sleep(100);
        var paused = loader.Activity;
        Assert.True(paused.Paused);
        Assert.Equal(0, paused.Creating);
        Assert.Equal(2, paused.Waiting);

        loader.Resume();
        Assert.False(loader.Activity.Paused);
        WaitIdle(loader);
    }

    [Fact]
    public void 止めた数だけ再開しないと作らない()
    {
        var loader = Loader(2);
        loader.Pause();
        loader.Pause(); // 開いている途中に別のファイルを開いたとき
        loader.Request(Image("a.png"), 32);

        loader.Resume();
        Thread.Sleep(100);
        Assert.True(loader.Activity.Paused);
        Assert.Equal(1, loader.Activity.Waiting);

        loader.Resume();
        WaitIdle(loader);
        loader.Resume(); // 余分に再開しても何も起きない
        Assert.False(loader.Activity.Paused);
    }

    [Fact]
    public void 作った時間の内訳を記録する()
    {
        var image = Image("cover.png");
        string zipPath = Path.Combine(_dir, "book.zip");
        using (var zip = System.IO.Compression.ZipFile.Open(zipPath, System.IO.Compression.ZipArchiveMode.Create))
            System.IO.Compression.ZipFileExtensions.CreateEntryFromFile(zip, image.Path, "001.png");
        var info = new FileInfo(zipPath);
        var archive = new BrowserItem(BrowserItemKind.Archive, zipPath, "book.zip", info.LastWriteTimeUtc) { Size = info.Length };

        string logPath = Path.Combine(_dir, "timing.log");
        var loader = new ThumbnailLoader(() => Limits, Dispatcher.CurrentDispatcher, disk: null, maxParallel: 1,
            log: new TimingLog(logPath));
        loader.Request(image, 32);
        loader.Request(archive, 32);
        WaitIdle(loader);

        var lines = File.ReadAllLines(logPath);
        var imageLine = Assert.Single(lines, l => l.EndsWith("\t" + image.Path));
        var archiveLine = Assert.Single(lines, l => l.EndsWith("\t" + zipPath));
        Assert.Matches(@"\tサムネイル\(作成\)\t待ち=\d+ms 開く=\d+ms デコード=\d+ms 合計=\d+ms 結果=ok\t", imageLine);
        Assert.Matches(@"\tサムネイル\(作成\)\t待ち=\d+ms 開く=\d+ms 一覧=\d+ms\(1枚\) 読む=\d+ms\(.+\) デコード=\d+ms 合計=\d+ms 結果=ok\t", archiveLine);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void 同時に作るのは指定の数まで(int parallel)
    {
        var loader = Loader(parallel);
        loader.Pause();
        for (int i = 0; i < 12; i++) loader.Request(Image($"p{i}.png"), 32);
        loader.Resume();
        Assert.True(WaitIdle(loader) <= parallel);
    }
}
