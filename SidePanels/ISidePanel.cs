using System.Windows;

namespace Fusuma;

/// <summary>
/// 左右の端から出てくるパネル（EdgePanel）に表示する機能の 1 つ。
/// 新しい機能を足すときは、これを実装したクラスを、MainWindow のコンストラクタで左か右の EdgePanel に加える（Add）。
/// 端の縦の列に Glyph のアイコンが並び、選んだ機能の View がその隣に表示される。
/// </summary>
public interface ISidePanel
{
    /// <summary>アイコンにマウスを乗せたときに出す名前</summary>
    string Title { get; }

    /// <summary>アイコン（Segoe Fluent Icons / Segoe MDL2 Assets の文字）</summary>
    string Glyph { get; }

    /// <summary>パネルの中身</summary>
    FrameworkElement View { get; }

    /// <summary>パネルが出てきたとき、またはこの機能が選ばれたときに呼ばれる</summary>
    void OnShown();

    /// <summary>
    /// true のあいだは、マウスがパネルから離れても隠さない
    /// （右クリックメニューを開いているときなど。メニューはパネルの外の別ウィンドウになるため）
    /// </summary>
    bool HoldOpen => false;
}
