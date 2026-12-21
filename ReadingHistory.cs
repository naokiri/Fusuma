using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Fusuma;

public enum HistoryKind
{
    Archive,
    Folder,
}

/// <summary>履歴の 1 件：開いた圧縮ファイル・フォルダと、最後に見ていたページ</summary>
public sealed record HistoryEntry(
    string Path,
    HistoryKind Kind,
    int PageIndex,
    string? PageName,
    int PageCount,
    DateTime LastOpenedUtc);

/// <summary>
/// 開いた圧縮ファイル・フォルダの履歴（新しく開いた順）。最後に見ていたページも覚え、開き直したときにそこから再開する。
/// 設定ファイルの隣の history.json に保存する（設定とは分けて、履歴だけを見たり消したりしやすくする）。
/// </summary>
public sealed class ReadingHistory
{
    /// <summary>覚えておく件数。超えたら古いものから消す</summary>
    public const int MaxEntries = 100;

    private readonly List<HistoryEntry> _entries = new();

    private ReadingHistory(string? filePath) => FilePath = filePath;

    /// <summary>保存先（null なら保存しない。テスト用）</summary>
    public string? FilePath { get; }

    /// <summary>新しく開いた順</summary>
    public IReadOnlyList<HistoryEntry> Entries => _entries;

    /// <summary>保存していない変更があるか</summary>
    public bool IsDirty
    {
        get => _dirty;
        private set
        {
            _dirty = value;
            if (value) Version++;
        }
    }
    private bool _dirty;

    /// <summary>変わるたびに増える（一覧を作り直すかどうかの判断に使う）</summary>
    public int Version { get; private set; }

    /// <summary>
    /// 最後に、何も開いていない状態にしたか（閉じる操作や、表示中のファイルの削除で）。
    /// 次に起動したとき、自分で閉じたものをまた開かないために覚えておく。何かを開くと false に戻る
    /// </summary>
    public bool NothingOpen { get; private set; }

    /// <summary>保存しない履歴（テスト用）</summary>
    public static ReadingHistory InMemory() => new(null);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    private sealed class FileData
    {
        public bool NothingOpen { get; set; }
        public List<HistoryEntry> Entries { get; set; } = new();
    }

    /// <summary>
    /// 読み込む。ファイルがなければ空の履歴。読めないファイルは history.json.broken に名前を変えて残し、空の履歴から始める
    /// （壊れたまま上書きして、中身を調べられなくならないように）。
    /// </summary>
    public static ReadingHistory Load(string filePath)
    {
        var history = new ReadingHistory(filePath);
        if (!File.Exists(filePath)) return history;
        try
        {
            var data = JsonSerializer.Deserialize<FileData>(File.ReadAllText(filePath), JsonOptions);
            history.NothingOpen = data?.NothingOpen ?? false;
            foreach (var entry in data?.Entries ?? new())
            {
                if (entry?.Path is not { Length: > 0 } || !Enum.IsDefined(entry.Kind)) continue;
                if (history.IndexOf(entry.Path) >= 0) continue; // 同じものが重なっていたら新しいほうだけ
                history._entries.Add(entry with { PageIndex = Math.Max(0, entry.PageIndex), PageCount = Math.Max(0, entry.PageCount) });
                if (history._entries.Count >= MaxEntries) break;
            }
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            try { File.Move(filePath, filePath + ".broken", overwrite: true); }
            catch { /* 名前を変えられなくても、空の履歴で続ける */ }
        }
        return history;
    }

