using System.Runtime.InteropServices;

namespace Tama.Avalonia.Desktop.Platforms;

/// <summary>
/// Windows 敏感剪贴板写入：在写入 <c>CF_UNICODETEXT</c> 的同时附加系统排除标记，
/// 防止密码被 Windows 剪贴板历史（Win+V）、跨设备云剪贴板和剪贴板监视工具落盘保存。
/// </summary>
internal static class Win32ClipboardGuard
{
    private const uint CfUnicodeText = 13;
    private const uint GmemMoveable = 0x0002;

    // 微软官方文档与主流密码管理器（KeePass / 1Password / Bitwarden）通用的排除格式名
    private static readonly uint FormatExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint FormatCanIncludeHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");
    private static readonly uint FormatCanUploadCloud = RegisterClipboardFormat("CanUploadToCloudClipboard");

    public static bool TryCopySensitiveText(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;

        if (!TryOpenClipboardWithRetry())
            return false;

        try
        {
            if (!EmptyClipboard())
                return false;

            if (!SetUnicodeText(text))
                return false;

            // 这三个标记按"存在 / DWORD=0"生效，写入失败不影响主文本复制但记录调试日志
            if (FormatExcludeMonitor != 0) TrySetDwordFormat(FormatExcludeMonitor, 0);
            if (FormatCanIncludeHistory != 0) TrySetDwordFormat(FormatCanIncludeHistory, 0);
            if (FormatCanUploadCloud != 0) TrySetDwordFormat(FormatCanUploadCloud, 0);

            return true;
        }
        catch (Exception ex)
        {
            Serilog.Log.Debug(ex, "Win32 sensitive clipboard copy failed; falling back to Avalonia clipboard");
            return false;
        }
        finally
        {
            CloseClipboard();
        }
    }

    private static bool TryOpenClipboardWithRetry()
    {
        for (var i = 0; i < 5; i++)
        {
            if (OpenClipboard(IntPtr.Zero))
                return true;
            Thread.Sleep(15);
        }
        return false;
    }

    private static bool SetUnicodeText(string text)
    {
        var chars = text.ToCharArray();
        var byteCount = (nuint)((chars.Length + 1) * sizeof(char));
        var hGlobal = GlobalAlloc(GmemMoveable, byteCount);
        if (hGlobal == IntPtr.Zero)
            return false;

        try
        {
            var ptr = GlobalLock(hGlobal);
            if (ptr == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                return false;
            }

            try
            {
                Marshal.Copy(chars, 0, ptr, chars.Length);
                Marshal.WriteInt16(ptr, chars.Length * sizeof(char), 0);
            }
            finally
            {
                GlobalUnlock(hGlobal);
            }

            if (SetClipboardData(CfUnicodeText, hGlobal) == IntPtr.Zero)
            {
                GlobalFree(hGlobal);
                return false;
            }

            // SetClipboardData 成功后由系统接管 hGlobal 生命周期，不能再 GlobalFree
            return true;
        }
        finally
        {
            Array.Clear(chars);
        }
    }

    private static void TrySetDwordFormat(uint format, int value)
    {
        var hGlobal = GlobalAlloc(GmemMoveable, sizeof(int));
        if (hGlobal == IntPtr.Zero) return;

        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
        {
            GlobalFree(hGlobal);
            return;
        }

        try
        {
            Marshal.WriteInt32(ptr, value);
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }

        if (SetClipboardData(format, hGlobal) == IntPtr.Zero)
            GlobalFree(hGlobal);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool EmptyClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalAlloc(uint uFlags, nuint dwBytes);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GlobalFree(IntPtr hMem);
}
