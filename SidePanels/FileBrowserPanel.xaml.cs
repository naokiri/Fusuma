using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Fusuma;

/// <summary>
/// 左にフォルダツリー、右にフォルダの中身（フォルダ・圧縮ファイル・画像）のサムネイルを並べ、開くものを選ぶパネル。
/// ・フォルダ / ドライブをクリック → その中へ移る
/// ・圧縮ファイル / 画像をクリック → 開く
/// ツリーには、実在するフォルダのほかに次の特別な場所がある。
/// ・クイックアクセス：登録したフォルダを並べる
/// ・お気に入り：登録した圧縮ファイルを、フォルダをまたいで 1 つのフォルダのように並べる
/// </summary>
public partial class FileBrowserPanel : UserControl, ISidePanel
{
    private const double CellWidth = 152;     // サムネイル 1 つ分の幅（余白を含む）
    private const double ThumbnailSize = 130; // サムネイルの表示の大きさ
    public const double ScrollBarWidth = 16; // DarkScrollBar.xaml のスクロールバーの幅

    // 実在するフォルダ以外の場所（フォルダのパスと重ならない名前にする）
    public const string DrivesLocation = "::pc";
    public const string QuickAccessLocation = "::quickaccess";
    public const string FavoritesLocation = "::favorites";
    public const string HistoryLocation = "::history";

    private readonly AppSettings _settings;
    private readonly ReadingHistory _history;
    // 履歴の一覧を作ったときの履歴の版（変わっていたら、出てきたときに作り直す）
    private int _listedHistoryVersion = -1;
    private readonly ThumbnailLoader _thumbnails;

    // 表示中の場所（フォルダのパス、または上の特別な場所）
    private string _location = DrivesLocation;
    // 表示している並び（_sortedItems を絞り込んだもの。絞り込んでいなければ _sortedItems そのもの）
    private List<BrowserItem> _items = new();
    // 並べ替えた後、絞り込む前の並び
    private List<BrowserItem> _sortedItems = new();
    // 読み込んだままの並び（クイックアクセスの登録順など、並べ替えの元）
    private List<BrowserItem> _listedItems = new();
    private int _columns;
    private int _listVersion;
    private string? _currentPath;
    private bool _scrollToCurrent;

    // 上のフォルダへ移ったときなどに、見える位置へスクロールさせる項目
    private string? _upMark;

    // フォルダツリー
    private readonly FolderTreeNode _quickAccessRoot = new(FolderTreeNodeKind.QuickAccessRoot, "クイックアクセス", QuickAccessLocation);
    private readonly FolderTreeNode _favoritesRoot = new(FolderTreeNodeKind.FavoritesRoot, "お気に入り", FavoritesLocation);
    private readonly FolderTreeNode _historyRoot = new(FolderTreeNodeKind.HistoryRoot, "履歴", HistoryLocation);
    private readonly FolderTreeNode _pcRoot = new(FolderTreeNodeKind.PcRoot, "PC", DrivesLocation);
    private readonly Task _drivesLoaded;
    private FolderTreeNode? _selectedNode;
    // 一覧の場所に合わせて選んだツリーの項目（まだ作られていない項目のこともある）
    private FolderTreeNode? _treeTarget;
    private bool _syncingTree;
    private int _treeSyncVersion;
    // クイックアクセスの項目から入ったときの、その項目のフォルダ（その中にいるあいだは、ツリーをクイックアクセスの枝でたどる）
    private string? _treeAnchor;

    private bool _menuOpen;

    private readonly TimingLog _log;

    public FileBrowserPanel(AppSettings settings, ReadingHistory history, TimingLog? log = null)
    {
        InitializeComponent();
        _settings = settings;
        _history = history;
        _log = log ?? TimingLog.Disabled;
        CaseSensitiveToggle.IsChecked = settings.BrowserFilterCaseSensitive;
        _treeAnchor = settings.BrowserTreeAnchor;
        // サムネイルは設定ファイルの隣の thumbnails フォルダに保存する（テスト用の設定ならテスト用の場所になる）
        var thumbnailFolder = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(settings.FilePath)!, "thumbnails");
        _thumbnails = new ThumbnailLoader(
            () => _settings.Limits.ToLoadLimits(), Dispatcher,
            new ThumbnailDiskCache(thumbnailFolder, settings.Limits.ThumbnailCacheBytes),
            settings.Limits.ThumbnailParallelCount,
            _log);
        _thumbnails.ActivityChanged += _ => UpdateStatusBar();

        // 前回の幅（ウィンドウの大きさはまだわからないので、最小だけ守る）
        TreeColumn.Width = new GridLength(BrowserLayout.Clamp(
            settings.BrowserTreeWidth, BrowserLayout.DefaultTreeWidth, BrowserLayout.MinTreeWidth, double.NaN));
        ListColumn.Width = new GridLength(BrowserLayout.Clamp(
            settings.BrowserListWidth, BrowserLayout.DefaultListWidth, BrowserLayout.MinListWidth, double.NaN));

        FolderTree.ItemsSource = new ObservableCollection<FolderTreeNode> { _quickAccessRoot, _favoritesRoot, _historyRoot, _pcRoot };
        RebuildQuickAccessNodes();
        _quickAccessRoot.IsExpanded = true;
        _pcRoot.IsExpanded = true;
        _drivesLoaded = LoadDriveNodesAsync();

        // 右クリックメニューは、右クリックした項目に合わせて開くたびに作る
        ContextMenu = new ContextMenu();
        ContextMenuOpening += Panel_ContextMenuOpening;
        ContextMenuClosing += (_, _) => _menuOpen = false;

