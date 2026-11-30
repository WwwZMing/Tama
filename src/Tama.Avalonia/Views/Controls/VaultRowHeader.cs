using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.Styling;
using Tama.Avalonia.Behaviors;
using Tama.Avalonia.ViewModels;

namespace Tama.Avalonia.Views.Controls;

/// <summary>
/// 保险库列表的高性能自绘行头（固定 58dp 高度 + TextLayout 缓存）。
///
/// 为什么用单控件自绘替代 20+ 节点的 XAML 行模板：
///   快速甩滑时单帧（8.3ms @ 120Hz）要回收并重绑 2~4 行。XAML 模板每行切换 DataContext
///   会触发多次 IsVisible 布局重算（InvalidateMeasure）与 HarfBuzz 中文字体回退重塑。
///   本控件固定高度为 58dp（零 Measure 递归），换 Row 时仅调 InvalidateVisual，
///   且对 Name / Secondary / Monogram / TotpCode 的 TextLayout 按文本与宽度缓存，
///   高速上下回滑时直接命中缓存绘制，几乎零 UI 线程分配与整形开销。
/// </summary>
public sealed class VaultRowHeader : Control
{
    public const double FixedHeight = 58.0;
    private const double MarginX = 10.0;
    private const double BadgeSize = 34.0;
    private const double BadgeRadius = 10.0;
    private const double BadgeGap = 11.0;
    private const double TextRightGap = 8.0;
    private const double RightItemGap = 6.0;
    private const double TotpRingSize = 14.0;
    private const double TapSlop = 10.0;

    public static readonly StyledProperty<CipherRow?> RowProperty =
        AvaloniaProperty.Register<VaultRowHeader, CipherRow?>(nameof(Row));

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<VaultRowHeader, bool>(nameof(IsCompact));

    private CipherRow? _subscribedRow;
    private Rect _totpBounds;
    private bool _totpHovered;

    private CipherRow? _pressedRow;
    private Point _pressedScreenAt;
    private bool _pressedInTotp;
    private bool _wasExpandedOnPress;

    /// <summary>点在行头非 TOTP 区域且未拖动时触发，供 VaultListView 处理窄屏手风琴展开/收起。</summary>
    public event Action<CipherRow, bool>? RowTapped;

    static VaultRowHeader()
    {
        RowProperty.Changed.AddClassHandler<VaultRowHeader>((c, e) =>
            c.OnRowChanged(e.OldValue as CipherRow, e.NewValue as CipherRow));
        IsCompactProperty.Changed.AddClassHandler<VaultRowHeader>((c, _) => c.InvalidateVisual());
    }

    public VaultRowHeader()
    {
        Height = FixedHeight;
        MinHeight = FixedHeight;
        MaxHeight = FixedHeight;
    }

