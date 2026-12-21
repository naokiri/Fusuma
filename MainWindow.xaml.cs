using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Fusuma;

public partial class MainWindow : Window
{
    private readonly AppSettings _settings;
    private readonly Dictionary<(Key, ModifierKeys), ViewerCommand> _keyMap;

    private IPageSource? _source;
    private PageCache? _cache;

    // 「前 / 次の圧縮ファイル」でたどる一覧（お気に入りから開いたとき）。null なら同じフォルダの並び
    private IReadOnlyList<string>? _siblingArchives;

    // 表示中のページ（読む順）。見開きなら 2 つ
    private int[] _shown = Array.Empty<int>();
    private BitmapSource[] _shownBitmaps = Array.Empty<BitmapSource>();
    private int _loadVersion;
    private int _openVersion;

    // 表示しようとしたページを読み込めなかったときの理由（ステータスバーに出し続ける）
    private string? _pageError;

    // 表示中の画像全体（見開きなら 2 枚を並べた全体）の大きさ（画像ピクセル単位）
    private double _contentWidth;
    private double _contentHeight;

    // 表示倍率（1.0 = 画像の1ピクセルを画面の1ピクセルで表示）
    // 決め方（全体・横幅・縦幅・原寸・指定の倍率）は _settings.ZoomMode に持ち、次に開いた画像にも使う
    private double _zoom = 1.0;

    // ダブルクリックで原寸にする前の決め方（もう一度ダブルクリックしたら戻す）
    private ZoomMode _zoomModeBeforeOriginal = ZoomMode.FitWindow;

    private Point _panStart;
    private Point _panOrigin;
    private bool _isPanning;

    // タッチパッドのように細かく回るホイールでも、一定量たまってから 1 回めくる
    private int _wheelAccumulator;
    private const int WheelStep = 120;

    private WindowState _stateBeforeFullScreen;

    // 左端から出てくるサイドパネル。機能を増やすときは _sidePanels に加える
    private readonly FileBrowserPanel _fileBrowser;
    private readonly TimingLog _timingLog;
    private readonly List<ISidePanel> _sidePanels = new();
    private readonly Dictionary<ISidePanel, Button> _sidePanelButtons = new();
    private ISidePanel? _activeSidePanel;

    // 右端から出てくるパネル（画像の情報など）。近付くとアイコンだけを出し、アイコンを押すと中身を出す
    private readonly ImageInfoPanel _imageInfo = new();
    private readonly Dictionary<ISidePanel, Button> _rightPanelButtons = new();
    private ISidePanel? _activeRightPanel;
    private bool _rightPanelOpen;
    private readonly DispatcherTimer _rightPanelHideTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _sidePanelOpen;
    // ステータスバー：マウスが下端に近いあいだは、非表示の設定でも出す。離れたら少し待ってから隠す
    private bool _statusBarHover;

