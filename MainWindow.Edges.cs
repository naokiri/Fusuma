using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Fusuma;

/// <summary>
/// 画面の端から出るもの：左右のパネル・タイトルバー・ステータスバー・ページのスライダー。
/// マウスの位置から何を出すかは <see cref="EdgeRules"/> が決め、ここではそのとおりに画面を変える。
/// </summary>
public partial class MainWindow
{
    // 左：フォルダの一覧など。右：画像の情報など（近づくとアイコンだけを出し、押すと中身を出す）。機能は Add で足す
    private readonly EdgePanel _leftPanel;
    private readonly EdgePanel _rightPanel;

    // タイトルバー：非表示の設定でも、マウスが上端に近いあいだは重ねて出す。
    // 出しているあいだその範囲は Windows のタイトルバーの扱いになり、マウスの動きが届かなくなるので、カーソルの位置を少しおきに見て隠す
    private bool _titleBarHover;
    private readonly DispatcherTimer _titleBarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    // ステータスバー：マウスが下端に近いあいだは、非表示の設定でも出す。離れたら少し待ってから隠す
    private bool _statusBarHover;
    private readonly DispatcherTimer _statusBarHideTimer = new() { Interval = TimeSpan.FromMilliseconds(400) };

    // ページのスライダー：つまみを動かしている間か、プログラムから値を変えている間か
    private bool _pageSliderDragging;
    private bool _pageSliderUpdating;
    // つまみを動かしている間は、少しずつ間引いてページを表示する（全部のページを読み込まないように）
    private readonly DispatcherTimer _pageSliderTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };

    private EdgePanel CreateEdgePanel(EdgeSide side)
    {
        bool left = side == EdgeSide.Left;
        var parts = left
            ? new EdgePanelParts(SidePanelHost, SidePanelSlide, ActivityBar, SidePanelContent, SidePanelContentBorder)
            : new EdgePanelParts(RightPanelHost, RightPanelSlide, RightActivityBar, RightPanelContent, RightPanelContentBorder);
        double iconWidth = (left ? SidePanelHost.ColumnDefinitions[0] : RightPanelHost.ColumnDefinitions[1]).Width.Value;
        return new EdgePanel(side, parts, iconWidth, (Style)FindResource("ActivityButton"),
            isNearEdge: left ? () => false : IsMouseNearRight, returnFocus: () => Focus());
    }

    private void InitializeBars()
    {
        _titleBarHideTimer.Tick += TitleBarHideTimer_Tick;
        _statusBarHideTimer.Tick += StatusBarHideTimer_Tick;
        _pageSliderTimer.Tick += (_, _) => { _pageSliderTimer.Stop(); ShowSliderPage(); };
        PageSlider.AddHandler(Thumb.DragStartedEvent, new DragStartedEventHandler((_, _) => _pageSliderDragging = true));
        PageSlider.AddHandler(Thumb.DragCompletedEvent, new DragCompletedEventHandler((_, _) => PageSlider_DragCompleted()));
    }

    // ---------------------------------------------------------------
    // マウスの位置から、何を出すか
    // ---------------------------------------------------------------

    // ウィンドウの枠を除いた、中身（RootGrid）の範囲で測る
    private EdgeLayout CurrentEdgeLayout() => new(
        RootGrid.ActualWidth, RootGrid.ActualHeight,
        _leftPanel.IsOpen, _leftPanel.Width, _leftPanel.TriggerWidth,
        _rightPanel.IsOpen, _rightPanel.Width, _rightPanel.TriggerWidth,
        StatusBar.ActualHeight + PageBar.ActualHeight);

    private void Window_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        // 画像をドラッグで動かしている途中は出さない
        if (_isPanning) return;
        var p = e.GetPosition(RootGrid);
        var show = EdgeRules.OnMouseMove(p.X, p.Y, CurrentEdgeLayout(),
            titleBarOnHover: TitleBarRules.IsOverlay(_settings) && !IsFullScreen,
            usingSlider: PageBarRules.HoldsEdgePanels(PageBar.IsVisible, PageBar.IsMouseOver, _pageSliderDragging));

        UpdateStatusBarHover(show.Bottom);
        if (show.TitleBar && !_titleBarHover)
        {
            _titleBarHover = true;
            UpdateTitleBar();
            _titleBarHideTimer.Start();
        }
        if (show.Left) _leftPanel.Show();
        if (show.Right) _rightPanel.Show();
    }

    private bool IsMouseNearRight()
    {
        var p = Mouse.GetPosition(RootGrid);
        return IsActive && EdgeRules.IsNearRight(p.X, p.Y, CurrentEdgeLayout());
    }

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

    private void TitleBarHideTimer_Tick(object? sender, EventArgs e)
    {
        // まだ上端の近く（タイトルバーの上を含む。左のパネルの範囲は除く）にいれば、出したままにする。
        // ボタンを押している途中やドラッグで動かしている途中も隠さない
        var p = RootGrid.PointFromScreen(CursorScreenPosition());
        if (EdgeRules.KeepsTitleBar(p.X, p.Y, CurrentEdgeLayout()) || Mouse.LeftButton == MouseButtonState.Pressed && TitleBar.IsMouseOver) return;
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

    /// <summary>マウスが下端に近いなら出し、離れたら少し待ってから隠す</summary>
    private void UpdateStatusBarHover(bool nearBottom)
    {
        if (nearBottom)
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
        var p = Mouse.GetPosition(RootGrid);
        if (IsActive && EdgeRules.IsNearBottom(p.X, p.Y, CurrentEdgeLayout())) return;
        _statusBarHover = false;
        UpdateStatusBarVisibility();
    }

    private void Window_MouseLeave(object sender, MouseEventArgs e)
    {
        if (_statusBarHover) _statusBarHideTimer.Start();
    }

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
}
