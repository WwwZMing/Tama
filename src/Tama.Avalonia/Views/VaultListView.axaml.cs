using Avalonia.Controls;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views;

public partial class VaultListView : UserControl
{
    public VaultListView() => InitializeComponent();

    /// <summary>
    /// 整行轻点 = 展开 / 收起（窄屏手风琴）。
    ///
    /// 窄屏下刻意不在 ListBox.PointerPressed 时改展开态（否则手指刚按下去准备滑动就会瞬间把当前行展开、
    /// 把上一行收起，导致滚动偏移突跳“瞬移”）；只有抬手确认位移未超 TapSlop 时才由这里真正切换展开态。
    /// </summary>
    private void OnHeaderRowTapped(CipherRow row, bool wasExpandedOnPress)
    {
        _ = wasExpandedOnPress;
        if (DataContext is not VaultViewModel vm) return;
        vm.ToggleRow(row);
    }
}