    public CipherRow? Row
    {
        get => GetValue(RowProperty);
        set => SetValue(RowProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var w = double.IsInfinity(availableSize.Width) ? 0 : availableSize.Width;
        return new Size(w, FixedHeight);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        Subscribe(Row);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Unsubscribe();
        ResetPress();
    }

    private void OnRowChanged(CipherRow? oldRow, CipherRow? newRow)
    {
        _ = oldRow;
        ResetPress();
        _totpBounds = default;
        if (_totpHovered)
        {
            _totpHovered = false;
            Cursor = Cursor.Default;
        }
        Subscribe(newRow);
        InvalidateVisual();
    }

    private void Subscribe(CipherRow? row)
    {
        if (ReferenceEquals(_subscribedRow, row)) return;
        Unsubscribe();
        _subscribedRow = row;
        if (_subscribedRow is not null)
            _subscribedRow.PropertyChanged += OnRowPropertyChanged;
    }

    private void Unsubscribe()
    {
        if (_subscribedRow is not null)
        {
            _subscribedRow.PropertyChanged -= OnRowPropertyChanged;
            _subscribedRow = null;
        }
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(CipherRow.TotpProgress)
            or nameof(CipherRow.TotpCode)
            or nameof(CipherRow.TotpExpiring)
            or nameof(CipherRow.IsExpanded))
        {
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (IsCompact || e.Pointer.Type == PointerType.Touch) return;

        var inTotp = _totpBounds.Width > 0 && _totpBounds.Contains(e.GetPosition(this));
        if (inTotp != _totpHovered)
        {
            _totpHovered = inTotp;
            Cursor = inTotp ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_totpHovered)
        {
            _totpHovered = false;
            Cursor = Cursor.Default;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        ResetPress();

        // 若本次按下刚刚刹停了高速惯性滑动，只做“按停”，绝不误触展开当前飞过指尖的那一行
        if (SmoothTouchScroll.WasBrakingPress(this)) return;

        var row = Row;
        if (row is null) return;

        var localPos = e.GetPosition(this);
        var screenPos = e.GetPosition(TopLevel.GetTopLevel(this));
        _pressedRow = row;
        _pressedScreenAt = screenPos;
        _pressedInTotp = _totpBounds.Width > 0 && _totpBounds.Contains(localPos);
        _wasExpandedOnPress = row.IsExpanded;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var row = _pressedRow;
        var pressedScreenAt = _pressedScreenAt;
        var pressedInTotp = _pressedInTotp;
        var wasExpanded = _wasExpandedOnPress;
        ResetPress();

        if (row is null || !ReferenceEquals(Row, row)) return;

        // 必须用静止的 TopLevel 屏幕坐标判断位移：控件本身会跟着 ScrollViewer 一起移动，
        // 用 GetPosition(this) 会把 500dp 滑动误判成 0dp 轻点！
        var releasedScreenAt = e.GetPosition(TopLevel.GetTopLevel(this));
        if (Math.Abs(releasedScreenAt.X - pressedScreenAt.X) > TapSlop ||
            Math.Abs(releasedScreenAt.Y - pressedScreenAt.Y) > TapSlop)
            return;

        var releasedLocalAt = e.GetPosition(this);
        if (pressedInTotp && _totpBounds.Width > 0 && _totpBounds.Contains(releasedLocalAt))
        {
            if (row.CopyTotpCommand?.CanExecute(row) == true)
                row.CopyTotpCommand.Execute(row);
            e.Handled = true;
            return;
        }

        if (!pressedInTotp)
        {
            RowTapped?.Invoke(row, wasExpanded);
            e.Handled = true;
        }
    }

    private void ResetPress()
    {
        _pressedRow = null;
        _pressedScreenAt = default;
        _pressedInTotp = false;
        _wasExpandedOnPress = false;
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 1 || h <= 1) return;

        // 透明全宽命中层：确保点击行内空白处也能触发指针事件
        context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));

        var row = Row;
        if (row is null) return;

        var cache = RowRenderCache.For(this);
        var centerY = h * 0.5;

        // 1) 左侧 34x34 圆角徽标
        var badgeRect = new Rect(MarginX, (h - BadgeSize) * 0.5, BadgeSize, BadgeSize);
        context.DrawRectangle(cache.FieldBrush, null, badgeRect, BadgeRadius, BadgeRadius);

        if (row.ShowMonogram)
        {
            var monoLayout = cache.GetMonogram(row.Monogram);
            var mx = badgeRect.X + (BadgeSize - monoLayout.Width) * 0.5;
            var my = badgeRect.Y + (BadgeSize - monoLayout.Height) * 0.5;
            monoLayout.Draw(context, new Point(mx, my));
        }
        else
        {
            DrawIcon(context, row.Icon, cache.MutedBrush,
                new Rect(badgeRect.X + (BadgeSize - 16) * 0.5, badgeRect.Y + (BadgeSize - 16) * 0.5, 16, 16));
        }

        // 2) 右侧元素（从右向左排版：箭头 ← 星标 ← TOTP 药丸）
        var rightX = w - MarginX;

        if (row.IsExpanded)
        {
            var chevSize = 14.0;
            rightX -= 2.0 + chevSize;
            DrawIcon(context, Icons.ChevronUp, cache.MutedBrush,
                new Rect(rightX, centerY - chevSize * 0.5, chevSize, chevSize));
            rightX -= 4.0;
        }
        else
        {
            var chevSize = 12.0;
            rightX -= chevSize;
            DrawIcon(context, Icons.Chevron, cache.ChevronMutedBrush,
                new Rect(rightX, centerY - chevSize * 0.5, chevSize, chevSize));
            rightX -= 2.0;
        }

        if (row.Favorite)
        {
            rightX -= RightItemGap + 13.0;
            DrawIcon(context, Icons.StarFilled, cache.WarnBrush,
                new Rect(rightX, centerY - 6.5, 13.0, 13.0));
        }

