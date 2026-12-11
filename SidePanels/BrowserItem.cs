using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Media;

namespace Fusuma;

public enum BrowserItemKind
{
    Drive,
    Folder,
    Archive,
    Image,
}

/// <summary>フォルダの一覧に並ぶ 1 つの項目（ドライブ・フォルダ・圧縮ファイル・画像）</summary>
public sealed class BrowserItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;
    private bool _thumbnailRequested;
    private bool _isCurrent;
    private string? _error;

    public BrowserItem(BrowserItemKind kind, string path, string name, DateTime lastWrite)
    {
        Kind = kind;
        Path = path;
        Name = name;
        LastWrite = lastWrite;
    }

    public BrowserItemKind Kind { get; }
    public string Path { get; }
    public string Name { get; }
    public DateTime LastWrite { get; }

    /// <summary>作成日時（並べ替え用）</summary>
    public DateTime Created { get; init; }

    /// <summary>ファイルの大きさ（並べ替え用。フォルダは 0）</summary>
    public long Size { get; init; }

    /// <summary>サムネイルが必要になったとき（画面に表示されたとき）に呼ばれる</summary>
    public Action<BrowserItem>? ThumbnailNeeded { get; set; }

    public bool HasThumbnailSource => _error == null && Kind is BrowserItemKind.Archive or BrowserItemKind.Image;

    /// <summary>ツールチップの 2 行目に出す補足（お気に入りではファイルがあるフォルダ）</summary>
    public string? Detail { get; init; }

    /// <summary>名前の下に小さく出す 1 行（履歴では読んでいた位置と、最後に開いた日時）</summary>
    public string? Caption { get; init; }

    public bool HasCaption => !string.IsNullOrEmpty(Caption);

    /// <summary>お気に入りに登録されているか（星を付ける）</summary>
    public bool IsFavorite
    {
        get => _isFavorite;
        set
        {
            if (_isFavorite == value) return;
            _isFavorite = value;
            OnPropertyChanged();
        }
    }
    private bool _isFavorite;

    /// <summary>登録されているが見つからない、などの理由で使えない項目にする</summary>
    public void SetError(string error) => SetThumbnail(null, error);

    /// <summary>
    /// サムネイル。一覧で画面に表示されて初めて読まれるので、そのときに読み込みを頼む
    /// （画面に出ていない項目のサムネイルは作らない）。
    /// </summary>
    public ImageSource? Thumbnail
    {
        get
        {
            if (!_thumbnailRequested && HasThumbnailSource && ThumbnailNeeded != null)
            {
                _thumbnailRequested = true;
                ThumbnailNeeded(this);
            }
            return _thumbnail;
        }
    }

    public void SetThumbnail(ImageSource? thumbnail, string? error)
    {
        _thumbnail = thumbnail;
        _error = error;
        OnPropertyChanged(nameof(Thumbnail));
        OnPropertyChanged(nameof(ShowGlyph));
        OnPropertyChanged(nameof(Glyph));
        OnPropertyChanged(nameof(ToolTip));
    }

    /// <summary>サムネイルがないあいだはアイコンを出す</summary>
    public bool ShowGlyph => _thumbnail == null;

    // Segoe Fluent Icons / Segoe MDL2 Assets の文字
    public string Glyph => _error != null ? "" /* 警告 */ : Kind switch
    {
        BrowserItemKind.Drive => "",   // ハードドライブ
        BrowserItemKind.Folder => "",  // フォルダ
        BrowserItemKind.Archive => "", // パッケージ
        _ => "",                       // 画像
    };

    public string ToolTip => string.Join("\n", new[] { Name, Detail, _error }.Where(s => !string.IsNullOrEmpty(s)));

    /// <summary>今表示している圧縮ファイル・画像か</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        set
        {
            if (_isCurrent == value) return;
            _isCurrent = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>一覧の 1 行（サムネイルを横に並べた単位）。行単位にすることで、画面に出ている行だけを作る。</summary>
public sealed class BrowserRow
{
    public BrowserRow(IReadOnlyList<BrowserItem> items) => Items = items;
    public IReadOnlyList<BrowserItem> Items { get; }
}
