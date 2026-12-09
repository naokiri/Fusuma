namespace Fusuma;

/// <summary>フォルダの一覧の並べ方</summary>
public enum FolderSortKey
{
    Name,
    Modified,
    Created,
    Size,
    /// <summary>ランダム。そのフォルダを表示するたび（選び直したときも）並びが変わる</summary>
    Random,
    /// <summary>登録した順（クイックアクセスだけで使う）</summary>
    Registered,
}

/// <summary>フォルダごとに覚えておく並べ方</summary>
public sealed class FolderSortSetting
{
    public FolderSortKey Key { get; set; } = FolderSortKey.Name;

    /// <summary>降順か（ランダム・登録順では使わない）</summary>
    public bool Descending { get; set; }

    public FolderSortSetting() { }

    public FolderSortSetting(FolderSortKey key, bool descending)
    {
        Key = key;
        Descending = descending;
    }

    public bool SameAs(FolderSortSetting other) =>
        Key == other.Key && (Descending == other.Descending || !UsesDirection(Key));

    public static bool UsesDirection(FolderSortKey key) => key is not (FolderSortKey.Random or FolderSortKey.Registered);

    /// <summary>並べ方の表示名（メニューやボタンに出す）</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label => Key switch
    {
        FolderSortKey.Random => "ランダム",
        FolderSortKey.Registered => "登録順",
        _ => $"{KeyName(Key)}（{(Descending ? "降順" : "昇順")}）",
    };

    public static string KeyName(FolderSortKey key) => key switch
    {
        FolderSortKey.Name => "名前",
        FolderSortKey.Modified => "更新日時",
        FolderSortKey.Created => "作成日時",
        FolderSortKey.Size => "サイズ",
        FolderSortKey.Random => "ランダム",
        _ => "登録順",
    };
}

public static class FolderSorter
{
    /// <summary>
    /// フォルダ（とドライブ）を先に、その後にファイル（圧縮ファイル・画像）を並べる。どちらの中も指定の並べ方で並べる。
    /// フォルダにはサイズがないので、サイズ順のときフォルダは名前で並べる（エクスプローラーと同じ）。
    /// </summary>
    public static List<BrowserItem> Sort(IReadOnlyList<BrowserItem> items, FolderSortSetting sort)
    {
        var folders = items.Where(i => i.Kind is BrowserItemKind.Folder or BrowserItemKind.Drive).ToList();
        var files = items.Where(i => i.Kind is not (BrowserItemKind.Folder or BrowserItemKind.Drive)).ToList();
        SortGroup(folders, sort);
        SortGroup(files, sort);
        folders.AddRange(files);
        return folders;
    }

    private static void SortGroup(List<BrowserItem> list, FolderSortSetting sort)
    {
        switch (sort.Key)
        {
            case FolderSortKey.Registered:
                return; // 一覧を作った順のまま
            case FolderSortKey.Random:
                Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(list));
                return;
        }

        Comparison<BrowserItem> compare = sort.Key switch
        {
            FolderSortKey.Modified => (a, b) => a.LastWrite.CompareTo(b.LastWrite),
            FolderSortKey.Created => (a, b) => a.Created.CompareTo(b.Created),
            FolderSortKey.Size => (a, b) => a.Size.CompareTo(b.Size),
            _ => (_, _) => 0,
        };
        int sign = sort.Descending ? -1 : 1;
        list.Sort((a, b) =>
        {
            // 同じ値どうしは名前で（エクスプローラーと同じ並び順）。お気に入りでは同じ名前もありうるのでパスでも比べる
            int result = compare(a, b);
            if (result == 0) result = ImageLoader.NaturalCompare(a.Name, b.Name);
            if (result == 0) result = string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase);
            return sign * result;
        });
    }
}