        if (row.HasTotp)
        {
            var pillHeight = IsCompact ? 30.0 : 26.0;
            var pillPadX = IsCompact ? 9.0 : 8.0;
            var pillRadius = IsCompact ? 9.0 : 8.0;
            var codeLayout = cache.GetTotpCode(row.TotpCode, row.TotpExpiring);
            var pillWidth = pillPadX * 2 + codeLayout.Width + 5.0 + TotpRingSize;

            rightX -= RightItemGap + pillWidth;
            var pillRect = new Rect(rightX, centerY - pillHeight * 0.5, pillWidth, pillHeight);
            _totpBounds = pillRect;

            var pillBg = _totpHovered && !IsCompact ? cache.AccentSoftBrush : cache.FieldBrush;
            context.DrawRectangle(pillBg, null, pillRect, pillRadius, pillRadius);

            var codeX = pillRect.X + pillPadX;
            var codeY = centerY - codeLayout.Height * 0.5;
            codeLayout.Draw(context, new Point(codeX, codeY));

            var ringCenter = new Point(pillRect.Right - pillPadX - TotpRingSize * 0.5, centerY);
            DrawTotpRing(context, ringCenter, row.TotpProgress, row.TotpExpiring, cache);
        }
        else
        {
            _totpBounds = default;
        }

        // 3) 中间文字区（单行名称 + 可选第二行 副标题 · 待同步）
        var textLeft = MarginX + BadgeSize + BadgeGap;
        var textWidth = rightX - textLeft - TextRightGap;
        if (textWidth < 16) return;

        var nameLayout = cache.GetName(row.Name, textWidth);

        if (!row.HasSecondaryLine)
        {
            nameLayout.Draw(context, new Point(textLeft, centerY - nameLayout.Height * 0.5));
            return;
        }

        TextLayout? secLayout = null;
        TextLayout? pendingLayout = row.IsPending ? cache.PendingLayout : null;

        var secMaxWidth = textWidth;
        if (pendingLayout is not null)
        {
            secMaxWidth = row.HasSecondary
                ? Math.Max(0, textWidth - pendingLayout.Width - 6.0)
                : 0;
        }

        if (row.HasSecondary && secMaxWidth >= 8.0)
            secLayout = cache.GetSecondary(row.Secondary, secMaxWidth);

        var secondLineHeight = Math.Max(secLayout?.Height ?? 0, pendingLayout?.Height ?? 0);
        const double lineSpacing = 2.0;
        var totalTextHeight = nameLayout.Height + lineSpacing + secondLineHeight;
        var topY = centerY - totalTextHeight * 0.5;

        nameLayout.Draw(context, new Point(textLeft, topY));

        var secondY = topY + nameLayout.Height + lineSpacing;
        var pendingX = textLeft;
        if (secLayout is not null)
        {
            secLayout.Draw(context, new Point(textLeft, secondY));
            pendingX = textLeft + Math.Min(secLayout.Width, secMaxWidth) + 6.0;
        }

