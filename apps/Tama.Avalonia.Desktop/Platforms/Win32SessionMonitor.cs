using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Tama.Avalonia.Desktop.Platforms;

/// <summary>
/// Windows 会话与电源事件监听：通过主窗口 WndProc 监听锁屏（<c>WM_WTSSESSION_CHANGE</c>）
/// 与休眠/挂起（<c>WM_POWERBROADCAST / PBT_APMSUSPEND</c>），第一时间通知自动锁定。
///
/// 为什么用 WndProc 而不是单独引 Microsoft.Win32.SystemEvents：
///   · 零额外 NuGet 依赖，复用 Avalonia 现成的 <c>Win32Properties.AddWndProcHookCallback</c>；
///   · 收到 <c>PBT_APMSUSPEND</c> 时直接在 UI 线程同步回调，确保在 Windows 写休眠文件之前
///     把 <c>DatabaseKeyService</c> 清零并清掉 SQLite 连接池。
/// </summary>
internal static class Win32SessionMonitor
{
    private const uint WmPowerBroadcast = 0x0218;
    private const uint WmWtsSessionChange = 0x02B1;

    private const nint PbtApmSuspend = 0x0004;
    private const nint WtsConsoleDisconnect = 0x2;
    private const nint WtsRemoteDisconnect = 0x4;
    private const nint WtsSessionLock = 0x7;

    private const uint NotifyForThisSession = 0;

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSRegisterSessionNotification(IntPtr hWnd, uint dwFlags);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    private static extern bool WTSUnRegisterSessionNotification(IntPtr hWnd);

    public static void Attach(TopLevel topLevel, Action<string> onSystemLock)
    {
        if (topLevel is not Window window) return;

        var hwnd = window.TryGetPlatformHandle()?.Handle ?? IntPtr.Zero;
        if (hwnd == IntPtr.Zero) return;

        var wtsRegistered = false;
        try
        {
            wtsRegistered = WTSRegisterSessionNotification(hwnd, NotifyForThisSession);
            if (!wtsRegistered)
                Serilog.Log.Warning("WTSRegisterSessionNotification failed (err={Err}); sleep lock still active",
                    Marshal.GetLastWin32Error());
        }
        catch (Exception ex)
        {
            Serilog.Log.Warning(ex, "WTSRegisterSessionNotification threw; sleep lock still active");
        }

        IntPtr Hook(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmWtsSessionChange
                && (wParam == WtsSessionLock || wParam == WtsConsoleDisconnect || wParam == WtsRemoteDisconnect))
            {
                onSystemLock("系统已锁屏，保险库已自动锁定");
            }
            else if (msg == WmPowerBroadcast && wParam == PbtApmSuspend)
            {
                onSystemLock("系统进入休眠，保险库已自动锁定");
            }

            return IntPtr.Zero;
        }

        Win32Properties.AddWndProcHookCallback(topLevel, Hook);

        window.Closed += (_, _) =>
        {
            Win32Properties.RemoveWndProcHookCallback(topLevel, Hook);
            if (wtsRegistered)
            {
                try { WTSUnRegisterSessionNotification(hwnd); }
                catch { /* 退出路径不抛 */ }
            }
        };

        Serilog.Log.Information("Windows session/power auto-lock monitor attached (wts={Wts})", wtsRegistered);
    }
}
