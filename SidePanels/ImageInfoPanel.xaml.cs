using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Fusuma;

/// <summary>
/// 右端から出てくるパネルの機能「画像の情報」。表示中のページのファイルの情報と、
/// 画像に付いている情報（説明・EXIF・位置情報など）を出す。見開きなら 2 ページ分。
/// パネルを開いているときだけ読む（ページをめくるたびに余計な読み込みをしないように）。
/// </summary>
public partial class ImageInfoPanel : UserControl, ISidePanel
{
    /// <summary>表示中のページ（番号と、表示している画像の大きさ）</summary>
    public readonly record struct ShownPage(int Index, int Width, int Height);

    private IPageSource? _source;
    private IReadOnlyList<ShownPage> _pages = Array.Empty<ShownPage>();
    private bool _stale = true;
    private int _version;
    private bool _menuOpen;

    // 今出している情報（すべてコピーするため）
    private readonly List<(string Title, List<(string Group, List<MetadataField> Fields)> Groups)> _shown = new();

    private static readonly Brush NameBrush = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
    private static readonly Brush ValueBrush = new SolidColorBrush(Color.FromRgb(0xDD, 0xDD, 0xDD));
    private static readonly Brush GroupBrush = new SolidColorBrush(Color.FromRgb(0x4A, 0x8F, 0xD9));
    private static readonly Brush PageBrush = new SolidColorBrush(Color.FromRgb(0xF0, 0xF0, 0xF0));

    public ImageInfoPanel()
    {
        InitializeComponent();
        ShowMessage("画像を開くと、ここにその情報が出ます");
    }

    public string Title => "画像の情報";
    public string Glyph => ""; // Info
    public FrameworkElement View => this;
    public bool HoldOpen => _menuOpen;

    /// <summary>表示中のページが変わったときに呼ぶ。開いていれば読み直す。</summary>
    public void SetPages(IPageSource? source, IReadOnlyList<ShownPage> pages)
    {
        _source = source;
        _pages = pages;
        _stale = true;
        if (IsVisible) Refresh();
    }

    public void OnShown()
    {
        if (_stale) Refresh();
    }

    private async void Refresh()
    {
        _stale = false;
        int version = ++_version;
        var source = _source;
        var pages = _pages;
        if (source == null || pages.Count == 0)
        {
            Show(Array.Empty<(string, List<(string, List<MetadataField>)>)>());
            ShowMessage("画像を開くと、ここにその情報が出ます");
            return;
        }

        ShowMessage("読み込み中…");
        List<(string, List<(string, List<MetadataField>)>)>? result;
        try
        {
            result = await Task.Run(() => pages.Select(page => Read(source, page)).ToList());
        }
        catch (ObjectDisposedException)
        {
            // 読んでいる途中に別のファイルを開いた（閉じた圧縮ファイルは読めない）。新しいほうで読み直す
            return;
        }
        if (version != _version) return;
        Show(result);
    }

    /// <summary>1 ページ分を読む（別スレッド）。中身を読めなくても、ファイルの情報は出す。</summary>
    private static (string, List<(string, List<MetadataField>)>) Read(IPageSource source, ShownPage page)
    {
        var file = source.GetFileInfo(page.Index);
        ImageMetadata? metadata = null;
        string? error = null;
        try
        {
            metadata = ImageMetadataReader.Read(source.ReadBytes(page.Index, CancellationToken.None));
        }
        catch (ObjectDisposedException)
        {
            throw;
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }
        return (file.Name, ImageInfo.Build(file, page.Width, page.Height, metadata, error));
    }

    private void Show(IEnumerable<(string Title, List<(string Group, List<MetadataField> Fields)> Groups)> pages)
    {
        _shown.Clear();
        _shown.AddRange(pages);
        Body.Children.Clear();
        ShowMessage(null);
        bool spread = _shown.Count > 1;
        foreach (var (title, groups) in _shown)
        {
            // 見開きのときは、どちらのページの情報かを見出しにする
            if (spread)
            {
                Body.Children.Add(new TextBlock
                {
                    Text = title, Foreground = PageBrush, FontSize = 13, FontWeight = FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, Body.Children.Count > 0 ? 16 : 0, 0, 0),
                });
            }
            foreach (var (group, fields) in groups)
            {
                Body.Children.Add(new TextBlock
                {
                    Text = group, Foreground = GroupBrush, FontSize = 12, FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 10, 0, 4),
                });
                foreach (var field in fields) Body.Children.Add(Row(field));
            }
        }
        Scroller.ScrollToTop();
    }

    /// <summary>名前と値の 1 行。値は折り返し、右クリックでコピーできる。</summary>
    private FrameworkElement Row(MetadataField field)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1), Background = Brushes.Transparent };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var name = new TextBlock
        {
            Text = field.Name, Foreground = NameBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0),
        };
        var value = new TextBlock { Text = field.Value, Foreground = ValueBrush, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        Grid.SetColumn(value, 1);
        grid.Children.Add(name);
        grid.Children.Add(value);
        grid.ToolTip = field.Value.Length > 60 ? field.Value : null;

        var menu = new ContextMenu();
        AddMenuItem(menu, "値をコピー", () => CopyText(field.Value));
        AddMenuItem(menu, "すべての情報をコピー", CopyAll);
        menu.Opened += (_, _) => _menuOpen = true;
        menu.Closed += (_, _) => _menuOpen = false;
        grid.ContextMenu = menu;
        return grid;
    }

    private void CopyAll()
    {
        var text = string.Join(Environment.NewLine + Environment.NewLine, _shown.Select(p =>
            (_shown.Count > 1 ? $"== {p.Title} =={Environment.NewLine}" : "") + ImageInfo.ToText(p.Groups)));
        CopyText(text);
    }

    private static void CopyText(string text)
    {
        try
        {
            Clipboard.SetText(text);
        }
        catch
        {
            // ほかのアプリがクリップボードを使っている最中などは、何もしない
        }
    }

    private static void AddMenuItem(ContextMenu menu, string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        menu.Items.Add(item);
    }

    private void ShowMessage(string? message)
    {
        MessageText.Text = message ?? "";
        MessageText.Visibility = message == null ? Visibility.Collapsed : Visibility.Visible;
        if (message != null) Body.Children.Clear();
    }
}
