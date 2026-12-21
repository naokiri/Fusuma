using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Fusuma.Tests;

/// <summary>左右の端から出るパネルの、機能の選び方と出し方（ウィンドウは出さない。滑る動きと隠れるまでの待ちは確かめない）</summary>
public class EdgePanelTests
{
    private sealed class FakePanel(string title) : ISidePanel
    {
        public string Title => title;
        public string Glyph => "x";
        public FrameworkElement View { get; } = new Border { Width = 300, Height = 100 };
        public int Shown;
        public void OnShown() => Shown++;
    }

    private sealed class Fixture
    {
        public readonly Grid Host = new() { Visibility = Visibility.Collapsed };
        public readonly StackPanel Icons = new();
        public readonly ContentControl Content = new();
        public readonly Border Border = new();
        public readonly FakePanel A = new("A"), B = new("B");
        public readonly EdgePanel Panel;

        public Fixture(EdgeSide side)
        {
            var slide = new TranslateTransform();
            Host.RenderTransform = slide;
            Border.Child = Content;
            Host.Children.Add(Icons);
            Host.Children.Add(Border);
            Panel = new EdgePanel(side, new EdgePanelParts(Host, slide, Icons, Content, Border), 44, null, () => false, () => { });
            Panel.Add(A);
            Panel.Add(B);
        }

        public void Click(int icon) => Icons.Children[icon].RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        public bool Marked(int icon) => ((Button)Icons.Children[icon]).BorderBrush != Brushes.Transparent;
    }

    [Fact]
    public void 左は選んだ機能の中身をいつも出す() => RunSta(() =>
    {
        var f = new Fixture(EdgeSide.Left);
        f.Panel.Select(f.A);
        Assert.Same(f.A.View, f.Content.Content);
        Assert.Equal(0, f.A.Shown); // まだ出ていない

        f.Panel.Show();
        Assert.True(f.Panel.IsOpen);
        Assert.Equal(Visibility.Visible, f.Host.Visibility);
        Assert.Equal(1, f.A.Shown);
        f.Panel.Show(); // 出ているあいだは何もしない
        Assert.Equal(1, f.A.Shown);

        f.Click(1);
        Assert.Same(f.B.View, f.Content.Content);
        Assert.Equal(1, f.B.Shown);
        Assert.Equal((false, true), (f.Marked(0), f.Marked(1)));

        f.Click(1); // 左は、もう一度押しても畳まない
        Assert.Same(f.B.View, f.Content.Content);
        Assert.Equal(Visibility.Visible, f.Border.Visibility);
    });

    [Fact]
    public void 右はアイコンだけを出し_押すと中身を出してもう一度押すと畳む() => RunSta(() =>
    {
        var f = new Fixture(EdgeSide.Right);
        f.Border.Visibility = Visibility.Collapsed; // XAML の初期値
        f.Panel.Show();
        Assert.True(f.Panel.IsOpen);
        Assert.Null(f.Content.Content);
        Assert.Equal(Visibility.Collapsed, f.Border.Visibility);

        f.Click(0);
        Assert.Same(f.A.View, f.Content.Content);
        Assert.Equal(Visibility.Visible, f.Border.Visibility);
        Assert.Equal(1, f.A.Shown);
        Assert.True(f.Marked(0));

        f.Click(1); // 別の機能なら入れ替える
        Assert.Same(f.B.View, f.Content.Content);
        Assert.Equal((false, true), (f.Marked(0), f.Marked(1)));

        f.Click(1);
        Assert.Null(f.Content.Content);
        Assert.Equal(Visibility.Collapsed, f.Border.Visibility);
        Assert.Equal((false, false), (f.Marked(0), f.Marked(1)));
    });

    [Fact]
    public void 出す範囲はアイコンの列の2倍() => RunSta(() =>
        Assert.Equal(88, new Fixture(EdgeSide.Left).Panel.TriggerWidth));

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
        if (error != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }
}
