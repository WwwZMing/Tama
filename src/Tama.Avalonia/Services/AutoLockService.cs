using Avalonia.Threading;
using Tama.Core.Security;

namespace Tama.Avalonia.Services;

/// <summary>
/// 自动锁定协调器：连接无操作计时器（<see cref="AutoLockTracker"/>）、UI 轮询与平台系统事件
/// （Windows 锁屏/休眠、Android 息屏/后台超时）。
/// </summary>
public sealed class AutoLockService : IDisposable
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private const long PointerMoveThrottleMs = 1_000;

    private readonly AutoLockTracker _tracker = new();
    private DispatcherTimer? _timer;
    private Action<string>? _lockCallback;
    private bool _unlocked;
    private bool _backgrounded;
    private long _lastPointerTickMs;

    /// <summary>由壳在构造时绑定“执行锁定并给出原因提示”的回调。</summary>
    public void AttachLockCallback(Action<string> lockWithReason)
    {
        _lockCallback = lockWithReason;
    }

    public void OnUnlocked()
    {
        _unlocked = true;
        _tracker.RecordActivity();
        EnsureTimerRunning();
    }

    public void OnLocked()
    {
        _unlocked = false;
        StopTimer();
    }

    /// <summary>记录一次用户交互（点击、按键、输入、滚轮）。</summary>
    public void RecordActivity()
    {
        if (!_unlocked) return;
        _tracker.RecordActivity();
    }

    /// <summary>鼠标移动频率很高，按 1 秒节流后再刷新计时器，避免每帧拿锁。</summary>
    public void RecordPointerMove()
    {
        if (!_unlocked) return;
        var nowMs = Environment.TickCount64;
        if (nowMs - Volatile.Read(ref _lastPointerTickMs) < PointerMoveThrottleMs) return;
        Volatile.Write(ref _lastPointerTickMs, nowMs);
        _tracker.RecordActivity();
    }

    /// <summary>用户在设置里调低超时档位时刷新基线，避免刚点完“1 分钟”就被立刻锁出去。</summary>
    public void OnPreferenceChanged()
    {
        if (!_unlocked) return;
        _tracker.RecordActivity();
    }

    /// <summary>
    /// 系统锁屏 / 休眠 / 手机息屏触发。
    /// 若当前已在 UI 线程（例如 Win32 WndProc 收到 PBT_APMSUSPEND），同步执行锁定，
    /// 确保在系统真正挂起写休眠文件之前把根密钥与连接池清干净。
    /// </summary>
    public void TriggerSystemLock(string reason)
    {
        if (!_unlocked || !UiPrefs.LockOnSystemLock) return;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TAMA_UI_SNAPSHOT"))) return;

        InvokeLock(reason);
    }

    /// <summary>应用退到后台：停掉 5 秒 UI 轮询定时器省电；保留最近活动时间戳，回前台时立刻复核。</summary>
    public void OnBackgrounded()
    {
        _backgrounded = true;
        StopTimer();
    }

    /// <summary>从后台切回前景或窗口重新激活时立刻复核一次，未超时则恢复前台定时检查。</summary>
    public void EvaluateNow()
    {
        _backgrounded = false;
        if (!_unlocked) return;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TAMA_UI_SNAPSHOT"))) return;

        if (_tracker.IsExpired(UiPrefs.AutoLockMinutes))
        {
            InvokeLock("长时间未操作，已自动锁定");
            return;
        }

        EnsureTimerRunning();
    }

    private void EnsureTimerRunning()
    {
        if (_backgrounded) return;
        if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("TAMA_UI_SNAPSHOT"))) return;

        void StartOnUi()
        {
            if (!_unlocked || _timer is not null) return;
            var timer = new DispatcherTimer { Interval = PollInterval };
            timer.Tick += (_, _) => EvaluateNow();
            timer.Start();
            _timer = timer;
        }

        if (Dispatcher.UIThread.CheckAccess()) StartOnUi();
        else Dispatcher.UIThread.Post(StartOnUi);
    }

    private void StopTimer()
    {
        void StopOnUi()
        {
            _timer?.Stop();
            _timer = null;
        }

        if (Dispatcher.UIThread.CheckAccess()) StopOnUi();
        else Dispatcher.UIThread.Post(StopOnUi);
    }

    private void InvokeLock(string reason)
    {
        var callback = _lockCallback;
        if (callback is null) return;

        if (Dispatcher.UIThread.CheckAccess())
            callback(reason);
        else
            Dispatcher.UIThread.Post(() => callback(reason));
    }

    public void Dispose() => StopTimer();
}
