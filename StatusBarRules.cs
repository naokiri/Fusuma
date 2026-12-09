namespace Fusuma;

/// <summary>
/// ステータスバーの表示・非表示の決め方（画面に依存しない部分）。
/// 通常の画面と全画面とで、表示するかどうかを別々に覚える。非表示のときも、マウスが下端に近づくと出す。
/// </summary>
public static class StatusBarRules
{
    /// <summary>下端からこの高さ以内にマウスが入ったら出す（ステータスバーがこれより高ければ、その高さ）</summary>
    public const double MinHoverHeight = 32;

    /// <summary>今の画面（通常・全画面）で、ステータスバーを常に表示する設定か</summary>
    public static bool IsPinned(AppSettings settings, bool fullScreen) =>
        fullScreen ? settings.ShowStatusBarInFullScreen : settings.ShowStatusBar;

    /// <summary>今の画面（通常・全画面）の設定だけを切り替える。切り替えた後の値を返す</summary>
    public static bool Toggle(AppSettings settings, bool fullScreen)
    {
        if (fullScreen) return settings.ShowStatusBarInFullScreen = !settings.ShowStatusBarInFullScreen;
        return settings.ShowStatusBar = !settings.ShowStatusBar;
    }

    /// <summary>ステータスバーを出すか：常に表示する設定か、マウスが下端に近いとき</summary>
    public static bool IsVisible(AppSettings settings, bool fullScreen, bool mouseNearBottom) =>
        IsPinned(settings, fullScreen) || mouseNearBottom;

    /// <summary>
    /// マウスが下端に近いか。左右の端も含めた全幅で測る（左右のパネルはステータスバーの上に重なるので、角で同時に出ても困らない）。
    /// ウィンドウの外（座標が範囲外）は近くない。
    /// </summary>
    public static bool IsNearBottom(double x, double y, double width, double height, double barHeight)
    {
        if (x < 0 || x > width || y < 0 || y > height) return false;
        return y >= height - Math.Max(barHeight, MinHoverHeight);
    }
}
