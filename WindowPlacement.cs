using System.Runtime.InteropServices;
using System.Windows;

namespace Fusuma;

/// <summary>保存しておくウィンドウの位置・大きさ（最大化していたときは、最大化を解いたときの位置・大きさ）</summary>
public sealed class WindowPlacementSetting
{
    public double Left { get; set; }
    public double Top { get; set; }
    public double Width { get; set; }
    public double Height { get; set; }
    public bool Maximized { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid =>
        double.IsFinite(Left) && double.IsFinite(Top) && double.IsFinite(Width) && double.IsFinite(Height)
        && Width > 0 && Height > 0;
}

/// <summary>
/// ウィンドウを画面の中に収める計算。
/// ディスプレイを外した・解像度を下げた、などで前回の位置が画面の外になっていたら、いちばん近いディスプレイの中へ動かす。
/// 座標はどれも同じ単位（実際に使うときは画面のピクセル）であればよい。
/// </summary>
public static class WindowPlacement
{
    /// <summary>タイトルバーとみなす、ウィンドウの上端からの高さ</summary>
    public const double TitleBarHeight = 32;

    /// <summary>タイトルバーがこれだけ見えていれば、つかんで動かせるので、そのままにする</summary>
    public const double MinVisibleTitleWidth = 100;
    public const double MinVisibleTitleHeight = 8;

    /// <summary>
    /// ウィンドウの位置・大きさを、画面（ディスプレイの作業領域。タスクバーを除いた部分）の中に収める。
    /// タイトルバーがどこかのディスプレイで十分に見えていれば、そのまま返す（複数のディスプレイにまたがっていてもよい）。
    /// 見えていなければ、いちばん重なっている（重なっていなければ、いちばん近い）ディスプレイの中に収める。
    /// ディスプレイより大きければ、ディスプレイの大きさまで縮める。
    /// </summary>
    public static Rect Fit(Rect window, IReadOnlyList<Rect> workAreas)
    {
        if (workAreas.Count == 0 || window.IsEmpty) return window;

        if (IsTitleBarVisible(window, workAreas)) return window;

        var target = workAreas
            .OrderByDescending(area => Area(Rect.Intersect(window, area)))
            .ThenBy(area => Distance(Center(window), Center(area)))
            .First();

        double width = Math.Min(window.Width, target.Width);
        double height = Math.Min(window.Height, target.Height);
        double left = Math.Clamp(window.Left, target.Left, target.Right - width);
        double top = Math.Clamp(window.Top, target.Top, target.Bottom - height);
        return new Rect(left, top, width, height);
    }

    public static bool IsTitleBarVisible(Rect window, IReadOnlyList<Rect> workAreas)
    {
        var titleBar = new Rect(window.Left, window.Top, window.Width, Math.Min(TitleBarHeight, window.Height));
        double needWidth = Math.Min(MinVisibleTitleWidth, window.Width);
        double needHeight = Math.Min(MinVisibleTitleHeight, titleBar.Height);
        return workAreas.Any(area =>
        {
            var visible = Rect.Intersect(titleBar, area);
            return !visible.IsEmpty && visible.Width >= needWidth && visible.Height >= needHeight;
        });
    }

    private static double Area(Rect r) => r.IsEmpty ? 0 : r.Width * r.Height;

    private static Point Center(Rect r) => new(r.Left + r.Width / 2, r.Top + r.Height / 2);

    private static double Distance(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));

    // ---------------------------------------------------------------
    // 実際のウィンドウとディスプレイ（Win32。座標は画面のピクセル）
    // ---------------------------------------------------------------

    /// <summary>
    /// ウィンドウが画面の外にあれば、画面の中へ動かす。ウィンドウを作った後・表示する前（SourceInitialized）に呼ぶ。
    /// ピクセルで計算するので、ディスプレイごとに拡大率が違っても正しく収まる。
    /// </summary>
    public static void EnsureOnScreen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return;
        var current = new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
        var fitted = Fit(current, GetWorkAreas());
        if (fitted == current) return;
        SetWindowPos(hwnd, IntPtr.Zero, (int)fitted.Left, (int)fitted.Top, (int)fitted.Width, (int)fitted.Height,
            SWP_NOZORDER | SWP_NOACTIVATE);
    }

    /// <summary>ウィンドウの位置と、ウィンドウがあるディスプレイの作業領域（画面のピクセル）。取れなければ null</summary>
    public static ((int Left, int Top, int Right, int Bottom) Window, (int Left, int Top, int Right, int Bottom) Work)? GetWindowAndWorkArea(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var r)) return null;
        var monitor = MonitorFromWindow(hwnd, MONITOR_DEFAULTTONEAREST);
        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info)) return null;
        var w = info.rcWork;
        return ((r.Left, r.Top, r.Right, r.Bottom), (w.Left, w.Top, w.Right, w.Bottom));
    }

    private const uint MONITOR_DEFAULTTONEAREST = 2;

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);

    /// <summary>すべてのディスプレイの作業領域（タスクバーを除いた部分）</summary>
    public static List<Rect> GetWorkAreas()
    {
        var areas = new List<Rect>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (monitor, _, _, _) =>
        {
            var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(monitor, ref info))
            {
                var w = info.rcWork;
                areas.Add(new Rect(w.Left, w.Top, w.Right - w.Left, w.Bottom - w.Top));
            }
            return true;
        }, IntPtr.Zero);
        return areas;
    }

    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
