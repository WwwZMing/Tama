using System.Collections.Specialized;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Generators;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.VisualTree;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views.Controls;

/// <summary>
/// 精确高度虚拟化列表面板（替代 <see cref="VirtualizingStackPanel"/>）：
///
/// 为什么必须替代 Avalonia 内置的 <see cref="VirtualizingStackPanel"/>：
///   内置面板用“当前已渲染行的平均高度 × 行号”估算视口上方高度（<c>EstimateElementSizeU</c>）。
///   手机端采用手风琴就地展开（折叠行 ~62dp，展开行 ~460dp）：当列表滚到第 100 行并展开时，
///   ~12 个已渲染行的均值瞬间从 62dp 飙到 95dp，上方 99 行凭空暴涨 +3300dp，导致点击/滚出视野时整屏“瞬移”！
///
/// 解法：
///   所有折叠行共享统一的精确高度 <see cref="_collapsedHeight"/>，仅对真正展开的极少数行记录实际测量高度。
///   所有行坐标与总高度全部 O(1) 精确计算，零平均估算误差；且当视口上方的展开行被收起时，
///   同步补偿 <see cref="ScrollViewer.Offset"/>，保证当前手指点击的目标行纹丝不动原地展开。
/// </summary>
public sealed class VaultVirtualizingPanel : VirtualizingPanel
{
    private const double DefaultRowHeight = 62.0;

    private readonly Dictionary<int, Control> _realized = new(32);
    private readonly Dictionary<int, double> _expandedHeights = new(4);
    private readonly Stack<Control> _recyclePool = new(32);
    private readonly List<int> _toRecycle = new(32);
    private readonly List<int> _toPrune = new(4);

