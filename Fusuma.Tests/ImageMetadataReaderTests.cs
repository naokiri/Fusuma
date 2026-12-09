using System.Buffers.Binary;
using System.Text;

namespace Fusuma.Tests;

public class ImageMetadataReaderTests
{
    static ImageMetadataReaderTests() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    // ---------------------------------------------------------------
    // テスト用の EXIF（TIFF）を組み立てる部品
    // ---------------------------------------------------------------

    private sealed record Entry(ushort Tag, ushort Type, uint Count, byte[] Data);

    private sealed class Ifd
    {
        public List<Entry> Entries { get; } = new();
        public Ifd? Exif { get; set; }
        public Ifd? Gps { get; set; }

        public Ifd Ascii(ushort tag, string text, Encoding? encoding = null)
        {
            var bytes = (encoding ?? Encoding.ASCII).GetBytes(text).Append((byte)0).ToArray();
            Entries.Add(new(tag, 2, (uint)bytes.Length, bytes));
            return this;
        }
        public Ifd Short(ushort tag, params ushort[] values) { Entries.Add(new(tag, 3, (uint)values.Length, values.SelectMany(v => new[] { (byte)v, (byte)(v >> 8) }).ToArray())); return this; }
        public Ifd Long(ushort tag, uint value) { Entries.Add(new(tag, 4, 1, BitConverter.GetBytes(value))); return this; }
        public Ifd Rational(ushort tag, params (uint N, uint D)[] values)
        {
            Entries.Add(new(tag, 5, (uint)values.Length, values.SelectMany(v => BitConverter.GetBytes(v.N).Concat(BitConverter.GetBytes(v.D))).ToArray()));
            return this;
        }
        public Ifd SRational(ushort tag, int n, int d) { Entries.Add(new(tag, 10, 1, BitConverter.GetBytes(n).Concat(BitConverter.GetBytes(d)).ToArray())); return this; }
        public Ifd Bytes(ushort tag, ushort type, byte[] data) { Entries.Add(new(tag, type, (uint)data.Length, data)); return this; }
    }

