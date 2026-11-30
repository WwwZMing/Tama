using System.Diagnostics;
using System.Runtime;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Tama.Avalonia.Behaviors;

/// <summary>
/// 移动端 120Hz VSync 同步触控惯性滚动。
///
/// 为什么需要它（2026-11-28 Redmi 120Hz 真机 SurfaceFlinger 实测 + Avalonia 12.1.6 IL 核对）：
///   Avalonia 12 内置的 <c>ScrollGestureRecognizer.OnAnimationRequested</c> 在回调里额外套了一层
///   <c>Dispatcher.UIThread.InvokeAsync</c> 且用 <c>Stopwatch.Elapsed</c> 算步长，导致 120Hz 屏上
///   松手后的惯性阶段在 8.3ms / 16.7ms / 24.9ms 之间剧烈跳变（肉眼观感为“画面发抖”），
///   而手指按着拖动的同步阶段则是完美的连续 8.3ms（120.0 FPS）。
///
/// 解法：仅在触控手势（Android / Touch）下关闭内置惯性，由本行为捕获拖动末尾的速度采样，
/// 并直接在 <see cref="TopLevel.RequestAnimationFrame"/> 回调中**同步**按 VSync 单调时间戳推进
/// <see cref="ScrollViewer.Offset"/>（零 <c>InvokeAsync</c> 额外帧跳变，零热分配）。
/// </summary>
public static class SmoothTouchScroll
{
    /// <summary>
    /// 平台提供的当前屏幕刷新率（Hz），用于将惯性步长相位锁定到硬件 VSync 周期，
    /// 避免 UI 线程 ±2~4ms 调度抖动被放大成逐帧位移锯齿抖动。
    /// </summary>
    public static Func<double>? DisplayRefreshRateProvider { get; set; }

    public static readonly AttachedProperty<bool> IsEnabledProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>("IsEnabled", typeof(SmoothTouchScroll));

    private static readonly AttachedProperty<Controller?> ControllerProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, Controller?>("Controller", typeof(SmoothTouchScroll));

    static SmoothTouchScroll()
    {
        IsEnabledProperty.Changed.AddClassHandler<ScrollViewer>(OnIsEnabledChanged);
    }

    public static bool GetIsEnabled(ScrollViewer target) => target.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(ScrollViewer target, bool value) => target.SetValue(IsEnabledProperty, value);

    /// <summary>
    /// 本次按下是否刚刚刹停了高速惯性滑动：若为 true，行头抬手时应仅当作“按停”，绝不误触展开。
    /// </summary>
    public static bool WasBrakingPress(Visual source)
    {
        var sv = source.FindAncestorOfType<ScrollViewer>();
        return sv?.GetValue(ControllerProperty)?.BrakedFlingOnLastPress == true;
    }

    private static void OnIsEnabledChanged(ScrollViewer sv, AvaloniaPropertyChangedEventArgs e)
    {
        var enabled = e.NewValue is true && OperatingSystem.IsAndroid();
        var existing = sv.GetValue(ControllerProperty);

        if (enabled)
        {
            if (existing is not null) return;
            var controller = new Controller(sv);
            sv.SetValue(ControllerProperty, controller);
        }
        else if (existing is not null)
        {
            existing.Detach();
            sv.SetValue(ControllerProperty, null);
        }
    }

    private sealed class Controller
    {
        // 非线性阻尼（低速高阻精准停靠 + 高速低阻顺畅溜车）+ 同向连甩惯性叠加：
        // 轻滑走 2~4 行指哪停哪；连续同向甩滑像原生 iOS / Android OverScroller 一样顺滑飙到底部。
        private const double LowSpeedFriction = 3.4;       // <= 1200 DIP/s：紧致克制，短滑不飘
        private const double HighSpeedFriction = 1.65;     // >= 3500 DIP/s：高速长距离轻松溜车
        private const double MinStartVelocity = 120.0;     // DIP/s，轻拖松手直接停稳，不乱窜
        // 40 DIP/s @ 120Hz 在 3.25x 屏上约 1.08 物理像素/帧：高于亚像素抖动区，避免临停前 0px/1px 交替微抖
        private const double StopVelocity = 40.0;          // DIP/s，低于此值平滑刹停
        private const double MaxSingleVelocity = 5200.0;   // 单次甩滑初速上限
        private const double MaxStackedVelocity = 8500.0;  // 连续同向甩滑叠加后的速度上限
        private const double MomentumStackWindowSec = 0.32;// 320ms 内同向补甩触发惯性叠加
        private const double MomentumStackCarry = 0.65;    // 叠加保留的残留速度比例
        private const double BrakingTapThreshold = 150.0;  // DIP/s，按停超过此速度的惯性时不误触点击展开
        private const double SampleWindowSec = 0.100;      // 100ms 尾段触控采样窗口
        private const double MinWindowSec = 0.012;         // 至少 12ms 窗口（放行 120Hz 2 帧快甩 16.6ms，挡掉 4~6ms 合帧尖峰）
        private const double MinDragDistance = 12.0;       // DIP，小于此位移视为轻触不甩滑
        private const double StaleLiftSec = 0.065;         // 停顿超过 65ms 再抬手视为停住，不惯性滑出
        private const int BufferSize = 24;

