using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace Tama.Avalonia.Converters;

/// <summary>
/// 保险库列表内边距：窄屏（手机）底部留出浮动 Tab 条占位，宽屏仅留轻量收尾边距。
/// </summary>
public sealed class CompactListPaddingConverter : IValueConverter
{
    /// <summary>底部浮动 Tab 条占位（64 高 + 上下 margin/padding ≈ 92）。</summary>
    public double BottomInset { get; set; } = 92;

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
        => new Thickness(0, 2, 0, value is true ? BottomInset : 8);

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
