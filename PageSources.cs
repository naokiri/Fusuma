using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace Fusuma;

/// <summary>読み込みの上限（バイト数・ピクセル数）</summary>
public sealed record LoadLimits(long MaxFileBytes, long MaxPixels);

/// <summary>上限を超えたなど、ユーザーに理由をそのまま見せてよい読み込みエラー</summary>
public class PageLoadException(string message) : Exception(message);

/// <summary>
/// 順番に表示する画像の束（フォルダ、または圧縮ファイル）。
/// </summary>
public interface IPageSource : IDisposable
{
    /// <summary>タイトルバーなどに出す名前（フォルダ名や圧縮ファイル名）</summary>
    string DisplayName { get; }

    /// <summary>開いた元のパス（フォルダまたは圧縮ファイル）</summary>
    string SourcePath { get; }

    int Count { get; }

    /// <summary>i 枚目の画像の名前（圧縮ファイル内ではフォルダを含むパス）</summary>
    string GetName(int index);

    /// <summary>i 枚目の画像を読み込む。別スレッドから呼んでよい。token で途中で中止できる。</summary>
    BitmapSource Load(int index, CancellationToken token);

    /// <summary>i 枚目のファイルの名前・場所・日時・大きさ（情報のパネルに出す）</summary>
    PageFileInfo GetFileInfo(int index);

    /// <summary>i 枚目の画像ファイルの中身（大きさの上限を守る）。別スレッドから呼んでよい。</summary>
    byte[] ReadBytes(int index, CancellationToken token);
}

/// <summary>ページの画像ファイルの情報</summary>
/// <param name="Name">ファイル名</param>
/// <param name="Location">フォルダのファイルならフルパス、圧縮ファイルの中ならその中でのパス</param>
/// <param name="ArchivePath">圧縮ファイルの中なら、その圧縮ファイルのパス（フォルダのファイルなら null）</param>
/// <param name="Size">大きさ（バイト。わからなければ null）</param>
public sealed record PageFileInfo(string Name, string Location, string? ArchivePath, long? Size, DateTime? Created, DateTime? Modified);

public static class PageSource
{
    public static readonly string[] ArchiveExtensions =
    {
        ".zip", ".cbz", ".rar", ".cbr", ".7z", ".cb7", ".tar", ".cbt",
    };

    private static readonly HashSet<string> ArchiveExtensionSet = new(ArchiveExtensions, StringComparer.OrdinalIgnoreCase);

    public static bool IsArchive(string path) => ArchiveExtensionSet.Contains(Path.GetExtension(path));

    /// <summary>
    /// パスに応じて画像の束を開き、最初に表示する位置を返す。時間がかかることがあるので別スレッドから呼ぶ。
    /// 画像ファイルを指定した場合は、そのフォルダを開いてその画像の位置から始める。
    /// </summary>
    public static (IPageSource Source, int StartIndex) Open(string path, LoadLimits limits)
    {
        path = Path.GetFullPath(path);

        if (Directory.Exists(path))
            return (new FolderPageSource(path, limits), 0);

        if (IsArchive(path))
            return (new ArchivePageSource(path, limits), 0);

        var folder = new FolderPageSource(Path.GetDirectoryName(path)!, limits);
        int index = folder.IndexOf(path);
        if (index < 0)
        {
            // 拡張子が対象外でも、指定されたファイル自体は開いてみる
            return (new FolderPageSource(Path.GetDirectoryName(path)!, limits, new List<string> { path }), 0);
        }
        return (folder, index);
    }

    /// <summary>同じフォルダにある圧縮ファイルを、エクスプローラーと同じ並び順で返す。</summary>
    public static List<string> ListArchivesInFolder(string folder)
    {
        var files = Directory.EnumerateFiles(folder).Where(IsArchive).ToList();
        files.Sort((a, b) => ImageLoader.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
        return files;
    }

    /// <summary>バイト数を「12.3 MB」のような表記にする。</summary>
    public static string FormatBytes(long bytes) => bytes switch
    {
        >= 1024L * 1024 * 1024 => $"{bytes / (1024.0 * 1024 * 1024):0.0} GB",
        >= 1024L * 1024 => $"{bytes / (1024.0 * 1024):0.0} MB",
        >= 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes} バイト",
    };

    public static PageLoadException TooLarge(long bytes, long limit) =>
        new($"ファイルが大きすぎます（{(bytes > 0 ? FormatBytes(bytes) : "不明")}、上限 {FormatBytes(limit)}）");
}

