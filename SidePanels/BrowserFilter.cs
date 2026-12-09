namespace Fusuma;

/// <summary>フォルダの一覧の絞り込み（名前に文字列を含むものだけを残す）</summary>
public static class BrowserFilter
{
    /// <summary>絞り込む文字列が入っているか（空白だけなら絞り込まない）</summary>
    public static bool IsActive(string? text) => !string.IsNullOrWhiteSpace(text);

    /// <summary>名前が text を部分文字列として含むか。text の前後の空白は無視する。</summary>
    public static bool Matches(string name, string? text, bool caseSensitive)
    {
        if (!IsActive(text)) return true;
        return name.Contains(text!.Trim(), caseSensitive ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    // 括弧の組（半角の () []、全角の （） ［］ 【】）
    private static readonly (char Open, char Close)[] Brackets =
        { ('(', ')'), ('[', ']'), ('（', '）'), ('［', '］'), ('【', '】') };

    /// <summary>
    /// 名前の中で括弧に囲まれた文字列を、出てきた順に返す（作者名・サークル名などで似たファイルを探すため）。
    /// 前後の空白は除き、空のものと同じもの（大文字小文字は区別しない）は除く。拡張子は見ない。
    /// 括弧の中に括弧があれば、外側の中身全体の次に内側の中身も取り出す（"[foo (bar)]" → "foo (bar)"、"bar"）。
    /// 閉じていない括弧は無視する。
    /// </summary>
    public static List<string> BracketedParts(string fileName)
    {
        var parts = new List<string>();
        CollectBracketedParts(System.IO.Path.GetFileNameWithoutExtension(fileName), parts);
        return parts;
    }

    private static void CollectBracketedParts(string name, List<string> parts)
    {
        int i = 0;
        while (i < name.Length)
        {
            int kind = Array.FindIndex(Brackets, b => b.Open == name[i]);
            if (kind < 0) { i++; continue; }

            // 同じ種類の括弧の入れ子を数えて、対応する閉じ括弧を探す
            var (open, close) = Brackets[kind];
            int depth = 0, end = -1;
            for (int j = i; j < name.Length; j++)
            {
                if (name[j] == open) depth++;
                else if (name[j] == close && --depth == 0) { end = j; break; }
            }
            if (end < 0) { i++; continue; }

            string inner = name[(i + 1)..end].Trim();
            if (inner.Length > 0 && !parts.Contains(inner, StringComparer.OrdinalIgnoreCase)) parts.Add(inner);
            // 中にある括弧も取り出す
            CollectBracketedParts(inner, parts);
            i = end + 1;
        }
    }

    /// <summary>名前が text を含む項目だけを、元の順のまま返す。絞り込まないときは元の一覧そのもの。</summary>
    public static List<BrowserItem> Apply(List<BrowserItem> items, string? text, bool caseSensitive) =>
        IsActive(text) ? items.Where(i => Matches(i.Name, text, caseSensitive)).ToList() : items;
}
