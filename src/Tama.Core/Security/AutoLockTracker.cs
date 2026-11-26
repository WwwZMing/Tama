namespace Tama.Core.Security;

/// <summary>
/// 无操作自动锁定计时器（纯逻辑、零 UI 依赖，可注入时钟进行确定性单测）。
///
/// 为什么用 UTC 墙钟而不是单调时钟：笔记本合盖/休眠时单调时钟在部分系统上会暂停，
/// 墙钟则能如实反映“离开电脑的真实时长”；若遇 NTP 校时向回跳，自动把基线钳到当前时间，
/// 避免出现负耗时或计时失效。
/// </summary>
public sealed class AutoLockTracker
{
    public const int DefaultTimeoutMinutes = 5;

    /// <summary>设置页可选档位（分钟）；0 表示关闭无操作自动锁定。</summary>
    public static readonly int[] AllowedPresets = [1, 5, 15, 30, 0];

    private readonly Func<DateTimeOffset> _clock;
    private readonly object _gate = new();
    private DateTimeOffset _lastActivityAt;

    public AutoLockTracker(Func<DateTimeOffset>? clock = null)
    {
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _lastActivityAt = _clock();
    }

    public static int NormalizeTimeoutMinutes(int minutes) =>
        AllowedPresets.Contains(minutes) ? minutes : DefaultTimeoutMinutes;

    public static int ParseTimeoutMinutes(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return DefaultTimeoutMinutes;
        return int.TryParse(raw.Trim(), out var parsed)
            ? NormalizeTimeoutMinutes(parsed)
            : DefaultTimeoutMinutes;
    }

    /// <summary>记录一次用户交互（解锁、点击、按键、滚轮等）。</summary>
    public void RecordActivity()
    {
        lock (_gate)
        {
            _lastActivityAt = _clock();
        }
    }

    /// <summary>距离上次交互是否已达到自动锁定阈值。</summary>
    public bool IsExpired(int timeoutMinutes)
    {
        if (timeoutMinutes <= 0) return false;

        lock (_gate)
        {
            var now = _clock();
            if (now < _lastActivityAt)
            {
                // 系统时钟向回校准：钳平基线，防止剩余时间被拉长
                _lastActivityAt = now;
                return false;
            }

            return now - _lastActivityAt >= TimeSpan.FromMinutes(timeoutMinutes);
        }
    }
}
