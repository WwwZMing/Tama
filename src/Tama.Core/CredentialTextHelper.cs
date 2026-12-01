using System.Text;

namespace Tama.Core;

/// <summary>凭据文本片段的视觉语义，供桌面与移动端统一高亮。</summary>
public enum CredentialRunKind
{
    Normal = 0,
    BoundaryWhitespace = 1,
    FullWidth = 2,
}

/// <summary>按异常类型切分后的文本片段（字符长度严格 1:1 对应原文）。</summary>
public readonly record struct CredentialTextRun(string Text, CredentialRunKind Kind);

/// <summary>
/// 跨平台共享的凭据文本异常检测与一键修复规则：
/// - 检测首尾空白字符（复制粘贴多带空格导致的登录失败）；
/// - 检测全角 ASCII（\uFF01~\uFF5E）及常见中文标点 / 全角空格（\u3000），并支持一键转半角。
/// </summary>
public static class CredentialTextHelper
{
    public static bool IsFullWidthOrCjkPunct(char ch) =>
        (ch >= '\uFF01' && ch <= '\uFF5E') || TryMapCjkPunctToAscii(ch, out _);

    public static bool HasFullWidthChars(string? value)
    {
        if (string.IsNullOrEmpty(value)) return false;
        foreach (var ch in value)
        {
            if (IsFullWidthOrCjkPunct(ch)) return true;
        }
        return false;
    }

    public static bool HasBoundaryWhitespace(string? value) =>
        !string.IsNullOrEmpty(value) && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]));

    public static bool HasAnyAnomaly(string? value) =>
        HasBoundaryWhitespace(value) || HasFullWidthChars(value);

    public static string TrimBoundaryWhitespace(string? value) =>
        string.IsNullOrEmpty(value) ? "" : value.Trim();

    public static string ConvertFullWidthToHalfWidth(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            if (ch >= '\uFF01' && ch <= '\uFF5E')
                sb.Append((char)(ch - 0xFEE0));
            else if (TryMapCjkPunctToAscii(ch, out var mapped))
                sb.Append(mapped);
            else
                sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>
    /// 把凭据原文拆分成带语义的连续片段（用于 UI 着色显形）：
    /// - 首尾空白替换为可见中点「·」并标为 <see cref="CredentialRunKind.BoundaryWhitespace"/>；
    /// - 全角字符 / 中文标点标为 <see cref="CredentialRunKind.FullWidth"/>（全角空格 \u3000 显示为「·」）；
    /// - 无异常时返回单段原文，不产生额外开销。
    /// </summary>
    public static IReadOnlyList<CredentialTextRun> AnalyzeRuns(string? raw)
    {
        if (string.IsNullOrEmpty(raw))
            return Array.Empty<CredentialTextRun>();

        var lead = 0;
        while (lead < raw.Length && char.IsWhiteSpace(raw[lead])) lead++;
        var trail = raw.Length;
        while (trail > lead && char.IsWhiteSpace(raw[trail - 1])) trail--;

        var hasWs = lead > 0 || trail < raw.Length;
        var hasFw = HasFullWidthChars(raw);
        if (!hasWs && !hasFw)
            return [new CredentialTextRun(raw, CredentialRunKind.Normal)];

        var runs = new List<CredentialTextRun>();
        var buf = new StringBuilder(raw.Length);
        CredentialRunKind? currentKind = null;

        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            var isBoundaryWs = i < lead || i >= trail;
            CredentialRunKind kind;
            char displayChar;

            if (IsFullWidthOrCjkPunct(ch))
            {
                kind = CredentialRunKind.FullWidth;
                displayChar = ch == '\u3000' ? '·' : ch;
            }
            else if (isBoundaryWs)
            {
                kind = CredentialRunKind.BoundaryWhitespace;
                displayChar = '·';
            }
            else
            {
                kind = CredentialRunKind.Normal;
                displayChar = ch;
            }

            if (currentKind.HasValue && currentKind.Value != kind && buf.Length > 0)
            {
                runs.Add(new CredentialTextRun(buf.ToString(), currentKind.Value));
                buf.Clear();
            }

            currentKind = kind;
            buf.Append(displayChar);
        }

        if (currentKind.HasValue && buf.Length > 0)
            runs.Add(new CredentialTextRun(buf.ToString(), currentKind.Value));

        return runs;
    }

    private static bool TryMapCjkPunctToAscii(char ch, out char ascii)
    {
        ascii = ch switch
        {
            '。' => '.',
            '，' => ',',
            '、' => ',',
            '；' => ';',
            '：' => ':',
            '？' => '?',
            '！' => '!',
            '“' => '"',
            '”' => '"',
            '‘' => '\'',
            '’' => '\'',
            '（' => '(',
            '）' => ')',
            '【' => '[',
            '】' => ']',
            '《' => '<',
            '》' => '>',
            '￥' => '$',
            '\u3000' => ' ',
            _ => '\0',
        };
        return ascii != '\0';
    }
}
