using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows.Media.Imaging;

namespace Fusuma.Tests;

public class AppIconTests
{
    [Fact]
    public void icoファイルの形()
    {
        var images = new List<(int, byte[])> { (16, new byte[] { 1, 2, 3 }), (256, new byte[] { 4, 5 }) };
        byte[] ico = IcoFile.Build(images);
        using var reader = new BinaryReader(new MemoryStream(ico));
        Assert.Equal(0, reader.ReadUInt16());
        Assert.Equal(1, reader.ReadUInt16());   // アイコン
        Assert.Equal(2, reader.ReadUInt16());   // 画像の数

        // 1 つ目：16px
        Assert.Equal(16, reader.ReadByte());
        Assert.Equal(16, reader.ReadByte());
        reader.ReadBytes(2);
        Assert.Equal(1, reader.ReadUInt16());
        Assert.Equal(32, reader.ReadUInt16());
        Assert.Equal(3, reader.ReadInt32());
        Assert.Equal(6 + 16 * 2, reader.ReadInt32());
        // 2 つ目：256px は 0 と書く
        Assert.Equal(0, reader.ReadByte());
        Assert.Equal(0, reader.ReadByte());
        reader.ReadBytes(6);
        Assert.Equal(2, reader.ReadInt32());
        Assert.Equal(6 + 16 * 2 + 3, reader.ReadInt32());
        Assert.Equal(new byte[] { 1, 2, 3, 4, 5 }, reader.ReadBytes(5));
    }

    [Fact]
    public void 大きすぎる画像は入れない()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => IcoFile.Build(new List<(int, byte[])> { (512, new byte[1]) }));
    }

    [Theory]
    [InlineData(16, false)]
    [InlineData(24, false)]
    [InlineData(32, true)]
    [InlineData(256, true)]
    public void 小さい大きさでは引手を省く(int size, bool handles)
    {
        Assert.Equal(handles, AppIcon.DetailFor(size).HandleRadius > 0);
    }

    [Fact]
    public void 作ったicoをWindowsの読み込みで読める_大きさごとの絵が入っている()
    {
        RunSta(() =>
        {
            byte[] ico = AppIcon.CreateIco();
            var decoder = new IconBitmapDecoder(new MemoryStream(ico), BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            Assert.Equal(AppIcon.IcoSizes, decoder.Frames.Select(f => f.PixelWidth).OrderBy(w => w));
            foreach (var frame in decoder.Frames)
            {
                Assert.Equal(frame.PixelWidth, frame.PixelHeight);
                // 真ん中は不透明（地か絵）
                var pixel = new byte[4];
                var converted = new FormatConvertedBitmap(frame, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                converted.CopyPixels(new System.Windows.Int32Rect(frame.PixelWidth / 2, frame.PixelHeight / 2, 1, 1), pixel, 4, 0);
                Assert.Equal(255, pixel[3]);
            }
        });
    }

    [Fact]
    public void 角は透明_丸めた地の外()
    {
        RunSta(() =>
        {
            foreach (int size in new[] { 16, 48, 256 })
            {
                var pixel = new byte[4];
                AppIcon.Render(size).CopyPixels(new System.Windows.Int32Rect(0, 0, 1, 1), pixel, 4, 0);
                // 地をいっぱいに描く小さい大きさでは、丸めた縁がわずかにかかる
                Assert.True(pixel[3] < 16, $"{size}px の角の不透明度 {pixel[3]}");
            }
        });
    }

    [Fact]
    public void アプリのアイコンのファイルは今の絵と同じ()
    {
        // AppIcon.cs を変えたのに tools\IconGenerator で作り直し忘れたら気づけるように
        RunSta(() =>
        {
            string path = Path.Combine(FindRepositoryRoot(), "Assets", "Fusuma.ico");
            Assert.Equal(AppIcon.CreateIco(), File.ReadAllBytes(path));
        });
    }

    private static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Fusuma.csproj"))) return dir.FullName;
        }
        throw new InvalidOperationException("Fusuma.csproj のあるフォルダが見つかりません");
    }

    private static void RunSta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }
}
