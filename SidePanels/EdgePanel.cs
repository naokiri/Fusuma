using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Fusuma;

public enum EdgeSide
{
    Left,
    Right,
}

/// <summary>EdgePanel が動かす画面の部品（XAML に置いたもの）</summary>
/// <param name="Host">パネル全体。画像の上に重ねて置く</param>
/// <param name="Slide">Host の RenderTransform。端の外から滑り込ませる</param>
/// <param name="Icons">機能のアイコンを並べる列</param>
/// <param name="Content">選んだ機能の中身を入れるところ</param>
/// <param name="ContentBorder">Content の枠（中身を出さないときは畳む）</param>
public sealed record EdgePanelParts(
    FrameworkElement Host, TranslateTransform Slide, Panel Icons, ContentControl Content, FrameworkElement ContentBorder);

/// <summary>
/// 画面の左右の端から滑り出てくるパネル。機能のアイコンの列と、選んだ機能の中身を持つ。
/// ・左：いつも、選んだ機能の中身まで出す
/// ・右：近づくとアイコンの列だけを出し、アイコンを押すと中身を出す（もう一度押すと畳む。隠れたら畳む）
/// いつ出すかは <see cref="EdgeRules"/> が決め、ここは出す・隠す動きと、離れてから隠すまでの待ちを受け持つ。
/// </summary>
public sealed class EdgePanel
{
    private static readonly Duration SlideDuration = new(TimeSpan.FromMilliseconds(120));
    private static readonly TimeSpan HideDelay = TimeSpan.FromMilliseconds(250);

    private readonly EdgeSide _side;
    private readonly EdgePanelParts _parts;
    private readonly double _iconWidth;
    private readonly Style? _iconStyle;
    private readonly Func<bool> _isNearEdge;
    private readonly Action _returnFocus;
    private readonly Dictionary<ISidePanel, Button> _buttons = new();
    private readonly DispatcherTimer _hideTimer = new() { Interval = HideDelay };
    private ISidePanel? _active;

    /// <param name="iconWidth">アイコンの列の幅</param>
    /// <param name="isNearEdge">マウスがまだ端の近くにいるか（true のあいだは隠さない）</param>
    /// <param name="returnFocus">隠すときにパネルの中にキーのフォーカスがあったら、ウィンドウに戻す</param>
    public EdgePanel(EdgeSide side, EdgePanelParts parts, double iconWidth, Style? iconStyle,
        Func<bool> isNearEdge, Action returnFocus)
    {
        _side = side;
        _parts = parts;
        _iconWidth = iconWidth;
        _iconStyle = iconStyle;
        _isNearEdge = isNearEdge;
        _returnFocus = returnFocus;
        _hideTimer.Tick += HideTimer_Tick;
        parts.Host.MouseEnter += (_, _) => _hideTimer.Stop();
        // マウスが少しはみ出しただけで隠れないよう、少し待ってから隠す
        parts.Host.MouseLeave += (_, _) => _hideTimer.Start();
    }

    /// <summary>出ているか（滑って隠れる途中は false）</summary>
    public bool IsOpen { get; private set; }

    public double Width => _parts.Host.ActualWidth;

    /// <summary>
    /// マウスがウィンドウの端からこの幅（アイコンの列の 2 倍）以内に入ったら出す。
    /// 透明な帯を置く方法だと、その帯の上でホイールでのめくりや画像のドラッグができなくなるので、
    /// ウィンドウ全体でマウスの位置を見て判定する。
    /// </summary>
    public double TriggerWidth => _iconWidth * 2;

    // 右のパネルは、アイコンを押すまで中身を畳んでおく
    private bool Collapsible => _side == EdgeSide.Right;