        if (pendingLayout is not null)
        {
            var py = secondY + (secondLineHeight - pendingLayout.Height) * 0.5;
            pendingLayout.Draw(context, new Point(pendingX, py));
        }
    }

    private static void DrawIcon(DrawingContext context, Geometry geometry, IBrush brush, Rect target)
    {
        var bounds = geometry.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var scale = Math.Min(target.Width / bounds.Width, target.Height / bounds.Height);
        var dx = target.X + (target.Width - bounds.Width * scale) * 0.5 - bounds.X * scale;
        var dy = target.Y + (target.Height - bounds.Height * scale) * 0.5 - bounds.Y * scale;

        var matrix = new Matrix(scale, 0, 0, scale, dx, dy);
        using (context.PushTransform(matrix))
            context.DrawGeometry(brush, null, geometry);
    }

    private static void DrawTotpRing(DrawingContext context, Point center, double progress, bool expiring,
        RowRenderCache cache)
    {
        const double thickness = 1.8;
        const double radius = (TotpRingSize - thickness) * 0.5;

        context.DrawEllipse(null, cache.TotpTrackPen, center, radius, radius);

        var p = Math.Clamp(progress, 0, 1);
        if (p <= 0) return;

        var pen = expiring ? cache.TotpWarnPen : cache.TotpRingPen;
        if (p >= 0.999)
        {
            context.DrawEllipse(null, pen, center, radius, radius);
            return;
        }

        var geometry = cache.GetTotpArc(p);
        if (geometry is null) return;

        using (context.PushTransform(Matrix.CreateTranslation(center.X, center.Y)))
            context.DrawGeometry(null, pen, geometry);
    }

    private static Point PointOn(Point center, double radius, double angle)
        => new(center.X + radius * Math.Cos(angle), center.Y + radius * Math.Sin(angle));

    /// <summary>
    /// 按当前主题共享的画刷、画笔与 TextLayout 缓存。
    /// 主题切换时整批重建并释放旧 TextLayout，列表滚动回收期间零重复 HarfBuzz 整形；
    /// 超出容量时增量淘汰少量最旧条目，绝不整表清空引发单帧尖峰。
    /// </summary>
    private sealed class RowRenderCache
    {
        private const int MaxEntries = 1024;
        private const int EvictBatch = 32;
        private const int TotpArcSteps = 30;
        private static RowRenderCache? _current;

        private readonly ThemeVariant _theme;
        private readonly Typeface _nameTypeface;
        private readonly Typeface _secondaryTypeface;
        private readonly Typeface _monoTypeface;

        private readonly Dictionary<(string Text, int WidthBucket), TextLayout> _nameCache = new(256);
        private readonly Queue<(string Text, int WidthBucket)> _nameOrder = new(256);
        private readonly Dictionary<(string Text, int WidthBucket), TextLayout> _secondaryCache = new(256);
        private readonly Queue<(string Text, int WidthBucket)> _secondaryOrder = new(256);
        private readonly Dictionary<string, TextLayout> _monogramCache = new(64);
        private readonly Queue<string> _monogramOrder = new(64);
        private readonly Dictionary<(string Code, bool Expiring), TextLayout> _totpCache = new(32);
        private readonly Queue<(string Code, bool Expiring)> _totpOrder = new(32);
        private readonly StreamGeometry?[] _totpArcs = new StreamGeometry?[TotpArcSteps + 1];

        public IBrush TextBrush { get; }
        public IBrush MutedBrush { get; }
        public IBrush ChevronMutedBrush { get; }
        public IBrush AccentBrush { get; }
        public IBrush AccentSoftBrush { get; }
        public IBrush FieldBrush { get; }
        public IBrush WarnBrush { get; }
        public Pen TotpTrackPen { get; }
        public Pen TotpRingPen { get; }
        public Pen TotpWarnPen { get; }
        public TextLayout PendingLayout { get; }

        private RowRenderCache(Control anchor, ThemeVariant theme)
        {
            _theme = theme;

            var baseFont = ResolveFontFamily(anchor);
            var monoFont = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace");
            _nameTypeface = new Typeface(baseFont, FontStyle.Normal, FontWeight.SemiBold);
            _secondaryTypeface = new Typeface(baseFont, FontStyle.Normal, FontWeight.Normal);
            _monoTypeface = new Typeface(monoFont, FontStyle.Normal, FontWeight.SemiBold);

            TextBrush = ResolveBrush(anchor, "TamaTextBrush", Brushes.White);
            MutedBrush = ResolveBrush(anchor, "TamaMutedBrush", Brushes.Gray);
            AccentBrush = ResolveBrush(anchor, "TamaAccentBrush", Brushes.CornflowerBlue);
            AccentSoftBrush = ResolveBrush(anchor, "TamaAccentSoftBrush", Brushes.SlateBlue);
            FieldBrush = ResolveBrush(anchor, "TamaFieldBrush", Brushes.DimGray);
            WarnBrush = ResolveBrush(anchor, "TamaWarnBrush", Brushes.Gold);
            var borderBrush = ResolveBrush(anchor, "TamaBorderBrush", Brushes.Gray);

            if (MutedBrush is ISolidColorBrush scb)
            {
                var c = scb.Color;
                ChevronMutedBrush = new SolidColorBrush(Color.FromArgb((byte)(c.A * 0.35), c.R, c.G, c.B));
            }
            else
            {
                ChevronMutedBrush = MutedBrush;
            }

            TotpTrackPen = new Pen(borderBrush, 1.8);
            TotpRingPen = new Pen(AccentBrush, 1.8, lineCap: PenLineCap.Round);
            TotpWarnPen = new Pen(WarnBrush, 1.8, lineCap: PenLineCap.Round);

            PendingLayout = new TextLayout(
                "· 待同步",
                _secondaryTypeface,
                11.0,
                WarnBrush,
                textWrapping: TextWrapping.NoWrap,
                maxLines: 1);
        }

        public static RowRenderCache For(Control anchor)
        {
            var theme = anchor.ActualThemeVariant;
            if (_current is not null && ReferenceEquals(_current._theme, theme))
                return _current;

            _current?.DisposeAll();
            _current = new RowRenderCache(anchor, theme);
            return _current;
        }

        public StreamGeometry? GetTotpArc(double progress)
        {
            var step = Math.Clamp((int)Math.Round(progress * TotpArcSteps), 0, TotpArcSteps);
            if (step <= 0) return null;

            var cached = _totpArcs[step];
            if (cached is not null) return cached;

            const double thickness = 1.8;
            const double radius = (TotpRingSize - thickness) * 0.5;
            const double start = -Math.PI * 0.5;
            var p = (double)step / TotpArcSteps;
            var end = start + Math.Min(p, 0.998) * Math.PI * 2.0;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(PointOn(default, radius, start), false);
                ctx.ArcTo(PointOn(default, radius, end), new Size(radius, radius), 0,
                    p > 0.5, SweepDirection.Clockwise);
            }

            _totpArcs[step] = geometry;
            return geometry;
        }

        public TextLayout GetName(string text, double maxWidth)
        {
            var bucket = Math.Max(8, (int)Math.Floor(maxWidth * 0.5) * 2);
            var key = (text, bucket);
            if (_nameCache.TryGetValue(key, out var cached)) return cached;

            if (_nameCache.Count >= MaxEntries) EvictOldest(_nameCache, _nameOrder, EvictBatch);
            var layout = new TextLayout(
                text,
                _nameTypeface,
                14.0,
                TextBrush,
                textWrapping: TextWrapping.NoWrap,
                textTrimming: TextTrimming.CharacterEllipsis,
                maxWidth: bucket,
                maxLines: 1);
            _nameCache[key] = layout;
            _nameOrder.Enqueue(key);
            return layout;
        }

        public TextLayout GetSecondary(string text, double maxWidth)
        {
            var bucket = Math.Max(8, (int)Math.Floor(maxWidth * 0.5) * 2);
            var key = (text, bucket);
            if (_secondaryCache.TryGetValue(key, out var cached)) return cached;

            if (_secondaryCache.Count >= MaxEntries) EvictOldest(_secondaryCache, _secondaryOrder, EvictBatch);
            var layout = new TextLayout(
                text,
                _secondaryTypeface,
                12.0,
                MutedBrush,
                textWrapping: TextWrapping.NoWrap,
                textTrimming: TextTrimming.CharacterEllipsis,
                maxWidth: bucket,
                maxLines: 1);
            _secondaryCache[key] = layout;
            _secondaryOrder.Enqueue(key);
            return layout;
        }

        public TextLayout GetMonogram(string monogram)
        {
            if (_monogramCache.TryGetValue(monogram, out var cached)) return cached;

            if (_monogramCache.Count >= 256) EvictOldest(_monogramCache, _monogramOrder, 16);
            var layout = new TextLayout(
                monogram,
                _nameTypeface,
                14.0,
                AccentBrush,
                textWrapping: TextWrapping.NoWrap,
                maxLines: 1);
            _monogramCache[monogram] = layout;
            _monogramOrder.Enqueue(monogram);
            return layout;
        }

        public TextLayout GetTotpCode(string code, bool expiring)
        {
            var display = string.IsNullOrEmpty(code) ? "000 000" : code;
            var key = (display, expiring);
            if (_totpCache.TryGetValue(key, out var cached)) return cached;

            if (_totpCache.Count >= 128) EvictOldest(_totpCache, _totpOrder, 16);
            var layout = new TextLayout(
                display,
                _monoTypeface,
                12.5,
                expiring ? WarnBrush : TextBrush,
                textWrapping: TextWrapping.NoWrap,
                maxLines: 1);
            _totpCache[key] = layout;
            _totpOrder.Enqueue(key);
            return layout;
        }

        private void DisposeAll()
        {
            PendingLayout.Dispose();
            ClearDict(_nameCache, _nameOrder);
            ClearDict(_secondaryCache, _secondaryOrder);
            ClearDict(_monogramCache, _monogramOrder);
            ClearDict(_totpCache, _totpOrder);
        }

        private static void EvictOldest<TKey>(Dictionary<TKey, TextLayout> dict, Queue<TKey> order, int count)
            where TKey : notnull
        {
            var removed = 0;
            while (removed < count && order.Count > 0)
            {
                var key = order.Dequeue();
                if (dict.Remove(key, out var layout))
                {
                    layout.Dispose();
                    removed++;
                }
            }
        }

        private static void ClearDict<TKey>(Dictionary<TKey, TextLayout> dict, Queue<TKey> order)
            where TKey : notnull
        {
            foreach (var v in dict.Values) v.Dispose();
            dict.Clear();
            order.Clear();
        }

        private static IBrush ResolveBrush(Control anchor, string key, IBrush fallback)
            => anchor.TryFindResource(key, anchor.ActualThemeVariant, out var val) && val is IBrush b ? b : fallback;

        private static FontFamily ResolveFontFamily(Control anchor)
            => anchor.TryFindResource("ContentControlThemeFontFamily", anchor.ActualThemeVariant, out var val) && val is FontFamily ff
                ? ff
                : FontFamily.Default;
    }
}
