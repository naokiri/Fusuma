using System.IO;

namespace Fusuma;

/// <summary>
/// 起動時の引数。
///   Fusuma.exe [開くファイル] [--settings 設定ファイル]
/// --settings を付けると、ふだんの設定（%APPDATA%\Fusuma\settings.json）の代わりにそのファイルを読み書きする。
/// お気に入りやクイックアクセスもそのファイルに入るので、テスト用の設定をふだんの設定と分けられる。
/// --settings=設定ファイル と書いてもよい。
/// </summary>
public sealed record StartupOptions(string? OpenPath, string? SettingsPath)
{
    public static StartupOptions Parse(IReadOnlyList<string> args)
    {
        string? open = null;
        string? settings = null;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (arg.Equals("--settings", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 < args.Count) settings = args[++i];
            }
            else if (arg.StartsWith("--settings=", StringComparison.OrdinalIgnoreCase))
            {
                settings = arg["--settings=".Length..];
            }
            else if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                // 知らない指定は無視する
            }
            else
            {
                open ??= arg;
            }
        }

        // 相対パスは、起動したときのフォルダから見た場所にする
        if (!string.IsNullOrWhiteSpace(settings)) settings = Path.GetFullPath(settings);
        else settings = null;
        return new StartupOptions(open, settings);
    }
}
