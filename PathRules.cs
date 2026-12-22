using System.IO;

namespace Fusuma;

/// <summary>パスの比べ方。どこで比べても同じ結果になるよう、ここにまとめる</summary>
public static class PathRules
{
    /// <summary>同じ場所を指すか（大文字小文字と、末尾の区切りの有無は問わない）</summary>
    public static bool Same(string a, string b) =>
        a.AsSpan().TrimEnd("\\/").Equals(b.AsSpan().TrimEnd("\\/"), StringComparison.OrdinalIgnoreCase);

    /// <summary>覚えておくときの表記。"C:\a\" は "C:\a" にそろえる。ドライブ（"C:\"）は末尾の区切りを残す</summary>
    public static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path);

    /// <summary>フォルダ（やファイル）の名前。ドライブなど、名前がないものはパスのまま</summary>
    public static string NameOf(string path) =>
        Path.GetFileName(Normalize(path)) is { Length: > 0 } name ? name : path;
}
