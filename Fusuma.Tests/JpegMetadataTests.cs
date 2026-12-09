using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fusuma.Tests;

/// <summary>
/// 付いている情報（EXIF・Photoshop の情報）が少し壊れているだけの JPEG を読めるようにする。
/// テスト用の JPEG はその場で作り、実際に見つかった壊れ方と同じ形の区切りを差し込む。
/// </summary>
public class JpegMetadataTests
{
    private const long MaxPixels = 100_000_000;

    // EXIF の 2 つ目の IFD（サムネイルの情報）の Compression を、本来の SHORT ではなく LONG で書いたもの
    private static byte[] BadExif()
    {
        var tiff = new List<byte> { (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 };
        // IFD0：項目 0 個、次の IFD は 14 バイト目
        tiff.AddRange(new byte[] { 0x00, 0x00, 0x0E, 0x00, 0x00, 0x00 });
        // IFD1：Compression (0x0103) を LONG (4) で 1 個、値 6
        tiff.AddRange(new byte[] { 0x01, 0x00, 0x03, 0x01, 0x04, 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00 });
        return Segment(0xE1, "Exif\0\0"u8.ToArray().Concat(tiff).ToArray());
    }

    // Photoshop の IPTC の資源の大きさが、区切りの中に収まらない値（0x1C01）になっているもの
    private static byte[] BadPhotoshop()
    {
        var data = new List<byte>();
        data.AddRange("Photoshop 3.0\0"u8.ToArray());
        data.AddRange("8BIM"u8.ToArray());
        data.AddRange(new byte[] { 0x04, 0x04, 0x00, 0x00, 0x00, 0x00, 0x1C, 0x01 });
        data.AddRange(new byte[] { 0x5A, 0x00, 0x03, 0x1B, 0x25, 0x47, 0x1C, 0x02, 0x00, 0x00, 0x02, 0x00, 0x2F, 0x00 });
        return Segment(0xED, data.ToArray());
    }

    // 正しい EXIF で、向き（Orientation, 0x0112）を 6（時計回りに 90°）にしたもの
    private static byte[] ExifOrientation6()
    {
        var tiff = new byte[]
        {
            (byte)'I', (byte)'I', 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00,
            0x01, 0x00, 0x12, 0x01, 0x03, 0x00, 0x01, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x00,
        };
        return Segment(0xE1, "Exif\0\0"u8.ToArray().Concat(tiff).ToArray());
    }

    private static byte[] Segment(byte marker, byte[] payload)
    {
        int length = payload.Length + 2;
        return new byte[] { 0xFF, marker, (byte)(length >> 8), (byte)length }.Concat(payload).ToArray();
    }

    /// <summary>横 40・縦 20 の JPEG を作り、SOI の直後に区切りを差し込む</summary>
    private static byte[] MakeJpeg(params byte[][] segments)
    {
        byte[] plain = RunSta(() =>
        {
            var pixels = new byte[40 * 20 * 3];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7);
            var bitmap = BitmapSource.Create(40, 20, 96, 96, PixelFormats.Rgb24, null, pixels, 40 * 3);
            var encoder = new JpegBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var ms = new MemoryStream();
            encoder.Save(ms);
            return ms.ToArray();
        });
        return plain.Take(2).Concat(segments.SelectMany(s => s)).Concat(plain.Skip(2)).ToArray();
    }

    /// <summary>Fusuma を通さずに WPF でそのまま読む（壊れ方が本当に WPF を失敗させるか確かめる）</summary>
    private static void PlainWpfDecode(byte[] jpeg) => RunSta(() =>
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(jpeg), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        return decoder.Frames[0].PixelWidth;
    });

    [Fact]
    public void EXIFが壊れていても読める()
    {
        var jpeg = MakeJpeg(BadExif());
        Assert.ThrowsAny<Exception>(() => PlainWpfDecode(jpeg));

        var image = RunSta(() => ImageLoader.Decode(new MemoryStream(jpeg), MaxPixels));
        Assert.Equal((40, 20), (image.PixelWidth, image.PixelHeight));
    }

    [Fact]
    public void Photoshopの情報が壊れていても読める()
    {
        var jpeg = MakeJpeg(BadPhotoshop());
        Assert.ThrowsAny<Exception>(() => PlainWpfDecode(jpeg));

        var image = RunSta(() => ImageLoader.Decode(new MemoryStream(jpeg), MaxPixels));
        Assert.Equal((40, 20), (image.PixelWidth, image.PixelHeight));
    }

    [Fact]
    public void サムネイルも読める()
    {
        var jpeg = MakeJpeg(BadPhotoshop());
        var thumbnail = RunSta(() => ImageLoader.DecodeThumbnail(new MemoryStream(jpeg), MaxPixels, 10));
        Assert.Equal(10, Math.Max(thumbnail.PixelWidth, thumbnail.PixelHeight));
    }

    [Fact]
    public void 読み直すときも元の向きを使う()
    {
        // 正しい EXIF の向き（90°）と、壊れた Photoshop の情報の両方が付いている
        var jpeg = MakeJpeg(ExifOrientation6(), BadPhotoshop());
        Assert.ThrowsAny<Exception>(() => PlainWpfDecode(jpeg));

        var image = RunSta(() => ImageLoader.Decode(new MemoryStream(jpeg), MaxPixels));
        Assert.Equal((20, 40), (image.PixelWidth, image.PixelHeight)); // 縦横が入れ替わる
    }

    [Fact]
    public void 画像として壊れているものは今までどおり読めないと言う()
    {
        // JPEG の始まりの印のあとが壊れている（外す情報もない）
        var garbage = new byte[] { 0xFF, 0xD8, 0x00, 0x01, 0x02 };
        var error = Assert.ThrowsAny<Exception>(() => RunSta(() => ImageLoader.Decode(new MemoryStream(garbage), MaxPixels)));
        Assert.IsAssignableFrom<PageLoadException>(error);
        Assert.Contains("画像として読み込めません", error.Message);
    }

    [Fact]
    public void 外すのは画素に要らない情報だけ()
    {
        byte[] icc = Segment(0xE2, "ICC_PROFILE\0"u8.ToArray().Concat(new byte[] { 1, 1 }).ToArray());
        byte[] adobe = Segment(0xEE, "Adobe"u8.ToArray().Concat(new byte[7]).ToArray());
        var jpeg = MakeJpeg(BadExif(), icc, BadPhotoshop(), adobe);

        var stripped = JpegMetadata.Strip(jpeg)!;
        Assert.Equal(jpeg.Length - BadExif().Length - BadPhotoshop().Length, stripped.Length);
        Assert.True(Contains(stripped, icc));
        Assert.True(Contains(stripped, adobe));
        Assert.False(Contains(stripped, BadExif()));
    }

    [Fact]
    public void 外すものがない_JPEGでない_形が崩れているならnull()
    {
        Assert.Null(JpegMetadata.Strip(MakeJpeg()));
        Assert.Null(JpegMetadata.Strip("\x89PNG\r\n"u8.ToArray()));
        Assert.Null(JpegMetadata.Strip(new byte[] { 0xFF, 0xD8, 0xFF, 0xE1, 0x7F, 0xFF, 0x00 })); // 長さがはみ出す
    }

    private static bool Contains(byte[] haystack, byte[] needle)
    {
        for (int i = 0; i + needle.Length <= haystack.Length; i++)
            if (haystack.AsSpan(i, needle.Length).SequenceEqual(needle)) return true;
        return false;
    }

    /// <summary>WPF の部品は STA のスレッドでしか使えないので、別のスレッドで動かす</summary>
    private static T RunSta<T>(Func<T> func)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = func(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}