    /// <summary>機能を加え、アイコンの列にそのボタンを並べる</summary>
    public void Add(ISidePanel panel)
    {
        var button = new Button { Content = panel.Glyph, ToolTip = panel.Title };
        if (_iconStyle != null) button.Style = _iconStyle;
        // 選んでいる印の線は、画面の端の側に出す（左はスタイルのまま）
        if (_side == EdgeSide.Right) button.BorderThickness = new Thickness(0, 0, 2, 0);
        button.Click += (_, _) => OnIconClick(panel);
        _buttons[panel] = button;
        _parts.Icons.Children.Add(button);
    }

    private void OnIconClick(ISidePanel panel)
    {
        // 右のパネルで、出ているものをもう一度押したら畳む
        if (Collapsible && _active == panel) Collapse();
        else Select(panel);
    }

    /// <summary>その機能の中身を出す</summary>
    public void Select(ISidePanel panel)
    {
        SetActive(panel);
        if (Collapsible)
        {
            // 中身を出して大きさが決まってから、知らせる
            _parts.Host.UpdateLayout();
            panel.OnShown();
        }
        else if (IsOpen) panel.OnShown();
    }

    private void Collapse() => SetActive(null);

    private void SetActive(ISidePanel? panel)
    {
        _active = panel;
        _parts.Content.Content = panel?.View;
        _parts.ContentBorder.Visibility = panel != null ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (p, button) in _buttons)
        {
            bool selected = p == panel;
            button.BorderBrush = selected ? new SolidColorBrush(Color.FromRgb(0x4A, 0x8F, 0xD9)) : Brushes.Transparent;
            button.Foreground = selected ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A));
        }
    }

    public void Show()
    {
        _hideTimer.Stop();
        if (IsOpen) return;
        IsOpen = true;
        var animation = new DoubleAnimation(0, SlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        if (_parts.Host.Visibility != Visibility.Visible)
        {
            // 隠れていたときは、パネルの幅だけ端の外から出てくる（幅は中の機能によって変わる）
            _parts.Host.Visibility = Visibility.Visible;
            _parts.Host.UpdateLayout();
            animation.From = HiddenOffset;
        }
        _parts.Slide.BeginAnimation(TranslateTransform.XProperty, animation);

        // 右：アイコンの列に触れずに端から離れたときも隠れるよう、ここから見張る（列に入れば止まる）。
        // 左：マウスを近づけなくても出すことがある（起動したときの履歴）ので、一度パネルに入って離れるまでは隠さない
        if (Collapsible) _hideTimer.Start();
        else _active?.OnShown();
    }

    private void Hide()
    {
        if (!IsOpen) return;
        IsOpen = false;
        // 絞り込みの入力欄などにキーが残っていると、隠れた後にキーで画像を操作できないので、ウィンドウに戻す
        if (_parts.Host.IsKeyboardFocusWithin) _returnFocus();
        var animation = new DoubleAnimation(HiddenOffset, SlideDuration)
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseIn },
        };
        animation.Completed += (_, _) =>
        {
            if (IsOpen) return; // その間にもう一度出てきていたらそのまま
            // 隠し終わったら描画もしない。右は、次に近づいたときにまたアイコンだけを出す
            _parts.Host.Visibility = Visibility.Collapsed;
            if (Collapsible) Collapse();
        };
        _parts.Slide.BeginAnimation(TranslateTransform.XProperty, animation);
    }

    // 隠れているときの位置（端の外へ、パネルの幅だけ）
    private double HiddenOffset => _side == EdgeSide.Left ? -Width : Width;

    private void HideTimer_Tick(object? sender, EventArgs e)
    {
        _hideTimer.Stop();
        // スクロールバーをつまんだまま外に出た場合などは、離すまで隠さない
        // 右クリックメニューを開いているあいだも隠さない（メニューはパネルの外の別ウィンドウなので、マウスが離れたように見える）
        if (_parts.Host.IsMouseOver || _isNearEdge() || _active?.HoldOpen == true
            || Mouse.Captured is DependencyObject captured && _parts.Host.IsAncestorOf(captured))
        {
            _hideTimer.Start();
            return;
        }
        Hide();
    }
}