        private readonly ScrollViewer _sv;
        private readonly long[] _sampleTicks = new long[BufferSize];
        private readonly double[] _sampleScrollY = new double[BufferSize];
        private int _sampleHead;
        private int _sampleCount;
        private double _cumulativeScrollY;
        private long _lastGestureTick;

        private bool _touchTracking;
        private bool _flingActive;
        private bool _noGcActive;
        private DispatcherTimer? _idleReclaimTimer;
        private double _velocityY;
        private double _residualVelocityY;
        private long _residualTick;
        private double _vsyncPeriodSec = 1.0 / 60.0;
        private double _virtualTimeSec;
        private bool _hasVirtualTime;
        private TopLevel? _topLevel;

        public bool BrakedFlingOnLastPress { get; private set; }

        public Controller(ScrollViewer sv)
        {
            _sv = sv;
            ScrollViewer.SetIsScrollInertiaEnabled(_sv, false);

            _sv.AddHandler(InputElement.PointerPressedEvent, OnPointerPressedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
            // 注意：Avalonia 的 ScrollGestureRecognizer 超过拖动阈值后会 Capture 指针，
            // 之后的 PointerMoved 不再路由到 ScrollViewer，必须监听 ScrollGestureEvent 才能收到完整拖动速度！
            _sv.AddHandler(InputElement.ScrollGestureEvent, OnScrollGesture, RoutingStrategies.Bubble, handledEventsToo: true);
            _sv.AddHandler(InputElement.ScrollGestureEndedEvent, OnScrollGestureEnded, RoutingStrategies.Bubble, handledEventsToo: true);
            _sv.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleasedTunnel, RoutingStrategies.Tunnel, handledEventsToo: true);
            _sv.DetachedFromVisualTree += OnDetached;
        }

        public void Detach()
        {
            CancelIdleReclaim();
            StopFling(scheduleIdleReclaim: false);
            _sv.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressedTunnel);
            _sv.RemoveHandler(InputElement.ScrollGestureEvent, OnScrollGesture);
            _sv.RemoveHandler(InputElement.ScrollGestureEndedEvent, OnScrollGestureEnded);
            _sv.RemoveHandler(InputElement.PointerReleasedEvent, OnPointerReleasedTunnel);
            _sv.DetachedFromVisualTree -= OnDetached;
        }

        private void OnDetached(object? sender, VisualTreeAttachmentEventArgs e)
        {
            _touchTracking = false;
            CancelIdleReclaim();
            StopFling(scheduleIdleReclaim: false);
            _topLevel = null;
        }

        private void OnPointerPressedTunnel(object? sender, PointerPressedEventArgs e)
        {
            // 手指按下立刻刹停惯性（完全可中断），记住刹停前的残留速度供同向连甩叠加与防误触点击判断
            var wasFastFling = _flingActive && Math.Abs(_velocityY) >= BrakingTapThreshold;
            BrakedFlingOnLastPress = wasFastFling;
            if (_flingActive)
            {
                _residualVelocityY = _velocityY;
                _residualTick = Stopwatch.GetTimestamp();
            }
            else
            {
                _residualVelocityY = 0;
                _residualTick = 0;
            }

            CancelIdleReclaim();
            StopFling(scheduleIdleReclaim: false);
            _sampleCount = 0;
            _sampleHead = 0;
            _cumulativeScrollY = 0;
            _lastGestureTick = 0;

            _touchTracking = e.Pointer.Type == PointerType.Touch;
        }