    private double _collapsedHeight = DefaultRowHeight;
    private bool _hasCalibratedCollapsedHeight;
    private Rect _viewport;
    private bool _hasViewport;
    private bool _viewportSubscribed;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!_viewportSubscribed)
        {
            EffectiveViewportChanged += OnEffectiveViewportChanged;
            _viewportSubscribed = true;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_viewportSubscribed)
        {
            EffectiveViewportChanged -= OnEffectiveViewportChanged;
            _viewportSubscribed = false;
        }
        _hasViewport = false;
    }

    private void OnEffectiveViewportChanged(object? sender, EffectiveViewportChangedEventArgs e)
    {
        var vp = e.EffectiveViewport;
        if (Bounds.Height > 0 && Bounds.Width > 0)
            vp = vp.Intersect(new Rect(Bounds.Size));

        if (_hasViewport &&
            Math.Abs(vp.Y - _viewport.Y) < 0.25 &&
            Math.Abs(vp.Height - _viewport.Height) < 0.25 &&
            Math.Abs(vp.Width - _viewport.Width) < 0.25)
        {
            return;
        }

        _viewport = vp;
        _hasViewport = true;
        InvalidateMeasure();
    }

    protected override void OnItemsChanged(IReadOnlyList<object?> items, NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(items, e);
        _expandedHeights.Clear();
        RecycleAll();
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var items = Items;
        var count = items.Count;
        var width = double.IsInfinity(availableSize.Width)
            ? (_hasViewport && _viewport.Width > 0 ? _viewport.Width : 0)
            : availableSize.Width;

        if (count == 0)
        {
            _expandedHeights.Clear();
            RecycleAll();
            return new Size(width, 0);
        }

        // 1) 清理已经收起或越界的展开行高度记录；若被收起的展开行位于当前视口上方，
        //    同步将 ScrollViewer.Offset 向上回移对应高度差，保证当前屏幕里的行一像素都不跳。
        PruneCollapsedAboveViewport(items, count);

        // 2) 计算当前视口覆盖的精确行区间（上下各留 1 行余量，完全逐行增量回收，零批量尖峰）
        var vpTop = _hasViewport ? Math.Max(0, _viewport.Top) : 0;
        var vpHeight = _hasViewport && _viewport.Height > 1
            ? _viewport.Height
            : (double.IsInfinity(availableSize.Height) ? 900.0 : Math.Max(availableSize.Height, _collapsedHeight * 4));
        var vpBottom = vpTop + vpHeight;

        var firstIndex = Math.Max(0, FindIndexAtY(Math.Max(0, vpTop - _collapsedHeight), count));
        var lastIndex = Math.Min(count - 1, FindIndexAtY(vpBottom + _collapsedHeight, count));

        // 3) 回收视口外容器
        _toRecycle.Clear();
        foreach (var kv in _realized)
        {
            if (kv.Key < firstIndex || kv.Key > lastIndex)
                _toRecycle.Add(kv.Key);
        }
        for (var i = 0; i < _toRecycle.Count; i++)
            RecycleAt(_toRecycle[i]);

        // 4) 实例化并测量视口内容器
        var itemConstraint = new Size(width, double.PositiveInfinity);
        var generator = ItemContainerGenerator;
        var maxMeasuredWidth = width;

        for (var i = firstIndex; i <= lastIndex; i++)
        {
            if (!_realized.TryGetValue(i, out var container))
            {
                container = RealizeItem(generator, items[i], i);
                if (container is null) continue;
                _realized[i] = container;
            }

            container.Measure(itemConstraint);
            var desired = container.DesiredSize;
            if (desired.Width > maxMeasuredWidth && double.IsInfinity(availableSize.Width))
                maxMeasuredWidth = desired.Width;

            var isExpanded = items[i] is CipherRow { IsExpanded: true };
            if (isExpanded)
            {
                if (desired.Height > _collapsedHeight + 0.5)
                    _expandedHeights[i] = desired.Height;
                else
                    _expandedHeights.Remove(i);
            }
            else
            {
                _expandedHeights.Remove(i);
                if (!_hasCalibratedCollapsedHeight && desired.Height >= 24.0)
                {
                    _collapsedHeight = desired.Height;
                    _hasCalibratedCollapsedHeight = true;
                }
            }
        }

        var totalHeight = GetTotalHeight(count);
        return new Size(maxMeasuredWidth, totalHeight);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var count = Items.Count;
        var width = finalSize.Width;

        foreach (var kv in _realized)
        {
            var index = kv.Key;
            if (index < 0 || index >= count) continue;

            var container = kv.Value;
            var y = GetItemTop(index);
            var h = GetItemHeight(index);
            container.Arrange(new Rect(0, y, width, h));
        }

        return new Size(width, Math.Max(finalSize.Height, GetTotalHeight(count)));
    }

    protected override Control? ContainerFromIndex(int index)
        => _realized.TryGetValue(index, out var c) ? c : null;

    protected override int IndexFromContainer(Control container)
    {
        foreach (var kv in _realized)
            if (ReferenceEquals(kv.Value, container))
                return kv.Key;
        return -1;
    }

    protected override IEnumerable<Control> GetRealizedContainers() => _realized.Values;

    protected override Control? ScrollIntoView(int index)
    {
        var items = Items;
        if (index < 0 || index >= items.Count) return null;

        if (!_realized.TryGetValue(index, out var container))
        {
            container = RealizeItem(ItemContainerGenerator, items[index], index);
            if (container is null) return null;
            _realized[index] = container;
            var w = Bounds.Width > 0 ? Bounds.Width : (_hasViewport ? _viewport.Width : 360);
            container.Measure(new Size(w, double.PositiveInfinity));
            container.Arrange(new Rect(0, GetItemTop(index), w, GetItemHeight(index)));
        }

        return container;
    }

    protected override IInputElement? GetControl(NavigationDirection direction, IInputElement? from, bool wrap)
    {
        var count = Items.Count;
        if (count == 0) return null;

        var fromIndex = from is Control c ? IndexFromContainer(c) : -1;
        var nextIndex = direction switch
        {
            NavigationDirection.First => 0,
            NavigationDirection.Last => count - 1,
            NavigationDirection.Up or NavigationDirection.Previous => fromIndex > 0 ? fromIndex - 1 : (wrap ? count - 1 : 0),
            NavigationDirection.Down or NavigationDirection.Next => fromIndex >= 0 && fromIndex < count - 1 ? fromIndex + 1 : (wrap ? 0 : count - 1),
            _ => -1,
        };

        return nextIndex >= 0 ? ScrollIntoView(nextIndex) : null;
    }

    private void PruneCollapsedAboveViewport(IReadOnlyList<object?> items, int count)
    {
        if (_expandedHeights.Count == 0) return;

        _toPrune.Clear();
        var deltaAbove = 0.0;
        var vpTop = _hasViewport ? _viewport.Top : 0;

        foreach (var kv in _expandedHeights)
        {
            var idx = kv.Key;
            var stillExpanded = idx >= 0 && idx < count && items[idx] is CipherRow { IsExpanded: true };
            if (stillExpanded) continue;

            _toPrune.Add(idx);
            if (_hasViewport && GetItemTop(idx) + _collapsedHeight < vpTop)
                deltaAbove -= kv.Value - _collapsedHeight;
        }

        for (var i = 0; i < _toPrune.Count; i++)
            _expandedHeights.Remove(_toPrune[i]);

        if (Math.Abs(deltaAbove) > 0.5 && this.FindAncestorOfType<ScrollViewer>() is { } sv)
        {
            var targetY = Math.Max(0, sv.Offset.Y + deltaAbove);
            _viewport = _viewport.WithY(Math.Max(0, _viewport.Y + deltaAbove));
            sv.Offset = new Vector(sv.Offset.X, targetY);
        }
    }

    private Control? RealizeItem(ItemContainerGenerator? generator, object? item, int index)
    {
        if (generator is null) return null;

        Control container;
        if (generator.NeedsContainer(item, index, out var recycleKey))
        {
            if (_recyclePool.Count > 0)
            {
                container = _recyclePool.Pop();
                container.IsVisible = true;
            }
            else
            {
                container = generator.CreateContainer(item, index, recycleKey);
                AddInternalChild(container);
            }

            generator.PrepareItemContainer(container, item, index);
            generator.ItemContainerPrepared(container, item, index);
            return container;
        }

        if (item is Control direct)
        {
            if (direct.Parent is null) AddInternalChild(direct);
            direct.IsVisible = true;
            return direct;
        }

        return null;
    }

    private void RecycleAt(int index)
    {
        if (!_realized.Remove(index, out var container)) return;
        container.IsVisible = false;
        ItemContainerGenerator?.ClearItemContainer(container);
        _recyclePool.Push(container);
    }

    private void RecycleAll()
    {
        if (_realized.Count == 0) return;
        _toRecycle.Clear();
        foreach (var key in _realized.Keys) _toRecycle.Add(key);
        for (var i = 0; i < _toRecycle.Count; i++) RecycleAt(_toRecycle[i]);
    }

    private double GetItemHeight(int index)
        => _expandedHeights.TryGetValue(index, out var h) ? h : _collapsedHeight;

    private double GetItemTop(int index)
    {
        var y = index * _collapsedHeight;
        foreach (var kv in _expandedHeights)
            if (kv.Key < index) y += kv.Value - _collapsedHeight;
        return y;
    }

    private double GetTotalHeight(int count)
    {
        var total = count * _collapsedHeight;
        foreach (var kv in _expandedHeights)
            if (kv.Key < count) total += kv.Value - _collapsedHeight;
        return total;
    }

    private int FindIndexAtY(double y, int count)
    {
        if (count <= 0 || y <= 0) return 0;
        if (_expandedHeights.Count == 0)
            return Math.Clamp((int)(y / _collapsedHeight), 0, count - 1);

        var extraBefore = 0.0;
        if (_expandedHeights.Count == 1)
        {
            foreach (var kv in _expandedHeights)
            {
                if (kv.Key >= count) break;
                var top = kv.Key * _collapsedHeight;
                if (y < top) return Math.Clamp((int)(y / _collapsedHeight), 0, count - 1);
                if (y < top + kv.Value) return kv.Key;
                extraBefore = kv.Value - _collapsedHeight;
            }
            return Math.Clamp((int)((y - extraBefore) / _collapsedHeight), 0, count - 1);
        }

        foreach (var kv in _expandedHeights.OrderBy(p => p.Key))
        {
            if (kv.Key >= count) break;
            var top = kv.Key * _collapsedHeight + extraBefore;
            if (y < top) return Math.Clamp((int)((y - extraBefore) / _collapsedHeight), 0, count - 1);
            if (y < top + kv.Value) return kv.Key;
            extraBefore += kv.Value - _collapsedHeight;
        }

        return Math.Clamp((int)((y - extraBefore) / _collapsedHeight), 0, count - 1);
    }
}
