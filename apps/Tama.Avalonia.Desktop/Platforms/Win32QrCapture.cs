using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Tama.Avalonia.Services;
using Windows.Graphics.Imaging;
using Windows.Media.Capture;
using Windows.Media.Capture.Frames;
using Windows.Media.MediaProperties;

namespace Tama.Avalonia.Desktop.Platforms;

/// <summary>
/// Windows 桌面端二维码采集：
/// 1) 多显示器虚拟桌面截图（Win32 GDI BitBlt -> BGRA32）；
/// 2) 系统剪贴板图片读取（优先 PNG，回退 CF_DIB / CF_DIBV5）；
/// 3) 摄像头实时扫码（WinRT MediaFrameReader，无需 WinUI CaptureElement，识别即刻关停摄像头）。
/// </summary>
internal static class Win32QrCapture
{
    private const int SM_XVIRTUALSCREEN = 76;
    private const int SM_YVIRTUALSCREEN = 77;
    private const int SM_CXVIRTUALSCREEN = 78;
    private const int SM_CYVIRTUALSCREEN = 79;

    private const uint SRCCOPY = 0x00CC0020;
    private const uint CAPTUREBLT = 0x40000000;
    private const uint BI_RGB = 0;
    private const uint BI_BITFIELDS = 3;
    private const uint DIB_RGB_COLORS = 0;
    private const uint CF_DIB = 8;
    private const uint CF_DIBV5 = 17;

