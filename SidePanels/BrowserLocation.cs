using System.IO;

namespace Fusuma;

/// <summary>
/// 一覧に表示する場所。実在するフォルダ（<see cref="FolderLocation"/>）と、特別な場所
/// （PC・クイックアクセス・お気に入り・履歴）があり、場所ごとの違いはそれぞれのクラスに書く。
/// 特別な場所を足すときは、このクラスを継いで <see cref="BrowserLocations"/> に加える。
/// 画面には依存しない（画面を変えるのは FileBrowserPanel）。
/// </summary>
public abstract class BrowserLocation
{
    /// <summary>フォルダのパス、または特別な場所の名前（"::" で始まり、パスとは重ならない）。設定ファイルにもこの名前で残る</summary>
    public abstract string Id { get; }

    /// <summary>一覧の上に出す名前</summary>
    public abstract string Title { get; }

    /// <summary>実在するフォルダではない、特別な場所か</summary>
    public virtual bool IsSpecial => true;

    /// <summary>
    /// 中身を読む処理を用意する。読むのは時間がかかることがあるので、返した処理を別スレッドで動かす。
    /// 設定や履歴は途中で変わりうるので、別スレッドに渡す前に（このメソッドの中で）写しを取る
    /// </summary>
    public abstract Func<List<BrowserItem>> PrepareList();

    /// <summary>表示した後に中身が変わっていて、作り直しが必要か</summary>
    public virtual bool IsStale => false;

    /// <summary>一覧が空のときの説明</summary>
    public abstract string EmptyMessage { get; }

    // --- 並べ替え ---

    public virtual bool CanSort => true;

    /// <summary>選んでいないときの並べ方。登録順（作った順）が初期値の場所では、メニューでも登録順を選べる</summary>
    public virtual FolderSortSetting DefaultSort => new(FolderSortKey.Name, false);

    /// <summary>並べ方を覚えるときのキー（"C:\a\" と "C:\a" を同じに扱う）</summary>
    public string SortKey => PathRules.Normalize(Id);

    /// <summary>並べ方の名前</summary>
    public virtual string SortLabel(FolderSortSetting sort) => sort.Label;

    // --- 項目を開く ---

    /// <summary>フォルダをクリックしたとき、その中へ移るのではなく、画像として開くか</summary>
    public virtual bool OpensFolders => false;

    /// <summary>ここからフォルダに入ったとき、そのフォルダをツリーの起点（<see cref="TreeAnchor"/>）にするか</summary>
    public virtual bool AnchorsTree => false;

    /// <summary>開こうとしたものが見つからないとき、その項目に付ける警告</summary>
    public virtual string MissingError => "ファイルが見つかりません（移動または削除された可能性があります）";

    /// <summary>開こうとしたものが見つからないときのお知らせ</summary>
    public virtual string MissingNotice(string name) => $"{name} が見つかりません。";

    /// <summary>ここから開いたとき「前 / 次の圧縮ファイル」でたどる並び。null なら、そのファイルがあるフォルダの並び</summary>
    /// <param name="sorted">並べ替えた後の一覧（絞り込む前）</param>
    public virtual IReadOnlyList<string>? SiblingsIn(IReadOnlyList<BrowserItem> sorted) => null;

    // --- 今表示しているもの ---

    /// <summary>path を表示したとき、一覧に見当たらなくてもこの場所のままにするか（false なら、それがあるフォルダへ移る）</summary>
    public virtual bool StaysFor(string path) => false;

    /// <summary>item が、今表示しているもの（currentPath）か</summary>
    public virtual bool IsCurrent(BrowserItem item, string currentPath) => PathRules.Same(item.Path, currentPath);

    /// <summary>一覧の項目を作る（見つからないものは、日時と大きさなし）</summary>
    protected static BrowserItem CreateItem(BrowserItemKind kind, FileSystemInfo info, string path, string name,
        string? detail = null, string? caption = null) =>
        new(kind, path, name, info.Exists ? info.LastWriteTimeUtc : default)
        {
            Created = info.Exists ? info.CreationTimeUtc : default,
            Size = info is FileInfo { Exists: true } file ? file.Length : 0,
            Detail = detail,
            Caption = caption,
        };
}

/// <summary>実在するフォルダ</summary>
public sealed class FolderLocation(string path) : BrowserLocation
{
    public override string Id => path;
    // 長いパスは末尾が切れて今どこかわからなくなるので、フォルダ名だけを出す
    public override string Title => PathRules.NameOf(path);
    public override bool IsSpecial => false;
    public override string EmptyMessage => "フォルダ・圧縮ファイル・画像がありません";

