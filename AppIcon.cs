using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Fusuma;

/// <summary>
/// アプリのアイコン：藍色の地に、2 枚の襖にまたがる山と赤い日の絵（襖絵）。引手は焦げ茶。
/// 図形で描くので、どの大きさでも描ける。小さい大きさでは、つぶれないよう細部を省き、線を太くする。
/// Assets\Fusuma.ico は tools\IconGenerator でここから作る。
/// </summary>
public static class AppIcon
{
    /// <summary>.ico に入れる大きさ（Windows が使う大きさ）</summary>
    public static readonly int[] IcoSizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };

    private static readonly Color Ground = Rgb(0x24, 0x33, 0x52);   // 地・仕切り（藍色）
    private static readonly Color Paper = Rgb(0xF1, 0xE8, 0xD6);    // 襖の紙
    private static readonly Color Sun = Rgb(0xD9, 0x48, 0x3B);
    private static readonly Color Mountain = Rgb(0x4A, 0x6A, 0xA8);
    private static readonly Color MountainNear = Rgb(0x2F, 0x4A, 0x7A);
    private static readonly Color Handle = Rgb(0x3A, 0x2A, 0x20);   // 引手（焦げ茶）

    // 絵の元の座標（256 四方）での、襖の紙の範囲。山と日はこの範囲に対して描き、大きさごとの紙の範囲に合わせて縮める
    private const double DesignPaperInset = 46;
    private static readonly Geometry FarMountains = Freeze(Geometry.Parse("M40 196 L98 112 L136 166 L170 128 L216 184 L216 216 L40 216 Z"));
    private static readonly Geometry NearMountains = Freeze(Geometry.Parse("M40 216 L84 172 L120 200 L160 170 L216 206 L216 216 Z"));

    /// <summary>大きさごとの描き方（256 四方の座標で）</summary>
    public sealed record Detail(double TileInset, double TileRadius, double PaperInset, double PaperRadius,
        double DividerWidth, double HandleRadius, bool NearMountainsVisible);

    /// <summary>
    /// ピクセルの大きさに合わせた描き方。小さいほど余白を減らして絵を大きくし、仕切りを太くする。
    /// 24px 以下では引手（1px に満たない点になる）と手前の山を省く。
    /// </summary>
    public static Detail DetailFor(int pixels) => pixels switch
    {
        >= 64 => new Detail(16, 40, 46, 18, 8, 6, true),
        >= 32 => new Detail(8, 44, 36, 20, 14, 8, true),
        _ => new Detail(0, 48, 26, 22, 20, 0, false),
    };

    /// <summary>アイコンを描く（0,0 から size 四方に）</summary>
    public static void Draw(DrawingContext dc, double size, Detail detail)
    {
        double k = size / 256;
        dc.PushTransform(new ScaleTransform(k, k));

        // 地
        double t = detail.TileInset;
        dc.DrawRoundedRectangle(Brush(Ground), null, new Rect(t, t, 256 - 2 * t, 256 - 2 * t), detail.TileRadius, detail.TileRadius);

        // 襖の紙と、その上の絵（紙の範囲で切り取る）
        double p = detail.PaperInset;
        var paper = new Rect(p, p, 256 - 2 * p, 256 - 2 * p);
        var paperShape = new RectangleGeometry(paper, detail.PaperRadius, detail.PaperRadius);
        dc.PushClip(paperShape);
        dc.DrawRectangle(Brush(Paper), null, paper);
        // 元の絵の紙の範囲（46〜210）を、この大きさの紙の範囲に合わせる
        double scale = paper.Width / (256 - 2 * DesignPaperInset);
        var group = new TransformGroup();
        group.Children.Add(new TranslateTransform(-DesignPaperInset, -DesignPaperInset));
        group.Children.Add(new ScaleTransform(scale, scale));
        group.Children.Add(new TranslateTransform(p, p));
        dc.PushTransform(group);
        dc.DrawEllipse(Brush(Sun), null, new Point(160, 94), 20, 20);
        dc.DrawGeometry(Brush(Mountain), null, FarMountains);
        if (detail.NearMountainsVisible) dc.DrawGeometry(Brush(MountainNear), null, NearMountains);
        dc.Pop();
        dc.Pop();

        // 2 枚の襖の間の仕切り
        double w = detail.DividerWidth;
        dc.DrawRectangle(Brush(Ground), null, new Rect(128 - w / 2, p, w, paper.Height));

        // 引手
        if (detail.HandleRadius > 0)
        {
            double r = detail.HandleRadius;
            double dx = w / 2 + r + 6;
            double y = 128 + 4 * scale;
            dc.DrawEllipse(Brush(Handle), null, new Point(128 - dx, y), r, r);
            dc.DrawEllipse(Brush(Handle), null, new Point(128 + dx, y), r, r);
        }
        dc.Pop();
    }

    /// <summary>size ピクセル四方の画像にする（その大きさ用の描き方で）</summary>
    public static BitmapSource Render(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) Draw(dc, size, DetailFor(size));
        var bitmap = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }

    /// <summary>画面に出す、図形のままのアイコン（タイトルバーなど）。pixels はおおよその表示の大きさ（描き方の選択に使う）</summary>
    public static DrawingImage CreateImage(int pixels)
    {
        var group = new DrawingGroup();
        using (var dc = group.Open()) Draw(dc, pixels, DetailFor(pixels));
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    /// <summary>.ico ファイルの中身（大きさごとの PNG をまとめる）</summary>
    public static byte[] CreateIco() =>
        IcoFile.Build(IcoSizes.Select(size => (size, EncodePng(Render(size)))).ToList());

    public static byte[] EncodePng(BitmapSource bitmap)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

    private static SolidColorBrush Brush(Color color)
    {
        var brush = new SolidColorBrush(color);
        brush.Freeze();
        return brush;
    }

    private static Geometry Freeze(Geometry geometry)
    {
        geometry.Freeze();
        return geometry;
    }
}

/// <summary>.ico ファイルを作る（各大きさの画像を PNG のまま入れる。Windows Vista 以降で読める形式）</summary>
public static class IcoFile
{
    public static byte[] Build(IReadOnlyList<(int Size, byte[] Png)> images)
    {
        using var stream = new MemoryStream();
        using var writer = new BinaryWriter(stream);
        // ヘッダー：予約 0、種類 1（アイコン）、画像の数
        writer.Write((ushort)0);
        writer.Write((ushort)1);
        writer.Write((ushort)images.Count);
        int offset = 6 + 16 * images.Count;
        foreach (var (size, png) in images)
        {
            if (size is < 1 or > 256) throw new ArgumentOutOfRangeException(nameof(images), size, "アイコンの大きさは 1〜256");
            writer.Write((byte)(size == 256 ? 0 : size)); // 幅（256 は 0 と書く）
            writer.Write((byte)(size == 256 ? 0 : size)); // 高さ
            writer.Write((byte)0);   // 色数（パレットなし）
            writer.Write((byte)0);   // 予約
            writer.Write((ushort)1); // プレーン数
            writer.Write((ushort)32); // 1 ピクセルのビット数
            writer.Write(png.Length);
            writer.Write(offset);
            offset += png.Length;
        }
        foreach (var (_, png) in images) writer.Write(png);
        writer.Flush();
        return stream.ToArray();
    }
}
