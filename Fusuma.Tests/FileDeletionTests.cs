namespace Fusuma.Tests;

// ごみ箱へ実際に移すところは試さない（ふだんのごみ箱を汚すため）。決め方だけを確かめる
public class FileDeletionTests
{
    [Theory]
    [InlineData(BrowserItemKind.Archive, true)]
    [InlineData(BrowserItemKind.Image, true)]
    [InlineData(BrowserItemKind.Folder, false)]
    [InlineData(BrowserItemKind.Drive, false)]
    public void 消せるのは圧縮ファイルと画像だけ(BrowserItemKind kind, bool expected)
    {
        Assert.Equal(expected, FileDeletion.CanDelete(kind));
    }

    [Fact]
    public void 確認の文_表示中なら閉じることも書く()
    {
        Assert.Equal("「a.zip」をごみ箱へ移します。よろしいですか？", FileDeletion.ConfirmMessage("a.zip", isOpen: false));
        Assert.Contains("表示中のファイルです", FileDeletion.ConfirmMessage("a.zip", isOpen: true));
    }

    [Fact]
    public void パスの後ろにNULを2つ()
    {
        Assert.Equal("E:\\books\\a.zip\0\0", FileDeletion.ToShellPathList(@"E:\books\a.zip"));
    }

    [Theory]
    [InlineData(2, 2, 5, 3)]   // 表示中を消したら次
    [InlineData(4, 4, 5, 3)]   // 最後なら前
    [InlineData(0, 0, 1, -1)]  // 1 枚だけなら何も表示しない
    [InlineData(1, 3, 5, 3)]   // ほかを消したら表示中のまま
    public void 消したあとに表示する画像(int deleted, int current, int count, int expected)
    {
        Assert.Equal(expected, FileDeletion.IndexToShowAfterDelete(deleted, current, count));
    }
}
