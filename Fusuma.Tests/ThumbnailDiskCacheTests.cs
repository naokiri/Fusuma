using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fusuma.Tests;

/// <summary>サムネイルのディスク保存のテスト。一時フォルダだけを使う。</summary>
public sealed class ThumbnailDiskCacheTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private static BitmapSource Solid(int width, int height, PixelFormat format)
    {
        int stride = (width * format.BitsPerPixel + 7) / 8;
        var pixels = new byte[stride * height];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7);
        var bitmap = BitmapSource.Create(width, height, 96, 96, format, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    [Fact]
    public void 鍵はパス_更新日時_大きさ_サムネイルの大きさで変わり_大文字小文字では変わらない()
    {
        string key = ThumbnailDiskCache.KeyOf(@"C:\a\b.zip", T0, 100, 130);
        Assert.Equal(key, ThumbnailDiskCache.KeyOf(@"c:\A\B.ZIP", T0, 100, 130));
        Assert.NotEqual(key, ThumbnailDiskCache.KeyOf(@"C:\a\c.zip", T0, 100, 130));
        Assert.NotEqual(key, ThumbnailDiskCache.KeyOf(@"C:\a\b.zip", T0.AddSeconds(1), 100, 130));
        Assert.NotEqual(key, ThumbnailDiskCache.KeyOf(@"C:\a\b.zip", T0, 101, 130));
        Assert.NotEqual(key, ThumbnailDiskCache.KeyOf(@"C:\a\b.zip", T0, 100, 260));
    }

    [Fact]
    public void 保存したサムネイルを読み直せる()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        string key = ThumbnailDiskCache.KeyOf(@"C:\a\b.zip", T0, 100, 130);
        cache.Save(key, Solid(40, 30, PixelFormats.Bgr32));

        // 別のインスタンス（次に起動したとき）でも読める
        var again = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        Assert.True(again.TryGet(key, out var bitmap, out var error));
        Assert.Null(error);
        Assert.NotNull(bitmap);
        Assert.Equal(40, bitmap!.PixelWidth);
        Assert.Equal(30, bitmap.PixelHeight);
        Assert.True(bitmap.IsFrozen);
    }

    [Fact]
    public void 透明のある画像はPNGで保存して透明を残す()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.Save("alpha", Solid(8, 8, PixelFormats.Bgra32));
        cache.Save("opaque", Solid(8, 8, PixelFormats.Bgr32));

        var png = File.ReadAllBytes(Path.Combine(_dir, "alpha.thumb"));
        var jpeg = File.ReadAllBytes(Path.Combine(_dir, "opaque.thumb"));
        Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, png[..4]);
        Assert.Equal(new byte[] { 0xFF, 0xD8 }, jpeg[..2]);
    }

    [Fact]
    public void 保存していなければ見つからない()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        Assert.False(cache.TryGet("nothing", out var bitmap, out var error));
        Assert.Null(bitmap);
        Assert.Null(error);
        Assert.False(Directory.Exists(_dir)); // 探すだけではフォルダを作らない
    }

    [Fact]
    public void 作れなかったという記録も読める()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.SaveError("bad", "画像が入っていません");
        Assert.True(cache.TryGet("bad", out var bitmap, out var error));
        Assert.Null(bitmap);
        Assert.Equal("画像が入っていません", error);
    }

    [Fact]
    public void 前の読み方の作れなかった記録は使わずに消して作り直させる()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.SaveError("old", "x");
        // 版の付いていない古い記録（読み方を直す前に書いたもの）に置き換える
        string errorFile = Directory.GetFiles(_dir, "*.error", SearchOption.AllDirectories).Single();
        File.WriteAllText(errorFile, "画像として読み込めません");

        Assert.False(cache.TryGet("old", out _, out var error));
        Assert.Null(error);
        Assert.False(File.Exists(errorFile));
    }

    [Fact]
    public void 壊れた保存ファイルは使わずに消す()
    {
        Directory.CreateDirectory(_dir);
        string path = Path.Combine(_dir, "broken.thumb");
        File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4, 5 });
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        Assert.False(cache.TryGet("broken", out _, out _));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void 上限を超えたら長く使っていないものから消す()
    {
        Directory.CreateDirectory(_dir);
        // 1 つ 1000 バイトを 10 個。上限 5000 バイトなら、9 割の 4500 バイト以下になるまで古いものから消す（6 個消えて 4 個残る）
        for (int i = 0; i < 10; i++)
        {
            string path = Path.Combine(_dir, $"k{i}.thumb");
            File.WriteAllBytes(path, new byte[1000]);
            File.SetLastWriteTimeUtc(path, T0.AddMinutes(i));
        }
        new ThumbnailDiskCache(_dir, 5000).Prune();

        var left = Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(n => n).ToArray();
        Assert.Equal(new[] { "k6.thumb", "k7.thumb", "k8.thumb", "k9.thumb" }, left);
    }

    [Fact]
    public void 読んだものは新しくなり_上限を超えても残る()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.Save("old", Solid(64, 64, PixelFormats.Bgr32));
        cache.Save("new", Solid(64, 64, PixelFormats.Bgr32));
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "old.thumb"), T0);
        File.SetLastWriteTimeUtc(Path.Combine(_dir, "new.thumb"), T0.AddDays(1));

        Assert.True(cache.TryGet("old", out _, out _)); // 使ったので最近のものになる

        long oneFile = new FileInfo(Path.Combine(_dir, "new.thumb")).Length;
        // 2 つ分にわずかに足りない上限 → 1 つだけ消える
        new ThumbnailDiskCache(_dir, oneFile * 2 - 1).Prune();
        Assert.True(File.Exists(Path.Combine(_dir, "old.thumb")));
        Assert.False(File.Exists(Path.Combine(_dir, "new.thumb")));
    }

    [Fact]
    public void 上限以下なら何も消さない()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.Save("a", Solid(8, 8, PixelFormats.Bgr32));
        cache.SaveError("b", "x");
        cache.Prune();
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public void 書きかけの一時ファイルは残さない()
    {
        var cache = new ThumbnailDiskCache(_dir, 100 * 1024 * 1024);
        cache.Save("a", Solid(8, 8, PixelFormats.Bgr32));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void 上限の設定()
    {
        Assert.Equal(500L * 1024 * 1024, new LimitSettings().ThumbnailCacheBytes);
        Assert.Equal(500L * 1024 * 1024, new LimitSettings { ThumbnailCacheMegabytes = 0 }.ThumbnailCacheBytes);
        Assert.Equal(10L * 1024 * 1024, new LimitSettings { ThumbnailCacheMegabytes = 10 }.ThumbnailCacheBytes);
    }

    [Theory]
    [InlineData(2, 2)]   // 初期値
    [InlineData(1, 1)]
    [InlineData(0, 2)]   // 0 以下は初期値
    [InlineData(-3, 2)]
    [InlineData(100, 16)] // 多すぎる指定は 16 まで
    public void サムネイルを同時に作る数(int value, int expected)
    {
        Assert.Equal(expected, new LimitSettings { ThumbnailParallel = value }.ThumbnailParallelCount);
    }
}
