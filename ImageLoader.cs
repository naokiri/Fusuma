using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fusuma;

/// <summary>
/// 画像のデコードと、ファイル名の判定・並べ替えを扱う。
/// デコードは Windows 標準の WIC（Windows Imaging Component）が行う。
/// </summary>
public static class ImageLoader
{
    // WebP / HEIC / AVIF は、Windows に対応する拡張機能（Microsoft Store の
    // 「WebP 画像拡張機能」「HEIF 画像拡張機能」など）が入っていれば読める
    public static readonly string[] Extensions =
    {
        ".jpg", ".jpeg", ".jpe", ".jfif", ".png", ".gif", ".bmp", ".dib",
        ".tif", ".tiff", ".ico", ".jxr", ".wdp", ".webp", ".heic", ".heif", ".avif",
    };

    private static readonly HashSet<string> ExtensionSet = new(Extensions, StringComparer.OrdinalIgnoreCase);

    public static bool IsImage(string fileName) => ExtensionSet.Contains(Path.GetExtension(fileName));

    /// <summary>エクスプローラーと同じ並び順で比較する（"2.jpg" &lt; "10.jpg"）。</summary>
    public static int NaturalCompare(string a, string b) => StrCmpLogicalW(a, b);

    /// <summary>
    /// 画像をデコードする。stream はシーク可能である必要がある。
    /// 縦×横が maxPixels を超える画像は、展開する前に断る（ファイルは小さくても展開すると巨大になる画像への対策）。
    /// 別スレッドから呼んでも UI スレッドで使えるよう Freeze して返す。
    /// </summary>
    public static BitmapSource Decode(Stream stream, long maxPixels) => DecodeCore(stream, maxPixels, thumbnailBox: 0);

    /// <summary>
    /// サムネイル用に、長いほうの辺が box ピクセル以下になるよう縮小しながらデコードする。
    /// JPEG などは縮小しながら読めるので、元の大きさで展開するより速く、メモリも少なくて済む。
    /// </summary>
    public static BitmapSource DecodeThumbnail(Stream stream, long maxPixels, int box) =>
        DecodeCore(stream, maxPixels, Math.Max(1, box));

    /// <summary>形式は読めたが中身を読めなかった（大きすぎる、とは区別する）</summary>
    private sealed class UnreadableImageException() : PageLoadException(UnreadableMessage);

    private const string UnreadableMessage = "画像として読み込めません（壊れているか、対応していない形式です）";

    private static BitmapSource DecodeCore(Stream stream, long maxPixels, int thumbnailBox)
    {
        try
        {
            return DecodeOnce(stream, maxPixels, thumbnailBox, orientationOverride: null);
        }
        catch (UnreadableImageException)
        {
            // JPEG の EXIF や Photoshop の情報など、画像に付いている情報が少し壊れているだけで、
            // WPF は画像全体を読めないことにしてしまう（ほかのビューアは無視して表示する）。
            // そこで、付いている情報を外して読み直す。画素と色の情報（ICC プロファイル）はそのまま。
            stream.Position = 0;
            var bytes = ReadAll(stream);
            if (JpegMetadata.Strip(bytes) is not { } stripped) throw;
            // 向きの情報（EXIF）も外れるので、外す前に読めるだけ読んでおく
            int orientation = ReadOrientationSafely(bytes);
            return DecodeOnce(new MemoryStream(stripped, writable: false), maxPixels, thumbnailBox, orientation);
        }
    }

