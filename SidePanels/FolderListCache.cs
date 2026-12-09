using System.IO;

namespace Fusuma;

/// <summary>
/// 一度読んだフォルダの一覧を覚えておく（ネットワーク上の大きなフォルダは、読むのに何秒もかかるため）。
/// 次にそのフォルダへ入ったときは、まず覚えていた一覧をすぐ出し、裏で読み直して変わっていれば差し替える。
/// ・覚えておくのは実在するフォルダだけ（お気に入りなどの特別な場所は呼び出し側で除く）
/// ・覚えておくフォルダの数には上限があり、長く使っていないものから忘れる
/// ・覚えるとき・取り出すときは項目を作り直す（サムネイルなど、表示中の項目の状態を持ち込まない）
/// UI スレッドだけで使う。
/// </summary>
public sealed class FolderListCache
{
    public const int DefaultCapacity = 30;

    private readonly int _capacity;
    private readonly Dictionary<string, List<BrowserItem>> _lists = new(StringComparer.OrdinalIgnoreCase);
    private readonly LinkedList<string> _order = new(); // 先頭が最近使ったもの

    public FolderListCache(int capacity = DefaultCapacity) => _capacity = Math.Max(1, capacity);

    public int Count => _lists.Count;

    public void Put(string folder, IReadOnlyList<BrowserItem> items)
    {
        string key = KeyOf(folder);
        _lists[key] = items.Select(Copy).ToList();
        Touch(key);
        while (_lists.Count > _capacity)
        {
            _lists.Remove(_order.Last!.Value);
            _order.RemoveLast();
        }
    }

    public bool TryGet(string folder, out List<BrowserItem> items)
    {
        string key = KeyOf(folder);
        if (_lists.TryGetValue(key, out var saved))
        {
            Touch(key);
            items = saved.Select(Copy).ToList();
            return true;
        }
        items = new List<BrowserItem>();
        return false;
    }

    public void Remove(string folder)
    {
        string key = KeyOf(folder);
        if (_lists.Remove(key)) _order.Remove(key);
    }

    /// <summary>
    /// 2 つの一覧の中身が同じか（並び順は問わない）。
    /// 項目の種類・パス・名前・更新日時・大きさが同じなら同じとみなす（更新日時か大きさが変わればサムネイルも作り直しになる）。
    /// </summary>
    public static bool SameContents(IReadOnlyList<BrowserItem> a, IReadOnlyList<BrowserItem> b)
    {
        if (a.Count != b.Count) return false;
        var byPath = new Dictionary<string, BrowserItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in a) byPath[item.Path] = item;
        if (byPath.Count != a.Count) return false;
        foreach (var item in b)
        {
            if (!byPath.TryGetValue(item.Path, out var other)) return false;
            if (other.Kind != item.Kind || other.Name != item.Name || other.LastWrite != item.LastWrite || other.Size != item.Size)
                return false;
        }
        return true;
    }

    private static BrowserItem Copy(BrowserItem item) =>
        new(item.Kind, item.Path, item.Name, item.LastWrite)
        {
            Created = item.Created,
            Size = item.Size,
            Detail = item.Detail,
        };

    private void Touch(string key)
    {
        _order.Remove(key);
        _order.AddFirst(key);
    }

    private static string KeyOf(string folder) => Path.TrimEndingDirectorySeparator(folder);
}
