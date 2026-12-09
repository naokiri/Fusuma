using System.Windows;

namespace Fusuma;

/// <summary>画像の表示の大きさの決め方</summary>
public enum ZoomMode
{
    /// <summary>ウィンドウに収まる最大の大きさ（縦横比はそのまま。小さい画像は拡大する）</summary>
    FitWindow,
    /// <summary>横幅をウィンドウに合わせる（縦ははみ出してよい）</summary>
    FitWidth,
    /// <summary>縦幅をウィンドウに合わせる（横ははみ出してよい）</summary>
    FitHeight,
    /// <summary>原寸（画像の 1 ピクセルを画面の 1 ピクセルで表示）</summary>
    Original,
    /// <summary>Ctrl＋ホイールや + / − で指定した倍率</summary>
    Custom,
}

/// <summary>表示倍率と表示位置の計算（画面に依存しない部分）</summary>
public static class ZoomCalculator
{
    public const double MinZoom = 0.01;
    public const double MaxZoom = 64.0;

    /// <summary>Ctrl＋ホイール 1 ノッチ、+ / − キー 1 回で変える倍率</summary>
    public const double Step = 1.25;

    public static string Describe(ZoomMode mode) => mode switch
    {
        ZoomMode.FitWindow => "ウィンドウに合わせる",
        ZoomMode.FitWidth => "横幅に合わせる",
        ZoomMode.FitHeight => "縦幅に合わせる",
        ZoomMode.Original => "原寸",
        _ => "指定の倍率",
    };

    /// <summary>倍率を範囲に収める。壊れた値（0 以下・数でない）は 1.0 にする。</summary>
    public static double Clamp(double zoom) =>
        double.IsNaN(zoom) || double.IsInfinity(zoom) || zoom <= 0 ? 1.0 : Math.Clamp(zoom, MinZoom, MaxZoom);

    /// <summary>
    /// 表示倍率を求める。大きさはすべて画面のピクセル単位（content は画像のピクセル、viewport は表示領域の物理ピクセル）。
    /// </summary>
    public static double ZoomFor(ZoomMode mode, double contentWidth, double contentHeight,
        double viewportWidth, double viewportHeight, double customZoom)
    {
        if (contentWidth <= 0 || contentHeight <= 0) return 1.0;
        // 最小化中などで表示領域の大きさがないときは、合わせようがないので等倍にしておく
        bool noViewport = viewportWidth <= 0 || viewportHeight <= 0;

        double zoom = mode switch
        {
            ZoomMode.Original => 1.0,
            ZoomMode.Custom => customZoom,
            _ when noViewport => 1.0,
            ZoomMode.FitWidth => viewportWidth / contentWidth,
            ZoomMode.FitHeight => viewportHeight / contentHeight,
            _ => Math.Min(viewportWidth / contentWidth, viewportHeight / contentHeight),
        };
        return Clamp(zoom);
    }

    /// <summary>
    /// 新しく表示したときの位置（表示領域の左上から見た、画像の左上の位置）。
    /// 表示領域に収まる向きは真ん中に置き、はみ出す向きは読み始める側の端を見せる
    /// （縦は上端、横は右綴じなら右端・左綴じなら左端）。
    /// </summary>
    /// <param name="width">拡大縮小した後の画像の幅（表示領域と同じ単位）</param>
    public static Point Place(double width, double height, double viewportWidth, double viewportHeight, bool rightToLeft)
    {
        double x = width <= viewportWidth
            ? (viewportWidth - width) / 2
            : rightToLeft ? viewportWidth - width : 0;
        double y = height <= viewportHeight ? (viewportHeight - height) / 2 : 0;
        return new Point(x, y);
    }

    /// <summary>
    /// 表示領域の中の点 fixedPoint に見えている画像の場所が、倍率を変えた後も同じ所に留まる位置を求める。
    /// </summary>
    /// <param name="pan">今の画像の左上の位置</param>
    public static Point ZoomAround(Point pan, double oldZoom, double newZoom, Point fixedPoint)
    {
        if (oldZoom <= 0) return pan;
        double ratio = newZoom / oldZoom;
        return new Point(
            fixedPoint.X - (fixedPoint.X - pan.X) * ratio,
            fixedPoint.Y - (fixedPoint.Y - pan.Y) * ratio);
    }
}