    public override Func<List<BrowserItem>> PrepareList() => () =>
    {
        var items = new List<BrowserItem>();
        foreach (var info in new DirectoryInfo(path).EnumerateFileSystemInfos())
        {
            // 隠しファイル・システムファイルは出さない
            if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;

            BrowserItemKind? kind = info switch
            {
                DirectoryInfo => BrowserItemKind.Folder,
                _ when PageSource.IsArchive(info.Name) => BrowserItemKind.Archive,
                _ when ImageLoader.IsImage(info.Name) => BrowserItemKind.Image,
                _ => null,
            };
            if (kind is { } k) items.Add(CreateItem(k, info, info.FullName, info.Name));
        }
        return items;
    };
}

/// <summary>PC：ドライブの一覧（並べ替えない）</summary>
public sealed class DrivesLocation : BrowserLocation
{
    public override string Id => "::pc";
    public override string Title => "PC";
    public override string EmptyMessage => "フォルダ・圧縮ファイル・画像がありません";
    public override bool CanSort => false;
    public override FolderSortSetting DefaultSort => new(FolderSortKey.Registered, false);

    public override Func<List<BrowserItem>> PrepareList() => () =>
        ListDrives().Select(d => new BrowserItem(BrowserItemKind.Drive, d.Path, d.Name, default)).ToList();

    /// <summary>使えるドライブと、その表示名（Windows が返す順）</summary>
    public static List<(string Path, string Name)> ListDrives()
    {
        var drives = new List<(string, string)>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            string name = drive.Name.TrimEnd('\\');
            try
            {
                if (!drive.IsReady) continue; // 空の DVD ドライブなど
                if (drive.VolumeLabel is { Length: > 0 } label) name = $"{label} ({drive.Name.TrimEnd('\\')})";
            }
            catch
            {
                // ラベルを読めなくても、ドライブ名だけで出す
            }
            drives.Add((drive.RootDirectory.FullName, name));
        }
        return drives;
    }
}

/// <summary>クイックアクセス：登録したフォルダを、登録した順に並べる。見つからないものには警告を付ける</summary>
public sealed class QuickAccessLocation(AppSettings settings) : BrowserLocation
{
    public override string Id => "::quickaccess";
    public override string Title => "クイックアクセス";
    public override string EmptyMessage => "クイックアクセスにフォルダがありません\nフォルダを右クリックして追加できます";
    public override FolderSortSetting DefaultSort => new(FolderSortKey.Registered, false);
    public override bool AnchorsTree => true;

    public bool Contains(string path) => settings.QuickAccess.Any(q => PathRules.Same(q, path));

    public override Func<List<BrowserItem>> PrepareList()
    {
        var folders = settings.QuickAccess.ToList();
        return () => folders.Select(folder =>
        {
            var info = new DirectoryInfo(folder);
            var item = CreateItem(BrowserItemKind.Folder, info, folder, PathRules.NameOf(folder), detail: folder);
            if (!info.Exists) item.SetError("フォルダが見つかりません");
            return item;
        }).ToList();
    }
}

/// <summary>
/// お気に入り：登録した圧縮ファイルを、フォルダをまたいで 1 つのフォルダの中身のように並べる。
/// 見つからないもの（移動・削除された）も警告付きで出し、右クリックで外せるようにする。
/// </summary>
public sealed class FavoritesLocation(AppSettings settings) : BrowserLocation
{
    public override string Id => "::favorites";
    public override string Title => "お気に入り";
    public override string EmptyMessage =>
        "お気に入りがありません\n圧縮ファイルを右クリックするか、読んでいる途中に F キーで追加できます";

    public bool Contains(string path) => settings.Favorites.Any(f => PathRules.Same(f, path));

    public override Func<List<BrowserItem>> PrepareList()
    {
        var files = settings.Favorites.ToList();
        return () => files.Select(file =>
        {
            var info = new FileInfo(file);
            var item = CreateItem(BrowserItemKind.Archive, info, info.FullName, info.Name, detail: info.DirectoryName);
            if (!info.Exists) item.SetError(MissingError);
            return item;
        }).ToList();
    }

    public override string MissingNotice(string name) => $"{name} が見つかりません。右クリックでお気に入りから外せます。";

    // Ctrl＋← / → でお気に入りの並びをたどれるようにする。絞り込んでいても、お気に入り全体をたどる。
    // 見つからないものは飛ばす（表紙が壊れているだけのものは、2 枚目以降を読めることがあるので含める）
    public override IReadOnlyList<string> SiblingsIn(IReadOnlyList<BrowserItem> sorted) =>
        sorted.Where(i => i.Kind == BrowserItemKind.Archive && File.Exists(i.Path)).Select(i => i.Path).ToList();

