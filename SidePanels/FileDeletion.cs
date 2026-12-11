using System.IO;
using System.Runtime.InteropServices;

namespace Fusuma;

public enum DeleteResult
{
    /// <summary>ごみ箱へ移した（ごみ箱がない場所で、確かめたうえで完全に削除した場合も）</summary>
    Deleted,
    /// <summary>途中でやめた（完全に削除するかの確認で「いいえ」など）</summary>
    Canceled,
    Failed,
}

/// <summary>フォルダの一覧から、圧縮ファイル・画像をごみ箱へ移す</summary>
public static class FileDeletion
{
    /// <summary>削除できる種類（圧縮ファイルと画像だけ。フォルダ・ドライブは消さない）</summary>
    public static bool CanDelete(BrowserItemKind kind) => kind is BrowserItemKind.Archive or BrowserItemKind.Image;

    /// <summary>削除する前に確かめる文</summary>
    public static string ConfirmMessage(string name, bool isOpen) =>
        $"「{name}」をごみ箱へ移します。よろしいですか？"
        + (isOpen ? "\n\n表示中のファイルです。閉じてから移します。" : "");

    /// <summary>
    /// 表示中のフォルダの画像を消したあと、開き直して表示する画像の位置（消す前の番号）。
    /// 消したのが表示中の画像なら次、最後なら前。ほかの画像を消したなら表示中のまま。なければ -1
    /// </summary>
    public static int IndexToShowAfterDelete(int deleted, int current, int count)
    {
        if (current != deleted) return current >= 0 && current < count ? current : -1;
        if (deleted + 1 < count) return deleted + 1;
        return deleted - 1;
    }

    /// <summary>SHFileOperation に渡すパスの並び（パスの後ろに NUL を 2 つ）</summary>
    public static string ToShellPathList(string path) => path + "\0\0";

    /// <summary>
    /// ごみ箱へ移す。ごみ箱が使えない場所（ネットワークドライブなど）では、Windows が完全に削除してよいか確かめる。
    /// エラーは Windows の画面を出さず、結果で返す。
    /// </summary>
    public static (DeleteResult Result, string? Error) MoveToRecycleBin(IntPtr owner, string path)
    {
        if (!File.Exists(path)) return (DeleteResult.Failed, "ファイルが見つかりません");
        var op = new SHFILEOPSTRUCT
        {
            hwnd = owner,
            wFunc = FO_DELETE,
            pFrom = ToShellPathList(Path.GetFullPath(path)),
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOF_NOERRORUI | FOF_SILENT,
        };
        int code = SHFileOperationW(ref op);
        if (op.fAnyOperationsAborted) return (DeleteResult.Canceled, null);
        if (code != 0) return (DeleteResult.Failed, $"Windows のエラー 0x{code:X}");
        if (File.Exists(path)) return (DeleteResult.Failed, "ファイルが残っています（ほかのアプリが使っている可能性があります）");
        return (DeleteResult.Deleted, null);
    }

    private const uint FO_DELETE = 0x0003;
    private const ushort FOF_SILENT = 0x0004;
    private const ushort FOF_NOCONFIRMATION = 0x0010;
    private const ushort FOF_ALLOWUNDO = 0x0040;
    private const ushort FOF_NOERRORUI = 0x0400;
    private const ushort FOF_WANTNUKEWARNING = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCT lpFileOp);
}
