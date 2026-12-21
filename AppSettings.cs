using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace Fusuma;

/// <summary>キーに割り当てられる操作</summary>
public enum ViewerCommand
{
    Open,
    CloseFile,
    NextPage,
    PreviousPage,
    FirstPage,
    LastPage,
    ShiftForward,
    ShiftBackward,
    NextArchive,
    PreviousArchive,
    ToggleSpread,
    ToggleBinding,
    ZoomIn,
    ZoomOut,
    FitToWindow,
    ActualSize,
    FitWidth,
    FitHeight,
    CustomZoom,
    ToggleFullScreen,
    ExitFullScreenOrClose,
    ToggleFavorite,
    ToggleStatusBar,
    ToggleTitleBar,
}

/// <summary>
/// アプリ全体の設定。%APPDATA%\Fusuma\settings.json に保存する。
/// 圧縮ファイルやフォルダごとの設定は持たない。
/// </summary>
public sealed class AppSettings
{
    /// <summary>見開き表示</summary>
    public bool Spread { get; set; }

    /// <summary>右綴じ（右のページが先）。false なら左綴じ。</summary>
    public bool RightToLeft { get; set; } = true;

    /// <summary>
    /// キーの割り当て。値は "Right"、"Ctrl+O"、"Shift+Left" のような文字列。
    /// キー名は WPF の System.Windows.Input.Key の名前を使う。
    /// </summary>
    public Dictionary<ViewerCommand, List<string>> Keys { get; set; } = DefaultKeys();

    /// <summary>画像の表示の大きさの決め方（選んだものを次に開いた画像にも使う）</summary>
    public ZoomMode ZoomMode { get; set; } = ZoomMode.FitWindow;

    /// <summary>Ctrl＋ホイールや + / − で最後に指定した倍率（1.0 = 原寸）。ZoomMode が Custom のときに使う</summary>
    public double CustomZoom { get; set; } = 1.0;

    /// <summary>
    /// タイトルバー（自前で描く）を常に表示するか。表示するときは画像の上に場所を取る。
    /// false のときは、マウスが上端に近づいたときだけ画像の上に重ねて出す。全画面のときは出さない
    /// </summary>
    public bool ShowTitleBar { get; set; } = true;

    /// <summary>通常の画面でステータスバーを常に表示するか（false でも、マウスが下端に近づくと出す）</summary>
    public bool ShowStatusBar { get; set; } = true;

    /// <summary>全画面でステータスバーを常に表示するか（false でも、マウスが下端に近づくと出す）</summary>
    public bool ShowStatusBarInFullScreen { get; set; }

    /// <summary>開いた圧縮ファイル・フォルダの履歴と、読んでいたページを残すか（history.json に保存する）</summary>
    public bool KeepHistory { get; set; } = true;

    /// <summary>何も指定せずに起動したとき、履歴の一番新しいものを前回のページから開くか（false なら履歴の一覧を出す）</summary>
    public bool OpenLastOnStartup { get; set; } = true;

    /// <summary>フォルダの一覧で最後に表示していたフォルダ（次に起動したとき、何も開いていなければここを表示する）</summary>
    public string? BrowserFolder { get; set; }

    /// <summary>
    /// 処理にかかった時間を、設定ファイルの隣の timing.log に記録するか（どこが遅いかを調べるため）。
    /// 起動時に読むので、変えたら起動し直す。
    /// </summary>
    public bool WriteTimingLog { get; set; }

    /// <summary>前回終了したときのウィンドウの位置・大きさ・最大化（まだ保存していなければ null）</summary>
    public WindowPlacementSetting? Window { get; set; }

    /// <summary>
    /// フォルダツリーの起点：クイックアクセスの項目から入ったときの、その項目のフォルダ（なければ null）。
    /// その中にいるあいだは、ツリーの選択を PC の枝ではなくクイックアクセスの枝でたどる。
    /// </summary>
    public string? BrowserTreeAnchor { get; set; }

    /// <summary>フォルダの一覧の絞り込みで、大文字と小文字を区別するか</summary>
    public bool BrowserFilterCaseSensitive { get; set; }

    /// <summary>フォルダの一覧のツリーの幅（ドラッグで変えたもの）</summary>
    public double BrowserTreeWidth { get; set; } = BrowserLayout.DefaultTreeWidth;

    /// <summary>フォルダの一覧のサムネイルを並べる部分の幅（ドラッグで変えたもの）</summary>
    public double BrowserListWidth { get; set; } = BrowserLayout.DefaultListWidth;

    /// <summary>クイックアクセスに登録したフォルダ（登録した順）</summary>
    public List<string> QuickAccess { get; set; } = DefaultQuickAccess();

    /// <summary>お気に入りに登録した圧縮ファイル（フォルダをまたいで 1 か所に並べて見られる）</summary>
    public List<string> Favorites { get; set; } = new();