    public override bool StaysFor(string path) => Contains(path);
}

/// <summary>履歴：開いた圧縮ファイル・フォルダを、新しく開いた順に並べる。クリックすると、読んでいたページから開く</summary>
public sealed class HistoryLocation(AppSettings settings, ReadingHistory history) : BrowserLocation
{
    // 一覧を作ったときの履歴の版
    private int _listedVersion = -1;

    public override string Id => "::history";
    public override string Title => "履歴";
    public override string EmptyMessage => settings.KeepHistory
        ? "履歴がありません\n開いた圧縮ファイル・フォルダが、開いた順にここに並びます"
        : "履歴を残さない設定になっています\n（設定ファイルの KeepHistory）";

    public override bool IsStale => _listedVersion != history.Version;
    public override FolderSortSetting DefaultSort => new(FolderSortKey.Registered, false);

    // 「登録順」は「開いた順」と出す（新しく開いたものが先）
    public override string SortLabel(FolderSortSetting sort) =>
        sort.Key == FolderSortKey.Registered ? "開いた順" : base.SortLabel(sort);

    public override bool OpensFolders => true;
    public override string MissingError => "見つかりません（移動または削除された可能性があります）";
    public override string MissingNotice(string name) => $"{name} が見つかりません。右クリックで履歴から外せます。";

    // 履歴から開いたときは、履歴の一覧のままにする
    public override bool StaysFor(string path) => true;

    // フォルダは、その中の画像を見ているときに今表示しているものとする
    public override bool IsCurrent(BrowserItem item, string currentPath) =>
        base.IsCurrent(item, currentPath)
        || item.Kind == BrowserItemKind.Folder && Path.GetDirectoryName(currentPath) is { } folder && PathRules.Same(item.Path, folder);

    public override Func<List<BrowserItem>> PrepareList()
    {
        var entries = settings.KeepHistory ? history.Entries.ToList() : new List<HistoryEntry>();
        int version = history.Version;
        return () =>
        {
            var items = entries.Select(CreateItem).ToList();
            _listedVersion = version;
            return items;
        };
    }

    private static BrowserItem CreateItem(HistoryEntry entry)
    {
        bool archive = entry.Kind == HistoryKind.Archive;
        FileSystemInfo info = archive ? new FileInfo(entry.Path) : new DirectoryInfo(entry.Path);
        string position = ReadingHistory.DescribePosition(entry);
        var opened = entry.LastOpenedUtc.ToLocalTime();
        var detail = new[]
        {
            Path.GetDirectoryName(PathRules.Normalize(entry.Path)),
            $"読んでいた位置: {(position.Length > 0 ? position : "不明")}",
            $"最後に開いた日時: {opened:yyyy/MM/dd HH:mm}",
        };
        var item = CreateItem(archive ? BrowserItemKind.Archive : BrowserItemKind.Folder,
            info, entry.Path, PathRules.NameOf(entry.Path),
            detail: string.Join("\n", detail.Where(s => !string.IsNullOrEmpty(s))),
            caption: position.Length > 0 ? $"{position}・{opened:M/d HH:mm}" : $"{opened:M/d HH:mm}");
        if (!info.Exists)
            item.SetError(archive
                ? "ファイルが見つかりません（移動または削除された可能性があります）"
                : "フォルダが見つかりません（移動または削除された可能性があります）");
        return item;
    }
}

/// <summary>表示できる場所。特別な場所は 1 つずつ持ち、名前かパスから場所を引く</summary>
public sealed class BrowserLocations(AppSettings settings, ReadingHistory history)
{
    public DrivesLocation Drives { get; } = new();
    public QuickAccessLocation QuickAccess { get; } = new(settings);
    public FavoritesLocation Favorites { get; } = new(settings);
    public HistoryLocation History { get; } = new(settings, history);

    public BrowserLocation Find(string id) => FindSpecial(id) ?? new FolderLocation(id);

    /// <summary>起動したときに表示する場所。前回のフォルダがなくなっていたら、ピクチャ</summary>
    public BrowserLocation Start(string? saved)
    {
        if (saved != null && FindSpecial(saved) is { } special) return special;
        return new FolderLocation(Directory.Exists(saved)
            ? saved
            : Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
    }

    private BrowserLocation? FindSpecial(string id) =>
        new BrowserLocation[] { Drives, QuickAccess, Favorites, History }.FirstOrDefault(l => l.Id == id);
}
