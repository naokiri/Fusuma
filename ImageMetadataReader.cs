using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace Fusuma;

/// <summary>画像に付いている情報の 1 項目（右のパネルに出す）</summary>
/// <param name="Group">まとまりの名前（「説明」「画像」「撮影」「位置情報」「その他」）</param>
public sealed record MetadataField(string Group, string Name, string Value);

/// <summary>画像ファイルから読み取った情報</summary>
/// <param name="Format">ファイルの形式（「JPEG」など。わからなければ null）</param>
public sealed record ImageMetadata(string? Format, IReadOnlyList<MetadataField> Fields);

/// <summary>
/// 画像ファイルの中身（バイト列）から、形式・EXIF・説明（コメントなど）を読み取る。
/// WPF の BitmapMetadata は少し壊れた情報で例外を出す（読めない画像の原因にもなった）ので、自分で読む。
/// 壊れたところは読み飛ばし、読めたところだけを返す（例外は出さない）。
/// 対応：JPEG（APP1 の EXIF、COM のコメント）、TIFF、PNG（eXIf・tEXt・iTXt）、WebP（EXIF）
/// </summary>
public static class ImageMetadataReader
{
    public const string DescriptionGroup = "説明";
    public const string ImageGroup = "画像";
    public const string CaptureGroup = "撮影";
    public const string GpsGroup = "位置情報";
    public const string OtherGroup = "その他";

    /// <summary>まとまりを出す順</summary>
    public static readonly string[] GroupOrder = { DescriptionGroup, ImageGroup, CaptureGroup, GpsGroup, OtherGroup };

    private const int MaxEntriesPerIfd = 1000;
    private const int MaxShownValues = 16;
    private const int MaxTextLength = 2000;