/// <summary>フォルダ内の画像ファイル</summary>
public sealed class FolderPageSource : IPageSource
{
    private readonly List<string> _files;
    private readonly LoadLimits _limits;

    public FolderPageSource(string folder, LoadLimits limits, List<string>? files = null)
    {
        SourcePath = folder;
        _limits = limits;
        if (files != null)
        {
            _files = files;
        }
        else
        {
            _files = Directory.EnumerateFiles(folder).Where(ImageLoader.IsImage).ToList();
            _files.Sort((a, b) => ImageLoader.NaturalCompare(Path.GetFileName(a), Path.GetFileName(b)));
        }
    }

    public string DisplayName => Path.GetFileName(SourcePath.TrimEnd('\\')) is { Length: > 0 } name ? name : SourcePath;
    public string SourcePath { get; }
    public int Count => _files.Count;

    public int IndexOf(string path) => _files.FindIndex(f => string.Equals(f, path, StringComparison.OrdinalIgnoreCase));

    public string GetName(int index) => Path.GetFileName(_files[index]);

    public string GetPath(int index) => _files[index];

    public BitmapSource Load(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = OpenImageFile(_files[index], _limits);
        return ImageLoader.Decode(stream, _limits.MaxPixels);
    }

    public PageFileInfo GetFileInfo(int index)
    {
        var info = new FileInfo(_files[index]);
        bool exists = info.Exists;
        return new PageFileInfo(info.Name, info.FullName, null,
            exists ? info.Length : null, exists ? info.CreationTime : null, exists ? info.LastWriteTime : null);
    }

    public byte[] ReadBytes(int index, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var stream = OpenImageFile(_files[index], _limits);
        var memory = new MemoryStream((int)stream.Length);
        stream.CopyTo(memory);
        return memory.ToArray();
    }

    /// <summary>
    /// 画像ファイルを開き、大きさが上限以下か確かめる。
    /// 表示中でもファイルを削除・移動できるように共有モードで開く（読み終えたらすぐ閉じること）。
    /// </summary>
    public static FileStream OpenImageFile(string path, LoadLimits limits)
    {
        var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (stream.Length > limits.MaxFileBytes)
        {
            long length = stream.Length;
            stream.Dispose();
            throw PageSource.TooLarge(length, limits.MaxFileBytes);
        }
        return stream;
    }

    public void Dispose() { }
}

/// <summary>圧縮ファイル（zip / rar / 7z / tar など）の中の画像。展開せずに必要な画像だけを読み出す。</summary>
public sealed class ArchivePageSource : IPageSource
{
    private readonly IArchive _archive;
    // 圧縮ファイルの中身を読むストリーム（SharpCompress は閉じないので、こちらで閉じる）
    private readonly FileStream _stream;
    private readonly List<IArchiveEntry> _entries;
    private readonly LoadLimits _limits;
    private bool _disposed;

    // SharpCompress の IArchive は複数スレッドから同時に読めないので、読み出しを 1 つずつに制限する
    private readonly object _lock = new();

