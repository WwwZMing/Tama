using System.Runtime.InteropServices;

namespace Tama.Avalonia.Desktop.Platforms;

/// <summary>
/// Windows 进程级防转储加固：在应用启动最早期禁用默认故障弹窗与 WER 快照收集，
/// 降低崩溃时把进程内存（含已解密条目或页缓存）写入 <c>%LOCALAPPDATA%\CrashDumps</c> 的风险。
/// </summary>
internal static class Win32ProcessHardening
{
    private const uint SemFailCriticalErrors = 0x0001;
    private const uint SemNoGpFaultErrorBox = 0x0002;

    private const uint WerFaultReportingNoUi = 0x0020;
    private const uint WerFaultReportingDisableSnapshotCrash = 0x0080;
    private const uint WerFaultReportingDisableSnapshotHang = 0x0100;

    public static void Apply()
    {
        try
        {
            _ = SetErrorMode(SemFailCriticalErrors | SemNoGpFaultErrorBox);
        }
        catch { /* best-effort */ }

        try
        {
            _ = WerSetFlags(WerFaultReportingNoUi
                            | WerFaultReportingDisableSnapshotCrash
                            | WerFaultReportingDisableSnapshotHang);
        }
        catch { /* 部分旧版或精简 Windows 无此导出 */ }
    }

    [DllImport("kernel32.dll")]
    private static extern uint SetErrorMode(uint uMode);

    [DllImport("kernel32.dll")]
    private static extern int WerSetFlags(uint dwFlags);
}