    // ページのスライダー：つまみを動かしている間か、プログラムから値を変えている間か
    private bool _pageSliderDragging;
    private bool _pageSliderUpdating;
    // つまみを動かしている間は、少しずつ間引いてページを表示する（全部のページを読み込まないように）
    private readonly DispatcherTimer _pageSliderTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly DispatcherTimer _statusBarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    // タイトルバー：非表示の設定でも、マウスが上端に近いあいだは重ねて出す。
    // 出しているあいだその範囲は Windows のタイトルバーの扱いになり、マウスの動きが届かなくなるので、カーソルの位置を少しおきに見て隠す
    private bool _titleBarHover;
    private readonly DispatcherTimer _titleBarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };
    // 開いた圧縮ファイル・フォルダの履歴と、読んでいたページ
    private readonly ReadingHistory _history;
    // 表示中のものの履歴のキー（履歴を残さないもの・設定なら null）
    private string? _historyKey;
    // めくるたびには書かず、めくり終えて少したったら保存する
    private readonly DispatcherTimer _historySaveTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly DispatcherTimer _sidePanelHideTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private static readonly Duration SidePanelSlideDuration = new(TimeSpan.FromMilliseconds(120));

    public MainWindow()
    {
        InitializeComponent();

        // 起動時の引数：開くファイルと、使う設定ファイル（--settings。テスト用の設定をふだんの設定と分けるため）
        var options = StartupOptions.Parse(Environment.GetCommandLineArgs().Skip(1).ToList());
        _settings = AppSettings.Load(options.SettingsPath);
        _keyMap = _settings.BuildKeyMap();
        if (_settings.IsCustomFile)
        {
            // エラーの記録も、ふだんのものと混ざらないよう設定ファイルの隣に置く
            App.ErrorLogPath = Path.Combine(Path.GetDirectoryName(_settings.FilePath)!, "error.log");
        }
        UpdateTitle(null);
        RestoreWindowPlacement();

        // かかった時間の記録（設定ファイルの "WriteTimingLog": true のときだけ書く）
        _timingLog = _settings.CreateTimingLog();
        // 履歴は設定ファイルの隣に置く（テスト用の設定ならテスト用の場所になる）
        _history = ReadingHistory.Load(Path.Combine(Path.GetDirectoryName(_settings.FilePath)!, "history.json"));
        _historySaveTimer.Tick += (_, _) => { _historySaveTimer.Stop(); _history.Save(); };
        _fileBrowser = new FileBrowserPanel(_settings, _history, _timingLog);
        _fileBrowser.OpenRequested += (path, siblings) => OpenPath(path, siblings);
        _fileBrowser.IsOpenFile = IsOpenFile;
        _fileBrowser.ReleaseFileAsync = ReleaseFileAsync;
        _fileBrowser.FileDeleted += OnFileDeleted;
        AddSidePanel(_fileBrowser);
        SelectSidePanel(_sidePanels[0]);
        _sidePanelHideTimer.Tick += SidePanelHideTimer_Tick;
        AddRightPanel(_imageInfo);
        _rightPanelHideTimer.Tick += RightPanelHideTimer_Tick;
        _statusBarHideTimer.Tick += StatusBarHideTimer_Tick;
        _pageSliderTimer.Tick += (_, _) => { _pageSliderTimer.Stop(); ShowSliderPage(); };
        PageSlider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragStartedEvent,
            new System.Windows.Controls.Primitives.DragStartedEventHandler((_, _) => _pageSliderDragging = true));
        PageSlider.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
            new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => PageSlider_DragCompleted()));
        _titleBarHideTimer.Tick += TitleBarHideTimer_Tick;
        TitleIcon.Source = AppIcon.CreateImage(16);
        Viewport.ContextMenu = CreateViewportMenu();
        UpdateStatusBarVisibility();
        UpdateTitleBar();
        StateChanged += (_, _) => { UpdateMaximizeButton(); UpdateMaximizedMargin(); };
        SizeChanged += (_, _) => UpdateMaximizedMargin();
        LocationChanged += (_, _) => UpdateMaximizedMargin();

        // 起動時の引数で開く（「プログラムから開く」や関連付け用）
        if (options.OpenPath is { } openPath)
        {
            Loaded += (_, _) => OpenPath(openPath);
        }
        else
        {
            Loaded += (_, _) => StartWithoutFile();
        }
    }

    // 最小化する前の状態（最小化したまま終了したときは、この状態で保存する）
    private WindowState _lastShownState = WindowState.Normal;

    /// <summary>
    /// 前回終了したときの位置・大きさ・最大化を戻す。
    /// ディスプレイを外したなどで画面の外になっていたら、表示する前に画面の中へ動かす。
    /// </summary>
    private void RestoreWindowPlacement()
    {
        StateChanged += (_, _) =>
        {
            if (WindowState != WindowState.Minimized) _lastShownState = WindowState;
        };
        Closing += (_, _) => SaveWindowPlacement();

        if (_settings.Window is not { IsValid: true } saved) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = saved.Left;
        Top = saved.Top;
        Width = Math.Max(saved.Width, 200);
        Height = Math.Max(saved.Height, 150);

        SourceInitialized += (_, _) =>
        {
            // 位置を画面に収めてから最大化する（最大化は、収めた位置のディスプレイで行われる）
            WindowPlacement.EnsureOnScreen(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            if (saved.Maximized) WindowState = _lastShownState = WindowState.Maximized;
        };
    }

    private void SaveWindowPlacement()
    {
        // 最大化・最小化・全画面のときも、RestoreBounds は通常の状態に戻したときの位置・大きさ
        var bounds = WindowState == WindowState.Normal && WindowStyle != WindowStyle.None
            ? new Rect(Left, Top, ActualWidth, ActualHeight)
            : RestoreBounds;
        if (bounds.IsEmpty) return;

        // 全画面のまま終了したときは、全画面にする前の状態（最大化か通常か）を保存する
        // 最小化のまま終了したときは、最小化する前の状態を保存する
        var state = WindowStyle == WindowStyle.None ? _stateBeforeFullScreen
            : WindowState == WindowState.Minimized ? _lastShownState
            : WindowState;
        _settings.Window = new WindowPlacementSetting
        {
            Left = bounds.Left,
            Top = bounds.Top,
            Width = bounds.Width,
            Height = bounds.Height,
            Maximized = state == WindowState.Maximized,
        };
        _settings.Save();
    }

    /// <summary>タイトルバー。ふだんと別の設定ファイルを使っているときは、それがわかるように出す。</summary>
    private void UpdateTitle(string? displayName)
    {
        string title = displayName != null ? $"{displayName} - Fusuma" : "Fusuma";
        if (_settings.IsCustomFile) title += $"  [設定: {_settings.FilePath}]";
        Title = title;
    }

    // ---------------------------------------------------------------
    // 開く
    // ---------------------------------------------------------------

    /// <summary>
    /// 画像・フォルダ・圧縮ファイルを開く。
    /// siblings は「前 / 次の圧縮ファイル」でたどる一覧（お気に入りから開いたときなど）。null なら同じフォルダの圧縮ファイルをたどる。
    /// </summary>
    private async void OpenPath(string path, IReadOnlyList<string>? siblings = null)
    {
        // 開いて最初のページを表示し終えるまで、フォルダの一覧のサムネイル作りを止める
        // （ネットワークドライブなどで読み込みを取り合って、開くのが遅くならないように）
        _fileBrowser.PauseThumbnails();
        try
        {
            await OpenPathCore(path, siblings);
        }
        finally
        {
            _fileBrowser.ResumeThumbnails();
        }
    }

    private async Task OpenPathCore(string path, IReadOnlyList<string>? siblings)
    {
        // 開いている途中に別のファイルが開かれたら、古いほうの結果は捨てる
        int version = ++_openVersion;
        string name = Path.GetFileName(path.TrimEnd('\\'));
        StatusText.Text = $"開いています… {name}";

        IPageSource source;
        int start;
        long openStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            // 圧縮ファイルの一覧作りは時間がかかることがあるので、画面を固めないよう別スレッドで行う
            var limits = _settings.Limits.ToLoadLimits();
            (source, start) = await Task.Run(() => PageSource.Open(path, limits));
        }
        catch (Exception ex)
        {
            _timingLog.Write("開く", $"合計={TimingLog.Ms(System.Diagnostics.Stopwatch.GetElapsedTime(openStart))} 結果={ex.Message}", path);
            if (version == _openVersion)
                StatusText.Text = $"開けませんでした: {name} ({ex.Message})";
            return;
        }
        var opened = System.Diagnostics.Stopwatch.GetElapsedTime(openStart);
        // 圧縮ファイルは、開く（形式の判定）と中の一覧作りの内訳も書く
        string openDetail = source is ArchivePageSource archive
            ? $"開く={TimingLog.Ms(archive.OpenTime)} 一覧={TimingLog.Ms(archive.ListTime)}({archive.Count}枚)"
            : $"一覧={TimingLog.Ms(opened)}({source.Count}枚)";

        if (version != _openVersion)
        {
            _timingLog.Write("開く", $"{openDetail} 結果=中止(別のファイルを開いたか、閉じたため)", path);
            _ = DisposeInBackground(source);
            return;
        }

        if (source.Count == 0)
        {
            _ = DisposeInBackground(source);
            StatusText.Text = $"画像が見つかりません: {name}";
            return;
        }

        // 履歴にあれば前回読んでいたページから（画像ファイルを指定して開いたときは、その画像から）
        var (historyKey, historyKind) = HistoryKeyOf(source, path);
        int resumedFrom = -1;
        if (historyKey != null && _settings.KeepHistory && (Directory.Exists(path) || PageSource.IsArchive(path))
            && _history.Find(historyKey) is { } previous)
        {
            start = ReadingHistory.ResumeIndex(previous, source.Count, source.GetName);
            if (start > 0) resumedFrom = start;
        }

        CloseCurrent();
        _source = source;
        _siblingArchives = siblings;
        _cache = new PageCache(source, _settings.Limits.CacheBytes);
        _shown = Array.Empty<int>();
        UpdateTitle(source.DisplayName);
        HintText.Visibility = Visibility.Collapsed;
        long showStart = System.Diagnostics.Stopwatch.GetTimestamp();
        _historyKey = _settings.KeepHistory ? historyKey : null;
        await ShowPages(start, backward: false);
        if (_historyKey != null && ReferenceEquals(_source, source))
        {
            int shown = _shown.Length > 0 ? _shown.Min() : start;
            _history.RecordOpen(_historyKey, historyKind, shown, source.GetName(shown), source.Count, DateTime.UtcNow);
            _history.Save();
            _fileBrowser.OnHistoryChanged();
        }
        if (resumedFrom > 0 && ReferenceEquals(_source, source))
            StatusText.Text = $"前回の続き（{resumedFrom + 1} 枚目）から表示しています    {StatusText.Text}";
        if (_timingLog.Enabled)
        {
            _timingLog.Write("開く",
                $"{openDetail} 最初のページ={TimingLog.Ms(System.Diagnostics.Stopwatch.GetElapsedTime(showStart))} " +
                $"合計={TimingLog.Ms(System.Diagnostics.Stopwatch.GetElapsedTime(openStart))} 結果={_pageError ?? "ok"}", path);
        }
    }

    /// <summary>履歴に残すときのキー：圧縮ファイルならそのパス、フォルダならフォルダのパス（画像以外を 1 つだけ開いたときは残さない）</summary>
    private static (string? Key, HistoryKind Kind) HistoryKeyOf(IPageSource source, string openedPath) => source switch
    {
        ArchivePageSource archive => (archive.SourcePath, HistoryKind.Archive),
        FolderPageSource folder when Directory.Exists(openedPath) || ImageLoader.IsImage(openedPath)
            => (Path.TrimEndingDirectorySeparator(folder.SourcePath), HistoryKind.Folder),
        _ => (null, HistoryKind.Folder),
    };

    /// <summary>見ているページを履歴に記録する（保存は少し後でまとめて）</summary>
    private void RememberPosition()
    {
        if (_historyKey == null || _source == null || _shown.Length == 0) return;
        int page = _shown.Min();
        _history.RecordPosition(_historyKey, page, _source.GetName(page), _source.Count);
        if (_history.IsDirty)
        {
            _historySaveTimer.Stop();
            _historySaveTimer.Start();
        }
    }

    /// <summary>
    /// 何も指定せずに起動したとき：履歴の一番新しいものを、前回のページから開く。
    /// 見つからないとき・閉じてから終了していたとき・設定で選んでいるときは、代わりに左のパネルに履歴を出す。
    /// </summary>
    private async void StartWithoutFile()
    {
        if (!_settings.KeepHistory || _history.Entries.Count == 0) return;
        int version = _openVersion;
        if (_history.EntryToReopen(_settings.OpenLastOnStartup) is { } latest)
        {
            // ネットワークドライブが切れていると確かめるのに時間がかかるので、画面を固めないよう別スレッドで
            bool exists = await Task.Run(() => latest.Kind == HistoryKind.Archive ? File.Exists(latest.Path) : Directory.Exists(latest.Path));
            if (version != _openVersion) return; // 待つあいだにドラッグ＆ドロップなどで開かれた・閉じられた
            if (exists)
            {
                OpenPath(latest.Path);
                return;
            }
        }
        _fileBrowser.ShowHistory();
        ShowSidePanel();
    }

    /// <summary>表示中の画像の束を閉じる。読み込み中のページは中止し、閉じ終わるのは待たない。</summary>
    private void CloseCurrent()
    {
        _historyKey = null;
        _cache?.Dispose();
        _cache = null;
        if (_source != null) _closing = DisposeInBackground(_source);
        _source = null;
    }

    // 最後に閉じた画像の束の片付け（ファイルを削除する前に、閉じ終わるのを待つため）
    private Task _closing = Task.CompletedTask;

    // ---------------------------------------------------------------
    // フォルダの一覧からの削除
    // ---------------------------------------------------------------

    /// <summary>そのファイルを表示しているか（開いている圧縮ファイル、または表示中の画像）</summary>
    private bool IsOpenFile(string path) => _source switch
    {
        ArchivePageSource archive => SamePath(archive.SourcePath, path),
        FolderPageSource folder => _shown.Any(i => i < folder.Count && SamePath(folder.GetPath(i), path)),
        _ => false,
    };

    private static bool SamePath(string a, string b) => string.Equals(
        Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>削除する前に、表示中の圧縮ファイルなら閉じて、閉じ終わるまで待つ（開いたままだと消せない）</summary>
    private async Task ReleaseFileAsync(string path)
    {
        if (_source is not ArchivePageSource archive || !SamePath(archive.SourcePath, path)) return;
        ShowNothing();
        await _closing;
    }

    /// <summary>
    /// ファイルをごみ箱へ移したあと。表示中のフォルダの画像なら、フォルダを開き直す
    /// （消した画像を表示していたら次の画像、なければ前の画像から。どちらもなければ何も表示しない）。
    /// </summary>
    private void OnFileDeleted(string path)
    {
        if (_source is not FolderPageSource folder) return;
        int deleted = folder.IndexOf(path);
        if (deleted < 0) return;
        int target = FileDeletion.IndexToShowAfterDelete(deleted, _shown.Length > 0 ? _shown.Min() : 0, folder.Count);
        if (target < 0)
        {
            ShowNothing();
            return;
        }
        OpenPath(folder.GetPath(target));
    }

    /// <summary>表示中のものを閉じて、何も開いていない状態に戻す</summary>
    private void ShowNothing()
    {
        // 読んでいたページと、閉じたこと（次の起動で自動では開かない）を保存する
        if (_settings.KeepHistory) _history.RecordNothingOpen();
        _historySaveTimer.Stop();
        _history.Save();
        CloseCurrent();
        _loadVersion++; // 読み込み中のページは捨てる
        _shown = Array.Empty<int>();
        _shownBitmaps = Array.Empty<BitmapSource>();
        _pageError = null;
        _siblingArchives = null;
        ApplyLayout();
        UpdateImageInfo();
        UpdateTitle(null);
        HintText.Visibility = Visibility.Visible;
        StatusText.Text = "";
        UpdatePageBar();
        _fileBrowser.ClearCurrent();
    }

    /// <summary>閉じる操作。開いている途中のものがあれば、それもやめる</summary>
    private void CloseFile()
    {
        _openVersion++;
        ShowNothing();
    }

    // 圧縮ファイルの Dispose は読み出し中のページの中止を待つことがあるので、UI スレッドを止めないよう別スレッドで行う
    private static Task DisposeInBackground(IPageSource source) =>
        Task.Run(() =>
        {
            try { source.Dispose(); }
            catch { /* 閉じるときの失敗は無視する */ }
        });

    private void ShowOpenDialog()
    {
        var patterns = ImageLoader.Extensions.Concat(PageSource.ArchiveExtensions).Select(e => "*" + e);
        var dialog = new OpenFileDialog
        {
            Filter = "画像・圧縮ファイル|" + string.Join(";", patterns) + "|すべてのファイル|*.*",
        };
        if (dialog.ShowDialog(this) == true)
        {
            OpenPath(dialog.FileName);
        }
    }

    /// <summary>
    /// 次 / 前の圧縮ファイルを開く。お気に入りから開いた場合はお気に入りの並びで、
    /// それ以外は同じフォルダの並びでたどる。
    /// </summary>
    private void OpenSiblingArchive(int delta)
    {
        if (_source is not ArchivePageSource archive) return;

        IReadOnlyList<string> archives;
        if (_siblingArchives != null)
        {
            archives = _siblingArchives;
        }
        else
        {
            try
            {
                archives = PageSource.ListArchivesInFolder(Path.GetDirectoryName(archive.SourcePath)!);
            }
            catch (Exception ex)
            {
                // フォルダが消えた、読む権限がない、など
                StatusText.Text = $"フォルダを読めませんでした ({ex.Message})";
                return;
            }
        }
        int index = archives.ToList().FindIndex(a => string.Equals(a, archive.SourcePath, StringComparison.OrdinalIgnoreCase));
        int next = index + delta;
        if (index < 0 || next < 0 || next >= archives.Count)
        {
            string where = _siblingArchives != null ? "お気に入りに" : "";
            StatusText.Text = delta > 0 ? $"これより後の圧縮ファイルは{where}ありません" : $"これより前の圧縮ファイルは{where}ありません";
            return;
        }
        OpenPath(archives[next], _siblingArchives);
    }

    /// <summary>表示中の圧縮ファイルをお気に入りに入れる / 外す。</summary>
    private void ToggleFavorite()
    {
        if (_source is not ArchivePageSource archive)
        {
            StatusText.Text = "お気に入りに入れられるのは圧縮ファイルだけです";
            return;
        }
        bool added = _fileBrowser.ToggleFavorite(archive.SourcePath);
        UpdateStatus();
        StatusText.Text = (added ? "お気に入りに追加しました    " : "お気に入りから外しました    ") + StatusText.Text;
    }

    // ---------------------------------------------------------------
    // ページの表示・めくり
    // ---------------------------------------------------------------

    /// <summary>
    /// index のページを表示する。見開きのときは、相手のページも決めて 2 枚表示する。
    /// backward が true のときは index を「見開きの後ろ側のページ」として相手を前に探す（前へ戻るとき用）。
    /// </summary>
    private async Task ShowPages(int index, bool backward)
    {
        if (_source == null || _cache == null) return;

        var source = _source;
        var cache = _cache;
        int version = ++_loadVersion;
        index = Math.Clamp(index, 0, source.Count - 1);

        try
        {
            int[] pages = await DecidePages(source, cache, index, backward);
            var bitmaps = await Task.WhenAll(pages.Select(cache.Get));
            if (version != _loadVersion) return; // 素早くめくったときは古い結果を捨てる

            _shown = pages;
            _shownBitmaps = bitmaps;
            RememberPosition();
            UpdateBrowserCurrent();
            UpdateImageInfo();
            UpdatePageBar();
        }
        catch (Exception ex)
        {
            if (version != _loadVersion) return;

            // 壊れた画像があっても、その先へめくれるように位置だけは進めておく
            _shown = new[] { index };
            _shownBitmaps = Array.Empty<BitmapSource>();
            _pageError = ex.Message;
            RememberPosition();
            UpdateBrowserCurrent();
            UpdateImageInfo();
            UpdatePageBar();
            ApplyLayout();
            UpdateStatus();
            cache.SetVisible(index, index);
            return;
        }

        _pageError = null;
        ApplyLayout();
        ApplyZoomMode();

        cache.SetVisible(_shown.Min(), _shown.Max());
    }

    /// <summary>右の「画像の情報」に、今表示しているページを知らせる（開いていれば読み直す）</summary>
    private void UpdateImageInfo()
    {
        var pages = _shown
            .Select((index, i) => new ImageInfoPanel.ShownPage(index,
                i < _shownBitmaps.Length ? _shownBitmaps[i].PixelWidth : 0,
                i < _shownBitmaps.Length ? _shownBitmaps[i].PixelHeight : 0))
            .ToList();
        _imageInfo.SetPages(_source, pages);
    }

    /// <summary>フォルダの一覧に、今表示しているもの（圧縮ファイル、またはフォルダ内の画像）を知らせる。</summary>
    private void UpdateBrowserCurrent()
    {
        switch (_source)
        {
            case ArchivePageSource archive:
                _fileBrowser.SetCurrent(Path.GetDirectoryName(archive.SourcePath)!, archive.SourcePath);
                break;
            case FolderPageSource folder when _shown.Length > 0:
                _fileBrowser.SetCurrent(folder.SourcePath, folder.GetPath(_shown.Min()));
                break;
        }
    }

    private async Task<int[]> DecidePages(IPageSource source, PageCache cache, int index, bool backward)
    {
        if (!_settings.Spread) return new[] { index };

        // 見開きの組み合わせ：
        // ・1 枚目（表紙）は単独
        // ・横長の画像（すでに見開きになっている画像）は単独
        if (!backward)
        {
            if (index == 0 || index + 1 >= source.Count) return new[] { index };
            return await IsPortrait(cache, index) && await IsPortrait(cache, index + 1)
                ? new[] { index, index + 1 }
                : new[] { index };
        }
        else
        {
            if (index - 1 < 1) return new[] { index };
            return await IsPortrait(cache, index - 1) && await IsPortrait(cache, index)
                ? new[] { index - 1, index }
                : new[] { index };
        }
    }

    private static async Task<bool> IsPortrait(PageCache cache, int index)
    {
        try
        {
            var bitmap = await cache.Get(index);
            return bitmap.PixelWidth <= bitmap.PixelHeight;
        }
        catch
        {
            // 読めない画像は相手にしない（単独で表示してエラーを出す）
            return false;
        }
    }

    private void NextPage()
    {
        if (_source == null || _shown.Length == 0) return;
        int last = _shown.Max();
        if (last + 1 < _source.Count) _ = ShowPages(last + 1, backward: false); // 最後のページでは止まる
    }

    private void PreviousPage()
    {
        if (_source == null || _shown.Length == 0) return;
        int first = _shown.Min();
        if (first > 0) _ = ShowPages(first - 1, backward: true); // 最初のページでは止まる
    }

    /// <summary>見開きの組み合わせを 1 枚ずらす。</summary>
    private void Shift(int delta)
    {
        if (_source == null || _shown.Length == 0) return;
        int target = _shown.Min() + delta;
        if (target >= 0 && target < _source.Count) _ = ShowPages(target, backward: false);
    }

    private void ToggleSpread()
    {
        _settings.Spread = !_settings.Spread;
        _settings.Save();
        if (_shown.Length > 0) _ = ShowPages(_shown.Min(), backward: false);
        else UpdateStatus();
    }

    private void ToggleBinding()
    {
        _settings.RightToLeft = !_settings.RightToLeft;
        _settings.Save();
        UpdatePageBar();
        ApplyLayout();
        ApplyZoomMode();
        UpdateStatus();
    }

    /// <summary>表示するページを左右に並べ、全体の大きさを求める。</summary>
    private void ApplyLayout()
    {
        var bitmaps = _shownBitmaps;
        if (bitmaps.Length == 0)
        {
            PageLeft.Source = PageRight.Source = null;
            _contentWidth = _contentHeight = 0;
            return;
        }

        // 右綴じの見開きでは、先のページを右に置く
        var ordered = _settings.RightToLeft && bitmaps.Length == 2 ? bitmaps.Reverse().ToArray() : bitmaps;

        // 2 枚の高さをそろえる（高いほうに合わせる）
        double height = bitmaps.Max(b => b.PixelHeight);
        double dpi = DpiScale;
        _contentWidth = 0;
        _contentHeight = height;

        var images = new[] { PageLeft, PageRight };
        for (int i = 0; i < images.Length; i++)
        {
            if (i < ordered.Length)
            {
                double width = ordered[i].PixelWidth * height / ordered[i].PixelHeight;
                images[i].Source = ordered[i];
                images[i].Width = width / dpi;
                images[i].Height = height / dpi;
                images[i].Visibility = Visibility.Visible;
                _contentWidth += width;
            }
            else
            {
                images[i].Source = null;
                images[i].Visibility = Visibility.Collapsed;
            }
        }
    }

    // ---------------------------------------------------------------
    // 拡大縮小・移動
    // ---------------------------------------------------------------

    /// <summary>モニタの拡大率（125% なら 1.25）</summary>
    private double DpiScale => VisualTreeHelper.GetDpi(this).DpiScaleX;

    /// <summary>
    /// 選んでいる決め方で倍率を求め直し、読み始める位置に置く（ページを替えたとき・決め方を変えたとき）。
    /// 表示領域に収まる向きは真ん中、はみ出す向きは上端と、右綴じなら右端・左綴じなら左端を見せる。
    /// </summary>
    private void ApplyZoomMode()
    {
        if (_contentWidth <= 0) { UpdateStatus(); return; }

        double dpi = DpiScale;
        double zoom = ZoomCalculator.ZoomFor(_settings.ZoomMode, _contentWidth, _contentHeight,
            Viewport.ActualWidth * dpi, Viewport.ActualHeight * dpi, _settings.CustomZoom);
        var pan = ZoomCalculator.Place(_contentWidth / dpi * zoom, _contentHeight / dpi * zoom,
            Viewport.ActualWidth, Viewport.ActualHeight, _settings.RightToLeft);
        SetTransform(zoom, pan);
    }

    /// <summary>決め方を変えて表示し直す。選んだものは設定ファイルに保存する。</summary>
    private void SetZoomMode(ZoomMode mode)
    {
        _settings.ZoomMode = mode;
        _settings.Save();
        ApplyZoomMode();
    }

    /// <summary>倍率と位置をそのまま当てはめる。pan は表示領域の左上から見た画像の左上の位置。</summary>
    private void SetTransform(double zoom, Point pan)
    {
        ZoomTransform.ScaleX = ZoomTransform.ScaleY = zoom;
        PanTransform.X = pan.X;
        PanTransform.Y = pan.Y;
        _zoom = zoom;
        // 縮小表示ではなめらかに、拡大表示ではドットがはっきり見えるようにする
        RenderOptions.SetBitmapScalingMode(PageHost,
            zoom >= 2.0 ? BitmapScalingMode.NearestNeighbor : BitmapScalingMode.HighQuality);
        UpdateStatus();
    }

    /// <summary>
    /// 倍率を変える。表示領域の fixedPoint に見えている所は動かさない。
    /// 変えた倍率は「指定の倍率」として覚え、次のページにも使う。
    /// </summary>
    private void ZoomTo(double zoom, Point fixedPoint, ZoomMode mode)
    {
        if (_contentWidth <= 0) return;
        zoom = ZoomCalculator.Clamp(zoom);
        var pan = ZoomCalculator.ZoomAround(new Point(PanTransform.X, PanTransform.Y), _zoom, zoom, fixedPoint);
        _settings.ZoomMode = mode;
        // ホイールを回すたびには保存しない（終了時に保存する）
        if (mode == ZoomMode.Custom) _settings.CustomZoom = zoom;
        SetTransform(zoom, pan);
    }

    /// <summary>表示領域の真ん中を動かさずに倍率を変える（Ctrl＋ホイール、+ / − キー）</summary>
    private void ZoomAtCenter(double factor)
    {
        var center = new Point(Viewport.ActualWidth / 2, Viewport.ActualHeight / 2);
        ZoomTo(_zoom * factor, center, ZoomMode.Custom);
    }

    /// <summary>メニューに出すキー：割り当てた最初のキー（数字キーの "D1" は "1" と書く）</summary>
    private string KeyText(ViewerCommand command) =>
        _settings.Keys.GetValueOrDefault(command)?.FirstOrDefault() is { } key
            ? System.Text.RegularExpressions.Regex.Replace(key, @"\bD(\d)$", "$1")
            : "";

    /// <summary>画像の上で右クリックしたときに出すメニュー：表示の大きさの決め方と、ステータスバーの表示</summary>
    private ContextMenu CreateViewportMenu()
    {
        var menu = new ContextMenu();
        var items = new Dictionary<ZoomMode, MenuItem>();
        foreach (var (mode, command) in new[]
                 {
                     (ZoomMode.FitWindow, ViewerCommand.FitToWindow),
                     (ZoomMode.FitWidth, ViewerCommand.FitWidth),
                     (ZoomMode.FitHeight, ViewerCommand.FitHeight),
                     (ZoomMode.Original, ViewerCommand.ActualSize),
                     (ZoomMode.Custom, ViewerCommand.CustomZoom),
                 })
        {
            var item = new MenuItem
            {
                IsCheckable = true,
                InputGestureText = KeyText(command),
            };
            item.Click += (_, _) => Execute(command);
            items[mode] = item;
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var statusItem = new MenuItem { IsCheckable = true, InputGestureText = KeyText(ViewerCommand.ToggleStatusBar) };
        statusItem.Click += (_, _) => Execute(ViewerCommand.ToggleStatusBar);
        menu.Items.Add(statusItem);
        var titleItem = new MenuItem { Header = "タイトルバーを表示", IsCheckable = true, InputGestureText = KeyText(ViewerCommand.ToggleTitleBar) };
        titleItem.Click += (_, _) => Execute(ViewerCommand.ToggleTitleBar);
        menu.Items.Add(titleItem);
        menu.Items.Add(new Separator());
        var closeItem = new MenuItem { Header = "閉じる", InputGestureText = KeyText(ViewerCommand.CloseFile) };
        closeItem.Click += (_, _) => Execute(ViewerCommand.CloseFile);
        menu.Items.Add(closeItem);
        menu.Opened += (_, _) =>
        {
            foreach (var (mode, item) in items)
            {
                item.Header = mode == ZoomMode.Custom
                    ? $"{ZoomCalculator.Describe(mode)}（{_settings.CustomZoom * 100:0}%）"
                    : ZoomCalculator.Describe(mode);
                item.IsChecked = mode == _settings.ZoomMode;
            }
            statusItem.Header = IsFullScreen ? "ステータスバーを表示（全画面）" : "ステータスバーを表示";
            statusItem.IsChecked = StatusBarRules.IsPinned(_settings, IsFullScreen);
            // 全画面ではタイトルバーを出さないので、切り替えられない
            titleItem.IsChecked = _settings.ShowTitleBar;
            titleItem.IsEnabled = !IsFullScreen;
            closeItem.IsEnabled = _source != null;
        };
        return menu;
    }

    private void UpdateStatus()
    {
        if (_source == null || _shown.Length == 0) return;

        string pages = _shown.Length == 2
            ? $"{_shown[0] + 1}-{_shown[1] + 1} / {_source.Count}"
            : $"{_shown[0] + 1} / {_source.Count}";
        string names = string.Join(" | ", _shown.Select(_source.GetName));
        // お気に入りの圧縮ファイルには星を付ける
        if (_source is ArchivePageSource archive && _fileBrowser.IsFavorite(archive.SourcePath)) pages = "★ " + pages;
        if (_pageError != null)
        {
            StatusText.Text = $"{pages}    {names}    読み込めませんでした: {_pageError}";
            return;
        }
        string size = _shownBitmaps.Length == 1 ? $"{_shownBitmaps[0].PixelWidth} × {_shownBitmaps[0].PixelHeight}    " : "";
        string mode = _settings.Spread ? (_settings.RightToLeft ? "見開き（右綴じ）" : "見開き（左綴じ）") : "単ページ";

        string zoomMode = _settings.ZoomMode == ZoomMode.Custom ? "" : $"（{ZoomCalculator.Describe(_settings.ZoomMode)}）";

        StatusText.Text = $"{pages}    {names}    {size}{_zoom * 100:0}%{zoomMode}    {mode}";
    }

    private void Viewport_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // ウィンドウに合わせる決め方なら合わせ直す（原寸・指定の倍率はそのまま）
        if (_settings.ZoomMode is ZoomMode.FitWindow or ZoomMode.FitWidth or ZoomMode.FitHeight) ApplyZoomMode();
    }

    private void Viewport_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        e.Handled = true;

        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            // Ctrl＋ホイールは表示領域の真ん中を動かさずにズーム
            ZoomAtCenter(e.Delta > 0 ? ZoomCalculator.Step : 1 / ZoomCalculator.Step);
            return;
        }

        // ホイールは拡大中も含めて常にめくりに使う（下で次、上で前）
        if (Math.Sign(e.Delta) != Math.Sign(_wheelAccumulator)) _wheelAccumulator = 0;
        _wheelAccumulator += e.Delta;
        if (_wheelAccumulator <= -WheelStep)
        {
            _wheelAccumulator = 0;
            NextPage();
        }
        else if (_wheelAccumulator >= WheelStep)
        {
            _wheelAccumulator = 0;
            PreviousPage();
        }
    }

    private void Viewport_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            // ダブルクリックで原寸 ⇔ 元の決め方 を切り替え（原寸にするときはクリックした所を動かさない）
            if (_contentWidth <= 0) return;
            if (_settings.ZoomMode != ZoomMode.Original)
            {
                _zoomModeBeforeOriginal = _settings.ZoomMode;
                ZoomTo(1.0, e.GetPosition(Viewport), ZoomMode.Original);
                _settings.Save();
            }
            else
            {
                SetZoomMode(_zoomModeBeforeOriginal);
            }
            return;
        }

        _isPanning = true;
        _panStart = e.GetPosition(Viewport);
        _panOrigin = new Point(PanTransform.X, PanTransform.Y);
        Viewport.CaptureMouse();
        Cursor = Cursors.SizeAll;
    }

    private void Viewport_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_isPanning) return;
        var pos = e.GetPosition(Viewport);
        PanTransform.X = _panOrigin.X + (pos.X - _panStart.X);
        PanTransform.Y = _panOrigin.Y + (pos.Y - _panStart.Y);
    }

    private void Viewport_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (!_isPanning) return;
        _isPanning = false;
        Viewport.ReleaseMouseCapture();
        Cursor = null;
    }

    // ---------------------------------------------------------------
    // サイドパネル（左端にマウスを近付けると出てきて、離れると隠れる）
    // ---------------------------------------------------------------

    /// <summary>サイドパネルに機能を加え、左の列にそのボタンを並べる。</summary>
    private void AddSidePanel(ISidePanel panel)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ActivityButton"),
            Content = panel.Glyph,
            ToolTip = panel.Title,
        };
        button.Click += (_, _) => SelectSidePanel(panel);
        _sidePanels.Add(panel);
        _sidePanelButtons[panel] = button;
        ActivityBar.Children.Add(button);
    }

    private void SelectSidePanel(ISidePanel panel)
    {
        _activeSidePanel = panel;
        SidePanelContent.Content = panel.View;
        foreach (var (p, button) in _sidePanelButtons)
        {
            bool selected = p == panel;
            button.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x4A, 0x8F, 0xD9)) : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        }
        if (_sidePanelOpen) panel.OnShown();
    }

    private void ShowSidePanel()
    {
        _sidePanelHideTimer.Stop();
        if (_sidePanelOpen) return;
        _sidePanelOpen = true;
        var animation = new DoubleAnimation(0, SidePanelSlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (SidePanelHost.Visibility != Visibility.Visible)
        {
            // 隠れていたときは、パネルの幅だけ左から出てくる（幅は中の機能によって変わる）
            SidePanelHost.Visibility = Visibility.Visible;
            SidePanelHost.UpdateLayout();
            animation.From = -SidePanelHost.ActualWidth;
        }
        SidePanelSlide.BeginAnimation(TranslateTransform.XProperty, animation);
        _activeSidePanel?.OnShown();
    }

    private void HideSidePanel()
    {
        if (!_sidePanelOpen) return;
        _sidePanelOpen = false;
        // 絞り込みの入力欄にキーが残っていると、隠れた後にキーで画像を操作できないので、ウィンドウに戻す
        if (SidePanelHost.IsKeyboardFocusWithin) Focus();
        double width = SidePanelHost.ActualWidth > 0 ? SidePanelHost.ActualWidth : 384;
        var animation = new DoubleAnimation(-width, SidePanelSlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        animation.Completed += (_, _) =>
        {
            // 隠し終わったら描画もしない（その間にもう一度出てきていたらそのまま）
            if (!_sidePanelOpen) SidePanelHost.Visibility = Visibility.Collapsed;
        };
        SidePanelSlide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    /// <summary>
    /// マウスがウィンドウの左端からこの幅（機能のアイコンの列の 2 倍）以内に入ったら、サイドパネルを出す。
    /// 透明な帯を置く方法だと、その帯の上でホイールでのめくりや画像のドラッグができなくなるので、
    /// ウィンドウ全体でマウスの位置を見て判定する。
    /// </summary>
    private double SidePanelOpenDistance => SidePanelHost.ColumnDefinitions[0].Width.Value * 2;

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // 画像をドラッグで動かしている途中は出さない
        if (_isPanning) return;
        // ウィンドウの枠を除いた、中身の範囲で測る
        if (Content is not FrameworkElement root) return;
        var position = e.GetPosition(root);
        double x = position.X;
        UpdateStatusBarHover(position, root);
        UpdateTitleBarHover(position, root);
        // ページのスライダーを操作しているときは、端へ動かしても左右のパネルを出さない
        if (PageBarRules.HoldsEdgePanels(PageBar.IsVisible, PageBar.IsMouseOver, _pageSliderDragging)) return;
        if (!_sidePanelOpen && x <= SidePanelOpenDistance) ShowSidePanel();
        if (!_rightPanelOpen && x >= root.ActualWidth - RightPanelOpenDistance) ShowRightPanel();
    }

    private void SidePanelHost_MouseEnter(object sender, MouseEventArgs e) => _sidePanelHideTimer.Stop();

    // マウスが少しはみ出しただけで隠れないよう、少し待ってから隠す
    private void SidePanelHost_MouseLeave(object sender, MouseEventArgs e) => _sidePanelHideTimer.Start();

    private void SidePanelHideTimer_Tick(object? sender, EventArgs e)
    {
        _sidePanelHideTimer.Stop();
        // パネル内のスクロールバーをつまんだまま外に出た場合などは、離すまで隠さない
        // 右クリックメニューを開いているあいだも隠さない（メニューはパネルの外の別ウィンドウなので、マウスが離れたように見える）
        if (SidePanelHost.IsMouseOver || _activeSidePanel?.HoldOpen == true
            || Mouse.Captured is DependencyObject captured && SidePanelHost.IsAncestorOf(captured))
        {
            _sidePanelHideTimer.Start();
            return;
        }
        HideSidePanel();
    }

    // ---------------------------------------------------------------
    // 右端のパネル（右端にマウスを近付けるとアイコンが出て、アイコンを押すと中身が出る。離れると隠れる）
    // ---------------------------------------------------------------

    /// <summary>マウスがウィンドウの右端からこの幅（アイコンの列の 2 倍）以内に入ったら、アイコンを出す</summary>
    private double RightPanelOpenDistance => RightPanelHost.ColumnDefinitions[1].Width.Value * 2;

    private void AddRightPanel(ISidePanel panel)
    {
        var button = new Button
        {
            Style = (Style)FindResource("ActivityButton"),
            Content = panel.Glyph,
            ToolTip = panel.Title,
        };
        button.Click += (_, _) => ToggleRightPanel(panel);
        _rightPanelButtons[panel] = button;
        RightActivityBar.Children.Add(button);
    }

    /// <summary>アイコンを押したとき：その機能の中身を出す。出ているものをもう一度押したら閉じる</summary>
    private void ToggleRightPanel(ISidePanel panel)
    {
        bool open = _activeRightPanel != panel || RightPanelContentBorder.Visibility != Visibility.Visible;
        _activeRightPanel = open ? panel : null;
        RightPanelContent.Content = open ? panel.View : null;
        RightPanelContentBorder.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (p, button) in _rightPanelButtons)
        {
            bool selected = open && p == panel;
            // 右端の列なので、選んでいる印は右側に出す
            button.BorderThickness = new Thickness(0, 0, 2, 0);
            button.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x4A, 0x8F, 0xD9)) : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        }
        if (open)
        {
            // 中身を出して大きさが決まってから、情報を読む
            RightPanelHost.UpdateLayout();
            panel.OnShown();
        }
    }

    private void ShowRightPanel()
    {
        _rightPanelHideTimer.Stop();
        if (_rightPanelOpen) return;
        _rightPanelOpen = true;
        var animation = new DoubleAnimation(0, SidePanelSlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (RightPanelHost.Visibility != Visibility.Visible)
        {
            // 最初はアイコンの列だけ。隠れた位置から出す
            RightPanelHost.Visibility = Visibility.Visible;
            RightPanelHost.UpdateLayout();
            animation.From = RightPanelHost.ActualWidth;
        }
        RightPanelSlide.BeginAnimation(TranslateTransform.XProperty, animation);
        // アイコンの列に触れずに右端から離れたときも隠れるよう、ここから見張る（列に入れば止まる）
        _rightPanelHideTimer.Start();
    }

    private void HideRightPanel()
    {
        if (!_rightPanelOpen) return;
        _rightPanelOpen = false;
        if (RightPanelHost.IsKeyboardFocusWithin) Focus();
        double width = RightPanelHost.ActualWidth > 0 ? RightPanelHost.ActualWidth : 404;
        var animation = new DoubleAnimation(width, SidePanelSlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        animation.Completed += (_, _) =>
        {
            if (_rightPanelOpen) return; // その間にもう一度出てきていたらそのまま
            // 次に近付いたときは、またアイコンだけを出す
            RightPanelHost.Visibility = Visibility.Collapsed;
            if (_activeRightPanel is { } active) ToggleRightPanel(active);
        };
        RightPanelSlide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    private void RightPanelHost_MouseEnter(object sender, MouseEventArgs e) => _rightPanelHideTimer.Stop();

    private void RightPanelHost_MouseLeave(object sender, MouseEventArgs e) => _rightPanelHideTimer.Start();

    private void RightPanelHideTimer_Tick(object? sender, EventArgs e)
    {
        _rightPanelHideTimer.Stop();
        // スクロールバーをつまんでいる間や、右クリックメニューを開いている間は隠さない
        // まだ右端の近く（ウィンドウの中）にいれば隠さない
        bool nearEdge = Content is FrameworkElement root && IsActive
            && Mouse.GetPosition(root) is var p
            && p.X >= root.ActualWidth - RightPanelOpenDistance && p.X <= root.ActualWidth
            && p.Y >= 0 && p.Y <= root.ActualHeight;
        if (RightPanelHost.IsMouseOver || nearEdge || _activeRightPanel?.HoldOpen == true
            || Mouse.Captured is DependencyObject captured && RightPanelHost.IsAncestorOf(captured))
        {
            _rightPanelHideTimer.Start();
            return;
        }
        HideRightPanel();
    }

    // ---------------------------------------------------------------
    // キーボード・ドラッグ＆ドロップ・ウィンドウ
    // ---------------------------------------------------------------

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Alt を押しているときは e.Key が System になり、本当のキーは SystemKey に入る
        // 文字を入力しているあいだ（フォルダの一覧の絞り込みなど）は、キーを入力に使う
        if (Keyboard.FocusedElement is TextBox) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var modifiers = Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Shift | ModifierKeys.Alt);

        if (!_keyMap.TryGetValue((key, modifiers), out var command)) return;
        e.Handled = true;
        Execute(command);
    }

    private void Execute(ViewerCommand command)
    {
        switch (command)
        {
            case ViewerCommand.Open: ShowOpenDialog(); break;
            case ViewerCommand.CloseFile: CloseFile(); break;
            case ViewerCommand.NextPage: NextPage(); break;
            case ViewerCommand.PreviousPage: PreviousPage(); break;
            case ViewerCommand.FirstPage: if (_source != null) _ = ShowPages(0, backward: false); break;
            case ViewerCommand.LastPage: if (_source != null) _ = ShowPages(_source.Count - 1, backward: true); break;
            case ViewerCommand.ShiftForward: Shift(1); break;
            case ViewerCommand.ShiftBackward: Shift(-1); break;
            case ViewerCommand.NextArchive: OpenSiblingArchive(1); break;
            case ViewerCommand.PreviousArchive: OpenSiblingArchive(-1); break;
            case ViewerCommand.ToggleSpread: ToggleSpread(); break;
            case ViewerCommand.ToggleBinding: ToggleBinding(); break;
            case ViewerCommand.ZoomIn: ZoomAtCenter(ZoomCalculator.Step); break;
            case ViewerCommand.ZoomOut: ZoomAtCenter(1 / ZoomCalculator.Step); break;
            case ViewerCommand.FitToWindow: SetZoomMode(ZoomMode.FitWindow); break;
            case ViewerCommand.FitWidth: SetZoomMode(ZoomMode.FitWidth); break;
            case ViewerCommand.FitHeight: SetZoomMode(ZoomMode.FitHeight); break;
            case ViewerCommand.ActualSize: SetZoomMode(ZoomMode.Original); break;
            case ViewerCommand.CustomZoom: SetZoomMode(ZoomMode.Custom); break;
            case ViewerCommand.ToggleFullScreen: ToggleFullScreen(); break;
            case ViewerCommand.ToggleStatusBar:
                StatusBarRules.Toggle(_settings, IsFullScreen);
                _settings.Save();
                UpdateStatusBarVisibility();
                break;
            case ViewerCommand.ToggleTitleBar:
                if (IsFullScreen) break;
                _settings.ShowTitleBar = !_settings.ShowTitleBar;
                _settings.Save();
                UpdateTitleBar();
                break;
            case ViewerCommand.ToggleFavorite: ToggleFavorite(); break;
            case ViewerCommand.ExitFullScreenOrClose:
                if (WindowStyle == WindowStyle.None) ToggleFullScreen();
                else Close();
                break;
        }
    }

    private void ToggleFullScreen()
    {
        if (WindowStyle == WindowStyle.None)
        {
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, _windowChrome);
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = _stateBeforeFullScreen;
            UpdateStatusBarVisibility();
            UpdateTitleBar();
            UpdateMaximizedMargin();
        }
        else
        {
            _stateBeforeFullScreen = WindowState;
            // 最大化中にスタイルを変えるとタスクバーが残るので、一度通常に戻してから最大化する
            WindowState = WindowState.Normal;
            // 全画面のあいだは自前の枠をやめる（タスクバーまで覆う、今までの全画面の動きのままにする）
            _windowChrome ??= System.Windows.Shell.WindowChrome.GetWindowChrome(this);
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, null);
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowState = WindowState.Maximized;
            UpdateStatusBarVisibility();
            UpdateTitleBar();
            UpdateMaximizedMargin();
        }
    }

    private bool IsFullScreen => WindowStyle == WindowStyle.None;

    // 全画面のあいだ外しておく、自前の枠の設定
    private System.Windows.Shell.WindowChrome? _windowChrome;

    // ---------------------------------------------------------------
    // タイトルバー（自前で描く。表示する設定なら画像の上に場所を取り、非表示なら上端にマウスが近づいたときだけ重ねて出す）
    // ---------------------------------------------------------------

    private void UpdateTitleBar()
    {
        bool visible = TitleBarRules.IsVisible(_settings, IsFullScreen, _titleBarHover);
        // 表示する設定のときは 0 行目に置いて場所を取る。非表示の設定のときは画像の行の上端に重ねる
        Grid.SetRow(TitleBar, TitleBarRules.IsOverlay(_settings) ? 1 : 0);
        TitleBar.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        // 出しているあいだだけ、その範囲を Windows のタイトルバーとして扱う（ドラッグで移動など）
        if (System.Windows.Shell.WindowChrome.GetWindowChrome(this) is { } chrome)
            chrome.CaptionHeight = visible ? TitleBarRules.Height : 0;
        UpdateMaximizeButton();
    }

    private void UpdateMaximizeButton()
    {
        bool maximized = WindowState == WindowState.Maximized;
        MaximizeButton.Content = maximized ? "\uE923" : "\uE922";
        MaximizeButton.ToolTip = maximized ? "元に戻す" : "最大化";
        System.Windows.Automation.AutomationProperties.SetName(MaximizeButton, (string)MaximizeButton.ToolTip);
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => SystemCommands.MinimizeWindow(this);

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
    {
        if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
        else SystemCommands.MaximizeWindow(this);
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void UpdateTitleBarHover(Point p, FrameworkElement root)
    {
        if (_titleBarHover || _settings.ShowTitleBar || IsFullScreen) return;
        if (!TitleBarRules.ShouldShow(p.X, p.Y, root.ActualWidth, root.ActualHeight, LeftPanelZone, RightPanelZone)) return;
        _titleBarHover = true;
        UpdateTitleBar();
        _titleBarHideTimer.Start();
    }

    // 左右のパネルの範囲。まだ出ていないときも、近づくとパネルが出てくる幅は含める
    private double LeftPanelZone => Math.Max(_sidePanelOpen ? SidePanelHost.ActualWidth : 0, SidePanelOpenDistance);
    private double RightPanelZone => Math.Max(_rightPanelOpen ? RightPanelHost.ActualWidth : 0, RightPanelOpenDistance);

    private void TitleBarHideTimer_Tick(object? sender, EventArgs e)
    {
        // まだ上端の近く（タイトルバーの上を含む。左のパネルの範囲は除く）にいれば、出したままにする。
        // ボタンを押している途中やドラッグで動かしている途中も隠さない
        var p = RootGrid.PointFromScreen(CursorScreenPosition());
        bool near = TitleBarRules.ShouldKeep(p.X, p.Y, RootGrid.ActualWidth, RootGrid.ActualHeight, LeftPanelZone);
        if (near || Mouse.LeftButton == MouseButtonState.Pressed && TitleBar.IsMouseOver) return;
        _titleBarHideTimer.Stop();
        _titleBarHover = false;
        UpdateTitleBar();
    }

    private static Point CursorScreenPosition() =>
        GetCursorPos(out var p) ? new Point(p.X, p.Y) : new Point(double.NaN, double.NaN);

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct NativePoint { public int X, Y; }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out NativePoint point);

    /// <summary>
    /// 最大化したときは、枠の太さだけ画面の外へはみ出すので、その分だけ内側に余白を入れる（作業領域とウィンドウの位置から測る）。
    /// 全画面のときは自前の枠を外しているので、余白は入れない
    /// </summary>
    private void UpdateMaximizedMargin()
    {
        var margin = new Thickness(0);
        if (WindowState == WindowState.Maximized && !IsFullScreen
            && WindowPlacement.GetWindowAndWorkArea(new System.Windows.Interop.WindowInteropHelper(this).Handle) is { } rects)
        {
            var (left, top, right, bottom) = TitleBarRules.Overhang(rects.Window, rects.Work);
            var dpi = VisualTreeHelper.GetDpi(this);
            margin = new Thickness(left / dpi.DpiScaleX, top / dpi.DpiScaleY, right / dpi.DpiScaleX, bottom / dpi.DpiScaleY);
        }
        if (RootGrid.Margin != margin) RootGrid.Margin = margin;
    }

    // ---------------------------------------------------------------
    // ステータスバー（通常・全画面で別々に表示・非表示を覚える。非表示でも下端にマウスが近づくと出す）
    // ---------------------------------------------------------------

    private void UpdateStatusBarVisibility()
    {
        // 隠すときは Hidden にして高さを残す（下端に近いかを、ステータスバーとスライダーの高さで測るため）
        StatusBar.Visibility = StatusBarRules.IsVisible(_settings, IsFullScreen, _statusBarHover) ? Visibility.Visible : Visibility.Hidden;
        PageBar.Visibility = PageBarRules.IsVisible(_source?.Count ?? 0, _statusBarHover, _pageSliderDragging) ? Visibility.Visible : Visibility.Hidden;
    }

    // ステータスバーが常に表示されていても、スライダーは下端に近づいたときだけ出す
    private bool IsMouseNearBottom(Point p, FrameworkElement root) =>
        StatusBarRules.IsNearBottom(p.X, p.Y, root.ActualWidth, root.ActualHeight, StatusBar.ActualHeight + PageBar.ActualHeight);

    // ---------------------------------------------------------------
    // ページのスライダー（端から端まで一気にページを移る）
    // ---------------------------------------------------------------

    /// <summary>スライダーを、表示中のページに合わせる（つまみを動かしている間は動かさない）</summary>
    private void UpdatePageBar()
    {
        int count = _source?.Count ?? 0;
        // 右綴じなら、右端が最初のページ（本と同じ向き）
        PageSlider.IsDirectionReversed = _settings.RightToLeft;
        if (!_pageSliderDragging && count > 0 && _shown.Length > 0)
        {
            _pageSliderUpdating = true;
            PageSlider.Maximum = Math.Max(0, count - 1);
            PageSlider.Value = _shown.Min();
            _pageSliderUpdating = false;
            PageBarText.Text = PageBarRules.Label(_shown.Min(), _shown.Length, count);
        }
        else if (count == 0)
        {
            PageBarText.Text = "";
        }
        UpdateStatusBarVisibility();
    }

    private void PageSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_pageSliderUpdating || _source == null) return;
        int target = PageBarRules.ToIndex(e.NewValue, _source.Count);
        PageBarText.Text = PageBarRules.Label(target, 1, _source.Count);
        if (_pageSliderDragging)
        {
            // 動かしている間は間引く。止まったら（または離したら）表示する
            if (!_pageSliderTimer.IsEnabled) _pageSliderTimer.Start();
        }
        else
        {
            ShowSliderPage(); // クリックで飛んだとき
        }
    }

    private void PageSlider_DragCompleted()
    {
        _pageSliderDragging = false;
        _pageSliderTimer.Stop();
        ShowSliderPage();
        // 下端から離れたところで離したら、少し待って隠す
        if (_statusBarHover && !_statusBarHideTimer.IsEnabled) _statusBarHideTimer.Start();
        UpdateStatusBarVisibility();
    }

    private void ShowSliderPage()
    {
        if (_source == null) return;
        int target = PageBarRules.ToIndex(PageSlider.Value, _source.Count);
        if (_shown.Length > 0 && _shown.Min() == target) return;
        _ = ShowPages(target, backward: false);
    }

    private void UpdateStatusBarHover(Point p, FrameworkElement root)
    {
        if (IsMouseNearBottom(p, root))
        {
            _statusBarHideTimer.Stop();
            if (_statusBarHover) return;
            _statusBarHover = true;
            UpdateStatusBarVisibility();
        }
        else if (_statusBarHover && !_statusBarHideTimer.IsEnabled)
        {
            _statusBarHideTimer.Start();
        }
    }

    private void StatusBarHideTimer_Tick(object? sender, EventArgs e)
    {
        _statusBarHideTimer.Stop();
        if (_pageSliderDragging) return; // つまみを動かしている間は隠さない（離したときに改めて待つ）
        // 待つあいだに下端へ戻っていたら隠さない
        if (Content is FrameworkElement root && IsActive && IsMouseNearBottom(Mouse.GetPosition(root), root)) return;
        _statusBarHover = false;
        UpdateStatusBarVisibility();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_statusBarHover) _statusBarHideTimer.Start();
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths)
        {
            OpenPath(paths[0]);
        }
    }

    private void Window_Closed(object? sender, EventArgs e)
    {
        // 読み込み中のページは中止する。閉じ終わるのは待たない（アプリの終了と一緒に片付く）
        CloseCurrent();
        _historySaveTimer.Stop();
        _history.Save();
    }
}
