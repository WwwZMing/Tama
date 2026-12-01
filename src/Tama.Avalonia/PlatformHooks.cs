using Avalonia.Controls;

namespace Tama.Avalonia;

/// <summary>
/// 平台钩子：共享 UI 层不该引用任何 Win32 / Android API，但有些"窗口外壳 / 系统会话"的事只有平台头能做
/// （比如给系统标题栏上色、监听 Windows 锁屏与休眠）。平台头在启动时塞一个实现进来，共享层只负责在正确的时机调用。
///
/// 没塞实现（测试宿主）= 什么都不做，不是错误。
/// </summary>
public static class PlatformHooks
{
    /// <summary>
    /// 给窗口外壳套上主题色（Windows：DWM 标题栏/边框着色；其他平台：通常为空实现）。
    /// 窗口打开后调一次，之后每次主题切换再调一次。
    /// </summary>
    public static Action<TopLevel>? ApplyWindowChrome { get; set; }

    /// <summary>
    /// 挂载平台级锁屏 / 休眠监听器（Windows：WTSRegisterSessionNotification + WM_POWERBROADCAST）。
    /// 窗口打开后调一次；回调参数是面向用户的锁定原因文案。
    /// </summary>
    public static Action<TopLevel, Action<string>>? AttachSystemLockMonitor { get; set; }

    /// <summary>由共享层在启动时登记：收到移动端/平台级锁屏广播时触发自动锁定。</summary>
    public static Action<string>? SystemLockRequested { get; set; }

    /// <summary>由共享层在启动时登记：应用从后台切回前景时立即复核无操作超时并恢复前台轮询。</summary>
    public static Action? AppResumed { get; set; }

    /// <summary>由共享层在启动时登记：应用退入后台时暂停前台定时器与 5 秒同步轮询（零后台唤醒低功耗）。</summary>
    public static Action? AppBackgrounded { get; set; }

    /// <summary>
    /// 平台级敏感剪贴板写入（Windows：附带排除剪贴板历史 Win+V 与云同步的格式标记）。
    /// 返回 true 表示已完成写入；返回 false 或未注册时由共享层回退到 Avalonia 剪贴板。
    /// </summary>
    public static Func<string, bool>? CopySensitiveToClipboard { get; set; }

    /// <summary>捕获当前屏幕（含多显示器）用于本地二维码识别。</summary>
    public static Func<QrCapturedFrame?>? CaptureScreenForQr { get; set; }

    /// <summary>读取系统剪贴板中的截图（PNG 或 DIB 位图）用于本地二维码识别。</summary>
    public static Func<QrClipboardImage?>? ReadClipboardImageForQr { get; set; }

    /// <summary>
    /// 使用系统摄像头实时扫码：持续把 BGRA32 预览帧回调给 UI，识别到二维码后立即返回文本；
    /// 无摄像头或失败时抛出可读提示异常。
    /// </summary>
    public static Func<CancellationToken, Action<QrCapturedFrame>, Task<string?>>? ScanCameraForQr { get; set; }

    public static void WindowChrome(TopLevel? topLevel)
    {
        if (topLevel is null) return;
        try
        {
            ApplyWindowChrome?.Invoke(topLevel);
        }
        catch (Exception ex)
        {
            // 窗口着色失败不该影响任何功能：最坏情况就是标题栏保持系统默认色
            Serilog.Log.Debug(ex, "Window chrome hook failed");
        }
    }

    public static void SystemLockMonitor(TopLevel? topLevel, Action<string> onSystemLock)
    {
        if (topLevel is null) return;
        try
        {
            AttachSystemLockMonitor?.Invoke(topLevel, onSystemLock);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "System lock monitor hook failed");
        }
    }

    public static void NotifySystemLock(string reason)
    {
        try
        {
            SystemLockRequested?.Invoke(reason);
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "System lock notification failed");
        }
    }

    public static void NotifyAppResumed()
    {
        try
        {
            AppResumed?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "App resume auto-lock evaluation failed");
        }
    }

    public static void NotifyAppBackgrounded()
    {
        try
        {
            AppBackgrounded?.Invoke();
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "App background low-power hook failed");
        }
    }
}

/// <summary>本地二维码识别用的原始 BGRA32 像素帧。</summary>
public sealed record QrCapturedFrame(byte[] BgraPixels, int Width, int Height);

/// <summary>系统剪贴板图片载体：优先已编码字节（如 PNG），否则为原始 BGRA32 帧（如 CF_DIB）。</summary>
public sealed record QrClipboardImage(byte[]? EncodedBytes, QrCapturedFrame? RawFrame);