    /// <summary>保存する（変更がなければ何もしない）。書けなくても例外は出さない</summary>
    public void Save()
    {
        if (!IsDirty || FilePath == null) return;
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FilePath)!);
            // 書いている途中で終了しても壊れないよう、別のファイルに書いてから置き換える
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new FileData { NothingOpen = NothingOpen, Entries = _entries }, JsonOptions));
            File.Move(temp, FilePath, overwrite: true);
            IsDirty = false;
        }
        catch
        {
            // 保存できなくても閲覧は続けられるようにする（次の保存で書き直す）
        }
    }

    public HistoryEntry? Find(string path) => IndexOf(path) is var i and >= 0 ? _entries[i] : null;

    /// <summary>開いたことを記録する（一番新しいものにする）。件数を超えたら古いものから消す</summary>
    public void RecordOpen(string path, HistoryKind kind, int pageIndex, string? pageName, int pageCount, DateTime nowUtc)
    {
        int i = IndexOf(path);
        if (i >= 0) _entries.RemoveAt(i);
        _entries.Insert(0, new HistoryEntry(Normalize(path), kind, Math.Max(0, pageIndex), pageName, Math.Max(0, pageCount), nowUtc));
        if (_entries.Count > MaxEntries) _entries.RemoveRange(MaxEntries, _entries.Count - MaxEntries);
        NothingOpen = false;
        IsDirty = true;
    }

    /// <summary>何も開いていない状態にしたことを記録する（履歴そのものは変えない）</summary>
    public void RecordNothingOpen()
    {
        if (NothingOpen) return;
        NothingOpen = true;
        IsDirty = true;
    }

    /// <summary>何も指定せずに起動したときに開くもの。開かない設定・閉じてから終了した・履歴がないときは null</summary>
    public HistoryEntry? EntryToReopen(bool openLast) =>
        openLast && !NothingOpen && _entries.Count > 0 ? _entries[0] : null;

    /// <summary>見ているページを記録する（並び順は変えない）。履歴にないものは何もしない</summary>
    public void RecordPosition(string path, int pageIndex, string? pageName, int pageCount)
    {
        int i = IndexOf(path);
        if (i < 0) return;
        var old = _entries[i];
        var updated = old with { PageIndex = Math.Max(0, pageIndex), PageName = pageName, PageCount = Math.Max(0, pageCount) };
        if (updated == old) return;
        _entries[i] = updated;
        IsDirty = true;
    }

    public bool Remove(string path)
    {
        int i = IndexOf(path);
        if (i < 0) return false;
        _entries.RemoveAt(i);
        IsDirty = true;
        return true;
    }

    public void Clear()
    {
        if (_entries.Count == 0) return;
        _entries.Clear();
        IsDirty = true;
    }

    /// <summary>
    /// 開き直したときに表示するページ。前回見ていたページの名前があればその位置（中身が増減しても同じページから）、
    /// 見つからなければ前回の番号（範囲に収める）。
    /// </summary>
    public static int ResumeIndex(HistoryEntry entry, int count, Func<int, string> nameOf)
    {
        if (count <= 0) return 0;
        if (entry.PageName != null)
        {
            // 前回の位置の近くから探す（数千枚でも、ふつうはすぐ見つかる）
            int guess = Math.Clamp(entry.PageIndex, 0, count - 1);
            for (int d = 0; d < count; d++)
            {
                foreach (int i in d == 0 ? new[] { guess } : new[] { guess + d, guess - d })
                {
                    if (i >= 0 && i < count && string.Equals(nameOf(i), entry.PageName, StringComparison.OrdinalIgnoreCase)) return i;
                }
                if (guess + d >= count - 1 && guess - d <= 0) break;
            }
        }
        return Math.Clamp(entry.PageIndex, 0, count - 1);
    }

    /// <summary>一覧に出す、読んでいた位置（「12 / 180」）</summary>
    public static string DescribePosition(HistoryEntry entry) =>
        entry.PageCount > 0 ? $"{Math.Min(entry.PageIndex + 1, entry.PageCount)} / {entry.PageCount}" : "";

    private int IndexOf(string path)
    {
        string key = Normalize(path);
        return _entries.FindIndex(e => string.Equals(Normalize(e.Path), key, StringComparison.OrdinalIgnoreCase));
    }

    // "C:\a\" と "C:\a" を同じに扱う
    private static string Normalize(string path) => System.IO.Path.TrimEndingDirectorySeparator(path);
}
