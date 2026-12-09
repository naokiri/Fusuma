using System.IO;
using System.Text;

namespace Fusuma;

/// <summary>
/// 処理にかかった時間の記録（ネットワークドライブなどで、どこが遅いかを調べるため）。
/// 設定ファイルの "WriteTimingLog": true のときだけ、設定ファイルの隣の timing.log に書く。
/// 1 行が 1 つの処理で、タブ区切りの「日時・種類・内訳・対象のパス」。
/// 10 MB を超えたら timing.old.log に移して書き直す（古い timing.old.log は消える）。
/// 別スレッドから呼んでよい。
/// </summary>
public sealed class TimingLog
{
    public const long MaxBytes = 10L * 1024 * 1024;

    private readonly object _lock = new();

    public TimingLog(string? path) => FilePath = path;

    /// <summary>何も書かない記録（記録しない設定のとき）</summary>
    public static TimingLog Disabled { get; } = new(null);

    public string? FilePath { get; }
    public bool Enabled => FilePath != null;

    public void Write(string kind, string detail, string? target = null)
    {
        if (FilePath == null) return;
        string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}\t{kind}\t{detail}\t{target}{Environment.NewLine}";
        lock (_lock)
        {
            try
            {
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(FilePath, OldFilePath(FilePath), overwrite: true);
                else
                    Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                // 新しく作るときは BOM 付き UTF-8 になる（メモ帳でも日本語が化けない）
                File.AppendAllText(FilePath, line, Encoding.UTF8);
            }
            catch
            {
                // 記録に失敗しても動作は続ける
            }
        }
    }

    public static string OldFilePath(string path) =>
        Path.Combine(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path) + ".old" + Path.GetExtension(path));

    /// <summary>時間を「123ms」のように書く</summary>
    public static string Ms(TimeSpan time) => $"{time.TotalMilliseconds:0}ms";
}

/// <summary>サムネイル 1 つを作るのにかかった時間の内訳</summary>
public sealed class ThumbnailTiming
{
    /// <summary>頼まれてから作り始めるまで（順番待ち。止めていた時間も含む）</summary>
    public TimeSpan? Wait { get; set; }
    /// <summary>ファイルを開く（圧縮ファイルは形式の判定まで）</summary>
    public TimeSpan? Open { get; set; }
    /// <summary>圧縮ファイルの中の一覧を作る</summary>
    public TimeSpan? List { get; set; }
    /// <summary>圧縮ファイルの中の 1 枚目を読み出す</summary>
    public TimeSpan? Read { get; set; }
    public long ReadBytes { get; set; }
    /// <summary>縮小しながらデコードする（画像ファイルは読み込みも含む）</summary>
    public TimeSpan? Decode { get; set; }
    /// <summary>作り始めてから終わるまで（閉じる時間も含む）</summary>
    public TimeSpan? Total { get; set; }
    /// <summary>圧縮ファイルの中の画像の数</summary>
    public int? Entries { get; set; }
    /// <summary>"ok"、"中止"、またはエラーの内容</summary>
    public string Result { get; set; } = "ok";

    public string Describe()
    {
        var parts = new List<string>();
        if (Wait is { } wait) parts.Add($"待ち={TimingLog.Ms(wait)}");
        if (Open is { } open) parts.Add($"開く={TimingLog.Ms(open)}");
        if (List is { } list) parts.Add(Entries is { } n ? $"一覧={TimingLog.Ms(list)}({n}枚)" : $"一覧={TimingLog.Ms(list)}");
        if (Read is { } read) parts.Add($"読む={TimingLog.Ms(read)}({PageSource.FormatBytes(ReadBytes)})");
        if (Decode is { } decode) parts.Add($"デコード={TimingLog.Ms(decode)}");
        if (Total is { } total) parts.Add($"合計={TimingLog.Ms(total)}");
        parts.Add($"結果={Result}");
        return string.Join(" ", parts);
    }
}
