using SkiaSharp;
using ZXing;
using ZXing.Common;

namespace Tama.Avalonia.Services;

/// <summary>
/// 完全离线的开源二维码解码器（ZXing.Net + SkiaSharp）：
/// 支持 PNG/JPG/WebP/BMP 图片、原始 BGRA32 帧（摄像头 / 剪贴板 DIB）以及高分屏/多屏分块识别。
/// </summary>
public static class QrCodeDecoder
{
    private static BarcodeReaderGeneric CreateReader() => new()
    {
        AutoRotate = true,
        Options = new DecodingOptions
        {
            PossibleFormats = [BarcodeFormat.QR_CODE],
            TryHarder = true,
            TryInverted = true,
            CharacterSet = "UTF-8",
        },
    };

    /// <summary>解码 PNG / JPEG / BMP / WebP / GIF 图片字节流中的二维码。</summary>
    public static string? DecodeImageBytes(byte[]? imageBytes)
    {
        if (imageBytes is null || imageBytes.Length == 0) return null;

        using var decoded = SKBitmap.Decode(imageBytes);
        if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0) return null;

        if (decoded.ColorType == SKColorType.Bgra8888)
        {
            var pixels = decoded.Bytes;
            return DecodeWithTiling(pixels, decoded.Width, decoded.Height);
        }

        var info = new SKImageInfo(decoded.Width, decoded.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var converted = new SKBitmap(info);
        if (!decoded.CopyTo(converted, SKColorType.Bgra8888))
            return null;

        return DecodeWithTiling(converted.Bytes, converted.Width, converted.Height);
    }

    /// <summary>解码单帧 BGRA32 像素（摄像头实时帧 / 剪贴板截图）。</summary>
    public static string? DecodeBgra32(byte[]? bgraPixels, int width, int height)
    {
        if (bgraPixels is null || width <= 0 || height <= 0) return null;
        if (bgraPixels.Length < width * height * 4) return null;

        var source = new RGBLuminanceSource(bgraPixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        var result = CreateReader().Decode(source);
        return string.IsNullOrWhiteSpace(result?.Text) ? null : result.Text.Trim();
    }

    /// <summary>
    /// 解码整屏 / 大图中的二维码：先整图识别，若高分屏或多显示器中二维码占比过小，
    /// 再对重叠 2x2 分区与中心裁切区域逐块识别，显著提升桌面端命中率。
    /// </summary>
    public static string? DecodeWithTiling(byte[]? bgraPixels, int width, int height)
    {
        var whole = DecodeBgra32(bgraPixels, width, height);
        if (!string.IsNullOrEmpty(whole)) return whole;

        if (bgraPixels is null || width < 640 || height < 480) return null;

        var reader = CreateReader();
        var fullSource = new RGBLuminanceSource(bgraPixels, width, height, RGBLuminanceSource.BitmapFormat.BGRA32);
        if (!fullSource.CropSupported) return null;

        // 重叠 2x2 分区 + 中心裁切（覆盖跨中线的二维码）
        var halfW = width / 2;
        var halfH = height / 2;
        var overlapX = Math.Min(160, halfW / 4);
        var overlapY = Math.Min(160, halfH / 4);

        var regions = new (int Left, int Top, int W, int H)[]
        {
            (Math.Max(0, width / 4), Math.Max(0, height / 4), halfW, halfH),
            (0, 0, Math.Min(width, halfW + overlapX), Math.Min(height, halfH + overlapY)),
            (Math.Max(0, halfW - overlapX), 0, Math.Min(width - Math.Max(0, halfW - overlapX), halfW + overlapX), Math.Min(height, halfH + overlapY)),
            (0, Math.Max(0, halfH - overlapY), Math.Min(width, halfW + overlapX), Math.Min(height - Math.Max(0, halfH - overlapY), halfH + overlapY)),
            (Math.Max(0, halfW - overlapX), Math.Max(0, halfH - overlapY), Math.Min(width - Math.Max(0, halfW - overlapX), halfW + overlapX), Math.Min(height - Math.Max(0, halfH - overlapY), halfH + overlapY)),
        };

        foreach (var (left, top, w, h) in regions)
        {
            if (w <= 32 || h <= 32) continue;
            var cropped = fullSource.crop(left, top, w, h);
            var res = reader.Decode(cropped);
            if (!string.IsNullOrWhiteSpace(res?.Text))
                return res.Text.Trim();
        }

        return null;
    }

    public static string? DecodeClipboardImage(QrClipboardImage? clip)
    {
        if (clip is null) return null;
        if (clip.EncodedBytes is { Length: > 0 })
            return DecodeImageBytes(clip.EncodedBytes);
        if (clip.RawFrame is { } frame)
            return DecodeWithTiling(frame.BgraPixels, frame.Width, frame.Height);
        return null;
    }
}
