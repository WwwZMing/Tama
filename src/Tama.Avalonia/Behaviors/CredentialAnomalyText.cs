using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Tama.Core;

namespace Tama.Avalonia.Behaviors;

/// <summary>
/// 将 <see cref="CredentialTextHelper.AnalyzeRuns"/> 的异常字符规则渲染到 Avalonia <see cref="TextBlock.Inlines"/>：
/// - 首尾空白以琥珀色底纹 +「·」显形；
/// - 全角 ASCII / 中文标点以红色底纹 + 红色加粗显形；
/// - 无异常时直接显示纯文本，零视觉干扰。
/// </summary>
public static class CredentialAnomalyText
{
    public static readonly AttachedProperty<string?> TextProperty =
        AvaloniaProperty.RegisterAttached<TextBlock, string?>(
            "Text", typeof(CredentialAnomalyText));

    public static string? GetText(TextBlock element) => element.GetValue(TextProperty);
    public static void SetText(TextBlock element, string? value) => element.SetValue(TextProperty, value);

    static CredentialAnomalyText()
    {
        TextProperty.Changed.AddClassHandler<TextBlock>((tb, _) =>
        {
            tb.ActualThemeVariantChanged -= OnThemeChanged;
            tb.ActualThemeVariantChanged += OnThemeChanged;
            Render(tb);
        });
    }

    private static void OnThemeChanged(object? sender, EventArgs e)
    {
        if (sender is TextBlock tb)
            Render(tb);
    }

    private static void Render(TextBlock tb)
    {
        var text = GetText(tb) ?? "";
        var inlines = tb.Inlines;
        if (inlines is null)
        {
            tb.Text = text;
            return;
        }

        inlines.Clear();
        if (string.IsNullOrEmpty(text))
            return;

        var runs = CredentialTextHelper.AnalyzeRuns(text);
        if (runs.Count == 1 && runs[0].Kind == CredentialRunKind.Normal)
        {
            inlines.Add(new Run(runs[0].Text));
            return;
        }

        var warnFg = FindBrush(tb, "TamaWarnBrush");
        var warnBg = FindBrush(tb, "TamaWarnSoftBrush");
        var dangerFg = FindBrush(tb, "TamaDangerBrush");
        var dangerBg = FindBrush(tb, "TamaDangerSoftBrush");

        foreach (var part in runs)
        {
            var run = new Run(part.Text);
            switch (part.Kind)
            {
                case CredentialRunKind.BoundaryWhitespace:
                    if (warnFg is not null) run.Foreground = warnFg;
                    if (warnBg is not null) run.Background = warnBg;
                    run.FontWeight = FontWeight.Bold;
                    break;
                case CredentialRunKind.FullWidth:
                    if (dangerFg is not null) run.Foreground = dangerFg;
                    if (dangerBg is not null) run.Background = dangerBg;
                    run.FontWeight = FontWeight.Bold;
                    break;
            }
            inlines.Add(run);
        }
    }

    private static IBrush? FindBrush(TextBlock tb, string key)
    {
        if (tb.TryFindResource(key, tb.ActualThemeVariant, out var value) && value is IBrush brush)
            return brush;
        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, tb.ActualThemeVariant, out var appVal) &&
            appVal is IBrush appBrush)
            return appBrush;
        return null;
    }
}