    /// <summary>
    /// フォルダごとに選んだ並べ方。キーはフォルダのパス（お気に入り・クイックアクセスは "::favorites" など）。
    /// 初期値（名前の昇順。クイックアクセスは登録順）のフォルダは記録しない。
    /// </summary>
    public Dictionary<string, FolderSortSetting> FolderSorts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    private static List<string> DefaultQuickAccess()
    {
        string profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                Path.Combine(profile, "Downloads"),
                Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            }
            .Where(p => p.Length > 0 && Directory.Exists(p))
            .ToList();
    }

    /// <summary>巨大なファイルや画像からアプリを守るための上限</summary>
    public LimitSettings Limits { get; set; } = new();

    public static Dictionary<ViewerCommand, List<string>> DefaultKeys() => new()
    {
        [ViewerCommand.Open] = new() { "Ctrl+O" },
        [ViewerCommand.CloseFile] = new() { "Ctrl+W" },
        [ViewerCommand.NextPage] = new() { "Right", "PageDown", "Space" },
        [ViewerCommand.PreviousPage] = new() { "Left", "PageUp", "Back" },
        [ViewerCommand.FirstPage] = new() { "Home" },
        [ViewerCommand.LastPage] = new() { "End" },
        [ViewerCommand.ShiftForward] = new() { "Shift+Right" },
        [ViewerCommand.ShiftBackward] = new() { "Shift+Left" },
        [ViewerCommand.NextArchive] = new() { "Ctrl+Right" },
        [ViewerCommand.PreviousArchive] = new() { "Ctrl+Left" },
        [ViewerCommand.ToggleSpread] = new() { "B" },
        [ViewerCommand.ToggleBinding] = new() { "N" },
        [ViewerCommand.ZoomIn] = new() { "OemPlus", "Add" },
        [ViewerCommand.ZoomOut] = new() { "OemMinus", "Subtract" },
        [ViewerCommand.FitToWindow] = new() { "D0", "NumPad0" },
        [ViewerCommand.ActualSize] = new() { "D1", "NumPad1" },
        [ViewerCommand.FitWidth] = new() { "D2", "NumPad2" },
        [ViewerCommand.FitHeight] = new() { "D3", "NumPad3" },
        [ViewerCommand.CustomZoom] = new() { "D4", "NumPad4" },
        [ViewerCommand.ToggleFullScreen] = new() { "F11", "Enter" },
        [ViewerCommand.ExitFullScreenOrClose] = new() { "Escape" },
        [ViewerCommand.ToggleFavorite] = new() { "F" },
        [ViewerCommand.ToggleStatusBar] = new() { "S" },
        [ViewerCommand.ToggleTitleBar] = new() { "T" },
    };

    /// <summary>ふだん使う設定ファイル。起動時に --settings で別のファイルを指定しなければこれを使う。</summary>
    public static string DefaultFilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Fusuma", "settings.json");

    /// <summary>この設定を読み書きするファイル</summary>
    [JsonIgnore]
    public string FilePath { get; private set; } = DefaultFilePath;

    /// <summary>時間の記録（WriteTimingLog が false なら何も書かない記録）</summary>
    public TimingLog CreateTimingLog() => WriteTimingLog
        ? new TimingLog(Path.Combine(Path.GetDirectoryName(FilePath)!, "timing.log"))
        : TimingLog.Disabled;

    /// <summary>ふだんの設定ファイルとは別のファイルを使っているか（テスト用の設定など）</summary>
    [JsonIgnore]
    public bool IsCustomFile => !string.Equals(FilePath, DefaultFilePath, StringComparison.OrdinalIgnoreCase);

    // 読めなかった設定ファイルを、初期値で上書きしてしまわないための印
    private bool _readOnly;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        // 日本語などを \uXXXX にせずそのまま書く
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>
    /// 設定を読み込む。path を省くと、ふだんの設定ファイル（%APPDATA%\Fusuma\settings.json）を使う。
    /// ファイルがなければ初期値で作る（ユーザーが直接編集できるように）。
    /// 読めない場合は初期値を使い、ファイルは上書きしない（このとき設定の変更は保存しない）。
    /// </summary>
    public static AppSettings Load(string? path = null)
    {
        string filePath = path ?? DefaultFilePath;
        try
        {
            if (File.Exists(filePath))
            {
                var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(filePath), JsonOptions) ?? new AppSettings();
                settings.FilePath = filePath;
                // 新しいバージョンで増えた操作は初期値の割り当てを補う
                foreach (var (command, keys) in DefaultKeys())
                    settings.Keys.TryAdd(command, keys);
                settings.Limits ??= new LimitSettings();
                if (!Enum.IsDefined(settings.ZoomMode)) settings.ZoomMode = ZoomMode.FitWindow;
                settings.CustomZoom = ZoomCalculator.Clamp(settings.CustomZoom);
                settings.QuickAccess ??= new List<string>();
                settings.Favorites ??= new List<string>();
                // フォルダのパスは大文字・小文字を区別せずに引けるようにする（ファイルから読むと区別する辞書になるため）
                // （大文字・小文字だけ違うキーが重なっていても失敗しないよう、1 つずつ入れる。後のものが勝つ）
                var sorts = new Dictionary<string, FolderSortSetting>(StringComparer.OrdinalIgnoreCase);
                foreach (var (folder, sort) in settings.FolderSorts ?? new())
                {
                    if (sort != null) sorts[folder] = sort;
                }
                settings.FolderSorts = sorts;
                // 新しいバージョンで増えた項目もファイルに書き出し、ユーザーが編集できるようにする
                settings.Save();
                return settings;
            }

            var created = new AppSettings { FilePath = filePath };
            created.Save();
            return created;
        }
        catch
        {
            // 壊れた設定ファイルなどを、後で見開きの切り替えなどをしたときに初期値で上書きしないようにする
            return new AppSettings { FilePath = filePath, _readOnly = true };
        }
    }

    public void Save()
    {
        if (_readOnly) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // 保存に失敗しても表示は続ける
        }
    }

    /// <summary>キーと修飾キーの組み合わせから操作を引く表を作る。書式の誤った割り当ては無視する。</summary>
    public Dictionary<(Key, ModifierKeys), ViewerCommand> BuildKeyMap()
    {
        var map = new Dictionary<(Key, ModifierKeys), ViewerCommand>();
        foreach (var (command, gestures) in Keys)
        {
            foreach (var gesture in gestures)
            {
                if (TryParseGesture(gesture, out var key, out var modifiers))
                    map[(key, modifiers)] = command;
            }
        }
        return map;
    }

    private static bool TryParseGesture(string text, out Key key, out ModifierKeys modifiers)
    {
        key = Key.None;
        modifiers = ModifierKeys.None;

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;

        foreach (var part in parts[..^1])
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": modifiers |= ModifierKeys.Control; break;
                case "shift": modifiers |= ModifierKeys.Shift; break;
                case "alt": modifiers |= ModifierKeys.Alt; break;
                default: return false;
            }
        }
        // "1" のような数字だけの指定は Enum の数値として解釈されてしまうので受け付けない（数字キーは "D1"）
        var name = parts[^1];
        if (char.IsDigit(name[0])) return false;
        return Enum.TryParse(name, ignoreCase: true, out key) && Enum.IsDefined(key) && key != Key.None;
    }
}