        private void OnScrollGesture(object? sender, ScrollGestureEventArgs e)
        {
            if (!_touchTracking || _flingActive) return;

            var dy = e.Delta.Y;
            if (Math.Abs(dy) < 0.01) return;

            var now = Stopwatch.GetTimestamp();
            // 首条 ScrollGesture 已经越过触控阈值：先记一个基准点 0，避免把阈值前静止时间算进来
            if (_sampleCount == 0)
            {
                _sampleTicks[0] = now;
                _sampleScrollY[0] = 0;
                _sampleHead = 1;
                _sampleCount = 1;
            }

            _cumulativeScrollY += dy;
            _lastGestureTick = now;
            RecordScrollSample(now, _cumulativeScrollY);
        }

        private void OnScrollGestureEnded(object? sender, ScrollGestureEndedEventArgs e)
        {
            if (!_touchTracking) return;
            _touchTracking = false;
            TryStartFling();
        }

        private void OnPointerReleasedTunnel(object? sender, PointerReleasedEventArgs e)
        {
            if (!_touchTracking || e.Pointer.Type != PointerType.Touch) return;
            _touchTracking = false;
            TryStartFling();
        }

        private void RecordScrollSample(long tick, double scrollY)
        {
            // 同 1ms 内合帧到达的采样覆盖最新位移，避免 dt 接近 0 放大速度尖峰
            if (_sampleCount > 0)
            {
                var lastIdx = (_sampleHead - 1 + BufferSize) % BufferSize;
                var dtSec = (tick - _sampleTicks[lastIdx]) / (double)Stopwatch.Frequency;
                if (dtSec < 0.001)
                {
                    _sampleScrollY[lastIdx] = scrollY;
                    return;
                }
            }

            _sampleTicks[_sampleHead] = tick;
            _sampleScrollY[_sampleHead] = scrollY;
            _sampleHead = (_sampleHead + 1) % BufferSize;
            if (_sampleCount < BufferSize) _sampleCount++;
        }

        private void TryStartFling()
        {
            if (_sampleCount < 2 || _lastGestureTick == 0) return;

            // 手指停住一会儿才抬起 → 不应继续滑
            var now = Stopwatch.GetTimestamp();
            var sinceLastSec = (now - _lastGestureTick) / (double)Stopwatch.Frequency;
            if (sinceLastSec > StaleLiftSec) return;

            var newestIdx = (_sampleHead - 1 + BufferSize) % BufferSize;
            var newestTick = _sampleTicks[newestIdx];
            var newestY = _sampleScrollY[newestIdx];

            // 在最近 SampleWindowSec 内找最早的同向采样点
            var oldestTick = newestTick;
            var oldestY = newestY;
            var midTick = newestTick;
            var midY = newestY;
            var lastDir = 0;

            for (var i = 1; i < _sampleCount; i++)
            {
                var idx = (_sampleHead - 1 - i + BufferSize * 2) % BufferSize;
                var tick = _sampleTicks[idx];
                var ageSec = (newestTick - tick) / (double)Stopwatch.Frequency;
                if (ageSec > SampleWindowSec) break;

                var prevIdx = (_sampleHead - i + BufferSize * 2) % BufferSize;
                var stepDy = _sampleScrollY[prevIdx] - _sampleScrollY[idx];
                var stepDir = stepDy > 0.1 ? 1 : stepDy < -0.1 ? -1 : 0;
                if (lastDir != 0 && stepDir != 0 && stepDir != lastDir) break;
                if (stepDir != 0) lastDir = stepDir;

                oldestTick = tick;
                oldestY = _sampleScrollY[idx];
                if (ageSec <= 0.045)
                {
                    midTick = tick;
                    midY = _sampleScrollY[idx];
                }
            }

            var totalDt = (newestTick - oldestTick) / (double)Stopwatch.Frequency;
            var totalDrag = Math.Abs(newestY - oldestY);
            if (totalDt < MinWindowSec || totalDrag < MinDragDistance) return;

            var avgVelocity = (newestY - oldestY) / totalDt;

            // 混合尾段 45ms 与整窗 100ms 速度，既跟手又杜绝单帧合帧毛刺
            var velocity = avgVelocity;
            var midDt = (newestTick - midTick) / (double)Stopwatch.Frequency;
            if (midDt >= MinWindowSec)
            {
                var recentVelocity = (newestY - midY) / midDt;
                var maxAllowed = Math.Abs(avgVelocity) * 1.35;
                recentVelocity = Math.Clamp(recentVelocity, -maxAllowed, maxAllowed);
                velocity = recentVelocity * 0.55 + avgVelocity * 0.45;
            }

            velocity = Math.Clamp(velocity, -MaxSingleVelocity, MaxSingleVelocity);
            if (Math.Abs(velocity) < MinStartVelocity) return;

            // 同向连甩惯性叠加：上次高速溜车刚被按住并在 320ms 内同向补甩，把残留速度叠加上去
            if (_residualTick != 0 && Math.Sign(velocity) == Math.Sign(_residualVelocityY))
            {
                var sinceBrakeSec = (Stopwatch.GetTimestamp() - _residualTick) / (double)Stopwatch.Frequency;
                if (sinceBrakeSec <= MomentumStackWindowSec)
                {
                    velocity = Math.Clamp(
                        velocity + _residualVelocityY * MomentumStackCarry,
                        -MaxStackedVelocity,
                        MaxStackedVelocity);
                }
            }
            _residualVelocityY = 0;
            _residualTick = 0;

            _topLevel = TopLevel.GetTopLevel(_sv);
            if (_topLevel is null) return;

            var hz = DisplayRefreshRateProvider?.Invoke() ?? 60.0;
            if (hz is < 30.0 or > 240.0) hz = 60.0;
            _vsyncPeriodSec = 1.0 / hz;

            _velocityY = velocity;
            _flingActive = true;
            _hasVirtualTime = false;
            EnterNoGcRegion();
            _topLevel.RequestAnimationFrame(OnAnimationFrame);
        }

