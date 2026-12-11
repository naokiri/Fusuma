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
    /// 括弧の中に括弧があれば、外側は内側の括弧の部分を除いた残りを、その次に内側の中身を取り出す
    /// （"[foo (bar)]" → "foo"、"bar"）。内側を除くと何も残らなければ、外側は出さない（"[(z)]" → "z"）。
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
            int end = MatchingClose(name, i);
            if (end < 0) { i++; continue; }

            string inner = name[(i + 1)..end].Trim();
            // 外側は、中にある括弧の部分を除いた残り（"foo (bar)" → "foo"）
            string outer = RemoveBracketed(inner);
            if (outer.Length > 0 && !parts.Contains(outer, StringComparer.OrdinalIgnoreCase)) parts.Add(outer);
            // 中にある括弧も取り出す
            CollectBracketedParts(inner, parts);
            i = end + 1;
        }
    }

    /// <summary>閉じている括弧とその中身を除き、空白をまとめて前後を詰める（"a (b) c [d]" → "a c"）</summary>
    public static string RemoveBracketed(string text)
    {
        var result = new System.Text.StringBuilder();
        int i = 0;
        while (i < text.Length)
        {
            int end = MatchingClose(text, i);
            if (end < 0)
            {
                result.Append(text[i]);
                i++;
                continue;
            }
            // 括弧を除いた跡が単語をくっつけないよう、空白を 1 つ置く（後でまとめる）
            result.Append(' ');
            i = end + 1;
        }
        return string.Join(' ', result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    /// <summary>
    /// text[start] が開き括弧なら、対応する閉じ括弧の位置（同じ種類の括弧の入れ子を数える）。
    /// 開き括弧でない・閉じていなければ -1
    /// </summary>
    private static int MatchingClose(string text, int start)
    {
        int kind = Array.FindIndex(Brackets, b => b.Open == text[start]);
        if (kind < 0) return -1;
        var (open, close) = Brackets[kind];
        int depth = 0;
        for (int j = start; j < text.Length; j++)
        {
            if (text[j] == open) depth++;
            else if (text[j] == close && --depth == 0) return j;
        }
        return -1;
    }

    /// <summary>名前が text を含む項目だけを、元の順のまま返す。絞り込まないときは元の一覧そのもの。</summary>
    public static List<BrowserItem> Apply(List<BrowserItem> items, string? text, bool caseSensitive) =>
        IsActive(text) ? items.Where(i => Matches(i.Name, text, caseSensitive)).ToList() : items;
}
