namespace Fusuma;

/// <summary>
/// 画面の端から出るもの（左右のパネル・タイトルバー・下端のバー）を決めるための、今の配置。
/// </summary>
/// <param name="Width">中身の範囲の幅</param>
/// <param name="Height">中身の範囲の高さ</param>
/// <param name="LeftOpen">左のパネルが出ているか</param>
/// <param name="LeftWidth">左のパネルの幅</param>
/// <param name="LeftTrigger">左端からこの幅以内に入ったら、左のパネルを出す</param>
/// <param name="RightOpen">右のパネル（アイコンの列か、中身も）が出ているか</param>
/// <param name="RightWidth">右のパネルの幅</param>
/// <param name="RightTrigger">右端からこの幅以内に入ったら、右のパネルを出す</param>
/// <param name="BottomBars">下端のバー（ステータスバーとスライダー）を合わせた高さ</param>
public readonly record struct EdgeLayout(
    double Width, double Height,
    bool LeftOpen, double LeftWidth, double LeftTrigger,
    bool RightOpen, double RightWidth, double RightTrigger,
    double BottomBars)
{
    /// <summary>左のパネルの範囲。まだ出ていなくても、近づくと出てくる幅は含める</summary>
    public double LeftZone => Math.Max(LeftOpen ? LeftWidth : 0, LeftTrigger);

    /// <summary>右のパネルの範囲。まだ出ていなくても、近づくと出てくる幅は含める</summary>
    public double RightZone => Math.Max(RightOpen ? RightWidth : 0, RightTrigger);
}

/// <summary>マウスが動いたときに、端から新しく出すもの</summary>
/// <param name="TitleBar">タイトルバーを重ねて出す</param>
/// <param name="Bottom">下端のバーを出す（出ていれば出したままにする）。false なら、少し待って隠す</param>
/// <param name="Left">左のパネルを出す</param>
/// <param name="Right">右のパネルを出す</param>
public readonly record struct EdgeDecision(bool TitleBar, bool Bottom, bool Left, bool Right);

/// <summary>
/// マウスの位置から、画面の端のどれを出すかを 1 か所で決める（画面に依存しない部分）。
/// 端から出るものは互いに重なるので、どれかを足す・変えるときは、ほかとの組み合わせをここで決める。
/// ・左右のパネルの上では、タイトルバーを出さない（パネルの上端のボタンを覆わない）
/// ・スライダーの操作中は、左右のパネルを出さない（端のページへ動かすときに覆わない）
/// ・下端のバーは全幅で出す（左右のパネルのほうが手前に描かれるので、重なっても困らない）
/// </summary>
public static class EdgeRules
{
    /// <summary>マウスが動いたとき、どれを出すか</summary>
    /// <param name="titleBarOnHover">タイトルバーを、近づいたときに出すか（隠す設定で、全画面でないとき）</param>
    /// <param name="usingSlider">ページのスライダーを操作しているか（<see cref="PageBarRules.HoldsEdgePanels"/>）</param>
    public static EdgeDecision OnMouseMove(double x, double y, EdgeLayout layout, bool titleBarOnHover, bool usingSlider) => new(
        TitleBar: titleBarOnHover
            && TitleBarRules.ShouldShow(x, y, layout.Width, layout.Height, layout.LeftZone, layout.RightZone),
        Bottom: IsNearBottom(x, y, layout),
        Left: !usingSlider && !layout.LeftOpen && x <= layout.LeftTrigger,
        Right: !usingSlider && !layout.RightOpen && x >= layout.Width - layout.RightTrigger);

    /// <summary>重ねて出したタイトルバーを、出したままにするか</summary>
    public static bool KeepsTitleBar(double x, double y, EdgeLayout layout) =>
        TitleBarRules.ShouldKeep(x, y, layout.Width, layout.Height, layout.LeftZone);

    /// <summary>下端のバーを、出したままにするか</summary>
    public static bool IsNearBottom(double x, double y, EdgeLayout layout) =>
        StatusBarRules.IsNearBottom(x, y, layout.Width, layout.Height, layout.BottomBars);

    /// <summary>右端の近く（右のパネルを出す範囲で、ウィンドウの中）にいるか</summary>
    public static bool IsNearRight(double x, double y, EdgeLayout layout) =>
        x >= layout.Width - layout.RightTrigger && x <= layout.Width && y >= 0 && y <= layout.Height;
}