        private void OnAnimationFrame(TimeSpan frameTime)
        {
            if (!_flingActive) return;

            var topLevel = _topLevel;
            if (topLevel is null || !_sv.IsAttachedToVisualTree())
            {
                StopFling();
                return;
            }

            // 相位锁定到硬件 VSync 周期：
            // Avalonia 的 RequestAnimationFrame 传入的是 UI 线程回调时刻而非硬件 VSync 时刻，
            // 直接相减会因 ±2~4ms 调度波动导致相邻帧 dt 在 5ms / 12ms 间锯齿振荡，肉眼表现为“画面发抖”。
            // 这里按虚拟 VSync 时间轴量化为整数个周期（通常稳定为 1 × vsyncPeriod），真正丢帧才跳 2 格。
            var rawNowSec = frameTime.TotalSeconds;
            double dt;
            if (!_hasVirtualTime)
            {
                _hasVirtualTime = true;
                _virtualTimeSec = rawNowSec;
                dt = _vsyncPeriodSec;
            }
            else
            {
                var ahead = rawNowSec - _virtualTimeSec;
                // 仅在同 VSync 异常重入时跳过，避免正常调度抖动把真实帧吞掉
                if (ahead < _vsyncPeriodSec * 0.15)
                {
                    topLevel.RequestAnimationFrame(OnAnimationFrame);
                    return;
                }

                // 宽迟滞死区：RequestAnimationFrame 每个硬件 VSync 只触发一次，
                // UI 线程 ±5~6ms 回调抖动不应被误判成 2 格（否则先 2x 跳变、下一帧又被跳过形成瞬间卡顿）。
                // 只有确实错过了整整一个 VSync（ahead >= 1.85 × period）才补多格。
                var slots = ahead < _vsyncPeriodSec * 1.85
                    ? 1
                    : Math.Clamp((int)Math.Floor(ahead / _vsyncPeriodSec + 0.15), 2, 4);
                _virtualTimeSec += slots * _vsyncPeriodSec;

                // 缓慢校正极微小的刷新率漂移（如 119.0Hz vs 120.0Hz），同时滤除高频调度抖动
                var phaseError = rawNowSec - _virtualTimeSec;
                if (Math.Abs(phaseError) > _vsyncPeriodSec * 1.5)
                    _virtualTimeSec = rawNowSec;
                else
                    _virtualTimeSec += phaseError * 0.05;

                dt = slots * _vsyncPeriodSec;
            }

            // 非线性阻尼：低速更稳（3.4），高速更轻盈（1.65），兼顾短滑精准与长甩丝滑
            var speed = Math.Abs(_velocityY);
            var speedT = Math.Clamp((speed - 1200.0) / 2300.0, 0.0, 1.0);
            var friction = LowSpeedFriction - (LowSpeedFriction - HighSpeedFriction) * speedT;

            var decay = Math.Exp(-friction * dt);
            var dy = _velocityY * (1.0 - decay) / friction;
            _velocityY *= decay;

            var maxY = Math.Max(0.0, _sv.Extent.Height - _sv.Viewport.Height);
            var current = _sv.Offset;
            var nextY = Math.Clamp(current.Y + dy, 0.0, maxY);

            if (Math.Abs(nextY - current.Y) > 0.01)
                _sv.Offset = new Vector(current.X, nextY);

            var hitBoundary = (nextY <= 0.0 && _velocityY < 0) || (nextY >= maxY && _velocityY > 0);
            if (hitBoundary || Math.Abs(_velocityY) < StopVelocity)
            {
                StopFling();
                return;
            }

            topLevel.RequestAnimationFrame(OnAnimationFrame);
        }

