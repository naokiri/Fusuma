using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fusuma;

/// <summary>
/// 作ったサムネイルをディスクに保存しておき、次に起動したときも作り直さずに使う。
/// ・保存先は設定ファイルの隣の thumbnails フォルダ（--settings で別の設定を使うときは、そちらの隣）
/// ・元のファイルのパス・更新日時・大きさ・サムネイルの大きさが同じときだけ使う（元のファイルが変われば作り直す）
/// ・合計が上限を超えたら、長く使っていないものから消す
/// ・壊れた保存ファイルは使わずに消し、作り直す
/// 別スレッドから呼んでよい。
/// </summary>
public sealed class ThumbnailDiskCache
{
    private const string ThumbExtension = ".thumb";
    private const string ErrorExtension = ".error";
    private const string TempExtension = ".tmp";
    private const int SavesPerPrune = 200;

    /// <summary>
    /// 「作れなかった」記録の先頭に付ける、画像の読み方の版。読み方を直して前は読めなかったものが読めるようになったら上げる。
    /// 版の違う記録（付いていない古いものを含む）は使わずに消し、もう一度作ってみる。
    /// 2：付いている情報（EXIF など）が少し壊れている JPEG を、情報を外して読み直すようにした。
    /// </summary>
    private const string ErrorVersionLine = "#decoder=2\n";

    private readonly long _maxBytes;
    private int _savesSincePrune;
    private int _pruning;

    public ThumbnailDiskCache(string folder, long maxBytes)
    {
        Folder = folder;
        _maxBytes = maxBytes;
    }

    public string Folder { get; }

    /// <summary>
    /// 保存ファイルの名前にする鍵。パスは大文字・小文字を区別しない（Windows のパスと同じ）。
    /// 保存の形式を変えたときは末尾の版を上げて、古いものを使わないようにする。
    /// </summary>
    public static string KeyOf(string path, DateTime lastWriteUtc, long size, int box)
    {
        string text = $"{path.ToUpperInvariant()}|{lastWriteUtc.Ticks}|{size}|{box}|v1";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)), 0, 16);
    }

    /// <summary>
    /// 保存してあるサムネイル（または「作れなかった」という記録）を読む。なければ false。
    /// </summary>
    public bool TryGet(string key, out BitmapSource? bitmap, out string? error)
    {
        bitmap = null;
        error = null;

        string thumbPath = PathOf(key, ThumbExtension);
        if (File.Exists(thumbPath))
        {
            try
            {
                var image = new BitmapImage();
                using (var stream = new MemoryStream(File.ReadAllBytes(thumbPath)))
                {
                    image.BeginInit();
                    image.StreamSource = stream;
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.EndInit();
                }
                image.Freeze();
                bitmap = image;
                Touch(thumbPath);
                return true;
            }
            catch
            {
                // 書きかけ・壊れた保存ファイルは消して作り直させる
                TryDelete(thumbPath);
                return false;
            }
        }

        string errorPath = PathOf(key, ErrorExtension);
        if (File.Exists(errorPath))
        {
            try
            {
                string text = File.ReadAllText(errorPath, Encoding.UTF8);
                if (!text.StartsWith(ErrorVersionLine, StringComparison.Ordinal))
                {
                    // 前の読み方で読めなかったもの。今なら読めるかもしれないので作り直させる
                    TryDelete(errorPath);
                    return false;
                }
                error = text[ErrorVersionLine.Length..];
                Touch(errorPath);
                return true;
            }
            catch
            {
                TryDelete(errorPath);
                return false;
            }
        }
        return false;
    }

    /// <summary>サムネイルを保存する。失敗しても何もしない（次回また作るだけ）。</summary>
    public void Save(string key, BitmapSource bitmap)
    {
        try
        {
            BitmapEncoder encoder = HasAlpha(bitmap.Format)
                ? new PngBitmapEncoder()          // 透明な部分を残す
                : new JpegBitmapEncoder { QualityLevel = 90 };
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            WriteAtomically(PathOf(key, ThumbExtension), stream => encoder.Save(stream));
        }
        catch
        {
        }
        AfterSave();
    }

    /// <summary>
    /// 「このファイルからはサムネイルを作れない」と記録する（画像が入っていない、壊れている、など）。
    /// 一時的な失敗（ネットワークが切れた、など）は記録しないこと。
    /// </summary>
    public void SaveError(string key, string message)
    {
        try
        {
            byte[] bytes = Encoding.UTF8.GetBytes(ErrorVersionLine + message);
            WriteAtomically(PathOf(key, ErrorExtension), stream => stream.Write(bytes));
        }
        catch
        {
        }
        AfterSave();
    }

    /// <summary>合計が上限を超えていたら、長く使っていないものから消す（上限の 9 割まで）。</summary>
    public void Prune()
    {
        if (Interlocked.Exchange(ref _pruning, 1) == 1) return;
        try
        {
            if (!Directory.Exists(Folder)) return;
            var files = new DirectoryInfo(Folder).EnumerateFiles().ToList();

            // 書きかけのまま残った一時ファイルは消す
            foreach (var temp in files.Where(f => f.Extension == TempExtension && f.LastWriteTimeUtc < DateTime.UtcNow.AddHours(-1)))
                TryDelete(temp.FullName);

            var entries = files
                .Where(f => f.Extension is ThumbExtension or ErrorExtension)
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();
            long total = entries.Sum(f => f.Length);
            long target = _maxBytes / 10 * 9;
            if (total <= _maxBytes) return;

            foreach (var file in entries)
            {
                if (total <= target) break;
                if (TryDelete(file.FullName)) total -= file.Length;
            }
        }
        catch
        {
            // フォルダが読めないなどは、次の機会にまた試す
        }
        finally
        {
            Volatile.Write(ref _pruning, 0);
        }
    }

    public void PruneInBackground() => Task.Run(Prune);

    private void AfterSave()
    {
        if (Interlocked.Increment(ref _savesSincePrune) % SavesPerPrune == 0)
            PruneInBackground();
    }

    private string PathOf(string key, string extension) => Path.Combine(Folder, key + extension);

    /// <summary>一時ファイルに書いてから置き換える（途中で止まっても壊れたファイルを残さない）</summary>
    private void WriteAtomically(string path, Action<Stream> write)
    {
        Directory.CreateDirectory(Folder);
        string temp = path + "." + Guid.NewGuid().ToString("N") + TempExtension;
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                write(stream);
            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            TryDelete(temp);
        }
    }

    // 使ったものの日時を新しくして、上限を超えたときに残るようにする
    private static void Touch(string path)
    {
        try { File.SetLastWriteTimeUtc(path, DateTime.UtcNow); } catch { }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (!File.Exists(path)) return false;
            File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static readonly HashSet<PixelFormat> OpaqueFormats = new()
    {
        PixelFormats.Bgr24, PixelFormats.Bgr32, PixelFormats.Rgb24, PixelFormats.Gray8, PixelFormats.Gray16,
        PixelFormats.Bgr555, PixelFormats.Bgr565, PixelFormats.Bgr101010, PixelFormats.Rgb48, PixelFormats.Cmyk32,
    };

    private static bool HasAlpha(PixelFormat format) => !OpaqueFormats.Contains(format);
}
