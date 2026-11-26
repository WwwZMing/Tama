using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views;

/// <summary>
/// 外壳视图。除了装载 XAML，这里还负责**窄屏左右滑动切页**的手势识别。
///
/// 为什么手写 Pointer 事件而不用 Gestures：Avalonia 内置的手势识别器只有 pinch / scroll / pull，
/// 没有水平 swipe；而这里要的判定规则很具体（位移阈值 + 轴向锁定 + 起手排除区），手写更可控：
///   · 横向位移 ≥ 56px 才触发；先看 12px 定轴向，避免纵向滚动被误判成横滑
///   · 从 TextBox / ComboBox / Slider 起手不算（选字、开下拉、拉滑块都在它们身上）
///   · 浮层（对话框）打开时不算
///   · 纵向手势一律放行给 ScrollViewer
/// </summary>
public partial class ShellView : UserControl
{
    private const double SwipeThreshold = 56;
    private const double AxisLock = 12;

    private static readonly int[] FocusScrollDelaysMs = [0, 80, 220, 450, 700];

    private enum SwipeAxis { Undecided, Horizontal, Vertical }

    private Point? _startPoint;
    private SwipeAxis _axis = SwipeAxis.Undecided;

    public ShellView()
    {
        InitializeComponent();

        AddHandler(GotFocusEvent, OnInputGotFocus,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);

        // Esc 关闭浮层（桌面）：键盘用户不该被逼去点那颗按钮
        AddHandler(KeyDownEvent, OnKeyDownBubble, RoutingStrategies.Bubble);

        // Tunnel：在子控件（列表项、按钮）之前拿到事件，但不阻止它们自己的处理
        AddHandler(PointerPressedEvent, OnPointerPressedTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnPointerMovedTunnel, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnPointerReleasedTunnel, RoutingStrategies.Tunnel);
    }

    private async void OnInputGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (e.Source is not TextBox textBox) return;

        try
        {
            // 键盘 inset 先触发布局缩短，动画结束后再滚一次，确保所有页面共用同一行为。
            foreach (var delay in FocusScrollDelaysMs)
            {
                if (delay > 0) await Task.Delay(delay);
                if (!textBox.IsAttachedToVisualTree()) return;
                textBox.BringIntoView();
            }
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Scroll focused input into view failed");
        }
    }

    /// <summary>点浮层外的暗色遮罩 = 关（表单类浮层由 <c>OverlayCanDismiss</c> 挡住）。</summary>
    private void OnScrimPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 只有**直接点到遮罩本身**才算"点外面"；点在卡片/抽屉里的事件源不是这块 Border
        if (!ReferenceEquals(e.Source, sender)) return;
        (DataContext as ShellViewModel)?.DismissOverlay();
        e.Handled = true;
    }

    private void OnKeyDownBubble(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        if (DataContext is not ShellViewModel vm || vm.OverlayContent is null) return;

        vm.DismissOverlay();
        e.Handled = true;
    }

    private void OnPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
    {
        ResetGesture();

        if (DataContext is not ShellViewModel vm) return;
        if (!vm.IsUnlocked || !vm.IsCompact) return;          // 只有窄屏才启用
        if (vm.OverlayContent is not null) return;            // 有对话框时不切页
        if (IsInteractiveControl(e.Source as Visual)) return; // 输入框 / 下拉 / 滑块

        _startPoint = e.GetPosition(this);
    }

    private void OnPointerMovedTunnel(object? sender, PointerEventArgs e)
    {
        if (_startPoint is not { } start) return;

        var current = e.GetPosition(this);
        var dx = current.X - start.X;
        var dy = current.Y - start.Y;

        // 先锁定轴向：一旦判成纵向，这次手势就彻底交给 ScrollViewer，不再回头
        if (_axis == SwipeAxis.Undecided && (Math.Abs(dx) > AxisLock || Math.Abs(dy) > AxisLock))
            _axis = Math.Abs(dx) > Math.Abs(dy) ? SwipeAxis.Horizontal : SwipeAxis.Vertical;
    }

    private void OnPointerReleasedTunnel(object? sender, PointerReleasedEventArgs e)
    {
        var start = _startPoint;
        var axis = _axis;
        ResetGesture();

        if (start is not { } origin || axis != SwipeAxis.Horizontal) return;

        var dx = e.GetPosition(this).X - origin.X;
        if (Math.Abs(dx) < SwipeThreshold) return;

        // 手指左滑（dx < 0）→ 下一项；右滑 → 上一项
        if (DataContext is ShellViewModel vm) vm.SwipeNavigate(dx < 0 ? 1 : -1);
    }

    private void ResetGesture()
    {
        _startPoint = null;
        _axis = SwipeAxis.Undecided;
    }

    /// <summary>
    /// 起手在这些控件上时不接管手势：在密码框里拖动是选字，在滑块/下拉上拖动是调值，
    /// 把这些当成切页会让人抓狂。
    /// </summary>
    private static bool IsInteractiveControl(Visual? source)
    {
        if (source is null) return false;
        return source is TextBox or ComboBox or Slider
               || source.FindAncestorOfType<TextBox>() is not null
               || source.FindAncestorOfType<ComboBox>() is not null
               || source.FindAncestorOfType<Slider>() is not null;
    }
}