    /// <summary>リトルエンディアンの TIFF にする（Exif・GPS の IFD は後ろに置き、場所を指す項目を足す）</summary>
    private static byte[] Tiff(Ifd root)
    {
        var output = new List<byte> { (byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0 };
        Write(root, output);
        return output.ToArray();
    }

    private static void Write(Ifd ifd, List<byte> output)
    {
        var entries = ifd.Entries.ToList();
        // 子の IFD を指す項目（場所は後で埋める）
        if (ifd.Exif != null) entries.Add(new(0x8769, 4, 1, new byte[4]));
        if (ifd.Gps != null) entries.Add(new(0x8825, 4, 1, new byte[4]));
        entries.Sort((a, b) => a.Tag.CompareTo(b.Tag));

        int start = output.Count;
        int dataStart = start + 2 + entries.Count * 12 + 4;
        var data = new List<byte>();
        var pointerSlots = new Dictionary<ushort, int>();
        output.AddRange(BitConverter.GetBytes((ushort)entries.Count));
        foreach (var e in entries)
        {
            output.AddRange(BitConverter.GetBytes(e.Tag));
            output.AddRange(BitConverter.GetBytes(e.Type));
            output.AddRange(BitConverter.GetBytes(e.Count));
            if (e.Tag is 0x8769 or 0x8825) pointerSlots[e.Tag] = output.Count;
            if (e.Data.Length <= 4)
            {
                output.AddRange(e.Data.Concat(new byte[4 - e.Data.Length]));
            }
            else
            {
                output.AddRange(BitConverter.GetBytes((uint)(dataStart + data.Count)));
                data.AddRange(e.Data);
                if (data.Count % 2 == 1) data.Add(0);
            }
        }
        output.AddRange(new byte[4]); // 次の IFD はなし
        output.AddRange(data);

        foreach (var (tag, child) in new[] { ((ushort)0x8769, ifd.Exif), ((ushort)0x8825, ifd.Gps) })
        {
            if (child == null) continue;
            var offset = BitConverter.GetBytes((uint)output.Count);
            for (int i = 0; i < 4; i++) output[pointerSlots[tag] + i] = offset[i];
            Write(child, output);
        }
    }

    private static byte[] Jpeg(params byte[][] segments)
    {
        var bytes = new List<byte> { 0xFF, 0xD8 };
        foreach (var s in segments) bytes.AddRange(s);
        // SOF0：8 ビット、縦 20、横 40、3 色成分（中身は読まないので最小限）
        bytes.AddRange(new byte[] { 0xFF, 0xC0, 0x00, 0x11, 8, 0, 20, 0, 40, 3, 1, 0x22, 0, 2, 0x11, 1, 3, 0x11, 1 });
        bytes.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x02, 0x00, 0xFF, 0xD9 });
        return bytes.ToArray();
    }

    private static byte[] Segment(byte marker, byte[] payload)
    {
        int length = payload.Length + 2;
        return new byte[] { 0xFF, marker, (byte)(length >> 8), (byte)length }.Concat(payload).ToArray();
    }

    private static byte[] ExifSegment(byte[] tiff) => Segment(0xE1, "Exif\0\0"u8.ToArray().Concat(tiff).ToArray());

    private static string? ValueOf(ImageMetadata metadata, string name) =>
        metadata.Fields.FirstOrDefault(f => f.Name == name)?.Value;

    // ---------------------------------------------------------------

    [Fact]
    public void カメラで撮った写真のEXIFを読みやすくして出す()
    {
        var root = new Ifd()
            .Ascii(0x010F, "Canon")
            .Ascii(0x0110, "EOS R6")
            .Short(0x0112, 6)
            .Ascii(0x0131, "Adobe Photoshop CC 2014 (Windows)");
        root.Exif = new Ifd()
            .Rational(0x829A, (1, 250))
            .Rational(0x829D, (28, 10))
            .Short(0x8827, 200)
            .Ascii(0x9003, "2024:05:01 10:20:30")
            .SRational(0x9204, -1, 3)
            .Short(0x9209, 0x10)
            .Rational(0x920A, (50, 1))
            .Short(0xA405, 75)
            .Ascii(0xA434, "RF24-105mm F4 L IS USM");
        root.Gps = new Ifd()
            .Ascii(0x0001, "N")
            .Rational(0x0002, (35, 1), (40, 1), (3000, 100))
            .Ascii(0x0003, "E")
            .Rational(0x0004, (139, 1), (45, 1), (0, 1))
            .Bytes(0x0005, 1, new byte[] { 0 })
            .Rational(0x0006, (405, 10));

        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root))));

        Assert.Equal("JPEG", m.Format);
        Assert.Equal("Canon", ValueOf(m, "メーカー"));
        Assert.Equal("EOS R6", ValueOf(m, "機種"));
        Assert.Equal("時計回りに 90° 回転", ValueOf(m, "向き"));
        Assert.Equal("1/250 秒", ValueOf(m, "露出時間"));
        Assert.Equal("f/2.8", ValueOf(m, "F 値"));
        Assert.Equal("200", ValueOf(m, "ISO 感度"));
        Assert.Equal("2024:05:01 10:20:30", ValueOf(m, "撮影日時"));
        Assert.Equal("-0.3 EV", ValueOf(m, "露出補正"));
        Assert.Equal("発光せず", ValueOf(m, "フラッシュ"));
        Assert.Equal("50 mm", ValueOf(m, "焦点距離"));
        Assert.Equal("75 mm", ValueOf(m, "35mm 換算焦点距離"));
        Assert.Equal("RF24-105mm F4 L IS USM", ValueOf(m, "レンズ"));
        Assert.Equal("北緯 35.675000°", ValueOf(m, "緯度"));
        Assert.Equal("東経 139.750000°", ValueOf(m, "経度"));
        Assert.Equal("40.5 m", ValueOf(m, "高度"));
        Assert.Equal("8 ビット × 3 色成分", ValueOf(m, "ビット数"));
        Assert.Equal("ベースライン", ValueOf(m, "符号化"));
    }

    [Fact]
    public void まとまりの順に並べる_説明が先頭()
    {
        var root = new Ifd()
            .Ascii(0x010F, "Canon")
            .Ascii(0x0131, "GIMP")
            .Ascii(0x010E, "夏の海", Encoding.UTF8);
        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root))));
        var groups = m.Fields.Select(f => f.Group).Distinct().ToList();
        Assert.Equal(new[] { "説明", "画像", "撮影" }, groups);
        Assert.Equal("夏の海", ValueOf(m, "説明"));
    }

    [Fact]
    public void 説明_作者_Windowsのタイトルやキーワード_コメントを読む()
    {
        var root = new Ifd()
            .Ascii(0x010E, "古いソフトの説明", Encoding.GetEncoding(932)) // Shift_JIS
            .Ascii(0x013B, "山田", Encoding.UTF8)
            .Bytes(0x9C9B, 1, Encoding.Unicode.GetBytes("タイトル\0"))
            .Bytes(0x9C9E, 1, Encoding.Unicode.GetBytes("海;夏\0"));
        root.Exif = new Ifd().Bytes(0x9286, 7, "ASCII\0\0\0hello"u8.ToArray());
        var comment = Segment(0xFE, "JPEG のコメント"u8.ToArray());

        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root)), comment));

        Assert.Equal("古いソフトの説明", ValueOf(m, "説明"));
        Assert.Equal("山田", ValueOf(m, "作者"));
        Assert.Equal("タイトル", ValueOf(m, "タイトル"));
        Assert.Equal("海;夏", ValueOf(m, "キーワード"));
        Assert.Equal("hello", ValueOf(m, "ユーザーコメント"));
        Assert.Equal("JPEG のコメント", ValueOf(m, "コメント"));
        Assert.All(m.Fields.Where(f => f.Name is "説明" or "作者" or "タイトル" or "キーワード" or "コメント"),
            f => Assert.Equal("説明", f.Group));
    }

    [Fact]
    public void 型が規格と違っても数として読めれば読む_読めないファイルの原因になった壊れ方()
    {
        // 向きを SHORT ではなく LONG で書いたもの
        var root = new Ifd().Long(0x0112, 3).Ascii(0x0110, "X");
        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root))));
        Assert.Equal("180° 回転", ValueOf(m, "向き"));
        Assert.Equal("X", ValueOf(m, "機種"));
    }

    [Fact]
    public void 出さない項目_縮小画像やメーカー独自の情報は出さない()
    {
        var root = new Ifd().Ascii(0x0110, "X").Bytes(0x02BC, 1, new byte[200]);
        root.Exif = new Ifd().Bytes(0x927C, 7, new byte[300]).Rational(0x9201, (8, 1));
        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root))));
        Assert.Equal(new[] { "機種", "ビット数", "符号化" }, m.Fields.Select(f => f.Name).OrderBy(n => n == "機種" ? 0 : 1).ToArray());
    }

    [Fact]
    public void 名前のわからない項目はタグの番号で出す_大きな塊は大きさだけ()
    {
        var root = new Ifd().Ascii(0x1234, "abc").Bytes(0x1235, 7, new byte[100]).Short(0x1236, 1, 2, 3);
        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(Tiff(root))));
        Assert.Equal("abc", ValueOf(m, "タグ 0x1234"));
        Assert.Equal("（100 バイトのデータ）", ValueOf(m, "タグ 0x1235"));
        Assert.Equal("1, 2, 3", ValueOf(m, "タグ 0x1236"));
        Assert.All(m.Fields.Where(f => f.Name.StartsWith("タグ")), f => Assert.Equal("その他", f.Group));
    }

    [Fact]
    public void ビッグエンディアンのEXIFも読む()
    {
        // MM、IFD0 に 機種 "Z"（ASCII 2 文字なので値の欄に入る）
        var tiff = new byte[] { (byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x10, 0, 2, 0, 0, 0, 2, (byte)'Z', 0, 0, 0, 0, 0, 0, 0 };
        var m = ImageMetadataReader.Read(Jpeg(ExifSegment(tiff)));
        Assert.Equal("Z", ValueOf(m, "機種"));
    }

    [Fact]
    public void 壊れたEXIFでも例外を出さず_読めたところまで返す()
    {
        var good = Tiff(new Ifd().Ascii(0x0110, "OK").Ascii(0x010F, "Maker name"));
        // 値の場所がはみ出す
        var outOfRange = (byte[])good.Clone();
        BinaryPrimitives.WriteUInt32LittleEndian(outOfRange.AsSpan(8 + 2 + 8), 0xFFFFFF00);
        // IFD が自分自身を指してぐるぐる回る
        var loop = Tiff(new Ifd().Long(0x8769, 8));
        // 項目の数が大きすぎる・途中で切れている
        var tooMany = good.Take(8).Concat(new byte[] { 0xFF, 0xFF }).ToArray();
        var cut = good.Take(good.Length / 2).ToArray();

        foreach (var tiff in new[] { outOfRange, loop, tooMany, cut, Array.Empty<byte>(), new byte[] { 1, 2, 3 } })
        {
            var m = ImageMetadataReader.Read(Jpeg(ExifSegment(tiff)));
            Assert.Equal("JPEG", m.Format);
        }
        Assert.Equal("OK", ValueOf(ImageMetadataReader.Read(Jpeg(ExifSegment(outOfRange))), "機種"));
        Assert.Null(ValueOf(ImageMetadataReader.Read(Jpeg(ExifSegment(outOfRange))), "メーカー"));
    }

    [Fact]
    public void PNGの文字情報とEXIFを読む()
    {
        static byte[] Chunk(string type, byte[] data) =>
            BitConverter.GetBytes(BinaryPrimitives.ReverseEndianness(data.Length))
                .Concat(Encoding.ASCII.GetBytes(type)).Concat(data).Concat(new byte[4]).ToArray();
        var ihdr = new byte[] { 0, 0, 0, 40, 0, 0, 0, 20, 8, 6, 0, 0, 0 };
        var png = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }
            .Concat(Chunk("IHDR", ihdr))
            .Concat(Chunk("tEXt", "Title\0Sunset"u8.ToArray()))
            .Concat(Chunk("iTXt", "Description\0\0\0ja\0\0夕焼け"u8.ToArray()))
            .Concat(Chunk("eXIf", Tiff(new Ifd().Ascii(0x0110, "Pixel 8"))))
            .Concat(Chunk("IEND", Array.Empty<byte>()))
            .ToArray();

        var m = ImageMetadataReader.Read(png);
        Assert.Equal("PNG", m.Format);
        Assert.Equal("Sunset", ValueOf(m, "タイトル"));
        Assert.Equal("夕焼け", ValueOf(m, "説明"));
        Assert.Equal("Pixel 8", ValueOf(m, "機種"));
        Assert.Equal("RGB＋透明", ValueOf(m, "色の種類"));
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0 }, "JPEG")]
    [InlineData(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, "PNG")]
    [InlineData(new byte[] { (byte)'G', (byte)'I', (byte)'F', (byte)'8', (byte)'9', (byte)'a' }, "GIF")]
    [InlineData(new byte[] { (byte)'B', (byte)'M', 0, 0 }, "BMP")]
    [InlineData(new byte[] { (byte)'I', (byte)'I', 42, 0 }, "TIFF")]
    [InlineData(new byte[] { (byte)'R', (byte)'I', (byte)'F', (byte)'F', 0, 0, 0, 0, (byte)'W', (byte)'E', (byte)'B', (byte)'P' }, "WebP")]
    [InlineData(new byte[] { 0, 0, 0, 0x1C, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'a', (byte)'v', (byte)'i', (byte)'f' }, "AVIF")]
    [InlineData(new byte[] { 0, 0, 0, 0x1C, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'h', (byte)'e', (byte)'i', (byte)'c' }, "HEIF")]
    [InlineData(new byte[] { 1, 2, 3, 4 }, null)]
    public void 形式を先頭のバイトで判定する(byte[] head, string? expected)
    {
        Assert.Equal(expected, ImageMetadataReader.DetectFormat(head));
    }

    [Fact]
    public void 情報のない画像は空()
    {
        var m = ImageMetadataReader.Read(new byte[] { (byte)'B', (byte)'M', 0, 0 });
        Assert.Equal("BMP", m.Format);
        Assert.Empty(m.Fields);
        Assert.Empty(ImageMetadataReader.Read(Array.Empty<byte>()).Fields);
    }
}
