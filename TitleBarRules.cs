namespace Fusuma;

/// <summary>
/// 自前のタイトルバーの表示の決め方（画面に依存しない部分）。
/// 表示する設定なら画像の上に場所を取って常に出す（画像の表示範囲はその分狭くなる）。
/// 非表示の設定なら、マウスが上端に近づいたときだけ画像の上に重ねて出す。全画面のときは出さない。
/// </summary>
public static class TitleBarRules
{
    /// <summary>タイトルバーの高さ</summary>
    public const double Height = 32;

    /// <summary>タイトルバーを出すか</summary>
    public static bool IsVisible(AppSettings settings, bool fullScreen, bool mouseNearTop) =>
        !fullScreen && (settings.ShowTitleBar || mouseNearTop);

    /// <summary>画像の上に重ねて出すか（false なら画像の上に場所を取る）</summary>
    public static bool IsOverlay(AppSettings settings) => !settings.ShowTitleBar;

    /// <summary>
    /// マウスが上端に近いか（タイトルバーの高さ以内）。左右の端も含めた全幅で測る。
    /// ウィンドウの外（座標が範囲外）は近くない。
    /// </summary>
    public static bool IsNearTop(double x, double y, double width, double height)
    {
        if (x < 0 || x > width || y < 0 || y > height) return false;
        return y <= Height;
    }

    /// <summary>
    /// 隠れているタイトルバーを出すか：上端に近く、左右のパネルの範囲（左端から leftPanel、右端から rightPanel の幅）ではないとき。
    /// パネルの上端にあるボタン（上の階層へ、など）を、タイトルバーで覆って押せなくしないため
    /// </summary>
    public static bool ShouldShow(double x, double y, double width, double height, double leftPanel, double rightPanel) =>
        IsNearTop(x, y, width, height) && x >= leftPanel && x <= width - rightPanel;

    /// <summary>
    /// 出ているタイトルバーを出したままにするか：上端に近く、左のパネルの範囲ではないとき。
    /// 右のパネルの範囲では出したままにする（右端の最小化・最大化・閉じるボタンまでたどれるように）
    /// </summary>
    public static bool ShouldKeep(double x, double y, double width, double height, double leftPanel) =>
        IsNearTop(x, y, width, height) && x >= leftPanel;

    /// <summary>
    /// 最大化したウィンドウが、収まるべき範囲（作業領域）からはみ出している幅（左・上・右・下、画面のピクセル）。
    /// 枠を自分で描くウィンドウは、最大化すると枠の太さだけ画面の外へはみ出すので、その分だけ内側に余白を入れる。
    /// </summary>
    public static (int Left, int Top, int Right, int Bottom) Overhang(
        (int Left, int Top, int Right, int Bottom) window,
        (int Left, int Top, int Right, int Bottom) area) =>
        (Math.Max(0, area.Left - window.Left),
         Math.Max(0, area.Top - window.Top),
         Math.Max(0, window.Right - area.Right),
         Math.Max(0, window.Bottom - area.Bottom));
}
