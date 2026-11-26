using Tama.Core.Security;
using Xunit;

namespace Tama.Tests;

public class AutoLockTrackerTests
{
    [Fact]
    public void Expires_After_Configured_Minutes_And_Resets_On_Activity()
    {
        var now = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
        var tracker = new AutoLockTracker(() => now);

        now = now.AddMinutes(4).AddSeconds(59);
        Assert.False(tracker.IsExpired(5));

        now = now.AddSeconds(1);
        Assert.True(tracker.IsExpired(5));

        // 记录一次交互后重新计时
        tracker.RecordActivity();
        Assert.False(tracker.IsExpired(5));

        now = now.AddMinutes(5);
        Assert.True(tracker.IsExpired(5));
    }

    [Fact]
    public void Never_Expires_When_Timeout_Is_Zero_Or_Negative()
    {
        var now = new DateTimeOffset(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
        var tracker = new AutoLockTracker(() => now);

        now = now.AddHours(24);
        Assert.False(tracker.IsExpired(0));
        Assert.False(tracker.IsExpired(-5));
    }

    [Fact]
    public void Clock_Rollback_Clamps_Baseline_Instead_Of_Stalling()
    {
        var now = new DateTimeOffset(2026, 11, 27, 1, 0, 0, TimeSpan.Zero);
        var tracker = new AutoLockTracker(() => now);

        // 模拟 NTP 校时把系统时钟回拨 10 分钟
        now = now.AddMinutes(-10);
        Assert.False(tracker.IsExpired(5));

        // 回拨后只需再过 5 分钟就会正常过期（而不是等 15 分钟）
        now = now.AddMinutes(5);
        Assert.True(tracker.IsExpired(5));
    }

    [Theory]
    [InlineData(null, 5)]
    [InlineData("", 5)]
    [InlineData("invalid", 5)]
    [InlineData("7", 5)]
    [InlineData("1", 1)]
    [InlineData("5", 5)]
    [InlineData("15", 15)]
    [InlineData("30", 30)]
    [InlineData("0", 0)]
    [InlineData(" 15 \r\n", 15)]
    public void ParseTimeoutMinutes_Validates_Presets(string? raw, int expected)
        => Assert.Equal(expected, AutoLockTracker.ParseTimeoutMinutes(raw));
}
