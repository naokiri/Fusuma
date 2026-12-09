using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Fusuma.Tests;

/// <summary>
/// フォルダの一覧のスクロールバー（SidePanels/DarkScrollBar.xaml）の大きさを、画面に出さずにレイアウトだけ計算して確かめる。
/// </summary>
public class DarkScrollBarTests
{
    // 見えるつまみ（Thumb の中の Bar）の最小の長さと太さ
    private const double MinVisibleLength = 20;
    private const double VisibleThickness = 10;

    [Fact]
    public void 縦_項目が多くてもつまみは20以上の長さで_太さは10()
    {
        var (length, thickness) = MeasureThumb(Orientation.Vertical);
        Assert.True(length >= MinVisibleLength, $"つまみの長さ {length}");
        Assert.Equal(VisibleThickness, thickness);
    }

    [Fact]
    public void 横_項目が多くてもつまみは20以上の長さで_太さは10()
    {
        var (length, thickness) = MeasureThumb(Orientation.Horizontal);
        Assert.True(length >= MinVisibleLength, $"つまみの長さ {length}");
        Assert.Equal(VisibleThickness, thickness);
    }

    [Fact]
    public void スクロールバーの幅はコードの値と同じ()
    {
        RunSta(() =>
        {
            var dictionary = LoadDictionary();
            var style = (Style)dictionary[typeof(ScrollBar)];
            var width = style.Setters.OfType<Setter>().Single(s => s.Property == FrameworkElement.WidthProperty).Value;
            Assert.Equal(FileBrowserPanel.ScrollBarWidth, Convert.ToDouble(width));
        });
    }

    /// <summary>2 万件のうち 10 件分が見えている、長さ 600 のスクロールバーのつまみの見える大きさ</summary>
    private static (double Length, double Thickness) MeasureThumb(Orientation orientation)
    {
        (double, double) result = default;
        RunSta(() =>
        {
            // パネルと同じく、親の Resources に置いたスタイルを使う
            var bar = new ScrollBar { Orientation = orientation, Minimum = 0, Maximum = 20000, ViewportSize = 10, Value = 5000 };
            var host = new Border { Child = bar };
            host.Resources.MergedDictionaries.Add(LoadDictionary());
            bool vertical = orientation == Orientation.Vertical;
            if (vertical) bar.Height = 600; else bar.Width = 600;

            host.Measure(new Size(1000, 1000));
            host.Arrange(new Rect(0, 0, 1000, 1000));
            host.UpdateLayout();

            var track = (Track)bar.Template.FindName("PART_Track", bar);
            var thumb = track.Thumb;
            var visible = (FrameworkElement)thumb.Template.FindName("Bar", thumb);
            // 置かれた枠より大きいと切り取られるので、枠と中身の小さいほうが見える大きさ
            var slot = LayoutInformation.GetLayoutSlot(thumb);
            double slotLength = vertical ? slot.Height : slot.Width;
            double margin = vertical ? visible.Margin.Top + visible.Margin.Bottom : visible.Margin.Left + visible.Margin.Right;
            double length = Math.Min(vertical ? visible.ActualHeight : visible.ActualWidth, slotLength - margin);
            double thickness = vertical ? visible.ActualWidth : visible.ActualHeight;
            result = (length, thickness);
        });
        return result;
    }

    private static ResourceDictionary LoadDictionary()
    {
        // pack:// の URI を使えるようにする
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;
        return new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/Fusuma;component/SidePanels/DarkScrollBar.xaml", UriKind.Absolute),
        };
    }

    /// <summary>WPF の部品は STA のスレッドでしか作れないので、別のスレッドで動かす</summary>
    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
