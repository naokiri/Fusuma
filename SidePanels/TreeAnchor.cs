using System.IO;

namespace Fusuma;

/// <summary>
/// フォルダツリーの「起点」：クイックアクセスの項目から入ったとき、その項目（のフォルダ）を覚えておき、
/// その中を移っているあいだは、ツリーの選択を PC の枝ではなくクイックアクセスの枝でたどる。
/// ここは画面に依存しない判定だけを持つ。
/// </summary>
public static class TreeAnchor
{
    /// <summary>
    /// 新しい場所へ移ったときの起点を決める。起点の中（起点そのものを含む）なら起点のまま、
    /// 外へ出たとき・起点がクイックアクセスから外されたとき・起点がないときは null（PC の枝でたどる）。
    /// </summary>
    /// <param name="anchor">今の起点（クイックアクセスに登録したフォルダのパス）</param>
    /// <param name="location">移った先のフォルダ（お気に入りなどの特別な場所は渡さない）</param>
    public static string? Choose(string? anchor, string location, IEnumerable<string> quickAccess)
    {
        if (anchor == null) return null;
        // 起点を外したときは忘れる（クイックアクセスの一覧の表記で返す）
        string? registered = quickAccess.FirstOrDefault(q => SamePath(q, anchor));
        if (registered == null) return null;
        return IsSameOrInside(location, registered) ? registered : null;
    }

    /// <summary>location が folder そのもの、またはその中か（大文字小文字・末尾の区切りは問わない）</summary>
    public static bool IsSameOrInside(string location, string folder)
    {
        string a = Normalize(location);
        string b = Normalize(folder);
        if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
        // "E:\books" の中は "E:\books\..."。"E:\booksx" は中ではない。ドライブ（"E:\"）は末尾がすでに区切り
        string prefix = b.EndsWith('\\') ? b : b + "\\";
        return a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>起点から location までの、フォルダ名の並び（起点そのものなら空）</summary>
    public static string[] RelativeParts(string anchor, string location)
    {
        string a = Normalize(anchor);
        string l = Normalize(location);
        if (l.Length <= a.Length) return Array.Empty<string>();
        return l[a.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool SamePath(string a, string b) => string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    // "C:\a\" と "C:\a" を同じに扱う。ドライブ（"C:\"）は末尾の区切りを残す
    private static string Normalize(string path) => Path.TrimEndingDirectorySeparator(path);
}