    static ImageMetadataReader()
    {
        // EXIF の文字列に Shift_JIS が使われていることがあるので、コードページ 932 を使えるようにする
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static ImageMetadata Read(byte[] data)
    {
        var fields = new List<MetadataField>();
        string? format = null;
        try
        {
            format = DetectFormat(data);
            switch (format)
            {
                case "JPEG": ReadJpeg(data, fields); break;
                case "TIFF": ReadTiff(data, fields); break;
                case "PNG": ReadPng(data, fields); break;
                case "WebP": ReadWebP(data, fields); break;
            }
        }
        catch
        {
            // 想定外の壊れ方でも、それまでに読めたものは出す
        }
        // まとまりの順に並べる（まとまりの中は読んだ順）
        var ordered = fields
            .Select((f, i) => (f, i))
            .OrderBy(x => GroupRank(x.f.Group))
            .ThenBy(x => x.i)
            .Select(x => x.f)
            .ToList();
        return new ImageMetadata(format, ordered);
    }

    private static int GroupRank(string group)
    {
        int rank = Array.IndexOf(GroupOrder, group);
        return rank < 0 ? GroupOrder.Length : rank;
    }

    /// <summary>先頭のバイトから形式を判定する</summary>
    public static string? DetectFormat(ReadOnlySpan<byte> d)
    {
        if (d.Length >= 3 && d[0] == 0xFF && d[1] == 0xD8 && d[2] == 0xFF) return "JPEG";
        if (d.Length >= 8 && d[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "PNG";
        if (d.Length >= 6 && (d[..6].SequenceEqual("GIF87a"u8) || d[..6].SequenceEqual("GIF89a"u8))) return "GIF";
        if (d.Length >= 2 && d[0] == 'B' && d[1] == 'M') return "BMP";
        if (d.Length >= 4 && ((d[0] == 'I' && d[1] == 'I' && d[2] == 0x2A && d[3] == 0) || (d[0] == 'M' && d[1] == 'M' && d[2] == 0 && d[3] == 0x2A))) return "TIFF";
        if (d.Length >= 12 && d[..4].SequenceEqual("RIFF"u8) && d[8..12].SequenceEqual("WEBP"u8)) return "WebP";
        if (d.Length >= 4 && d[0] == 0 && d[1] == 0 && d[2] == 1 && d[3] == 0) return "ICO";
        if (d.Length >= 12 && d[4..8].SequenceEqual("ftyp"u8))
        {
            var brand = Encoding.ASCII.GetString(d[8..12]);
            return brand.StartsWith("avi", StringComparison.Ordinal) ? "AVIF" : brand.StartsWith("hei", StringComparison.Ordinal) || brand.StartsWith("mif", StringComparison.Ordinal) ? "HEIF" : null;
        }
        if (d.Length >= 2 && d[0] == 0x49 && d[1] == 0x49 && d.Length >= 4 && d[2] == 0xBC) return "JPEG XR";
        return null;
    }

    // ---------------------------------------------------------------
    // 形式ごとの読み方
    // ---------------------------------------------------------------

    private static void ReadJpeg(byte[] d, List<MetadataField> fields)
    {
        int i = 2;
        while (i + 4 <= d.Length && d[i] == 0xFF)
        {
            byte marker = d[i + 1];
            if (marker == 0xFF) { i++; continue; }
            if (marker is 0xD9 or 0xDA) break; // 画素のデータの前までに情報はある
            int length = (d[i + 2] << 8) | d[i + 3];
            if (length < 2 || i + 2 + length > d.Length) break;
            var payload = d.AsSpan(i + 4, length - 2);

            if (marker == 0xE1 && payload.StartsWith("Exif\0"u8) && payload.Length > 6)
                ReadTiff(payload[6..].ToArray(), fields);
            else if (marker == 0xFE)
                AddText(fields, DescriptionGroup, "コメント", DecodeText(payload));
            else if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC && payload.Length >= 6)
            {
                // 画素の並びの情報（SOF）
                fields.Add(new(ImageGroup, "ビット数", $"{payload[0]} ビット × {payload[5]} 色成分"));
                fields.Add(new(ImageGroup, "符号化", marker is 0xC2 or 0xC6 or 0xCA or 0xCE ? "プログレッシブ" : "ベースライン"));
            }
            i += 2 + length;
        }
    }

    private static void ReadPng(byte[] d, List<MetadataField> fields)
    {
        int i = 8;
        while (i + 12 <= d.Length)
        {
            int length = BinaryPrimitives.ReadInt32BigEndian(d.AsSpan(i));
            if (length < 0 || i + 12L + length > d.Length) break;
            string type = Encoding.ASCII.GetString(d, i + 4, 4);
            var chunk = d.AsSpan(i + 8, length);
            switch (type)
            {
                case "IHDR" when length >= 13:
                    fields.Add(new(ImageGroup, "ビット数", $"{chunk[8]} ビット"));
                    fields.Add(new(ImageGroup, "色の種類", chunk[9] switch
                    {
                        0 => "グレー", 2 => "RGB", 3 => "パレット", 4 => "グレー＋透明", 6 => "RGB＋透明", _ => chunk[9].ToString(),
                    }));
                    if (chunk[12] == 1) fields.Add(new(ImageGroup, "インターレース", "あり"));
                    break;
                case "eXIf":
                    ReadTiff(chunk.ToArray(), fields);
                    break;
                case "tEXt":
                {
                    int zero = chunk.IndexOf((byte)0);
                    if (zero > 0) AddPngText(fields, Encoding.Latin1.GetString(chunk[..zero]), Encoding.Latin1.GetString(chunk[(zero + 1)..]));
                    break;
                }
                case "iTXt":
                {
                    // キーワード \0 圧縮の有無 圧縮方式 言語 \0 訳したキーワード \0 文字列（UTF-8）
                    int zero = chunk.IndexOf((byte)0);
                    if (zero <= 0 || zero + 3 > chunk.Length || chunk[zero + 1] != 0) break; // 圧縮したものは読まない
                    var rest = chunk[(zero + 3)..];
                    int lang = rest.IndexOf((byte)0);
                    if (lang < 0) break;
                    rest = rest[(lang + 1)..];
                    int translated = rest.IndexOf((byte)0);
                    if (translated < 0) break;
                    AddPngText(fields, Encoding.Latin1.GetString(chunk[..zero]), Encoding.UTF8.GetString(rest[(translated + 1)..]));
                    break;
                }
                case "IEND":
                    return;
            }
            i += 12 + length;
        }
    }

    private static void AddPngText(List<MetadataField> fields, string keyword, string text)
    {
        // XMP は長い XML なので出さない
        if (keyword.StartsWith("XML:com.adobe.xmp", StringComparison.Ordinal)) return;
        string name = keyword switch
        {
            "Title" => "タイトル",
            "Description" => "説明",
            "Comment" => "コメント",
            "Author" => "作者",
            "Copyright" => "著作権",
            "Software" => "ソフトウェア",
            "Creation Time" => "作成日時",
            "Source" => "撮影機器",
            _ => keyword,
        };
        string group = keyword is "Software" or "Creation Time" or "Source" ? ImageGroup : DescriptionGroup;
        AddText(fields, group, name, text);
    }

    private static void ReadWebP(byte[] d, List<MetadataField> fields)
    {
        int i = 12;
        while (i + 8 <= d.Length)
        {
            string type = Encoding.ASCII.GetString(d, i, 4);
            int length = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(i + 4));
            if (length < 0 || i + 8L + length > d.Length) break;
            if (type == "EXIF")
            {
                var chunk = d.AsSpan(i + 8, length);
                // "Exif\0\0" で始まるものと、TIFF の頭で始まるものがある
                if (chunk.StartsWith("Exif\0"u8) && chunk.Length > 6) chunk = chunk[6..];
                ReadTiff(chunk.ToArray(), fields);
            }
            i += 8 + length + (length & 1);
        }
    }

    // ---------------------------------------------------------------
    // TIFF（EXIF の中身も TIFF の形）
    // ---------------------------------------------------------------

    private const ushort ExifIfdPointer = 0x8769;
    private const ushort GpsIfdPointer = 0x8825;
    private const ushort InteropIfdPointer = 0xA005;

    private enum Ifd { Main, Exif, Gps }

    private static void ReadTiff(byte[] t, List<MetadataField> fields)
    {
        if (t.Length < 8) return;
        bool little = t[0] == 'I' && t[1] == 'I';
        if (!little && !(t[0] == 'M' && t[1] == 'M')) return;
        var reader = new TiffReader(t, little);
        if (reader.U16(2) != 42) return;

        var visited = new HashSet<long>();
        var gps = new Dictionary<ushort, TiffValue>();
        // IFD0 だけを読む（IFD1 は縮小画像の情報なので出さない）
        ReadIfd(reader, reader.U32(4), Ifd.Main, fields, gps, visited);
        AddGps(gps, fields);
    }

    private static void ReadIfd(TiffReader r, long offset, Ifd kind, List<MetadataField> fields,
        Dictionary<ushort, TiffValue> gps, HashSet<long> visited)
    {
        if (offset < 8 || offset + 2 > r.Length || !visited.Add(offset)) return;
        int count = r.U16(offset);
        if (count > MaxEntriesPerIfd) return;
        for (int n = 0; n < count; n++)
        {
            long entry = offset + 2 + n * 12L;
            if (entry + 12 > r.Length) return;
            ushort tag = r.U16(entry);
            if (r.ReadValue(entry) is not { } value) continue;

            switch (kind, tag)
            {
                case (Ifd.Main or Ifd.Exif, ExifIfdPointer):
                    if (value.Integer(0) is { } exif) ReadIfd(r, exif, Ifd.Exif, fields, gps, visited);
                    continue;
                case (Ifd.Main or Ifd.Exif, GpsIfdPointer):
                    if (value.Integer(0) is { } gpsOffset) ReadIfd(r, gpsOffset, Ifd.Gps, fields, gps, visited);
                    continue;
                case (_, InteropIfdPointer):
                    continue;
                case (Ifd.Gps, _):
                    gps[tag] = value;
                    continue;
            }

            if (Describe(tag, value) is { } field) fields.Add(field);
        }
    }

    /// <summary>EXIF の 1 項目を、名前と読みやすい値にする。出さないもの・値が空のものは null。</summary>
    private static MetadataField? Describe(ushort tag, TiffValue v)
    {
        var (group, name, value) = tag switch
        {
            0x010E => (DescriptionGroup, "説明", v.Text()),
            0x013B => (DescriptionGroup, "作者", v.Text()),
            0x8298 => (DescriptionGroup, "著作権", v.Text()),
            0x9C9B => (DescriptionGroup, "タイトル", v.Utf16()),
            0x9C9C => (DescriptionGroup, "コメント", v.Utf16()),
            0x9C9D => (DescriptionGroup, "作者", v.Utf16()),
            0x9C9E => (DescriptionGroup, "キーワード", v.Utf16()),
            0x9C9F => (DescriptionGroup, "件名", v.Utf16()),
            0x9286 => (DescriptionGroup, "ユーザーコメント", UserComment(v)),

            0x010F => (CaptureGroup, "メーカー", v.Text()),
            0x0110 => (CaptureGroup, "機種", v.Text()),
            0x0131 => (ImageGroup, "ソフトウェア", v.Text()),
            0x0132 => (ImageGroup, "編集日時（EXIF）", v.Text()),
            0x0112 => (ImageGroup, "向き", Orientation(v)),
            0x011A => (ImageGroup, "横の解像度", v.Number()),
            0x011B => (ImageGroup, "縦の解像度", v.Number()),
            0x0128 => (ImageGroup, "解像度の単位", v.Integer(0) switch { 2 => "インチ", 3 => "センチ", 1 => "なし", _ => v.Number() }),
            0xA001 => (ImageGroup, "色空間", v.Integer(0) switch { 1 => "sRGB", 0xFFFF => "未補正", _ => v.Number() }),
            0xA002 => (ImageGroup, "横のピクセル数（EXIF）", v.Number()),
            0xA003 => (ImageGroup, "縦のピクセル数（EXIF）", v.Number()),
            0x9000 => (ImageGroup, "Exif のバージョン", v.Ascii()),

            0x9003 => (CaptureGroup, "撮影日時", v.Text()),
            0x9004 => (CaptureGroup, "デジタル化日時", v.Text()),
            0x9011 => (CaptureGroup, "撮影日時の時差", v.Text()),
            0x829A => (CaptureGroup, "露出時間", ExposureTime(v)),
            0x829D => (CaptureGroup, "F 値", v.Rational(0) is { } f ? $"f/{f.ToString("0.#", CultureInfo.InvariantCulture)}" : null),
            0x8827 => (CaptureGroup, "ISO 感度", v.Number()),
            0x8822 => (CaptureGroup, "露出プログラム", v.Integer(0) switch
            {
                1 => "マニュアル", 2 => "ノーマル", 3 => "絞り優先", 4 => "シャッター優先", 5 => "クリエイティブ",
                6 => "アクション", 7 => "ポートレート", 8 => "風景", _ => null,
            }),
            0x9204 => (CaptureGroup, "露出補正", v.Rational(0) is { } ev ? $"{ev.ToString("+0.#;-0.#;0", CultureInfo.InvariantCulture)} EV" : null),
            0x9207 => (CaptureGroup, "測光方式", v.Integer(0) switch
            {
                1 => "平均", 2 => "中央重点", 3 => "スポット", 4 => "マルチスポット", 5 => "分割", 6 => "部分", _ => null,
            }),
            0x9209 => (CaptureGroup, "フラッシュ", v.Integer(0) is { } flash ? ((flash & 1) != 0 ? "発光" : "発光せず") : null),
            0x920A => (CaptureGroup, "焦点距離", v.Rational(0) is { } mm ? $"{mm.ToString("0.#", CultureInfo.InvariantCulture)} mm" : null),
            0xA405 => (CaptureGroup, "35mm 換算焦点距離", v.Integer(0) is { } mm35 and > 0 ? $"{mm35} mm" : null),
            0xA402 => (CaptureGroup, "露出モード", v.Integer(0) switch { 0 => "自動", 1 => "マニュアル", 2 => "オートブラケット", _ => null }),
            0xA403 => (CaptureGroup, "ホワイトバランス", v.Integer(0) switch { 0 => "自動", 1 => "マニュアル", _ => null }),
            0xA406 => (CaptureGroup, "撮影シーン", v.Integer(0) switch { 0 => "標準", 1 => "風景", 2 => "人物", 3 => "夜景", _ => null }),
            0xA430 => (CaptureGroup, "カメラの所有者", v.Text()),
            0xA431 => (CaptureGroup, "カメラのシリアル番号", v.Text()),
            0xA433 => (CaptureGroup, "レンズのメーカー", v.Text()),
            0xA434 => (CaptureGroup, "レンズ", v.Text()),

            // 出さないもの：メーカー独自の情報、XMP・IPTC・ICC などの大きな塊、縮小画像の位置、APEX 値の重複
            0x927C or 0x02BC or 0x83BB or 0x8773 or 0x0201 or 0x0202 or 0x0103 or 0x9201 or 0x9202 or 0x9203 or 0x9205
                or 0xA000 or 0x9101 or 0x9102 or 0xA300 or 0xA301 or 0x0213 or 0x0211 or 0x0212 or 0x0214 or 0xC4A5
                or 0x9010 or 0x9012 or 0x0111 or 0x0116 or 0x0117 or 0x0100 or 0x0101 or 0x0102 or 0x0106 or 0x0115 or 0x011C
                or 0xEA1C or 0xEA1D or 0x4746 or 0x4749 or 0x9290 or 0x9291 or 0x9292 or 0xA420 or 0xA432 or 0xA435
                => (OtherGroup, "", (string?)null),

            _ => (OtherGroup, $"タグ 0x{tag:X4}", v.Generic()),
        };
        return string.IsNullOrWhiteSpace(value) ? null : new MetadataField(group, name, Clip(value));
    }

    private static string? Orientation(TiffValue v) => v.Integer(0) switch
    {
        1 => "そのまま",
        2 => "左右反転",
        3 => "180° 回転",
        4 => "上下反転",
        5 => "左右反転して反時計回りに 90° 回転",
        6 => "時計回りに 90° 回転",
        7 => "左右反転して時計回りに 90° 回転",
        8 => "反時計回りに 90° 回転",
        _ => v.Number(),
    };

    private static string? ExposureTime(TiffValue v)
    {
        if (v.RationalParts(0) is not { } parts || parts.Numerator <= 0 || parts.Denominator <= 0) return null;
        var (num, den) = parts;
        double seconds = (double)num / den;
        if (seconds >= 1) return $"{seconds.ToString("0.#", CultureInfo.InvariantCulture)} 秒";
        return $"1/{Math.Round(den / (double)num).ToString(CultureInfo.InvariantCulture)} 秒";
    }

    private static string? UserComment(TiffValue v)
    {
        // 先頭 8 バイトが文字コードの印（"ASCII\0\0\0"、"UNICODE\0"、"JIS\0\0\0\0\0"、空）
        var b = v.Bytes;
        if (b.Length <= 8) return null;
        var head = Encoding.ASCII.GetString(b, 0, 8);
        var body = b.AsSpan(8);
        if (head.StartsWith("UNICODE", StringComparison.Ordinal))
            return CleanText(v.LittleEndian ? Encoding.Unicode.GetString(body) : Encoding.BigEndianUnicode.GetString(body));
        if (head.StartsWith("JIS", StringComparison.Ordinal))
            return CleanText(Encoding.GetEncoding(50220).GetString(body));
        return DecodeText(body);
    }

    /// <summary>GPS の項目をまとめて、緯度・経度・高度・日時にする</summary>
    private static void AddGps(Dictionary<ushort, TiffValue> gps, List<MetadataField> fields)
    {
        string? Coordinate(ushort refTag, ushort valueTag, string positive, string negative)
        {
            if (!gps.TryGetValue(valueTag, out var v) || v.Rational(0) is not { } deg) return null;
            double value = deg + (v.Rational(1) ?? 0) / 60 + (v.Rational(2) ?? 0) / 3600;
            string reference = gps.TryGetValue(refTag, out var r) ? r.Ascii()?.Trim() ?? "" : "";
            string label = reference is "S" or "W" ? negative : positive;
            return $"{label} {value.ToString("0.000000", CultureInfo.InvariantCulture)}°";
        }

        if (Coordinate(0x0001, 0x0002, "北緯", "南緯") is { } latitude) fields.Add(new(GpsGroup, "緯度", latitude));
        if (Coordinate(0x0003, 0x0004, "東経", "西経") is { } longitude) fields.Add(new(GpsGroup, "経度", longitude));
        if (gps.TryGetValue(0x0006, out var alt) && alt.Rational(0) is { } altitude)
        {
            bool below = gps.TryGetValue(0x0005, out var altRef) && altRef.Integer(0) == 1;
            fields.Add(new(GpsGroup, "高度", $"{(below ? "海面下 " : "")}{altitude.ToString("0.#", CultureInfo.InvariantCulture)} m"));
        }
        if (gps.TryGetValue(0x001D, out var date) && date.Ascii() is { Length: > 0 } dateText)
        {
            string time = gps.TryGetValue(0x0007, out var t) && t.Rational(0) is { } h
                ? $" {(int)h:00}:{(int)(t.Rational(1) ?? 0):00}:{(int)(t.Rational(2) ?? 0):00} UTC"
                : "";
            fields.Add(new(GpsGroup, "日時", dateText.Trim() + time));
        }
    }

    // ---------------------------------------------------------------
    // 文字列
    // ---------------------------------------------------------------

    private static void AddText(List<MetadataField> fields, string group, string name, string? text)
    {
        if (!string.IsNullOrWhiteSpace(text)) fields.Add(new(group, name, Clip(text)));
    }

    /// <summary>UTF-8 として正しければ UTF-8、そうでなければ Shift_JIS として読む（日本の古いソフトが書いたもの）</summary>
    internal static string? DecodeText(ReadOnlySpan<byte> bytes)
    {
        int end = bytes.IndexOf((byte)0);
        if (end >= 0) bytes = bytes[..end];
        if (bytes.IsEmpty) return null;
        try
        {
            return CleanText(new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes));
        }
        catch (DecoderFallbackException)
        {
            return CleanText(Encoding.GetEncoding(932).GetString(bytes));
        }
    }

    private static string? CleanText(string text)
    {
        text = text.TrimEnd('\0').Trim();
        return text.Length == 0 ? null : text;
    }

    private static string Clip(string text) => text.Length > MaxTextLength ? text[..MaxTextLength] + "…" : text;

    // ---------------------------------------------------------------
    // TIFF の値を読む部品
    // ---------------------------------------------------------------

    private sealed class TiffReader(byte[] data, bool little)
    {
        public long Length => data.Length;

        public ushort U16(long at) => at + 2 > data.Length ? (ushort)0
            : little ? BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan((int)at));

        public uint U32(long at) => at + 4 > data.Length ? 0
            : little ? BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan((int)at)) : BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan((int)at));

        /// <summary>IFD の 1 項目（12 バイト）の値を読む。型が不明・場所がはみ出すときは null。</summary>
        public TiffValue? ReadValue(long entry)
        {
            ushort type = U16(entry + 2);
            uint count = U32(entry + 4);
            int size = type switch
            {
                1 or 2 or 6 or 7 => 1,
                3 or 8 => 2,
                4 or 9 or 11 => 4,
                5 or 10 or 12 => 8,
                _ => 0,
            };
            if (size == 0 || count == 0) return null;
            long total = (long)size * count;
            if (total > data.Length) return null;
            long at = total <= 4 ? entry + 8 : U32(entry + 8);
            if (at < 0 || at + total > data.Length) return null;
            return new TiffValue(type, (int)count, data.AsSpan((int)at, (int)total).ToArray(), little);
        }
    }

    /// <summary>TIFF の 1 項目の値。型が想定と違っても（SHORT のはずが LONG など）、数として読めれば読む。</summary>
    private sealed class TiffValue(ushort type, int count, byte[] bytes, bool little)
    {
        public byte[] Bytes => bytes;
        public bool LittleEndian => little;

        private bool IsInteger => type is 1 or 3 or 4 or 6 or 8 or 9 or 7;
        private bool IsRational => type is 5 or 10;

        public long? Integer(int index)
        {
            if (index >= count) return null;
            var s = bytes.AsSpan();
            return type switch
            {
                1 or 7 => s[index],
                6 => (sbyte)s[index],
                3 => little ? BinaryPrimitives.ReadUInt16LittleEndian(s[(index * 2)..]) : BinaryPrimitives.ReadUInt16BigEndian(s[(index * 2)..]),
                8 => little ? BinaryPrimitives.ReadInt16LittleEndian(s[(index * 2)..]) : BinaryPrimitives.ReadInt16BigEndian(s[(index * 2)..]),
                4 => little ? BinaryPrimitives.ReadUInt32LittleEndian(s[(index * 4)..]) : BinaryPrimitives.ReadUInt32BigEndian(s[(index * 4)..]),
                9 => little ? BinaryPrimitives.ReadInt32LittleEndian(s[(index * 4)..]) : BinaryPrimitives.ReadInt32BigEndian(s[(index * 4)..]),
                5 or 10 => RationalParts(index) is { Denominator: not 0 } r ? r.Numerator / r.Denominator : null,
                _ => null,
            };
        }

        public (long Numerator, long Denominator)? RationalParts(int index)
        {
            if (!IsRational || index >= count) return null;
            var s = bytes.AsSpan(index * 8);
            if (type == 5)
            {
                uint n = little ? BinaryPrimitives.ReadUInt32LittleEndian(s) : BinaryPrimitives.ReadUInt32BigEndian(s);
                uint d = little ? BinaryPrimitives.ReadUInt32LittleEndian(s[4..]) : BinaryPrimitives.ReadUInt32BigEndian(s[4..]);
                return (n, d);
            }
            int sn = little ? BinaryPrimitives.ReadInt32LittleEndian(s) : BinaryPrimitives.ReadInt32BigEndian(s);
            int sd = little ? BinaryPrimitives.ReadInt32LittleEndian(s[4..]) : BinaryPrimitives.ReadInt32BigEndian(s[4..]);
            return (sn, sd);
        }

        /// <summary>数として読む（分数は小数に、整数はそのまま）。分母が 0 なら null。</summary>
        public double? Rational(int index)
        {
            if (IsRational) return RationalParts(index) is { Denominator: not 0 } r ? (double)r.Numerator / r.Denominator : null;
            if (type == 11 && index < count) return little ? BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(index * 4)) : BinaryPrimitives.ReadSingleBigEndian(bytes.AsSpan(index * 4));
            if (type == 12 && index < count) return little ? BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(index * 8)) : BinaryPrimitives.ReadDoubleBigEndian(bytes.AsSpan(index * 8));
            return Integer(index);
        }

        /// <summary>文字列（ASCII 型なら UTF-8 か Shift_JIS として）</summary>
        public string? Text() => type == 2 || type == 7 || type == 1 ? DecodeText(bytes) : Number();

        public string? Ascii() => type == 2 || type == 7 ? CleanText(Encoding.ASCII.GetString(bytes)) : Number();

        /// <summary>Windows がエクスプローラーで書き込む XP* の項目（UTF-16LE を BYTE の並びで持つ）</summary>
        public string? Utf16() => CleanText(Encoding.Unicode.GetString(bytes, 0, bytes.Length & ~1));

        /// <summary>数の並びとして読む（多すぎるものは途中まで）</summary>
        public string? Number()
        {
            if (!IsInteger && !IsRational && type is not (11 or 12)) return Text();
            int shown = Math.Min(count, MaxShownValues);
            var parts = new List<string>();
            for (int i = 0; i < shown; i++)
            {
                if (IsRational)
                {
                    if (RationalParts(i) is not { } r) break;
                    var (n, d) = r;
                    parts.Add(d == 0 ? $"{n}/0" : ((double)n / d).ToString("0.####", CultureInfo.InvariantCulture));
                }
                else if (type is 11 or 12) parts.Add(Rational(i)?.ToString("0.####", CultureInfo.InvariantCulture) ?? "");
                else parts.Add(Integer(i)?.ToString(CultureInfo.InvariantCulture) ?? "");
            }
            if (count > shown) parts.Add("…");
            return parts.Count == 0 ? null : string.Join(", ", parts);
        }

        /// <summary>名前のわからない項目：文字列か数なら出し、大きな塊（UNDEFINED）は大きさだけ</summary>
        public string? Generic() => type switch
        {
            2 => DecodeText(bytes),
            7 when count > 64 => $"（{count} バイトのデータ）",
            7 => LooksLikeText(bytes) ? Ascii() : string.Join(" ", bytes.Take(MaxShownValues).Select(b => b.ToString("X2"))) + (count > MaxShownValues ? " …" : ""),
            _ => Number(),
        };

        private static bool LooksLikeText(byte[] b) => b.All(x => x == 0 || x is >= 0x20 and < 0x7F);
    }
}