        private void StopFling(bool scheduleIdleReclaim = true)
        {
            var wasNoGc = _noGcActive;
            _flingActive = false;
            _velocityY = 0;
            _hasVirtualTime = false;
            ExitNoGcRegion();
            if (wasNoGc && scheduleIdleReclaim)
                ScheduleIdleReclaim();
        }

        /// <summary>
        /// .NET 11 Android (CoreCLR) 真机内核 atrace 实锤：
        ///   Android 上每次 Gen0/Gen1 GC 都会同步拉起 GC Bridge（ART Explicit concurrent copying GC），
        ///   在真机上造成 15~45ms STW 掉帧；且 GCLatencyMode.LowLatency 会反而缩小 Gen0 预算让 GC Bridge 更频繁。
        ///   因此参考 .NET Android 官方 StartupNoGCRegion 思路：惯性滑动期间（最长约 2 秒）申请一段
        ///   NoGCRegion 内存预算（disallowFullBlockingGC=true 保证入口零阻塞），期间完全禁止 GC 与 GC Bridge；
        ///   列表完全停稳后退出 NoGCRegion，并在静止 450ms 后静默整理一次 Gen0 为下一次甩滑留出干净预算。
        /// </summary>
        private void EnterNoGcRegion()
        {
            if (_noGcActive) return;
            CancelIdleReclaim();

            ReadOnlySpan<long> budgets = [32L * 1024 * 1024, 16L * 1024 * 1024, 8L * 1024 * 1024];
            foreach (var bytes in budgets)
            {
                try
                {
                    if (GC.TryStartNoGCRegion(bytes, disallowFullBlockingGC: true))
                    {
                        _noGcActive = true;
                        return;
                    }
                }
                catch
                {
                    // 当前段上限小于 bytes 或已处于 NoGCRegion：尝试更小预算或静默跳过
                }
            }
        }

        private void ExitNoGcRegion()
        {
            if (!_noGcActive) return;
            _noGcActive = false;
            try
            {
                if (GCSettings.LatencyMode == GCLatencyMode.NoGCRegion)
                    GC.EndNoGCRegion();
            }
            catch
            {
                // 若预算耗尽 CoreCLR 已自动退出 NoGCRegion，忽略 InvalidOperationException
            }
        }

        private void ScheduleIdleReclaim()
        {
            _idleReclaimTimer ??= CreateIdleReclaimTimer();
            _idleReclaimTimer.Stop();
            _idleReclaimTimer.Start();
        }

        private void CancelIdleReclaim()
        {
            _idleReclaimTimer?.Stop();
        }

        private DispatcherTimer CreateIdleReclaimTimer()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(450) };
            timer.Tick += (_, _) =>
            {
                timer.Stop();
                if (_flingActive || _touchTracking || _noGcActive) return;
                // 画面已完全静止 450ms，静默整理一次短命对象，确保下一次长甩滑拥有完整 NoGCRegion 预算
                GC.Collect(0, GCCollectionMode.Optimized, blocking: false);
            };
            return timer;
        }
    }
}
