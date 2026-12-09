using System.IO;
using Fusuma;

// 使い方: dotnet run --project tools\IconGenerator [出力先のフォルダ]
// Assets\Fusuma.ico と、確認用の大きさごとの PNG（Assets\IconPreview\）を書く
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        string assets = args.Length > 0 ? args[0] : Path.Combine(FindRepositoryRoot(), "Assets");
        Directory.CreateDirectory(assets);
        File.WriteAllBytes(Path.Combine(assets, "Fusuma.ico"), AppIcon.CreateIco());

        string preview = Path.Combine(assets, "IconPreview");
        Directory.CreateDirectory(preview);
        foreach (int size in AppIcon.IcoSizes)
            File.WriteAllBytes(Path.Combine(preview, $"{size}.png"), AppIcon.EncodePng(AppIcon.Render(size)));
        File.WriteAllBytes(Path.Combine(preview, "sheet.png"), AppIcon.EncodePng(Sheet()));
        Console.WriteLine($"書き出しました: {assets}");
    }

    /// <summary>
    /// 確認用の一覧：上の段は小さい大きさを 1 ピクセルずつ拡大したもの（実際の画素が見える）、
    /// 下の段は実際の大きさを暗い地と明るい地に並べたもの
    /// </summary>
    private static System.Windows.Media.Imaging.BitmapSource Sheet()
    {
        int[] small = { 16, 20, 24, 32, 48 };
        const int zoom = 6, gap = 16;
        int width = gap + small.Sum(s => s * zoom + gap);
        int height = gap + 48 * zoom + gap + 2 * (256 + gap);
        var visual = new System.Windows.Media.DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x80, 0x80, 0x80)), null,
                new System.Windows.Rect(0, 0, width, height));
            double x = gap;
            foreach (int s in small)
            {
                var image = AppIcon.Render(s);
                System.Windows.Media.RenderOptions.SetBitmapScalingMode(visual, System.Windows.Media.BitmapScalingMode.NearestNeighbor);
                dc.DrawImage(image, new System.Windows.Rect(x, gap, s * zoom, s * zoom));
                x += s * zoom + gap;
            }
            double y = gap + 48 * zoom + gap;
            foreach (var bg in new[] { System.Windows.Media.Color.FromRgb(0x20, 0x20, 0x20), System.Windows.Media.Color.FromRgb(0xF3, 0xF3, 0xF3) })
            {
                dc.DrawRectangle(new System.Windows.Media.SolidColorBrush(bg), null, new System.Windows.Rect(0, y - gap / 2, width, 256 + gap));
                x = gap;
                foreach (int s in new[] { 16, 20, 24, 32, 40, 48, 64, 96, 256 })
                {
                    dc.DrawImage(AppIcon.Render(s), new System.Windows.Rect(x, y + (256 - s) / 2, s, s));
                    x += s + gap;
                }
                y += 256 + gap;
            }
        }
        int sheetWidth = Math.Max(width, gap + new[] { 16, 20, 24, 32, 40, 48, 64, 96, 256 }.Sum(s => s + gap));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(sheetWidth, height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return bitmap;
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Fusuma.csproj"))) return dir.FullName;
        }
        throw new InvalidOperationException("Fusuma.csproj のあるフォルダが見つかりません");
    }
}