        string start = settings.BrowserFolder switch
        {
            QuickAccessLocation or FavoritesLocation or HistoryLocation or DrivesLocation => settings.BrowserFolder,
            { } saved when Directory.Exists(saved) => saved,
            _ => Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
        };
        Navigate(start);
    }

    public string Title => "フォルダ";
    public string Glyph => "\uE8B7";
    public FrameworkElement View => this;
    public bool HoldOpen => _menuOpen;

    /// <summary>
    /// 圧縮ファイル・画像が選ばれたとき。引数は開くパスと、「前 / 次の圧縮ファイル」で順にたどる一覧
    /// （お気に入りから開いたときはお気に入りの並び。null なら、そのファイルがあるフォルダの並び）。
    /// </summary>
    public event Action<string, IReadOnlyList<string>?>? OpenRequested;

    /// <summary>そのファイルを今表示しているか（削除の確認の文に使う）</summary>
    public Func<string, bool>? IsOpenFile { get; set; }

    /// <summary>削除する前に、表示中ならそのファイルを閉じてもらう（閉じ終わるまで待つ）</summary>
    public Func<string, Task>? ReleaseFileAsync { get; set; }

    /// <summary>ファイルをごみ箱へ移したとき</summary>
    public event Action<string>? FileDeleted;

    /// <summary>サムネイル作りを止める（ファイルを開いている最中）。呼んだ数だけ ResumeThumbnails を呼ぶこと。</summary>
    public void PauseThumbnails() => _thumbnails.Pause();

    /// <summary>止めたサムネイル作りを再開する。</summary>
    public void ResumeThumbnails() => _thumbnails.Resume();

    public void OnShown()
    {
        // 履歴を表示しているときは、前に出てからの変化（開いたもの・読んでいた位置）を映す
        if (_location == HistoryLocation && _listedHistoryVersion != _history.Version)
        {
            Refresh();
            return;
        }
        // パネルが出てきたら、今表示しているもの（一覧）と今の場所（ツリー）が見える位置までスクロールする
        _scrollToCurrent = true;
        ScrollToCurrent();
        if (_treeTarget != null)
        {
            var node = _treeTarget;
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => BringNodeIntoView(node));
        }
    }

    /// <summary>
    /// 今表示しているもの（圧縮ファイル、または画像ファイル）を知らせる。
    /// 今の一覧にそれが入っていなければ、それがあるフォルダへ移る
    /// （お気に入りから開いたときは、お気に入りの一覧のままにする）。
    /// </summary>
    public void SetCurrent(string folder, string currentPath)
    {
        folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)); // "C:\a\" と "C:\a" を同じに扱う
        _currentPath = currentPath;
        _upMark = null;

        bool listed = _sortedItems.Any(i => SamePath(i.Path, currentPath))
            || (_location == FavoritesLocation && IsFavorite(currentPath))
            || _location == HistoryLocation; // 履歴から開いたときは、履歴の一覧のままにする
        if (!listed && !SamePath(_location, folder))
        {
            _scrollToCurrent = true;
            Navigate(folder);
            return;
        }
        UpdateCurrentMarks();
    }

    /// <summary>何も表示していない状態になったことを知らせる。今の場所は変えず、表示中の印だけを消す</summary>
    public void ClearCurrent()
    {
        _currentPath = null;
        UpdateCurrentMarks();
    }

    // ---------------------------------------------------------------
    // お気に入り・クイックアクセス
    // ---------------------------------------------------------------

    public bool IsFavorite(string path) => _settings.Favorites.Any(f => SamePath(f, path));

    // ---------------------------------------------------------------
    // 履歴
    // ---------------------------------------------------------------

    /// <summary>履歴が変わったとき（何かを開いたとき）。履歴を表示していて、パネルが出ていれば作り直す</summary>
    public void OnHistoryChanged()
    {
        if (_location == HistoryLocation && IsVisible) Refresh();
    }

    /// <summary>履歴の一覧を表示する（起動したとき）</summary>
    public void ShowHistory()
    {
        _scrollToCurrent = false;
        Navigate(HistoryLocation);
    }

    private void RemoveFromHistory(string path)
    {
        if (!_history.Remove(path)) return;
        _history.Save();
        if (_location == HistoryLocation) Refresh();
    }

    private void ClearHistory()
    {
        if (_history.Entries.Count == 0) return;
        var answer = MessageBox.Show(Window.GetWindow(this)!,
            $"履歴（{_history.Entries.Count} 件）と、読んでいたページの記録をすべて消します。よろしいですか？",
            "履歴をすべて消す", MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;
        _history.Clear();
        _history.Save();
        if (_location == HistoryLocation) Refresh();
    }

    /// <summary>履歴を、開いた順に 1 つのフォルダの中身のように並べる。見つからないものも警告付きで出す</summary>
    private static List<BrowserItem> ListHistory(List<HistoryEntry> entries)
    {
        var items = new List<BrowserItem>();
        foreach (var entry in entries)
        {
            FileSystemInfo info = entry.Kind == HistoryKind.Archive ? new FileInfo(entry.Path) : new DirectoryInfo(entry.Path);
            string? folder = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(entry.Path));
            string position = ReadingHistory.DescribePosition(entry);
            var opened = entry.LastOpenedUtc.ToLocalTime();
            var item = new BrowserItem(entry.Kind == HistoryKind.Archive ? BrowserItemKind.Archive : BrowserItemKind.Folder,
                entry.Path, FolderName(entry.Path), info.Exists ? info.LastWriteTimeUtc : default)
            {
                Created = info.Exists ? info.CreationTimeUtc : default,
                Size = info is FileInfo { Exists: true } file ? file.Length : 0,
                Detail = string.Join("\n", new[]
                    {
                        folder,
                        $"読んでいた位置: {(position.Length > 0 ? position : "不明")}",
                        $"最後に開いた日時: {opened:yyyy/MM/dd HH:mm}",
                    }.Where(s => !string.IsNullOrEmpty(s))),
                Caption = position.Length > 0 ? $"{position}・{opened:M/d HH:mm}" : $"{opened:M/d HH:mm}",
            };
            if (!info.Exists)
                item.SetError(entry.Kind == HistoryKind.Archive
                    ? "ファイルが見つかりません（移動または削除された可能性があります）"
                    : "フォルダが見つかりません（移動または削除された可能性があります）");
            items.Add(item);
        }
        return items;
    }

    /// <summary>お気に入りに入れる / 外す。入れた後なら true を返す。</summary>
    public bool ToggleFavorite(string path)
    {
        bool added = !IsFavorite(path);
        if (added) _settings.Favorites.Add(path);
        else _settings.Favorites.RemoveAll(f => SamePath(f, path));
        _settings.Save();

        foreach (var item in _sortedItems.Where(i => SamePath(i.Path, path)))
            item.IsFavorite = added;
        if (_location == FavoritesLocation) Refresh();
        return added;
    }

    private bool IsQuickAccess(string path) => _settings.QuickAccess.Any(q => SamePath(q, path));

    private void ToggleQuickAccess(string path)
    {
        if (IsQuickAccess(path)) _settings.QuickAccess.RemoveAll(q => SamePath(q, path));
        else _settings.QuickAccess.Add(path);
        _settings.Save();

        RebuildQuickAccessNodes();
        if (_location == QuickAccessLocation) Refresh();
        // クイックアクセスの項目を作り直したので、ツリーの選択も選び直す（起点を外したときは PC の枝に移る）
        else if (!IsVirtualLocation(_location)) _ = SyncTreeAsync(_location);
    }

    private void RebuildQuickAccessNodes()
    {
        _quickAccessRoot.Children.Clear();
        foreach (var folder in _settings.QuickAccess)
            _quickAccessRoot.Children.Add(new FolderTreeNode(FolderTreeNodeKind.QuickAccessFolder, FolderName(folder), folder)
            {
                Parent = _quickAccessRoot,
            });
    }

    private static string FolderName(string path) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path;

    // ---------------------------------------------------------------
    // 場所の移動・一覧
    // ---------------------------------------------------------------

    private static bool IsVirtualLocation(string location) => location.StartsWith("::", StringComparison.Ordinal);

    private void Refresh()
    {
        _scrollToCurrent = true;
        Navigate(_location);
    }

    private async void Navigate(string location)
    {
        int version = ++_listVersion;
        _thumbnails.CancelPending();
        // 別の場所へ移ったら絞り込みはやめる（読み直しなど、同じ場所ならそのまま）
        if (!SamePath(_location, location)) ClearFilter();
        _location = location;
        // 長いパスは末尾が切れて今どこかわからなくなるので、フォルダ名だけを出し、全体はツールチップで見せる
        PathText.Text = location switch
        {
            DrivesLocation => "PC",
            QuickAccessLocation => "クイックアクセス",
            FavoritesLocation => "お気に入り",
            HistoryLocation => "履歴",
            _ => FolderName(location),
        };
        PathText.ToolTip = IsVirtualLocation(location) ? null : location;
        UpButton.IsEnabled = !IsVirtualLocation(location);
        UpdateSortButton();
        _ = SyncTreeAsync(location);

        // 前に読んだことのあるフォルダは、覚えていた一覧をすぐ出し、裏で読み直して変わっていれば差し替える
        bool remember = !IsVirtualLocation(location);
        if (remember && _folderLists.TryGet(location, out var remembered))
        {
            _log.Write("フォルダの一覧(覚えていたもの)", $"{remembered.Count}件", location);
            _listingName = null;
            ShowItems(location, remembered, keepScroll: false);

            _listingName = PathText.Text;
            _refreshingList = true;
            UpdateStatusBar();
            var (fresh, refreshError) = await ListAsync(location, "フォルダの一覧(読み直し)");
            if (version != _listVersion) return;
            _listingName = null;
            _refreshingList = false;

            if (fresh == null)
            {
                // 消された・ネットワークが切れた、など。覚えていた一覧は出したままにして知らせる
                _folderLists.Remove(location);
                ShowNotice($"フォルダを読み直せませんでした（{refreshError}）");
            }
            else
            {
                _folderLists.Put(location, fresh);
                if (!FolderListCache.SameContents(remembered, fresh))
                {
                    _thumbnails.CancelPending();
                    ShowItems(location, fresh, keepScroll: true);
                }
            }
            UpdateStatusBar();
            return;
        }

        ShowMessage("読み込み中…");
        _listingName = PathText.Text;
        UpdateStatusBar();
        var (items, error) = await ListAsync(location, "フォルダの一覧");
        if (version != _listVersion) return;
        _listingName = null;
        if (items == null)
        {
            _items = new List<BrowserItem>();
            _listedItems = _items;
            _sortedItems = _items;
            RebuildRows();
            UpdateStatusBar();
            ShowMessage($"フォルダを開けませんでした\n{error}");
            return;
        }
        if (remember) _folderLists.Put(location, items);
        ShowItems(location, items, keepScroll: false);
    }

    /// <summary>
    /// 場所の中身を別スレッドで読む（ネットワーク上のフォルダなどは時間がかかることがあるので、画面を固めないように）。
    /// 読めなければ items は null で、error に理由が入る。かかった時間を記録する。
    /// </summary>
    private async Task<(List<BrowserItem>? Items, string? Error)> ListAsync(string location, string logKind)
    {
        var favorites = _settings.Favorites.ToList();
        var quickAccess = _settings.QuickAccess.ToList();
        var history = _settings.KeepHistory ? _history.Entries.ToList() : new List<HistoryEntry>();
        int historyVersion = _history.Version;
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var items = await Task.Run(() => location switch
            {
                DrivesLocation => ListDrives(),
                QuickAccessLocation => ListQuickAccess(quickAccess),
                FavoritesLocation => ListFavorites(favorites),
                HistoryLocation => ListHistory(history),
                _ => ListFolder(location),
            });
            if (location == HistoryLocation) _listedHistoryVersion = historyVersion;
            _log.Write(logKind, $"読む={TimingLog.Ms(System.Diagnostics.Stopwatch.GetElapsedTime(start))} {items.Count}件", location);
            return (items, null);
        }
        catch (Exception ex)
        {
            _log.Write(logKind, $"読む={TimingLog.Ms(System.Diagnostics.Stopwatch.GetElapsedTime(start))} 結果={ex.Message}", location);
            return (null, ex.Message);
        }
    }

    /// <summary>
    /// 一覧を表示する。keepScroll が true なら今のスクロール位置のまま（読み直して差し替えたとき）、
    /// false なら今表示しているもの、または先頭が見える位置へスクロールする。
    /// </summary>
    private void ShowItems(string location, List<BrowserItem> items, bool keepScroll)
    {
        foreach (var item in items)
        {
            item.ThumbnailNeeded = RequestThumbnail;
            if (item.Kind == BrowserItemKind.Archive) item.IsFavorite = IsFavorite(item.Path);
        }
        _listedItems = items;
        // このフォルダで前に選んだ並べ方で並べる（ランダムなら表示するたびに並びが変わる）
        _sortedItems = FolderSorter.Sort(items, CurrentSort);
        _items = BrowserFilter.Apply(_sortedItems, FilterBox.Text, _settings.BrowserFilterCaseSensitive);
        UpdateSortButton();
        UpdateCurrentMarks();
        var scrollViewer = keepScroll ? FindScrollViewer(RowList) : null;
        double offset = scrollViewer?.VerticalOffset ?? 0;
        RebuildRows();
        UpdateStatusBar();
        ShowEmptyMessage();

        if (location != _settings.BrowserFolder)
        {
            _settings.BrowserFolder = location;
            _settings.Save();
        }

        if (scrollViewer != null)
        {
            // 行を作り直した後に、元の位置へ戻す
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded,
                () => scrollViewer.ScrollToVerticalOffset(offset));
        }
        else if (_scrollToCurrent) ScrollToCurrent();
        else if (RowList.Items.Count > 0) RowList.ScrollIntoView(RowList.Items[0]);
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>フォルダの中身（並べ替えは後で FolderSorter が行う）</summary>
    private static List<BrowserItem> ListFolder(string folder)
    {
        var items = new List<BrowserItem>();
        foreach (var info in new DirectoryInfo(folder).EnumerateFileSystemInfos())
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
            if (kind is { } k) items.Add(CreateItem(k, info));
        }
        return items;
    }

    private static BrowserItem CreateItem(BrowserItemKind kind, FileSystemInfo info, string? detail = null) =>
        new(kind, info.FullName, info.Name, info.Exists ? info.LastWriteTimeUtc : default)
        {
            Created = info.Exists ? info.CreationTimeUtc : default,
            Size = info is FileInfo { Exists: true } file ? file.Length : 0,
            Detail = detail,
        };

    /// <summary>クイックアクセスのフォルダ（登録した順）。見つからないものは警告を出す。</summary>
    private static List<BrowserItem> ListQuickAccess(List<string> folders)
    {
        var items = new List<BrowserItem>();
        foreach (var folder in folders)
        {
            var info = new DirectoryInfo(folder);
            var item = new BrowserItem(BrowserItemKind.Folder, folder, FolderName(folder),
                info.Exists ? info.LastWriteTimeUtc : default)
            {
                Created = info.Exists ? info.CreationTimeUtc : default,
                Detail = folder,
            };
            if (!info.Exists) item.SetError("フォルダが見つかりません");
            items.Add(item);
        }
        return items;
    }

    /// <summary>
    /// お気に入りの圧縮ファイルを、1 つのフォルダの中身のように並べる（並べ替えは FolderSorter が行う）。
    /// 見つからないもの（移動・削除された）も警告付きで出し、右クリックで外せるようにする。
    /// </summary>
    private static List<BrowserItem> ListFavorites(List<string> files)
    {
        var items = new List<BrowserItem>();
        foreach (var file in files)
        {
            var info = new FileInfo(file);
            var item = CreateItem(BrowserItemKind.Archive, info, info.DirectoryName);
            if (!info.Exists) item.SetError("ファイルが見つかりません（移動または削除された可能性があります）");
            items.Add(item);
        }
        return items;
    }

    private static List<(string Path, string Name)> ListDriveInfos()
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

    private static List<BrowserItem> ListDrives() =>
        ListDriveInfos().Select(d => new BrowserItem(BrowserItemKind.Drive, d.Path, d.Name, default)).ToList();

    private void GoUp()
    {
        if (IsVirtualLocation(_location)) return;
        // ドライブの直下からさらに上へ行くと、ドライブの一覧になる
        string parent = Directory.GetParent(_location)?.FullName ?? DrivesLocation;
        // 上に移ったら、今までいたフォルダを見える位置に出す
        _upMark = _location;
        _scrollToCurrent = true;
        Navigate(parent);
    }

    private void UpdateCurrentMarks()
    {
        // 履歴のフォルダは、その中の画像を見ているときに今表示しているものとする
        string? currentFolder = _location == HistoryLocation && _currentPath != null ? Path.GetDirectoryName(_currentPath) : null;
        foreach (var item in _sortedItems)
            item.IsCurrent = _currentPath != null && (SamePath(item.Path, _currentPath)
                || (currentFolder != null && item.Kind == BrowserItemKind.Folder && SamePath(item.Path, currentFolder)));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    private void ScrollToCurrent()
    {
        // 隠れているあいだは、出てきて幅が決まってからスクロールする
        if (!IsVisible || RowList.ActualWidth <= 0) return;
        UpdateCurrentMarks();
        // 上のフォルダへ移った直後は元いたフォルダを、それ以外は今表示しているものを見せる
        var current = _upMark != null ? _items.FindIndex(i => SamePath(i.Path, _upMark)) : -1;
        if (current < 0) current = _items.FindIndex(i => i.IsCurrent);
        if (current < 0 || _columns <= 0) return;
        if (RowList.Items.Count > current / _columns)
        {
            RowList.ScrollIntoView(RowList.Items[current / _columns]);
            _scrollToCurrent = false;
        }
    }

    // ---------------------------------------------------------------
    // 並べ替え（フォルダごとに覚える）
    // ---------------------------------------------------------------

    /// <summary>並べ方の初期値。クイックアクセスは登録した順、履歴は開いた順、ドライブの一覧は Windows が返す順、それ以外は名前の昇順。</summary>
    private static FolderSortSetting DefaultSort(string location) =>
        location is QuickAccessLocation or HistoryLocation or DrivesLocation
            ? new FolderSortSetting(FolderSortKey.Registered, false)
            : new FolderSortSetting(FolderSortKey.Name, false);

    /// <summary>並べ方を覚えるときのキー（"C:\a\" と "C:\a" を同じに扱う）</summary>
    private static string SortKeyOf(string location) =>
        IsVirtualLocation(location) ? location : Path.TrimEndingDirectorySeparator(location);

    private FolderSortSetting CurrentSort =>
        _location != DrivesLocation && _settings.FolderSorts.TryGetValue(SortKeyOf(_location), out var sort)
            ? sort
            : DefaultSort(_location);

    private void UpdateSortButton()
    {
        // ドライブの一覧は並べ替えない
        SortButton.IsEnabled = _location != DrivesLocation;
        SortLabel.Text = SortLabelOf(CurrentSort);
    }

    private void SortButton_Click(object sender, RoutedEventArgs e)
    {
        var current = CurrentSort;
        var menu = new ContextMenu
        {
            PlacementTarget = SortButton,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
        };
        if (_location is QuickAccessLocation or HistoryLocation) AddSortItem(menu, new FolderSortSetting(FolderSortKey.Registered, false), current);
        foreach (var key in new[] { FolderSortKey.Name, FolderSortKey.Modified, FolderSortKey.Created, FolderSortKey.Size })
        {
            AddSortItem(menu, new FolderSortSetting(key, false), current);
            AddSortItem(menu, new FolderSortSetting(key, true), current);
        }
        menu.Items.Add(new Separator());
        AddSortItem(menu, new FolderSortSetting(FolderSortKey.Random, false), current);

        // メニューはパネルの外の別ウィンドウなので、開いているあいだはパネルを隠さない
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        menu.IsOpen = true;
    }

    private void AddSortItem(ContextMenu menu, FolderSortSetting sort, FolderSortSetting current)
    {
        var item = new MenuItem { Header = SortLabelOf(sort), IsChecked = sort.SameAs(current) };
        item.Click += (_, _) => ChooseSort(sort);
        menu.Items.Add(item);
    }

    /// <summary>並べ方の名前。履歴の「登録順」は「開いた順」と出す（新しく開いたものが先）</summary>
    private string SortLabelOf(FolderSortSetting sort) =>
        _location == HistoryLocation && sort.Key == FolderSortKey.Registered ? "開いた順" : sort.Label;

    /// <summary>並べ方を選ぶ。このフォルダの並べ方として覚え、次に表示するときも同じ並べ方にする。</summary>
    private void ChooseSort(FolderSortSetting sort)
    {
        string key = SortKeyOf(_location);
        // 初期値と同じなら記録を消す（設定ファイルが、開いたフォルダの数だけ大きくならないように）
        if (sort.SameAs(DefaultSort(_location))) _settings.FolderSorts.Remove(key);
        else _settings.FolderSorts[key] = sort;
        _settings.Save();

        // ランダムを選び直したときも、ここで新しく並べ直す
        _sortedItems = FolderSorter.Sort(_listedItems, sort);
        _items = BrowserFilter.Apply(_sortedItems, FilterBox.Text, _settings.BrowserFilterCaseSensitive);
        UpdateSortButton();
        UpdateCurrentMarks();
        RebuildRows();
        if (RowList.Items.Count > 0) RowList.ScrollIntoView(RowList.Items[0]);
    }

    // ---------------------------------------------------------------
    // フォルダツリー
    // ---------------------------------------------------------------

    private async Task LoadDriveNodesAsync()
    {
        List<(string Path, string Name)> drives;
        try
        {
            drives = await Task.Run(ListDriveInfos);
        }
        catch
        {
            drives = new();
        }
        _pcRoot.Children.Clear();
        foreach (var (path, name) in drives)
            _pcRoot.Children.Add(new FolderTreeNode(FolderTreeNodeKind.Drive, name, path) { Parent = _pcRoot });
    }

    /// <summary>一覧で表示している場所に合わせて、ツリーの選択を移す（途中のフォルダは開く）。</summary>
    private async Task SyncTreeAsync(string location)
    {
        int version = ++_treeSyncVersion;
        FolderTreeNode? target = location switch
        {
            QuickAccessLocation => _quickAccessRoot,
            FavoritesLocation => _favoritesRoot,
            HistoryLocation => _historyRoot,
            DrivesLocation => _pcRoot,
            _ => null,
        };
        if (target == null)
        {
            // クイックアクセスの項目から入って、その中にいるあいだは、クイックアクセスの枝でたどる
            string? anchor = TreeAnchor.Choose(_treeAnchor, location, _settings.QuickAccess);
            SetTreeAnchor(anchor);
            if (_selectedNode is { IsFolder: true } selected && SamePath(selected.Location, location)
                && IsInTree(selected) && SameAnchor(QuickAccessAncestor(selected), anchor)) return;
            target = anchor != null
                ? await FindQuickAccessNodeAsync(anchor, location, version)
                : await FindFolderNodeAsync(location, version);
        }
        if (version != _treeSyncVersion) return;
        _treeTarget = target;

        _syncingTree = true;
        try
        {
            if (target != null) target.IsSelected = true;
            else if (_selectedNode != null) _selectedNode.IsSelected = false; // ネットワーク上のフォルダなど、ツリーにない場所
        }
        finally
        {
            _syncingTree = false;
        }

        // 選んだ項目が見える位置までスクロールする（開いたばかりのフォルダは並べ終わってから）
        if (target != null)
            _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () => BringNodeIntoView(target));
    }

    /// <summary>
    /// ツリーの項目を見える位置までスクロールする。
    /// ツリーは画面に見える項目しか作らないので、一番上から順に、各階層でその項目を見える位置に出しながらたどる。
    /// </summary>
    private void BringNodeIntoView(FolderTreeNode target, int attempt = 0)
    {
        if (!IsVisible) return; // 隠れているあいだは何もしない（出てきたときに OnShown から呼ぶ）
        if (target != _treeTarget) return; // もっと新しい場所に移った

        var path = new List<FolderTreeNode>();
        for (var n = target; n != null; n = n.Parent) path.Insert(0, n);

        ItemsControl container = FolderTree;
        foreach (var node in path)
        {
            int index = container.Items.IndexOf(node);
            if (index < 0) return;

            var item = container.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
            if (item == null)
            {
                // まだ作られていない項目は、その階層を並べてから、その階層の並べ方に頼んで作ってもらう
                container.ApplyTemplate();
                container.UpdateLayout();
                if (FindItemsHost(container) is VirtualizingStackPanel host)
                {
                    host.BringIndexIntoViewPublic(index);
                    container.UpdateLayout();
                }
                item = container.ItemContainerGenerator.ContainerFromIndex(index) as TreeViewItem;
                if (item == null)
                {
                    // 子フォルダを読み込み中などで、まだ並べられない。少し後でもう一度試す
                    if (attempt < 10)
                    {
                        _ = Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background,
                            () => BringNodeIntoView(target, attempt + 1));
                    }
                    return;
                }
            }
            container = item;
        }

        var last = (TreeViewItem)container;
        if (last.Template?.FindName("PART_Header", last) is FrameworkElement header) header.BringIntoView();
        else last.BringIntoView();
    }

    private static Panel? FindItemsHost(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is Panel { IsItemsHost: true } panel) return panel;
            // 入れ子の TreeViewItem の中までは探さない
            if (child is TreeViewItem) continue;
            if (FindItemsHost(child) is { } found) return found;
        }
        return null;
    }

    /// <summary>PC の下からフォルダをたどる。途中のフォルダは開いておく。</summary>
    private async Task<FolderTreeNode?> FindFolderNodeAsync(string path, int version)
    {
        await _drivesLoaded;
        string? root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root)) return null;
        var node = _pcRoot.Children.FirstOrDefault(d => SamePath(d.Location, root));
        if (node == null) return null;

        _pcRoot.IsExpanded = true;
        return await WalkDownAsync(node, path[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries), version);
    }

    /// <summary>クイックアクセスの項目（起点）から、その中の path の項目までたどる。項目がなければ PC の枝でたどる</summary>
    private async Task<FolderTreeNode?> FindQuickAccessNodeAsync(string anchor, string path, int version)
    {
        var node = _quickAccessRoot.Children.FirstOrDefault(q => SamePath(q.Location, anchor));
        if (node == null) return await FindFolderNodeAsync(path, version);
        _quickAccessRoot.IsExpanded = true;
        return await WalkDownAsync(node, TreeAnchor.RelativeParts(anchor, path), version);
    }

    /// <summary>node から、フォルダ名の並びのとおりに子を開きながらたどる</summary>
    private async Task<FolderTreeNode?> WalkDownAsync(FolderTreeNode node, IEnumerable<string> parts, int version)
    {
        foreach (var part in parts)
        {
            await node.EnsureLoadedAsync();
            if (version != _treeSyncVersion) return null;
            var child = node.Children.FirstOrDefault(c => string.Equals(c.Name, part, StringComparison.OrdinalIgnoreCase));
            if (child == null) break; // 隠しフォルダの中など。たどれたところまでを選ぶ
            node.IsExpanded = true;
            node = child;
        }
        return node;
    }

    /// <summary>起点を変える。変わったら設定ファイルに保存する（次に起動したときも同じ枝でたどる）</summary>
    private void SetTreeAnchor(string? anchor)
    {
        if (SameAnchor(_treeAnchor, anchor)) return;
        _treeAnchor = anchor;
        _settings.BrowserTreeAnchor = anchor;
        _settings.Save();
    }

    private static bool SameAnchor(string? a, string? b) => a == null ? b == null : b != null && SamePath(a, b);

    /// <summary>項目がクイックアクセスの枝にあれば、その枝の元（クイックアクセスの項目）のフォルダ。PC の枝などなら null</summary>
    private static string? QuickAccessAncestor(FolderTreeNode node)
    {
        for (var n = node; n != null; n = n.Parent)
        {
            if (n.Kind == FolderTreeNodeKind.QuickAccessFolder) return n.Location;
        }
        return null;
    }

    /// <summary>項目が今のツリーにつながっているか（クイックアクセスを作り直して外れた古い項目でないか）</summary>
    private bool IsInTree(FolderTreeNode node)
    {
        var n = node;
        while (n.Parent is { } parent)
        {
            if (!parent.Children.Contains(n)) return false;
            n = parent;
        }
        return n == _quickAccessRoot || n == _pcRoot || n == _favoritesRoot || n == _historyRoot;
    }

    private void FolderTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _selectedNode = e.NewValue as FolderTreeNode;
        if (_syncingTree || _selectedNode is not { } node || node.Kind == FolderTreeNodeKind.Placeholder) return;
        // ツリーで選んだ枝を覚える：クイックアクセスの枝ならその項目を起点に、PC の枝なら起点なし。
        // クイックアクセス・お気に入りそのもの（フォルダでない場所）は起点を変えない
        if (node.IsFolder) SetTreeAnchor(QuickAccessAncestor(node));
        else if (node == _pcRoot) SetTreeAnchor(null);
        // 一覧に合わせてツリーを選び直したときは、移らない（もう表示している）
        if (SamePath(node.Location, _location)) return;

        _upMark = null;
        _scrollToCurrent = true;
        Navigate(node.Location);
    }

    private void TreeItem_Selected(object sender, RoutedEventArgs e)
    {
        // 選んだ項目が見える位置までスクロールする（開いている子フォルダ全体ではなく、項目の行だけ）
        if (!ReferenceEquals(sender, e.OriginalSource) || sender is not TreeViewItem item) return;
        // 開いたばかりのフォルダの中の項目は、まだ並べ終わっていないので、並べ終わってからスクロールする
        Dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Loaded, () =>
        {
            if (item.Template?.FindName("PART_Header", item) is FrameworkElement header) header.BringIntoView();
            else item.BringIntoView();
        });
    }

    // ---------------------------------------------------------------
    // 一覧の表示
    // ---------------------------------------------------------------

    /// <summary>パネルの幅に合わせて、1 行に何個並べるかを決めて行を作り直す。</summary>
    private void RebuildRows()
    {
        double usable = RowList.ActualWidth - ScrollBarWidth - 8;
        _columns = Math.Max(1, (int)(usable / CellWidth));

        var rows = new List<BrowserRow>();
        for (int i = 0; i < _items.Count; i += _columns)
            rows.Add(new BrowserRow(_items.GetRange(i, Math.Min(_columns, _items.Count - i))));
        RowList.ItemsSource = rows;
    }

    private void RowList_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        double usable = RowList.ActualWidth - ScrollBarWidth - 8;
        int columns = Math.Max(1, (int)(usable / CellWidth));
        if (columns != _columns) RebuildRows();
        if (_scrollToCurrent) ScrollToCurrent();
    }

    private System.Windows.Threading.DispatcherTimer? _noticeTimer;

    /// <summary>一覧の下に、少しのあいだだけお知らせを出す。</summary>
    private void ShowNotice(string message)
    {
        NoticeText.Text = message;
        NoticeBar.Visibility = Visibility.Visible;
        _noticeTimer ??= CreateNoticeTimer();
        _noticeTimer.Stop();
        _noticeTimer.Start();
    }

    private System.Windows.Threading.DispatcherTimer CreateNoticeTimer()
    {
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            NoticeBar.Visibility = Visibility.Collapsed;
        };
        return timer;
    }

    // 読んでいる最中のフォルダの名前（読んでいなければ null）と、それが覚えていた一覧の読み直しか
    private string? _listingName;
    private bool _refreshingList;

    // 一度読んだフォルダの一覧
    private readonly FolderListCache _folderLists = new();

    /// <summary>最下部に、裏で行っていること（なければ一覧の数）を出す。</summary>
    private void UpdateStatusBar()
    {
        int folders = _items.Count(i => i.Kind is BrowserItemKind.Folder or BrowserItemKind.Drive);
        int? filteredFrom = BrowserFilter.IsActive(FilterBox.Text) ? _sortedItems.Count : null;
        StatusText.Text = BrowserStatus.Describe(_listingName, _thumbnails.Activity, folders, _items.Count - folders,
            _refreshingList, filteredFrom);
    }

    // ---------------------------------------------------------------
    // 幅の変更
    // ---------------------------------------------------------------

    // パネル全体がウィンドウからはみ出さないよう、ほかの部分の幅を引いた残りを最大にする
    private double MaxWidthFor(ColumnDefinition column)
    {
        var window = Window.GetWindow(this);
        if (window == null) return double.NaN;
        const double activityBar = 44, grips = 10, margin = 40;
        double others = column == TreeColumn ? ListColumn.ActualWidth : TreeColumn.ActualWidth;
        return window.ActualWidth - activityBar - grips - margin - others;
    }

    private void TreeSplitter_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        TreeColumn.Width = new GridLength(BrowserLayout.Clamp(TreeColumn.ActualWidth + e.HorizontalChange,
            BrowserLayout.DefaultTreeWidth, BrowserLayout.MinTreeWidth, MaxWidthFor(TreeColumn)));

    private void EdgeGrip_DragDelta(object sender, System.Windows.Controls.Primitives.DragDeltaEventArgs e) =>
        ListColumn.Width = new GridLength(BrowserLayout.Clamp(ListColumn.ActualWidth + e.HorizontalChange,
            BrowserLayout.DefaultListWidth, BrowserLayout.MinListWidth, MaxWidthFor(ListColumn)));

    private void Splitter_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
    {
        _settings.BrowserTreeWidth = Math.Round(TreeColumn.ActualWidth);
        _settings.BrowserListWidth = Math.Round(ListColumn.ActualWidth);
        _settings.Save();
    }

    // ---------------------------------------------------------------
    // 絞り込み（名前に文字列を含むものだけを出す）
    // ---------------------------------------------------------------

    // 場所を移ったときに文字を消すあいだは、絞り込み直さない（移った先の一覧を読んでから絞り込む）
    private bool _clearingFilter;

    /// <summary>絞り込みを解く（別の場所へ移ったとき）</summary>
    private void ClearFilter()
    {
        if (FilterBox.Text.Length == 0) return;
        _clearingFilter = true;
        FilterBox.Text = "";
        _clearingFilter = false;
    }

    /// <summary>絞り込む文字・大文字小文字の区別を変えたときに、並びを絞り込み直す</summary>
    private void ApplyFilter()
    {
        _items = BrowserFilter.Apply(_sortedItems, FilterBox.Text, _settings.BrowserFilterCaseSensitive);
        RebuildRows();
        UpdateStatusBar();
        // 一覧を読んでいる最中は「読み込み中…」のままにする
        if (_listingName == null || _refreshingList) ShowEmptyMessage();
        if (RowList.Items.Count > 0) RowList.ScrollIntoView(RowList.Items[0]);
    }

    /// <summary>一覧が空のときの説明を出す（空でなければ消す）</summary>
    private void ShowEmptyMessage()
    {
        if (_items.Count > 0) { ShowMessage(null); return; }
        ShowMessage(_sortedItems.Count > 0
            ? $"「{FilterBox.Text.Trim()}」を含むものはありません"
            : _location switch
            {
                QuickAccessLocation => "クイックアクセスにフォルダがありません\nフォルダを右クリックして追加できます",
                FavoritesLocation => "お気に入りがありません\n圧縮ファイルを右クリックするか、読んでいる途中に F キーで追加できます",
                HistoryLocation => _settings.KeepHistory
                    ? "履歴がありません\n開いた圧縮ファイル・フォルダが、開いた順にここに並びます"
                    : "履歴を残さない設定になっています\n（設定ファイルの KeepHistory）",
                _ => "フォルダ・圧縮ファイル・画像がありません",
            });
    }

    private void FilterBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        FilterPlaceholder.Visibility = FilterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ClearFilterButton.Visibility = FilterBox.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (!_clearingFilter) ApplyFilter();
    }

    private void FilterBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when FilterBox.Text.Length > 0:
                // Esc で文字を消す。消えているときにもう一度押したら、画像の操作に戻る
                FilterBox.Text = "";
                e.Handled = true;
                break;
            case Key.Escape:
            case Key.Enter:
                // 絞り込みはそのままで、キーを画像の操作に戻す
                Window.GetWindow(this)?.Focus();
                e.Handled = true;
                break;
        }
    }

    private void ClearFilterButton_Click(object sender, RoutedEventArgs e) => FilterBox.Text = "";

    private void CaseSensitiveToggle_Click(object sender, RoutedEventArgs e)
    {
        _settings.BrowserFilterCaseSensitive = CaseSensitiveToggle.IsChecked == true;
        _settings.Save();
        if (BrowserFilter.IsActive(FilterBox.Text)) ApplyFilter();
    }

    private void ShowMessage(string? message)
    {
        MessageText.Text = message ?? "";
        MessageText.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
    }

    private void RequestThumbnail(BrowserItem item)
    {
        // 画面の拡大率に合わせて、表示の大きさぴったりのピクセル数で作る
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        _thumbnails.Request(item, (int)Math.Ceiling(ThumbnailSize * dpi));
    }

    // ---------------------------------------------------------------
    // 操作
    // ---------------------------------------------------------------

    private void Item_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not BrowserItem item) return;

        // 履歴は、フォルダも中へ移るのではなく開く（前回読んでいたページから）
        if (_location == HistoryLocation && item.Kind is BrowserItemKind.Archive or BrowserItemKind.Folder)
        {
            bool exists = item.Kind == BrowserItemKind.Archive ? File.Exists(item.Path) : Directory.Exists(item.Path);
            if (!exists)
            {
                item.SetError("見つかりません（移動または削除された可能性があります）");
                ShowNotice($"{item.Name} が見つかりません。右クリックで履歴から外せます。");
                return;
            }
            if (FilterBox.IsKeyboardFocusWithin) Window.GetWindow(this)?.Focus();
            OpenRequested?.Invoke(item.Path, null);
            return;
        }

        switch (item.Kind)
        {
            case BrowserItemKind.Drive:
            case BrowserItemKind.Folder:
                // クイックアクセスの一覧から入ったときは、その項目を起点にする
                if (_location == QuickAccessLocation) SetTreeAnchor(item.Path);
                _upMark = null;
                _scrollToCurrent = false;
                Navigate(item.Path);
                break;
            default:
                // 見つからないファイルは開こうとしない（お気に入りに登録したまま移動・削除されたものなど）。
                // 一覧を作った後に消えた場合もあるので、クリックした時点で確かめる。逆に、戻ってきていれば開く
                if (!File.Exists(item.Path))
                {
                    item.SetError("ファイルが見つかりません（移動または削除された可能性があります）");
                    ShowNotice(_location == FavoritesLocation
                        ? $"{item.Name} が見つかりません。右クリックでお気に入りから外せます。"
                        : $"{item.Name} が見つかりません。");
                    break;
                }
                // お気に入りの中から開いたときは、Ctrl＋← / → でお気に入りの並びをたどれるようにする
                IReadOnlyList<string>? siblings = _location == FavoritesLocation
                    // 見つからないものは飛ばす（表紙が壊れているだけのものは、2 枚目以降を読めることがあるので含める）
                    // 絞り込んでいても、お気に入り全体をたどる
                    ? _sortedItems.Where(i => i.Kind == BrowserItemKind.Archive && File.Exists(i.Path)).Select(i => i.Path).ToList()
                    : null;
                // 絞り込みの入力欄にキーが残っていたら、開いた画像をすぐキーでめくれるようにウィンドウに戻す
                if (FilterBox.IsKeyboardFocusWithin) Window.GetWindow(this)?.Focus();
                OpenRequested?.Invoke(item.Path, siblings);
                break;
        }
    }

    private void UpButton_Click(object sender, RoutedEventArgs e) => GoUp();

    private void Panel_MouseUp(object sender, MouseButtonEventArgs e)
    {
        // マウスの「戻る」ボタンで上のフォルダへ
        if (e.ChangedButton == MouseButton.XButton1)
        {
            e.Handled = true;
            GoUp();
        }
    }

    /// <summary>右クリックした項目に合わせてメニューを作る。出す項目がなければメニューを開かない。</summary>
    private void Panel_ContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var menu = ContextMenu;
        menu.Items.Clear();

        object? context = (e.OriginalSource as FrameworkElement)?.DataContext
            ?? (e.OriginalSource as FrameworkContentElement)?.DataContext;
        switch (context)
        {
            case BrowserItem { Kind: BrowserItemKind.Folder or BrowserItemKind.Drive } folder:
                AddQuickAccessItem(menu, folder.Path);
                break;
            case BrowserItem { Kind: BrowserItemKind.Archive } archive:
                AddMenuItem(menu, IsFavorite(archive.Path) ? "お気に入りから外す" : "お気に入りに追加",
                    () => ToggleFavorite(archive.Path));
                break;
            case FolderTreeNode { IsFolder: true } node:
                AddQuickAccessItem(menu, node.Location);
                break;
        }

        // 履歴では、その項目を外す・すべて消す。ツリーの「履歴」からもすべて消せる
        if (context is BrowserItem historyItem && _location == HistoryLocation)
        {
            menu.Items.Insert(0, new Separator());
            var remove = new MenuItem { Header = "履歴から外す" };
            remove.Click += (_, _) => RemoveFromHistory(historyItem.Path);
            menu.Items.Insert(0, remove);
        }

        // お気に入り・クイックアクセスの一覧では、そのものがあるフォルダへ移れるようにする
        if (context is BrowserItem { Kind: not BrowserItemKind.Drive } listed && IsVirtualLocation(_location)
            && Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(listed.Path)) is { } parent
            && Directory.Exists(parent))
        {
            AddMenuItem(menu, "ファイルの場所へ移動", () =>
            {
                _upMark = listed.Path;
                _scrollToCurrent = true;
                Navigate(parent);
            });
        }

        // 圧縮ファイル・画像は、名前や括弧の中（作者名など）で絞り込んで、似た名前のものを探せるようにする
        if (context is BrowserItem { Kind: BrowserItemKind.Archive or BrowserItemKind.Image } file)
            AddFilterItems(menu, file.Name);

        // 圧縮ファイル・画像は、ごみ箱へ移せる（フォルダは消さない）
        if (context is BrowserItem deletable && FileDeletion.CanDelete(deletable.Kind) && File.Exists(deletable.Path))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            AddMenuItem(menu, "ごみ箱へ移動…", () => _ = DeleteFileAsync(deletable));
        }

        // 履歴（一覧の項目・ツリーの「履歴」）では、最後にすべて消す項目を出す
        if (_history.Entries.Count > 0 && (context is BrowserItem && _location == HistoryLocation
                || context is FolderTreeNode { Kind: FolderTreeNodeKind.HistoryRoot }))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            AddMenuItem(menu, "履歴をすべて消す…", ClearHistory);
        }

        if (menu.Items.Count == 0) e.Handled = true;
        else _menuOpen = true;
    }

    /// <summary>
    /// 確かめてから、ファイルをごみ箱へ移す。表示中なら先に閉じてもらう。
    /// 移したら、お気に入りと履歴からも外す（移動して見つからないのとは違い、自分で消したので）。
    /// </summary>
    private async Task DeleteFileAsync(BrowserItem item)
    {
        var owner = Window.GetWindow(this);
        bool isOpen = IsOpenFile?.Invoke(item.Path) == true;
        var answer = MessageBox.Show(owner!, FileDeletion.ConfirmMessage(item.Name, isOpen), "ごみ箱へ移動",
            MessageBoxButton.OKCancel, MessageBoxImage.Question, MessageBoxResult.Cancel);
        if (answer != MessageBoxResult.OK) return;

        if (isOpen && ReleaseFileAsync != null) await ReleaseFileAsync(item.Path);

        var hwnd = owner != null ? new System.Windows.Interop.WindowInteropHelper(owner).Handle : IntPtr.Zero;
        var (result, error) = FileDeletion.MoveToRecycleBin(hwnd, item.Path);
        switch (result)
        {
            case DeleteResult.Canceled:
                return;
            case DeleteResult.Failed:
                ShowNotice($"{item.Name} をごみ箱へ移せませんでした（{error}）");
                return;
        }

        if (_settings.Favorites.RemoveAll(f => SamePath(f, item.Path)) > 0) _settings.Save();
        if (_history.Remove(item.Path)) _history.Save();
        FileDeleted?.Invoke(item.Path);
        ShowNotice($"{item.Name} をごみ箱へ移しました");
        Refresh();
    }

    /// <summary>名前（拡張子を除く）と、名前の中の括弧に囲まれた文字列で絞り込む項目を加える</summary>
    private void AddFilterItems(ContextMenu menu, string fileName)
    {
        var texts = new List<string> { Path.GetFileNameWithoutExtension(fileName) };
        texts.AddRange(BrowserFilter.BracketedParts(fileName));

        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        foreach (var text in texts.Distinct(StringComparer.Ordinal))
        {
            // 長い名前はメニューが横に広がりすぎないよう、途中で切って見せる（絞り込みには全体を使う）
            string shown = text.Length > 40 ? text[..39] + "…" : text;
            AddMenuItem(menu, $"「{shown}」で絞り込む", () => SetFilter(text), literal: true);
        }
    }

    /// <summary>絞り込みの欄に文字を入れて絞り込む</summary>
    private void SetFilter(string text)
    {
        FilterBox.Text = text;
        FilterBox.CaretIndex = text.Length;
    }

    private void AddQuickAccessItem(ContextMenu menu, string path) =>
        AddMenuItem(menu, IsQuickAccess(path) ? "クイックアクセスから外す" : "クイックアクセスに追加",
            () => ToggleQuickAccess(path));

    /// <param name="literal">ファイル名など、"_" をアクセスキーの印として扱わずにそのまま出す</param>
    private static void AddMenuItem(ContextMenu menu, string header, Action action, bool literal = false)
    {
        var item = new MenuItem { Header = literal ? header.Replace("_", "__") : header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }
}
