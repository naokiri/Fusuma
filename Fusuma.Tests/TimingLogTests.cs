using System.IO;
using System.Text;

namespace Fusuma.Tests;

/// <summary>時間の記録のテスト。一時フォルダだけを使う。</summary>
public sealed class TimingLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private string LogFile => Path.Combine(_dir, "timing.log");

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void 記録しない設定では何も書かない()
    {
        var log = TimingLog.Disabled;
        Assert.False(log.Enabled);
        log.Write("開く", "合計=10ms", @"C:\a.zip");
        Assert.False(Directory.Exists(_dir));
    }

    [Fact]
    public void 一行にタブ区切りで日時_種類_内訳_パスを書く()
    {
        var log = new TimingLog(LogFile);
        log.Write("開く", "合計=10ms", @"\\nas\本\a.zip");
        log.Write("フォルダの一覧", "読む=3200ms 10234件", @"\\nas\本");

        var lines = File.ReadAllLines(LogFile, Encoding.UTF8);
        Assert.Equal(2, lines.Length);
        var parts = lines[0].Split('\t');
        Assert.Equal(4, parts.Length);
        Assert.True(DateTime.TryParse(parts[0], out _));
        Assert.Equal(("開く", "合計=10ms", @"\\nas\本\a.zip"), (parts[1], parts[2], parts[3]));
        // メモ帳でも日本語が化けないよう BOM 付き
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(LogFile)[..3]);
    }

    [Fact]
    public void 大きくなったら古いほうへ移して書き直す()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllBytes(LogFile, new byte[TimingLog.MaxBytes + 1]);
        new TimingLog(LogFile).Write("開く", "合計=1ms");

        Assert.Equal(TimingLog.MaxBytes + 1, new FileInfo(Path.Combine(_dir, "timing.old.log")).Length);
        Assert.Single(File.ReadAllLines(LogFile));
    }

    [Fact]
    public void 別のスレッドから同時に書いても行が混ざらない()
    {
        var log = new TimingLog(LogFile);
        Parallel.For(0, 200, i => log.Write("サムネイル(作成)", $"n={i}", $@"C:\{i}.zip"));
        var lines = File.ReadAllLines(LogFile);
        Assert.Equal(200, lines.Length);
        Assert.All(lines, line => Assert.Equal(4, line.Split('\t').Length));
    }

    [Fact]
    public void 圧縮ファイルのサムネイルの内訳()
    {
        var t = new ThumbnailTiming
        {
            Wait = TimeSpan.FromMilliseconds(1520),
            Open = TimeSpan.FromMilliseconds(180),
            List = TimeSpan.FromMilliseconds(35),
            Entries = 120,
            Read = TimeSpan.FromMilliseconds(220),
            ReadBytes = 512 * 1024,
            Decode = TimeSpan.FromMilliseconds(40),
            Total = TimeSpan.FromMilliseconds(475),
        };
        Assert.Equal("待ち=1520ms 開く=180ms 一覧=35ms(120枚) 読む=220ms(512.0 KB) デコード=40ms 合計=475ms 結果=ok", t.Describe());
    }

    [Fact]
    public void 測っていない段階は書かない()
    {
        // 画像ファイル（一覧・読み出しがない）や、途中で中止したもの
        var t = new ThumbnailTiming { Wait = TimeSpan.FromMilliseconds(5), Open = TimeSpan.FromMilliseconds(12), Result = "中止(別のフォルダへ移ったため)" };
        Assert.Equal("待ち=5ms 開く=12ms 結果=中止(別のフォルダへ移ったため)", t.Describe());
    }

    [Fact]
    public void 設定で記録するかを決め_設定ファイルの隣に書く()
    {
        var settings = AppSettings.Load(Path.Combine(_dir, "settings.json"));
        Assert.False(settings.WriteTimingLog);
        Assert.False(settings.CreateTimingLog().Enabled);

        settings.WriteTimingLog = true;
        Assert.Equal(LogFile, settings.CreateTimingLog().FilePath);
    }
}
