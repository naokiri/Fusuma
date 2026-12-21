using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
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

    private readonly FileBrowserPanel _fileBrowser;
    private readonly ImageInfoPanel _imageInfo = new();
    private readonly TimingLog _timingLog;

    // 開いた圧縮ファイル・フォルダの履歴と、読んでいたページ
    private readonly ReadingHistory _history;
    // 表示中のものの履歴のキー（履歴を残さないもの・設定なら null）
    private string? _historyKey;
    // めくるたびには書かず、めくり終えて少したったら保存する
    private readonly DispatcherTimer _historySaveTimer = new() { Interval = TimeSpan.FromSeconds(3) };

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
        _leftPanel = CreateEdgePanel(EdgeSide.Left);
        _leftPanel.Add(_fileBrowser);
        _leftPanel.Select(_fileBrowser);
        _rightPanel = CreateEdgePanel(EdgeSide.Right);
        _rightPanel.Add(_imageInfo);
        InitializeBars();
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
        _leftPanel.Show();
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