    static ArchivePageSource()
    {
        // Shift_JIS（コードページ 932）を使えるようにする
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public ArchivePageSource(string path, LoadLimits limits)
    {
        SourcePath = path;
        _limits = limits;

        var options = new ReaderOptions
        {
            // UTF-8 の印がない zip のファイル名は Shift_JIS とみなす（日本の Windows で作られた zip の文字化け対策）
            ArchiveEncoding = new ArchiveEncoding { Default = Encoding.GetEncoding(932) },
        };
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        // パスを渡して開かせると、SharpCompress は分割された圧縮ファイルの続きを探して同じフォルダの中身を調べる。
        // ファイルが何万もあるネットワーク上のフォルダでは、それだけで 1 回十数秒かかったので、
        // 自分でファイルを開いてストリームとして渡す（分割された圧縮ファイルの続きは読まない）。
        // 表示中でもファイルを移動・削除できるよう、画像ファイルと同じく共有モードで開く。
        _stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete,
            bufferSize: 64 * 1024);
        try
        {
            _archive = ArchiveFactory.OpenArchive(_stream, options);
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
        OpenTime = System.Diagnostics.Stopwatch.GetElapsedTime(start);

        try
        {
            start = System.Diagnostics.Stopwatch.GetTimestamp();
            _entries = _archive.Entries
                .Where(e => !e.IsDirectory && e.Key != null && IsTargetImage(e.Key))
                .ToList();
            _entries.Sort((a, b) => CompareEntryPath(a.Key!, b.Key!));
            ListTime = System.Diagnostics.Stopwatch.GetElapsedTime(start);
        }
        catch
        {
            // 中の一覧を作る途中で失敗したら、圧縮ファイルを閉じてから失敗を伝える（開きっぱなしでロックしないように）
            _archive.Dispose();
            _stream.Dispose();
            throw;
        }
    }

    public string DisplayName => Path.GetFileName(SourcePath);
    public string SourcePath { get; }
    public int Count => _entries.Count;

    /// <summary>圧縮ファイルを開く（形式の判定まで）のにかかった時間（時間の記録用）</summary>
    public TimeSpan OpenTime { get; }

    /// <summary>中の一覧を作って並べるのにかかった時間（時間の記録用）</summary>
    public TimeSpan ListTime { get; }

    public string GetName(int index) => _entries[index].Key!.Replace('\\', '/');

    public BitmapSource Load(int index, CancellationToken token) =>
        ImageLoader.Decode(ReadEntry(index, token), _limits.MaxPixels);

    public PageFileInfo GetFileInfo(int index)
    {
        var entry = _entries[index];
        string key = GetName(index);
        // 圧縮ファイルに書かれた日時（書かれていないこともある）。zip の日時はふつう作った PC の地方時
        return new PageFileInfo(key[(key.LastIndexOf('/') + 1)..], key, SourcePath,
            entry.Size >= 0 ? entry.Size : null, entry.CreatedTime, entry.LastModifiedTime);
    }

    public byte[] ReadBytes(int index, CancellationToken token) => ReadEntry(index, token).ToArray();

    /// <summary>i 枚目の画像ファイルの中身を、上限を守りながらメモリに読み出す。</summary>
    public MemoryStream ReadEntry(int index, CancellationToken token)
    {
        var entry = _entries[index];
        long limit = _limits.MaxFileBytes;

        // 中のファイルに書かれた大きさで、まず断る（書かれた大きさは偽れるので、読みながらも数える）
        if (entry.Size > limit)
            throw PageSource.TooLarge(entry.Size, limit);

        var memory = new MemoryStream(entry.Size is > 0 and <= int.MaxValue ? (int)entry.Size : 0);
        lock (_lock)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);

            using var entryStream = entry.OpenEntryStream();
            CopyWithLimit(entryStream, memory, limit, token);
        }
        memory.Position = 0;
        return memory;
    }

    /// <summary>上限を超えたら、または中止されたら、途中でやめるコピー</summary>
    private static void CopyWithLimit(Stream source, Stream destination, long limit, CancellationToken token)
    {
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            total += read;
            if (total > limit)
                throw PageSource.TooLarge(-1, limit);
            destination.Write(buffer, 0, read);
        }
    }

    /// <summary>
    /// 圧縮ファイルを閉じる。読み出し中のページがあれば、その終わり（または中止）を待つので、
    /// UI スレッドからは呼ばず、中止を伝えてから別スレッドで呼ぶ。
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _archive.Dispose();
            _stream.Dispose();
        }
    }

    private static bool IsTargetImage(string key)
    {
        var path = key.Replace('\\', '/');
        var name = path[(path.LastIndexOf('/') + 1)..];

        // Mac で作られた zip に入っている管理用のファイルは除外する
        if (path.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase) || name.StartsWith("._"))
            return false;

        return ImageLoader.IsImage(name);
    }

    /// <summary>フォルダ部分 → ファイル名の順に、エクスプローラーと同じ並び順で比較する。</summary>
    private static int CompareEntryPath(string a, string b)
    {
        a = a.Replace('\\', '/');
        b = b.Replace('\\', '/');
        int sa = a.LastIndexOf('/');
        int sb = b.LastIndexOf('/');
        string dirA = sa >= 0 ? a[..sa] : "";
        string dirB = sb >= 0 ? b[..sb] : "";

        int result = CompareDirectory(dirA, dirB);
        if (result != 0) return result;
        return ImageLoader.NaturalCompare(a[(sa + 1)..], b[(sb + 1)..]);
    }

    private static int CompareDirectory(string a, string b)
    {
        var partsA = a.Length == 0 ? Array.Empty<string>() : a.Split('/');
        var partsB = b.Length == 0 ? Array.Empty<string>() : b.Split('/');
        for (int i = 0; i < Math.Min(partsA.Length, partsB.Length); i++)
        {
            int result = ImageLoader.NaturalCompare(partsA[i], partsB[i]);
            if (result != 0) return result;
        }
        // 浅い階層（親フォルダ直下）の画像を先にする
        return partsA.Length.CompareTo(partsB.Length);
    }
}