/// <summary>
/// 読み込みの上限。0 以下や不正な値のときは初期値を使う。
/// </summary>
public sealed class LimitSettings
{
    private const int DefaultMaxFileMegabytes = 256;
    private const int DefaultMaxImageMegapixels = 100;
    private const int DefaultCacheMegabytes = 1024;
    private const int DefaultThumbnailCacheMegabytes = 500;
    private const int DefaultThumbnailParallel = 2;
    private const int MaxThumbnailParallel = 16;

    /// <summary>1 枚の画像ファイル（圧縮ファイルの中のファイルを含む）の大きさの上限（MB）</summary>
    public int MaxFileMegabytes { get; set; } = DefaultMaxFileMegabytes;

    /// <summary>1 枚の画像の縦×横の上限（メガピクセル。100 なら 1 億ピクセル）</summary>
    public int MaxImageMegapixels { get; set; } = DefaultMaxImageMegapixels;

    /// <summary>先読みなどで記憶しておく画像の合計の目安（MB）。表示中のページはこれを超えても残す。</summary>
    public int CacheMegabytes { get; set; } = DefaultCacheMegabytes;

    /// <summary>ディスクに保存しておくサムネイルの合計の上限（MB）。超えたら長く使っていないものから消す。</summary>
    public int ThumbnailCacheMegabytes { get; set; } = DefaultThumbnailCacheMegabytes;

    public LoadLimits ToLoadLimits() => new(
        OrDefault(MaxFileMegabytes, DefaultMaxFileMegabytes) * 1024L * 1024L,
        OrDefault(MaxImageMegapixels, DefaultMaxImageMegapixels) * 1_000_000L);

    [JsonIgnore]
    public long CacheBytes => OrDefault(CacheMegabytes, DefaultCacheMegabytes) * 1024L * 1024L;

    /// <summary>サムネイルを同時に作る数。ネットワークドライブで読み込みを取り合うときは 1 にする（1〜16）。</summary>
    public int ThumbnailParallel { get; set; } = DefaultThumbnailParallel;

    [JsonIgnore]
    public int ThumbnailParallelCount => ThumbnailParallel <= 0 ? DefaultThumbnailParallel : Math.Min(ThumbnailParallel, MaxThumbnailParallel);

    [JsonIgnore]
    public long ThumbnailCacheBytes => OrDefault(ThumbnailCacheMegabytes, DefaultThumbnailCacheMegabytes) * 1024L * 1024L;

    private static long OrDefault(int value, int fallback) => value > 0 ? value : fallback;
}
