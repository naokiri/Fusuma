namespace Fusuma;

/// <summary>
/// 画面の下の、ページを選ぶスライダーの決め方（画面に依存しない部分）。
/// ふだんは隠れていて、マウスが下端（ステータスバーとスライダーの範囲）に近づいたときと、つまみを動かしている間だけ出す。
/// </summary>
public static class PageBarRules
{
    /// <summary>出すか。ページが 1 枚だけのときは選ぶものがないので出さない</summary>
    public static bool IsVisible(int pageCount, bool mouseNearBottom, bool dragging) =>
        pageCount > 1 && (mouseNearBottom || dragging);

    /// <summary>
    /// 左右の端に近づいても、左右のパネルを出さないか。スライダーの上にマウスがある・つまみを動かしている間は出さない
    /// （端のページへ動かそうとしてパネルが開くと、スライダーが隠れて操作できなくなるため）
    /// </summary>
    public static bool HoldsEdgePanels(bool pageBarVisible, bool mouseOverPageBar, bool dragging) =>
        dragging || (pageBarVisible && mouseOverPageBar);

    /// <summary>スライダーの値を、ページの番号（0 から）にする</summary>
    public static int ToIndex(double value, int count) =>
        count <= 0 ? 0 : Math.Clamp((int)Math.Round(value), 0, count - 1);

    /// <summary>スライダーの横に出すページ番号（見開きなら「12-13 / 180」）</summary>
    public static string Label(int first, int shownCount, int count) =>
        shownCount >= 2 && first + 1 < count ? $"{first + 1}-{first + 2} / {count}" : $"{first + 1} / {count}";
}