    /// <summary>捕获全部显示器画面（虚拟屏幕）为 BGRA32 帧。</summary>
    public static QrCapturedFrame? CaptureVirtualScreen()
    {
        var x = GetSystemMetrics(SM_XVIRTUALSCREEN);
        var y = GetSystemMetrics(SM_YVIRTUALSCREEN);
        var width = GetSystemMetrics(SM_CXVIRTUALSCREEN);
        var height = GetSystemMetrics(SM_CYVIRTUALSCREEN);
        if (width <= 0 || height <= 0) return null;

        var screenDc = GetDC(nint.Zero);
        if (screenDc == nint.Zero) return null;

        var memDc = nint.Zero;
        var dib = nint.Zero;
        var oldObj = nint.Zero;
        try
        {
            memDc = CreateCompatibleDC(screenDc);
            if (memDc == nint.Zero) return null;

            var bmi = new BITMAPINFO
            {
                bmiHeader = new BITMAPINFOHEADER
                {
                    biSize = (uint)Marshal.SizeOf<BITMAPINFOHEADER>(),
                    biWidth = width,
                    biHeight = -height, // 负值表示 top-down，行序直接匹配 BGRA32
                    biPlanes = 1,
                    biBitCount = 32,
                    biCompression = BI_RGB,
                },
            };

            dib = CreateDIBSection(screenDc, ref bmi, DIB_RGB_COLORS, out var bitsPtr, nint.Zero, 0);
            if (dib == nint.Zero || bitsPtr == nint.Zero) return null;

            oldObj = SelectObject(memDc, dib);
            if (!BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY | CAPTUREBLT) &&
                !BitBlt(memDc, 0, 0, width, height, screenDc, x, y, SRCCOPY))
            {
                return null;
            }

            var byteCount = checked(width * height * 4);
            var pixels = new byte[byteCount];
            Marshal.Copy(bitsPtr, pixels, 0, byteCount);
            return new QrCapturedFrame(pixels, width, height);
        }
        finally
        {
            if (oldObj != nint.Zero && memDc != nint.Zero) SelectObject(memDc, oldObj);
            if (dib != nint.Zero) DeleteObject(dib);
            if (memDc != nint.Zero) DeleteDC(memDc);
            ReleaseDC(nint.Zero, screenDc);
        }
    }

    /// <summary>读取 Windows 剪贴板中的图片（支持 Win+Shift+S 截图产生的 PNG 与经典 CF_DIB）。</summary>
    public static QrClipboardImage? TryReadClipboardImage()
    {
        if (!OpenClipboard(nint.Zero)) return null;
        try
        {
            var pngFmt = RegisterClipboardFormat("PNG");
            if (pngFmt != 0 && IsClipboardFormatAvailable(pngFmt))
            {
                var pngBytes = ReadGlobalClipboardBytes(pngFmt);
                if (pngBytes is { Length: > 0 })
                    return new QrClipboardImage(pngBytes, null);
            }

            if (IsClipboardFormatAvailable(CF_DIBV5))
            {
                var dibBytes = ReadGlobalClipboardBytes(CF_DIBV5);
                var frame = DecodeDibToBgra32(dibBytes);
                if (frame is not null) return new QrClipboardImage(null, frame);
            }

            if (IsClipboardFormatAvailable(CF_DIB))
            {
                var dibBytes = ReadGlobalClipboardBytes(CF_DIB);
                var frame = DecodeDibToBgra32(dibBytes);
                if (frame is not null) return new QrClipboardImage(null, frame);
            }

            return null;
        }
        finally
        {
            CloseClipboard();
        }
    }

    /// <summary>使用 Windows 摄像头实时扫描二维码，持续回调预览帧并在解码成功后自动停机。</summary>
    public static async Task<string?> ScanCameraAsync(
        CancellationToken ct,
        Action<QrCapturedFrame> onPreviewFrame)
    {
        var groups = await MediaFrameSourceGroup.FindAllAsync().AsTask(ct).ConfigureAwait(false);
        MediaFrameSourceGroup? selectedGroup = null;
        foreach (var g in groups)
        {
            if (g.SourceInfos.Any(s => s.SourceKind == MediaFrameSourceKind.Color))
            {
                selectedGroup = g;
                break;
            }
        }

        if (selectedGroup is null)
            throw new InvalidOperationException("未检测到可用摄像头，请使用「识别当前屏幕」或「识别剪贴板」");

        using var capture = new MediaCapture();
        try
        {
            await capture.InitializeAsync(new MediaCaptureInitializationSettings
            {
                SourceGroup = selectedGroup,
                SharingMode = MediaCaptureSharingMode.SharedReadOnly,
                MemoryPreference = MediaCaptureMemoryPreference.Cpu,
                StreamingCaptureMode = StreamingCaptureMode.Video,
            }).AsTask(ct).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("系统拒绝访问摄像头，请在 Windows「设置 → 隐私和安全性 → 相机」中允许桌面应用访问相机");
        }

        var colorSource = capture.FrameSources.Values
            .FirstOrDefault(s => s.Info.SourceKind == MediaFrameSourceKind.Color);
        if (colorSource is null)
            throw new InvalidOperationException("摄像头未提供可用的彩色视频流");

        using var reader = await capture.CreateFrameReaderAsync(colorSource, MediaEncodingSubtypes.Bgra8)
            .AsTask(ct).ConfigureAwait(false);

        var tcs = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var reg = ct.Register(() => tcs.TrySetResult(null));

        var busy = 0;
        long lastDecodeTick = 0;

        reader.FrameArrived += (sender, _) =>
        {
            if (tcs.Task.IsCompleted) return;
            if (Interlocked.Exchange(ref busy, 1) != 0) return;

            try
            {
                using var frame = sender.TryAcquireLatestFrame();
                var rawBmp = frame?.VideoMediaFrame?.SoftwareBitmap;
                if (rawBmp is null) return;

                SoftwareBitmap? ownedBgra = null;
                try
                {
                    var bgraBmp = rawBmp;
                    if (rawBmp.BitmapPixelFormat != BitmapPixelFormat.Bgra8 ||
                        rawBmp.BitmapAlphaMode == BitmapAlphaMode.Straight)
                    {
                        ownedBgra = SoftwareBitmap.Convert(rawBmp, BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
                        bgraBmp = ownedBgra;
                    }

                    var w = bgraBmp.PixelWidth;
                    var h = bgraBmp.PixelHeight;
                    if (w <= 0 || h <= 0) return;

                    var pixels = new byte[w * h * 4];
                    bgraBmp.CopyToBuffer(pixels.AsBuffer());
                    var captured = new QrCapturedFrame(pixels, w, h);

                    try { onPreviewFrame(captured); } catch { /* UI 刷新异常不中断扫码 */ }

                    var now = Environment.TickCount64;
                    if (now - lastDecodeTick >= 160)
                    {
                        lastDecodeTick = now;
                        var decoded = QrCodeDecoder.DecodeBgra32(pixels, w, h);
                        if (!string.IsNullOrEmpty(decoded))
                            tcs.TrySetResult(decoded);
                    }
                }
                finally
                {
                    ownedBgra?.Dispose();
                    rawBmp.Dispose();
                }
            }
            catch
            {
                // 单帧异常忽略，等待下一帧
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
            }
        };

        var startStatus = await reader.StartAsync().AsTask(ct).ConfigureAwait(false);
        if (startStatus != MediaFrameReaderStartStatus.Success)
            throw new InvalidOperationException($"无法启动摄像头预览（{startStatus}），请确认摄像头未被其他程序占用");

        try
        {
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            try { await reader.StopAsync().AsTask().ConfigureAwait(false); } catch { }
        }
    }

    private static byte[]? ReadGlobalClipboardBytes(uint format)
    {
        var handle = GetClipboardData(format);
        if (handle == nint.Zero) return null;

        var size = (long)GlobalSize(handle);
        if (size <= 0 || size > 128 * 1024 * 1024) return null;

        var ptr = GlobalLock(handle);
        if (ptr == nint.Zero) return null;
        try
        {
            var data = new byte[(int)size];
            Marshal.Copy(ptr, data, 0, data.Length);
            return data;
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static QrCapturedFrame? DecodeDibToBgra32(byte[]? dib)
    {
        if (dib is null || dib.Length < 40) return null;

        var headerSize = BitConverter.ToInt32(dib, 0);
        var width = BitConverter.ToInt32(dib, 4);
        var rawHeight = BitConverter.ToInt32(dib, 8);
        var bitCount = BitConverter.ToUInt16(dib, 14);
        var compression = BitConverter.ToUInt32(dib, 16);
        var clrUsed = BitConverter.ToUInt32(dib, 32);

        if (headerSize < 40 || width <= 0 || rawHeight == 0) return null;
        if (bitCount != 24 && bitCount != 32) return null;
        if (compression != BI_RGB && compression != BI_BITFIELDS) return null;

        var height = Math.Abs(rawHeight);
        var topDown = rawHeight < 0;
        var extraMasks = (headerSize == 40 && compression == BI_BITFIELDS) ? 12 : 0;
        var paletteBytes = (int)(clrUsed * 4);
        var pixelOffset = headerSize + extraMasks + paletteBytes;
        var srcStride = ((width * bitCount + 31) / 32) * 4;
        if (pixelOffset + (long)srcStride * height > dib.Length) return null;

        var output = new byte[checked(width * height * 4)];
        for (var y = 0; y < height; y++)
        {
            var srcRow = topDown ? y : (height - 1 - y);
            var srcBase = pixelOffset + srcRow * srcStride;
            var dstBase = y * width * 4;

            if (bitCount == 32)
            {
                Buffer.BlockCopy(dib, srcBase, output, dstBase, width * 4);
                for (var x = 0; x < width; x++)
                    output[dstBase + x * 4 + 3] = 255;
            }
            else
            {
                for (var x = 0; x < width; x++)
                {
                    var s = srcBase + x * 3;
                    var d = dstBase + x * 4;
                    output[d] = dib[s];
                    output[d + 1] = dib[s + 1];
                    output[d + 2] = dib[s + 2];
                    output[d + 3] = 255;
                }
            }
        }

        return new QrCapturedFrame(output, width, height);
    }

    // ───────────────────────── Win32 P/Invoke ─────────────────────────

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public uint biSize;
        public int biWidth;
        public int biHeight;
        public ushort biPlanes;
        public ushort biBitCount;
        public uint biCompression;
        public uint biSizeImage;
        public int biXPelsPerMeter;
        public int biYPelsPerMeter;
        public uint biClrUsed;
        public uint biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFO
    {
        public BITMAPINFOHEADER bmiHeader;
        public uint bmiColors;
    }

    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll")] private static extern nint GetDC(nint hWnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint hWnd, nint hDC);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint hdc);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint hdc, nint h);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint ho);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint hdc, ref BITMAPINFO pbmi, uint usage, out nint ppvBits, nint hSection, uint offset);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(nint hdc, int x, int y, int cx, int cy, nint hdcSrc, int x1, int y1, uint rop);

    [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(nint hWndNewOwner);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint uFormat);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string lpszFormat);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint hMem);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint hMem);
}