    private static byte[] ReadAll(Stream stream)
    {
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    /// <summary>EXIF の向きを、読めなければ 1（そのまま）として読む</summary>
    private static int ReadOrientationSafely(byte[] bytes)
    {
        try
        {
            var probe = BitmapDecoder.Create(new MemoryStream(bytes, writable: false),
                BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            return ReadOrientation(probe.Frames[0]);
        }
        catch
        {
            return 1;
        }
    }

    /// <param name="orientationOverride">向き（付いている情報を外して読み直すときに、外す前に読んだもの）</param>
    private static BitmapSource DecodeOnce(Stream stream, long maxPixels, int thumbnailBox, int? orientationOverride)
    {
        BitmapFrame header;
        BitmapSource frame;
        try
        {
            // まずヘッダーだけを読んで大きさを確かめる（DelayCreation + None なので画素は展開しない）
            var probe = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            header = probe.Frames[0];
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException)
        {
            // WIC は形式を判定できないと「イメージング コンポーネントが見つかりません」と言うので、わかりやすく言い換える
            throw new UnreadableImageException();
        }

        int width = header.PixelWidth;
        int height = header.PixelHeight;
        long pixels = (long)width * height;
        if (pixels > maxPixels)
        {
            throw new PageLoadException(
                $"画像が大きすぎます（{width}×{height}、上限 {maxPixels / 1_000_000.0:0.#} メガピクセル）");
        }

        int orientation = 1;
        try
        {
            if (thumbnailBox > 0)
            {
                // サムネイルは縮小しながら読む。向き情報は縮小前のヘッダーから読む
                orientation = orientationOverride ?? ReadOrientation(header);
                stream.Position = 0;
                var image = new BitmapImage();
                image.BeginInit();
                image.StreamSource = stream;
                image.CacheOption = BitmapCacheOption.OnLoad;
                if (width >= height) image.DecodePixelWidth = Math.Min(thumbnailBox, width);
                else image.DecodePixelHeight = Math.Min(thumbnailBox, height);
                image.EndInit();
                frame = image;
            }
            else
            {
                stream.Position = 0;
                var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                frame = decoder.Frames[0];
                orientation = orientationOverride ?? ReadOrientation(frame);
            }
        }
        catch (Exception ex) when (ex is NotSupportedException or FileFormatException or ArgumentException)
        {
            throw new UnreadableImageException();
        }

        // スマホ写真などの EXIF の向き情報を反映する（WPF は自動では回転しない）
        frame = ApplyOrientation(frame, orientation);
        frame.Freeze();
        return frame;
    }

    private static int ReadOrientation(BitmapSource frame)
    {
        if (frame.Metadata is not BitmapMetadata metadata) return 1;
        foreach (var query in new[] { "/app1/ifd/{ushort=274}", "/ifd/{ushort=274}" })
        {
            try
            {
                if (metadata.ContainsQuery(query) && metadata.GetQuery(query) is ushort value)
                    return value;
            }
            catch
            {
                // 形式によってはそのクエリに対応していないので無視する
            }
        }
        return 1;
    }

    private static BitmapSource ApplyOrientation(BitmapSource source, int orientation)
    {
        // EXIF Orientation: 1=そのまま, 2=左右反転, 3=180°, 4=上下反転,
        // 5=左右反転+270°, 6=90°, 7=左右反転+90°, 8=270°（いずれも時計回り）
        var (flip, angle) = orientation switch
        {
            2 => (true, 0),
            3 => (false, 180),
            4 => (true, 180),
            5 => (true, 270),
            6 => (false, 90),
            7 => (true, 90),
            8 => (false, 270),
            _ => (false, 0),
        };
        if (!flip && angle == 0) return source;

        var transform = new TransformGroup();
        if (flip) transform.Children.Add(new ScaleTransform(-1, 1));
        if (angle != 0) transform.Children.Add(new RotateTransform(angle));
        return new TransformedBitmap(source, transform);
    }

    /// <summary>展開後の画像がメモリで占める大きさ（バイト）の目安</summary>
    public static long ByteSize(BitmapSource bitmap) =>
        (long)bitmap.PixelWidth * bitmap.PixelHeight * Math.Max(1, (bitmap.Format.BitsPerPixel + 7) / 8);

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int StrCmpLogicalW(string x, string y);
}
