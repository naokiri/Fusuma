using System.IO;
using System.Windows.Input;

namespace Fusuma.Tests;

/// <summary>
/// 設定ファイルのテスト。必ず一時フォルダのファイルを使い、ふだんの設定（%APPDATA%\Fusuma\settings.json）には触らない。
/// </summary>
public sealed class AppSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "FusumaTests", Guid.NewGuid().ToString("N"));
    private string SettingsFile => Path.Combine(_dir, "settings.json");

    public AppSettingsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void ファイルがなければ初期値で作る()
    {
        var s = AppSettings.Load(SettingsFile);
        Assert.True(File.Exists(SettingsFile));
        Assert.Equal(SettingsFile, s.FilePath);
        Assert.True(s.IsCustomFile);
        Assert.True(s.RightToLeft);
        Assert.Empty(s.Favorites);
    }

    [Fact]
    public void 保存した内容を読み直せる()
    {
        var s = AppSettings.Load(SettingsFile);
        s.Spread = true;
        s.Favorites.Add(@"C:\x\a.zip");
        s.FolderSorts[@"C:\x"] = new FolderSortSetting(FolderSortKey.Size, true);
        s.BrowserTreeWidth = 260;
        s.BrowserListWidth = 500;
        s.BrowserFilterCaseSensitive = true;
        s.ShowStatusBar = false;
        s.ShowTitleBar = false;
        s.KeepHistory = false;
        s.OpenLastOnStartup = false;
        s.ShowStatusBarInFullScreen = true;
        s.BrowserTreeAnchor = @"E:\books";
        s.Window = new WindowPlacementSetting { Left = -1500, Top = 30, Width = 1200, Height = 800, Maximized = true };
        s.Save();

        var again = AppSettings.Load(SettingsFile);
        Assert.Equal(260, again.BrowserTreeWidth);
        Assert.Equal(500, again.BrowserListWidth);
        Assert.True(again.BrowserFilterCaseSensitive);
        Assert.False(again.ShowStatusBar);
        Assert.False(again.ShowTitleBar);
        Assert.False(again.KeepHistory);
        Assert.False(again.OpenLastOnStartup);
        Assert.True(again.ShowStatusBarInFullScreen);
        Assert.Equal(@"E:\books", again.BrowserTreeAnchor);
        Assert.NotNull(again.Window);
        Assert.Equal((-1500d, 30d, 1200d, 800d, true),
            (again.Window!.Left, again.Window.Top, again.Window.Width, again.Window.Height, again.Window.Maximized));
        Assert.DoesNotContain("IsValid", File.ReadAllText(SettingsFile));
        Assert.True(again.Spread);
        Assert.Equal(new[] { @"C:\x\a.zip" }, again.Favorites);
        Assert.True(again.FolderSorts[@"C:\x"].SameAs(new(FolderSortKey.Size, true)));
    }

    [Fact]
    public void 並べ方の表示名はファイルに書かない()
    {
        var s = AppSettings.Load(SettingsFile);
        s.FolderSorts[@"C:\x"] = new FolderSortSetting(FolderSortKey.Name, true);
        s.Save();
        Assert.DoesNotContain("Label", File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void フォルダの並べ方は大文字小文字を区別せずに引ける()
    {
        File.WriteAllText(SettingsFile, """{ "FolderSorts": { "C:\\Photos": { "Key": "Modified", "Descending": true } } }""");
        var s = AppSettings.Load(SettingsFile);
        Assert.True(s.FolderSorts.ContainsKey(@"c:\photos"));
    }

    [Fact]
    public void 大文字小文字だけ違うフォルダが重なっていても読める()
    {
        File.WriteAllText(SettingsFile, """
            { "FolderSorts": {
                "C:\\Photos": { "Key": "Modified" },
                "c:\\photos": { "Key": "Size", "Descending": true },
                "D:\\x": null } }
            """);
        var s = AppSettings.Load(SettingsFile);
        Assert.Single(s.FolderSorts);
        Assert.Equal(FolderSortKey.Size, s.FolderSorts[@"C:\PHOTOS"].Key);
    }

    [Fact]
    public void 古い設定ファイルには新しい操作のキーを補う()
    {
        File.WriteAllText(SettingsFile, """{ "Keys": { "NextPage": [ "J" ] } }""");
        var s = AppSettings.Load(SettingsFile);
        Assert.Equal(new[] { "J" }, s.Keys[ViewerCommand.NextPage]);
        Assert.Equal(new[] { "F" }, s.Keys[ViewerCommand.ToggleFavorite]);
        Assert.NotNull(s.QuickAccess);
        Assert.NotNull(s.Favorites);
        Assert.NotNull(s.Limits);
    }

    [Fact]
    public void 表示の大きさの決め方を保存する()
    {
        var s = AppSettings.Load(SettingsFile);
        Assert.Equal(ZoomMode.FitWindow, s.ZoomMode);
        Assert.Equal(1.0, s.CustomZoom);
        s.ZoomMode = ZoomMode.FitWidth;
        s.CustomZoom = 1.5625;
        s.Save();
        Assert.Contains("\"FitWidth\"", File.ReadAllText(SettingsFile));

        var again = AppSettings.Load(SettingsFile);
        Assert.Equal(ZoomMode.FitWidth, again.ZoomMode);
        Assert.Equal(1.5625, again.CustomZoom);
        Assert.Equal(new[] { "D2", "NumPad2" }, again.Keys[ViewerCommand.FitWidth]);
    }

    [Fact]
    public void 壊れた表示の大きさの値は初期値に戻す()
    {
        File.WriteAllText(SettingsFile, """{ "ZoomMode": 99, "CustomZoom": -3 }""");
        var s = AppSettings.Load(SettingsFile);
        Assert.Equal(ZoomMode.FitWindow, s.ZoomMode);
        Assert.Equal(1.0, s.CustomZoom);
    }

    [Fact]
    public void 壊れた設定ファイルは上書きしない()
    {
        const string broken = "{ \"Favorites\": [ \"C:\\\\a.zip\", ";
        File.WriteAllText(SettingsFile, broken);
        var s = AppSettings.Load(SettingsFile);
        s.Spread = !s.Spread;
        s.Save();
        Assert.Equal(broken, File.ReadAllText(SettingsFile));
    }

    [Fact]
    public void キーの割り当てを読む()
    {
        var s = AppSettings.Load(SettingsFile);
        s.Keys[ViewerCommand.Open] = new() { "Ctrl+Shift+O", "1", "Hyper+X", "NoSuchKey" };
        var map = s.BuildKeyMap();
        Assert.Equal(ViewerCommand.Open, map[(Key.O, ModifierKeys.Control | ModifierKeys.Shift)]);
        Assert.Equal(ViewerCommand.ToggleFavorite, map[(Key.F, ModifierKeys.None)]);
        // 数字だけ・知らない修飾キー・知らないキー名は無視する
        Assert.DoesNotContain(map, kv => kv.Value == ViewerCommand.Open && kv.Key != (Key.O, ModifierKeys.Control | ModifierKeys.Shift));
    }
}
