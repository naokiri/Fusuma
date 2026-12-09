using System.IO;

namespace Fusuma;

/// <summary>サムネイル作りの今の様子（フォルダの一覧の最下部に出す）</summary>
/// <param name="Checking">保存済みのサムネイルを探している・探す順番を待っている数</param>
/// <param name="Creating">今作っている数</param>
/// <param name="Waiting">作る順番を待っている数</param>
/// <param name="CreatingPath">最後に作り始めたもののパス</param>
/// <param name="Paused">ファイルを開いている最中などで、作るのを止めているか</param>
public readonly record struct ThumbnailActivity(int Checking, int Creating, int Waiting, string? CreatingPath, bool Paused = false)
{
    public bool IsIdle => Checking == 0 && Creating == 0 && Waiting == 0;
}

/// <summary>フォルダの一覧の最下部に出す、裏で行っている処理の説明</summary>
public static class BrowserStatus
{
    /// <param name="listingName">読んでいる最中のフォルダの名前（読んでいなければ null）</param>
    /// <param name="folders">一覧のフォルダ（ドライブを含む）の数</param>
    /// <param name="files">一覧の圧縮ファイル・画像の数</param>
    /// <param name="refreshing">覚えていた一覧を出したうえで、裏で読み直しているか</param>
    /// <param name="filteredFrom">絞り込んでいるときは、絞り込む前の数（絞り込んでいなければ null）</param>
    public static string Describe(string? listingName, ThumbnailActivity thumbnails, int folders, int files,
        bool refreshing = false, int? filteredFrom = null)
    {
        if (listingName != null)
            return refreshing
                ? $"フォルダの変更を確かめています… {listingName}"
                : $"フォルダを読んでいます… {listingName}";

        // 止めているあいだに残っている「作っている」は、中止を待っているもの（再開したら作り直す）
        if (thumbnails.Paused && (thumbnails.Creating > 0 || thumbnails.Waiting > 0))
            return $"ファイルを開いているあいだ、サムネイル作りを止めています（{thumbnails.Creating + thumbnails.Waiting} 件待ち）";

        if (thumbnails.Creating > 0 || thumbnails.Waiting > 0)
        {
            string name = thumbnails.CreatingPath is { } path ? " " + Path.GetFileName(path) : "";
            int others = Math.Max(0, thumbnails.Creating - 1) + thumbnails.Waiting + thumbnails.Checking;
            return others > 0
                ? $"サムネイルを作っています…{name}（ほか {others} 件）"
                : $"サムネイルを作っています…{name}";
        }

        if (thumbnails.Checking > 0)
            return $"保存したサムネイルを読んでいます…（{thumbnails.Checking} 件）";

        var parts = new List<string>();
        if (folders > 0) parts.Add($"フォルダ {folders}");
        if (files > 0) parts.Add($"ファイル {files}");
        if (filteredFrom is { } total)
            return parts.Count > 0
                ? $"{string.Join("・", parts)}（絞り込み中・全 {total} 件）"
                : $"一致するものはありません（絞り込み中・全 {total} 件）";
        return parts.Count > 0 ? string.Join("・", parts) : "";
    }
}

/// <summary>フォルダの一覧の幅（ドラッグで変えられる）</summary>
public static class BrowserLayout
{
    public const double DefaultTreeWidth = 220;
    public const double DefaultListWidth = 340;
    public const double MinTreeWidth = 100;
    public const double MinListWidth = 180; // サムネイル 1 列とスクロールバーが入る幅

    /// <summary>
    /// 幅を範囲に収める。設定ファイルの値が壊れている（0 以下・数でない）ときは初期値にする。
    /// 最大がない（ウィンドウがまだない）ときは最小だけを守る。最大が最小より小さいときは最小にする。
    /// </summary>
    public static double Clamp(double value, double fallback, double min, double max)
    {
        if (double.IsNaN(value) || double.IsInfinity(value) || value <= 0) value = fallback;
        if (!double.IsNaN(max)) value = Math.Min(value, Math.Max(max, min));
        return Math.Max(min, value);
    }
}
