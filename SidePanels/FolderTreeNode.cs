using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;

namespace Fusuma;

public enum FolderTreeNodeKind
{
    QuickAccessRoot,
    QuickAccessFolder,
    FavoritesRoot,
    HistoryRoot,
    PcRoot,
    Drive,
    Folder,
    Placeholder, // 子フォルダを読む前の「▶」を出すためのダミー
}

/// <summary>
/// フォルダツリーの 1 つの項目。子フォルダは開いたときに初めて読む（別スレッドで）。
/// </summary>
public sealed class FolderTreeNode : INotifyPropertyChanged
{
    private bool _isExpanded;
    private bool _isSelected;
    private Task? _loadTask;

    public FolderTreeNode(FolderTreeNodeKind kind, string name, string location)
    {
        Kind = kind;
        Name = name;
        Location = location;
        if (IsLazy) Children.Add(new FolderTreeNode(FolderTreeNodeKind.Placeholder, "…", ""));
    }

    public FolderTreeNodeKind Kind { get; }
    public string Name { get; }

    /// <summary>親の項目（一番上の項目なら null）</summary>
    public FolderTreeNode? Parent { get; init; }

    /// <summary>一覧に表示する場所（フォルダのパス、または 特別な場所の名前。BrowserLocation.Id）</summary>
    public string Location { get; }

    public ObservableCollection<FolderTreeNode> Children { get; } = new();

    /// <summary>実在するフォルダを指す項目か（クイックアクセスへの登録などができる）</summary>
    public bool IsFolder => Kind is FolderTreeNodeKind.Drive or FolderTreeNodeKind.Folder or FolderTreeNodeKind.QuickAccessFolder;

    private bool IsLazy => IsFolder;

    public string? ToolTip => IsFolder ? Location : null;

    // Segoe Fluent Icons / Segoe MDL2 Assets の文字
    public string Glyph => Kind switch
    {
        FolderTreeNodeKind.QuickAccessRoot => "", // 星
        FolderTreeNodeKind.FavoritesRoot => "",   // ハート
        FolderTreeNodeKind.HistoryRoot => "\uE81C",     // 履歴（時計）
        FolderTreeNodeKind.PcRoot => "",          // PC
        FolderTreeNodeKind.Drive => "",           // ドライブ
        FolderTreeNodeKind.Placeholder => "",
        _ => "",                                  // フォルダ
    };

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            OnPropertyChanged();
            if (value) _ = EnsureLoadedAsync();
        }
    }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (_isSelected == value) return;
            _isSelected = value;
            OnPropertyChanged();
        }
    }

    /// <summary>子フォルダをまだ読んでいなければ読む。読み終わるまで待てる。</summary>
    public Task EnsureLoadedAsync()
    {
        if (!IsLazy) return Task.CompletedTask;
        return _loadTask ??= LoadAsync();
    }

    private async Task LoadAsync()
    {
        List<(string Path, string Name)> folders;
        try
        {
            folders = await Task.Run(() => ListSubfolders(Location));
        }
        catch
        {
            // 読む権限がないフォルダなどは、子がないものとして扱う
            folders = new();
        }
        Children.Clear();
        foreach (var (path, name) in folders)
            Children.Add(new FolderTreeNode(FolderTreeNodeKind.Folder, name, path) { Parent = this });
    }

    private static List<(string, string)> ListSubfolders(string folder)
    {
        var list = new DirectoryInfo(folder).EnumerateDirectories()
            .Where(d => (d.Attributes & (FileAttributes.Hidden | FileAttributes.System)) == 0)
            .Select(d => (d.FullName, d.Name))
            .ToList();
        list.Sort((a, b) => ImageLoader.NaturalCompare(a.Name, b.Name));
        return list;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
