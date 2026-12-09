namespace Fusuma.Tests;

public class ImageInfoTests
{
    private static readonly DateTime Created = new(2015, 4, 24, 23, 51, 53);
    private static readonly DateTime Modified = new(2016, 1, 2, 3, 4, 5);

    [Fact]
    public void フォルダの画像はファイル名_場所_大きさ_画素数_形式_日時()
    {
        var file = new PageFileInfo("a.jpg", @"C:\photos\a.jpg", null, 1_690_184, Created, Modified);
        var groups = ImageInfo.Build(file, 2134, 3000, new ImageMetadata("JPEG", Array.Empty<MetadataField>()));

        var (group, fields) = Assert.Single(groups);
        Assert.Equal("ファイル", group);
        Assert.Equal(new[]
        {
            ("名前", "a.jpg"),
            ("場所", @"C:\photos"),
            ("大きさ", "1.6 MB（1,690,184 バイト）"),
            ("画素数", "2134 × 3000"),
            ("形式", "JPEG"),
            ("作成日時", "2015/04/24 23:51:53"),
            ("更新日時", "2016/01/02 03:04:05"),
        }, fields.Select(f => (f.Name, f.Value)));
    }

    [Fact]
    public void 圧縮ファイルの中の画像は圧縮ファイルと中でのパスを出す()
    {
        var file = new PageFileInfo("001.jpg", "vol1/001.jpg", @"E:\books\a.zip", 500, null, Modified);
        var fields = ImageInfo.Build(file, 0, 0, null)[0].Fields;
        Assert.Equal(new[] { "名前", "圧縮ファイル", "圧縮ファイルの中", "大きさ", "更新日時" }, fields.Select(f => f.Name));
        Assert.Equal("500 バイト", fields.Single(f => f.Name == "大きさ").Value);
        // 中でのパスが名前と同じなら（フォルダに入っていなければ）出さない
        var top = new PageFileInfo("001.jpg", "001.jpg", @"E:\books\a.zip", 500, null, null);
        Assert.DoesNotContain(ImageInfo.Build(top, 0, 0, null)[0].Fields, f => f.Name == "圧縮ファイルの中");
    }

    [Fact]
    public void 画像の情報はファイルの後に_まとまりの順で並べる()
    {
        var file = new PageFileInfo("a.jpg", @"C:\a.jpg", null, 1, null, null);
        var metadata = new ImageMetadata("JPEG", new[]
        {
            new MetadataField("その他", "タグ 0x1234", "x"),
            new MetadataField("撮影", "機種", "EOS"),
            new MetadataField("説明", "タイトル", "海"),
        });
        var groups = ImageInfo.Build(file, 1, 1, metadata);
        Assert.Equal(new[] { "ファイル", "説明", "撮影", "その他" }, groups.Select(g => g.Group));
    }

    [Fact]
    public void 読めなかった理由も出す_日時が無効なら出さない()
    {
        var file = new PageFileInfo("a.jpg", @"C:\a.jpg", null, null, new DateTime(1601, 1, 1), null);
        var fields = ImageInfo.Build(file, 0, 0, null, readError: "ファイルが大きすぎます")[0].Fields;
        Assert.Equal(new[] { "名前", "場所", "読み取り" }, fields.Select(f => f.Name));
    }

    [Fact]
    public void コピー用の文字列()
    {
        var groups = new List<(string, List<MetadataField>)>
        {
            ("ファイル", new() { new("ファイル", "名前", "a.jpg"), new("ファイル", "形式", "JPEG") }),
            ("撮影", new() { new("撮影", "機種", "EOS") }),
        };
        var nl = Environment.NewLine;
        Assert.Equal($"[ファイル]{nl}名前: a.jpg{nl}形式: JPEG{nl}{nl}[撮影]{nl}機種: EOS", ImageInfo.ToText(groups));
    }
}
