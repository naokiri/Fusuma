using System.IO;

namespace Fusuma.Tests;

public class StartupOptionsTests
{
    [Fact]
    public void 引数なし()
    {
        var o = StartupOptions.Parse(Array.Empty<string>());
        Assert.Null(o.OpenPath);
        Assert.Null(o.SettingsPath);
    }

    [Fact]
    public void 開くファイルだけ()
    {
        var o = StartupOptions.Parse(new[] { @"C:\a\b.zip" });
        Assert.Equal(@"C:\a\b.zip", o.OpenPath);
        Assert.Null(o.SettingsPath);
    }

    [Fact]
    public void 設定ファイルを空白で区切って指定()
    {
        var o = StartupOptions.Parse(new[] { "--settings", @"C:\t\s.json", @"C:\a\b.zip" });
        Assert.Equal(@"C:\t\s.json", o.SettingsPath);
        Assert.Equal(@"C:\a\b.zip", o.OpenPath);
    }

    [Fact]
    public void 設定ファイルをイコールで指定_大文字でもよい()
    {
        var o = StartupOptions.Parse(new[] { @"C:\a\b.zip", @"--SETTINGS=C:\t\s.json" });
        Assert.Equal(@"C:\t\s.json", o.SettingsPath);
        Assert.Equal(@"C:\a\b.zip", o.OpenPath);
    }

    [Fact]
    public void 相対パスは今のフォルダから見た場所になる()
    {
        var o = StartupOptions.Parse(new[] { "--settings", "test.json" });
        Assert.Equal(Path.GetFullPath("test.json"), o.SettingsPath);
    }

    [Fact]
    public void 知らない指定は無視し_最初の引数を開く()
    {
        var o = StartupOptions.Parse(new[] { "--foo", "first.zip", "second.zip" });
        Assert.Equal("first.zip", o.OpenPath);
        Assert.Null(o.SettingsPath);
    }

    [Fact]
    public void settingsの後に何もなければ指定なし()
    {
        Assert.Null(StartupOptions.Parse(new[] { "--settings" }).SettingsPath);
        Assert.Null(StartupOptions.Parse(new[] { "--settings=" }).SettingsPath);
    }
}
